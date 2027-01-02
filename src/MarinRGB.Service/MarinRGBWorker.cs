using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;
using MarinRGB.Core.Bus;
using MarinRGB.Core.Cooling;
using MarinRGB.Core.Events;
using MarinRGB.Core.Lighting;
using MarinRGB.Core.Modules;
using MarinRGB.Core.Profiles;
using MarinRGB.Core.SystemIntegration;
using MarinRGB.Core.Time;
using MarinRGB.Infrastructure.Hid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MarinRGB.Service;

/// <summary>
/// Headless Windows Service ("MarinRGB Hardware Service") that applies saved RGB &amp; fan curves at boot
/// (before user logon) and hands hardware cleanly to MarinRGB.App.exe via Named Pipe PAUSE/RESUME commands.
/// </summary>
public sealed class MarinRGBWorker(ILogger<MarinRGBWorker> logger) : BackgroundService
{
    private const int MaxPipeLineLength = 128;

    private ServiceProvider? _provider;
    private BusLockProvider? _busLocks;
    private LightingPipeline? _lighting;
    private CoolingEngine? _cooling;
    private IDisposable? _telemetrySubscription;
    private List<IRgbDevicePlugin> _devicePlugins = new();
    private ProfileStore _store = ProfileStore.CreateSharedServiceStore();
    private FeatureFlagStore? _flags;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private bool _paused;
    private volatile bool _stopping;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield immediately so Windows SCM receives SERVICE_RUNNING before hardware discovery runs,
        // preventing SCM Error 1053 timeouts and MSI installation rollbacks on slow cold boots.
        await Task.Yield();

        logger.LogInformation("MarinRGB Hardware Service starting...");
        await Task.Run(() =>
        {
            if (stoppingToken.IsCancellationRequested || _stopping) return;
            InitializeEngine();
            ApplySharedProfileAndDiscover();
            lock (_gate)
            {
                if (_stopping || stoppingToken.IsCancellationRequested) return;
                _lighting?.Start();
                _cooling?.Start();
            }
        }, stoppingToken).ConfigureAwait(false);

        await RunPipeServerAsync(stoppingToken).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("MarinRGB Hardware Service stopping; restoring fans to BIOS Auto...");
        _stopping = true;

        // First signal ExecuteAsync to stop accepting new pipe requests.
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CoolingEngine? cooling;
        LightingPipeline? lighting;
        ServiceProvider? provider;
        BusLockProvider? busLocks;
        IDisposable? telemetrySub;
        try
        {
            lock (_gate)
            {
                cooling = _cooling;
                lighting = _lighting;
                provider = _provider;
                busLocks = _busLocks;
                telemetrySub = _telemetrySubscription;
                _cooling = null;
                _lighting = null;
                _provider = null;
                _busLocks = null;
                _telemetrySubscription = null;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        try { telemetrySub?.Dispose(); } catch { }
        try { cooling?.RestoreAllToBiosAuto(); } catch { }
        try { cooling?.Dispose(); } catch { }
        try { lighting?.Dispose(); } catch { }
        try { provider?.Dispose(); } catch { }
        try { busLocks?.Dispose(); } catch { }
        try { _lifecycleGate.Dispose(); } catch { }
    }

    private void InitializeEngine()
    {
        var baseDir = AppContext.BaseDirectory;
        _store = ProfileStore.CreateSharedServiceStore();
        var clock = new SystemClock();
        var eventBus = new EngineEventBus();
        var busLocks = new BusLockProvider();
        _flags = new FeatureFlagStore(_store.FeatureFlagsPath, eventBus, clock);
        var flagsConfig = _flags.Load();

        var services = new ServiceCollection();
        services.AddSingleton<IClock>(clock);
        services.AddSingleton<IEngineEventBus>(eventBus);
        services.AddSingleton<IBusLockProvider>(busLocks);
        services.AddSingleton<IHidDeviceEnumerator, HidSharpDeviceEnumerator>();
        services.AddSingleton<IFanSafetyPolicy, DefaultFanSafetyPolicy>();

        ModuleHostBuilder.ScanAndRegisterModules(
            services,
            baseDir,
            _flags,
            flagsConfig,
            clock,
            eventBus,
            (rec, ex) => logger.LogWarning(ex, "Skipped module {ModuleId} during service activation.", rec.ModuleId));

        var provider = services.BuildServiceProvider();
        var effects = provider.GetServices<ILightingEffectPlugin>().SelectMany(p => p.CreateEffects()).ToList();
        var plugins = provider.GetServices<IRgbDevicePlugin>().ToList();
        var telemetry = provider.GetServices<ITelemetryProvider>().FirstOrDefault();
        var fans = provider.GetServices<IFanControlProvider>().FirstOrDefault();
        var safety = provider.GetRequiredService<IFanSafetyPolicy>();

        var lighting = new LightingPipeline(busLocks, clock, eventBus, effects);
        var cooling = new CoolingEngine(telemetry, fans, clock, eventBus, safety, ownsProviders: false);
        cooling.Initialize();

        var sub = eventBus.Subscribe<TelemetryUpdatedEvent>(evt =>
        {
            LightingPipeline? lp;
            lock (_gate) { lp = _lighting; }
            lp?.UpdateTelemetry(evt.Snapshot);
        });

        lock (_gate)
        {
            if (_stopping)
            {
                try { sub.Dispose(); } catch { }
                try { cooling.Dispose(); } catch { }
                try { lighting.Dispose(); } catch { }
                try { provider.Dispose(); } catch { }
                try { busLocks.Dispose(); } catch { }
                return;
            }
            _busLocks = busLocks;
            _provider = provider;
            _devicePlugins = plugins;
            _lighting = lighting;
            _cooling = cooling;
            _telemetrySubscription = sub;
        }
    }

    private void ApplySharedProfileAndDiscover()
    {
        if (_stopping) return;

        if (!_lifecycleGate.Wait(TimeSpan.FromSeconds(5)))
        {
            return;
        }

        try
        {
            LightingPipeline? lighting;
            CoolingEngine? cooling;
            List<IRgbDevicePlugin> plugins;

            lock (_gate)
            {
                if (_stopping || _paused || _lighting is null || _cooling is null) return;
                lighting = _lighting;
                cooling = _cooling;
                plugins = _devicePlugins;
            }

            var settings = _store.LoadSettings();
            var profile = _store.LoadProfile(settings.ActiveProfileName);
            var flagsConfig = _flags?.Load() ?? new FeatureFlagsConfig();
            var mutedModules = new HashSet<string>(
                flagsConfig.Modules.Where(kv => !kv.Value).Select(kv => kv.Key),
                StringComparer.OrdinalIgnoreCase);

            var discovered = new List<IRgbDevice>();
            foreach (var plugin in plugins)
            {
                if (_stopping) break;
                if (mutedModules.Contains(plugin.ModuleId)) continue;
                try { discovered.AddRange(plugin.DiscoverDevices()); }
                catch (Exception ex) { logger.LogWarning(ex, "Discovery failed for {Module}", plugin.ModuleId); }
            }

            foreach (var dev in discovered)
            {
                if (profile.Devices.TryGetValue(dev.DeviceId, out var cfg))
                {
                    foreach (var kv in cfg.ModuleSettings)
                    {
                        try
                        {
                            dev.UpdateModuleSetting(kv.Key, kv.Value);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Failed to apply module setting '{Key}' on {DeviceId}", kv.Key, dev.DeviceId);
                        }
                    }
                }
            }

            lock (_gate)
            {
                if (_stopping || _paused || !ReferenceEquals(_lighting, lighting))
                {
                    foreach (var dev in discovered)
                    {
                        try { dev.Dispose(); } catch { }
                    }
                    return;
                }
            }

            lighting.SetTargetFrameRate(settings.TargetFrameRateHz);
            lighting.ReplaceDevices(discovered, mutedModules);
            lighting.ApplyProfile(profile);

            var coolingMuted = mutedModules.Contains("libre-hardware-monitor");
            cooling.SetPollInterval(settings.TelemetryPollIntervalMs);
            cooling.SetMuted(coolingMuted);
            if (!coolingMuted)
            {
                cooling.ApplyConfigs(profile.FanCurves);
            }
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private void PauseForGui()
    {
        LightingPipeline? lighting;
        CoolingEngine? cooling;

        lock (_gate)
        {
            if (_paused) return;
            _paused = true;
            lighting = _lighting;
            cooling = _cooling;
        }

        logger.LogInformation("Pausing service hardware control for MarinRGB GUI.");
        lighting?.ReplaceDevices(Array.Empty<IRgbDevice>());
        cooling?.SetMuted(true);
    }

    private void ResumeFromGui()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _paused = false;
            logger.LogInformation("Resuming service hardware control from %ProgramData%\\MarinRGB.");
        }

        // Run discovery off the pipe server loop so the pipe replies immediately without client timeouts.
        _ = Task.Run(() =>
        {
            try { ApplySharedProfileAndDiscover(); }
            catch (Exception ex) { logger.LogWarning(ex, "Error during background resume discovery."); }
        });
    }

    private async Task RunPipeServerAsync(CancellationToken ct)
    {
        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        var isFirstInstance = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var options = PipeOptions.Asynchronous;
                if (isFirstInstance)
                {
                    options |= PipeOptions.FirstPipeInstance;
                    isFirstInstance = false;
                }

                await using var server = NamedPipeServerStreamAcl.Create(
                    ServiceControlClient.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    options,
                    inBufferSize: 1024,
                    outBufferSize: 1024,
                    pipeSecurity);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                // Bound per-client read/write so a stalled client can never block future PAUSE/RESUME commands.
                using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ioCts.CancelAfter(TimeSpan.FromSeconds(2));

                var rawCmd = await ReadBoundedLineAsync(server, MaxPipeLineLength, ioCts.Token).ConfigureAwait(false);
                var cmd = rawCmd.Trim().ToUpperInvariant();
                var reply = cmd switch
                {
                    "PAUSE" => ExecuteAndReply(PauseForGui, "PAUSED"),
                    "RESUME" or "RELOAD" => ExecuteAndReply(ResumeFromGui, "RESUMED"),
                    "STATUS" => IsPaused() ? "PAUSED" : "ACTIVE",
                    _ => "UNKNOWN"
                };

                var replyBytes = Encoding.UTF8.GetBytes(reply + "\n");
                await server.WriteAsync(replyBytes, ioCts.Token).ConfigureAwait(false);
                await server.FlushAsync(ioCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Timed out waiting for client command on service control pipe.");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Service control pipe error.");
                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static async Task<string> ReadBoundedLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes];
        var single = new byte[1];
        var count = 0;

        while (count < maxBytes)
        {
            var read = await stream.ReadAsync(single.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0) break;
            if (single[0] == (byte)'\n') break;
            if (single[0] != (byte)'\r')
            {
                buffer[count++] = single[0];
            }
        }

        return Encoding.UTF8.GetString(buffer, 0, count);
    }

    private bool IsPaused()
    {
        lock (_gate) return _paused;
    }

    private static string ExecuteAndReply(Action action, string reply)
    {
        action();
        return reply;
    }
}

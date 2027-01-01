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
    private ServiceProvider? _provider;
    private LightingPipeline? _lighting;
    private CoolingEngine? _cooling;
    private IDisposable? _telemetrySubscription;
    private List<IRgbDevicePlugin> _devicePlugins = new();
    private ProfileStore _store = ProfileStore.CreateSharedServiceStore();
    private FeatureFlagStore? _flags;
    private readonly object _gate = new();
    private bool _paused;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("MarinRGB Hardware Service starting...");
        InitializeEngine();
        ApplySharedProfileAndDiscover();

        _lighting?.Start();
        _cooling?.Start();

        await RunPipeServerAsync(stoppingToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("MarinRGB Hardware Service stopping; restoring fans to BIOS Auto...");
        CoolingEngine? cooling;
        LightingPipeline? lighting;
        ServiceProvider? provider;
        IDisposable? telemetrySub;

        lock (_gate)
        {
            cooling = _cooling;
            lighting = _lighting;
            provider = _provider;
            telemetrySub = _telemetrySubscription;
            _cooling = null;
            _lighting = null;
            _provider = null;
            _telemetrySubscription = null;
        }

        try { telemetrySub?.Dispose(); } catch { }
        try { cooling?.RestoreAllToBiosAuto(); } catch { }
        try { cooling?.Dispose(); } catch { }
        try { lighting?.Dispose(); } catch { }
        try { provider?.Dispose(); } catch { }
        return base.StopAsync(cancellationToken);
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

        _provider = services.BuildServiceProvider();
        var effects = _provider.GetServices<ILightingEffectPlugin>().SelectMany(p => p.CreateEffects()).ToList();
        _devicePlugins = _provider.GetServices<IRgbDevicePlugin>().ToList();
        var telemetry = _provider.GetServices<ITelemetryProvider>().FirstOrDefault();
        var fans = _provider.GetServices<IFanControlProvider>().FirstOrDefault();
        var safety = _provider.GetRequiredService<IFanSafetyPolicy>();

        _lighting = new LightingPipeline(busLocks, clock, eventBus, effects);
        _cooling = new CoolingEngine(telemetry, fans, clock, eventBus, safety);
        _cooling.Initialize();

        _telemetrySubscription = eventBus.Subscribe<TelemetryUpdatedEvent>(evt => _lighting?.UpdateTelemetry(evt.Snapshot));
    }

    private void ApplySharedProfileAndDiscover()
    {
        LightingPipeline? lighting;
        CoolingEngine? cooling;
        List<IRgbDevicePlugin> plugins;

        lock (_gate)
        {
            if (_paused || _lighting is null || _cooling is null) return;
            lighting = _lighting;
            cooling = _cooling;
            plugins = _devicePlugins;
        }

        var settings = _store.LoadSettings();
        var profile = _store.LoadProfile(settings.ActiveProfileName);

        var discovered = new List<IRgbDevice>();
        foreach (var plugin in plugins)
        {
            try { discovered.AddRange(plugin.DiscoverDevices()); }
            catch (Exception ex) { logger.LogWarning(ex, "Discovery failed for {Module}", plugin.ModuleId); }
        }

        foreach (var dev in discovered)
        {
            if (profile.Devices.TryGetValue(dev.DeviceId, out var cfg))
            {
                foreach (var kv in cfg.ModuleSettings)
                {
                    dev.UpdateModuleSetting(kv.Key, kv.Value);
                }
            }
        }

        lock (_gate)
        {
            if (_paused)
            {
                foreach (var dev in discovered)
                {
                    try { dev.Dispose(); } catch { }
                }
                return;
            }
        }

        lighting.SetTargetFrameRate(settings.TargetFrameRateHz);
        lighting.ReplaceDevices(discovered);
        lighting.ApplyProfile(profile);

        cooling.SetPollInterval(settings.TelemetryPollIntervalMs);
        cooling.SetMuted(false);
        cooling.ApplyConfigs(profile.FanCurves);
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
            _paused = false;
            logger.LogInformation("Resuming service hardware control from %ProgramData%\\MarinRGB.");
        }
        ApplySharedProfileAndDiscover();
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

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = NamedPipeServerStreamAcl.Create(
                    ServiceControlClient.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 1024,
                    outBufferSize: 1024,
                    pipeSecurity);

                await server.WaitForConnectionAsync(ct);

                // Bound per-client read/write so a stalled client can never block future PAUSE/RESUME commands.
                using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ioCts.CancelAfter(TimeSpan.FromSeconds(2));

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

                var cmd = (await reader.ReadLineAsync(ioCts.Token))?.Trim().ToUpperInvariant() ?? string.Empty;
                var reply = cmd switch
                {
                    "PAUSE" => ExecuteAndReply(PauseForGui, "PAUSED"),
                    "RESUME" or "RELOAD" => ExecuteAndReply(ResumeFromGui, "RESUMED"),
                    "STATUS" => IsPaused() ? "PAUSED" : "ACTIVE",
                    _ => "UNKNOWN"
                };

                await writer.WriteLineAsync(reply.AsMemory(), ioCts.Token);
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
                await Task.Delay(500, ct);
            }
        }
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

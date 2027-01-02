using System.Collections.Immutable;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Lighting;

/// <summary>
/// Orchestrates lighting evaluation and per-device dispatch with predictable fixed-timestep pacing
/// and true zero-CPU idle parking when all devices resolve to non-animated output.
/// </summary>
public sealed class LightingPipeline : IDisposable
{
    private sealed record ResolvedDevicePlan(
        ResilientDeviceProxy Proxy,
        DeviceLightingConfig Config,
        ILightingEffect Effect,
        bool IsContinuouslyAnimated,
        bool UsesTempReactive);

    private readonly IBusLockProvider _busLocks;
    private readonly IClock _clock;
    private readonly IEngineEventBus _eventBus;
    private readonly Dictionary<LightingMode, ILightingEffect> _effects = new();
    private readonly List<ResilientDeviceProxy> _proxies = new();
    private readonly Dictionary<string, RenderFrame> _lastEvaluated = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    private AppProfile _profile = new();
    private TelemetrySnapshot _telemetry = TelemetrySnapshot.Empty();
    private ImmutableArray<ResolvedDevicePlan> _resolvedPlans = ImmutableArray<ResolvedDevicePlan>.Empty;
    private int _resolvedAnimatedCount;
    private bool _anyTempReactive;
    private long _frameNumber;
    private long _generation;
    private double _elapsedSeconds;
    private int _targetFps = 25;
    private bool _dirty = true;
    private volatile bool _disposed;

    public double CurrentFps { get; private set; }
    public int ActiveAnimatedCount { get; private set; }
    public long FrameCount => Interlocked.Read(ref _frameNumber);
    public IReadOnlyList<ResilientDeviceProxy> Devices { get { lock (_gate) return _proxies.ToList(); } }
    public IReadOnlyCollection<ILightingEffect> Effects { get { lock (_gate) return _effects.Values.ToList(); } }

    public event Action<string, RenderFrame>? FrameEvaluated;

    public LightingPipeline(
        IBusLockProvider busLocks,
        IClock clock,
        IEngineEventBus eventBus,
        IEnumerable<ILightingEffect> effects)
    {
        _busLocks = busLocks;
        _clock = clock;
        _eventBus = eventBus;

        foreach (var effect in effects)
        {
            _effects[effect.Mode] = effect;
        }
    }

    public void SetTargetFrameRate(int fps)
    {
        Volatile.Write(ref _targetFps, Math.Clamp(fps, 5, 60));
    }

    public void ReplaceDevices(IEnumerable<IRgbDevice> discoveredDevices, ISet<string>? mutedModules = null)
    {
        List<ResilientDeviceProxy> oldProxies;
        lock (_gate)
        {
            if (_disposed)
            {
                foreach (var device in discoveredDevices)
                {
                    try { device.Dispose(); } catch { }
                }
                return;
            }

            oldProxies = _proxies.ToList();
            _proxies.Clear();
            _lastEvaluated.Clear();
            _generation++;

            foreach (var device in discoveredDevices)
            {
                var proxy = new ResilientDeviceProxy(device, _busLocks, _clock, _eventBus);
                if (mutedModules is not null && mutedModules.Contains(device.ModuleId))
                {
                    proxy.SetMuted(true);
                }
                _proxies.Add(proxy);
            }
            RebuildResolvedPlanLocked();
            _dirty = true;
        }

        foreach (var old in oldProxies)
        {
            old.Dispose();
        }

        SignalWake();
    }

    public void SetModuleMuted(string moduleId, bool muted)
    {
        List<ResilientDeviceProxy> matches;
        lock (_gate)
        {
            matches = _proxies.Where(p => string.Equals(p.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        foreach (var p in matches)
        {
            p.SetMuted(muted);
        }

        lock (_gate)
        {
            RebuildResolvedPlanLocked();
            _dirty = true;
        }

        SignalWake();
    }

    public void ApplyProfile(AppProfile profile)
    {
        lock (_gate)
        {
            _profile = profile.Clone();
            RebuildResolvedPlanLocked();
            _dirty = true;
        }
        SignalWake();
    }

    public void UpdateTelemetry(TelemetrySnapshot snapshot)
    {
        var wake = false;
        lock (_gate)
        {
            _telemetry = snapshot;
            if (_anyTempReactive)
            {
                _dirty = true;
                wake = true;
            }
        }
        if (wake) SignalWake();
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loopTask is not null) return;
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }
    }

    /// <summary>
    /// Evaluates one frame deterministically. Returns true if animated effects remain active (pipeline should stay awake),
    /// or false if all enabled devices are static/off (pipeline may park at 0% CPU).
    /// </summary>
    public bool Tick(double deltaSeconds)
    {
        ImmutableArray<ResolvedDevicePlan> plan;
        int animated;
        TelemetrySnapshot telemetry;
        long frameNumber;
        long generation;
        double elapsed;

        lock (_gate)
        {
            if (_disposed || (!_dirty && _resolvedAnimatedCount == 0))
            {
                CurrentFps = 0.0;
                ActiveAnimatedCount = 0;
                return false;
            }

            _dirty = false;
            _frameNumber++;
            frameNumber = _frameNumber;
            generation = _generation;
            _elapsedSeconds += double.IsFinite(deltaSeconds) ? Math.Max(0.0, deltaSeconds) : 0.0;
            elapsed = _elapsedSeconds;
            telemetry = _telemetry;
            plan = _resolvedPlans;
            animated = _resolvedAnimatedCount;
        }

        var now = _clock.UtcNow;

        for (var i = 0; i < plan.Length; i++)
        {
            var entry = plan[i];
            var proxy = entry.Proxy;
            var cfg = entry.Config;
            var effect = entry.Effect;

            RenderFrame frame;
            try
            {
                var zones = proxy.Device.Zones;
                var zoneCount = Math.Max(1, zones.Count);
                var ctx = new EffectContext(frameNumber, elapsed, deltaSeconds, zoneCount, cfg, telemetry);
                frame = effect.Evaluate(ctx, now);

                // Apply per-zone color/enable overrides when configured on the device.
                if (!frame.IsEmpty && cfg.Enabled && cfg.Mode != LightingMode.Off && !cfg.SyncWithGlobal && cfg.ZoneOverrides.Count > 0 && zones.Count > 0)
                {
                    var builder = ImmutableArray.CreateBuilder<RgbColor>(zoneCount);
                    for (var zi = 0; zi < zoneCount; zi++)
                    {
                        var baseColor = zi < frame.Colors.Length ? frame.Colors[zi] : frame.Colors[0];
                        var zoneId = zi < zones.Count ? zones[zi].ZoneId : $"zone-{zi}";
                        if (cfg.ZoneOverrides.TryGetValue(zoneId, out var zc))
                        {
                            if (!zc.Enabled)
                            {
                                builder.Add(RgbColor.Black);
                                continue;
                            }
                            if (!zc.UseDeviceColor && RgbColor.TryParseHex(zc.ColorHex, out var customColor))
                            {
                                builder.Add(customColor.Scale(cfg.Brightness));
                                continue;
                            }
                        }
                        builder.Add(baseColor);
                    }
                    frame = new RenderFrame(frame.FrameNumber, frame.TimestampUtc, builder.MoveToImmutable());
                }
            }
            catch (Exception ex)
            {
                _eventBus.Publish(new DiagnosticLogEvent(
                    DiagnosticSeverity.Error,
                    proxy.DeviceId,
                    $"Effect '{effect.DisplayName}' evaluation failed: {ex.Message}",
                    now));
                continue;
            }

            var changed = false;
            lock (_gate)
            {
                if (_disposed || _generation != generation)
                {
                    // Devices were replaced or force-refreshed mid-tick; drop stale evaluation.
                    return _resolvedAnimatedCount > 0;
                }

                if (!_lastEvaluated.TryGetValue(proxy.DeviceId, out var prev) || !prev.HasSameColorsAs(frame))
                {
                    _lastEvaluated[proxy.DeviceId] = frame;
                    changed = true;
                }
            }

            if (changed)
            {
                proxy.EnqueueFrame(frame);
                try
                {
                    FrameEvaluated?.Invoke(proxy.DeviceId, frame);
                }
                catch (Exception ex)
                {
                    _eventBus.Publish(new DiagnosticLogEvent(
                        DiagnosticSeverity.Warning,
                        "LightingPipeline",
                        $"FrameEvaluated subscriber error: {ex.Message}",
                        now));
                }
            }
        }

        ActiveAnimatedCount = animated;
        CurrentFps = animated > 0 ? Volatile.Read(ref _targetFps) : 0.0;
        return animated > 0;
    }

    public IReadOnlyDictionary<string, (bool Success, string Message)> SaveAllToHardwareMemory()
    {
        var results = new Dictionary<string, (bool, string)>(StringComparer.OrdinalIgnoreCase);
        List<(ResilientDeviceProxy Proxy, DeviceLightingConfig Config)> items;

        lock (_gate)
        {
            items = _proxies.Select(p => (p, ResolveEffectiveConfigLocked(p.DeviceId))).ToList();
        }

        foreach (var (proxy, cfg) in items)
        {
            var color = !cfg.Enabled || cfg.Mode == LightingMode.Off
                ? RgbColor.Black
                : ResolveHardwareFallbackColor(cfg, proxy.Device.Zones);
            var ok = proxy.TrySaveHardwareFallback(color, cfg.Brightness, out var msg);
            results[proxy.DeviceId] = (ok, msg);
        }

        return results;
    }

    public static RgbColor ResolveHardwareFallbackColor(DeviceLightingConfig cfg, IReadOnlyList<RgbZoneInfo>? zones = null)
    {
        if (!cfg.Enabled || cfg.Mode == LightingMode.Off)
        {
            return RgbColor.Black;
        }

        if (!cfg.SyncWithGlobal && cfg.ZoneOverrides.Count > 0)
        {
            if (zones is { Count: > 0 })
            {
                foreach (var z in zones)
                {
                    if (cfg.ZoneOverrides.TryGetValue(z.ZoneId, out var zc) &&
                        zc.Enabled && !zc.UseDeviceColor &&
                        RgbColor.TryParseHex(zc.ColorHex, out var zoneColor))
                    {
                        return zoneColor;
                    }
                }
            }
            else
            {
                foreach (var zc in cfg.ZoneOverrides.Values)
                {
                    if (zc.Enabled && !zc.UseDeviceColor &&
                        RgbColor.TryParseHex(zc.ColorHex, out var zoneColor))
                    {
                        return zoneColor;
                    }
                }
            }
        }

        return RgbColor.TryParseHex(cfg.PrimaryColorHex, out var c) ? c : RgbColor.Gold;
    }

    public void ForceRefresh()
    {
        lock (_gate)
        {
            _generation++;
            _lastEvaluated.Clear();
            _dirty = true;
        }
        SignalWake();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var lastUtc = _clock.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var tickStart = _clock.UtcNow;
                var delta = Math.Clamp((tickStart - lastUtc).TotalSeconds, 0.0, 0.25);
                lastUtc = tickStart;

                var stayAwake = Tick(delta);
                if (stayAwake)
                {
                    var targetInterval = TimeSpan.FromMilliseconds(1000.0 / Math.Max(5, Volatile.Read(ref _targetFps)));
                    var spent = _clock.UtcNow - tickStart;
                    var sleep = targetInterval - spent;
                    if (sleep > TimeSpan.FromMilliseconds(1))
                    {
                        await _wakeSignal.WaitAsync(sleep, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    CurrentFps = 0.0;
                    // True zero-CPU idle parking until settings/profile/telemetry change.
                    await _wakeSignal.WaitAsync(ct).ConfigureAwait(false);
                    lastUtc = _clock.UtcNow;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _eventBus.Publish(new DiagnosticLogEvent(DiagnosticSeverity.Error, "LightingPipeline", ex.Message, _clock.UtcNow));
                try
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void RebuildResolvedPlanLocked()
    {
        var builder = ImmutableArray.CreateBuilder<ResolvedDevicePlan>(_proxies.Count);
        var animated = 0;
        var anyTempReactive = false;

        foreach (var proxy in _proxies)
        {
            if (proxy.IsMuted) continue;

            var cfg = ResolveEffectiveConfigLocked(proxy.DeviceId);
            if (!cfg.Enabled)
            {
                cfg.Mode = LightingMode.Off;
            }

            if (!_effects.TryGetValue(cfg.Mode, out var effect) &&
                !_effects.TryGetValue(LightingMode.Static, out effect))
            {
                continue;
            }

            var isTempReactive = cfg.Enabled && cfg.Mode == LightingMode.TempReactive;
            var isContinuous = effect.IsAnimated && cfg.Mode != LightingMode.TempReactive;

            if (isContinuous) animated++;
            if (isTempReactive) anyTempReactive = true;

            builder.Add(new ResolvedDevicePlan(proxy, cfg, effect, isContinuous, isTempReactive));
        }

        _resolvedPlans = builder.ToImmutable();
        _resolvedAnimatedCount = animated;
        _anyTempReactive = anyTempReactive;
    }

    private DeviceLightingConfig ResolveEffectiveConfigLocked(string deviceId)
    {
        if (!_profile.Devices.TryGetValue(deviceId, out var devCfg))
        {
            return _profile.GlobalLighting.Clone();
        }

        if (!devCfg.SyncWithGlobal)
        {
            return devCfg.Clone();
        }

        var merged = _profile.GlobalLighting.Clone();
        merged.DeviceId = deviceId;
        merged.Alias = devCfg.Alias;
        merged.Enabled = devCfg.Enabled;
        merged.SyncWithGlobal = true;
        merged.ModuleSettings = new Dictionary<string, string>(devCfg.ModuleSettings, StringComparer.OrdinalIgnoreCase);
        return merged;
    }

    private void SignalWake()
    {
        if (_disposed) return;
        try { _wakeSignal.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Task? loopTask;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            loopTask = _loopTask;
        }
        _cts.Cancel();
        if (loopTask is not null)
        {
            try { loopTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        }

        List<ResilientDeviceProxy> snapshot;
        lock (_gate)
        {
            snapshot = _proxies.ToList();
            _proxies.Clear();
            _resolvedPlans = ImmutableArray<ResolvedDevicePlan>.Empty;
            _resolvedAnimatedCount = 0;
            _anyTempReactive = false;
        }
        foreach (var p in snapshot)
        {
            p.Dispose();
        }
        _cts.Dispose();
        _wakeSignal.Dispose();
    }
}

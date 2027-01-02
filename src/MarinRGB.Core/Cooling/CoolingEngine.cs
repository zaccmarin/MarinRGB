using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Cooling;

/// <summary>
/// Coordinates telemetry polling and safe PWM fan curve control with guaranteed BIOS-Auto fallback on exit/fault.
/// </summary>
public sealed class CoolingEngine : IDisposable
{
    public const string VirtualMaxCpuGpuId = "virtual:max-cpu-gpu";

    private readonly ITelemetryProvider? _telemetryProvider;
    private readonly IFanControlProvider? _fanProvider;
    private readonly IClock _clock;
    private readonly IEngineEventBus _eventBus;
    private readonly FanCurveEvaluator _evaluator;
    private readonly bool _ownsProviders;
    private readonly object _gate = new();
    private readonly object _hardwareGate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _pollTask;
    private DateTimeOffset _lastTickUtc;
    private long _configVersion;
    private bool _muted;
    private bool _disposed;

    private Dictionary<string, FanCurveConfig> _configs = new(StringComparer.OrdinalIgnoreCase);
    private TelemetrySnapshot _latestSnapshot = TelemetrySnapshot.Empty("Not initialized");
    private readonly Dictionary<string, double> _targetDuties = new(StringComparer.OrdinalIgnoreCase);
    private int _pollIntervalMs = 1000;

    public TelemetrySnapshot LatestSnapshot { get { lock (_gate) return _latestSnapshot; } }
    public IReadOnlyDictionary<string, double> TargetDutiesPercent { get { lock (_gate) return new Dictionary<string, double>(_targetDuties, StringComparer.OrdinalIgnoreCase); } }
    public bool IsTelemetryAvailable => _telemetryProvider?.IsAvailable ?? false;
    public bool IsFanControlAvailable => _fanProvider?.IsAvailable ?? false;
    public DeviceFailureKind FanFailureKind => _fanProvider?.FailureKind ?? DeviceFailureKind.MissingSdk;
    public string? FanStatusMessage => _fanProvider?.StatusMessage ?? "No cooling provider loaded.";

    public CoolingEngine(
        ITelemetryProvider? telemetryProvider,
        IFanControlProvider? fanProvider,
        IClock clock,
        IEngineEventBus eventBus,
        IFanSafetyPolicy? safetyPolicy = null,
        bool ownsProviders = true)
    {
        _telemetryProvider = telemetryProvider;
        _fanProvider = fanProvider;
        _clock = clock;
        _eventBus = eventBus;
        _evaluator = new FanCurveEvaluator(safetyPolicy);
        _ownsProviders = ownsProviders;
        _lastTickUtc = _clock.UtcNow;

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public void Initialize()
    {
        try
        {
            _telemetryProvider?.Initialize();
        }
        catch (Exception ex)
        {
            _eventBus.Publish(new DiagnosticLogEvent(DiagnosticSeverity.Warning, "CoolingEngine", $"Telemetry init failed: {ex.Message}", _clock.UtcNow));
        }

        if (!ReferenceEquals(_fanProvider, _telemetryProvider))
        {
            try
            {
                _fanProvider?.Initialize();
            }
            catch (Exception ex)
            {
                _eventBus.Publish(new DiagnosticLogEvent(DiagnosticSeverity.Warning, "CoolingEngine", $"Fan control init failed: {ex.Message}", _clock.UtcNow));
            }
        }
    }

    public void SetPollInterval(int intervalMs)
    {
        lock (_gate)
        {
            _pollIntervalMs = Math.Clamp(intervalMs, 500, 5000);
        }
    }

    public void SetMuted(bool muted)
    {
        lock (_gate)
        {
            _muted = muted;
            _configVersion++;
        }
        if (muted)
        {
            RestoreAllToBiosAuto();
        }
    }

    public void ApplyConfigs(IReadOnlyDictionary<string, FanCurveConfig> configs)
    {
        List<string>? toRestore = null;

        lock (_gate)
        {
            var nextConfigs = new Dictionary<string, FanCurveConfig>(configs.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, cfg) in configs)
            {
                nextConfigs[key] = cfg.Clone();
            }

            // Restore any previously controlled headers that were removed, disabled, or switched to BIOS Auto.
            foreach (var (prevId, prevCfg) in _configs)
            {
                var wasControlled = prevCfg.Enabled && prevCfg.Mode != FanControlMode.BiosAuto;
                if (!wasControlled && !_targetDuties.ContainsKey(prevId)) continue;

                var stillControlled = nextConfigs.TryGetValue(prevId, out var nextCfg) &&
                                      nextCfg.Enabled && nextCfg.Mode != FanControlMode.BiosAuto;
                if (!stillControlled)
                {
                    (toRestore ??= new List<string>()).Add(prevId);
                    _targetDuties.Remove(prevId);
                    _evaluator.ResetHeader(prevId);
                }
            }

            // Also reset evaluator state for any header explicitly provided as disabled / BiosAuto.
            foreach (var (id, cfg) in nextConfigs)
            {
                if (!cfg.Enabled || cfg.Mode == FanControlMode.BiosAuto)
                {
                    _targetDuties.Remove(id);
                    _evaluator.ResetHeader(id);
                }
            }

            _configs = nextConfigs;
            _configVersion++;
        }

        if (toRestore is not null && _fanProvider is { IsAvailable: true })
        {
            lock (_hardwareGate)
            {
                foreach (var controlId in toRestore)
                {
                    try { _fanProvider.RestoreDefault(controlId); }
                    catch { }
                }
            }
        }
    }

    public void UpdateSingleConfig(FanCurveConfig config)
    {
        var restore = false;
        lock (_gate)
        {
            _configs[config.ControlId] = config.Clone();
            _configVersion++;
            if (!config.Enabled || config.Mode == FanControlMode.BiosAuto)
            {
                restore = true;
                _targetDuties.Remove(config.ControlId);
                _evaluator.ResetHeader(config.ControlId);
            }
        }

        if (restore && _fanProvider is { IsAvailable: true })
        {
            lock (_hardwareGate)
            {
                try { _fanProvider.RestoreDefault(config.ControlId); }
                catch { }
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pollTask is not null) return;
            _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
        }
    }

    public TelemetrySnapshot PollAndEvaluateOnce(double? forcedDeltaSeconds = null)
    {
        var now = _clock.UtcNow;
        double dt;
        bool muted;
        lock (_gate)
        {
            dt = forcedDeltaSeconds ?? Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.1, 5.0);
            _lastTickUtc = now;
            muted = _muted;
        }

        TelemetrySnapshot snapshot;
        var telemetryFaulted = false;
        if (muted || _telemetryProvider is null)
        {
            snapshot = TelemetrySnapshot.Empty(muted ? "Cooling module muted" : "No telemetry module");
        }
        else
        {
            try
            {
                snapshot = EnrichWithVirtualSensors(_telemetryProvider.Poll());
            }
            catch (Exception ex)
            {
                telemetryFaulted = true;
                snapshot = TelemetrySnapshot.Empty($"Telemetry error: {ex.Message}");
                _eventBus.Publish(new SafetyTripEvent(
                    _telemetryProvider.ModuleId,
                    $"Telemetry polling failed: {ex.Message}",
                    "Restored all fans to BIOS Auto",
                    now));
                RestoreAllToBiosAuto();
            }
        }

        FanCurveConfig[]? activeConfigs = null;
        long snapshotVersion;
        lock (_gate)
        {
            _latestSnapshot = snapshot;
            snapshotVersion = _configVersion;
            if (!telemetryFaulted && !_muted && !_disposed && _fanProvider is { IsAvailable: true } && _configs.Count > 0)
            {
                // Shallow snapshot is safe because configs stored in _configs are cloned on write and never mutated in place.
                activeConfigs = _configs.Values.ToArray();
            }
        }

        if (!telemetryFaulted && activeConfigs is not null && _fanProvider is { IsAvailable: true })
        {
            var batch = new List<(string ControlId, double DutyPercent)>(activeConfigs.Length);
            foreach (var cfg in activeConfigs)
            {
                if (!cfg.Enabled || cfg.Mode == FanControlMode.BiosAuto)
                {
                    continue;
                }

                double? temp = snapshot.TemperaturesC.TryGetValue(cfg.SensorId, out var t) && double.IsFinite(t)
                    ? t
                    : null;
                var duty = _evaluator.EvaluateNextDuty(cfg, temp, dt);
                batch.Add((cfg.ControlId, duty));
            }

            if (batch.Count > 0)
            {
                lock (_hardwareGate)
                {
                    bool stillValid;
                    lock (_gate)
                    {
                        stillValid = !_muted && !_disposed && _configVersion == snapshotVersion;
                    }

                    if (stillValid)
                    {
                        var errors = _fanProvider.SetDutiesBatch(batch);
                        HashSet<string>? failedIds = null;

                        if (errors.Count > 0)
                        {
                            failedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var (controlId, ex) in errors)
                            {
                                failedIds.Add(controlId);
                                _eventBus.Publish(new SafetyTripEvent(
                                    controlId,
                                    $"PWM write failed: {ex.Message}",
                                    "Restored header to BIOS Auto",
                                    now));
                                try { _fanProvider.RestoreDefault(controlId); } catch { }
                            }
                        }

                        lock (_gate)
                        {
                            if (!_muted && !_disposed && _configVersion == snapshotVersion)
                            {
                                foreach (var (controlId, duty) in batch)
                                {
                                    if (failedIds is not null && failedIds.Contains(controlId))
                                    {
                                        _targetDuties.Remove(controlId);
                                    }
                                    else
                                    {
                                        _targetDuties[controlId] = duty;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        _eventBus.Publish(new TelemetryUpdatedEvent(snapshot));
        return snapshot;
    }

    public void RestoreAllToBiosAuto()
    {
        lock (_hardwareGate)
        {
            lock (_gate)
            {
                _configVersion++;
                _targetDuties.Clear();
                _evaluator.ResetAll();
            }

            try
            {
                _fanProvider?.RestoreAllDefaults();
            }
            catch { }
        }
    }

    public static TelemetrySnapshot EnrichWithVirtualSensors(TelemetrySnapshot raw)
    {
        if (!raw.IsAvailable) return raw;

        double? cpuTemp = null;
        double? gpuTemp = null;

        foreach (var s in raw.TemperatureSensors)
        {
            if (s.SensorId.Equals(VirtualMaxCpuGpuId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!double.IsFinite(s.CurrentTempC))
            {
                continue;
            }
            if (cpuTemp is null && s.Group.Equals("CPU", StringComparison.OrdinalIgnoreCase))
            {
                cpuTemp = s.CurrentTempC;
            }
            if (gpuTemp is null && s.Group.Equals("GPU", StringComparison.OrdinalIgnoreCase) && !s.DisplayName.Contains("Hot", StringComparison.OrdinalIgnoreCase))
            {
                gpuTemp = s.CurrentTempC;
            }
        }

        if (!cpuTemp.HasValue && !gpuTemp.HasValue)
        {
            return raw;
        }

        var temps = new Dictionary<string, double>(raw.TemperaturesC, StringComparer.OrdinalIgnoreCase);
        var maxVal = cpuTemp.HasValue && gpuTemp.HasValue
            ? Math.Max(cpuTemp.Value, gpuTemp.Value)
            : (cpuTemp ?? gpuTemp!.Value);
        temps[VirtualMaxCpuGpuId] = maxVal;

        var sensors = new List<TemperatureSensorInfo>(raw.TemperatureSensors.Count + 1)
        {
            new(VirtualMaxCpuGpuId, "Max (CPU, GPU)", "Virtual", maxVal, IsVirtual: true)
        };
        foreach (var s in raw.TemperatureSensors)
        {
            if (!s.SensorId.Equals(VirtualMaxCpuGpuId, StringComparison.OrdinalIgnoreCase))
            {
                sensors.Add(s);
            }
        }

        return raw with
        {
            TemperaturesC = temps,
            TemperatureSensors = sensors
        };
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int delayMs;
            lock (_gate) { delayMs = _pollIntervalMs; }
            try
            {
                PollAndEvaluateOnce();
                await _clock.Delay(TimeSpan.FromMilliseconds(delayMs), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _eventBus.Publish(new DiagnosticLogEvent(DiagnosticSeverity.Error, "CoolingEngine", ex.Message, _clock.UtcNow));
                try
                {
                    await _clock.Delay(TimeSpan.FromMilliseconds(Math.Max(500, delayMs)), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        RestoreAllToBiosAuto();
    }

    public void Dispose()
    {
        Task? pollTask;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _configVersion++;
            pollTask = _pollTask;
        }
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _cts.Cancel();
        if (pollTask is not null)
        {
            try { pollTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        }
        RestoreAllToBiosAuto();
        if (_ownsProviders)
        {
            try { _fanProvider?.Dispose(); } catch { }
            if (!ReferenceEquals(_telemetryProvider, _fanProvider))
            {
                try { _telemetryProvider?.Dispose(); } catch { }
            }
        }
        _cts.Dispose();
    }
}

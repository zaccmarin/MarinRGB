using LibreHardwareMonitor.Hardware;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.LibreHardwareMonitor;

public sealed class LibreHardwareMonitorModule : IAppModule
{
    public const string Id = "libre-hardware-monitor";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<LibreHardwareMonitorHost>(sp =>
            new LibreHardwareMonitorHost(
                sp.GetRequiredService<IBusLockProvider>(),
                context.Manifest.SafetyLimits));
        services.AddSingleton<ITelemetryProvider>(sp => sp.GetRequiredService<LibreHardwareMonitorHost>());
        services.AddSingleton<IFanControlProvider>(sp => sp.GetRequiredService<LibreHardwareMonitorHost>());
    }
}

public sealed class LibreHardwareMonitorHost : ITelemetryProvider, IFanControlProvider
{
    private const string DefaultIsaMutexName = @"Global\Access_ISABUS.HTP.Method";
    private readonly IBusLockProvider _busLocks;
    private readonly string _isaMutexName;
    private readonly int _maxConsecutiveTimeouts;
    private readonly double _defaultMinFloorPercent;
    private readonly object _gate = new();
    private Computer? _computer;
    private readonly Dictionary<string, IControl> _fanControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _friendlyNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _softwareControlledIds = new(StringComparer.OrdinalIgnoreCase);
    private TelemetrySnapshot? _lastGoodSnapshot;
    private int _consecutivePollTimeouts;
    private bool _isAsusB550Board;
    private bool _initialized;
    private bool _disposed;

    private volatile bool _isAvailable;
    private volatile int _failureKind = (int)DeviceFailureKind.None;
    private volatile string? _statusMessage = "Not initialized";

    public string ModuleId => LibreHardwareMonitorModule.Id;
    public string DisplayName => "LibreHardwareMonitor (PawnIO)";
    public bool IsAvailable => _isAvailable;
    public DeviceFailureKind FailureKind => (DeviceFailureKind)_failureKind;
    public string? StatusMessage => _statusMessage;

    public LibreHardwareMonitorHost(IBusLockProvider busLocks, DeviceSafetyLimits? safetyLimits = null)
    {
        _busLocks = busLocks;
        _isaMutexName = string.IsNullOrWhiteSpace(safetyLimits?.GlobalMutexName)
            ? DefaultIsaMutexName
            : safetyLimits.GlobalMutexName!;
        _maxConsecutiveTimeouts = Math.Max(1, safetyLimits?.MaxConsecutiveErrorsBeforeTrip ?? 3);
        _defaultMinFloorPercent = safetyLimits is not null && double.IsFinite(safetyLimits.MinFanDutyFloorPercent)
            ? Math.Clamp(safetyLimits.MinFanDutyFloorPercent, 0.0, 100.0)
            : 20.0;
    }

    public void Initialize()
    {
        lock (_gate)
        {
            if (_initialized || _disposed) return;

            if (!ProcessPrivilege.IsProcessElevated())
            {
                _isAvailable = false;
                _failureKind = (int)DeviceFailureKind.AccessDenied;
                _statusMessage = "Administrator required for PawnIO Super I/O fan control.";
                return;
            }

            Computer? computer = null;
            try
            {
                using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(750));
                computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsMemoryEnabled = false,
                    IsNetworkEnabled = false,
                    IsStorageEnabled = false
                };
                computer.Open();
                _computer = computer;
                UpdateAllHardware();
                _isAsusB550Board = DetectAsusB550Board(computer);
                IndexFanControls();

                _initialized = true;
                _isAvailable = true;
                _failureKind = (int)DeviceFailureKind.None;
                _statusMessage = _fanControls.Count > 0
                    ? $"Online · {_fanControls.Count} controllable fan header(s)"
                    : "Telemetry online · No PWM headers exposed (check PawnIO driver)";
            }
            catch (Exception ex)
            {
                try { computer?.Close(); } catch { }
                _computer = null;
                _fanControls.Clear();
                _friendlyNames.Clear();
                _softwareControlledIds.Clear();
                _isAvailable = false;
                _failureKind = (int)(ex is HidIoException hidEx ? hidEx.FailureKind : DeviceFailureKind.MissingSdk);
                _statusMessage = $"PawnIO / LHM init failed: {ex.Message}";
            }
        }
    }

    public TelemetrySnapshot Poll()
    {
        lock (_gate)
        {
            if (!_isAvailable || _computer is null || _disposed)
            {
                return TelemetrySnapshot.Empty(_statusMessage);
            }

            IDisposable busLease;
            try
            {
                busLease = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(350));
                _consecutivePollTimeouts = 0;
            }
            catch (HidIoException ex) when (ex.FailureKind == DeviceFailureKind.IoTimeout)
            {
                _consecutivePollTimeouts++;
                if (_consecutivePollTimeouts < _maxConsecutiveTimeouts &&
                    _lastGoodSnapshot is { IsAvailable: true } recent &&
                    (DateTimeOffset.UtcNow - recent.TimestampUtc) < TimeSpan.FromSeconds(5))
                {
                    return recent;
                }
                throw;
            }

            using (busLease)
            {
                UpdateAllHardware();

                var temps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var loads = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var rpms = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var duties = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var tempSensors = new List<TemperatureSensorInfo>();
                var fanChannels = new List<FanChannelInfo>();

                foreach (var hw in _computer.Hardware)
                {
                    CollectHardware(hw, temps, loads, rpms, duties, tempSensors, fanChannels);
                }

                var snap = new TelemetrySnapshot(
                    DateTimeOffset.UtcNow,
                    temps,
                    loads,
                    rpms,
                    duties,
                    tempSensors,
                    fanChannels,
                    true,
                    _statusMessage);
                _lastGoodSnapshot = snap;
                return snap;
            }
        }
    }

    public IReadOnlyList<FanChannelInfo> GetChannels()
    {
        lock (_gate)
        {
            if (_lastGoodSnapshot is { IsAvailable: true } cached &&
                (DateTimeOffset.UtcNow - cached.TimestampUtc) < TimeSpan.FromSeconds(2))
            {
                return cached.FanChannels;
            }
        }
        var snap = Poll();
        return snap.FanChannels;
    }

    internal static float SanitizeDutyForHardware(double dutyPercent)
    {
        if (!double.IsFinite(dutyPercent))
        {
            throw new ArgumentOutOfRangeException(
                nameof(dutyPercent),
                dutyPercent,
                "Refusing to write non-finite PWM duty cycle to fan hardware.");
        }
        return (float)Math.Clamp(dutyPercent, 0.0, 100.0);
    }

    public void SetDutyPercent(string controlId, double dutyPercent)
    {
        var safeDuty = SanitizeDutyForHardware(dutyPercent);
        lock (_gate)
        {
            if (!_isAvailable || _disposed || _computer is null || !_fanControls.TryGetValue(controlId, out var control))
            {
                return;
            }
            using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(250));
            control.SetSoftware(safeDuty);
            _softwareControlledIds.Add(controlId);
        }
    }

    public IReadOnlyList<(string ControlId, Exception Error)> SetDutiesBatch(
        IReadOnlyList<(string ControlId, double DutyPercent)> updates)
    {
        if (updates.Count == 0) return Array.Empty<(string, Exception)>();

        lock (_gate)
        {
            if (!_isAvailable || _disposed || _computer is null)
            {
                return Array.Empty<(string, Exception)>();
            }

            List<(string, Exception)>? errors = null;
            using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(350));

            for (var i = 0; i < updates.Count; i++)
            {
                var (controlId, dutyPercent) = updates[i];
                if (!_fanControls.TryGetValue(controlId, out var control))
                {
                    continue;
                }

                try
                {
                    var safeDuty = SanitizeDutyForHardware(dutyPercent);
                    control.SetSoftware(safeDuty);
                    _softwareControlledIds.Add(controlId);
                }
                catch (Exception ex)
                {
                    (errors ??= new List<(string, Exception)>()).Add((controlId, ex));
                }
            }

            return errors ?? (IReadOnlyList<(string, Exception)>)Array.Empty<(string, Exception)>();
        }
    }

    public void RestoreDefault(string controlId)
    {
        lock (_gate)
        {
            if (_disposed || _computer is null || !_fanControls.TryGetValue(controlId, out var control))
            {
                return;
            }
            try
            {
                using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(500));
                control.SetDefault();
                _softwareControlledIds.Remove(controlId);
            }
            catch
            {
                // Last-resort restore if bus lock timed out/disposed so fan is not left stranded in manual mode.
                try
                {
                    control.SetDefault();
                    _softwareControlledIds.Remove(controlId);
                }
                catch { }
            }
        }
    }

    public void RestoreAllDefaults()
    {
        lock (_gate)
        {
            if (_computer is null || _fanControls.Count == 0) return;

            // Only restore headers MarinRGB actually switched to software mode so untouched headers
            // (e.g., GPU fans managed by third-party software) are not disturbed.
            if (_softwareControlledIds.Count == 0) return;

            var targets = new List<(string Id, IControl Control)>(_softwareControlledIds.Count);
            foreach (var id in _softwareControlledIds)
            {
                if (_fanControls.TryGetValue(id, out var ctrl))
                {
                    targets.Add((id, ctrl));
                }
            }
            if (targets.Count == 0) return;

            IDisposable? lease = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    lease = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, _isaMutexName, TimeSpan.FromMilliseconds(500));
                    break;
                }
                catch (HidIoException ex) when (ex.FailureKind == DeviceFailureKind.IoTimeout && attempt < 4)
                {
                    continue;
                }
                catch
                {
                    break;
                }
            }

            try
            {
                foreach (var (id, control) in targets)
                {
                    try
                    {
                        control.SetDefault();
                        _softwareControlledIds.Remove(id);
                    }
                    catch { }
                }
            }
            finally
            {
                try { lease?.Dispose(); } catch { }
            }
        }
    }

    private void UpdateAllHardware()
    {
        if (_computer is null) return;
        foreach (var hw in _computer.Hardware)
        {
            UpdateHardwareRecursive(hw);
        }
    }

    private static void UpdateHardwareRecursive(IHardware hw)
    {
        hw.Update();
        foreach (var sub in hw.SubHardware)
        {
            UpdateHardwareRecursive(sub);
        }
    }

    private void IndexFanControls()
    {
        _fanControls.Clear();
        _friendlyNames.Clear();
        if (_computer is null) return;

        foreach (var hw in _computer.Hardware)
        {
            IndexControlsRecursive(hw);
        }
    }

    private void IndexControlsRecursive(IHardware hw)
    {
        foreach (var s in hw.Sensors)
        {
            if (s.SensorType == SensorType.Control && s.Control is not null)
            {
                var id = s.Identifier.ToString();
                _fanControls[id] = s.Control;
                _friendlyNames[id] = MapFriendlyHeaderName(s.Name, _isAsusB550Board, hw.HardwareType);
            }
        }

        foreach (var sub in hw.SubHardware)
        {
            IndexControlsRecursive(sub);
        }
    }

    private void CollectHardware(
        IHardware hw,
        Dictionary<string, double> temps,
        Dictionary<string, double> loads,
        Dictionary<string, int> rpms,
        Dictionary<string, double> duties,
        List<TemperatureSensorInfo> tempSensors,
        List<FanChannelInfo> fanChannels)
    {
        var group = hw.HardwareType switch
        {
            HardwareType.Cpu => "CPU",
            HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel => "GPU",
            HardwareType.Motherboard or HardwareType.SuperIO => "Motherboard",
            _ => hw.HardwareType.ToString()
        };
        var loadTotalKey = $"{group.ToLowerInvariant()}:total";
        var hasExactTotalLoad = false;

        List<ISensor>? fanSensors = null;
        List<(ISensor Sensor, string Id)>? controlSensors = null;

        foreach (var s in hw.Sensors)
        {
            if (s.SensorType == SensorType.Fan)
            {
                (fanSensors ??= new List<ISensor>()).Add(s);
            }
            else if (s.SensorType == SensorType.Control)
            {
                var ctrlId = s.Identifier.ToString();
                (controlSensors ??= new List<(ISensor, string)>()).Add((s, ctrlId));
                if (s.Value.HasValue && float.IsFinite(s.Value.Value))
                {
                    duties[ctrlId] = Math.Clamp((double)s.Value.Value, 0.0, 100.0);
                }
                continue;
            }

            if (!s.Value.HasValue || !float.IsFinite(s.Value.Value)) continue;
            var val = (double)s.Value.Value;

            switch (s.SensorType)
            {
                case SensorType.Temperature:
                    var tempId = s.Identifier.ToString();
                    temps[tempId] = val;
                    tempSensors.Add(new TemperatureSensorInfo(tempId, $"{hw.Name} · {s.Name}", group, val));
                    break;
                case SensorType.Load:
                    if (hw.HardwareType == HardwareType.Cpu)
                    {
                        // Only use "CPU Total" for aggregate CPU load — never per-core peaks ("CPU Core #1..N").
                        if (s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                        {
                            loads[s.Identifier.ToString()] = val;
                            loads[loadTotalKey] = val;
                            hasExactTotalLoad = true;
                        }
                    }
                    else if (hw.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel)
                    {
                        if (s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                        {
                            loads[s.Identifier.ToString()] = val;
                            if (!hasExactTotalLoad)
                            {
                                loads[loadTotalKey] = val;
                                hasExactTotalLoad = s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase);
                            }
                        }
                    }
                    else if (s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                    {
                        loads[s.Identifier.ToString()] = val;
                        loads[loadTotalKey] = val;
                    }
                    break;
                case SensorType.Fan:
                    rpms[s.Identifier.ToString()] = Math.Max(0, (int)Math.Round(val));
                    break;
            }
        }

        if (controlSensors is not null)
        {
            for (var i = 0; i < controlSensors.Count; i++)
            {
                var (ctrl, id) = controlSensors[i];
                ISensor? matchingFan = null;
                if (fanSensors is not null)
                {
                    for (var j = 0; j < fanSensors.Count; j++)
                    {
                        if (fanSensors[j].Index == ctrl.Index)
                        {
                            matchingFan = fanSensors[j];
                            break;
                        }
                    }
                }

                int? rpm = matchingFan?.Value is { } fv && float.IsFinite(fv)
                    ? Math.Max(0, (int)Math.Round(fv))
                    : null;
                double? ctrlDuty = ctrl.Value is { } cv && float.IsFinite(cv)
                    ? Math.Clamp((double)cv, 0.0, 100.0)
                    : null;
                var friendly = _friendlyNames.GetValueOrDefault(id, MapFriendlyHeaderName(ctrl.Name, _isAsusB550Board, hw.HardwareType));
                var isPump = friendly.Contains("Pump", StringComparison.OrdinalIgnoreCase) ||
                             friendly.Contains("Water", StringComparison.OrdinalIgnoreCase) ||
                             friendly.Contains("AIO", StringComparison.OrdinalIgnoreCase);
                var isCpu = !isPump && friendly.Contains("CPU", StringComparison.OrdinalIgnoreCase);
                var recommendedFloor = isPump ? 40.0 : (isCpu ? 25.0 : _defaultMinFloorPercent);

                fanChannels.Add(new FanChannelInfo(
                    ControlId: id,
                    HardwareName: friendly,
                    ChipName: hw.Name,
                    CurrentRpm: rpm,
                    CurrentDutyPercent: ctrlDuty,
                    SupportsControl: ctrl.Control is not null,
                    RecommendedMinFloorPercent: recommendedFloor));
            }
        }

        foreach (var sub in hw.SubHardware)
        {
            CollectHardware(sub, temps, loads, rpms, duties, tempSensors, fanChannels);
        }
    }

    private static bool DetectAsusB550Board(Computer computer)
    {
        foreach (var hw in computer.Hardware)
        {
            if (hw.HardwareType == HardwareType.Motherboard &&
                hw.Name.Contains("B550-F", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static string MapFriendlyHeaderName(string raw, bool isAsusB550Board, HardwareType hardwareType)
    {
        if (!isAsusB550Board || hardwareType is not (HardwareType.Motherboard or HardwareType.SuperIO))
        {
            return raw.Trim();
        }

        return raw.Trim() switch
        {
            "Fan #1" => "System Fan #1",
            "Fan #2" => "CPU Fan",
            "Fan #3" => "System Fan #2",
            "Fan #4" => "System Fan #3",
            "Fan #5" => "Chassis Fan #4",
            "Fan #6" => "AIO / Aux",
            "Fan #7" => "Water Pump",
            _ => raw.Trim()
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
        }

        // Restore software-controlled fans BEFORE marking _disposed / closing _computer.
        RestoreAllDefaults();

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _computer?.Close(); } catch { }
            _computer = null;
            _fanControls.Clear();
            _friendlyNames.Clear();
            _softwareControlledIds.Clear();
            _isAvailable = false;
        }
    }
}

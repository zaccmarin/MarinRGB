using LibreHardwareMonitor.Hardware;
using MarinRGB.Abstractions.Contracts;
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
            new LibreHardwareMonitorHost(sp.GetRequiredService<IBusLockProvider>()));
        services.AddSingleton<ITelemetryProvider>(sp => sp.GetRequiredService<LibreHardwareMonitorHost>());
        services.AddSingleton<IFanControlProvider>(sp => sp.GetRequiredService<LibreHardwareMonitorHost>());
    }
}

public sealed class LibreHardwareMonitorHost : ITelemetryProvider, IFanControlProvider
{
    private const string IsaMutexName = @"Global\Access_ISABUS.HTP.Method";
    private readonly IBusLockProvider _busLocks;
    private readonly object _gate = new();
    private Computer? _computer;
    private readonly Dictionary<string, IControl> _fanControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _friendlyNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _isAsusB550Board;
    private bool _initialized;
    private bool _disposed;

    public string ModuleId => LibreHardwareMonitorModule.Id;
    public string DisplayName => "LibreHardwareMonitor (PawnIO)";
    public bool IsAvailable { get; private set; }
    public DeviceFailureKind FailureKind { get; private set; } = DeviceFailureKind.None;
    public string? StatusMessage { get; private set; } = "Not initialized";

    public LibreHardwareMonitorHost(IBusLockProvider busLocks)
    {
        _busLocks = busLocks;
    }

    public void Initialize()
    {
        lock (_gate)
        {
            if (_initialized || _disposed) return;
            _initialized = true;

            if (!ProcessPrivilege.IsProcessElevated())
            {
                IsAvailable = false;
                FailureKind = DeviceFailureKind.AccessDenied;
                StatusMessage = "Administrator required for PawnIO Super I/O fan control.";
                return;
            }

            try
            {
                using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(500));
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsMemoryEnabled = false,
                    IsNetworkEnabled = false,
                    IsStorageEnabled = false
                };
                _computer.Open();
                UpdateAllHardware();
                _isAsusB550Board = DetectAsusB550Board(_computer);
                IndexFanControls();

                IsAvailable = true;
                FailureKind = DeviceFailureKind.None;
                StatusMessage = _fanControls.Count > 0
                    ? $"Online · {_fanControls.Count} controllable fan header(s)"
                    : "Telemetry online · No PWM headers exposed (check PawnIO driver)";
            }
            catch (Exception ex)
            {
                IsAvailable = false;
                FailureKind = DeviceFailureKind.MissingSdk;
                StatusMessage = $"PawnIO / LHM init failed: {ex.Message}";
            }
        }
    }

    public TelemetrySnapshot Poll()
    {
        lock (_gate)
        {
            if (!IsAvailable || _computer is null || _disposed)
            {
                return TelemetrySnapshot.Empty(StatusMessage);
            }

            using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(350));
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

            return new TelemetrySnapshot(
                DateTimeOffset.UtcNow,
                temps,
                loads,
                rpms,
                duties,
                tempSensors,
                fanChannels,
                true,
                StatusMessage);
        }
    }

    public IReadOnlyList<FanChannelInfo> GetChannels()
    {
        var snap = Poll();
        return snap.FanChannels;
    }

    public void SetDutyPercent(string controlId, double dutyPercent)
    {
        lock (_gate)
        {
            if (!IsAvailable || _disposed || !_fanControls.TryGetValue(controlId, out var control))
            {
                return;
            }
            using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(250));
            control.SetSoftware((float)Math.Clamp(dutyPercent, 0.0, 100.0));
        }
    }

    public IReadOnlyList<(string ControlId, Exception Error)> SetDutiesBatch(
        IReadOnlyList<(string ControlId, double DutyPercent)> updates)
    {
        if (updates.Count == 0) return Array.Empty<(string, Exception)>();

        lock (_gate)
        {
            if (!IsAvailable || _disposed)
            {
                return Array.Empty<(string, Exception)>();
            }

            List<(string, Exception)>? errors = null;
            using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(350));

            for (var i = 0; i < updates.Count; i++)
            {
                var (controlId, dutyPercent) = updates[i];
                if (!_fanControls.TryGetValue(controlId, out var control))
                {
                    continue;
                }

                try
                {
                    control.SetSoftware((float)Math.Clamp(dutyPercent, 0.0, 100.0));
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
            if (!_fanControls.TryGetValue(controlId, out var control))
            {
                return;
            }
            try
            {
                using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(250));
                control.SetDefault();
            }
            catch { }
        }
    }

    public void RestoreAllDefaults()
    {
        lock (_gate)
        {
            if (_fanControls.Count == 0) return;
            try
            {
                using var _ = _busLocks.Acquire(BusLockScope.GlobalNamedMutex, IsaMutexName, TimeSpan.FromMilliseconds(500));
                foreach (var control in _fanControls.Values)
                {
                    try { control.SetDefault(); } catch { }
                }
            }
            catch { }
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
                _friendlyNames[id] = MapFriendlyHeaderName(s.Name, _isAsusB550Board);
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
                if (s.Value.HasValue)
                {
                    duties[ctrlId] = s.Value.Value;
                }
                continue;
            }

            if (!s.Value.HasValue) continue;
            var val = (double)s.Value.Value;

            switch (s.SensorType)
            {
                case SensorType.Temperature:
                    var tempId = s.Identifier.ToString();
                    temps[tempId] = val;
                    tempSensors.Add(new TemperatureSensorInfo(tempId, $"{hw.Name} · {s.Name}", group, val));
                    break;
                case SensorType.Load:
                    if (s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        loads[s.Identifier.ToString()] = val;
                        loads[loadTotalKey] = Math.Max(loads.GetValueOrDefault(loadTotalKey, 0), val);
                    }
                    break;
                case SensorType.Fan:
                    rpms[s.Identifier.ToString()] = (int)Math.Round(val);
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
                    matchingFan ??= i < fanSensors.Count ? fanSensors[i] : null;
                }

                var rpm = matchingFan?.Value is { } fv ? (int?)Math.Round(fv) : null;
                var friendly = _friendlyNames.GetValueOrDefault(id, MapFriendlyHeaderName(ctrl.Name, _isAsusB550Board));
                var isPump = friendly.Contains("Pump", StringComparison.OrdinalIgnoreCase) ||
                             friendly.Contains("AIO", StringComparison.OrdinalIgnoreCase);

                fanChannels.Add(new FanChannelInfo(
                    ControlId: id,
                    HardwareName: friendly,
                    ChipName: hw.Name,
                    CurrentRpm: rpm,
                    CurrentDutyPercent: ctrl.Value,
                    SupportsControl: ctrl.Control is not null,
                    RecommendedMinFloorPercent: isPump ? 40.0 : 20.0));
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

    private static string MapFriendlyHeaderName(string raw, bool isAsusB550Board)
    {
        if (!isAsusB550Board)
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
            _disposed = true;
        }

        RestoreAllDefaults();

        lock (_gate)
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
            _fanControls.Clear();
            IsAvailable = false;
        }
    }
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.App.Converters;
using MarinRGB.Core.Cooling;

namespace MarinRGB.App.ViewModels;

public sealed partial class FanHeaderRowViewModel : ObservableObject
{
    private bool _suppressEnabledEvent;

    public string ControlId { get; }
    public string HardwareName { get; }
    public string ChipName { get; }

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private int _currentRpm;
    [ObservableProperty] private double _currentDutyPercent;
    [ObservableProperty] private double _targetDutyPercent;
    [ObservableProperty] private string _sourceTag = "Max (CPU, GPU)";
    [ObservableProperty] private double _sourceTempC;
    [ObservableProperty] private FanControlMode _mode = FanControlMode.Curve;
    [ObservableProperty] private bool _isBiosAuto;
    [ObservableProperty] private bool _isSelected;

    public string ModeBadge => Mode switch
    {
        FanControlMode.Curve => "Curve",
        FanControlMode.Fixed => "Fixed",
        FanControlMode.BiosAuto => "BIOS",
        _ => "Auto"
    };

    public string SourceReadout => SourceTempC > 0 ? $"{SourceTag} · {SourceTempC:0}°C" : SourceTag;
    public double DisplayedDutyPercent => IsBiosAuto ? CurrentDutyPercent : TargetDutyPercent;

    public event Action<FanHeaderRowViewModel, bool>? EnabledChanged;

    public FanHeaderRowViewModel(string controlId, string hardwareName, string chipName, string displayName)
    {
        ControlId = controlId;
        HardwareName = hardwareName;
        ChipName = chipName;
        DisplayName = displayName;
    }

    public void SetEnabledSilent(bool value)
    {
        _suppressEnabledEvent = true;
        Enabled = value;
        _suppressEnabledEvent = false;
    }

    partial void OnEnabledChanged(bool value)
    {
        if (!_suppressEnabledEvent)
        {
            EnabledChanged?.Invoke(this, value);
        }
    }

    partial void OnModeChanged(FanControlMode value) => OnPropertyChanged(nameof(ModeBadge));
    partial void OnSourceTagChanged(string value) => OnPropertyChanged(nameof(SourceReadout));
    partial void OnSourceTempCChanged(double value) => OnPropertyChanged(nameof(SourceReadout));
    partial void OnCurrentDutyPercentChanged(double value) => OnPropertyChanged(nameof(DisplayedDutyPercent));
    partial void OnTargetDutyPercentChanged(double value) => OnPropertyChanged(nameof(DisplayedDutyPercent));
    partial void OnIsBiosAutoChanged(bool value) => OnPropertyChanged(nameof(DisplayedDutyPercent));

    public void PushRpmSample(int rpm)
    {
        CurrentRpm = rpm;
    }
}

public sealed record SensorChoice(string SensorId, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class CoolingViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly AppSettings _settings;
    private readonly Action _saveProfile;
    private readonly Dictionary<string, double> _recommendedFloors = new(StringComparer.OrdinalIgnoreCase);
    private AppProfile _profile;
    private bool _loadingEditor;

    private readonly List<double> _cpuHistory = new();
    private readonly List<double> _gpuHistory = new();

    public ObservableCollection<FanHeaderRowViewModel> Headers { get; } = new();
    public ObservableCollection<FanHeaderRowViewModel> VisibleHeaders { get; } = new();
    public ObservableCollection<SensorChoice> SensorChoices { get; } = new();
    public ObservableCollection<CurvePoint> EditorPoints { get; } = new();

    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private bool _needsElevation;
    [ObservableProperty] private bool _needsPawnIoInstall;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusBanner = string.Empty;
    [ObservableProperty] private bool _showUnusedHeaders;
    [ObservableProperty] private bool _hasVisibleHeaders;

    [ObservableProperty] private bool _isAdvancedMode;
    [ObservableProperty] private CoolingPresetMode _activePreset = CoolingPresetMode.Balanced;
    [ObservableProperty] private string _activePresetDescription = CoolingPresetBuilder.DescribePreset(CoolingPresetMode.Balanced);
    [ObservableProperty] private string _activeFansSummaryText = "Waiting for fan sensors...";
    [ObservableProperty] private string _presetStatusNotice = string.Empty;

    [ObservableProperty] private string _cpuTempText = "-- °C";
    [ObservableProperty] private string _cpuLoadText = "-- % load";
    [ObservableProperty] private IReadOnlyList<double> _cpuSparkline = Array.Empty<double>();
    [ObservableProperty] private string _gpuTempText = "-- °C";
    [ObservableProperty] private string _gpuHotspotText = string.Empty;
    [ObservableProperty] private string _gpuLoadText = "-- % load";
    [ObservableProperty] private IReadOnlyList<double> _gpuSparkline = Array.Empty<double>();
    [ObservableProperty] private string _mbTempText = "-- °C";

    [ObservableProperty] private FanHeaderRowViewModel? _selectedHeader;
    [ObservableProperty] private string _editorAlias = string.Empty;
    [ObservableProperty] private string _editorSubtitle = string.Empty;
    [ObservableProperty] private FanControlMode _editorMode = FanControlMode.Curve;
    [ObservableProperty] private SensorChoice? _selectedSensor;
    [ObservableProperty] private double _editorFixedDuty = 50;
    [ObservableProperty] private double _editorHysteresis = 2.0;
    [ObservableProperty] private double _editorStepUp = 8.0;
    [ObservableProperty] private double _editorStepDown = 4.0;
    [ObservableProperty] private double _editorSafetyFloor = 20.0;
    [ObservableProperty] private double _editorLiveTempC;
    [ObservableProperty] private double _editorTargetDuty;
    [ObservableProperty] private int _editorActualRpm;
    [ObservableProperty] private bool _isCurveMode = true;
    [ObservableProperty] private bool _isFixedMode;
    [ObservableProperty] private bool _hasSelectedHeader;

    public string ActivePresetLabel => FriendlyModeNameConverter.Format(ActivePreset);
    public string ModeToggleLabel => IsAdvancedMode ? "Simple Mode" : "Advanced Mode";
    public string PageSubtitle => IsAdvancedMode
        ? "Per-header fan curves and sensor bindings"
        : string.Empty;

    public bool IsQuietPreset => ActivePreset == CoolingPresetMode.Quiet;
    public bool IsBalancedPreset => ActivePreset == CoolingPresetMode.Balanced;
    public bool IsPerformancePreset => ActivePreset == CoolingPresetMode.Performance;
    public bool IsCustomPreset => ActivePreset == CoolingPresetMode.Custom;
    public bool IsBiosAutoPreset => ActivePreset == CoolingPresetMode.BiosAuto;

    public CoolingViewModel(CompositionResult comp, AppProfile profile, AppSettings settings, Action saveProfile)
    {
        _comp = comp;
        _profile = profile;
        _settings = settings;
        _saveProfile = saveProfile;
        _isAdvancedMode = settings.PreferAdvancedCooling;
        NeedsElevation = !ProcessPrivilege.IsProcessElevated();
        SensorChoices.Add(new SensorChoice(CoolingEngine.VirtualMaxCpuGpuId, "Max (CPU, GPU)"));

        ActivePreset = CoolingPresetBuilder.InferPresetMode(profile);
        ActivePresetDescription = CoolingPresetBuilder.DescribePreset(ActivePreset);
    }

    public void AttachProfile(AppProfile profile)
    {
        _profile = profile;
        ActivePreset = CoolingPresetBuilder.InferPresetMode(profile);
        ActivePresetDescription = CoolingPresetBuilder.DescribePreset(ActivePreset);
        _comp.CoolingEngine.ApplyConfigs(_profile.FanCurves);

        foreach (var row in Headers)
        {
            if (_profile.FanCurves.TryGetValue(row.ControlId, out var cfg))
            {
                row.DisplayName = string.IsNullOrWhiteSpace(cfg.Alias) ? row.HardwareName : cfg.Alias!;
                row.Mode = !cfg.Enabled ? FanControlMode.BiosAuto : cfg.Mode;
                row.IsBiosAuto = !cfg.Enabled || cfg.Mode == FanControlMode.BiosAuto;
                row.SetEnabledSilent(!row.IsBiosAuto);
            }
            else
            {
                row.Mode = FanControlMode.BiosAuto;
                row.IsBiosAuto = true;
                row.SetEnabledSilent(false);
            }
        }

        UpdateActiveFansSummary();
        LoadSelectedIntoEditor();
    }

    public void UpdateTelemetry(TelemetrySnapshot snap)
    {
        IsAvailable = _comp.CoolingEngine.IsFanControlAvailable;
        NeedsPawnIoInstall = !IsAvailable && !NeedsElevation && _comp.CoolingEngine.FanFailureKind == DeviceFailureKind.MissingSdk;
        StatusBanner = IsAvailable ? string.Empty : _comp.CoolingEngine.FanStatusMessage ?? "Fan control is currently unavailable.";

        if (!snap.IsAvailable) return;

        foreach (var s in snap.TemperatureSensors)
        {
            if (!SensorChoices.Any(c => c.SensorId.Equals(s.SensorId, StringComparison.OrdinalIgnoreCase)))
            {
                SensorChoices.Add(new SensorChoice(s.SensorId, s.DisplayName));
            }
        }

        // Update telemetry readouts
        var cpu = snap.TemperatureSensors.FirstOrDefault(s => s.Group == "CPU");
        if (cpu is not null)
        {
            CpuTempText = $"{cpu.CurrentTempC:0.0} °C";
            _cpuHistory.Add(cpu.CurrentTempC);
            if (_cpuHistory.Count > 45) _cpuHistory.RemoveAt(0);
            CpuSparkline = _cpuHistory.ToArray();
        }
        if (snap.LoadsPercent.TryGetValue("cpu:total", out var cpuLoad))
        {
            CpuLoadText = $"{cpuLoad:0}% load";
        }

        var gpu = snap.TemperatureSensors.FirstOrDefault(s => s.Group == "GPU" && !s.DisplayName.Contains("Hot", StringComparison.OrdinalIgnoreCase));
        var gpuHot = snap.TemperatureSensors.FirstOrDefault(s => s.Group == "GPU" && s.DisplayName.Contains("Hot", StringComparison.OrdinalIgnoreCase));
        if (gpu is not null)
        {
            GpuTempText = $"{gpu.CurrentTempC:0.0} °C";
            _gpuHistory.Add(gpu.CurrentTempC);
            if (_gpuHistory.Count > 45) _gpuHistory.RemoveAt(0);
            GpuSparkline = _gpuHistory.ToArray();
        }
        if (gpuHot is not null)
        {
            GpuHotspotText = $"Hotspot {gpuHot.CurrentTempC:0.0}°C";
        }
        if (snap.LoadsPercent.TryGetValue("gpu:total", out var gpuLoad))
        {
            GpuLoadText = $"{gpuLoad:0}% load";
        }

        var mb = snap.TemperatureSensors.FirstOrDefault(s => s.Group == "Motherboard");
        if (mb is not null)
        {
            MbTempText = $"{mb.CurrentTempC:0.0} °C";
        }

        // Sync fan header rows with smart per-header default sensors
        var targets = _comp.CoolingEngine.TargetDutiesPercent;
        var profileChanged = false;

        foreach (var ch in snap.FanChannels)
        {
            _recommendedFloors[ch.ControlId] = ch.RecommendedMinFloorPercent;

            var row = Headers.FirstOrDefault(h => h.ControlId.Equals(ch.ControlId, StringComparison.OrdinalIgnoreCase));
            if (!_profile.FanCurves.TryGetValue(ch.ControlId, out var cfg))
            {
                var defaultSensorId = PickDefaultSensorForHeader(ch.HardwareName, cpu, gpu, mb);
                cfg = new FanCurveConfig
                {
                    ControlId = ch.ControlId,
                    HardwareName = ch.HardwareName,
                    Alias = ch.HardwareName,
                    Enabled = true,
                    Mode = FanControlMode.Curve,
                    SensorId = defaultSensorId,
                    MinSafetyFloorPercent = ch.RecommendedMinFloorPercent
                };

                if (ActivePreset is CoolingPresetMode.Quiet or CoolingPresetMode.Balanced or CoolingPresetMode.Performance or CoolingPresetMode.BiosAuto)
                {
                    CoolingPresetBuilder.ApplyPreset(cfg, ActivePreset, ch.RecommendedMinFloorPercent);
                }

                _profile.FanCurves[ch.ControlId] = cfg;
                profileChanged = true;
            }

            if (row is null)
            {
                row = new FanHeaderRowViewModel(ch.ControlId, ch.HardwareName, ch.ChipName, string.IsNullOrWhiteSpace(cfg.Alias) ? ch.HardwareName : cfg.Alias!);
                row.SetEnabledSilent(cfg.Enabled && cfg.Mode != FanControlMode.BiosAuto);
                row.EnabledChanged += (item, on) =>
                {
                    if (_profile.FanCurves.TryGetValue(item.ControlId, out var fc))
                    {
                        fc.Enabled = on;
                        fc.Mode = on ? (fc.Mode == FanControlMode.BiosAuto ? FanControlMode.Curve : fc.Mode) : FanControlMode.BiosAuto;
                        item.Mode = fc.Mode;
                        item.IsBiosAuto = !on;
                        MarkPresetCustom();
                        _comp.CoolingEngine.UpdateSingleConfig(fc);
                        _saveProfile();
                        UpdateActiveFansSummary();
                        if (ReferenceEquals(SelectedHeader, item))
                        {
                            LoadSelectedIntoEditor();
                        }
                    }
                };
                Headers.Add(row);
            }

            if (ch.CurrentRpm.HasValue) row.PushRpmSample(ch.CurrentRpm.Value);
            row.CurrentDutyPercent = ch.CurrentDutyPercent ?? 0;
            row.TargetDutyPercent = targets.TryGetValue(ch.ControlId, out var td) ? td : (ch.CurrentDutyPercent ?? 0);
            row.Mode = !cfg.Enabled ? FanControlMode.BiosAuto : cfg.Mode;
            row.IsBiosAuto = !cfg.Enabled || cfg.Mode == FanControlMode.BiosAuto;
            row.SourceTag = FormatShortSensorLabel(cfg.SensorId, snap);
            row.SourceTempC = snap.TemperaturesC.TryGetValue(cfg.SensorId, out var st) ? st : 0;
        }

        if (profileChanged)
        {
            _comp.CoolingEngine.ApplyConfigs(_profile.FanCurves);
        }

        RebuildVisibleHeaders();
        UpdateActiveFansSummary();

        if (SelectedHeader is null)
        {
            var initial = VisibleHeaders.FirstOrDefault();
            if (initial is not null)
            {
                SelectedHeader = initial;
            }
        }

        if (SelectedHeader is not null)
        {
            EditorActualRpm = SelectedHeader.CurrentRpm;
            EditorTargetDuty = SelectedHeader.DisplayedDutyPercent;
            EditorLiveTempC = SelectedHeader.SourceTempC;
        }
    }

    private void UpdateActiveFansSummary()
    {
        var activeCount = Headers.Count(h => h.CurrentRpm > 0);
        if (Headers.Count == 0)
        {
            ActiveFansSummaryText = IsAvailable
                ? "No motherboard fan headers reported yet."
                : "Enable fan control to adjust speeds automatically.";
            return;
        }

        var controlled = Headers.Count(h => !h.IsBiosAuto && (h.CurrentRpm > 0 || activeCount == 0));
        var displayCount = activeCount > 0 ? activeCount : Headers.Count;
        ActiveFansSummaryText = ActivePreset == CoolingPresetMode.BiosAuto
            ? $"{displayCount} fan headers on motherboard BIOS Auto"
            : $"{controlled}/{displayCount} fan headers active · Minimum safety floors enforced";
    }

    [RelayCommand]
    private void ToggleAdvancedMode()
    {
        IsAdvancedMode = !IsAdvancedMode;
    }

    [RelayCommand]
    private void OpenHeaderInAdvanced(FanHeaderRowViewModel? header)
    {
        if (header is not null)
        {
            SelectedHeader = header;
        }
        IsAdvancedMode = true;
    }

    [RelayCommand]
    private void SelectCoolingPreset(string? presetName)
    {
        if (!Enum.TryParse<CoolingPresetMode>(presetName, ignoreCase: true, out var preset))
        {
            return;
        }

        if (preset == CoolingPresetMode.Custom)
        {
            ActivePreset = CoolingPresetMode.Custom;
            _profile.CoolingPreset = CoolingPresetMode.Custom;
            _saveProfile();
            IsAdvancedMode = true;
            PresetStatusNotice = "Switched to Advanced Mode for per-fan custom curves.";
            return;
        }

        ApplyPresetToAllHeaders(preset);
    }

    private void ApplyPresetToAllHeaders(CoolingPresetMode preset)
    {
        foreach (var cfg in _profile.FanCurves.Values)
        {
            _recommendedFloors.TryGetValue(cfg.ControlId, out var recFloor);
            CoolingPresetBuilder.ApplyPreset(cfg, preset, recFloor > 0 ? recFloor : null);
        }

        foreach (var row in Headers)
        {
            if (_profile.FanCurves.TryGetValue(row.ControlId, out var cfg))
            {
                row.Mode = !cfg.Enabled ? FanControlMode.BiosAuto : cfg.Mode;
                row.IsBiosAuto = !cfg.Enabled || cfg.Mode == FanControlMode.BiosAuto;
                row.SetEnabledSilent(!row.IsBiosAuto);
            }
        }

        ActivePreset = preset;
        _profile.CoolingPreset = preset;
        _comp.CoolingEngine.ApplyConfigs(_profile.FanCurves);
        _saveProfile();
        LoadSelectedIntoEditor();
        UpdateActiveFansSummary();

        var fanCount = Headers.Count(h => h.CurrentRpm > 0);
        var countText = fanCount > 0 ? $" across {fanCount} active fan(s)" : string.Empty;
        PresetStatusNotice = $"{ActivePresetLabel} cooling applied{countText}.";
    }

    private void MarkPresetCustom()
    {
        if (ActivePreset == CoolingPresetMode.Custom) return;
        ActivePreset = CoolingPresetMode.Custom;
        _profile.CoolingPreset = CoolingPresetMode.Custom;
    }

    partial void OnIsAdvancedModeChanged(bool value)
    {
        OnPropertyChanged(nameof(ModeToggleLabel));
        OnPropertyChanged(nameof(PageSubtitle));
        _settings.PreferAdvancedCooling = value;
        _comp.ProfileStore.SaveSettings(_settings);
    }

    partial void OnActivePresetChanged(CoolingPresetMode value)
    {
        ActivePresetDescription = CoolingPresetBuilder.DescribePreset(value);
        OnPropertyChanged(nameof(ActivePresetLabel));
        OnPropertyChanged(nameof(IsQuietPreset));
        OnPropertyChanged(nameof(IsBalancedPreset));
        OnPropertyChanged(nameof(IsPerformancePreset));
        OnPropertyChanged(nameof(IsCustomPreset));
        OnPropertyChanged(nameof(IsBiosAutoPreset));
        UpdateActiveFansSummary();
    }

    private static string PickDefaultSensorForHeader(
        string hardwareName,
        TemperatureSensorInfo? cpu,
        TemperatureSensorInfo? gpu,
        TemperatureSensorInfo? mb)
    {
        var lower = hardwareName.ToLowerInvariant();
        if (cpu is not null && (lower.Contains("cpu") || lower.Contains("pump") || lower.Contains("aio") || lower.Contains("water")))
        {
            return cpu.SensorId;
        }
        if (gpu is not null && (lower.Contains("gpu") || lower.Contains("#2")))
        {
            return gpu.SensorId;
        }
        if (mb is not null && (lower.Contains("vrm") || lower.Contains("chipset") || lower.Contains("#3")))
        {
            return mb.SensorId;
        }
        return CoolingEngine.VirtualMaxCpuGpuId;
    }

    private string FormatShortSensorLabel(string sensorId, TelemetrySnapshot snap)
    {
        if (sensorId.Equals(CoolingEngine.VirtualMaxCpuGpuId, StringComparison.OrdinalIgnoreCase))
        {
            return "Max (CPU, GPU)";
        }

        var sensor = snap.TemperatureSensors.FirstOrDefault(s => s.SensorId.Equals(sensorId, StringComparison.OrdinalIgnoreCase));
        if (sensor is not null)
        {
            return sensor.Group switch
            {
                "CPU" => "CPU",
                "GPU" => sensor.DisplayName.Contains("Hot", StringComparison.OrdinalIgnoreCase) ? "GPU Hotspot" : "GPU",
                "Motherboard" => "Motherboard",
                _ => sensor.DisplayName
            };
        }

        return SensorChoices.FirstOrDefault(s => s.SensorId.Equals(sensorId, StringComparison.OrdinalIgnoreCase))?.Label ?? "Sensor";
    }

    partial void OnShowUnusedHeadersChanged(bool value) => RebuildVisibleHeaders();

    private void RebuildVisibleHeaders()
    {
        var desired = Headers
            .Where(h => ShowUnusedHeaders || h.CurrentRpm > 0 || ReferenceEquals(h, SelectedHeader))
            .ToList();

        HasVisibleHeaders = desired.Count > 0;

        if (desired.Count == VisibleHeaders.Count && !desired.Where((t, i) => !ReferenceEquals(t, VisibleHeaders[i])).Any())
        {
            return;
        }

        VisibleHeaders.Clear();
        foreach (var h in desired)
        {
            VisibleHeaders.Add(h);
        }
    }

    private void UpdateSelectedFlags()
    {
        foreach (var h in Headers)
        {
            h.IsSelected = ReferenceEquals(h, SelectedHeader);
        }
        HasSelectedHeader = SelectedHeader is not null;
    }

    public void CommitCurvePoints()
    {
        if (_loadingEditor || SelectedHeader is null) return;
        if (!_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg)) return;
        cfg.Points = EditorPoints.OrderBy(p => p.TempC).ToList();
        MarkPresetCustom();
        _comp.CoolingEngine.UpdateSingleConfig(cfg);
        _saveProfile();
    }

    [RelayCommand]
    private void SelectHeader(FanHeaderRowViewModel? row)
    {
        if (row is null) return;
        SelectedHeader = row;
    }

    partial void OnSelectedHeaderChanged(FanHeaderRowViewModel? value)
    {
        UpdateSelectedFlags();
        LoadSelectedIntoEditor();
    }

    [RelayCommand]
    private void ResetSelectedToBios()
    {
        if (SelectedHeader is null) return;
        if (!_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg)) return;
        cfg.Mode = FanControlMode.BiosAuto;
        cfg.Enabled = false;
        SelectedHeader.Mode = FanControlMode.BiosAuto;
        SelectedHeader.IsBiosAuto = true;
        SelectedHeader.SetEnabledSilent(false);
        MarkPresetCustom();
        _comp.CoolingEngine.UpdateSingleConfig(cfg);
        _saveProfile();
        UpdateActiveFansSummary();
        LoadSelectedIntoEditor();
    }

    [RelayCommand]
    private void RestoreAllToBiosAuto()
    {
        var confirm = System.Windows.MessageBox.Show(
            "Restore all fan headers to your motherboard's BIOS automatic control?\n\nYour custom fan curves will be switched to BIOS Auto.",
            "Reset All Fans to BIOS",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        foreach (var cfg in _profile.FanCurves.Values)
        {
            cfg.Mode = FanControlMode.BiosAuto;
            cfg.Enabled = false;
        }
        foreach (var row in Headers)
        {
            row.Mode = FanControlMode.BiosAuto;
            row.IsBiosAuto = true;
            row.SetEnabledSilent(false);
        }
        ActivePreset = CoolingPresetMode.BiosAuto;
        _profile.CoolingPreset = CoolingPresetMode.BiosAuto;
        _comp.CoolingEngine.RestoreAllToBiosAuto();
        _saveProfile();
        UpdateActiveFansSummary();
        LoadSelectedIntoEditor();
        PresetStatusNotice = "Restored all fan headers to motherboard BIOS automatic control.";
    }

    [RelayCommand]
    private void InstallPawnIo()
    {
        _comp.PawnIoChecker.TryLaunchWingetInstall(out var msg);
        StatusBanner = msg;
    }

    [RelayCommand]
    private async Task EnableHighPriorityAndRelaunchAsync()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || IsBusy) return;

        IsBusy = true;
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var enabled = _comp.StartupManager.SetHighPriority(true, exe, alsoEnableAutoStart: true, out var m);
                return (enabled, m);
            });

            if (!ok)
            {
                StatusBanner = msg;
                return;
            }

            // Release the single-instance mutex BEFORE launching the elevated task so the new instance
            // acquires ownership cleanly instead of colliding with this exiting process.
            (System.Windows.Application.Current as App)?.ReleaseSingleInstanceForHandoff();

            var launched = await Task.Run(() => _comp.StartupManager.TryLaunchViaHighPriorityTask(exe));
            if (launched)
            {
                System.Windows.Application.Current.Shutdown();
                return;
            }

            StatusBanner = "High Priority task created, but automatic relaunch failed. Close and reopen MarinRGB to enable fan control.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RestartAsAdmin()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            (System.Windows.Application.Current as App)?.ReleaseSingleInstanceForHandoff();
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusBanner = $"Elevation cancelled: {ex.Message}";
        }
    }

    partial void OnEditorAliasChanged(string value)
    {
        if (_loadingEditor || SelectedHeader is null) return;
        SelectedHeader.DisplayName = value;
        if (_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg))
        {
            cfg.Alias = value;
            _saveProfile();
        }
    }

    partial void OnEditorModeChanged(FanControlMode value)
    {
        IsCurveMode = value == FanControlMode.Curve;
        IsFixedMode = value == FanControlMode.Fixed;
        if (_loadingEditor || SelectedHeader is null) return;
        if (_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg))
        {
            cfg.Mode = value;
            cfg.Enabled = value != FanControlMode.BiosAuto;
            SelectedHeader.Mode = value;
            SelectedHeader.IsBiosAuto = value == FanControlMode.BiosAuto;
            SelectedHeader.SetEnabledSilent(cfg.Enabled);
            MarkPresetCustom();
            _comp.CoolingEngine.UpdateSingleConfig(cfg);
            _saveProfile();
            UpdateActiveFansSummary();
        }
    }

    partial void OnSelectedSensorChanged(SensorChoice? value)
    {
        if (_loadingEditor || SelectedHeader is null || value is null) return;
        if (_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg))
        {
            cfg.SensorId = value.SensorId;
            _comp.CoolingEngine.UpdateSingleConfig(cfg);
            _saveProfile();
        }
    }

    partial void OnEditorFixedDutyChanged(double value)
    {
        if (_loadingEditor) return;
        var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 100.0) : 50.0;
        if (Math.Abs(clamped - value) > 1e-6)
        {
            EditorFixedDuty = clamped;
            return;
        }
        UpdateNumeric(c => c.FixedDutyPercent = clamped);
    }

    partial void OnEditorHysteresisChanged(double value)
    {
        if (_loadingEditor) return;
        var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 15.0) : 2.0;
        if (Math.Abs(clamped - value) > 1e-6)
        {
            EditorHysteresis = clamped;
            return;
        }
        UpdateNumeric(c => c.HysteresisC = clamped);
    }

    partial void OnEditorStepUpChanged(double value)
    {
        if (_loadingEditor) return;
        var clamped = double.IsFinite(value) ? Math.Clamp(value, 1.0, 100.0) : 8.0;
        if (Math.Abs(clamped - value) > 1e-6)
        {
            EditorStepUp = clamped;
            return;
        }
        UpdateNumeric(c => c.StepUpPercentPerSec = clamped);
    }

    partial void OnEditorStepDownChanged(double value)
    {
        if (_loadingEditor) return;
        var clamped = double.IsFinite(value) ? Math.Clamp(value, 1.0, 100.0) : 4.0;
        if (Math.Abs(clamped - value) > 1e-6)
        {
            EditorStepDown = clamped;
            return;
        }
        UpdateNumeric(c => c.StepDownPercentPerSec = clamped);
    }

    partial void OnEditorSafetyFloorChanged(double value)
    {
        if (_loadingEditor) return;
        var minAllowed = 0.0;
        if (SelectedHeader is not null)
        {
            if (_recommendedFloors.TryGetValue(SelectedHeader.ControlId, out var rec) && double.IsFinite(rec))
            {
                minAllowed = Math.Clamp(rec, 0.0, 100.0);
            }
            if (DefaultFanSafetyPolicy.IsPumpHeader(SelectedHeader.HardwareName) ||
                DefaultFanSafetyPolicy.IsPumpHeader(SelectedHeader.DisplayName))
            {
                minAllowed = Math.Max(minAllowed, DefaultFanSafetyPolicy.PumpHardFloorPercent);
            }
            else if (DefaultFanSafetyPolicy.IsCpuHeader(SelectedHeader.HardwareName) ||
                     DefaultFanSafetyPolicy.IsCpuHeader(SelectedHeader.DisplayName))
            {
                minAllowed = Math.Max(minAllowed, DefaultFanSafetyPolicy.CpuHardFloorPercent);
            }
        }

        var clamped = double.IsFinite(value) ? Math.Clamp(value, minAllowed, 100.0) : Math.Max(20.0, minAllowed);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            EditorSafetyFloor = clamped;
            return;
        }

        UpdateNumeric(c =>
        {
            c.MinSafetyFloorPercent = clamped;
            var lifted = false;
            for (var i = 0; i < EditorPoints.Count; i++)
            {
                if (EditorPoints[i].DutyPercent < clamped)
                {
                    EditorPoints[i] = new CurvePoint(EditorPoints[i].TempC, clamped);
                    lifted = true;
                }
            }
            if (lifted)
            {
                c.Points = EditorPoints.OrderBy(p => p.TempC).ToList();
            }
        });
    }

    private void UpdateNumeric(Action<FanCurveConfig> mutator)
    {
        if (_loadingEditor || SelectedHeader is null) return;
        if (_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg))
        {
            mutator(cfg);
            MarkPresetCustom();
            _comp.CoolingEngine.UpdateSingleConfig(cfg);
            _saveProfile();
        }
    }

    private void LoadSelectedIntoEditor()
    {
        if (SelectedHeader is null)
        {
            HasSelectedHeader = false;
            return;
        }
        if (!_profile.FanCurves.TryGetValue(SelectedHeader.ControlId, out var cfg)) return;

        _loadingEditor = true;
        HasSelectedHeader = true;
        EditorAlias = SelectedHeader.DisplayName;
        EditorSubtitle = $"Hardware header: {SelectedHeader.HardwareName} · {SelectedHeader.ChipName}";
        EditorMode = cfg.Mode;
        IsCurveMode = cfg.Mode == FanControlMode.Curve;
        IsFixedMode = cfg.Mode == FanControlMode.Fixed;
        SelectedSensor = SensorChoices.FirstOrDefault(s => s.SensorId.Equals(cfg.SensorId, StringComparison.OrdinalIgnoreCase))
                         ?? SensorChoices.FirstOrDefault();
        EditorFixedDuty = cfg.FixedDutyPercent;
        EditorHysteresis = cfg.HysteresisC;
        EditorStepUp = cfg.StepUpPercentPerSec;
        EditorStepDown = cfg.StepDownPercentPerSec;
        EditorSafetyFloor = cfg.MinSafetyFloorPercent;
        EditorLiveTempC = SelectedHeader.SourceTempC;
        EditorTargetDuty = SelectedHeader.DisplayedDutyPercent;
        EditorActualRpm = SelectedHeader.CurrentRpm;

        EditorPoints.Clear();
        foreach (var pt in cfg.Points.OrderBy(p => p.TempC))
        {
            EditorPoints.Add(pt);
        }
        _loadingEditor = false;
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.ViewModels;

public sealed partial class SetupDeviceCheckItem : ObservableObject
{
    public string DeviceId { get; }
    public string DisplayName { get; }
    public string Subtitle { get; }
    public bool SupportsHardwareSave { get; }
    [ObservableProperty] private bool _verified;

    public SetupDeviceCheckItem(string deviceId, string displayName, string subtitle, bool supportsHardwareSave)
    {
        DeviceId = deviceId;
        DisplayName = displayName;
        Subtitle = subtitle;
        SupportsHardwareSave = supportsHardwareSave;
    }
}

/// <summary>
/// 3-step First-Run Setup Wizard displayed as a modal popup on top of MainWindow:
/// 1. Device discovery summary (counts + detected hardware list)
/// 2. Uniform color sync test (set all devices to Red #E52521 and verify every device matches)
/// 3. Optional Save to Device Memory + Finish
/// </summary>
public sealed partial class FirstRunViewModel : ObservableObject
{
    private readonly LightingViewModel _lighting;
    private readonly CoolingViewModel _cooling;
    private readonly DiagnosticsViewModel _diagnostics;
    private readonly Func<AppProfile> _getCurrentProfile;
    private readonly Action<AppProfile> _restoreProfile;
    private readonly Action _onCompleted;
    private AppProfile? _profileSnapshot;
    private bool _modifiedProfileInWizard;

    public ObservableCollection<SetupDeviceCheckItem> DetectedDevices { get; } = new();

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private int _currentStep = 1;
    [ObservableProperty] private string _headlineText = "Welcome to MarinRGB";
    [ObservableProperty] private string _detectionSummaryText = string.Empty;
    [ObservableProperty] private string _conflictWarningText = string.Empty;
    [ObservableProperty] private string _activeTestColorHex = "#E52521";
    [ObservableProperty] private string _stepStatusText = string.Empty;
    [ObservableProperty] private bool _hasAppliedRedTest;

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool CanGoBack => CurrentStep > 1;
    public bool CanGoNext => CurrentStep < 3;
    public bool HasDetectedDevices => DetectedDevices.Count > 0;

    public FirstRunViewModel(
        LightingViewModel lighting,
        CoolingViewModel cooling,
        DiagnosticsViewModel diagnostics,
        Func<AppProfile> getCurrentProfile,
        Action<AppProfile> restoreProfile,
        Action onCompleted)
    {
        _lighting = lighting;
        _cooling = cooling;
        _diagnostics = diagnostics;
        _getCurrentProfile = getCurrentProfile;
        _restoreProfile = restoreProfile;
        _onCompleted = onCompleted;
    }

    public void Open()
    {
        _profileSnapshot = _getCurrentProfile().Clone();
        _modifiedProfileInWizard = false;
        CurrentStep = 1;
        HasAppliedRedTest = false;
        StepStatusText = string.Empty;
        RefreshSummary();
        IsVisible = true;
    }

    public void RefreshSummary()
    {
        DetectedDevices.Clear();
        foreach (var d in _lighting.Controllers.Concat(_lighting.Peripherals).Concat(_lighting.Bridges))
        {
            DetectedDevices.Add(new SetupDeviceCheckItem(d.DeviceId, d.DisplayName, d.Subtitle, d.SupportsHardwareSave));
        }

        var rgbCount = DetectedDevices.Count;
        OnPropertyChanged(nameof(HasDetectedDevices));
        var fanCount = _cooling.VisibleHeaders.Count;
        DetectionSummaryText = fanCount > 0
            ? $"MarinRGB detected {rgbCount} RGB device(s) and {fanCount} active fan header(s) on your system."
            : $"MarinRGB detected {rgbCount} RGB device(s) on your system.";

        var runningConflicts = _diagnostics.Conflicts.Count(c => c.IsRunning);
        ConflictWarningText = runningConflicts > 0
            ? $"Note: {runningConflicts} vendor RGB/fan service(s) are currently running and may override colors until stopped in Diagnostics."
            : string.Empty;
    }

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
    }

    [RelayCommand]
    private void NextStep()
    {
        if (CurrentStep < 3) CurrentStep++;
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 1) CurrentStep--;
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        await _lighting.RescanAsync();
        RefreshSummary();
        StepStatusText = $"Rescan complete · {DetectedDevices.Count} RGB device(s) found.";
    }

    [RelayCommand]
    private void ApplyUniformTestColor(string? colorKeyOrHex)
    {
        var colorHex = (colorKeyOrHex ?? "red").Trim().ToLowerInvariant() switch
        {
            "red" => "#D93832",
            "gold" => "#D4A73A",
            "cyan" => "#5EA3E0",
            "white" => "#FFFFFF",
            var raw when RgbColor.TryParseHex(raw, out var parsed) => parsed.ToHex(),
            _ => "#D93832"
        };
        ActiveTestColorHex = colorHex;
        _modifiedProfileInWizard = true;
        _lighting.ApplyUniformColorAll(colorHex, brightnessPercent: 100);
        if (string.Equals(colorHex, "#D93832", StringComparison.OrdinalIgnoreCase))
        {
            HasAppliedRedTest = true;
        }
        StepStatusText = DetectedDevices.Count == 0
            ? "No RGB devices are currently detected. Connect a device and rescan in Step 1."
            : $"Sent Static {colorHex} at 100% brightness to all {DetectedDevices.Count} detected device(s). Tick each device below once you confirm it matches.";
    }

    [RelayCommand]
    private async Task SaveHardwareFallbackAsync()
    {
        await _lighting.SaveAllToHardwareAsync();
        StepStatusText = _lighting.StatusNotice;
    }

    [RelayCommand]
    private void Finish()
    {
        _profileSnapshot = null;
        _modifiedProfileInWizard = false;
        IsVisible = false;
        _onCompleted();
    }

    [RelayCommand]
    private void Skip()
    {
        var snapshot = _profileSnapshot;
        var shouldRestore = _modifiedProfileInWizard && snapshot is not null;
        _profileSnapshot = null;
        _modifiedProfileInWizard = false;
        IsVisible = false;
        if (shouldRestore)
        {
            _restoreProfile(snapshot!);
        }
        _onCompleted();
    }
}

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
    private readonly Action _onCompleted;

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

    public FirstRunViewModel(
        LightingViewModel lighting,
        CoolingViewModel cooling,
        DiagnosticsViewModel diagnostics,
        Action onCompleted)
    {
        _lighting = lighting;
        _cooling = cooling;
        _diagnostics = diagnostics;
        _onCompleted = onCompleted;
    }

    public void Open()
    {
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
            "red" => "#E52521",
            "gold" => "#D4A73A",
            "cyan" => "#38BDF8",
            "white" => "#FFFFFF",
            var raw when RgbColor.TryParseHex(raw, out var parsed) => parsed.ToHex(),
            _ => "#E52521"
        };
        ActiveTestColorHex = colorHex;
        _lighting.ApplyUniformColorAll(colorHex, brightnessPercent: 100);
        if (string.Equals(colorHex, "#E52521", StringComparison.OrdinalIgnoreCase))
        {
            HasAppliedRedTest = true;
            foreach (var item in DetectedDevices) item.Verified = true;
        }
        StepStatusText = $"Sent Static {colorHex} (100%) to all {DetectedDevices.Count} detected device(s). Every device should now be the exact same color.";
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
        IsVisible = false;
        _onCompleted();
    }

    [RelayCommand]
    private void Skip()
    {
        IsVisible = false;
        _onCompleted();
    }
}

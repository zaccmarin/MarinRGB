using CommunityToolkit.Mvvm.ComponentModel;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.ViewModels;

public sealed partial class DeviceZoneItemViewModel : ObservableObject
{
    public string ZoneId { get; }
    public int ZoneIndex { get; }
    public string DisplayName { get; }
    public int LedCount { get; }
    public bool IsAddressable { get; }

    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _useCustomColor;
    [ObservableProperty] private string _colorHex = "#4F8CFF";
    [ObservableProperty] private string _livePreviewHex = "#4F8CFF";
    [ObservableProperty] private string _mappingLabel = "Synced";
    [ObservableProperty] private bool _isSelected;

    public string LedSummary => LedCount == 1 ? "1 LED" : $"{LedCount} LEDs";

    public event Action<DeviceZoneItemViewModel, bool>? EnabledToggled;

    public DeviceZoneItemViewModel(RgbZoneInfo info, int index)
    {
        ZoneId = info.ZoneId;
        ZoneIndex = index;
        DisplayName = info.DisplayName;
        LedCount = info.LedCount;
        IsAddressable = info.IsAddressable;
    }

    partial void OnEnabledChanged(bool value) => EnabledToggled?.Invoke(this, value);
}

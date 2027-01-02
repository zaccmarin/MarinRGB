using CommunityToolkit.Mvvm.ComponentModel;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.ViewModels;

public sealed partial class DeviceZoneItemViewModel : ObservableObject
{
    public string ZoneId { get; }
    public int ZoneIndex { get; }
    public string HardwareName { get; }
    public int LedCount { get; }
    public bool IsAddressable { get; }

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _useCustomColor;
    [ObservableProperty] private string _colorHex = "#D4A73A";
    [ObservableProperty] private string _livePreviewHex = "#D4A73A";
    [ObservableProperty] private string _mappingLabel = "Follows global";
    [ObservableProperty] private bool _isSelected;

    public string LedSummary => LedCount == 1 ? "1 LED" : $"{LedCount} LEDs";

    public string ConnectionSummary
    {
        get
        {
            var typeLabel = IsAddressable ? "Addressable zone" : "Standard RGB zone";
            if (!string.Equals(DisplayName, HardwareName, StringComparison.OrdinalIgnoreCase))
            {
                return $"Hardware: {HardwareName} · {LedSummary}";
            }
            return $"{typeLabel} · {LedSummary}";
        }
    }

    public event Action<DeviceZoneItemViewModel, bool>? EnabledToggled;

    public DeviceZoneItemViewModel(RgbZoneInfo info, int index, string? alias = null)
    {
        ZoneId = info.ZoneId;
        ZoneIndex = index;
        HardwareName = info.DisplayName;
        _displayName = string.IsNullOrWhiteSpace(alias) ? info.DisplayName : alias!;
        LedCount = info.LedCount;
        IsAddressable = info.IsAddressable;
    }

    partial void OnDisplayNameChanged(string value) => OnPropertyChanged(nameof(ConnectionSummary));
    partial void OnEnabledChanged(bool value) => EnabledToggled?.Invoke(this, value);
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Models;
using MarinRGB.Core.Lighting;

namespace MarinRGB.App.ViewModels;

public sealed partial class DeviceListItemViewModel : ObservableObject
{
    public string DeviceId { get; }
    public string ModuleId { get; }
    public bool IsGlobalRow { get; }
    public DeviceCategory Category { get; }
    public ResilientDeviceProxy? Proxy { get; }

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private string _subtitle;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _isOnline = true;
    [ObservableProperty] private bool _isFaulted;
    [ObservableProperty] private string? _faultText;
    [ObservableProperty] private string _modeSummary = "Static";
    [ObservableProperty] private string _previewHex = "#D4A73A";
    [ObservableProperty] private int _brightnessPercent = 85;
    [ObservableProperty] private bool _supportsHardwareSave;
    [ObservableProperty] private string _hardwareSaveNote = string.Empty;
    [ObservableProperty] private string _syncBadge = "Synced";
    [ObservableProperty] private int _zoneCount = 1;
    [ObservableProperty] private bool _isSelected;

    public string MetaLine => $"{(ZoneCount == 1 ? "1 zone" : $"{ZoneCount} zones")} · {SyncBadge}{(SupportsHardwareSave ? " · ROM" : "")}";

    public ObservableCollection<ModuleControlItemViewModel> ModuleControls { get; } = new();
    public ObservableCollection<DeviceZoneItemViewModel> Zones { get; } = new();

    public event Action<DeviceListItemViewModel, bool>? EnabledToggled;

    public DeviceListItemViewModel(
        string deviceId,
        string moduleId,
        string displayName,
        string subtitle,
        DeviceCategory category,
        bool isGlobalRow,
        ResilientDeviceProxy? proxy)
    {
        DeviceId = deviceId;
        ModuleId = moduleId;
        DisplayName = displayName;
        Subtitle = subtitle;
        Category = category;
        IsGlobalRow = isGlobalRow;
        Proxy = proxy;
        SupportsHardwareSave = proxy?.Device.Capabilities.SupportsHardwareSave ?? false;
        HardwareSaveNote = proxy?.Device.Capabilities.HardwareSaveNote ?? string.Empty;
    }

    partial void OnSyncBadgeChanged(string value) => OnPropertyChanged(nameof(MetaLine));
    partial void OnZoneCountChanged(int value) => OnPropertyChanged(nameof(MetaLine));
    partial void OnEnabledChanged(bool value) => EnabledToggled?.Invoke(this, value);

    [RelayCommand]
    private void Retry() => Proxy?.RetryNow();
}

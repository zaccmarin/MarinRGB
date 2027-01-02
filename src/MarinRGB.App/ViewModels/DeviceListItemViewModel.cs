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
    public string HardwareName { get; }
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
    [ObservableProperty] private bool _isActiveLightingTarget;

    public string ZoneCountText => ZoneCount == 1 ? "1 zone" : $"{ZoneCount} zones";
    public string StatusText => IsFaulted ? "Fault" : (IsOnline ? "Connected" : "Disconnected");
    public string CardStateLabel => IsFaulted ? "Fault" : (!IsOnline ? "Disconnected" : (!Enabled ? "Off" : SyncBadge));
    public string CategoryLabel => ResolveFriendlyCategory(DeviceId, HardwareName, Category);
    public string MetaLine => $"{ZoneCountText} · {SyncBadge}";
    public string CompactSubtitle => string.IsNullOrWhiteSpace(Subtitle) ? ZoneCountText : $"{Subtitle} · {ZoneCountText}";

    public ObservableCollection<ModuleControlItemViewModel> ModuleControls { get; } = new();
    public ObservableCollection<DeviceZoneItemViewModel> Zones { get; } = new();

    public event Action<DeviceListItemViewModel, bool>? EnabledToggled;

    public DeviceListItemViewModel(
        string deviceId,
        string moduleId,
        string displayName,
        string hardwareName,
        string subtitle,
        DeviceCategory category,
        bool isGlobalRow,
        ResilientDeviceProxy? proxy)
    {
        DeviceId = deviceId;
        ModuleId = moduleId;
        DisplayName = displayName;
        HardwareName = hardwareName;
        Subtitle = subtitle;
        Category = category;
        IsGlobalRow = isGlobalRow;
        Proxy = proxy;
        SupportsHardwareSave = proxy?.Device.Capabilities.SupportsHardwareSave ?? false;
        HardwareSaveNote = proxy?.Device.Capabilities.HardwareSaveNote ?? string.Empty;
    }

    private static string ResolveFriendlyCategory(string deviceId, string hardwareName, DeviceCategory category)
    {
        var key = $"{deviceId} {hardwareName}".ToLowerInvariant();
        if (key.Contains("asus") || key.Contains("gigabyte") || key.Contains("asrock") || key.Contains("motherboard") || key.Contains("aura") || key.Contains("fusion"))
            return "Motherboard";
        if (key.Contains("quadcast") || key.Contains("duocast") || key.Contains("mic"))
            return "Microphone";
        if (key.Contains("goliathus") || key.Contains("firefly") || key.Contains("strider") || key.Contains("mat"))
            return "Desk mat";
        if (key.Contains("mouse") || key.Contains("pulsefire") || key.Contains("deathadder") || key.Contains("viper"))
            return "Mouse";
        if (key.Contains("keyboard") || key.Contains("logitech") || key.Contains("tkl") || key.Contains("hyperx-kb") || key.Contains("alloy"))
            return "Keyboard";
        if (key.Contains("radeon") || key.Contains("gpu") || key.Contains("rtx") || key.Contains(" rx ") || key.Contains("rx6") || key.Contains("rx7"))
            return "Graphics card";
        if (key.Contains("corsair") || key.Contains("node") || key.Contains("commander"))
            return "RGB controller";

        return category switch
        {
            DeviceCategory.Controller => "RGB controller",
            DeviceCategory.Bridge => "Lighting bridge",
            _ => "Peripheral"
        };
    }

    partial void OnSubtitleChanged(string value) => OnPropertyChanged(nameof(CompactSubtitle));
    partial void OnSyncBadgeChanged(string value)
    {
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(CardStateLabel));
    }
    partial void OnZoneCountChanged(int value)
    {
        OnPropertyChanged(nameof(ZoneCountText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(CompactSubtitle));
    }
    partial void OnIsOnlineChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CardStateLabel));
    }
    partial void OnIsFaultedChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CardStateLabel));
    }
    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CardStateLabel));
        EnabledToggled?.Invoke(this, value);
    }

    [RelayCommand]
    private void Retry() => Proxy?.RetryNow();
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;

namespace MarinRGB.App.ViewModels;

/// <summary>
/// Dedicated ViewModel for the Devices &amp; Per-Zone Inspector tab, separated from Global Lighting studio logic.
/// </summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly LightingViewModel _lighting;
    private readonly Action _saveProfile;
    private bool _loadingDevice;
    private bool _loadingZone;

    public ObservableCollection<DeviceListItemViewModel> Controllers => _lighting.Controllers;
    public ObservableCollection<DeviceListItemViewModel> Peripherals => _lighting.Peripherals;
    public ObservableCollection<DeviceListItemViewModel> Bridges => _lighting.Bridges;
    public IReadOnlyList<string> QuickSwatches => _lighting.QuickSwatches;
    public IAsyncRelayCommand RescanCommand => _lighting.RescanCommand;

    public ObservableCollection<ModuleControlItemViewModel> SelectedModuleControls { get; } = new();
    public ObservableCollection<DeviceZoneItemViewModel> SelectedDeviceZones { get; } = new();

    public bool HasControllers => _lighting.HasControllers;
    public bool HasPeripherals => _lighting.HasPeripherals;
    public bool HasBridges => _lighting.HasBridges;
    public bool HasAnyDevices => _lighting.HasAnyDevices;
    public string DeviceSummaryText => _lighting.DeviceSummaryText;

    [ObservableProperty] private DeviceListItemViewModel? _selectedDevice;
    [ObservableProperty] private DeviceZoneItemViewModel? _selectedZone;
    [ObservableProperty] private string _deviceAlias = string.Empty;
    [ObservableProperty] private string _deviceSubtitle = string.Empty;
    [ObservableProperty] private bool _deviceSyncWithGlobal = true;
    [ObservableProperty] private LightingMode _deviceMode = LightingMode.Static;
    [ObservableProperty] private string _devicePrimaryHex = "#D4A73A";
    [ObservableProperty] private double _deviceBrightness = 85;
    [ObservableProperty] private string _devicePreviewHex = "#D4A73A";
    [ObservableProperty] private bool _deviceSupportsHardwareSave;
    [ObservableProperty] private string _deviceHardwareSaveNote = string.Empty;
    [ObservableProperty] private string _zoneColorHex = "#4F8CFF";
    [ObservableProperty] private bool _zoneUseCustomColor;
    [ObservableProperty] private string _zoneEditorTitle = "Select a zone";
    [ObservableProperty] private string _deviceStatusNotice = string.Empty;
    [ObservableProperty] private bool _isSavingRom;

    public bool HasSelectedDevice => SelectedDevice is not null;
    public bool HasSelectedZone => SelectedZone is not null;
    public bool HasModuleControls => SelectedModuleControls.Count > 0;

    public DevicesViewModel(CompositionResult comp, LightingViewModel lighting, Action saveProfile)
    {
        _comp = comp;
        _lighting = lighting;
        _saveProfile = saveProfile;

        _lighting.PropertyChanged += OnLightingPropertyChanged;
        _lighting.DevicesRebuilt += OnDevicesRebuilt;
        _lighting.DevicePreviewUpdated += OnDevicePreviewUpdated;
        _lighting.DeviceZonesRebuilt += OnDeviceZonesRebuilt;
        _lighting.DeviceStatusChanged += msg => DeviceStatusNotice = msg;

        OnDevicesRebuilt();
    }

    private void OnLightingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LightingViewModel.HasControllers):
                OnPropertyChanged(nameof(HasControllers));
                break;
            case nameof(LightingViewModel.HasPeripherals):
                OnPropertyChanged(nameof(HasPeripherals));
                break;
            case nameof(LightingViewModel.HasBridges):
                OnPropertyChanged(nameof(HasBridges));
                break;
            case nameof(LightingViewModel.HasAnyDevices):
                OnPropertyChanged(nameof(HasAnyDevices));
                break;
            case nameof(LightingViewModel.DeviceSummaryText):
                OnPropertyChanged(nameof(DeviceSummaryText));
                break;
        }
    }

    private void OnDevicesRebuilt()
    {
        var previousId = SelectedDevice?.DeviceId;
        SelectedDevice = _lighting.AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, previousId, StringComparison.OrdinalIgnoreCase))
                         ?? _lighting.AllDevices.FirstOrDefault();
        UpdateDeviceSelectionFlags();
        LoadSelectedDeviceIntoInspector();
    }

    private void OnDevicePreviewUpdated(DeviceListItemViewModel item, string hex)
    {
        if (ReferenceEquals(item, SelectedDevice))
        {
            DevicePreviewHex = hex;
        }
    }

    private void OnDeviceZonesRebuilt(DeviceListItemViewModel vm)
    {
        if (ReferenceEquals(SelectedDevice, vm))
        {
            _loadingDevice = true;
            if (_lighting.ActiveProfile.Devices.TryGetValue(vm.DeviceId, out var cfg))
            {
                DeviceSyncWithGlobal = cfg.SyncWithGlobal;
            }
            _loadingDevice = false;
            RefreshSelectedDeviceZones();
        }
    }

    [RelayCommand]
    private void SelectItem(DeviceListItemViewModel? item)
    {
        if (item is null) return;
        SelectedDevice = item;
        UpdateDeviceSelectionFlags();
        LoadSelectedDeviceIntoInspector();
    }

    [RelayCommand]
    private void SelectZone(DeviceZoneItemViewModel? zone)
    {
        if (zone is null) return;
        SelectedZone = zone;
        foreach (var z in SelectedDeviceZones)
        {
            z.IsSelected = ReferenceEquals(z, zone);
        }
        LoadSelectedZoneIntoEditor();
    }

    [RelayCommand]
    private void ApplyZoneSwatch(string hex) => ZoneColorHex = hex;

    [RelayCommand]
    private void ResetZonesToDevice()
    {
        if (SelectedDevice is null) return;
        if (!_lighting.ActiveProfile.Devices.TryGetValue(SelectedDevice.DeviceId, out var cfg)) return;
        cfg.ZoneOverrides.Clear();
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        LoadSelectedZoneIntoEditor();
        _lighting.PushAndSave();
        DeviceStatusNotice = $"Reset all zones on {SelectedDevice.DisplayName} to follow device color.";
    }

    [RelayCommand]
    private void ApplySelectedDevice()
    {
        if (SelectedDevice is null) return;
        _lighting.PushAndSave();
        _comp.LightingPipeline.ForceRefresh();
        DeviceStatusNotice = $"Live frame applied to {SelectedDevice.DisplayName}.";
    }

    [RelayCommand]
    private async Task SaveSelectedDeviceToHardwareAsync()
    {
        var selected = SelectedDevice;
        if (selected?.Proxy is null || IsSavingRom) return;

        var profile = _lighting.ActiveProfile;
        var cfg = SelectedDeviceConfig();
        var eff = cfg.SyncWithGlobal ? profile.GlobalLighting : cfg;
        var hexToSave = eff.PrimaryColorHex;
        if (!cfg.SyncWithGlobal)
        {
            if (SelectedZone is not null &&
                cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var selZ) &&
                !selZ.UseDeviceColor)
            {
                hexToSave = selZ.ColorHex;
            }
            else if (selected.Zones.Count > 0 &&
                     cfg.ZoneOverrides.TryGetValue(selected.Zones[0].ZoneId, out var firstZ) &&
                     !firstZ.UseDeviceColor)
            {
                hexToSave = firstZ.ColorHex;
            }
        }

        var color = RgbColor.TryParseHex(hexToSave, out var c) ? c : RgbColor.Gold;
        var brightness = eff.Brightness;
        var proxy = selected.Proxy;

        IsSavingRom = true;
        DeviceStatusNotice = $"Writing {color.ToHex()} to {selected.DisplayName} onboard ROM...";
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var success = proxy.TrySaveHardwareFallback(color, brightness, out var m);
                return (success, m);
            });
            DeviceStatusNotice = ok ? msg : $"ROM write failed: {msg}";
        }
        finally
        {
            IsSavingRom = false;
        }
    }

    partial void OnDeviceAliasChanged(string value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        SelectedDevice.DisplayName = value;
        SelectedDeviceConfig().Alias = value;
        _saveProfile();
    }

    partial void OnDeviceSyncWithGlobalChanged(bool value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        var cfg = SelectedDeviceConfig();
        cfg.SyncWithGlobal = value;
        SelectedDevice.SyncBadge = value ? "Synced" : "Custom";
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        _lighting.PushAndSave();
        LoadSelectedDeviceIntoInspector();
        _lighting.RefreshRowSummaries();
    }

    partial void OnDeviceBrightnessChanged(double value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        var cfg = SelectedDeviceConfig();
        cfg.SyncWithGlobal = false;
        cfg.Brightness = Math.Clamp(value / 100.0, 0.0, 1.0);
        _loadingDevice = true;
        DeviceSyncWithGlobal = false;
        _loadingDevice = false;
        SelectedDevice.SyncBadge = "Custom";
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        _lighting.PushAndSave();
        _lighting.RefreshRowSummaries();
    }

    partial void OnZoneUseCustomColorChanged(bool value)
    {
        if (_loadingZone || SelectedDevice is null || SelectedZone is null) return;
        var cfg = SelectedDeviceConfig();
        if (value)
        {
            cfg.SyncWithGlobal = false;
            _loadingDevice = true;
            DeviceSyncWithGlobal = false;
            _loadingDevice = false;
            SelectedDevice.SyncBadge = "Custom";
        }

        if (!cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var zc))
        {
            zc = new ZoneLightingConfig { ZoneId = SelectedZone.ZoneId, Enabled = SelectedZone.Enabled, ColorHex = ZoneColorHex };
            cfg.ZoneOverrides[SelectedZone.ZoneId] = zc;
        }
        zc.UseDeviceColor = !value;
        zc.ColorHex = ZoneColorHex;
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        _lighting.PushAndSave();
        _lighting.RefreshRowSummaries();
    }

    partial void OnZoneColorHexChanged(string value)
    {
        if (_loadingZone || SelectedDevice is null || SelectedZone is null) return;
        if (!RgbColor.TryParseHex(value, out var parsed)) return;

        var hex = parsed.ToHex();
        var cfg = SelectedDeviceConfig();
        cfg.SyncWithGlobal = false;
        _loadingDevice = true;
        DeviceSyncWithGlobal = false;
        _loadingDevice = false;
        SelectedDevice.SyncBadge = "Custom";

        if (!cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var zc))
        {
            zc = new ZoneLightingConfig { ZoneId = SelectedZone.ZoneId, Enabled = SelectedZone.Enabled };
            cfg.ZoneOverrides[SelectedZone.ZoneId] = zc;
        }

        zc.UseDeviceColor = false;
        zc.ColorHex = hex;
        SelectedZone.ColorHex = hex;
        SelectedZone.LivePreviewHex = hex;

        _loadingZone = true;
        ZoneUseCustomColor = true;
        _loadingZone = false;

        // Keep PrimaryColorHex aligned with the primary zone (index 0) so Write-to-ROM always flashes the desired color.
        if (SelectedZone.ZoneIndex == 0 || SelectedDevice.Zones.Count <= 1)
        {
            cfg.PrimaryColorHex = hex;
            DevicePrimaryHex = hex;
        }

        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        _lighting.PushAndSave();
        _lighting.RefreshRowSummaries();
    }

    private DeviceLightingConfig SelectedDeviceConfig()
    {
        var id = SelectedDevice!.DeviceId;
        var profile = _lighting.ActiveProfile;
        if (!profile.Devices.TryGetValue(id, out var cfg))
        {
            cfg = new DeviceLightingConfig { DeviceId = id };
            profile.Devices[id] = cfg;
        }
        return cfg;
    }

    private void UpdateDeviceSelectionFlags()
    {
        foreach (var row in _lighting.AllDevices)
        {
            row.IsSelected = ReferenceEquals(row, SelectedDevice);
        }
        OnPropertyChanged(nameof(HasSelectedDevice));
    }

    private void RefreshSelectedDeviceZones()
    {
        var previousZoneId = SelectedZone?.ZoneId;
        SelectedDeviceZones.Clear();
        if (SelectedDevice is null) return;
        foreach (var z in SelectedDevice.Zones)
        {
            SelectedDeviceZones.Add(z);
        }
        SelectedZone = SelectedDeviceZones.FirstOrDefault(z => previousZoneId is not null && z.ZoneId.Equals(previousZoneId, StringComparison.OrdinalIgnoreCase))
                       ?? SelectedDeviceZones.FirstOrDefault();
        foreach (var z in SelectedDeviceZones) z.IsSelected = ReferenceEquals(z, SelectedZone);
        OnPropertyChanged(nameof(HasSelectedZone));
        LoadSelectedZoneIntoEditor();
    }

    private void LoadSelectedDeviceIntoInspector()
    {
        _loadingDevice = true;
        SelectedModuleControls.Clear();
        SelectedDeviceZones.Clear();

        if (SelectedDevice is not null)
        {
            var profile = _lighting.ActiveProfile;
            var cfg = SelectedDeviceConfig();
            var eff = cfg.SyncWithGlobal ? profile.GlobalLighting : cfg;
            DeviceAlias = SelectedDevice.DisplayName;
            DeviceSubtitle = SelectedDevice.Subtitle;
            DeviceSyncWithGlobal = cfg.SyncWithGlobal;
            DeviceMode = eff.Mode;
            DevicePrimaryHex = eff.PrimaryColorHex;
            DeviceBrightness = Math.Round(eff.Brightness * 100);
            DeviceSupportsHardwareSave = SelectedDevice.SupportsHardwareSave;
            DeviceHardwareSaveNote = SelectedDevice.SupportsHardwareSave
                ? SelectedDevice.HardwareSaveNote
                : "Software-only controller — MarinRGB Hardware Service re-applies color at boot.";
            DevicePreviewHex = eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex;

            _lighting.UpdateZoneLabels(SelectedDevice, cfg);
            foreach (var z in SelectedDevice.Zones) SelectedDeviceZones.Add(z);
            foreach (var c in SelectedDevice.ModuleControls) SelectedModuleControls.Add(c);

            SelectedZone = SelectedDeviceZones.FirstOrDefault();
            foreach (var z in SelectedDeviceZones) z.IsSelected = ReferenceEquals(z, SelectedZone);
        }
        else
        {
            SelectedZone = null;
        }

        OnPropertyChanged(nameof(HasSelectedDevice));
        OnPropertyChanged(nameof(HasSelectedZone));
        OnPropertyChanged(nameof(HasModuleControls));
        _loadingDevice = false;

        LoadSelectedZoneIntoEditor();
    }

    private void LoadSelectedZoneIntoEditor()
    {
        _loadingZone = true;
        if (SelectedZone is not null && SelectedDevice is not null)
        {
            var profile = _lighting.ActiveProfile;
            var cfg = SelectedDeviceConfig();
            var eff = cfg.SyncWithGlobal ? profile.GlobalLighting : cfg;
            cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var zc);
            ZoneEditorTitle = $"{SelectedZone.DisplayName} · {SelectedZone.LedSummary}";
            ZoneUseCustomColor = !cfg.SyncWithGlobal && zc is { UseDeviceColor: false };
            ZoneColorHex = ZoneUseCustomColor && zc is not null ? zc.ColorHex : eff.PrimaryColorHex;
        }
        else
        {
            ZoneEditorTitle = "Select a zone";
            ZoneUseCustomColor = false;
        }
        OnPropertyChanged(nameof(HasSelectedZone));
        _loadingZone = false;
    }
}

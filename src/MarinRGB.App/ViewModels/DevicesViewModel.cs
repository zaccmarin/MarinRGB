using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.Core.Lighting;

namespace MarinRGB.App.ViewModels;

/// <summary>
/// Dedicated ViewModel for the Devices overview grid and focused per-device/per-zone configuration view.
/// </summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly LightingViewModel _lighting;
    private readonly Action _saveProfile;
    private bool _loadingDevice;
    private bool _loadingZone;

    public ObservableCollection<DeviceListItemViewModel> AllDevices => _lighting.AllDevices;
    public ObservableCollection<DeviceListItemViewModel> Controllers => _lighting.Controllers;
    public ObservableCollection<DeviceListItemViewModel> Peripherals => _lighting.Peripherals;
    public ObservableCollection<DeviceListItemViewModel> Bridges => _lighting.Bridges;
    public IReadOnlyList<NamedColorSwatch> NamedSwatches => _lighting.NamedSwatches;
    public IReadOnlyList<string> QuickSwatches => _lighting.QuickSwatches;
    public IAsyncRelayCommand RescanCommand => _lighting.RescanCommand;

    public ObservableCollection<ModuleControlItemViewModel> SelectedModuleControls { get; } = new();
    public ObservableCollection<DeviceZoneItemViewModel> SelectedDeviceZones { get; } = new();

    public bool HasControllers => _lighting.HasControllers;
    public bool HasPeripherals => _lighting.HasPeripherals;
    public bool HasBridges => _lighting.HasBridges;
    public bool HasAnyDevices => _lighting.HasAnyDevices;
    public bool HasFaultedDevices => _lighting.HasFaultedDevices;
    public string DeviceSummaryText => _lighting.DeviceSummaryText;

    public string OverviewSubtitle => _lighting.AllDevices.Count switch
    {
        0 => "0 devices",
        1 => "1 device",
        var n => $"{n} devices"
    };

    [ObservableProperty] private bool _isViewingDeviceDetail;
    [ObservableProperty] private DeviceListItemViewModel? _selectedDevice;
    [ObservableProperty] private DeviceZoneItemViewModel? _selectedZone;
    [ObservableProperty] private string _deviceAlias = string.Empty;
    [ObservableProperty] private string _deviceHardwareInfo = string.Empty;
    [ObservableProperty] private bool _deviceEnabled = true;
    [ObservableProperty] private bool _deviceSyncWithGlobal = true;
    [ObservableProperty] private LightingMode _deviceMode = LightingMode.Static;
    [ObservableProperty] private string _devicePrimaryHex = "#D4A73A";
    [ObservableProperty] private double _deviceBrightness = 85;
    [ObservableProperty] private string _devicePreviewHex = "#D4A73A";
    [ObservableProperty] private bool _deviceSupportsHardwareSave;
    [ObservableProperty] private string _deviceHardwareSaveNote = string.Empty;
    [ObservableProperty] private string _zoneAlias = string.Empty;
    [ObservableProperty] private string _zoneHardwareSubtitle = string.Empty;
    [ObservableProperty] private string _zoneColorHex = "#D4A73A";
    [ObservableProperty] private bool _zoneUseCustomColor;
    [ObservableProperty] private string _zoneEditorTitle = "Select a zone";
    [ObservableProperty] private string _deviceStatusNotice = string.Empty;
    [ObservableProperty] private bool _isSavingRom;

    public bool HasSelectedDevice => SelectedDevice is not null;
    public bool HasSelectedZone => SelectedZone is not null;
    public bool HasModuleControls => SelectedModuleControls.Count > 0;
    public string SelectedDeviceId => SelectedDevice?.DeviceId ?? string.Empty;
    public string SelectedDeviceHardwareName => SelectedDevice?.HardwareName ?? string.Empty;
    public bool CanSaveSelectedDeviceToHardware => DeviceSupportsHardwareSave && !IsSavingRom;

    partial void OnSelectedDeviceChanged(DeviceListItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedDevice));
        OnPropertyChanged(nameof(SelectedDeviceId));
        OnPropertyChanged(nameof(SelectedDeviceHardwareName));
    }

    partial void OnDeviceSupportsHardwareSaveChanged(bool value) => OnPropertyChanged(nameof(CanSaveSelectedDeviceToHardware));
    partial void OnIsSavingRomChanged(bool value) => OnPropertyChanged(nameof(CanSaveSelectedDeviceToHardware));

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
                OnPropertyChanged(nameof(OverviewSubtitle));
                break;
            case nameof(LightingViewModel.HasFaultedDevices):
                OnPropertyChanged(nameof(HasFaultedDevices));
                break;
            case nameof(LightingViewModel.DeviceSummaryText):
                OnPropertyChanged(nameof(DeviceSummaryText));
                OnPropertyChanged(nameof(OverviewSubtitle));
                break;
        }
    }

    private void OnDevicesRebuilt()
    {
        var previousId = SelectedDevice?.DeviceId;
        SelectedDevice = _lighting.AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, previousId, StringComparison.OrdinalIgnoreCase));
        if (SelectedDevice is null)
        {
            IsViewingDeviceDetail = false;
        }
        UpdateDeviceSelectionFlags();
        LoadSelectedDeviceIntoInspector(preserveZone: true);
        OnPropertyChanged(nameof(OverviewSubtitle));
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
                DeviceEnabled = cfg.Enabled;
            }
            _loadingDevice = false;
            RefreshSelectedDeviceZones();
        }
    }

    [RelayCommand]
    private void OpenDeviceDetail(DeviceListItemViewModel? item)
    {
        if (item is null) return;
        SelectedDevice = item;
        UpdateDeviceSelectionFlags();
        LoadSelectedDeviceIntoInspector(preserveZone: false);
        IsViewingDeviceDetail = true;
    }

    [RelayCommand]
    private void SelectItem(DeviceListItemViewModel? item) => OpenDeviceDetail(item);

    [RelayCommand]
    private void BackToOverview()
    {
        IsViewingDeviceDetail = false;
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
        foreach (var zc in cfg.ZoneOverrides.Values)
        {
            zc.UseDeviceColor = true;
            zc.Enabled = true;
        }
        foreach (var z in SelectedDevice.Zones)
        {
            z.Enabled = true;
        }
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        LoadSelectedZoneIntoEditor();
        _lighting.PushAndSave();
        DeviceStatusNotice = $"Reset all lighting zones on {SelectedDevice.DisplayName} to follow the device colour.";
    }

    [RelayCommand]
    private void ApplySelectedDevice()
    {
        if (SelectedDevice is null) return;
        _lighting.PushAndSave();
        _comp.LightingPipeline.ForceRefresh();
        DeviceStatusNotice = $"Updated lighting on {SelectedDevice.DisplayName}.";
    }

    [RelayCommand]
    private async Task SaveSelectedDeviceToHardwareAsync()
    {
        var selected = SelectedDevice;
        if (selected?.Proxy is null || IsSavingRom) return;

        var profile = _lighting.ActiveProfile;
        var cfg = SelectedDeviceConfig();
        var eff = cfg.SyncWithGlobal ? profile.GlobalLighting : cfg;
        RgbColor color;
        if (!cfg.Enabled || eff.Mode == LightingMode.Off)
        {
            color = RgbColor.Black;
        }
        else if (!cfg.SyncWithGlobal &&
                 SelectedZone is not null &&
                 cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var selZ) &&
                 selZ.Enabled && !selZ.UseDeviceColor &&
                 RgbColor.TryParseHex(selZ.ColorHex, out var zoneColor))
        {
            color = zoneColor;
        }
        else
        {
            color = LightingPipeline.ResolveHardwareFallbackColor(eff, selected.Proxy.Device.Zones);
        }

        var brightness = eff.Brightness;
        var proxy = selected.Proxy;

        IsSavingRom = true;
        DeviceStatusNotice = $"Saving {color.ToHex()} into {selected.DisplayName} onboard memory...";
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var success = proxy.TrySaveHardwareFallback(color, brightness, out var m);
                return (success, m);
            });
            DeviceStatusNotice = ok ? $"Saved to onboard memory ({msg})." : $"Could not save to device memory: {msg}";
        }
        finally
        {
            IsSavingRom = false;
        }
    }

    partial void OnDeviceAliasChanged(string value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        var trimmed = string.IsNullOrWhiteSpace(value) ? SelectedDevice.HardwareName : value;
        SelectedDevice.DisplayName = trimmed;
        SelectedDeviceConfig().Alias = value;
        _lighting.RebuildTargetOptions();
        _saveProfile();
    }

    partial void OnDeviceEnabledChanged(bool value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        SelectedDevice.Enabled = value;
        var cfg = SelectedDeviceConfig();
        var eff = cfg.SyncWithGlobal ? _lighting.ActiveProfile.GlobalLighting : cfg;
        DevicePreviewHex = !value || eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex;
    }

    partial void OnDeviceSyncWithGlobalChanged(bool value)
    {
        if (_loadingDevice || SelectedDevice is null) return;
        var cfg = SelectedDeviceConfig();
        cfg.SyncWithGlobal = value;
        SelectedDevice.SyncBadge = value ? "Synced" : "Custom";
        _lighting.UpdateZoneLabels(SelectedDevice, cfg);
        _lighting.PushAndSave();
        LoadSelectedDeviceIntoInspector(preserveZone: true);
        _lighting.RefreshRowSummaries();
        _lighting.LoadTargetIntoEditor();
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

    partial void OnZoneAliasChanged(string value)
    {
        if (_loadingZone || SelectedDevice is null || SelectedZone is null) return;
        var cfg = SelectedDeviceConfig();
        if (!cfg.ZoneOverrides.TryGetValue(SelectedZone.ZoneId, out var zc))
        {
            zc = new ZoneLightingConfig { ZoneId = SelectedZone.ZoneId, Enabled = SelectedZone.Enabled, ColorHex = ZoneColorHex };
            cfg.ZoneOverrides[SelectedZone.ZoneId] = zc;
        }
        zc.Alias = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        SelectedZone.DisplayName = string.IsNullOrWhiteSpace(value) ? SelectedZone.HardwareName : value.Trim();
        ZoneEditorTitle = SelectedZone.DisplayName;
        _saveProfile();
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

        // Keep PrimaryColorHex aligned with the primary zone (index 0) so Save-to-Device always stores the desired colour.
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
                       ?? (SelectedDeviceZones.Count == 1 ? SelectedDeviceZones[0] : null);
        foreach (var z in SelectedDeviceZones) z.IsSelected = ReferenceEquals(z, SelectedZone);
        OnPropertyChanged(nameof(HasSelectedZone));
        LoadSelectedZoneIntoEditor();
    }

    private void LoadSelectedDeviceIntoInspector(bool preserveZone)
    {
        var previousZoneId = preserveZone ? SelectedZone?.ZoneId : null;

        _loadingDevice = true;
        SelectedModuleControls.Clear();
        SelectedDeviceZones.Clear();

        if (SelectedDevice is not null)
        {
            var profile = _lighting.ActiveProfile;
            var cfg = SelectedDeviceConfig();
            var eff = cfg.SyncWithGlobal ? profile.GlobalLighting : cfg;
            DeviceAlias = SelectedDevice.DisplayName;
            DeviceHardwareInfo = $"Connected via {SelectedDevice.Subtitle}";
            DeviceEnabled = cfg.Enabled;
            DeviceSyncWithGlobal = cfg.SyncWithGlobal;
            DeviceMode = eff.Mode;
            DevicePrimaryHex = eff.PrimaryColorHex;
            DeviceBrightness = Math.Round(eff.Brightness * 100);
            DeviceSupportsHardwareSave = SelectedDevice.SupportsHardwareSave;
            DeviceHardwareSaveNote = SelectedDevice.SupportsHardwareSave
                ? SelectedDevice.HardwareSaveNote
                : "This device does not have onboard lighting memory. MarinRGB keeps your colours active while running.";
            DevicePreviewHex = !cfg.Enabled || eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex;

            _lighting.UpdateZoneLabels(SelectedDevice, cfg);
            foreach (var z in SelectedDevice.Zones) SelectedDeviceZones.Add(z);
            foreach (var c in SelectedDevice.ModuleControls) SelectedModuleControls.Add(c);

            // Progressive disclosure: open the zone editor automatically only when there is a single zone,
            // or restore the user's previous selection; for multi-zone devices let them pick a zone first.
            SelectedZone = previousZoneId is not null
                ? SelectedDeviceZones.FirstOrDefault(z => z.ZoneId.Equals(previousZoneId, StringComparison.OrdinalIgnoreCase))
                : (SelectedDeviceZones.Count == 1 ? SelectedDeviceZones[0] : null);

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
            ZoneEditorTitle = SelectedZone.DisplayName;
            ZoneAlias = zc?.Alias ?? string.Empty;
            ZoneHardwareSubtitle = $"Hardware connection: {SelectedZone.HardwareName} · {SelectedZone.LedSummary}";
            ZoneUseCustomColor = !cfg.SyncWithGlobal && zc is { UseDeviceColor: false };
            ZoneColorHex = ZoneUseCustomColor && zc is not null ? zc.ColorHex : eff.PrimaryColorHex;
        }
        else
        {
            ZoneEditorTitle = "Select a zone";
            ZoneAlias = string.Empty;
            ZoneHardwareSubtitle = string.Empty;
            ZoneUseCustomColor = false;
        }
        OnPropertyChanged(nameof(HasSelectedZone));
        _loadingZone = false;
    }
}

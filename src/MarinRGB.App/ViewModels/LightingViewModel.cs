using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.App.Converters;
using MarinRGB.Core.Lighting;

namespace MarinRGB.App.ViewModels;

public sealed record NamedColorSwatch(string Name, string Hex);

public sealed class LightingTargetOption
{
    public string? DeviceId { get; }
    public string DisplayName { get; }
    public bool IsGlobal => DeviceId is null;

    public LightingTargetOption(string? deviceId, string displayName)
    {
        DeviceId = deviceId;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}

/// <summary>
/// Manages the Lighting workspace (Global Sync or single-device control), hardware device inventory,
/// health polling, and live preview updates. Per-device &amp; per-zone configuration lives in DevicesViewModel.
/// </summary>
public sealed partial class LightingViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly AppSettings _settings;
    private readonly Action _saveProfile;
    private readonly SemaphoreSlim _moduleSettingGate = new(1, 1);
    private AppProfile _profile;
    private bool _loadingTarget;
    private bool _syncingPicker;
    private bool _syncingRgb;
    private LightingMode _lastNonOffMode = LightingMode.Static;

    public ObservableCollection<DeviceListItemViewModel> Controllers { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> Peripherals { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> Bridges { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> AllDevices { get; } = new();
    public ObservableCollection<LightingTargetOption> TargetOptions { get; } = new();

    public IReadOnlyList<int> FpsOptions { get; } = [15, 25, 30, 60];

    public IReadOnlyList<NamedColorSwatch> NamedSwatches { get; } =
    [
        new("Obsidian Gold", "#D4A73A"),
        new("Warm Ivory", "#F5E2B8"),
        new("Pure White", "#FFFFFF"),
        new("Glacier Blue", "#5EA3E0"),
        new("Mint Emerald", "#38C693"),
        new("Sunset Amber", "#E88B38"),
        new("Coral Crimson", "#E05263"),
        new("Royal Violet", "#9B6BE0")
    ];

    public IReadOnlyList<string> QuickSwatches { get; } =
    [
        "#D4A73A", "#F5E2B8", "#FFFFFF", "#5EA3E0",
        "#38C693", "#E88B38", "#E05263", "#9B6BE0"
    ];

    public AppProfile ActiveProfile => _profile;
    public Action? RequestOpenLibrary { get; set; }
    public Action<DeviceListItemViewModel>? RequestOpenDeviceInspector { get; set; }

    public event Action? DevicesRebuilt;
    public event Action<DeviceListItemViewModel, string>? DevicePreviewUpdated;
    public event Action<DeviceListItemViewModel>? DeviceZonesRebuilt;
    public event Action<string>? DeviceStatusChanged;

    [ObservableProperty] private LightingTargetOption? _selectedTarget;
    [ObservableProperty] private bool _isTargetingGlobal = true;
    [ObservableProperty] private bool _isSelectedDeviceFollowingGlobal = true;
    [ObservableProperty] private string _targetSummaryText = string.Empty;

    [ObservableProperty] private LightingMode _globalMode = LightingMode.Static;
    [ObservableProperty] private string _globalPrimaryHex = "#D4A73A";
    [ObservableProperty] private string _globalSecondaryHex = "#4B7399";
    [ObservableProperty] private string _globalCoolHex = "#5EA3E0";
    [ObservableProperty] private string _globalWarmHex = "#D4A73A";
    [ObservableProperty] private string _globalHotHex = "#E05263";
    [ObservableProperty] private string _activeColorSlot = "Primary";
    [ObservableProperty] private string _activePickerHex = "#D4A73A";
    [ObservableProperty] private string _activeColorR = "212";
    [ObservableProperty] private string _activeColorG = "167";
    [ObservableProperty] private string _activeColorB = "58";
    [ObservableProperty] private string _activeColorSlotLabel = "Selected colour";
    [ObservableProperty] private double _globalBrightness = 85;
    [ObservableProperty] private double _globalSpeedHz = 0.4;
    [ObservableProperty] private string _speedDescriptionText = "Gentle · 0.40 Hz";
    [ObservableProperty] private string _globalPreviewHex = "#D4A73A";
    [ObservableProperty] private string _globalRgbReadout = "RGB 212, 167, 58";

    [ObservableProperty] private bool _globalShowColorPicker = true;
    [ObservableProperty] private bool _globalShowBrightness = true;
    [ObservableProperty] private bool _globalShowSpeed;
    [ObservableProperty] private bool _globalShowSecondary;
    [ObservableProperty] private bool _globalShowTempNote;
    [ObservableProperty] private bool _globalIsRainbow;
    [ObservableProperty] private bool _globalIsOff;
    [ObservableProperty] private bool _canSaveTargetToHardware;
    [ObservableProperty] private string _saveTargetHint = "Stores static colour in onboard memory for startup.";

    [ObservableProperty] private int _targetFps = 25;
    [ObservableProperty] private string _pipelineStateText = "Static · 0% CPU";
    [ObservableProperty] private bool _pipelineIsStreaming;
    [ObservableProperty] private string _globalStatusNotice = string.Empty;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private bool _hasControllers;
    [ObservableProperty] private bool _hasPeripherals;
    [ObservableProperty] private bool _hasBridges;
    [ObservableProperty] private bool _hasAnyDevices;
    [ObservableProperty] private int _connectedDeviceCount;
    [ObservableProperty] private int _totalDeviceCount;
    [ObservableProperty] private string _deviceSummaryText = "Scanning devices...";
    [ObservableProperty] private bool _hasFaultedDevices;

    public bool IsRgbEnabled => _profile.GlobalLighting.Mode != LightingMode.Off;
    public string TrayToggleRgbLabel => IsRgbEnabled ? "Turn RGB Off" : "Turn RGB On";
    public string StatusNotice => GlobalStatusNotice;
    public bool CanSaveTargetNow => CanSaveTargetToHardware && !IsBusy;

    partial void OnCanSaveTargetToHardwareChanged(bool value) => OnPropertyChanged(nameof(CanSaveTargetNow));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSaveTargetNow));

    public bool IsEditingPrimarySlot => string.Equals(ActiveColorSlot, "Primary", StringComparison.OrdinalIgnoreCase);
    public bool IsEditingSecondarySlot => string.Equals(ActiveColorSlot, "Secondary", StringComparison.OrdinalIgnoreCase);
    public bool IsEditingCoolSlot => string.Equals(ActiveColorSlot, "Cool", StringComparison.OrdinalIgnoreCase);
    public bool IsEditingWarmSlot => string.Equals(ActiveColorSlot, "Warm", StringComparison.OrdinalIgnoreCase);
    public bool IsEditingHotSlot => string.Equals(ActiveColorSlot, "Hot", StringComparison.OrdinalIgnoreCase);

    public LightingViewModel(CompositionResult comp, AppProfile profile, AppSettings settings, Action saveProfile)
    {
        _comp = comp;
        _profile = profile;
        _settings = settings;
        _saveProfile = saveProfile;
        _targetFps = settings.TargetFrameRateHz;

        RebuildTargetOptions();
        LoadTargetIntoEditor();
    }

    public void AttachProfile(AppProfile profile)
    {
        _profile = profile;
        RebuildDeviceLists();
        LoadTargetIntoEditor();
    }

    public void UpdatePipelineReadout(string stateText, bool isStreaming)
    {
        PipelineStateText = stateText;
        PipelineIsStreaming = isStreaming;
    }

    public void PushAndSave()
    {
        _comp.LightingPipeline.ApplyProfile(_profile);
        _saveProfile();
    }

    private async Task ApplyModuleSettingAsync(
        DeviceListItemViewModel vm,
        ResilientDeviceProxy proxy,
        IRgbDevice dev,
        DeviceLightingConfig cfg,
        string key,
        string value)
    {
        await _moduleSettingGate.WaitAsync();
        try
        {
            await Task.Run(() => proxy.UpdateModuleSetting(key, value));
            BuildZoneModels(vm, dev, cfg);
            DeviceZonesRebuilt?.Invoke(vm);
            _comp.LightingPipeline.ForceRefresh();
        }
        catch (Exception ex)
        {
            DeviceStatusChanged?.Invoke($"Could not update setting '{key}': {ex.Message}");
        }
        finally
        {
            _moduleSettingGate.Release();
        }
    }

    [RelayCommand]
    public async Task RescanAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        GlobalStatusNotice = "Scanning connected USB lighting hardware...";
        DeviceStatusChanged?.Invoke(GlobalStatusNotice);

        try
        {
            var profileSnapshot = _profile.Clone();
            var discoveredCount = await Task.Run(() =>
            {
                var discovered = new List<IRgbDevice>();
                var muted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var rec in _comp.LoadRecords)
                {
                    if (!_comp.FeatureFlags.IsModuleEnabled(rec.ModuleId, true))
                    {
                        muted.Add(rec.ModuleId);
                    }
                }

                foreach (var plugin in _comp.DevicePlugins)
                {
                    try
                    {
                        discovered.AddRange(plugin.DiscoverDevices());
                    }
                    catch (Exception ex)
                    {
                        _comp.EventBus.Publish(new MarinRGB.Abstractions.Events.DiagnosticLogEvent(
                            DiagnosticSeverity.Error, plugin.ModuleId, $"Discovery error: {ex.Message}", DateTimeOffset.UtcNow));
                    }
                }

                foreach (var dev in discovered)
                {
                    if (profileSnapshot.Devices.TryGetValue(dev.DeviceId, out var cfg))
                    {
                        foreach (var kv in cfg.ModuleSettings.OrderBy(kv => kv.Key.EndsWith("_preset", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                        {
                            dev.UpdateModuleSetting(kv.Key, kv.Value);
                        }
                    }
                }

                _comp.LightingPipeline.ReplaceDevices(discovered, muted);
                _comp.LightingPipeline.ApplyProfile(profileSnapshot);
                return discovered.Count;
            });

            RebuildDeviceLists();
            GlobalStatusNotice = discoveredCount switch
            {
                0 => "Scan complete: no RGB devices found.",
                1 => "Scan complete: 1 device ready.",
                _ => $"Scan complete: {discoveredCount} devices ready."
            };
            DeviceStatusChanged?.Invoke(GlobalStatusNotice);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RebuildDeviceLists()
    {
        Controllers.Clear();
        Peripherals.Clear();
        Bridges.Clear();
        AllDevices.Clear();

        foreach (var proxy in _comp.LightingPipeline.Devices)
        {
            var dev = proxy.Device;
            if (!_profile.Devices.TryGetValue(dev.DeviceId, out var cfg))
            {
                cfg = new DeviceLightingConfig
                {
                    DeviceId = dev.DeviceId,
                    Alias = dev.DisplayName,
                    Enabled = true,
                    SyncWithGlobal = true,
                    Mode = _profile.GlobalLighting.Mode,
                    PrimaryColorHex = _profile.GlobalLighting.PrimaryColorHex,
                    Brightness = _profile.GlobalLighting.Brightness,
                    SpeedHz = _profile.GlobalLighting.SpeedHz
                };
                _profile.Devices[dev.DeviceId] = cfg;
            }

            var eff = cfg.SyncWithGlobal ? _profile.GlobalLighting : cfg;
            var vm = new DeviceListItemViewModel(
                dev.DeviceId,
                dev.ModuleId,
                string.IsNullOrWhiteSpace(cfg.Alias) ? dev.DisplayName : cfg.Alias!,
                dev.DisplayName,
                dev.Capabilities.DeviceRoleNote,
                dev.Category,
                isGlobalRow: false,
                proxy: proxy)
            {
                Enabled = cfg.Enabled,
                SyncBadge = cfg.SyncWithGlobal ? "Synced" : "Custom",
                ModeSummary = FormatModeName(eff.Mode),
                PreviewHex = !cfg.Enabled || eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex,
                BrightnessPercent = (int)Math.Round(eff.Brightness * 100),
                ZoneCount = Math.Max(1, dev.Zones.Count)
            };

            vm.EnabledToggled += (item, on) =>
            {
                if (_profile.Devices.TryGetValue(item.DeviceId, out var dc))
                {
                    dc.Enabled = on;
                    PushAndSave();
                    RefreshRowSummaries();
                }
            };

            BuildZoneModels(vm, dev, cfg);

            foreach (var desc in dev.ControlDescriptors)
            {
                var initVal = cfg.ModuleSettings.TryGetValue(desc.Key, out var saved)
                    ? saved
                    : desc.DefaultValue ?? string.Empty;
                vm.ModuleControls.Add(new ModuleControlItemViewModel(
                    desc,
                    initVal,
                    (k, v) =>
                    {
                        cfg.ModuleSettings[k] = v;
                        _saveProfile();
                        _ = ApplyModuleSettingAsync(vm, proxy, dev, cfg, k, v);
                    },
                    async actionKey =>
                    {
                        var (ok, msg) = await Task.Run(() =>
                        {
                            var success = proxy.ExecuteAction(actionKey, out var m);
                            return (success, m);
                        });
                        DeviceStatusChanged?.Invoke(ok ? msg : $"Action failed: {msg}");
                    }));
            }

            AllDevices.Add(vm);
            switch (dev.Category)
            {
                case DeviceCategory.Controller:
                    Controllers.Add(vm);
                    break;
                case DeviceCategory.Bridge:
                    Bridges.Add(vm);
                    break;
                default:
                    Peripherals.Add(vm);
                    break;
            }
        }

        HasControllers = Controllers.Count > 0;
        HasPeripherals = Peripherals.Count > 0;
        HasBridges = Bridges.Count > 0;
        HasAnyDevices = AllDevices.Count > 0;

        RebuildTargetOptions();
        LoadTargetIntoEditor();
        DevicesRebuilt?.Invoke();
    }

    public void RebuildTargetOptions()
    {
        var previousId = SelectedTarget?.DeviceId;
        TargetOptions.Clear();
        var globalOpt = new LightingTargetOption(null, "All devices");
        TargetOptions.Add(globalOpt);
        foreach (var d in AllDevices)
        {
            TargetOptions.Add(new LightingTargetOption(d.DeviceId, d.DisplayName));
        }

        var match = previousId is null
            ? globalOpt
            : TargetOptions.FirstOrDefault(t => string.Equals(t.DeviceId, previousId, StringComparison.OrdinalIgnoreCase)) ?? globalOpt;

        _loadingTarget = true;
        SelectedTarget = match;
        _loadingTarget = false;
    }

    public void BuildZoneModels(DeviceListItemViewModel vm, IRgbDevice dev, DeviceLightingConfig cfg)
    {
        vm.Zones.Clear();
        var eff = cfg.SyncWithGlobal ? _profile.GlobalLighting : cfg;

        for (var i = 0; i < dev.Zones.Count; i++)
        {
            var info = dev.Zones[i];
            cfg.ZoneOverrides.TryGetValue(info.ZoneId, out var zc);
            var isCustom = !cfg.SyncWithGlobal && zc is { UseDeviceColor: false };
            var hex = isCustom && zc is not null ? zc.ColorHex : eff.PrimaryColorHex;
            var enabled = zc?.Enabled ?? true;

            var zvm = new DeviceZoneItemViewModel(info, i, zc?.Alias)
            {
                Enabled = enabled,
                UseCustomColor = isCustom,
                ColorHex = hex,
                LivePreviewHex = !enabled || !cfg.Enabled || eff.Mode == LightingMode.Off ? "#000000" : hex,
                MappingLabel = !enabled ? "Off" : (cfg.SyncWithGlobal ? "Follows global" : (isCustom ? "Custom colour" : "Follows device"))
            };

            zvm.EnabledToggled += (zoneItem, on) =>
            {
                if (!_profile.Devices.TryGetValue(vm.DeviceId, out var dc)) return;
                dc.SyncWithGlobal = false;
                if (!dc.ZoneOverrides.TryGetValue(zoneItem.ZoneId, out var overrideCfg))
                {
                    overrideCfg = new ZoneLightingConfig { ZoneId = zoneItem.ZoneId, ColorHex = zoneItem.ColorHex };
                    dc.ZoneOverrides[zoneItem.ZoneId] = overrideCfg;
                }
                overrideCfg.Enabled = on;
                UpdateZoneLabels(vm, dc);
                PushAndSave();
                RefreshRowSummaries();
                DeviceZonesRebuilt?.Invoke(vm);
            };

            vm.Zones.Add(zvm);
        }

        vm.ZoneCount = Math.Max(1, vm.Zones.Count);
    }

    public void UpdateZoneLabels(DeviceListItemViewModel vm, DeviceLightingConfig cfg)
    {
        var eff = cfg.SyncWithGlobal ? _profile.GlobalLighting : cfg;
        foreach (var z in vm.Zones)
        {
            cfg.ZoneOverrides.TryGetValue(z.ZoneId, out var zc);
            var isCustom = !cfg.SyncWithGlobal && zc is { UseDeviceColor: false };
            z.UseCustomColor = isCustom;
            if (!string.IsNullOrWhiteSpace(zc?.Alias))
            {
                z.DisplayName = zc!.Alias!;
            }
            z.MappingLabel = !z.Enabled
                ? "Off"
                : (cfg.SyncWithGlobal ? "Follows global" : (isCustom ? "Custom colour" : "Follows device"));
            z.LivePreviewHex = !z.Enabled || !cfg.Enabled || eff.Mode == LightingMode.Off
                ? "#000000"
                : (isCustom && zc is not null ? zc.ColorHex : eff.PrimaryColorHex);
        }
    }

    public (int Online, int Total, int Faults) RefreshHealth()
    {
        var online = 0;
        var faults = 0;
        var total = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var item in AllDevices)
        {
            if (item.Proxy is null) continue;
            total++;
            var h = item.Proxy.GetHealth();
            item.IsOnline = h.IsConnected && !h.IsFaulted && !h.IsMuted;
            item.IsFaulted = h.IsFaulted;
            if (item.IsOnline) online++;
            if (item.IsFaulted)
            {
                faults++;
                var retryText = h.NextRetryAtUtc is { } rt
                    ? $" (retrying in {Math.Max(0, (int)(rt - now).TotalSeconds)}s)"
                    : string.Empty;
                item.FaultText = $"{h.FaultReason}{retryText}";
            }
            else if (h.IsMuted)
            {
                item.FaultText = "Module muted in Diagnostics";
            }
            else
            {
                item.FaultText = null;
            }
        }

        ConnectedDeviceCount = online;
        TotalDeviceCount = total;
        HasFaultedDevices = faults > 0;
        DeviceSummaryText = total == 0
            ? "0 devices"
            : faults > 0
                ? $"{online}/{total} devices · {faults} fault"
                : total == 1 ? "1 device" : $"{online} devices";

        UpdateTargetSummaryAndSaveState();
        return (online, total, faults);
    }

    public void UpdatePreview(string deviceId, RenderFrame frame)
    {
        if (frame.IsEmpty) return;
        var hex = frame.Colors[0].ToHex();
        var item = AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            item.PreviewHex = hex;
            for (var i = 0; i < item.Zones.Count; i++)
            {
                var idx = Math.Min(i, frame.Colors.Length - 1);
                item.Zones[i].LivePreviewHex = frame.Colors[idx].ToHex();
            }
            DevicePreviewUpdated?.Invoke(item, hex);
        }

        if (IsTargetingGlobal)
        {
            if (AllDevices.FirstOrDefault()?.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase) == true &&
                _profile.Devices.TryGetValue(deviceId, out var cfg) && cfg.SyncWithGlobal)
            {
                GlobalPreviewHex = hex;
            }
        }
        else if (SelectedTarget?.DeviceId is { } targetId &&
                 string.Equals(targetId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            GlobalPreviewHex = hex;
        }
    }

    [RelayCommand]
    private void OpenLibrary() => RequestOpenLibrary?.Invoke();

    [RelayCommand]
    private void InspectDevice(DeviceListItemViewModel? device)
    {
        if (device is null) return;
        RequestOpenDeviceInspector?.Invoke(device);
    }

    [RelayCommand]
    private void SelectTargetDevice(DeviceListItemViewModel? device)
    {
        if (device is null) return;
        if (!IsTargetingGlobal && string.Equals(SelectedTarget?.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            SelectedTarget = TargetOptions.FirstOrDefault();
            return;
        }
        var opt = TargetOptions.FirstOrDefault(t => string.Equals(t.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase));
        if (opt is not null)
        {
            SelectedTarget = opt;
        }
    }

    [RelayCommand]
    private void ConfigureCurrentTargetZones()
    {
        if (SelectedTarget?.DeviceId is not { } devId) return;
        var dev = AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, devId, StringComparison.OrdinalIgnoreCase));
        if (dev is not null)
        {
            RequestOpenDeviceInspector?.Invoke(dev);
        }
    }

    [RelayCommand]
    private void SyncCurrentDeviceBackToGlobal()
    {
        if (SelectedTarget?.DeviceId is not { } devId) return;
        if (!_profile.Devices.TryGetValue(devId, out var cfg)) return;
        cfg.SyncWithGlobal = true;
        PushAndSave();
        LoadTargetIntoEditor();
        RefreshRowSummaries();
        GlobalStatusNotice = $"{SelectedTarget.DisplayName} is now synced with all devices.";
    }

    [RelayCommand]
    private void SelectColorSlot(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot)) return;
        ActiveColorSlot = slot;
        SyncPickerFromActiveSlot();
    }

    [RelayCommand]
    private void ApplyGlobalSwatch(string hex) => ActivePickerHex = hex;

    [RelayCommand]
    private void ApplyGlobal()
    {
        PushAndSave();
        _comp.LightingPipeline.ForceRefresh();
        var scopeName = IsTargetingGlobal ? "all synced devices" : (SelectedTarget?.DisplayName ?? "device");
        GlobalStatusNotice = GlobalMode == LightingMode.Off
            ? $"Turned lighting off for {scopeName}."
            : $"Applied {FormatModeName(GlobalMode)} at {GlobalBrightness:0}% to {scopeName}.";
    }

    [RelayCommand]
    public async Task SaveTargetToHardwareAsync()
    {
        if (IsTargetingGlobal)
        {
            await SaveAllToHardwareAsync();
            return;
        }

        if (IsBusy || SelectedTarget?.DeviceId is not { } devId) return;
        var devItem = AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, devId, StringComparison.OrdinalIgnoreCase));
        if (devItem?.Proxy is null || !devItem.SupportsHardwareSave)
        {
            GlobalStatusNotice = "This device doesn't have onboard memory. MarinRGB will keep your colour active while running.";
            return;
        }

        var devCfg = _profile.Devices.TryGetValue(devId, out var existing) ? existing : null;
        var eff = devCfg is null || devCfg.SyncWithGlobal ? _profile.GlobalLighting : devCfg;
        var color = devCfg is { Enabled: false }
            ? RgbColor.Black
            : LightingPipeline.ResolveHardwareFallbackColor(eff, devItem.Proxy.Device.Zones);
        var brightness = eff.Brightness;
        var proxy = devItem.Proxy;

        IsBusy = true;
        GlobalStatusNotice = $"Saving static colour to {devItem.DisplayName} onboard memory...";
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var success = proxy.TrySaveHardwareFallback(color, brightness, out var m);
                return (success, m);
            });
            GlobalStatusNotice = ok ? $"Saved to {devItem.DisplayName} onboard memory ({msg})." : $"Could not save to device memory: {msg}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SaveAllToHardwareAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        GlobalStatusNotice = "Saving your static colour into supported device memory...";
        try
        {
            var results = await Task.Run(() => _comp.LightingPipeline.SaveAllToHardwareMemory());
            var saved = results.Count(kv => kv.Value.Success);
            GlobalStatusNotice = results.Count == 0
                ? "No connected devices found to save."
                : $"Saved startup lighting to onboard memory on {saved} of {results.Count} device(s).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ApplyUniformColorAll(string hex, double brightnessPercent = 100)
    {
        if (!RgbColor.TryParseHex(hex, out var parsed)) return;
        _profile.GlobalLighting.Mode = LightingMode.Static;
        _profile.GlobalLighting.PrimaryColorHex = parsed.ToHex();
        _profile.GlobalLighting.Brightness = Math.Clamp(brightnessPercent / 100.0, 0.0, 1.0);

        foreach (var dev in _profile.Devices.Values)
        {
            dev.Enabled = true;
            dev.SyncWithGlobal = true;
            foreach (var zc in dev.ZoneOverrides.Values)
            {
                zc.Enabled = true;
                zc.UseDeviceColor = true;
            }
        }

        if (TargetOptions.Count > 0)
        {
            _loadingTarget = true;
            SelectedTarget = TargetOptions[0];
            _loadingTarget = false;
        }

        LoadTargetIntoEditor();
        DevicesRebuilt?.Invoke();
        PushAndSave();
        RefreshRowSummaries();
    }

    [RelayCommand]
    public void ToggleRgb()
    {
        if (_profile.GlobalLighting.Mode == LightingMode.Off)
        {
            _profile.GlobalLighting.Mode = _lastNonOffMode == LightingMode.Off ? LightingMode.Static : _lastNonOffMode;
            GlobalStatusNotice = $"Lighting turned on ({FormatModeName(_profile.GlobalLighting.Mode)}).";
        }
        else
        {
            _lastNonOffMode = _profile.GlobalLighting.Mode;
            _profile.GlobalLighting.Mode = LightingMode.Off;
            GlobalStatusNotice = "Lighting turned off.";
        }

        LoadTargetIntoEditor();
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnSelectedTargetChanged(LightingTargetOption? value)
    {
        if (_loadingTarget) return;
        LoadTargetIntoEditor();
    }

    partial void OnActiveColorSlotChanged(string value)
    {
        OnPropertyChanged(nameof(IsEditingPrimarySlot));
        OnPropertyChanged(nameof(IsEditingSecondarySlot));
        OnPropertyChanged(nameof(IsEditingCoolSlot));
        OnPropertyChanged(nameof(IsEditingWarmSlot));
        OnPropertyChanged(nameof(IsEditingHotSlot));

        ActiveColorSlotLabel = value switch
        {
            "Secondary" => "End colour",
            "Cool" => "Cool colour (35°C)",
            "Warm" => "Warm colour (60°C)",
            "Hot" => "Hot colour (85°C)",
            _ => GlobalMode == LightingMode.SmoothGradient ? "Start colour" : "Selected colour"
        };
    }

    partial void OnActivePickerHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        GlobalRgbReadout = $"RGB {parsed.R}, {parsed.G}, {parsed.B}";
        if (!_syncingRgb)
        {
            _syncingRgb = true;
            ActiveColorR = parsed.R.ToString();
            ActiveColorG = parsed.G.ToString();
            ActiveColorB = parsed.B.ToString();
            _syncingRgb = false;
        }
        if (_syncingPicker || _loadingTarget) return;

        var cleanHex = parsed.ToHex();
        switch (ActiveColorSlot)
        {
            case "Secondary":
                GlobalSecondaryHex = cleanHex;
                break;
            case "Cool":
                GlobalCoolHex = cleanHex;
                break;
            case "Warm":
                GlobalWarmHex = cleanHex;
                break;
            case "Hot":
                GlobalHotHex = cleanHex;
                break;
            default:
                GlobalPrimaryHex = cleanHex;
                break;
        }
    }

    partial void OnActiveColorRChanged(string value) => TryApplyRgbInputs();
    partial void OnActiveColorGChanged(string value) => TryApplyRgbInputs();
    partial void OnActiveColorBChanged(string value) => TryApplyRgbInputs();

    public void NormalizeColorInputs()
    {
        SyncPickerFromActiveSlot();
    }

    private void TryApplyRgbInputs()
    {
        if (_syncingRgb || _syncingPicker || _loadingTarget) return;
        if (!int.TryParse(ActiveColorR, out var r) ||
            !int.TryParse(ActiveColorG, out var g) ||
            !int.TryParse(ActiveColorB, out var b))
        {
            return;
        }

        var cr = (byte)Math.Clamp(r, 0, 255);
        var cg = (byte)Math.Clamp(g, 0, 255);
        var cb = (byte)Math.Clamp(b, 0, 255);
        var clamped = new RgbColor(cr, cg, cb);

        _syncingRgb = true;
        if (r != cr) ActiveColorR = cr.ToString();
        if (g != cg) ActiveColorG = cg.ToString();
        if (b != cb) ActiveColorB = cb.ToString();
        ActivePickerHex = clamped.ToHex();
        _syncingRgb = false;
    }

    partial void OnGlobalModeChanged(LightingMode value)
    {
        if (IsTargetingGlobal && value != LightingMode.Off)
        {
            _lastNonOffMode = value;
        }

        // Reset slot to a valid slot for the newly chosen mode
        if (value == LightingMode.TempReactive && ActiveColorSlot is not ("Cool" or "Warm" or "Hot"))
        {
            ActiveColorSlot = "Cool";
        }
        else if (value != LightingMode.SmoothGradient && value != LightingMode.TempReactive)
        {
            ActiveColorSlot = "Primary";
        }
        else if (value == LightingMode.SmoothGradient && ActiveColorSlot is not ("Primary" or "Secondary"))
        {
            ActiveColorSlot = "Primary";
        }

        OnPropertyChanged(nameof(IsRgbEnabled));
        OnPropertyChanged(nameof(TrayToggleRgbLabel));
        UpdateGlobalModeFlags();
        SyncPickerFromActiveSlot();

        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.Mode = value;
        UpdateGlobalPreview();
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalPrimaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        UpdateGlobalPreview();
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.PrimaryColorHex = parsed.ToHex();
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalSecondaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.SecondaryColorHex = parsed.ToHex();
        PushAndSave();
    }

    partial void OnGlobalCoolHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.CoolColorHex = parsed.ToHex();
        PushAndSave();
    }

    partial void OnGlobalWarmHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.WarmColorHex = parsed.ToHex();
        PushAndSave();
    }

    partial void OnGlobalHotHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.HotColorHex = parsed.ToHex();
        PushAndSave();
    }

    partial void OnGlobalBrightnessChanged(double value)
    {
        UpdateGlobalPreview();
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.Brightness = Math.Clamp(value / 100.0, 0.0, 1.0);
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalSpeedHzChanged(double value)
    {
        UpdateSpeedDescription();
        if (_loadingTarget) return;
        var cfg = ResolveCurrentTargetConfigForWrite();
        cfg.SpeedHz = Math.Clamp(value, 0.05, 2.0);
        PushAndSave();
    }

    partial void OnTargetFpsChanged(int value)
    {
        var clamped = Math.Clamp(value, 5, 60);
        _settings.TargetFrameRateHz = clamped;
        _comp.LightingPipeline.SetTargetFrameRate(clamped);
        _comp.ProfileStore.SaveSettings(_settings);
    }

    private DeviceLightingConfig ResolveCurrentTargetConfigForRead()
    {
        if (SelectedTarget?.DeviceId is not { } devId)
        {
            return _profile.GlobalLighting;
        }

        if (_profile.Devices.TryGetValue(devId, out var devCfg))
        {
            return devCfg.SyncWithGlobal ? _profile.GlobalLighting : devCfg;
        }

        return _profile.GlobalLighting;
    }

    private DeviceLightingConfig ResolveCurrentTargetConfigForWrite()
    {
        if (SelectedTarget?.DeviceId is not { } devId)
        {
            return _profile.GlobalLighting;
        }

        if (!_profile.Devices.TryGetValue(devId, out var devCfg))
        {
            devCfg = _profile.GlobalLighting.Clone();
            devCfg.DeviceId = devId;
            _profile.Devices[devId] = devCfg;
        }

        if (devCfg.SyncWithGlobal)
        {
            // Seed independent settings from global before detaching so unmodified fields stay consistent.
            devCfg.Mode = _profile.GlobalLighting.Mode;
            devCfg.PrimaryColorHex = _profile.GlobalLighting.PrimaryColorHex;
            devCfg.SecondaryColorHex = _profile.GlobalLighting.SecondaryColorHex;
            devCfg.Brightness = _profile.GlobalLighting.Brightness;
            devCfg.SpeedHz = _profile.GlobalLighting.SpeedHz;
            devCfg.CoolColorHex = _profile.GlobalLighting.CoolColorHex;
            devCfg.WarmColorHex = _profile.GlobalLighting.WarmColorHex;
            devCfg.HotColorHex = _profile.GlobalLighting.HotColorHex;
            devCfg.SyncWithGlobal = false;
            IsSelectedDeviceFollowingGlobal = false;
            UpdateTargetSummaryAndSaveState();
        }

        return devCfg;
    }

    public void LoadTargetIntoEditor()
    {
        _loadingTarget = true;
        IsTargetingGlobal = SelectedTarget?.IsGlobal ?? true;

        if (!IsTargetingGlobal && SelectedTarget?.DeviceId is { } devId && _profile.Devices.TryGetValue(devId, out var dCfg))
        {
            IsSelectedDeviceFollowingGlobal = dCfg.SyncWithGlobal;
        }
        else
        {
            IsSelectedDeviceFollowingGlobal = true;
        }

        foreach (var item in AllDevices)
        {
            item.IsActiveLightingTarget = !IsTargetingGlobal &&
                string.Equals(SelectedTarget?.DeviceId, item.DeviceId, StringComparison.OrdinalIgnoreCase);
        }

        var g = ResolveCurrentTargetConfigForRead();
        GlobalMode = g.Mode;
        GlobalPrimaryHex = g.PrimaryColorHex;
        GlobalSecondaryHex = g.SecondaryColorHex;
        GlobalCoolHex = string.IsNullOrWhiteSpace(g.CoolColorHex) ? "#5EA3E0" : g.CoolColorHex;
        GlobalWarmHex = string.IsNullOrWhiteSpace(g.WarmColorHex) ? "#D4A73A" : g.WarmColorHex;
        GlobalHotHex = string.IsNullOrWhiteSpace(g.HotColorHex) ? "#E05263" : g.HotColorHex;
        GlobalBrightness = Math.Round(g.Brightness * 100);
        GlobalSpeedHz = g.SpeedHz;

        ActiveColorSlot = g.Mode == LightingMode.TempReactive ? "Cool" : "Primary";
        UpdateGlobalModeFlags();
        UpdateSpeedDescription();
        SyncPickerFromActiveSlot();
        UpdateGlobalPreview();
        UpdateTargetSummaryAndSaveState();
        OnPropertyChanged(nameof(IsRgbEnabled));
        OnPropertyChanged(nameof(TrayToggleRgbLabel));
        _loadingTarget = false;
    }

    private void SyncPickerFromActiveSlot()
    {
        var hex = ActiveColorSlot switch
        {
            "Secondary" => GlobalSecondaryHex,
            "Cool" => GlobalCoolHex,
            "Warm" => GlobalWarmHex,
            "Hot" => GlobalHotHex,
            _ => GlobalPrimaryHex
        };

        _syncingPicker = true;
        ActivePickerHex = hex;
        if (RgbColor.TryParseHex(hex, out var c))
        {
            GlobalRgbReadout = $"RGB {c.R}, {c.G}, {c.B}";
            _syncingRgb = true;
            ActiveColorR = c.R.ToString();
            ActiveColorG = c.G.ToString();
            ActiveColorB = c.B.ToString();
            _syncingRgb = false;
        }
        _syncingPicker = false;
    }

    private void UpdateTargetSummaryAndSaveState()
    {
        if (IsTargetingGlobal)
        {
            var romCount = AllDevices.Count(d => d.SupportsHardwareSave);
            TargetSummaryText = string.Empty;
            CanSaveTargetToHardware = romCount > 0;
            SaveTargetHint = romCount > 0
                ? $"Save static colour to onboard memory on {romCount} supported device(s)."
                : (AllDevices.Count == 0
                    ? "Connect a device with onboard memory to save startup lighting."
                    : "None of the detected devices support onboard memory.");
        }
        else if (SelectedTarget?.DeviceId is { } devId)
        {
            var item = AllDevices.FirstOrDefault(d => string.Equals(d.DeviceId, devId, StringComparison.OrdinalIgnoreCase));
            TargetSummaryText = IsSelectedDeviceFollowingGlobal ? "Following all devices" : "Custom";
            CanSaveTargetToHardware = item?.SupportsHardwareSave ?? false;
            SaveTargetHint = CanSaveTargetToHardware
                ? (item?.HardwareSaveNote ?? "Save static colour to onboard memory.")
                : "Software-controlled only (no onboard memory).";
        }
    }

    private void UpdateSpeedDescription()
    {
        var label = GlobalSpeedHz switch
        {
            <= 0.30 => "Calm",
            <= 0.70 => "Gentle",
            <= 1.25 => "Medium",
            _ => "Fast"
        };
        SpeedDescriptionText = $"{label} · {GlobalSpeedHz:0.00} Hz";
    }

    private void UpdateGlobalModeFlags()
    {
        GlobalIsOff = GlobalMode == LightingMode.Off;
        GlobalIsRainbow = GlobalMode == LightingMode.Rainbow;
        GlobalShowSecondary = GlobalMode == LightingMode.SmoothGradient;
        GlobalShowTempNote = GlobalMode == LightingMode.TempReactive;
        GlobalShowColorPicker = GlobalMode is LightingMode.Static or LightingMode.Breathing or LightingMode.SmoothGradient or LightingMode.TempReactive;
        GlobalShowBrightness = GlobalMode != LightingMode.Off;
        GlobalShowSpeed = GlobalMode is LightingMode.Breathing or LightingMode.SmoothGradient or LightingMode.Rainbow;
        ActiveColorSlotLabel = ActiveColorSlot switch
        {
            "Secondary" => "End colour",
            "Cool" => "Cool colour (35°C)",
            "Warm" => "Warm colour (60°C)",
            "Hot" => "Hot colour (85°C)",
            _ => GlobalMode == LightingMode.SmoothGradient ? "Start colour" : "Selected colour"
        };
    }

    private void UpdateGlobalPreview()
    {
        if (GlobalMode == LightingMode.Off)
        {
            GlobalPreviewHex = "#000000";
        }
        else if (RgbColor.TryParseHex(GlobalPrimaryHex, out var c))
        {
            GlobalPreviewHex = c.Scale(GlobalBrightness / 100.0).ToHex();
        }
    }

    public void RefreshRowSummaries()
    {
        foreach (var item in AllDevices)
        {
            if (!_profile.Devices.TryGetValue(item.DeviceId, out var cfg)) continue;
            var eff = cfg.SyncWithGlobal ? _profile.GlobalLighting : cfg;
            item.SyncBadge = cfg.SyncWithGlobal ? "Synced" : "Custom";
            item.ModeSummary = FormatModeName(eff.Mode);
            item.PreviewHex = !cfg.Enabled || eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex;
            item.BrightnessPercent = (int)Math.Round(eff.Brightness * 100);
            UpdateZoneLabels(item, cfg);
        }
        UpdateTargetSummaryAndSaveState();
    }

    public static string FormatModeName(LightingMode mode) => FriendlyModeNameConverter.Format(mode);
}

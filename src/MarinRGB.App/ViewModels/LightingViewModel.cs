using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.App.Converters;

namespace MarinRGB.App.ViewModels;

/// <summary>
/// Manages the Global Lighting studio workspace, hardware device inventory, health polling,
/// and live preview updates. Per-device &amp; per-zone inspector logic lives in DevicesViewModel.
/// </summary>
public sealed partial class LightingViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly AppSettings _settings;
    private readonly Action _saveProfile;
    private AppProfile _profile;
    private bool _loadingGlobal;
    private LightingMode _lastNonOffMode = LightingMode.Static;

    public ObservableCollection<DeviceListItemViewModel> Controllers { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> Peripherals { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> Bridges { get; } = new();
    public ObservableCollection<DeviceListItemViewModel> AllDevices { get; } = new();

    public IReadOnlyList<int> FpsOptions { get; } = [15, 25, 30, 60];

    public IReadOnlyList<string> QuickSwatches { get; } =
    [
        "#4F8CFF", "#38BDF8", "#34D399", "#D4A73A",
        "#F97316", "#F43F5E", "#A855F7", "#FFFFFF"
    ];

    public AppProfile ActiveProfile => _profile;
    public Action? RequestOpenLibrary { get; set; }
    public Action<DeviceListItemViewModel>? RequestOpenDeviceInspector { get; set; }

    public event Action? DevicesRebuilt;
    public event Action<DeviceListItemViewModel, string>? DevicePreviewUpdated;
    public event Action<DeviceListItemViewModel>? DeviceZonesRebuilt;
    public event Action<string>? DeviceStatusChanged;

    [ObservableProperty] private LightingMode _globalMode = LightingMode.Static;
    [ObservableProperty] private string _globalPrimaryHex = "#D4A73A";
    [ObservableProperty] private string _globalSecondaryHex = "#3C6E9C";
    [ObservableProperty] private double _globalBrightness = 85;
    [ObservableProperty] private double _globalSpeedHz = 0.4;
    [ObservableProperty] private string _globalPreviewHex = "#D4A73A";
    [ObservableProperty] private string _globalRgbReadout = "RGB 212, 167, 58";
    [ObservableProperty] private bool _globalShowSpeed;
    [ObservableProperty] private bool _globalShowSecondary;
    [ObservableProperty] private bool _globalShowTempNote;
    [ObservableProperty] private bool _globalIsRainbow;
    [ObservableProperty] private bool _isInspectorOpen = true;
    [ObservableProperty] private int _targetFps = 25;
    [ObservableProperty] private string _pipelineStateText = "Static · 0% CPU";
    [ObservableProperty] private bool _pipelineIsStreaming;
    [ObservableProperty] private string _globalStatusNotice = string.Empty;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private bool _hasControllers;
    [ObservableProperty] private bool _hasPeripherals;
    [ObservableProperty] private bool _hasBridges;
    [ObservableProperty] private bool _hasAnyDevices;
    [ObservableProperty] private string _deviceSummaryText = "0/0 online";
    [ObservableProperty] private bool _hasFaultedDevices;

    public bool IsRgbEnabled => GlobalMode != LightingMode.Off;
    public string TrayToggleRgbLabel => IsRgbEnabled ? "Turn RGB Off" : "Turn RGB On";
    public string StatusNotice => GlobalStatusNotice;

    public LightingViewModel(CompositionResult comp, AppProfile profile, AppSettings settings, Action saveProfile)
    {
        _comp = comp;
        _profile = profile;
        _settings = settings;
        _saveProfile = saveProfile;
        _targetFps = settings.TargetFrameRateHz;
        LoadGlobalFromProfile();
    }

    public void AttachProfile(AppProfile profile)
    {
        _profile = profile;
        LoadGlobalFromProfile();
        RebuildDeviceLists();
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

    [RelayCommand]
    public async Task RescanAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        GlobalStatusNotice = "Scanning USB HID devices...";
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
                        // Apply presets before explicit numeric counts so custom LED overrides are never clobbered.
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
            GlobalStatusNotice = $"Scan complete · {discoveredCount} device(s) detected.";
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
                dev.Capabilities.DeviceRoleNote,
                dev.Category,
                isGlobalRow: false,
                proxy: proxy)
            {
                Enabled = cfg.Enabled,
                SyncBadge = cfg.SyncWithGlobal ? "Synced" : "Custom",
                ModeSummary = FormatModeName(eff.Mode),
                PreviewHex = eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex,
                BrightnessPercent = (int)Math.Round(eff.Brightness * 100),
                ZoneCount = Math.Max(1, dev.Zones.Count)
            };

            vm.EnabledToggled += (item, on) =>
            {
                if (_profile.Devices.TryGetValue(item.DeviceId, out var dc))
                {
                    dc.Enabled = on;
                    PushAndSave();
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
                        _ = Task.Run(() => proxy.UpdateModuleSetting(k, v));
                        BuildZoneModels(vm, dev, cfg);
                        DeviceZonesRebuilt?.Invoke(vm);
                        _comp.LightingPipeline.ForceRefresh();
                        _saveProfile();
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

        DevicesRebuilt?.Invoke();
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

            var zvm = new DeviceZoneItemViewModel(info, i)
            {
                Enabled = enabled,
                UseCustomColor = isCustom,
                ColorHex = hex,
                LivePreviewHex = !enabled || eff.Mode == LightingMode.Off ? "#000000" : hex,
                MappingLabel = !enabled ? "Off" : (cfg.SyncWithGlobal ? "Global Sync" : (isCustom ? "Custom Zone" : "Device Color"))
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
            z.MappingLabel = !z.Enabled
                ? "Off"
                : (cfg.SyncWithGlobal ? "Global Sync" : (isCustom ? "Custom Zone" : "Device Color"));
            z.LivePreviewHex = !z.Enabled || eff.Mode == LightingMode.Off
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
                    ? $" (retry {Math.Max(0, (int)(rt - now).TotalSeconds)}s)"
                    : string.Empty;
                item.FaultText = $"{h.FaultReason}{retryText}";
            }
            else if (h.IsMuted)
            {
                item.FaultText = "Module disabled in Diagnostics";
            }
            else
            {
                item.FaultText = null;
            }
        }

        DeviceSummaryText = faults > 0 ? $"{online}/{total} online · {faults} fault" : $"{online}/{total} online";
        HasFaultedDevices = faults > 0;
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

        if (AllDevices.FirstOrDefault()?.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase) == true &&
            _profile.Devices.TryGetValue(deviceId, out var cfg) && cfg.SyncWithGlobal)
        {
            GlobalPreviewHex = hex;
        }
    }

    [RelayCommand]
    private void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    [RelayCommand]
    private void OpenLibrary() => RequestOpenLibrary?.Invoke();

    [RelayCommand]
    private void InspectDevice(DeviceListItemViewModel? device)
    {
        if (device is null) return;
        RequestOpenDeviceInspector?.Invoke(device);
    }

    [RelayCommand]
    private void ApplyGlobalSwatch(string hex) => GlobalPrimaryHex = hex;

    [RelayCommand]
    private void ApplyGlobal()
    {
        PushAndSave();
        _comp.LightingPipeline.ForceRefresh();
        GlobalStatusNotice = $"Live frame pushed · {FormatModeName(GlobalMode)} ({GlobalPrimaryHex}) at {GlobalBrightness:0}%.";
    }

    [RelayCommand]
    public async Task SaveAllToHardwareAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        GlobalStatusNotice = "Writing static fallback to onboard hardware ROM...";
        try
        {
            var results = await Task.Run(() => _comp.LightingPipeline.SaveAllToHardwareMemory());
            var saved = results.Count(kv => kv.Value.Success);
            GlobalStatusNotice = $"Wrote onboard ROM fallback on {saved}/{results.Count} supported device(s).";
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
            dev.ZoneOverrides.Clear();
        }

        LoadGlobalFromProfile();
        DevicesRebuilt?.Invoke();
        PushAndSave();
        RefreshRowSummaries();
    }

    [RelayCommand]
    public void ToggleRgb()
    {
        if (GlobalMode == LightingMode.Off)
        {
            GlobalMode = _lastNonOffMode == LightingMode.Off ? LightingMode.Static : _lastNonOffMode;
            GlobalStatusNotice = $"RGB turned on ({FormatModeName(GlobalMode)}).";
        }
        else
        {
            _lastNonOffMode = GlobalMode;
            GlobalMode = LightingMode.Off;
            GlobalStatusNotice = "RGB turned off.";
        }
    }

    partial void OnGlobalModeChanged(LightingMode value)
    {
        if (value != LightingMode.Off)
        {
            _lastNonOffMode = value;
        }
        OnPropertyChanged(nameof(IsRgbEnabled));
        OnPropertyChanged(nameof(TrayToggleRgbLabel));
        UpdateGlobalModeFlags();
        if (_loadingGlobal) return;
        _profile.GlobalLighting.Mode = value;
        UpdateGlobalPreview();
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalPrimaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        GlobalRgbReadout = $"RGB {parsed.R}, {parsed.G}, {parsed.B}";
        UpdateGlobalPreview();
        if (_loadingGlobal) return;
        _profile.GlobalLighting.PrimaryColorHex = parsed.ToHex();
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalSecondaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var parsed)) return;
        if (_loadingGlobal) return;
        _profile.GlobalLighting.SecondaryColorHex = parsed.ToHex();
        PushAndSave();
    }

    partial void OnGlobalBrightnessChanged(double value)
    {
        UpdateGlobalPreview();
        if (_loadingGlobal) return;
        _profile.GlobalLighting.Brightness = Math.Clamp(value / 100.0, 0.0, 1.0);
        PushAndSave();
        RefreshRowSummaries();
    }

    partial void OnGlobalSpeedHzChanged(double value)
    {
        if (_loadingGlobal) return;
        _profile.GlobalLighting.SpeedHz = Math.Clamp(value, 0.05, 2.0);
        PushAndSave();
    }

    partial void OnTargetFpsChanged(int value)
    {
        var clamped = Math.Clamp(value, 5, 60);
        _settings.TargetFrameRateHz = clamped;
        _comp.LightingPipeline.SetTargetFrameRate(clamped);
        _comp.ProfileStore.SaveSettings(_settings);
    }

    private void LoadGlobalFromProfile()
    {
        _loadingGlobal = true;
        var g = _profile.GlobalLighting;
        GlobalMode = g.Mode;
        GlobalPrimaryHex = g.PrimaryColorHex;
        GlobalSecondaryHex = g.SecondaryColorHex;
        GlobalBrightness = Math.Round(g.Brightness * 100);
        GlobalSpeedHz = g.SpeedHz;
        if (RgbColor.TryParseHex(g.PrimaryColorHex, out var c))
        {
            GlobalRgbReadout = $"RGB {c.R}, {c.G}, {c.B}";
        }
        UpdateGlobalModeFlags();
        UpdateGlobalPreview();
        _loadingGlobal = false;
    }

    private void UpdateGlobalModeFlags()
    {
        GlobalShowSpeed = GlobalMode is LightingMode.Breathing or LightingMode.SmoothGradient or LightingMode.Rainbow;
        GlobalShowSecondary = GlobalMode == LightingMode.SmoothGradient;
        GlobalShowTempNote = GlobalMode == LightingMode.TempReactive;
        GlobalIsRainbow = GlobalMode == LightingMode.Rainbow;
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
            item.PreviewHex = eff.Mode == LightingMode.Off ? "#000000" : eff.PrimaryColorHex;
            item.BrightnessPercent = (int)Math.Round(eff.Brightness * 100);
            UpdateZoneLabels(item, cfg);
        }
    }

    public static string FormatModeName(LightingMode mode) => FriendlyModeNameConverter.Format(mode);
}

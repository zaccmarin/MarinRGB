namespace MarinRGB.Abstractions.Models;

public sealed class AppProfile
{
    public string Name { get; set; } = "Default";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DeviceLightingConfig GlobalLighting { get; set; } = new()
    {
        DeviceId = "global",
        Alias = "All Devices (Sync)",
        Mode = LightingMode.Static,
        PrimaryColorHex = "#D4A73A",
        SecondaryColorHex = "#4B6E9A",
        Brightness = 0.85,
        SpeedHz = 0.4
    };
    private Dictionary<string, DeviceLightingConfig> _devices = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, FanCurveConfig> _fanCurves = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, DeviceLightingConfig> Devices
    {
        get => _devices;
        set => _devices = EnsureOrdinalIgnoreCase(value);
    }

    public Dictionary<string, FanCurveConfig> FanCurves
    {
        get => _fanCurves;
        set => _fanCurves = EnsureOrdinalIgnoreCase(value);
    }

    public CoolingPresetMode? CoolingPreset { get; set; }

    public List<LightingPreset> CustomPresets { get; set; } = new();

    private static Dictionary<string, T> EnsureOrdinalIgnoreCase<T>(Dictionary<string, T>? source) =>
        source is null
            ? new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase)
            : ReferenceEquals(source.Comparer, StringComparer.OrdinalIgnoreCase)
                ? source
                : new Dictionary<string, T>(source, StringComparer.OrdinalIgnoreCase);

    public AppProfile Clone() => new()
    {
        Name = Name,
        UpdatedAtUtc = UpdatedAtUtc,
        GlobalLighting = GlobalLighting.Clone(),
        Devices = Devices.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase),
        FanCurves = FanCurves.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase),
        CoolingPreset = CoolingPreset,
        CustomPresets = CustomPresets.ToList()
    };
}

public sealed class AppSettings
{
    public string ActiveProfileName { get; set; } = "Default";
    public bool MinimizeToTray { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool HasCompletedFirstRunSetup { get; set; } = false;
    public bool DismissedLightingGuide { get; set; } = false;
    public bool ShowHints { get; set; } = false;
    public bool PreferAdvancedCooling { get; set; } = false;
    public int TelemetryPollIntervalMs { get; set; } = 1000;
    public int TargetFrameRateHz { get; set; } = 25;
}

public sealed class FeatureFlagsConfig
{
    private Dictionary<string, bool> _modules = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, bool> _flags = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, bool> Modules
    {
        get => _modules;
        set => _modules = value is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : ReferenceEquals(value.Comparer, StringComparer.OrdinalIgnoreCase)
                ? value
                : new Dictionary<string, bool>(value, StringComparer.OrdinalIgnoreCase);
    }

    public Dictionary<string, bool> Flags
    {
        get => _flags;
        set => _flags = value is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : ReferenceEquals(value.Comparer, StringComparer.OrdinalIgnoreCase)
                ? value
                : new Dictionary<string, bool>(value, StringComparer.OrdinalIgnoreCase);
    }
}

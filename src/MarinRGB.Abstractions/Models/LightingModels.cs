namespace MarinRGB.Abstractions.Models;

public sealed record RgbZoneInfo(
    string ZoneId,
    string DisplayName,
    int LedCount,
    bool IsAddressable);

public sealed record EffectParameterDescriptor(
    string Key,
    string Label,
    ControlKind Kind,
    string? Unit = null,
    double Min = 0,
    double Max = 1,
    double Step = 0.05,
    string? DefaultValue = null);

public sealed class ZoneLightingConfig
{
    public string ZoneId { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public bool Enabled { get; set; } = true;
    public bool UseDeviceColor { get; set; } = true;
    public string ColorHex { get; set; } = "#D4A73A";

    public ZoneLightingConfig Clone() => new()
    {
        ZoneId = ZoneId,
        Alias = Alias,
        Enabled = Enabled,
        UseDeviceColor = UseDeviceColor,
        ColorHex = ColorHex
    };
}

public sealed class DeviceLightingConfig
{
    public string DeviceId { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public bool Enabled { get; set; } = true;
    public bool SyncWithGlobal { get; set; } = true;
    public LightingMode Mode { get; set; } = LightingMode.Static;
    public string PrimaryColorHex { get; set; } = "#D4A73A";
    public string SecondaryColorHex { get; set; } = "#3A6EA5";
    public double Brightness { get; set; } = 0.85;
    public double SpeedHz { get; set; } = 0.5;
    public string TempSensorId { get; set; } = "virtual:max-cpu-gpu";
    public double TempMinC { get; set; } = 35.0;
    public double TempMaxC { get; set; } = 85.0;
    public string CoolColorHex { get; set; } = "#2B9ED8";
    public string WarmColorHex { get; set; } = "#D4A73A";
    public string HotColorHex { get; set; } = "#D94B43";
    private Dictionary<string, string> _moduleSettings = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ZoneLightingConfig> _zoneOverrides = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> ModuleSettings
    {
        get => _moduleSettings;
        set => _moduleSettings = EnsureOrdinalIgnoreCase(value);
    }

    public Dictionary<string, ZoneLightingConfig> ZoneOverrides
    {
        get => _zoneOverrides;
        set => _zoneOverrides = EnsureOrdinalIgnoreCase(value);
    }

    private static Dictionary<string, T> EnsureOrdinalIgnoreCase<T>(Dictionary<string, T>? source) =>
        source is null
            ? new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase)
            : ReferenceEquals(source.Comparer, StringComparer.OrdinalIgnoreCase)
                ? source
                : new Dictionary<string, T>(source, StringComparer.OrdinalIgnoreCase);

    public DeviceLightingConfig Clone() => new()
    {
        DeviceId = DeviceId,
        Alias = Alias,
        Enabled = Enabled,
        SyncWithGlobal = SyncWithGlobal,
        Mode = Mode,
        PrimaryColorHex = PrimaryColorHex,
        SecondaryColorHex = SecondaryColorHex,
        Brightness = Brightness,
        SpeedHz = SpeedHz,
        TempSensorId = TempSensorId,
        TempMinC = TempMinC,
        TempMaxC = TempMaxC,
        CoolColorHex = CoolColorHex,
        WarmColorHex = WarmColorHex,
        HotColorHex = HotColorHex,
        ModuleSettings = new Dictionary<string, string>(ModuleSettings, StringComparer.OrdinalIgnoreCase),
        ZoneOverrides = ZoneOverrides.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase)
    };
}

public sealed record LightingPreset(
    string Id,
    string Name,
    string Description,
    LightingMode Mode,
    string PrimaryColorHex,
    string SecondaryColorHex,
    double Brightness,
    double SpeedHz,
    string? CoolColorHex = null,
    string? WarmColorHex = null,
    string? HotColorHex = null,
    bool IsBuiltIn = true);

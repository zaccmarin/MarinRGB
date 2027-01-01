using MarinRGB.Abstractions.Models;

namespace MarinRGB.Abstractions.Manifests;

/// <summary>
/// Declarative JSON manifest scanned and validated BEFORE any module assembly is loaded into DI.
/// </summary>
public sealed class ModuleManifest
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string MinAbstractionsVersion { get; set; } = "1.0.0";
    public ModuleCategory Category { get; set; } = ModuleCategory.RgbDevice;
    public ModuleLifecycleMode LifecycleMode { get; set; } = ModuleLifecycleMode.RuntimeToggleable;
    public string AssemblyName { get; set; } = string.Empty;
    public string EntryType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DeviceCapabilityDescriptor? Capabilities { get; set; }
    public DeviceSafetyLimits SafetyLimits { get; set; } = new();
    private Dictionary<string, bool> _defaultFeatureFlags = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> DefaultFeatureFlags
    {
        get => _defaultFeatureFlags;
        set => _defaultFeatureFlags = value is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : ReferenceEquals(value.Comparer, StringComparer.OrdinalIgnoreCase)
                ? value
                : new Dictionary<string, bool>(value, StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class DeviceCapabilityDescriptor
{
    public bool SupportsDirectStreaming { get; set; } = true;
    public bool SupportsHardwareSave { get; set; }
    public int? KeepAliveIntervalMs { get; set; }
    public int MaxFrameRateHz { get; set; } = 30;
    public DeviceCategory DeviceCategory { get; set; } = DeviceCategory.Peripheral;
    public string DeviceRoleNote { get; set; } = string.Empty;
    public string HardwareSaveNote { get; set; } = string.Empty;
}

public sealed class DeviceSafetyLimits
{
    public int MinWriteIntervalMs { get; set; } = 16;
    public int MaxConsecutiveErrorsBeforeTrip { get; set; } = 3;
    public BusLockScope BusLockScope { get; set; } = BusLockScope.ProcessLocal;
    public string? GlobalMutexName { get; set; }
    public double MinFanDutyFloorPercent { get; set; } = 20.0;
}

public sealed record ModuleControlOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record ModuleControlDescriptor(
    string Key,
    string Label,
    string Group,
    ControlKind Kind,
    string? Unit = null,
    double Min = 0,
    double Max = 100,
    double Step = 1,
    IReadOnlyList<ModuleControlOption>? Options = null,
    string? DefaultValue = null,
    string? ActionHint = null);

public sealed record ModuleLoadRecord(
    string ModuleId,
    string Name,
    string Version,
    ModuleCategory Category,
    ModuleLifecycleMode LifecycleMode,
    ModuleLoadStatus Status,
    string Reason,
    string ManifestPath,
    ModuleManifest? Manifest = null,
    bool RuntimeEnabled = true,
    bool RestartRequiredPending = false);

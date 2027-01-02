namespace MarinRGB.Abstractions.Models;

public enum DeviceCategory
{
    Controller,
    Peripheral,
    Bridge
}

public enum ModuleCategory
{
    RgbDevice,
    EffectPack,
    CoolingTelemetry
}

public enum ModuleLifecycleMode
{
    /// <summary>Pure managed module; disabling cleanly releases handles without app restart.</summary>
    RuntimeToggleable,

    /// <summary>Native SDK or kernel driver module; disabling immediately mutes execution and marks restart pending.</summary>
    RestartRequired
}

public enum BusLockScope
{
    None,
    ProcessLocal,
    GlobalNamedMutex
}

public enum DeviceFailureKind
{
    None,
    MissingSdk,
    AccessDenied,
    Disconnected,
    IoTimeout,
    ProtocolError,
    Unknown
}

public enum LightingMode
{
    Static,
    Breathing,
    TempReactive,
    SmoothGradient,
    Rainbow,
    Off
}

public enum FanControlMode
{
    Curve,
    Fixed,
    BiosAuto
}

public enum CoolingPresetMode
{
    Quiet,
    Balanced,
    Performance,
    Custom,
    BiosAuto
}

public enum ControlKind
{
    Slider,
    Toggle,
    Select,
    Numeric,
    ActionButton
}

public enum ModuleLoadStatus
{
    Loaded,
    SkippedDisabled,
    SkippedIncompatibleAbi,
    Failed
}

public enum DiagnosticSeverity
{
    Debug,
    Info,
    Warning,
    Error
}

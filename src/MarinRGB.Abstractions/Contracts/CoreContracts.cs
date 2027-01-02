using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Abstractions.Contracts;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
    long MonotonicTicks { get; }
    Task Delay(TimeSpan delay, CancellationToken cancellationToken);
}

public interface IModuleContext
{
    ModuleManifest Manifest { get; }
    IEngineEventBus EventBus { get; }
    IClock Clock { get; }
    bool IsFeatureFlagEnabled(string flagKey, bool defaultValue = true);
}

public interface IAppModule
{
    string ModuleId { get; }
    void Register(IServiceCollection services, IModuleContext context);
}

public interface IBusLockProvider
{
    IDisposable Acquire(BusLockScope scope, string lockKey, TimeSpan timeout);
}

public interface IHidDeviceDescriptor
{
    int VendorId { get; }
    int ProductId { get; }
    string DevicePath { get; }
    string? ProductName { get; }
    string? Manufacturer { get; }
    int MaxInputReportLength { get; }
    int MaxOutputReportLength { get; }
    int MaxFeatureReportLength { get; }
    int UsagePage => 0;
    int Usage => 0;
}

public interface IHidDeviceStream : IDisposable
{
    IHidDeviceDescriptor Descriptor { get; }
    void Write(ReadOnlySpan<byte> report);
    int Read(Span<byte> buffer, TimeSpan timeout);
    void SetFeature(ReadOnlySpan<byte> report);
    void GetFeature(Span<byte> report);
}

public sealed class HidIoException : IOException
{
    public DeviceFailureKind FailureKind { get; }

    public HidIoException(DeviceFailureKind failureKind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }
}

public interface IHidDeviceEnumerator
{
    IReadOnlyList<IHidDeviceDescriptor> Enumerate(int vendorId, int productId);
    IReadOnlyList<IHidDeviceDescriptor> EnumerateAll();
    IHidDeviceStream Open(IHidDeviceDescriptor descriptor);
}

public interface IRgbDevice : IDisposable
{
    string DeviceId { get; }
    string ModuleId { get; }
    string DisplayName { get; }
    string Vendor { get; }
    string BusPath { get; }
    DeviceCategory Category { get; }
    DeviceCapabilityDescriptor Capabilities { get; }
    DeviceSafetyLimits SafetyLimits { get; }
    bool IsConnected { get; }
    IReadOnlyList<RgbZoneInfo> Zones { get; }
    IReadOnlyList<ModuleControlDescriptor> ControlDescriptors { get; }

    void Connect();
    void Disconnect();
    void ApplyFrame(RenderFrame frame);
    bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage);
    void UpdateModuleSetting(string key, string value);
    bool ExecuteAction(string actionKey, out string statusMessage);
}

public interface IRgbDevicePlugin
{
    string ModuleId { get; }
    IReadOnlyList<IRgbDevice> DiscoverDevices();
}

public sealed record EffectContext(
    long FrameNumber,
    double ElapsedSeconds,
    double DeltaSeconds,
    int ZoneCount,
    DeviceLightingConfig Config,
    TelemetrySnapshot Telemetry);

public interface ILightingEffect
{
    LightingMode Mode { get; }
    string DisplayName { get; }
    bool IsAnimated { get; }
    IReadOnlyList<EffectParameterDescriptor> Parameters { get; }
    RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc);
}

public interface ILightingEffectPlugin
{
    string ModuleId { get; }
    IReadOnlyList<ILightingEffect> CreateEffects();
}

public interface ITelemetryProvider : IDisposable
{
    string ModuleId { get; }
    string DisplayName { get; }
    bool IsAvailable { get; }
    DeviceFailureKind FailureKind { get; }
    string? StatusMessage { get; }
    void Initialize();
    TelemetrySnapshot Poll();
}

public interface IFanControlProvider : IDisposable
{
    string ModuleId { get; }
    string DisplayName { get; }
    bool IsAvailable { get; }
    DeviceFailureKind FailureKind { get; }
    string? StatusMessage { get; }
    void Initialize();
    IReadOnlyList<FanChannelInfo> GetChannels();
    void SetDutyPercent(string controlId, double dutyPercent);
    void RestoreDefault(string controlId);
    void RestoreAllDefaults();

    /// <summary>
    /// Optional batched PWM write that allows providers to acquire a shared hardware bus lock once per tick.
    /// Returns any per-header failures so the caller can isolate faults per channel.
    /// </summary>
    IReadOnlyList<(string ControlId, Exception Error)> SetDutiesBatch(
        IReadOnlyList<(string ControlId, double DutyPercent)> updates)
    {
        List<(string, Exception)>? errors = null;
        foreach (var (controlId, dutyPercent) in updates)
        {
            try
            {
                SetDutyPercent(controlId, dutyPercent);
            }
            catch (Exception ex)
            {
                (errors ??= new List<(string, Exception)>()).Add((controlId, ex));
            }
        }
        return errors ?? (IReadOnlyList<(string, Exception)>)Array.Empty<(string, Exception)>();
    }
}

public interface IFanSafetyPolicy
{
    double ClampDuty(string controlId, FanCurveConfig config, double requestedDutyPercent);
    double GetFailSafeDuty(FanCurveConfig config);
}

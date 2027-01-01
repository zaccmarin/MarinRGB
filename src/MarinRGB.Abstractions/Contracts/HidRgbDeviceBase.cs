using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Abstractions.Contracts;

/// <summary>
/// Shared base class for USB HID RGB devices eliminating boilerplate across hardware modules
/// and caching immutable Capabilities, Zones, and ControlDescriptors off the hot render path.
/// </summary>
public abstract class HidRgbDeviceBase : IRgbDevice
{
    private readonly IHidDeviceEnumerator _enumerator;
    private readonly IHidDeviceDescriptor _descriptor;
    private readonly ModuleManifest _manifest;
    private IHidDeviceStream? _stream;
    private DeviceCapabilityDescriptor? _cachedCapabilities;
    private IReadOnlyList<RgbZoneInfo>? _cachedZones;
    private IReadOnlyList<ModuleControlDescriptor>? _cachedControlDescriptors;

    protected HidRgbDeviceBase(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest)
    {
        _enumerator = enumerator;
        _descriptor = descriptor;
        _manifest = manifest;
    }

    protected IHidDeviceDescriptor Descriptor => _descriptor;
    protected ModuleManifest Manifest => _manifest;
    protected IHidDeviceStream? Stream => _stream;

    public abstract string DeviceId { get; }
    public abstract string ModuleId { get; }
    public abstract string DisplayName { get; }
    public abstract string Vendor { get; }
    public abstract DeviceCategory Category { get; }

    public string BusPath => _descriptor.DevicePath;
    public DeviceSafetyLimits SafetyLimits => _manifest.SafetyLimits;
    public bool IsConnected => _stream is not null;

    public DeviceCapabilityDescriptor Capabilities =>
        _cachedCapabilities ??= _manifest.Capabilities ?? CreateDefaultCapabilities();

    public IReadOnlyList<RgbZoneInfo> Zones =>
        _cachedZones ??= BuildZones();

    public IReadOnlyList<ModuleControlDescriptor> ControlDescriptors =>
        _cachedControlDescriptors ??= BuildControlDescriptors();

    protected abstract DeviceCapabilityDescriptor CreateDefaultCapabilities();
    protected abstract IReadOnlyList<RgbZoneInfo> BuildZones();
    protected virtual IReadOnlyList<ModuleControlDescriptor> BuildControlDescriptors() =>
        Array.Empty<ModuleControlDescriptor>();

    protected void InvalidateZones() => _cachedZones = null;
    protected void InvalidateControlDescriptors() => _cachedControlDescriptors = null;

    protected IHidDeviceStream RequireStream()
    {
        if (_stream is null)
        {
            throw new HidIoException(DeviceFailureKind.Disconnected, $"{DisplayName} is not connected.");
        }
        return _stream;
    }

    public void Connect()
    {
        if (_stream is not null) return;
        _stream = _enumerator.Open(_descriptor);
        try
        {
            OnConnected(_stream);
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    public void Disconnect()
    {
        var stream = _stream;
        _stream = null;
        OnDisconnecting();
        stream?.Dispose();
    }

    protected virtual void OnConnected(IHidDeviceStream stream) { }
    protected virtual void OnDisconnecting() { }

    public abstract void ApplyFrame(RenderFrame frame);

    public virtual bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = string.IsNullOrWhiteSpace(Capabilities.HardwareSaveNote)
            ? "Not supported by hardware."
            : Capabilities.HardwareSaveNote;
        return false;
    }

    public virtual void UpdateModuleSetting(string key, string value) { }

    public virtual bool ExecuteAction(string actionKey, out string statusMessage)
    {
        statusMessage = $"Unknown action '{actionKey}'.";
        return false;
    }

    public void Dispose() => Disconnect();
}

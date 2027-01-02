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
    private readonly object _lifecycleGate = new();
    private volatile IHidDeviceStream? _stream;
    private volatile DeviceCapabilityDescriptor? _cachedCapabilities;
    private volatile IReadOnlyList<RgbZoneInfo>? _cachedZones;
    private volatile IReadOnlyList<ModuleControlDescriptor>? _cachedControlDescriptors;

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
        _cachedCapabilities ??= ResolveCapabilities();

    public IReadOnlyList<RgbZoneInfo> Zones =>
        _cachedZones ??= BuildZones();

    public IReadOnlyList<ModuleControlDescriptor> ControlDescriptors =>
        _cachedControlDescriptors ??= BuildControlDescriptors();

    /// <summary>
    /// Resolves device-specific capabilities. Device defaults take precedence over module-level
    /// manifest defaults so multi-family/per-device hardware nuances (keep-alive, ROM save, role notes)
    /// are preserved, while falling back to manifest notes when omitted by the device.
    /// </summary>
    protected virtual DeviceCapabilityDescriptor ResolveCapabilities()
    {
        var dev = CreateDefaultCapabilities();
        var man = _manifest.Capabilities;
        if (man is null)
        {
            return dev;
        }

        if (string.IsNullOrWhiteSpace(dev.DeviceRoleNote) && !string.IsNullOrWhiteSpace(man.DeviceRoleNote))
        {
            dev.DeviceRoleNote = man.DeviceRoleNote;
        }

        if (string.IsNullOrWhiteSpace(dev.HardwareSaveNote) && !string.IsNullOrWhiteSpace(man.HardwareSaveNote))
        {
            dev.HardwareSaveNote = man.HardwareSaveNote;
        }

        return dev;
    }

    protected abstract DeviceCapabilityDescriptor CreateDefaultCapabilities();
    protected abstract IReadOnlyList<RgbZoneInfo> BuildZones();
    protected virtual IReadOnlyList<ModuleControlDescriptor> BuildControlDescriptors() =>
        Array.Empty<ModuleControlDescriptor>();

    protected void InvalidateCapabilities() => _cachedCapabilities = null;
    protected void InvalidateZones() => _cachedZones = null;
    protected void InvalidateControlDescriptors() => _cachedControlDescriptors = null;

    protected IHidDeviceStream RequireStream()
    {
        var stream = _stream;
        if (stream is null)
        {
            throw new HidIoException(DeviceFailureKind.Disconnected, $"{DisplayName} is not connected.");
        }
        return stream;
    }

    public void Connect()
    {
        lock (_lifecycleGate)
        {
            if (_stream is not null) return;
            var opened = _enumerator.Open(_descriptor);
            _stream = opened;
            try
            {
                OnConnected(opened);
            }
            catch
            {
                DisconnectLocked();
                throw;
            }
        }
    }

    public void Disconnect()
    {
        lock (_lifecycleGate)
        {
            DisconnectLocked();
        }
    }

    private void DisconnectLocked()
    {
        var stream = Interlocked.Exchange(ref _stream, null);
        if (stream is null) return;
        try
        {
            OnDisconnecting();
        }
        finally
        {
            stream.Dispose();
        }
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

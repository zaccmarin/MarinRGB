using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.RazerChroma;

public sealed class RazerChromaModule : IAppModule
{
    public const string Id = "razer-chroma";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new RazerChromaPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class RazerChromaPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => RazerChromaModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => d.VendorId == RazerChromaProtocol.VendorId && RazerDeviceCatalog.TryGet(d.ProductId, out _))
            .GroupBy(d => d.ProductId);

        var devices = new List<IRgbDevice>();
        foreach (var group in grouped)
        {
            var chosen = group
                .OrderByDescending(d => d.MaxFeatureReportLength >= RazerChromaProtocol.ReportSize)
                .ThenByDescending(d => d.DevicePath.Contains("MI_00", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(d => d.MaxFeatureReportLength >= RazerChromaProtocol.ReportSize)
                ?? group.FirstOrDefault();

            if (chosen is not null && RazerDeviceCatalog.TryGet(group.Key, out var spec))
            {
                devices.Add(new RazerChromaDevice(enumerator, chosen, manifest, spec));
            }
        }

        return devices;
    }
}

public class RazerChromaDevice : HidRgbDeviceBase
{
    private readonly RazerDeviceSpec _spec;
    private readonly string _deviceId;
    private bool _brightnessInitialized;

    public RazerChromaDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        RazerDeviceSpec spec)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _deviceId = descriptor.ProductId == RazerChromaProtocol.GoliathusExtendedProductId
            ? "razer-goliathus-1532-0c02"
            : $"razer-1532-{descriptor.ProductId:x4}";
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => RazerChromaModule.Id;
    public override string DisplayName => _spec.DisplayName;
    public override string Vendor => "Razer";
    public override DeviceCategory Category => DeviceCategory.Peripheral;
    public byte TransactionId => _spec.TransactionId;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = false,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = $"Razer Chroma · 1532:{Descriptor.ProductId:X4} (tx 0x{_spec.TransactionId:X2})",
        HardwareSaveNote = "Software-controlled; re-applied automatically by MarinRGB at logon."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("primary", _spec.ZoneName, 1, false)
    ];

    protected override void OnConnected(IHidDeviceStream stream) => _brightnessInitialized = false;
    protected override void OnDisconnecting() => _brightnessInitialized = false;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> buf = stackalloc byte[RazerChromaProtocol.ReportSize + 1];
        var maxFeatLen = stream.Descriptor.MaxFeatureReportLength;

        if (!_brightnessInitialized)
        {
            var brightLen = RazerChromaProtocol.WriteBrightnessReportForStream(buf, 255, maxFeatLen, _spec.TransactionId);
            stream.SetFeature(buf[..brightLen]);
            Thread.Sleep(5);
            _brightnessInitialized = true;
        }

        var color = frame.Colors[0];
        var reportLen = RazerChromaProtocol.WriteStaticColorReportForStream(buf, color, maxFeatLen, _spec.TransactionId);
        stream.SetFeature(buf[..reportLen]);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = $"Not supported by hardware ({_spec.DisplayName} is software-controlled and re-applied automatically by MarinRGB).";
        return false;
    }
}

/// <summary>
/// Compatibility alias for existing tests targeting Razer Goliathus Extended Chroma (1532:0C02).
/// </summary>
public sealed class RazerGoliathusDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest)
    : RazerChromaDevice(
        enumerator,
        descriptor,
        manifest,
        new RazerDeviceSpec(RazerChromaProtocol.GoliathusExtendedProductId, "Razer Goliathus Extended", "Perimeter Light Strip", RazerChromaProtocol.DefaultTransactionId));

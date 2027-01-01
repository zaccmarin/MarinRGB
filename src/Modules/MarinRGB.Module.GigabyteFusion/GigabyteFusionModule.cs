using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace MarinRGB.Module.GigabyteFusion;

public sealed class GigabyteFusionModule : IAppModule
{
    public const string Id = "gigabyte-fusion";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new GigabyteFusionPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class GigabyteFusionPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => GigabyteFusionModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var all = enumerator.EnumerateAll();
        var grouped = all
            .Where(d => GigabyteFusionProtocol.TryGetProduct(d.VendorId, d.ProductId, out _))
            .GroupBy(d => (d.VendorId, d.ProductId));

        var devices = new List<IRgbDevice>();
        foreach (var group in grouped)
        {
            var chosen = group
                .OrderByDescending(d => d.MaxFeatureReportLength == GigabyteFusionProtocol.ReportLength)
                .ThenByDescending(d => d.MaxFeatureReportLength >= GigabyteFusionProtocol.ReportLength)
                .FirstOrDefault(d => d.MaxFeatureReportLength >= GigabyteFusionProtocol.ReportLength)
                ?? group.FirstOrDefault();

            if (chosen is not null && GigabyteFusionProtocol.TryGetProduct(group.Key.VendorId, group.Key.ProductId, out var spec))
            {
                devices.Add(new GigabyteFusionDevice(enumerator, chosen, manifest, spec));
            }
        }

        return devices;
    }
}

public sealed class GigabyteFusionDevice : HidRgbDeviceBase
{
    private readonly GigabyteFusionProductSpec _spec;
    private readonly string _deviceId;
    private readonly string _displayName;

    public GigabyteFusionDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        GigabyteFusionProductSpec spec)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _deviceId = $"gigabyte-fusion-{descriptor.VendorId:x4}-{descriptor.ProductId:x4}";
        _displayName = ResolveDisplayName(spec);
    }

    private static string ResolveDisplayName(GigabyteFusionProductSpec spec)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var mfg = key?.GetValue("BaseBoardManufacturer") as string;
            var product = key?.GetValue("BaseBoardProduct") as string;
            if (!string.IsNullOrWhiteSpace(product) &&
                !string.IsNullOrWhiteSpace(mfg) &&
                (mfg.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase) ||
                 mfg.Contains("AORUS", StringComparison.OrdinalIgnoreCase)))
            {
                return product.StartsWith("Gigabyte", StringComparison.OrdinalIgnoreCase) ||
                       product.StartsWith("AORUS", StringComparison.OrdinalIgnoreCase)
                    ? product.Trim()
                    : $"Gigabyte {product.Trim()}";
            }
        }
        catch { }

        return spec.DefaultName;
    }

    public override string DeviceId => _deviceId;
    public override string ModuleId => GigabyteFusionModule.Id;
    public override string DisplayName => _displayName;
    public override string Vendor => "Gigabyte";
    public override DeviceCategory Category => DeviceCategory.Controller;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Controller,
        DeviceRoleNote = $"RGB Fusion 2.0 · {Descriptor.VendorId:X4}:{Descriptor.ProductId:X4}",
        HardwareSaveNote = "Controller retains static color settings across reboots."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("mb_led0", "Motherboard Zone 1", 1, false),
        new("mb_led1", "Motherboard Zone 2", 1, false),
        new("mb_led2", "Motherboard Zone 3", 1, false),
        new("mb_led3", "Motherboard Zone 4", 1, false),
        new("mb_led4", "12V RGB / Accent 1", 1, false),
        new("dled1", "5V ARGB Header 1 (D_LED1)", 1, true),
        new("dled2", "5V ARGB Header 2 (D_LED2)", 1, true),
        new("mb_led7", "12V RGB / Accent 2", 1, false)
    ];

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> pkt = stackalloc byte[GigabyteFusionProtocol.ReportLength];

        // If every zone has the exact same color, use a single broadcast packet for speed.
        var allSame = true;
        var first = frame.Colors[0];
        for (var i = 1; i < frame.Colors.Length; i++)
        {
            if (frame.Colors[i] != first)
            {
                allSame = false;
                break;
            }
        }

        if (allSame || Descriptor.ProductId == 0xA100)
        {
            GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, -1, Descriptor.ProductId, first);
            stream.SetFeature(pkt);
        }
        else
        {
            for (var z = 0; z < GigabyteFusionProtocol.ZoneCount; z++)
            {
                var c = frame.Colors[Math.Min(z, frame.Colors.Length - 1)];
                GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, z, Descriptor.ProductId, c);
                stream.SetFeature(pkt);
            }
        }

        GigabyteFusionProtocol.WriteApplyPacket(pkt, Descriptor.ProductId);
        stream.SetFeature(pkt);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "Gigabyte RGB Fusion controller is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);
        Span<byte> pkt = stackalloc byte[GigabyteFusionProtocol.ReportLength];
        GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, -1, Descriptor.ProductId, scaled);
        Stream.SetFeature(pkt);
        GigabyteFusionProtocol.WriteApplyPacket(pkt, Descriptor.ProductId);
        Stream.SetFeature(pkt);

        statusMessage = $"Applied {scaled.ToHex()} static fallback to {_displayName}.";
        return true;
    }
}

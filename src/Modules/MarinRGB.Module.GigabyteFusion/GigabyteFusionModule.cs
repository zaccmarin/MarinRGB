using System.Text.RegularExpressions;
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
            .GroupBy(d => (d.VendorId, d.ProductId, Key: GetPhysicalDeviceKey(d)));

        var devices = new List<IRgbDevice>();
        var pidCounts = new Dictionary<(int Vid, int Pid), int>();
        foreach (var group in grouped)
        {
            var chosen = group
                .Where(d => d.MaxFeatureReportLength >= GigabyteFusionProtocol.ReportLength)
                .OrderByDescending(d => d.MaxFeatureReportLength == GigabyteFusionProtocol.ReportLength)
                .FirstOrDefault();

            if (chosen is not null && GigabyteFusionProtocol.TryGetProduct(group.Key.VendorId, group.Key.ProductId, out var spec))
            {
                var idx = pidCounts.GetValueOrDefault((group.Key.VendorId, group.Key.ProductId), 0);
                pidCounts[(group.Key.VendorId, group.Key.ProductId)] = idx + 1;
                devices.Add(new GigabyteFusionDevice(enumerator, chosen, manifest, spec, idx));
            }
        }

        return devices;
    }

    private static string GetPhysicalDeviceKey(IHidDeviceDescriptor d)
    {
        var normalized = Regex.Replace(d.DevicePath ?? string.Empty, @"&mi_[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
        return Regex.Replace(normalized, @"&col[0-9a-f]{2}.*$", string.Empty, RegexOptions.IgnoreCase);
    }
}

public sealed class GigabyteFusionDevice : HidRgbDeviceBase
{
    private readonly GigabyteFusionProductSpec _spec;
    private readonly string _deviceId;
    private readonly string _displayName;
    private readonly int _zoneCount;

    public GigabyteFusionDevice(
        IHidDeviceEnumerator enumerator,
        IHidDeviceDescriptor descriptor,
        ModuleManifest manifest,
        GigabyteFusionProductSpec spec,
        int instanceIndex = 0)
        : base(enumerator, descriptor, manifest)
    {
        _spec = spec;
        _zoneCount = GigabyteFusionProtocol.GetZoneCount(descriptor.ProductId);
        var suffix = instanceIndex > 0 ? $"-{instanceIndex + 1}" : string.Empty;
        _deviceId = $"gigabyte-fusion-{descriptor.VendorId:x4}-{descriptor.ProductId:x4}{suffix}";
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

    protected override IReadOnlyList<RgbZoneInfo> BuildZones()
    {
        if (Descriptor.ProductId == 0xA100)
        {
            return [new("mb_all", "RGB Fusion USB Controller", 1, false)];
        }

        var zones = new List<RgbZoneInfo>(_zoneCount)
        {
            new("mb_led0", "Motherboard Zone 1", 1, false),
            new("mb_led1", "Motherboard Zone 2", 1, false),
            new("mb_led2", "Motherboard Zone 3", 1, false),
            new("mb_led3", "Motherboard Zone 4", 1, false),
            new("mb_led4", "12V RGB / Accent 1", 1, false),
            new("dled1", "5V ARGB Header 1 (D_LED1)", 1, true),
            new("dled2", "5V ARGB Header 2 (D_LED2)", 1, true),
            new("mb_led7", "12V RGB / Accent 2", 1, false)
        };

        for (var i = zones.Count; i < _zoneCount; i++)
        {
            zones.Add(new RgbZoneInfo($"mb_led{i}", $"Extended Zone {i + 1}", 1, i >= 8));
        }

        return zones;
    }

    protected override void OnConnected(IHidDeviceStream stream)
    {
        if (Descriptor.ProductId != 0xA100)
        {
            try { stream.SetFeature(GigabyteFusionProtocol.BuildInitPacket()); }
            catch { }
        }
    }

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> pkt = stackalloc byte[GigabyteFusionProtocol.ReportLength];

        if (Descriptor.ProductId == 0xA100)
        {
            GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, -1, Descriptor.ProductId, frame.Colors[0]);
            stream.SetFeature(pkt);
        }
        else
        {
            // ITE IT8297/IT5702/IT5711 registers 0x20..0x2A each configure one individual header;
            // write every zone register explicitly before sending CmdApply (0x28).
            for (var z = 0; z < _zoneCount; z++)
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
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = "Gigabyte RGB Fusion controller is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);
        Span<byte> pkt = stackalloc byte[GigabyteFusionProtocol.ReportLength];
        if (Descriptor.ProductId == 0xA100)
        {
            GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, -1, Descriptor.ProductId, scaled);
            stream.SetFeature(pkt);
        }
        else
        {
            for (var z = 0; z < _zoneCount; z++)
            {
                GigabyteFusionProtocol.WriteZoneEffectPacket(pkt, z, Descriptor.ProductId, scaled);
                stream.SetFeature(pkt);
            }
        }
        GigabyteFusionProtocol.WriteApplyPacket(pkt, Descriptor.ProductId);
        stream.SetFeature(pkt);

        statusMessage = $"Applied {scaled.ToHex()} static fallback to {_displayName}.";
        return true;
    }
}

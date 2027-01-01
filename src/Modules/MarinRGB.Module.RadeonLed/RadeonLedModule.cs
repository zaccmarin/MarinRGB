using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.RadeonLed;

public sealed class RadeonLedModule : IAppModule
{
    public const string Id = "radeon-led";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<IRgbDevicePlugin>(sp =>
            new RadeonLedPlugin(sp.GetRequiredService<IHidDeviceEnumerator>(), context.Manifest));
    }
}

public sealed class RadeonLedPlugin(IHidDeviceEnumerator enumerator, ModuleManifest manifest) : IRgbDevicePlugin
{
    public string ModuleId => RadeonLedModule.Id;

    public IReadOnlyList<IRgbDevice> DiscoverDevices()
    {
        var matches = enumerator.Enumerate(RadeonLedProtocol.VendorId, RadeonLedProtocol.ProductId);
        var chosen = matches
            .OrderByDescending(d => d.DevicePath.Contains("MI_01", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.MaxOutputReportLength >= RadeonLedProtocol.ReportLength)
            .FirstOrDefault(d => d.MaxOutputReportLength >= RadeonLedProtocol.ReportLength)
            ?? matches.FirstOrDefault();

        if (chosen is null)
        {
            return Array.Empty<IRgbDevice>();
        }

        return [new RadeonLedDevice(enumerator, chosen, manifest)];
    }
}

public sealed class RadeonLedDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    public override string DeviceId => "radeon-rx6950xt-2516-014d";
    public override string ModuleId => RadeonLedModule.Id;
    public override string DisplayName => "AMD Radeon RX 6950 XT";
    public override string Vendor => "AMD / Cooler Master";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = "Cooler Master GPU Shroud LED · 2516:014D",
        HardwareSaveNote = "Controller retains the last applied static mode and color across reboots."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("shroud", "GPU Logo / Shroud", 1, false)
    ];

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        var c = frame.Colors[0];
        if (c == RgbColor.Black)
        {
            stream.Write(RadeonLedProtocol.OffPacketSpan);
            return;
        }

        WriteStaticColor(stream, c);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        if (Stream is null)
        {
            statusMessage = "AMD Radeon RX 6950 XT LED controller is not connected.";
            return false;
        }

        var scaled = staticColor.Scale(brightness);
        if (scaled == RgbColor.Black)
        {
            Stream.Write(RadeonLedProtocol.OffPacketSpan);
        }
        else
        {
            WriteStaticColor(Stream, scaled);
        }

        statusMessage = $"Applied & persisted {scaled.ToHex()} to Radeon RX 6950 XT LED controller.";
        return true;
    }

    private static void WriteStaticColor(IHidDeviceStream stream, RgbColor color)
    {
        Span<byte> resp = stackalloc byte[RadeonLedProtocol.ReportLength];
        Span<byte> colorPkt = stackalloc byte[RadeonLedProtocol.ReportLength];

        stream.Write(RadeonLedProtocol.EnablePacketSpan);
        try { stream.Read(resp, TimeSpan.FromMilliseconds(100)); } catch { }

        RadeonLedProtocol.WriteDirectColorPacket(colorPkt, color, 0xFF);
        stream.Write(colorPkt);

        stream.Write(RadeonLedProtocol.DirectColourConfigSpan);
        try { stream.Read(resp, TimeSpan.FromMilliseconds(100)); } catch { }

        stream.Write(RadeonLedProtocol.ApplyPacketSpan);
        try { stream.Read(resp, TimeSpan.FromMilliseconds(100)); } catch { }
    }
}

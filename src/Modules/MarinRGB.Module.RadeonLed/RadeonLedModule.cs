using System.Text.RegularExpressions;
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
        var grouped = matches.GroupBy(GetPhysicalDeviceKey);

        var devices = new List<IRgbDevice>();
        var idx = 0;
        foreach (var group in grouped)
        {
            var chosen = group
                .Where(d => d.MaxOutputReportLength >= RadeonLedProtocol.ReportLength)
                .OrderByDescending(d => d.DevicePath.Contains("MI_01", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (chosen is not null)
            {
                devices.Add(new RadeonLedDevice(enumerator, chosen, manifest, idx));
                idx++;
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

public sealed class RadeonLedDevice(
    IHidDeviceEnumerator enumerator,
    IHidDeviceDescriptor descriptor,
    ModuleManifest manifest,
    int instanceIndex = 0) : HidRgbDeviceBase(enumerator, descriptor, manifest)
{
    private bool _directModeEnabled;

    public override string DeviceId => instanceIndex > 0
        ? $"radeon-rx6950xt-2516-014d-{instanceIndex + 1}"
        : "radeon-rx6950xt-2516-014d";
    public override string ModuleId => RadeonLedModule.Id;
    public override string DisplayName => "AMD Radeon RX 6000 LED";
    public override string Vendor => "AMD / Cooler Master";
    public override DeviceCategory Category => DeviceCategory.Peripheral;

    protected override DeviceCapabilityDescriptor CreateDefaultCapabilities() => new()
    {
        SupportsDirectStreaming = true,
        SupportsHardwareSave = true,
        MaxFrameRateHz = 20,
        DeviceCategory = DeviceCategory.Peripheral,
        DeviceRoleNote = "Cooler Master GPU Shroud LED · 2516:014D",
        HardwareSaveNote = "Commits current static mode and color to GPU controller memory."
    };

    protected override IReadOnlyList<RgbZoneInfo> BuildZones() =>
    [
        new("shroud", "GPU Logo / Shroud", 1, false)
    ];

    protected override void OnConnected(IHidDeviceStream stream) => _directModeEnabled = false;
    protected override void OnDisconnecting() => _directModeEnabled = false;

    public override void ApplyFrame(RenderFrame frame)
    {
        var stream = RequireStream();
        if (frame.IsEmpty) return;

        Span<byte> resp = stackalloc byte[RadeonLedProtocol.ReportLength];
        var c = frame.Colors[0];
        if (c == RgbColor.Black)
        {
            WriteAndDrain(stream, RadeonLedProtocol.OffPacketSpan, resp);
            _directModeEnabled = false;
            return;
        }

        // Live streaming updates RAM color directly after one-time Enable + DirectColourConfig;
        // Apply/Save (0x51 0x28) is reserved for TrySaveHardwareFallback to avoid flash wear.
        if (!_directModeEnabled)
        {
            WriteAndDrain(stream, RadeonLedProtocol.EnablePacketSpan, resp);
            WriteAndDrain(stream, RadeonLedProtocol.DirectColourConfigSpan, resp);
            _directModeEnabled = true;
        }

        Span<byte> colorPkt = stackalloc byte[RadeonLedProtocol.ReportLength];
        RadeonLedProtocol.WriteDirectColorPacket(colorPkt, c, 0xFF);
        WriteAndDrain(stream, colorPkt, resp);
    }

    public override bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        var stream = Stream;
        if (stream is null)
        {
            statusMessage = "AMD Radeon RX 6000 LED controller is not connected.";
            return false;
        }

        Span<byte> resp = stackalloc byte[RadeonLedProtocol.ReportLength];
        var scaled = staticColor.Scale(brightness);
        if (scaled == RgbColor.Black)
        {
            WriteAndDrain(stream, RadeonLedProtocol.OffPacketSpan, resp);
            WriteAndDrain(stream, RadeonLedProtocol.ApplyPacketSpan, resp);
            _directModeEnabled = false;
        }
        else
        {
            WriteAndDrain(stream, RadeonLedProtocol.EnablePacketSpan, resp);
            Span<byte> colorPkt = stackalloc byte[RadeonLedProtocol.ReportLength];
            RadeonLedProtocol.WriteDirectColorPacket(colorPkt, scaled, 0xFF);
            WriteAndDrain(stream, colorPkt, resp);
            WriteAndDrain(stream, RadeonLedProtocol.DirectColourConfigSpan, resp);
            WriteAndDrain(stream, RadeonLedProtocol.ApplyPacketSpan, resp);
            _directModeEnabled = true;
        }

        statusMessage = $"Applied & persisted {scaled.ToHex()} to Radeon RX 6000 LED controller.";
        return true;
    }

    private static void WriteAndDrain(IHidDeviceStream stream, ReadOnlySpan<byte> packet, Span<byte> resp)
    {
        stream.Write(packet);
        try { stream.Read(resp, TimeSpan.FromMilliseconds(100)); } catch { }
    }
}

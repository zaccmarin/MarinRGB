using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using MarinRGB.Module.AsusAura;
using MarinRGB.Module.BuiltInEffects;
using MarinRGB.Module.CorsairNodePro;
using MarinRGB.Module.HyperXQuadCast;
using MarinRGB.Module.LogitechHidPP;
using MarinRGB.Module.RadeonLed;
using MarinRGB.Module.RazerChroma;
using Xunit;

namespace MarinRGB.Modules.Tests;

internal sealed record StubHidDescriptor(
    int VendorId,
    int ProductId,
    string DevicePath,
    int MaxOutputReportLength = 65,
    int MaxFeatureReportLength = 65,
    int MaxInputReportLength = 65,
    string? ProductName = null,
    string? Manufacturer = null) : IHidDeviceDescriptor;

internal sealed class StubHidEnumerator(params IHidDeviceDescriptor[] descriptors) : IHidDeviceEnumerator
{
    public Func<IHidDeviceDescriptor, IHidDeviceStream>? OpenFactory { get; init; }
    public IReadOnlyList<IHidDeviceDescriptor> Enumerate(int vendorId, int productId) =>
        descriptors.Where(d => d.VendorId == vendorId && d.ProductId == productId).ToList();
    public IReadOnlyList<IHidDeviceDescriptor> EnumerateAll() => descriptors;
    public IHidDeviceStream Open(IHidDeviceDescriptor descriptor) =>
        OpenFactory is not null ? OpenFactory(descriptor) : throw new NotImplementedException();
}

internal sealed class FakeLogitech8071Stream(IHidDeviceDescriptor descriptor) : IHidDeviceStream
{
    public IHidDeviceDescriptor Descriptor => descriptor;
    public List<byte[]> Writes { get; } = new();
    private readonly Queue<byte[]> _responses = new();

    public void Write(ReadOnlySpan<byte> report)
    {
        var copy = report.ToArray();
        Writes.Add(copy);

        // Respond to IRoot feature query (0x8071 -> feature index 8) or echo ACK for feature 8
        var resp = new byte[20];
        resp[0] = 0x11;
        resp[1] = copy[1];
        resp[2] = copy[2];
        resp[3] = copy[3];
        if (copy[2] == 0x00 && copy[4] == 0x80 && copy[5] == 0x71 && copy[1] == 0x01)
        {
            resp[4] = 0x08;
        }
        _responses.Enqueue(resp);
    }

    public int Read(Span<byte> buffer, TimeSpan timeout)
    {
        if (_responses.Count == 0) return 0;
        var next = _responses.Dequeue();
        next.CopyTo(buffer);
        return next.Length;
    }

    public void SetFeature(ReadOnlySpan<byte> report) { }
    public void GetFeature(Span<byte> buffer) { }
    public void Dispose() { }
}

public sealed class ModuleProtocolTests
{
    [Fact]
    public void BuiltInEffects_EvaluateExpectedOutputs_IncludingRainbow()
    {
        var effects = new BuiltInEffectsPlugin().CreateEffects().ToDictionary(e => e.Mode);
        var cfg = new DeviceLightingConfig
        {
            PrimaryColorHex = "#D4A73A",
            SecondaryColorHex = "#3C6E9C",
            Brightness = 1.0,
            SpeedHz = 0.5,
            TempMinC = 30,
            TempMaxC = 80
        };
        var now = DateTimeOffset.UtcNow;

        var staticFrame = effects[LightingMode.Static].Evaluate(new EffectContext(1, 0, 0.04, 3, cfg, TelemetrySnapshot.Empty()), now);
        Assert.Equal(3, staticFrame.Colors.Length);
        Assert.Equal(RgbColor.Gold, staticFrame.Colors[0]);

        var offFrame = effects[LightingMode.Off].Evaluate(new EffectContext(2, 0, 0.04, 2, cfg, TelemetrySnapshot.Empty()), now);
        Assert.All(offFrame.Colors, c => Assert.Equal(RgbColor.Black, c));

        var breathFrame = effects[LightingMode.Breathing].Evaluate(new EffectContext(3, 1.0, 0.04, 1, cfg, TelemetrySnapshot.Empty()), now);
        Assert.True(breathFrame.Colors[0].R > 0);

        var rainbowFrame = effects[LightingMode.Rainbow].Evaluate(new EffectContext(4, 0.5, 0.04, 4, cfg, TelemetrySnapshot.Empty()), now);
        Assert.Equal(4, rainbowFrame.Colors.Length);
        Assert.NotEqual(rainbowFrame.Colors[0], rainbowFrame.Colors[2]);
    }

    [Fact]
    public void AsusAuraProtocol_Encodes20LedDirectPacketWithoutOverflow()
    {
        var twenty = Enumerable.Repeat(RgbColor.Gold, 20).ToArray();
        var direct = AsusAuraProtocol.BuildDirectColorPacket(AsusAuraProtocol.FixedDirectChannel, 0x00, twenty, apply: true);
        Assert.Equal(65, direct.Length);
        Assert.Equal(0xEC, direct[0]);
        Assert.Equal(0x40, direct[1]);
        Assert.Equal(0x84, direct[2]); // channel 0x04 | apply 0x80
        Assert.Equal(0x00, direct[3]);
        Assert.Equal(20, direct[4]);
        Assert.Equal(0xD4, direct[5]);
        Assert.Equal(0xA7, direct[6]);
        Assert.Equal(0x3A, direct[7]);
        Assert.Equal(0x3A, direct[64]); // last byte of LED #20 fits exactly in 65B!

        var effect = AsusAuraProtocol.BuildSetEffectMode(0x00, AsusAuraProtocol.EffectStatic);
        Assert.Equal(0x35, effect[1]);
        Assert.Equal(0x01, effect[5]);

        var commit = AsusAuraProtocol.BuildCommit();
        Assert.Equal(0x3F, commit[1]);
        Assert.Equal(0x55, commit[2]);
    }

    [Fact]
    public void CorsairNodeProProtocol_EncodesResetModeChunksAndHardwareSave()
    {
        var reset = CorsairNodeProProtocol.BuildReset(0);
        Assert.Equal(65, reset.Length);
        Assert.Equal(0x37, reset[1]);

        var swMode = CorsairNodeProProtocol.BuildPortMode(0, CorsairNodeProProtocol.PortModeSoftwarePlayback);
        Assert.Equal(0x38, swMode[1]);
        Assert.Equal(0x02, swMode[3]);

        var chunk = CorsairNodeProProtocol.BuildColorChannelChunk(1, 0, 0, [0xD4, 0xAA]);
        Assert.Equal(0x32, chunk[1]);
        Assert.Equal(1, chunk[2]);
        Assert.Equal(2, chunk[4]);
        Assert.Equal(0xD4, chunk[6]);

        var hw = CorsairNodeProProtocol.BuildHardwareStaticGroup(0, 48, RgbColor.Gold);
        Assert.Equal(0x35, hw[1]);
        Assert.Equal(48, hw[4]);
        Assert.Equal(0x00, hw[9]);
        Assert.Equal(0xD4, hw[10]); // color_0 R
        Assert.Equal(0xA7, hw[11]); // color_0 G
        Assert.Equal(0x3A, hw[12]); // color_0 B
        Assert.Equal(0xD4, hw[13]); // color_1 R
        Assert.Equal(0xA7, hw[14]); // color_1 G
        Assert.Equal(0x3A, hw[15]); // color_1 B
        Assert.Equal(0xD4, hw[16]); // color_2 R
        Assert.Equal(0xA7, hw[17]); // color_2 G
        Assert.Equal(0x3A, hw[18]); // color_2 B

        var commit = CorsairNodeProProtocol.BuildCommit();
        Assert.Equal(0x33, commit[1]);
    }

    [Fact]
    public void LogitechHidPPProtocol_Encodes8071ClaimAndFixedMarkerAndPersistByte()
    {
        var query = LogitechHidPPProtocol.BuildGetFeatureIndex(0x01, LogitechHidPPProtocol.FeatureRgbEffectsV2);
        Assert.Equal(20, query.Length);
        Assert.Equal(0x11, query[0]);
        Assert.Equal(0x80, query[4]);
        Assert.Equal(0x71, query[5]);

        var claim = LogitechHidPPProtocol.BuildSetSwControl8071(0x01, 0x09, 0x03, 0x06);
        Assert.Equal(0x5A, claim[3]); // fn 0x50 | swid 0x0A
        Assert.Equal(0x01, claim[4]);
        Assert.Equal(0x03, claim[5]);
        Assert.Equal(0x06, claim[6]); // keep zone effect engine active

        var save = LogitechHidPPProtocol.BuildSetZoneStatic(0x01, 0x09, LogitechHidPPProtocol.FeatureRgbEffectsV2, 0x00, RgbColor.Cyan, persistToOnboard: true);
        Assert.Equal(0x1A, save[3]); // fn 0x10 | swid 0x0A
        Assert.Equal(0x00, save[6]);
        Assert.Equal(0xD4, save[7]);
        Assert.Equal(0xFF, save[8]);
        Assert.Equal(0x02, save[9]); // fixed-color marker
        Assert.Equal(0x01, save[16]); // persist byte (required on 0x8071 for live updates too)
    }

    [Fact]
    public void LogitechProXTkl_SaveHardwareFallback_Claims8071AndDoesNotRevertToOnboardProfile()
    {
        var desc = new StubHidDescriptor(0x046D, 0xC547, "usb://logitech-mi02", 20, 0, 20);
        var fakeStream = new FakeLogitech8071Stream(desc);
        var enumerator = new StubHidEnumerator(desc) { OpenFactory = _ => fakeStream };
        using var dev = new LogitechProXTklDevice(enumerator, desc, new ModuleManifest());

        dev.Connect();
        fakeStream.Writes.Clear();

        var ok = dev.TrySaveHardwareFallback(RgbColor.Cyan, 1.0, out _);
        Assert.True(ok);

        // Must claim 0x8071 control (mode=0x03, flags=0x06), write both zones with persist=1, and NEVER send mode=0x01 revert.
        Assert.Contains(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x5A && p[5] == 0x03 && p[6] == 0x06);
        Assert.Contains(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x1A && p[4] == 0x00 && p[16] == 0x01);
        Assert.Contains(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x1A && p[4] == 0x01 && p[16] == 0x01);
        Assert.DoesNotContain(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x5A && p[5] == 0x01 && p[6] == 0x00);
    }

    [Fact]
    public void HyperXQuadCast_FiltersAudioPid_AndEncodesOpenRgbFeaturePackets()
    {
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x0951, 0x171D, "usb://audio"),
            new StubHidDescriptor(0x0951, 0x171F, "usb://rgb-hid"));

        var plugin = new HyperXQuadCastPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();

        Assert.Single(devices);
        Assert.Contains("171f", devices[0].DeviceId, StringComparison.OrdinalIgnoreCase);

        var color = HyperXQuadCastProtocol.BuildDirectColorPacket(RgbColor.Gold, RgbColor.Cyan);
        Assert.Equal(65, color.Length);
        Assert.Equal(0x81, color[1]);
        Assert.Equal(0xD4, color[2]);
        Assert.Equal(0x81, color[5]);
        Assert.Equal(0xD4, color[7]);

        var apply = HyperXQuadCastProtocol.BuildRegisterPacket(HyperXQuadCastProtocol.RegApplyDirect, 0, 1);
        Assert.Equal(0x04, apply[1]);
        Assert.Equal(0xF2, apply[2]);
        Assert.Equal(0x01, apply[9]);

        var eot = HyperXQuadCastProtocol.BuildEotPacket(1);
        Assert.Equal(0x08, eot[1]);
        Assert.Equal(0xAA, eot[0x3F]);
        Assert.Equal(0x55, eot[0x40]);
    }

    [Fact]
    public void RazerChroma_UsesTransaction3F_ValidXorCrc_AndDisablesHardwareSave()
    {
        var report = RazerChromaProtocol.BuildStaticColorReport(RgbColor.Gold);
        Assert.Equal(90, report.Length);
        Assert.Equal(0x3F, report[1]); // Goliathus Extended transaction ID
        Assert.Equal(0x0F, report[6]);
        Assert.Equal(0x02, report[7]);
        Assert.Equal(0x00, report[8]); // NO_SAVE
        Assert.Equal(0xD4, report[14]);
        Assert.Equal(0xA7, report[15]);
        Assert.Equal(0x3A, report[16]);

        byte expectedCrc = 0;
        for (var i = 2; i <= 87; i++) expectedCrc ^= report[i];
        Assert.Equal(expectedCrc, report[88]);

        var prefixed = RazerChromaProtocol.FormatForStream(report, 91);
        Assert.Equal(91, prefixed.Length);
        Assert.Equal(0x00, prefixed[0]);

        var dev = new RazerGoliathusDevice(new StubHidEnumerator(), new StubHidDescriptor(0x1532, 0x0C02, "usb://mat", 0, 91), new ModuleManifest());
        Assert.False(dev.Capabilities.SupportsHardwareSave);
        Assert.False(dev.TrySaveHardwareFallback(RgbColor.Gold, 1.0, out _));
    }

    [Fact]
    public void RadeonLedProtocol_EncodesCMR6000Packets()
    {
        var enable = RadeonLedProtocol.BuildEnablePacket();
        Assert.Equal(65, enable.Length);
        Assert.Equal(0x41, enable[1]);
        Assert.Equal(0x80, enable[2]);

        var color = RadeonLedProtocol.BuildDirectColorPacket(RgbColor.Gold);
        Assert.Equal(0x51, color[1]);
        Assert.Equal(0x2C, color[2]);
        Assert.Equal(0xD4, color[0x0B]);
        Assert.Equal(0xA7, color[0x0C]);
        Assert.Equal(0x3A, color[0x0D]);

        var apply = RadeonLedProtocol.BuildApplyPacket();
        Assert.Equal(0x51, apply[1]);
        Assert.Equal(0x28, apply[2]);
        Assert.Equal(0xE0, apply[5]);
    }

    [Fact]
    public void ZeroAllocSpanBuilders_MatchByteArrayBuildersExactly()
    {
        // ASUS Aura uniform direct chunk
        var expectedAura = AsusAuraProtocol.BuildDirectColorPacket(
            AsusAuraProtocol.FixedDirectChannel, 0, Enumerable.Repeat(RgbColor.Gold, 12).ToArray(), apply: true);
        Span<byte> actualAura = stackalloc byte[AsusAuraProtocol.ReportLength];
        AsusAuraProtocol.WriteUniformDirectColorPacket(actualAura, AsusAuraProtocol.FixedDirectChannel, 0, 12, RgbColor.Gold, apply: true);
        Assert.Equal(expectedAura, actualAura.ToArray());

        // Corsair Node Pro uniform color chunk
        var expectedCorsair = CorsairNodeProProtocol.BuildColorChannelChunk(1, 0, 2, Enumerable.Repeat((byte)0x3A, 20).ToArray());
        Span<byte> actualCorsair = stackalloc byte[CorsairNodeProProtocol.ReportLength];
        CorsairNodeProProtocol.WriteUniformColorChannelChunk(actualCorsair, 1, 0, 2, 0x3A, 20);
        Assert.Equal(expectedCorsair, actualCorsair.ToArray());

        // Razer Chroma 91-byte prefixed report
        var expectedRazer = RazerChromaProtocol.FormatForStream(RazerChromaProtocol.BuildStaticColorReport(RgbColor.Gold), 91);
        Span<byte> actualRazer = stackalloc byte[RazerChromaProtocol.ReportSize + 1];
        var written = RazerChromaProtocol.WriteStaticColorReportForStream(actualRazer, RgbColor.Gold, 91);
        Assert.Equal(91, written);
        Assert.Equal(expectedRazer, actualRazer[..written].ToArray());
    }

    [Fact]
    public void HidRgbDeviceBase_CachesZonesAndInvalidatesOnSettingChange()
    {
        var enumerator = new StubHidEnumerator();
        var desc = new StubHidDescriptor(AsusAuraProtocol.VendorId, AsusAuraProtocol.ProductId, "usb://aura");
        using var aura = new AsusAuraDevice(enumerator, desc, new ModuleManifest());

        var z1 = aura.Zones;
        var z2 = aura.Zones;
        Assert.Same(z1, z2);
        Assert.Equal(30, z1[1].LedCount);

        aura.UpdateModuleSetting("argb_led_count", "45");
        var z3 = aura.Zones;
        Assert.NotSame(z1, z3);
        Assert.Equal(45, z3[1].LedCount);
    }
}

using System.Collections.Immutable;
using System.Text;
using LibreHardwareMonitor.Hardware;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using MarinRGB.Module.ASRockPolychrome;
using MarinRGB.Module.AsusAura;
using MarinRGB.Module.BuiltInEffects;
using MarinRGB.Module.CorsairNodePro;
using MarinRGB.Module.GigabyteFusion;
using MarinRGB.Module.HyperXQuadCast;
using MarinRGB.Module.LibreHardwareMonitor;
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
    string? Manufacturer = null,
    int UsagePage = 0,
    int Usage = 0) : IHidDeviceDescriptor;

internal sealed class RecordingHidStream(IHidDeviceDescriptor descriptor) : IHidDeviceStream
{
    public IHidDeviceDescriptor Descriptor => descriptor;
    public List<byte[]> Writes { get; } = new();
    public List<byte[]> FeatureSets { get; } = new();
    public int FeatureGetCount { get; private set; }
    public int ReadCount { get; private set; }
    public Func<byte[], byte[]?>? OnWriteReply { get; init; }
    private readonly Queue<byte[]> _readQueue = new();

    public void Write(ReadOnlySpan<byte> report)
    {
        var arr = report.ToArray();
        Writes.Add(arr);
        var reply = OnWriteReply?.Invoke(arr);
        if (reply is not null) _readQueue.Enqueue(reply);
    }

    public int Read(Span<byte> buffer, TimeSpan timeout)
    {
        ReadCount++;
        if (_readQueue.Count == 0) return 0;
        var next = _readQueue.Dequeue();
        next.CopyTo(buffer);
        return next.Length;
    }

    public void SetFeature(ReadOnlySpan<byte> report) => FeatureSets.Add(report.ToArray());

    public void GetFeature(Span<byte> buffer)
    {
        FeatureGetCount++;
        if (buffer.Length > 1) buffer[1] = 0x02; // Razer ACK status
    }

    public void Dispose() { }
}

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

    [Fact]
    public void AsusAura_DiscoversMultipleMotherboardAndTerminalPids()
    {
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x0B05, 0x19AF, "usb://asus-z790&mi_02", 65, 65, 65),
            new StubHidDescriptor(0x0B05, 0x1889, "usb://asus-terminal", 65, 65, 65),
            new StubHidDescriptor(0x0B05, 0x9999, "usb://asus-other", 65, 65, 65));

        var plugin = new AsusAuraPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();

        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => d.DeviceId == "asus-aura-0b05-19af");
        Assert.Contains(devices, d => d.DeviceId == "asus-aura-0b05-1889" && d.DisplayName == "ASUS ROG Aura Terminal");
    }

    [Fact]
    public void GigabyteFusion_EncodesBgrZoneEffectAndApplyPackets_AndDiscoversAllChipPids()
    {
        var pkt = GigabyteFusionProtocol.BuildZoneEffectPacket(5, 0x8297, RgbColor.Gold);
        Assert.Equal(64, pkt.Length);
        Assert.Equal(0xCC, pkt[0]);
        Assert.Equal(0x25, pkt[1]); // 0x20 + 5
        Assert.Equal(1 << 5, pkt[2]);
        Assert.Equal(GigabyteFusionProtocol.EffectStatic, pkt[11]);
        Assert.Equal(GigabyteFusionProtocol.MaxHardwareBrightness, pkt[12]);
        Assert.Equal(0x3A, pkt[14]); // B
        Assert.Equal(0xA7, pkt[15]); // G
        Assert.Equal(0xD4, pkt[16]); // R

        var apply5711 = GigabyteFusionProtocol.BuildApplyPacket(0x5711);
        Assert.Equal(0xCC, apply5711[0]);
        Assert.Equal(0x28, apply5711[1]);
        Assert.Equal(0xFF, apply5711[2]);
        Assert.Equal(0x07, apply5711[3]);

        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x048D, 0x8297, "usb://gb-it8297", 0, 64, 0),
            new StubHidDescriptor(0x048D, 0x5702, "usb://gb-it5702", 0, 64, 0));

        var plugin = new GigabyteFusionPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => d.DeviceId == "gigabyte-fusion-048d-8297");
        Assert.Contains(devices, d => d.DeviceId == "gigabyte-fusion-048d-5702");
    }

    [Fact]
    public void ASRockPolychrome_EncodesGrbAndRgSwapZonePacketsAndCommit()
    {
        var normal = ASRockPolychromeProtocol.BuildZonePacket(2, RgbColor.Gold, rgSwap: false);
        Assert.Equal(65, normal.Length);
        Assert.Equal(0x10, normal[1]);
        Assert.Equal(0x02, normal[3]);
        Assert.Equal(0x01, normal[4]); // Static
        Assert.Equal(0xA7, normal[5]); // G first when rgSwap == false
        Assert.Equal(0xD4, normal[6]); // R second
        Assert.Equal(0x3A, normal[7]); // B

        var swapped = ASRockPolychromeProtocol.BuildZonePacket(2, RgbColor.Gold, rgSwap: true);
        Assert.Equal(0xD4, swapped[5]); // R first when rgSwap == true
        Assert.Equal(0xA7, swapped[6]); // G second
        Assert.Equal(0x3A, swapped[7]);

        var commit = ASRockPolychromeProtocol.BuildCommitPacket();
        Assert.Equal(0x12, commit[1]);

        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x26CE, 0x01A2, "usb://asrock-mb", 65, 0, 65),
            new StubHidDescriptor(0x26CE, 0x01A6, "usb://asrock-deskmini", 65, 0, 65));

        var plugin = new ASRockPolychromePlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => d.DeviceId == "asrock-polychrome-26ce-01a2");
        Assert.Contains(devices, d => d.DeviceId == "asrock-polychrome-26ce-01a6");
    }

    [Fact]
    public void CorsairNodePro_DiscoversMultiControllerFamilyWithProperChannelCounts()
    {
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x1B1C, 0x0C0B, "usb://corsair-node-pro", 65, 0, 65),
            new StubHidDescriptor(0x1B1C, 0x0C10, "usb://corsair-cmd-pro", 65, 0, 65),
            new StubHidDescriptor(0x1B1C, 0x0C1A, "usb://corsair-node-core", 65, 0, 65));

        var plugin = new CorsairNodeProPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();

        Assert.Equal(3, devices.Count);
        Assert.Equal(2, devices.Single(d => d.DeviceId == "corsair-node-pro-1b1c-0c0b").Zones.Count);
        Assert.Equal(2, devices.Single(d => d.DeviceId == "corsair-1b1c-0c10").Zones.Count);
        Assert.Single(devices.Single(d => d.DeviceId == "corsair-1b1c-0c1a").Zones);
    }

    [Fact]
    public void RazerChroma_DiscoversMultipleDeviceFamiliesWithCorrectTransactionIds()
    {
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x1532, 0x0287, "usb://razer-bw-v4&mi_00", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x0084, "usb://razer-da-v2&mi_00", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x026C, "usb://razer-huntsman-v2&mi_00", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x0271, "usb://razer-bw-v3-mini-wl&mi_00", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x00A4, "usb://razer-dock-pro&mi_00", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x0C02, "usb://razer-goliathus&mi_00", 0, 91, 0));

        var plugin = new RazerChromaPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices().Cast<RazerChromaDevice>().ToList();

        Assert.Equal(6, devices.Count);
        Assert.Equal(0x1F, devices.Single(d => d.DeviceId == "razer-1532-0287").TransactionId);
        Assert.Equal(0x1F, devices.Single(d => d.DeviceId == "razer-1532-0084").TransactionId);
        Assert.Equal(0x3F, devices.Single(d => d.DeviceId == "razer-1532-026c").TransactionId);
        Assert.Equal(0x9F, devices.Single(d => d.DeviceId == "razer-1532-0271").TransactionId);
        Assert.Equal(0xFF, devices.Single(d => d.DeviceId == "razer-1532-00a4").TransactionId);
        Assert.Equal(0x3F, devices.Single(d => d.DeviceId == "razer-goliathus-1532-0c02").TransactionId);
    }

    [Fact]
    public void HyperX_DiscoversMicsKeyboardsAndMiceAcrossKingstonAndHpVids()
    {
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x0951, 0x171D, "usb://quadcast-audio", 0, 65, 0),
            new StubHidDescriptor(0x03F0, 0x0F8B, "usb://quadcast-hp", 0, 65, 0),
            new StubHidDescriptor(0x03F0, 0x098C, "usb://duocast-hp", 0, 65, 0),
            new StubHidDescriptor(0x0951, 0x16E5, "usb://alloy-origins&mi_03", 0, 65, 0),
            new StubHidDescriptor(0x03F0, 0x058F, "usb://alloy-elite2-hp&mi_03", 0, 65, 0),
            new StubHidDescriptor(0x0951, 0x16D3, "usb://pulsefire-surge&mi_01", 0, 264, 0),
            new StubHidDescriptor(0x03F0, 0x0F8F, "usb://pulsefire-haste-hp&mi_03", 0, 65, 0));

        var plugin = new HyperXQuadCastPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();

        Assert.Equal(6, devices.Count);
        Assert.DoesNotContain(devices, d => d.DeviceId.Contains("171d", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(devices, d => d.DisplayName == "HyperX QuadCast S");
        Assert.Contains(devices, d => d.DisplayName == "HyperX DuoCast");
        Assert.Contains(devices, d => d.DisplayName == "HyperX Alloy Origins");
        Assert.Contains(devices, d => d.DisplayName == "HyperX Alloy Elite 2");
        Assert.Contains(devices, d => d.DisplayName == "HyperX Pulsefire Surge");
        Assert.Contains(devices, d => d.DisplayName == "HyperX Pulsefire Haste");

        var kbInit = HyperXQuadCastProtocol.BuildKeyboardDirectInitPacket(0x09);
        Assert.Equal(0x04, kbInit[1]);
        Assert.Equal(0xF2, kbInit[2]);
        Assert.Equal(0x09, kbInit[9]);

        var surge = HyperXQuadCastProtocol.BuildPulsefireSurgePacket(RgbColor.Gold, RgbColor.Cyan);
        Assert.Equal(264, surge.Length);
        Assert.Equal(0x07, surge[0]);
        Assert.Equal(0x14, surge[1]);
        Assert.Equal(0xD4, surge[0x08]);
        Assert.Equal(0xA7, surge[0x28]);
        Assert.Equal(0x3A, surge[0x48]);
        Assert.Equal(0x00, surge[0x6C]);
        Assert.Equal(0xD4, surge[0x6D]);
        Assert.Equal(0xFF, surge[0x6E]);

        var hasteColor = HyperXQuadCastProtocol.BuildPulsefireHasteColorPacket(RgbColor.Gold);
        Assert.Equal(65, hasteColor.Length);
        Assert.Equal(0x81, hasteColor[1]);
        Assert.Equal(0xD4, hasteColor[2]);
        Assert.Equal(0x00, hasteColor[8]);
    }

    [Fact]
    public void LogitechHidPP_DiscoversMultiSlotReceiverAndWiredMouse_AndSkipsOfficeReceivers()
    {
        var receiverDesc = new StubHidDescriptor(0x046D, 0xC539, "usb://logi-recv&mi_02&col02", 20, 0, 20);
        var wiredMouseDesc = new StubHidDescriptor(0x046D, 0xC08B, "usb://logi-g502&mi_01", 20, 0, 20);
        var unifyingDesc = new StubHidDescriptor(0x046D, 0xC52B, "usb://logi-unifying&mi_02", 20, 0, 20);

        var enumerator = new StubHidEnumerator(receiverDesc, wiredMouseDesc, unifyingDesc)
        {
            OpenFactory = d => new FakeMultiLogitechHidPPStream(d)
        };

        var plugin = new LogitechHidPPPlugin(enumerator, new ModuleManifest());
        var devices = plugin.DiscoverDevices();

        Assert.Equal(3, devices.Count);
        Assert.DoesNotContain(devices, d => d.DeviceId.Contains("c52b", StringComparison.OrdinalIgnoreCase));

        var gPro = devices.Single(d => d.DeviceId == "logitech-046d-c539-s01");
        Assert.Equal("G PRO Wireless", gPro.DisplayName);
        Assert.Equal(2, gPro.Zones.Count);

        var g915 = devices.Single(d => d.DeviceId == "logitech-046d-c539-s02");
        Assert.Equal("G915 TKL", g915.DisplayName);
        Assert.Single(g915.Zones);

        var g502 = devices.Single(d => d.DeviceId == "logitech-046d-c08b-sff");
        Assert.Equal("G502 HERO", g502.DisplayName);
        Assert.Equal(2, g502.Zones.Count);
    }

    [Fact]
    public void HidRgbDeviceBase_DeviceCapabilitiesTakePrecedenceOverManifest()
    {
        var quadCastManifest = new ModuleManifest
        {
            Capabilities = new DeviceCapabilityDescriptor
            {
                SupportsHardwareSave = true,
                KeepAliveIntervalMs = 0,
                DeviceRoleNote = "QuadCast mic manifest note"
            }
        };
        var enumerator = new StubHidEnumerator(
            new StubHidDescriptor(0x0951, 0x16E5, "usb://alloy-origins&mi_03", 0, 65, 0));

        var plugin = new HyperXQuadCastPlugin(enumerator, quadCastManifest);
        var keyboard = Assert.Single(plugin.DiscoverDevices());

        Assert.False(keyboard.Capabilities.SupportsHardwareSave);
        Assert.Equal(50, keyboard.Capabilities.KeepAliveIntervalMs);
        Assert.NotEqual("QuadCast mic manifest note", keyboard.Capabilities.DeviceRoleNote);
    }

    [Fact]
    public void LogitechHidPP_LiveApplyNeverPersistsToFlash_AndMatchesErrorsAndFunctionId()
    {
        var desc = new StubHidDescriptor(0x046D, 0xC547, "usb://logitech-mi02", 20, 0, 20, UsagePage: 0xFF00);
        var fakeStream = new FakeLogitech8071Stream(desc);
        var enumerator = new StubHidEnumerator(desc) { OpenFactory = _ => fakeStream };
        using var dev = new LogitechProXTklDevice(enumerator, desc, new ModuleManifest());

        dev.Connect();
        fakeStream.Writes.Clear();

        dev.ApplyFrame(RenderFrame.Uniform(1, DateTimeOffset.UtcNow, RgbColor.Gold, 2));

        // Live ApplyFrame on 0x8071 must use volatile flags (0x05) and persist=0 (never persist=1 flash write!).
        Assert.Contains(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x5A && p[5] == 0x03 && p[6] == 0x05);
        Assert.Contains(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x1A && p[16] == 0x00);
        Assert.DoesNotContain(fakeStream.Writes, p => p[2] == 0x08 && p[3] == 0x1A && p[16] == 0x01);

        // MatchesHidPPResponse checks HID++ 2.0 error format, HID++ 1.0 short error, and exact function ID
        byte[] err20 = [0x11, 0x01, 0xFF, 0x08, 0x1A, 0x05, 0x00];
        Assert.True(LogitechHidPPDevice.MatchesHidPPResponse(err20, err20.Length, 0x01, 0x08, 0x1A, out var isErr20));
        Assert.True(isErr20);

        byte[] err10 = [0x10, 0x02, 0x8F, 0x00, 0x00, 0x09, 0x00];
        Assert.True(LogitechHidPPDevice.MatchesHidPPResponse(err10, err10.Length, 0x02, 0x00, 0x0A, out var isErr10));
        Assert.True(isErr10);

        byte[] wrongFn = [0x11, 0x01, 0x08, 0x2A, 0x00, 0x00, 0x00];
        Assert.False(LogitechHidPPDevice.MatchesHidPPResponse(wrongFn, wrongFn.Length, 0x01, 0x08, 0x1A, out _));

        // Unknown Logitech device on non-HID++ UsagePage (e.g. webcam/wheel) must NOT be probed
        var webcam = new StubHidDescriptor(0x046D, 0x0892, "usb://logi-webcam", 20, 0, 20, UsagePage: 0x0001);
        var webcamEnum = new StubHidEnumerator(webcam) { OpenFactory = _ => throw new InvalidOperationException("Must not open non-HID++ device") };
        Assert.Empty(new LogitechHidPPPlugin(webcamEnum, new ModuleManifest()).DiscoverDevices());
    }

    [Fact]
    public void GigabyteFusion_WritesAllChipZonesAndCapsBrightness_AndExposes11ZonesOn5711()
    {
        var desc8297 = new StubHidDescriptor(0x048D, 0x8297, "usb://gb-8297", 0, 64, 0);
        var stream = new RecordingHidStream(desc8297);
        var enumerator = new StubHidEnumerator(desc8297) { OpenFactory = _ => stream };
        Assert.True(GigabyteFusionProtocol.TryGetProduct(0x048D, 0x8297, out var spec8297));
        using var dev = new GigabyteFusionDevice(enumerator, desc8297, new ModuleManifest(), spec8297);

        dev.Connect();
        stream.FeatureSets.Clear();

        dev.ApplyFrame(RenderFrame.Uniform(1, DateTimeOffset.UtcNow, RgbColor.Gold, 1));

        // Must write all 8 zone registers 0x20..0x27 (not just 0x20!) followed by CmdApply (0x28), with brightness <= 0x64
        var zoneRegs = stream.FeatureSets
            .Where(p => p[0] == 0xCC && p[1] is >= 0x20 and <= 0x27)
            .Select(p => p[1])
            .Distinct()
            .OrderBy(b => b)
            .ToArray();
        Assert.Equal([0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27], zoneRegs);
        Assert.All(stream.FeatureSets.Where(p => p[1] is >= 0x20 and <= 0x27),
            p => Assert.True(p[12] <= GigabyteFusionProtocol.MaxHardwareBrightness));
        Assert.Contains(stream.FeatureSets, p => p[0] == 0xCC && p[1] == GigabyteFusionProtocol.CmdApply);

        // IT5711 exposes 11 zones
        var desc5711 = new StubHidDescriptor(0x048D, 0x5711, "usb://gb-5711", 0, 64, 0);
        Assert.True(GigabyteFusionProtocol.TryGetProduct(0x048D, 0x5711, out var spec5711));
        using var dev5711 = new GigabyteFusionDevice(new StubHidEnumerator(desc5711), desc5711, new ModuleManifest(), spec5711);
        Assert.Equal(11, dev5711.Zones.Count);
    }

    [Fact]
    public void AsusAura_Computes16BitMask_RejectsUndersizedReports_AndDeduplicatesDuplicateControllers()
    {
        var pkt = AsusAuraProtocol.BuildSetEffectColor(0x00, RgbColor.Gold, 12);
        Assert.Equal(0xFF, pkt[3]); // low byte of (1 << 12) - 1 = 0x0FFF
        Assert.Equal(0x0F, pkt[4]); // high byte

        // Undersized interface (< 65 output bytes) must be rejected (no FirstOrDefault fallback)
        var undersized = new StubHidDescriptor(0x0B05, 0x19AF, "usb://asus-bad", MaxOutputReportLength: 32, MaxFeatureReportLength: 65);
        Assert.Empty(new AsusAuraPlugin(new StubHidEnumerator(undersized), new ModuleManifest()).DiscoverDevices());

        // Two distinct physical controllers with same PID must both be discovered with distinct IDs
        var dup1 = new StubHidDescriptor(0x0B05, 0x1889, @"\\?\hid#vid_0b05&pid_1889#7&111111#0", 65, 65, 65);
        var dup2 = new StubHidDescriptor(0x0B05, 0x1889, @"\\?\hid#vid_0b05&pid_1889#7&222222#0", 65, 65, 65);
        var found = new AsusAuraPlugin(new StubHidEnumerator(dup1, dup2), new ModuleManifest()).DiscoverDevices();
        Assert.Equal(2, found.Count);
        Assert.NotEqual(found[0].DeviceId, found[1].DeviceId);
    }

    [Fact]
    public void CorsairNodePro_TracksPerChannelInitAndSendsFlashSaveCommand()
    {
        var desc = new StubHidDescriptor(0x1B1C, 0x0C0B, "usb://corsair-node-pro", 65, 0, 65);
        var stream = new RecordingHidStream(desc);
        var enumerator = new StubHidEnumerator(desc) { OpenFactory = _ => stream };
        using var dev = new CorsairNodeProDevice(enumerator, desc, new ModuleManifest());

        dev.Connect();
        // Identify only channel 0 -> must NOT prevent channel 1 from getting reset/port-mode init on first ApplyFrame
        Assert.True(dev.ExecuteAction("ch1_identify", out _));
        stream.Writes.Clear();

        dev.ApplyFrame(new RenderFrame(1, DateTimeOffset.UtcNow, ImmutableArray.Create(RgbColor.Gold, RgbColor.Cyan)));
        Assert.Contains(stream.Writes, p => p[1] == CorsairNodeProProtocol.CmdWriteLedReset && p[2] == 1);
        Assert.Contains(stream.Writes, p => p[1] == CorsairNodeProProtocol.CmdWriteLedPortType && p[2] == 1);

        // Hardware fallback save must issue flash-commit opcode 0x36
        stream.Writes.Clear();
        Assert.True(dev.TrySaveHardwareFallback(RgbColor.Gold, 1.0, out _));
        Assert.Contains(stream.Writes, p => p[1] == CorsairNodeProProtocol.CmdWriteLedSave && p[2] == 0);
        Assert.Contains(stream.Writes, p => p[1] == CorsairNodeProProtocol.CmdWriteLedSave && p[2] == 1);
    }

    [Fact]
    public void RadeonLed_LiveApplySkipsFlashCommit_AndHardwareSaveCommits()
    {
        var desc = new StubHidDescriptor(0x2516, 0x014D, "usb://radeon", 65, 0, 65);
        var stream = new RecordingHidStream(desc);
        var enumerator = new StubHidEnumerator(desc) { OpenFactory = _ => stream };
        using var dev = new RadeonLedDevice(enumerator, desc, new ModuleManifest());

        dev.Connect();
        dev.ApplyFrame(RenderFrame.Uniform(1, DateTimeOffset.UtcNow, RgbColor.Gold, 1));
        Assert.Contains(stream.Writes, p => p[1] == 0x51 && p[2] == 0x2C);
        Assert.DoesNotContain(stream.Writes, p => p[1] == 0x51 && p[2] == 0x28);

        stream.Writes.Clear();
        Assert.True(dev.TrySaveHardwareFallback(RgbColor.Gold, 1.0, out _));
        Assert.Contains(stream.Writes, p => p[1] == 0x51 && p[2] == 0x28);
    }

    [Fact]
    public void RazerChroma_DiscreteLedMouseWritesMultipleLedsAndReadsStatus_AndExcludesNonRgb()
    {
        // Non-RGB DeathAdder Essential (0x006E / 0x0071) must not be discovered
        var nonRgbEnum = new StubHidEnumerator(
            new StubHidDescriptor(0x1532, 0x006E, "usb://da-essential", 0, 91, 0),
            new StubHidDescriptor(0x1532, 0x0071, "usb://da-essential-white", 0, 91, 0));
        Assert.Empty(new RazerChromaPlugin(nonRgbEnum, new ModuleManifest()).DiscoverDevices());

        // EffectNone (Black) must encode data_size=0x06 and num_colors=0x00
        var offReport = RazerChromaProtocol.BuildStaticColorReport(RgbColor.Black, transactionId: 0x1F, ledId: 0x04);
        Assert.Equal(0x06, offReport[5]);
        Assert.Equal(0x00, offReport[10]); // EffectNone
        Assert.Equal(0x00, offReport[13]); // num_colors = 0

        // DeathAdder V2 (0x0084) must send both Scroll (0x01) and Logo (0x04) LEDs and read status via GetFeature
        var daV2Desc = new StubHidDescriptor(0x1532, 0x0084, "usb://razer-da-v2&mi_00", 0, 91, 0);
        var stream = new RecordingHidStream(daV2Desc);
        var enumerator = new StubHidEnumerator(daV2Desc) { OpenFactory = _ => stream };
        var dev = Assert.Single(new RazerChromaPlugin(enumerator, new ModuleManifest()).DiscoverDevices());
        using (dev)
        {
            dev.Connect();
            dev.ApplyFrame(RenderFrame.Uniform(1, DateTimeOffset.UtcNow, RgbColor.Gold, 1));
            var ledIds = stream.FeatureSets.Select(p => p[10]).ToList(); // 1-byte report ID prefix + offset 9 = index 10
            Assert.Contains((byte)0x01, ledIds);
            Assert.Contains((byte)0x04, ledIds);
            Assert.Equal(stream.FeatureSets.Count, stream.FeatureGetCount);
        }
    }

    [Fact]
    public void LibreHardwareMonitor_SanitizesNonFiniteDutyAndScopesB550HeaderRenaming()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LibreHardwareMonitorHost.SanitizeDutyForHardware(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => LibreHardwareMonitorHost.SanitizeDutyForHardware(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => LibreHardwareMonitorHost.SanitizeDutyForHardware(double.NegativeInfinity));
        Assert.Equal(0f, LibreHardwareMonitorHost.SanitizeDutyForHardware(-10));
        Assert.Equal(100f, LibreHardwareMonitorHost.SanitizeDutyForHardware(125));
        Assert.Equal(42.5f, LibreHardwareMonitorHost.SanitizeDutyForHardware(42.5));

        // B550-F header map must ONLY apply to Motherboard / SuperIO, never GPU fans!
        Assert.Equal("CPU Fan", LibreHardwareMonitorHost.MapFriendlyHeaderName("Fan #2", isAsusB550Board: true, HardwareType.SuperIO));
        Assert.Equal("Fan #2", LibreHardwareMonitorHost.MapFriendlyHeaderName("Fan #2", isAsusB550Board: true, HardwareType.GpuAmd));
        Assert.Equal("Fan #2", LibreHardwareMonitorHost.MapFriendlyHeaderName("Fan #2", isAsusB550Board: false, HardwareType.SuperIO));
    }

    [Fact]
    public void BuiltInEffects_HandlesNonFiniteInputsAndTempReactiveFallbacks()
    {
        var effects = new BuiltInEffectsPlugin().CreateEffects().ToDictionary(e => e.Mode);
        var badCfg = new DeviceLightingConfig
        {
            PrimaryColorHex = "#D4A73A",
            SecondaryColorHex = "#5EA3E0",
            Brightness = double.NaN,
            SpeedHz = double.PositiveInfinity,
            TempMinC = 70,
            TempMaxC = 70,
            TempSensorId = ""
        };
        var now = DateTimeOffset.UtcNow;

        foreach (var mode in new[] { LightingMode.Static, LightingMode.Breathing, LightingMode.Rainbow, LightingMode.SmoothGradient, LightingMode.TempReactive })
        {
            var frame = effects[mode].Evaluate(new EffectContext(1, double.NaN, 0.04, 3, badCfg, TelemetrySnapshot.Empty()), now);
            Assert.Equal(3, frame.Colors.Length);
        }

        // TempReactive with real snapshot interpolates cool -> warm -> hot cleanly
        var hotSnap = new TelemetrySnapshot(
            now,
            new Dictionary<string, double> { ["cpu:0"] = 85.0 },
            new Dictionary<string, double>(),
            new Dictionary<string, int>(),
            new Dictionary<string, double>(),
            [new TemperatureSensorInfo("cpu:0", "CPU", "CPU", 85.0)],
            Array.Empty<FanChannelInfo>(),
            IsAvailable: true,
            StatusMessage: null);
        var tempCfg = new DeviceLightingConfig
        {
            Brightness = 1.0,
            CoolColorHex = "#0000FF",
            WarmColorHex = "#FFFF00",
            HotColorHex = "#FF0000",
            TempMinC = 35,
            TempMaxC = 85,
            TempSensorId = "cpu:0"
        };
        var hotFrame = effects[LightingMode.TempReactive].Evaluate(new EffectContext(2, 0, 0.04, 1, tempCfg, hotSnap), now);
        Assert.Equal(new RgbColor(255, 0, 0), hotFrame.Colors[0]);
    }
}

internal sealed class FakeMultiLogitechHidPPStream(IHidDeviceDescriptor descriptor) : IHidDeviceStream
{
    public IHidDeviceDescriptor Descriptor => descriptor;
    private readonly Queue<byte[]> _responses = new();

    public void Write(ReadOnlySpan<byte> report)
    {
        var slot = report[1];
        var featureIdx = report[2];
        var fn = (byte)(report[3] & 0xF0);
        var resp = new byte[20];
        resp[0] = 0x11;
        resp[1] = slot;
        resp[2] = featureIdx;
        resp[3] = report[3];

        // Receiver 0xC539 has 2 paired devices: slot 1 = G PRO Wireless (0x8070, 2 zones), slot 2 = G915 TKL (0x8071, 1 zone)
        // Wired 0xC08B has slot 0xFF = G502 HERO (0x8070, 2 zones)
        var (name, rgbPage, zones) = (descriptor.ProductId, slot) switch
        {
            (0xC539, 0x01) => ("G PRO Wireless", (ushort)0x8070, (byte)2),
            (0xC539, 0x02) => ("G915 TKL", (ushort)0x8071, (byte)1),
            (0xC08B, 0xFF) => ("G502 HERO", (ushort)0x8070, (byte)2),
            _ => ((string?)null, (ushort)0, (byte)0)
        };

        if (name is null)
        {
            resp[2] = 0xFF; // HID++ 2.0 error: [3]=echoed featureIdx, [4]=echoed (fn|swId), [5]=errorCode
            resp[3] = featureIdx;
            resp[4] = report[3];
            resp[5] = 0x05;
            _responses.Enqueue(resp);
            return;
        }

        if (featureIdx == 0x00) // IRoot feature lookup
        {
            var requested = (ushort)((report[4] << 8) | report[5]);
            resp[4] = requested switch
            {
                0x0005 => 0x05,
                _ when requested == rgbPage => 0x09,
                _ => 0x00
            };
        }
        else if (featureIdx == 0x05) // 0x0005 DeviceName
        {
            var bytes = Encoding.ASCII.GetBytes(name);
            if (fn == 0x00)
            {
                resp[4] = (byte)bytes.Length;
            }
            else if (fn == 0x10)
            {
                var offset = report[4];
                var len = Math.Min(16, Math.Max(0, bytes.Length - offset));
                Array.Copy(bytes, offset, resp, 4, len);
            }
        }
        else if (featureIdx == 0x09 && fn == 0x00) // RGB GetCount
        {
            resp[4] = zones;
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

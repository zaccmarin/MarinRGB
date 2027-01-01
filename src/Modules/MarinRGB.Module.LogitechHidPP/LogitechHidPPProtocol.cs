using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.LogitechHidPP;

/// <summary>
/// Pure HID++ 2.0 packet builders for Logitech G wired devices and LIGHTSPEED wireless receivers (VID 0x046D).
/// Supports dynamic feature discovery (0x0000 IRoot), device naming (0x0005), RGB Effects v1/v2 (0x8070/0x8071),
/// and Per-Key v2 (0x8081) across Logitech G mice, keyboards, headsets, and LIGHTSPEED/PowerPlay receivers.
/// </summary>
public static class LogitechHidPPProtocol
{
    public const int VendorId = 0x046D;
    public const int ProductId = 0xC547; // Kept for compatibility (LIGHTSPEED receiver)

    public const byte ReportIdShort = 0x10;
    public const int ShortReportLength = 7;

    public const byte ReportIdLong = 0x11;
    public const int LongReportLength = 20;

    public const byte SoftwareId = 0x0A;

    public const ushort FeatureRoot = 0x0000;
    public const ushort FeatureDeviceName = 0x0005;
    public const ushort FeatureRgbEffects = 0x8070;
    public const ushort FeatureRgbEffectsV2 = 0x8071;
    public const ushort FeaturePerKeyV1 = 0x8080;
    public const ushort FeaturePerKeyV2 = 0x8081;
    public const ushort FeatureOnboardProfiles = 0x8100;
    public const ushort FeatureProfileManagement = 0x8101;

    public const byte Fn0005GetCount = 0x00;
    public const byte Fn0005GetName = 0x10;
    public const byte Fn0005GetType = 0x20;

    public const byte Fn8070GetCount = 0x00;
    public const byte Fn8070SetEffect = 0x30;
    public const byte Fn8070SwControl = 0x80;

    public const byte Fn8071GetCount = 0x00;
    public const byte Fn8071SetEffect = 0x10;
    public const byte Fn8071SwControl = 0x50;
    public const byte Fn8071PwrMode = 0x80;

    public const byte Fn8081SetRange = 0x50;
    public const byte Fn8081FrameEnd = 0x70;

    public const byte EffectOff = 0x00;
    public const byte EffectStatic = 0x01;

    /// <summary>
    /// Office/productivity wireless receivers that do not expose Logitech G RGB lighting.
    /// Excluded from probing so office peripherals are never touched.
    /// </summary>
    public static readonly IReadOnlySet<int> ExcludedOfficeReceiverPids = new HashSet<int>
    {
        0xC52B, // Unifying Receiver
        0xC52F, // Nano Receiver
        0xC532, // Unifying Receiver v2
        0xC548  // Logi Bolt Receiver
    };

    /// <summary>
    /// Logitech G LIGHTSPEED and POWERPLAY wireless receivers that multiplex paired devices on slots 0x01..0x06.
    /// </summary>
    public static readonly IReadOnlySet<int> LightspeedReceiverPids = new HashSet<int>
    {
        0xC539, // LIGHTSPEED Receiver (G Pro Wireless, G502 LS, G703, G903)
        0xC53A, // G POWERPLAY Wireless Charging System
        0xC53F, // LIGHTSPEED Receiver (G305 / compact)
        0xC541, // LIGHTSPEED Receiver (G915)
        0xC545, // LIGHTSPEED Receiver (G915 TKL)
        0xC547, // LIGHTSPEED Receiver (PRO X TKL / G915 rev2 / G502 X)
        0x0B18  // G522 LIGHTSPEED Dongle
    };

    /// <summary>
    /// Fallback friendly names for known Logitech G USB PIDs when HID++ 0x0005 DeviceName isn't queried yet.
    /// </summary>
    public static readonly IReadOnlyDictionary<int, string> KnownProductNames = new Dictionary<int, string>
    {
        [0xC080] = "Logitech G303 Daedalus Apex",
        [0xC081] = "Logitech G900 Chaos Spectrum",
        [0xC082] = "Logitech G403 Wireless",
        [0xC083] = "Logitech G403 Prodigy",
        [0xC084] = "Logitech G203 Prodigy",
        [0xC085] = "Logitech G Pro Gaming Mouse",
        [0xC086] = "Logitech G903 LIGHTSPEED",
        [0xC087] = "Logitech G703 LIGHTSPEED",
        [0xC088] = "Logitech G Pro Wireless",
        [0xC08B] = "Logitech G502 HERO",
        [0xC08C] = "Logitech G Pro HERO",
        [0xC08D] = "Logitech G502 LIGHTSPEED",
        [0xC08F] = "Logitech G403 HERO",
        [0xC090] = "Logitech G703 HERO",
        [0xC091] = "Logitech G903 HERO",
        [0xC092] = "Logitech G203 LIGHTSYNC",
        [0xC095] = "Logitech G502 X PLUS",
        [0xC09D] = "Logitech G203 LIGHTSYNC",
        [0xC332] = "Logitech G502 Proteus Spectrum",
        [0xC33E] = "Logitech G915 Wireless (Wired)",
        [0xC343] = "Logitech G915 TKL (Wired)",
        [0xC355] = "Logitech G515 LIGHTSPEED TKL",
        [0x0A87] = "Logitech G935 Wireless Headset",
        [0x0A89] = "Logitech G635 Gaming Headset",
        [0x0AB5] = "Logitech G733 LIGHTSPEED Headset",
        [0x0AFE] = "Logitech G733 LIGHTSPEED Headset",
        [0x0B19] = "Logitech G522 LIGHTSPEED",
        [0x0B1F] = "Logitech G733 LIGHTSPEED Headset",
        [0xC539] = "Logitech LIGHTSPEED Device",
        [0xC53A] = "Logitech G POWERPLAY",
        [0xC53F] = "Logitech LIGHTSPEED Device",
        [0xC541] = "Logitech G915 LIGHTSPEED",
        [0xC545] = "Logitech G915 TKL LIGHTSPEED",
        [0xC547] = "Logitech LIGHTSPEED Device"
    };

    public static void WriteGetFeatureIndex(Span<byte> buf, byte deviceIndex, ushort featureId)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = 0x00; // IRoot is always index 0x00
        buf[3] = (byte)(0x00 | SoftwareId);
        buf[4] = (byte)(featureId >> 8);
        buf[5] = (byte)(featureId & 0xFF);
    }

    public static byte[] BuildGetFeatureIndex(byte deviceIndex, ushort featureId)
    {
        var buf = new byte[LongReportLength];
        WriteGetFeatureIndex(buf, deviceIndex, featureId);
        return buf;
    }

    public static void WriteGetNameLength(Span<byte> buf, byte deviceIndex, byte nameFeatureIndex)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = nameFeatureIndex;
        buf[3] = (byte)(Fn0005GetCount | SoftwareId);
    }

    public static void WriteGetNameChunk(Span<byte> buf, byte deviceIndex, byte nameFeatureIndex, byte charOffset)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = nameFeatureIndex;
        buf[3] = (byte)(Fn0005GetName | SoftwareId);
        buf[4] = charOffset;
    }

    public static void WriteGetRgbZoneCount(Span<byte> buf, byte deviceIndex, byte rgbFeatureIndex)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = rgbFeatureIndex;
        buf[3] = (byte)(Fn8071GetCount | SoftwareId); // Both 0x8070 and 0x8071 use fn 0x00 for GetCount
    }

    public static byte[] BuildSetSwControl8071(byte deviceIndex, byte rgbFeatureIndex, byte mode, byte flags)
    {
        var buf = new byte[LongReportLength];
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = rgbFeatureIndex;
        buf[3] = (byte)(Fn8071SwControl | SoftwareId);
        buf[4] = 0x01; // set
        buf[5] = mode; // 0x03 = SW, 0x01 = FW
        buf[6] = flags; // 0x05 active SW, 0x06 transition
        return buf;
    }

    public static byte[] BuildSetSwControl8070(byte deviceIndex, byte rgbFeatureIndex, bool softwareControl)
    {
        var buf = new byte[LongReportLength];
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = rgbFeatureIndex;
        buf[3] = (byte)(Fn8070SwControl | SoftwareId);
        var v = softwareControl ? (byte)0x01 : (byte)0x00;
        buf[4] = v;
        buf[5] = v;
        return buf;
    }

    public static byte[] BuildSetRgbPowerMode(byte deviceIndex, byte rgbFeatureIndex, byte mode)
    {
        var buf = new byte[LongReportLength];
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = rgbFeatureIndex;
        buf[3] = (byte)(Fn8071PwrMode | SoftwareId);
        buf[4] = 0x01;
        buf[5] = mode;
        return buf;
    }

    public static void WriteSetZoneStatic(
        Span<byte> buf,
        byte deviceIndex,
        byte rgbFeatureIndex,
        ushort featurePage,
        byte zoneIndex,
        RgbColor color,
        bool persistToOnboard)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = rgbFeatureIndex;
        var fn = featurePage == FeatureRgbEffects ? Fn8070SetEffect : Fn8071SetEffect;
        buf[3] = (byte)(fn | SoftwareId);
        buf[4] = zoneIndex;
        buf[5] = color == RgbColor.Black ? EffectOff : EffectStatic;
        buf[6] = color.R;
        buf[7] = color.G;
        buf[8] = color.B;
        buf[9] = color == RgbColor.Black ? (byte)0x00 : (byte)0x02; // fixed-color marker
        buf[16] = persistToOnboard ? (byte)0x01 : (byte)0x00;
    }

    public static byte[] BuildSetZoneStatic(
        byte deviceIndex,
        byte rgbFeatureIndex,
        ushort featurePage,
        byte zoneIndex,
        RgbColor color,
        bool persistToOnboard)
    {
        var buf = new byte[LongReportLength];
        WriteSetZoneStatic(buf, deviceIndex, rgbFeatureIndex, featurePage, zoneIndex, color, persistToOnboard);
        return buf;
    }

    public static void WritePerKeyRange(Span<byte> buf, byte deviceIndex, byte perKeyIndex, byte startZone, byte endZone, RgbColor color)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = perKeyIndex;
        buf[3] = (byte)(Fn8081SetRange | SoftwareId);
        buf[4] = startZone;
        buf[5] = endZone;
        buf[6] = color.R;
        buf[7] = color.G;
        buf[8] = color.B;
    }

    public static byte[] BuildPerKeyRange(byte deviceIndex, byte perKeyIndex, byte startZone, byte endZone, RgbColor color)
    {
        var buf = new byte[LongReportLength];
        WritePerKeyRange(buf, deviceIndex, perKeyIndex, startZone, endZone, color);
        return buf;
    }

    public static void WritePerKeyFrameEnd(Span<byte> buf, byte deviceIndex, byte perKeyIndex)
    {
        buf.Clear();
        buf[0] = ReportIdLong;
        buf[1] = deviceIndex;
        buf[2] = perKeyIndex;
        buf[3] = (byte)(Fn8081FrameEnd | SoftwareId);
    }

    public static byte[] BuildPerKeyFrameEnd(byte deviceIndex, byte perKeyIndex)
    {
        var buf = new byte[LongReportLength];
        WritePerKeyFrameEnd(buf, deviceIndex, perKeyIndex);
        return buf;
    }
}

using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.LogitechHidPP;

/// <summary>
/// Pure HID++ 2.0 packet builders for Logitech LIGHTSPEED receivers (VID 0x046D, PID 0xC547).
/// Verified directly against OpenRGB LogitechHIDPP20Controller.cpp.
/// </summary>
public static class LogitechHidPPProtocol
{
    public const int VendorId = 0x046D;
    public const int ProductId = 0xC547;

    public const byte ReportIdShort = 0x10;
    public const int ShortReportLength = 7;

    public const byte ReportIdLong = 0x11;
    public const int LongReportLength = 20;

    public const byte SoftwareId = 0x0A;

    public const ushort FeatureRoot = 0x0000;
    public const ushort FeatureRgbEffects = 0x8070;
    public const ushort FeatureRgbEffectsV2 = 0x8071;
    public const ushort FeaturePerKeyV1 = 0x8080;
    public const ushort FeaturePerKeyV2 = 0x8081;
    public const ushort FeatureOnboardProfiles = 0x8100;
    public const ushort FeatureProfileManagement = 0x8101;

    public const byte Fn8071SetEffect = 0x10;
    public const byte Fn8071SwControl = 0x50;
    public const byte Fn8071PwrMode = 0x80;

    public const byte Fn8070SetEffect = 0x30;
    public const byte Fn8070SwControl = 0x80;

    public const byte Fn8081SetRange = 0x50;
    public const byte Fn8081FrameEnd = 0x70;

    public const byte EffectOff = 0x00;
    public const byte EffectStatic = 0x01;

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

    /// <summary>
    /// Exact SetZoneEffect payload per OpenRGB LogitechHIDPP20Controller::SetZoneEffect:
    /// data[0]=cluster, data[1]=effectIdx, data[2..4]=RGB, data[5]=0x02 (fixed marker), data[12]=persist.
    /// In the 20-byte report, data starts at buf[4], so persist is at buf[16].
    /// </summary>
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

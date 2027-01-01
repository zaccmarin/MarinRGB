using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.RadeonLed;

/// <summary>
/// Pure 65-byte HID packet builders for Cooler Master AMD Radeon RX 6000 series USB LED controller (VID 0x2516, PID 0x014D).
/// Verified directly against OpenRGB CMR6000Controller.cpp.
/// </summary>
public static class RadeonLedProtocol
{
    public const int VendorId = 0x2516;
    public const int ProductId = 0x014D;
    public const int ReportLength = 65;

    public const byte ModeDirect = 0x00;
    public const byte ModeOff = 0xFF;

    private static readonly byte[] CachedOffPacket = CreateOffPacket();
    private static readonly byte[] CachedEnablePacket = CreateEnablePacket();
    private static readonly byte[] CachedDirectConfigPacket = CreateColourConfigPacket(ModeDirect);
    private static readonly byte[] CachedApplyPacket = CreateApplyPacket();

    public static ReadOnlySpan<byte> OffPacketSpan => CachedOffPacket;
    public static ReadOnlySpan<byte> EnablePacketSpan => CachedEnablePacket;
    public static ReadOnlySpan<byte> DirectColourConfigSpan => CachedDirectConfigPacket;
    public static ReadOnlySpan<byte> ApplyPacketSpan => CachedApplyPacket;

    private static byte[] CreateOffPacket()
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = 0x41;
        buf[2] = 0x43;
        return buf;
    }

    private static byte[] CreateEnablePacket()
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = 0x41;
        buf[2] = 0x80;
        return buf;
    }

    private static byte[] CreateColourConfigPacket(byte mode)
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = 0x51;
        buf[2] = 0xA0;
        buf[3] = 0x01;
        buf[4] = 0x00;
        buf[5] = 0x00;
        buf[6] = 0x03;
        buf[7] = 0x00;
        buf[8] = 0x00;
        buf[9] = 0x05;
        buf[10] = 0x06;
        for (var i = 0x0B; i < 0x1A; i++)
        {
            buf[i] = mode;
        }
        return buf;
    }

    private static byte[] CreateApplyPacket()
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = 0x51;
        buf[2] = 0x28;
        buf[3] = 0x00;
        buf[4] = 0x00;
        buf[5] = 0xE0;
        return buf;
    }

    public static byte[] BuildOffPacket() => (byte[])CachedOffPacket.Clone();

    public static byte[] BuildEnablePacket() => (byte[])CachedEnablePacket.Clone();

    public static void WriteDirectColorPacket(Span<byte> buf, RgbColor color, byte brightness = 0xFF)
    {
        buf.Fill(0xFF);
        buf[0x00] = 0x00;
        buf[0x01] = 0x51;
        buf[0x02] = 0x2C;
        buf[0x03] = 0x01;
        buf[0x04] = 0x00;
        buf[0x05] = ModeDirect;
        buf[0x06] = 0x80; // normal speed
        buf[0x07] = 0x00; // random off
        buf[0x08] = 0xFF; // default mode flags
        buf[0x0A] = brightness;
        buf[0x0B] = color.R;
        buf[0x0C] = color.G;
        buf[0x0D] = color.B;
        buf[0x0E] = 0x00;
        buf[0x0F] = 0x00;
        buf[0x10] = 0x00;
    }

    public static byte[] BuildDirectColorPacket(RgbColor color, byte brightness = 0xFF)
    {
        var buf = new byte[ReportLength];
        WriteDirectColorPacket(buf, color, brightness);
        return buf;
    }

    public static byte[] BuildColourConfigPacket(byte mode = ModeDirect) =>
        mode == ModeDirect ? (byte[])CachedDirectConfigPacket.Clone() : CreateColourConfigPacket(mode);

    public static byte[] BuildApplyPacket() => (byte[])CachedApplyPacket.Clone();
}

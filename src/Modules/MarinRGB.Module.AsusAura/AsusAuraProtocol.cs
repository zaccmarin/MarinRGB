using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.AsusAura;

/// <summary>
/// Pure protocol packet builders for ASUS Aura USB HID controllers (VID 0x0B05, PID 0x1939, 65-byte reports).
/// Byte layout verified directly against OpenRGB AsusAuraUSBController / AsusAuraMainboardController.
/// </summary>
public static class AsusAuraProtocol
{
    public const int VendorId = 0x0B05;
    public const int ProductId = 0x1939;
    public const int ReportLength = 65;

    public const byte CmdPrefix = 0xEC;
    public const byte CmdFirmwareRequest = 0x82;
    public const byte CmdConfigRequest = 0xB0;
    public const byte CmdSetEffect = 0x35;
    public const byte CmdSetEffectColor = 0x36;
    public const byte CmdCommit = 0x3F;
    public const byte CmdDirectColor = 0x40;

    public const byte DirectCmdApply = 0x80;
    public const byte FixedDirectChannel = 0x04;
    public const int MaxLedsPerPacket = 20;

    public const byte EffectOff = 0x00;
    public const byte EffectStatic = 0x01;
    public const byte EffectDirect = 0xFF;

    public static byte[] BuildFirmwareQuery()
    {
        var buf = new byte[ReportLength];
        buf[0] = CmdPrefix;
        buf[1] = CmdFirmwareRequest;
        return buf;
    }

    public static byte[] BuildConfigQuery()
    {
        var buf = new byte[ReportLength];
        buf[0] = CmdPrefix;
        buf[1] = CmdConfigRequest;
        return buf;
    }

    /// <summary>
    /// Writes a direct-mode color frame (0xEC 0x40) into a caller-provided 65-byte span (zero allocation).
    /// </summary>
    public static void WriteDirectColorPacket(Span<byte> buf, byte channel, byte startIndex, ReadOnlySpan<RgbColor> colors, bool apply)
    {
        buf.Clear();
        var count = Math.Min(colors.Length, MaxLedsPerPacket);
        buf[0] = CmdPrefix;
        buf[1] = CmdDirectColor;
        buf[2] = (byte)(channel | (apply ? DirectCmdApply : 0x00));
        buf[3] = startIndex;
        buf[4] = (byte)count;

        for (var i = 0; i < count; i++)
        {
            var offset = 5 + (i * 3);
            buf[offset] = colors[i].R;
            buf[offset + 1] = colors[i].G;
            buf[offset + 2] = colors[i].B;
        }
    }

    /// <summary>
    /// Writes a uniform direct-mode color chunk into a caller-provided 65-byte span (zero allocation).
    /// </summary>
    public static void WriteUniformDirectColorPacket(Span<byte> buf, byte channel, byte startIndex, int count, RgbColor color, bool apply)
    {
        buf.Clear();
        var clamped = Math.Clamp(count, 0, MaxLedsPerPacket);
        buf[0] = CmdPrefix;
        buf[1] = CmdDirectColor;
        buf[2] = (byte)(channel | (apply ? DirectCmdApply : 0x00));
        buf[3] = startIndex;
        buf[4] = (byte)clamped;

        for (var i = 0; i < clamped; i++)
        {
            var offset = 5 + (i * 3);
            buf[offset] = color.R;
            buf[offset + 1] = color.G;
            buf[offset + 2] = color.B;
        }
    }

    /// <summary>
    /// Builds a direct-mode color frame (0xEC 0x40) matching OpenRGB AuraUSBController::SendDirect:
    /// [0]=0xEC, [1]=0x40, [2]=channel|(apply?0x80:0x00), [3]=startIndex, [4]=count, [5..64]=RGB triplets (max 20 LEDs).
    /// </summary>
    public static byte[] BuildDirectColorPacket(byte channel, byte startIndex, ReadOnlySpan<RgbColor> colors, bool apply)
    {
        var buf = new byte[ReportLength];
        WriteDirectColorPacket(buf, channel, startIndex, colors, apply);
        return buf;
    }

    /// <summary>
    /// Switches an Aura effect channel to built-in Effect Mode (0xEC 0x35).
    /// </summary>
    public static byte[] BuildSetEffectMode(byte effectChannel, byte effectMode, bool shutdownEffect = false)
    {
        var buf = new byte[ReportLength];
        buf[0] = CmdPrefix;
        buf[1] = CmdSetEffect;
        buf[2] = effectChannel;
        buf[3] = 0x00;
        buf[4] = shutdownEffect ? (byte)0x01 : (byte)0x00;
        buf[5] = effectMode;
        return buf;
    }

    public static byte[] BuildSetEffectColor(byte effectChannel, RgbColor color, byte ledCount)
    {
        var buf = new byte[ReportLength];
        buf[0] = CmdPrefix;
        buf[1] = CmdSetEffectColor;
        buf[2] = effectChannel;
        buf[3] = 0xFF;
        buf[4] = 0x00;
        var count = Math.Min((int)ledCount, 19);
        for (var i = 0; i < count; i++)
        {
            var offset = 5 + (i * 3);
            buf[offset] = color.R;
            buf[offset + 1] = color.G;
            buf[offset + 2] = color.B;
        }
        return buf;
    }

    public static byte[] BuildCommit()
    {
        var buf = new byte[ReportLength];
        buf[0] = CmdPrefix;
        buf[1] = CmdCommit;
        buf[2] = 0x55;
        return buf;
    }
}

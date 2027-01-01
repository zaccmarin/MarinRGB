using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.HyperXQuadCast;

/// <summary>
/// Pure HID Feature Report builders for HyperX QuadCast S (VID 0x0951, PID 0x171F, 65-byte reports).
/// Verified directly against OpenRGB HyperXMicrophoneController.cpp.
/// </summary>
public static class HyperXQuadCastProtocol
{
    public const int VendorId = 0x0951;
    public const int RgbProductId = 0x171F;
    public const int AudioOnlyProductId = 0x171D;
    public const int ReportLength = 65;

    public const byte CmdZoneMarker = 0x81;
    public const byte CmdRegister = 0x04;
    public const byte RegApplyDirect = 0xF2;
    public const byte RegSaveStart = 0x53;
    public const byte RegPostSave = 0x02;
    public const byte RegSaveCommit = 0x23;

    public static void WriteDirectColorPacket(Span<byte> buf, RgbColor upper, RgbColor lower)
    {
        buf.Clear();
        buf[0] = 0x00; // Report ID
        buf[1] = CmdZoneMarker;
        buf[2] = upper.R;
        buf[3] = upper.G;
        buf[4] = upper.B;
        buf[5] = CmdZoneMarker;
        buf[6] = lower.R;
        buf[7] = lower.G;
        buf[8] = lower.B;
    }

    public static void WriteRegisterPacket(Span<byte> buf, byte reg, byte param1, byte param2)
    {
        buf.Clear();
        buf[0] = 0x00;
        buf[1] = CmdRegister;
        buf[2] = reg;
        buf[8] = param1;
        buf[9] = param2;
    }

    /// <summary>
    /// Direct frame packet 1 (OpenRGB SendDirect):
    /// [0]=0x00, [1]=0x81, [2..4]=upper RGB, [5]=0x81, [6..8]=lower RGB.
    /// </summary>
    public static byte[] BuildDirectColorPacket(RgbColor upper, RgbColor lower)
    {
        var buf = new byte[ReportLength];
        WriteDirectColorPacket(buf, upper, lower);
        return buf;
    }

    /// <summary>
    /// Register transaction packet (OpenRGB SendToRegister):
    /// [0]=0x00, [1]=0x04, [2]=reg, [8]=param1, [9]=param2.
    /// </summary>
    public static byte[] BuildRegisterPacket(byte reg, byte param1, byte param2)
    {
        var buf = new byte[ReportLength];
        WriteRegisterPacket(buf, reg, param1, param2);
        return buf;
    }

    /// <summary>
    /// End-of-transmission save marker (OpenRGB SendEOT).
    /// </summary>
    public static byte[] BuildEotPacket(byte frameCount)
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = 0x08;
        buf[0x3C] = 0x28;
        buf[0x3D] = frameCount;
        buf[0x3E] = 0x00;
        buf[0x3F] = 0xAA;
        buf[0x40] = 0x55;
        return buf;
    }
}

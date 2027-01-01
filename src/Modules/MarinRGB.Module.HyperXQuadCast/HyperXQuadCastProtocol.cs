using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.HyperXQuadCast;

public enum HyperXDeviceFamily
{
    Microphone,
    AlloyKeyboard,
    PulsefireSurge,
    PulsefireFpsCore,
    PulsefireHaste
}

public readonly record struct HyperXProductSpec(
    int VendorId,
    int ProductId,
    string DisplayName,
    HyperXDeviceFamily Family,
    int KeyboardPacketCount = 0,
    byte KeyboardInitByte9 = 0);

/// <summary>
/// Pure HID Feature Report builders for HyperX peripherals across both Kingston (0x0951) and HP (0x03F0) VIDs:
/// - Microphones: QuadCast S (all 7 Kingston/HP PIDs) and DuoCast
/// - Keyboards: Alloy Origins, Alloy Origins 60, Alloy Origins 65, and Alloy Elite 2
/// - Mice: Pulsefire Surge, Pulsefire FPS Pro, Pulsefire Core, and Pulsefire Haste
/// </summary>
public static class HyperXQuadCastProtocol
{
    public const int VendorId = 0x0951;   // Kingston Technology
    public const int HpVendorId = 0x03F0; // HP Inc. (post-acquisition HyperX)

    public const int RgbProductId = 0x171F;
    public const int AudioOnlyProductId = 0x171D;

    public const int ReportLength = 65;
    public const int LegacyMouseReportLength = 264;

    public const byte CmdZoneMarker = 0x81;
    public const byte CmdRegister = 0x04;
    public const byte RegApplyDirect = 0xF2;
    public const byte RegSaveStart = 0x53;
    public const byte RegPostSave = 0x02;
    public const byte RegSaveCommit = 0x23;

    public const byte PulsefireReportId = 0x07;
    public const byte PulsefireSurgeDirectCmd = 0x14;
    public const byte PulsefireFpsProDirectCmd = 0x0A;

    public static readonly IReadOnlyList<HyperXProductSpec> SupportedProducts =
    [
        // Microphones (audio-only 0x0951:0x171D is intentionally excluded)
        new(VendorId,   0x171F, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x0F8B, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x068C, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x0294, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x028C, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x048C, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x0D8B, "HyperX QuadCast S", HyperXDeviceFamily.Microphone),
        new(HpVendorId, 0x098C, "HyperX DuoCast",    HyperXDeviceFamily.Microphone),

        // Keyboards (65-byte 0x04 0xF2 + 0x81 RGB direct protocol)
        new(VendorId,   0x16E5, "HyperX Alloy Origins",    HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 9, KeyboardInitByte9: 0x09),
        new(HpVendorId, 0x0591, "HyperX Alloy Origins",    HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 9, KeyboardInitByte9: 0x09),
        new(VendorId,   0x1734, "HyperX Alloy Origins 60", HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 5, KeyboardInitByte9: 0x05),
        new(HpVendorId, 0x0C8E, "HyperX Alloy Origins 60", HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 5, KeyboardInitByte9: 0x05),
        new(HpVendorId, 0x038F, "HyperX Alloy Origins 65", HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 5, KeyboardInitByte9: 0x05),
        new(VendorId,   0x1711, "HyperX Alloy Elite 2",    HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 9, KeyboardInitByte9: 0x00),
        new(HpVendorId, 0x058F, "HyperX Alloy Elite 2",    HyperXDeviceFamily.AlloyKeyboard, KeyboardPacketCount: 9, KeyboardInitByte9: 0x00),

        // Mice
        new(VendorId,   0x16D3, "HyperX Pulsefire Surge",   HyperXDeviceFamily.PulsefireSurge),
        new(HpVendorId, 0x0490, "HyperX Pulsefire Surge",   HyperXDeviceFamily.PulsefireSurge),
        new(VendorId,   0x16D7, "HyperX Pulsefire FPS Pro", HyperXDeviceFamily.PulsefireFpsCore),
        new(VendorId,   0x16DE, "HyperX Pulsefire Core",    HyperXDeviceFamily.PulsefireFpsCore),
        new(HpVendorId, 0x0D8F, "HyperX Pulsefire Core",    HyperXDeviceFamily.PulsefireFpsCore),
        new(VendorId,   0x1727, "HyperX Pulsefire Haste",   HyperXDeviceFamily.PulsefireHaste),
        new(HpVendorId, 0x0F8F, "HyperX Pulsefire Haste",   HyperXDeviceFamily.PulsefireHaste)
    ];

    private static readonly Dictionary<(int Vid, int Pid), HyperXProductSpec> ProductMap =
        SupportedProducts.ToDictionary(p => (p.VendorId, p.ProductId));

    public static bool TryGetProduct(int vendorId, int productId, out HyperXProductSpec spec) =>
        ProductMap.TryGetValue((vendorId, productId), out spec);

    // --- Microphones (QuadCast S / DuoCast) ---

    public static void WriteDirectColorPacket(Span<byte> buf, RgbColor upper, RgbColor lower)
    {
        buf.Clear();
        buf[0] = 0x00;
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

    public static byte[] BuildDirectColorPacket(RgbColor upper, RgbColor lower)
    {
        var buf = new byte[ReportLength];
        WriteDirectColorPacket(buf, upper, lower);
        return buf;
    }

    public static byte[] BuildRegisterPacket(byte reg, byte param1, byte param2)
    {
        var buf = new byte[ReportLength];
        WriteRegisterPacket(buf, reg, param1, param2);
        return buf;
    }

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

    // --- Keyboards (Alloy Origins / 60 / 65 / Elite 2) ---

    public static void WriteKeyboardDirectInitPacket(Span<byte> buf, byte initByte9)
    {
        buf.Clear();
        buf[0] = 0x00;
        buf[1] = CmdRegister;
        buf[2] = RegApplyDirect;
        buf[9] = initByte9;
    }

    public static void WriteKeyboardUniformColorPacket(Span<byte> buf, RgbColor color, int keyCount = 16)
    {
        buf.Clear();
        buf[0] = 0x00;
        var count = Math.Clamp(keyCount, 0, 16);
        for (var i = 0; i < count; i++)
        {
            var offset = 1 + (i * 4);
            buf[offset] = CmdZoneMarker;
            buf[offset + 1] = color.R;
            buf[offset + 2] = color.G;
            buf[offset + 3] = color.B;
        }
    }

    public static byte[] BuildKeyboardDirectInitPacket(byte initByte9)
    {
        var buf = new byte[ReportLength];
        WriteKeyboardDirectInitPacket(buf, initByte9);
        return buf;
    }

    public static byte[] BuildKeyboardUniformColorPacket(RgbColor color, int keyCount = 16)
    {
        var buf = new byte[ReportLength];
        WriteKeyboardUniformColorPacket(buf, color, keyCount);
        return buf;
    }

    // --- Mice (Pulsefire Surge / FPS Pro / Core / Haste) ---

    public static void WritePulsefireSurgePacket(Span<byte> buf, RgbColor ringColor, RgbColor logoColor)
    {
        buf.Clear();
        buf[0x00] = PulsefireReportId;
        buf[0x01] = PulsefireSurgeDirectCmd;
        buf[0x03] = 0xA0;

        for (var i = 0; i < 32; i++)
        {
            buf[0x08 + i] = ringColor.R;
            buf[0x28 + i] = ringColor.G;
            buf[0x48 + i] = ringColor.B;
        }

        buf[0x6C] = logoColor.R;
        buf[0x6D] = logoColor.G;
        buf[0x6E] = logoColor.B;
    }

    public static byte[] BuildPulsefireSurgePacket(RgbColor ringColor, RgbColor logoColor)
    {
        var buf = new byte[LegacyMouseReportLength];
        WritePulsefireSurgePacket(buf, ringColor, logoColor);
        return buf;
    }

    public static void WritePulsefireFpsCorePacket(Span<byte> buf, RgbColor color)
    {
        buf.Clear();
        buf[0x00] = PulsefireReportId;
        buf[0x01] = PulsefireFpsProDirectCmd;
        buf[0x02] = color.R;
        buf[0x03] = color.G;
        buf[0x04] = color.B;
        buf[0x08] = 0xA0;
    }

    public static byte[] BuildPulsefireFpsCorePacket(RgbColor color)
    {
        var buf = new byte[LegacyMouseReportLength];
        WritePulsefireFpsCorePacket(buf, color);
        return buf;
    }

    public static void WritePulsefireHasteSetupPacket(Span<byte> buf)
    {
        buf.Clear();
        buf[0x00] = 0x00;
        buf[0x01] = CmdRegister;
        buf[0x02] = RegApplyDirect;
        buf[0x08] = 0x02;
    }

    public static void WritePulsefireHasteColorPacket(Span<byte> buf, RgbColor color)
    {
        buf.Clear();
        buf[0x00] = 0x00;
        buf[0x01] = CmdZoneMarker;
        buf[0x02] = color.R;
        buf[0x03] = color.G;
        buf[0x04] = color.B;
        buf[0x08] = 0x02;
    }

    public static byte[] BuildPulsefireHasteSetupPacket()
    {
        var buf = new byte[ReportLength];
        WritePulsefireHasteSetupPacket(buf);
        return buf;
    }

    public static byte[] BuildPulsefireHasteColorPacket(RgbColor color)
    {
        var buf = new byte[ReportLength];
        WritePulsefireHasteColorPacket(buf, color);
        return buf;
    }
}

using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.ASRockPolychrome;

public readonly record struct ASRockProductSpec(int ProductId, string DefaultName, bool IsMotherboard);

/// <summary>
/// Pure 65-byte HID packet builders for ASRock Polychrome USB controllers (VID 0x26CE, PID 0x01A2 / 0x01A6).
/// </summary>
public static class ASRockPolychromeProtocol
{
    public const int VendorId = 0x26CE;
    public const int MotherboardProductId = 0x01A2;
    public const int DeskMiniStripProductId = 0x01A6;
    public const int ReportLength = 65;

    public const byte CmdSetZone = 0x10;
    public const byte CmdCommit = 0x12;
    public const byte CmdReadHeader = 0x14;

    public const byte ConfigLedCount = 0x02;
    public const byte ConfigRgSwap = 0x03;
    public const byte ZoneUnavailableMarker = 0x1E;

    public const byte ModeOff = 0x00;
    public const byte ModeStatic = 0x01;
    public const byte DefaultSpeed = 0xE0;
    public const int MaxZones = 8;

    public static readonly string[] ZoneNames =
    [
        "RGB Header 1",
        "RGB Header 2",
        "5V ARGB Header 1",
        "5V ARGB Header 2",
        "PCH",
        "I/O Cover",
        "PCB",
        "Audio / ARGB Header 3"
    ];

    public static readonly IReadOnlyList<ASRockProductSpec> SupportedProducts =
    [
        new(MotherboardProductId, "ASRock Polychrome Motherboard", true),
        new(DeskMiniStripProductId, "ASRock DeskMini Addressable Strip", false)
    ];

    private static readonly Dictionary<int, ASRockProductSpec> ProductMap =
        SupportedProducts.ToDictionary(p => p.ProductId);

    public static bool TryGetProduct(int productId, out ASRockProductSpec spec) =>
        ProductMap.TryGetValue(productId, out spec);

    public static byte[] BuildReadHeaderPacket(byte configId)
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = CmdReadHeader;
        buf[3] = configId;
        return buf;
    }

    public static void WriteZonePacket(Span<byte> buf, byte zoneType, RgbColor color, bool rgSwap, byte speed = DefaultSpeed)
    {
        buf.Clear();
        buf[0] = 0x00;
        buf[1] = CmdSetZone;
        buf[3] = zoneType;
        buf[4] = color == RgbColor.Black ? ModeOff : ModeStatic;

        if (rgSwap)
        {
            buf[5] = color.R;
            buf[6] = color.G;
        }
        else
        {
            buf[5] = color.G;
            buf[6] = color.R;
        }

        buf[7] = color.B;
        buf[8] = speed;
        buf[9] = 0xFF;
    }

    public static byte[] BuildZonePacket(byte zoneType, RgbColor color, bool rgSwap, byte speed = DefaultSpeed)
    {
        var buf = new byte[ReportLength];
        WriteZonePacket(buf, zoneType, color, rgSwap, speed);
        return buf;
    }

    public static byte[] BuildCommitPacket()
    {
        var buf = new byte[ReportLength];
        buf[0] = 0x00;
        buf[1] = CmdCommit;
        return buf;
    }
}

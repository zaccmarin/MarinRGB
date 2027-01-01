using System.Buffers.Binary;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.GigabyteFusion;

public readonly record struct GigabyteFusionProductSpec(int VendorId, int ProductId, string DefaultName);

/// <summary>
/// Pure 64-byte HID Feature Report builders for Gigabyte / AORUS RGB Fusion 2.0 USB controllers
/// (ITE IT8297, IT8950, IT5702, IT5711, and Gigabyte USB A100).
/// </summary>
public static class GigabyteFusionProtocol
{
    public const int IteVendorId = 0x048D;
    public const int GigabyteVendorId = 0x0414;
    public const int ReportLength = 64;

    public const byte ReportId = 0xCC;
    public const byte CmdZoneBase = 0x20;
    public const byte CmdApply = 0x28;
    public const byte CmdInit = 0x60;

    public const byte EffectNone = 0x00;
    public const byte EffectStatic = 0x01;

    public const int ZoneCount = 8;

    public static readonly IReadOnlyList<GigabyteFusionProductSpec> SupportedProducts =
    [
        new(IteVendorId, 0x8297, "Gigabyte RGB Fusion 2.0 (IT8297)"),
        new(IteVendorId, 0x8950, "Gigabyte RGB Fusion 2.0 (IT8950)"),
        new(IteVendorId, 0x5702, "Gigabyte RGB Fusion 2.0 (IT5702)"),
        new(IteVendorId, 0x5711, "Gigabyte RGB Fusion 2.0 (IT5711)"),
        new(GigabyteVendorId, 0xA100, "Gigabyte RGB Fusion 2.0 USB")
    ];

    private static readonly Dictionary<(int Vid, int Pid), GigabyteFusionProductSpec> ProductMap =
        SupportedProducts.ToDictionary(p => (p.VendorId, p.ProductId));

    public static bool TryGetProduct(int vendorId, int productId, out GigabyteFusionProductSpec spec) =>
        ProductMap.TryGetValue((vendorId, productId), out spec);

    /// <summary>
    /// Writes a 64-byte IT8297/IT5702 zone effect packet (Report ID 0xCC, command 0x20 + zoneIndex, BGR color at [14..16]).
    /// Pass zoneIndex = -1 to target all zones in a single broadcast packet.
    /// </summary>
    public static void WriteZoneEffectPacket(
        Span<byte> buf,
        int zoneIndex,
        int productId,
        RgbColor color,
        byte brightness = 0xFF)
    {
        buf.Clear();
        buf[0] = ReportId;

        uint zoneMask;
        if (zoneIndex < 0 || productId == 0xA100)
        {
            buf[1] = CmdZoneBase;
            zoneMask = productId == 0x5711 ? 0x07FFu : 0xFFu;
        }
        else
        {
            var clamped = Math.Clamp(zoneIndex, 0, ZoneCount - 1);
            buf[1] = (byte)(CmdZoneBase + clamped);
            zoneMask = 1u << clamped;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(2, 4), zoneMask);
        buf[11] = color == RgbColor.Black ? EffectNone : EffectStatic;
        buf[12] = brightness;
        buf[13] = 0x00;

        // Hardware expects little-endian 0x00RRGGBB -> [14]=B, [15]=G, [16]=R, [17]=0x00
        buf[14] = color.B;
        buf[15] = color.G;
        buf[16] = color.R;
        buf[17] = 0x00;
    }

    public static byte[] BuildZoneEffectPacket(int zoneIndex, int productId, RgbColor color, byte brightness = 0xFF)
    {
        var buf = new byte[ReportLength];
        WriteZoneEffectPacket(buf, zoneIndex, productId, color, brightness);
        return buf;
    }

    /// <summary>
    /// Writes a 64-byte Apply Effect packet (0xCC 0x28).
    /// </summary>
    public static void WriteApplyPacket(Span<byte> buf, int productId, uint zoneMask = 0)
    {
        buf.Clear();
        buf[0] = ReportId;
        buf[1] = CmdApply;
        var mask = zoneMask != 0
            ? zoneMask
            : (productId == 0x5711 ? 0x07FFu : 0xFFu);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(2, 4), mask);
    }

    public static byte[] BuildApplyPacket(int productId, uint zoneMask = 0)
    {
        var buf = new byte[ReportLength];
        WriteApplyPacket(buf, productId, zoneMask);
        return buf;
    }
}

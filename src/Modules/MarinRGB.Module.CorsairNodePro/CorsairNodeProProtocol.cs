using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.CorsairNodePro;

public readonly record struct CorsairControllerSpec(int ProductId, string DisplayName, int ChannelCount);

/// <summary>
/// Pure protocol packet builders for Corsair Lighting Node HID controllers (VID 0x1B1C, 65-byte reports):
/// Lighting Node Pro, Commander Pro, Lighting Node Core, LS100, LT100, Obsidian 1000D, and SPEC-OMEGA RGB.
/// </summary>
public static class CorsairNodeProProtocol
{
    public const int VendorId = 0x1B1C;
    public const int ProductId = 0x0C0B; // Lighting Node Pro (kept for compatibility)
    public const int ReportLength = 65; // Byte 0 = Report ID (0x00), Bytes 1..64 = 64-byte payload

    public static readonly IReadOnlyList<CorsairControllerSpec> SupportedProducts =
    [
        new(0x0C0B, "Corsair Lighting Node Pro", 2),
        new(0x0C10, "Corsair Commander Pro", 2),
        new(0x0C1A, "Corsair Lighting Node Core", 1),
        new(0x0C1E, "Corsair iCUE LS100", 1),
        new(0x0C23, "Corsair iCUE LT100", 2),
        new(0x1D00, "Corsair Obsidian 1000D", 2),
        new(0x1D04, "Corsair SPEC-OMEGA RGB", 2)
    ];

    private static readonly Dictionary<int, CorsairControllerSpec> ProductMap =
        SupportedProducts.ToDictionary(p => p.ProductId);

    public static bool TryGetProduct(int productId, out CorsairControllerSpec spec) =>
        ProductMap.TryGetValue(productId, out spec);

    public const byte CmdWriteLedColorValues = 0x32;
    public const byte CmdWriteLedTrigger = 0x33;
    public const byte CmdWriteLedClear = 0x34;
    public const byte CmdWriteLedGroupSet = 0x35;
    public const byte CmdWriteLedSave = 0x36;
    public const byte CmdWriteLedReset = 0x37;
    public const byte CmdWriteLedPortType = 0x38;

    public const byte PortModeHardwarePlayback = 0x01;
    public const byte PortModeSoftwarePlayback = 0x02;

    public const byte EffectHardwareStatic = 0x04;
    public const int MaxColorsPerChunk = 50;

    private static readonly byte[] CommitPacket = CreateCommitPacket();

    private static byte[] CreateCommitPacket()
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedTrigger;
        buf[2] = 0xFF;
        return buf;
    }

    public static ReadOnlySpan<byte> CommitPacketSpan => CommitPacket;

    public static byte[] BuildReset(byte channel)
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedReset;
        buf[2] = channel;
        return buf;
    }

    public static byte[] BuildClear(byte channel)
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedClear;
        buf[2] = channel;
        return buf;
    }

    public static byte[] BuildPortMode(byte channel, byte mode)
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedPortType;
        buf[2] = channel;
        buf[3] = mode;
        return buf;
    }

    /// <summary>
    /// Writes a uniform single-channel color chunk directly into a 65-byte span (zero heap allocation).
    /// </summary>
    public static void WriteUniformColorChannelChunk(
        Span<byte> buf,
        byte channel,
        byte startIndex,
        byte colorChannelIndex,
        byte uniformValue,
        int count)
    {
        buf.Clear();
        var clamped = Math.Clamp(count, 0, MaxColorsPerChunk);
        buf[1] = CmdWriteLedColorValues;
        buf[2] = channel;
        buf[3] = startIndex;
        buf[4] = (byte)clamped;
        buf[5] = colorChannelIndex; // 0 = R, 1 = G, 2 = B
        buf.Slice(6, clamped).Fill(uniformValue);
    }

    public static byte[] BuildColorChannelChunk(byte channel, byte startIndex, byte colorChannelIndex, ReadOnlySpan<byte> values)
    {
        var count = Math.Min(values.Length, MaxColorsPerChunk);
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedColorValues;
        buf[2] = channel;
        buf[3] = startIndex;
        buf[4] = (byte)count;
        buf[5] = colorChannelIndex; // 0 = R, 1 = G, 2 = B
        values[..count].CopyTo(buf.AsSpan(6, count));
        return buf;
    }

    public static byte[] BuildHardwareStaticGroup(byte channel, byte ledCount, RgbColor color)
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedGroupSet;
        buf[2] = channel;
        buf[3] = 0x00;
        buf[4] = ledCount;
        buf[5] = EffectHardwareStatic;
        buf[6] = 0x00;
        buf[7] = 0x00;
        buf[8] = 0x00;
        buf[9] = 0x00;
        buf[10] = color.R;
        buf[11] = color.G;
        buf[12] = color.B;
        buf[13] = color.R;
        buf[14] = color.G;
        buf[15] = color.B;
        buf[16] = color.R;
        buf[17] = color.G;
        buf[18] = color.B;
        return buf;
    }

    public static byte[] BuildSave(byte channel)
    {
        var buf = new byte[ReportLength];
        buf[1] = CmdWriteLedSave;
        buf[2] = channel;
        return buf;
    }

    public static byte[] BuildCommit() => (byte[])CommitPacket.Clone();
}

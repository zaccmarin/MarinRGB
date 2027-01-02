using MarinRGB.Abstractions.Models;

namespace MarinRGB.Module.RazerChroma;

/// <summary>
/// Pure 90-byte Razer HID Feature Report builders (VID 0x1532, PID 0x0C02 Goliathus Extended Chroma).
/// Verified directly against OpenRGB RazerDevices.cpp (transaction_id = 0x3F) and RazerController.cpp.
/// </summary>
public static class RazerChromaProtocol
{
    public const int VendorId = 0x1532;
    public const int GoliathusExtendedProductId = 0x0C02;
    public const int ReportSize = 90;

    public const byte DefaultTransactionId = 0x3F;
    public const byte CommandClassExtendedMatrix = 0x0F;
    public const byte CommandIdSetEffect = 0x02;
    public const byte CommandIdSetBrightness = 0x04;

    public const byte StorageNoSave = 0x00;
    public const byte LedIdZero = 0x00;
    public const byte LedIdScrollWheel = 0x01;
    public const byte LedIdLogo = 0x04;
    public const byte LedIdBacklight = 0x05;
    public const byte EffectNone = 0x00;
    public const byte EffectStatic = 0x01;

    /// <summary>
    /// Writes a static color report directly into a caller-provided span (90 bytes, or 91 bytes prefixed with Report ID 0x00).
    /// Returns the exact report length written.
    /// </summary>
    public static int WriteStaticColorReportForStream(
        Span<byte> target,
        RgbColor color,
        int maxFeatureReportLength,
        byte transactionId = DefaultTransactionId,
        byte ledId = LedIdZero)
    {
        var hasPrefix = maxFeatureReportLength >= ReportSize + 1;
        var totalLen = hasPrefix ? ReportSize + 1 : ReportSize;
        var slice = target[..totalLen];
        slice.Clear();

        var report = hasPrefix ? slice[1..] : slice;
        WriteStaticColorReport90(report, color, transactionId, ledId);
        return totalLen;
    }

    public static int WriteBrightnessReportForStream(
        Span<byte> target,
        byte brightness0To255,
        int maxFeatureReportLength,
        byte transactionId = DefaultTransactionId,
        byte ledId = LedIdZero)
    {
        var hasPrefix = maxFeatureReportLength >= ReportSize + 1;
        var totalLen = hasPrefix ? ReportSize + 1 : ReportSize;
        var slice = target[..totalLen];
        slice.Clear();

        var report = hasPrefix ? slice[1..] : slice;
        WriteBrightnessReport90(report, brightness0To255, transactionId, ledId);
        return totalLen;
    }

    private static void WriteStaticColorReport90(Span<byte> report, RgbColor color, byte transactionId, byte ledId)
    {
        report[0] = 0x00; // new command
        report[1] = transactionId;
        report[6] = CommandClassExtendedMatrix;
        report[7] = CommandIdSetEffect;

        report[8] = StorageNoSave;
        report[9] = ledId;
        if (color == RgbColor.Black)
        {
            report[5] = 0x06; // data_size for EffectNone (no RGB payload)
            report[10] = EffectNone;
            report[13] = 0x00;
        }
        else
        {
            report[5] = 0x09; // data_size
            report[10] = EffectStatic;
            report[13] = 0x01; // 1 RGB triple
            report[14] = color.R;
            report[15] = color.G;
            report[16] = color.B;
        }

        report[88] = ComputeCrc(report);
        report[89] = 0x00;
    }

    private static void WriteBrightnessReport90(Span<byte> report, byte brightness0To255, byte transactionId, byte ledId)
    {
        report[0] = 0x00;
        report[1] = transactionId;
        report[5] = 0x03;
        report[6] = CommandClassExtendedMatrix;
        report[7] = CommandIdSetBrightness;
        report[8] = StorageNoSave;
        report[9] = ledId;
        report[10] = brightness0To255;
        report[88] = ComputeCrc(report);
    }

    public static byte[] BuildStaticColorReport(RgbColor color, byte transactionId = DefaultTransactionId, byte ledId = LedIdZero)
    {
        var report = new byte[ReportSize];
        WriteStaticColorReport90(report, color, transactionId, ledId);
        return report;
    }

    public static byte[] BuildBrightnessReport(byte brightness0To255, byte transactionId = DefaultTransactionId, byte ledId = LedIdZero)
    {
        var report = new byte[ReportSize];
        WriteBrightnessReport90(report, brightness0To255, transactionId, ledId);
        return report;
    }

    public static byte ComputeCrc(ReadOnlySpan<byte> report90)
    {
        byte crc = 0;
        for (var i = 2; i <= 87 && i < report90.Length; i++)
        {
            crc ^= report90[i];
        }
        return crc;
    }

    /// <summary>
    /// Prepends Report ID 0x00 when Windows exposes a 91-byte Feature Report buffer.
    /// </summary>
    public static byte[] FormatForStream(byte[] report90, int maxFeatureReportLength)
    {
        if (maxFeatureReportLength >= ReportSize + 1)
        {
            var prefixed = new byte[ReportSize + 1];
            prefixed[0] = 0x00;
            Array.Copy(report90, 0, prefixed, 1, ReportSize);
            return prefixed;
        }
        return report90;
    }
}

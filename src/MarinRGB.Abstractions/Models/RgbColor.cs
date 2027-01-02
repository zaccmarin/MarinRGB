using System.Globalization;

namespace MarinRGB.Abstractions.Models;

/// <summary>
/// Immutable 24-bit RGB color value with hex, brightness, lerp, and HSV helpers.
/// </summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor White = new(255, 255, 255);
    public static readonly RgbColor Gold = new(0xD4, 0xA7, 0x3A);
    public static readonly RgbColor Cyan = new(0x00, 0xD4, 0xFF);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static RgbColor ParseHex(string hex)
    {
        if (TryParseHex(hex, out var color))
        {
            return color;
        }
        throw new FormatException($"Invalid RGB hex color: '{hex}'. Expected #RRGGBB or RRGGBB.");
    }

    public static bool TryParseHex(string? hex, out RgbColor color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
        {
            span = span[1..];
        }

        if (span.Length != 6)
        {
            return false;
        }

        if (byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            color = new RgbColor(r, g, b);
            return true;
        }

        return false;
    }

    public RgbColor Scale(double brightness)
    {
        var factor = double.IsFinite(brightness) ? Math.Clamp(brightness, 0.0, 1.0) : 0.0;
        return new RgbColor(
            (byte)Math.Round(R * factor),
            (byte)Math.Round(G * factor),
            (byte)Math.Round(B * factor));
    }

    public static RgbColor Lerp(RgbColor a, RgbColor b, double t)
    {
        var clamped = double.IsFinite(t) ? Math.Clamp(t, 0.0, 1.0) : 0.0;
        return new RgbColor(
            (byte)Math.Round(a.R + (b.R - a.R) * clamped),
            (byte)Math.Round(a.G + (b.G - a.G) * clamped),
            (byte)Math.Round(a.B + (b.B - a.B) * clamped));
    }

    /// <summary>
    /// Converts HSV (h in [0, 360), s in [0, 1], v in [0, 1]) to RGB.
    /// </summary>
    public static RgbColor FromHsv(double h, double s, double v)
    {
        h = double.IsFinite(h) ? ((h % 360.0) + 360.0) % 360.0 : 0.0;
        s = double.IsFinite(s) ? Math.Clamp(s, 0.0, 1.0) : 0.0;
        v = double.IsFinite(v) ? Math.Clamp(v, 0.0, 1.0) : 0.0;

        var c = v * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = v - c;

        var (rp, gp, bp) = h switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return new RgbColor(
            (byte)Math.Round((rp + m) * 255.0),
            (byte)Math.Round((gp + m) * 255.0),
            (byte)Math.Round((bp + m) * 255.0));
    }

    /// <summary>
    /// Converts RGB to HSV (h in [0, 360), s in [0, 1], v in [0, 1]).
    /// </summary>
    public (double H, double S, double V) ToHsv()
    {
        var r = R / 255.0;
        var g = G / 255.0;
        var b = B / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        double h = 0.0;
        if (delta > 1e-6)
        {
            if (Math.Abs(max - r) < 1e-6)
            {
                h = 60.0 * (((g - b) / delta) % 6.0);
            }
            else if (Math.Abs(max - g) < 1e-6)
            {
                h = 60.0 * (((b - r) / delta) + 2.0);
            }
            else
            {
                h = 60.0 * (((r - g) / delta) + 4.0);
            }

            if (h < 0.0)
            {
                h += 360.0;
            }
        }

        var s = max <= 1e-6 ? 0.0 : delta / max;
        return (h, s, max);
    }

    public override string ToString() => ToHex();
}

using System.Windows;
using System.Windows.Media;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Controls;

/// <summary>
/// Renders a refined visual preview banner for each lighting effect card
/// (Static, Breathing, Rainbow, Gradient, Temperature, Off) reflecting the user's live colours.
/// </summary>
public sealed class EffectPreviewVisual : FrameworkElement
{
    private static readonly SolidColorBrush DarkBaseBrush = FreezeBrush(Color.FromRgb(0x13, 0x15, 0x18));
    private static readonly LinearGradientBrush StaticSheenBrush = FreezeGradient(
        Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(0, 1));
    private static readonly LinearGradientBrush RainbowBrush = CreateRainbowBrush();
    private static readonly LinearGradientBrush SoftBottomBrush = FreezeGradient(
        Color.FromArgb(0x00, 0x10, 0x11, 0x13), Color.FromArgb(0x55, 0x10, 0x11, 0x13), new Point(0, 0), new Point(0, 1));
    private static readonly LinearGradientBrush GradientVignetteBrush = FreezeGradient(
        Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x38, 0x10, 0x11, 0x13), new Point(0, 0), new Point(0, 1));
    private static readonly LinearGradientBrush OffBgBrush = FreezeGradient(
        Color.FromRgb(0x1D, 0x20, 0x25), Color.FromRgb(0x12, 0x14, 0x17), new Point(0, 0), new Point(0, 1));
    private static readonly Pen DimPowerPen = CreateRoundPen(Color.FromRgb(0x46, 0x4C, 0x56), 1.8);
    private static readonly Pen FramePen = CreatePen(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF), 1.0);

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(LightingMode), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata(LightingMode.Static, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryHexProperty = DependencyProperty.Register(
        nameof(PrimaryHex), typeof(string), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata("#D4A73A", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryHexProperty = DependencyProperty.Register(
        nameof(SecondaryHex), typeof(string), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata("#4B7399", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CoolHexProperty = DependencyProperty.Register(
        nameof(CoolHex), typeof(string), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata("#529ED6", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarmHexProperty = DependencyProperty.Register(
        nameof(WarmHex), typeof(string), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata("#D4A73A", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HotHexProperty = DependencyProperty.Register(
        nameof(HotHex), typeof(string), typeof(EffectPreviewVisual),
        new FrameworkPropertyMetadata("#E25B5B", FrameworkPropertyMetadataOptions.AffectsRender));

    public LightingMode Mode
    {
        get => (LightingMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public string PrimaryHex
    {
        get => (string)GetValue(PrimaryHexProperty);
        set => SetValue(PrimaryHexProperty, value);
    }

    public string SecondaryHex
    {
        get => (string)GetValue(SecondaryHexProperty);
        set => SetValue(SecondaryHexProperty, value);
    }

    public string CoolHex
    {
        get => (string)GetValue(CoolHexProperty);
        set => SetValue(CoolHexProperty, value);
    }

    public string WarmHex
    {
        get => (string)GetValue(WarmHexProperty);
        set => SetValue(WarmHexProperty, value);
    }

    public string HotHex
    {
        get => (string)GetValue(HotHexProperty);
        set => SetValue(HotHexProperty, value);
    }

    public EffectPreviewVisual()
    {
        ClipToBounds = true;
    }

    private static Color ParseColor(string hex, Color fallback) =>
        RgbColor.TryParseHex(hex, out var parsed) ? Color.FromRgb(parsed.R, parsed.G, parsed.B) : fallback;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var rect = new Rect(0, 0, w, h);
        var clip = new RectangleGeometry(rect, 4, 4);
        clip.Freeze();
        dc.PushClip(clip);

        dc.DrawRectangle(DarkBaseBrush, null, rect);

        switch (Mode)
        {
            case LightingMode.Static:
            {
                var primary = ParseColor(PrimaryHex, Color.FromRgb(0xD4, 0xA7, 0x3A));
                var grad = FreezeGradient(
                    Color.FromArgb(0xD8, primary.R, primary.G, primary.B),
                    Color.FromArgb(0x78, primary.R, primary.G, primary.B),
                    new Point(0, 0), new Point(1, 1));
                dc.DrawRectangle(grad, null, rect);
                dc.DrawRectangle(StaticSheenBrush, null, new Rect(0, 0, w, h * 0.55));
                break;
            }
            case LightingMode.Breathing:
            {
                var primary = ParseColor(PrimaryHex, Color.FromRgb(0xD4, 0xA7, 0x3A));
                var radial = new RadialGradientBrush(
                    Color.FromArgb(0x50, primary.R, primary.G, primary.B),
                    Color.FromArgb(0x00, primary.R, primary.G, primary.B))
                {
                    Center = new Point(0.5, 0.55),
                    GradientOrigin = new Point(0.5, 0.55),
                    RadiusX = 0.65,
                    RadiusY = 0.8
                };
                radial.Freeze();
                dc.DrawRectangle(radial, null, rect);

                var wave = new StreamGeometry();
                using (var ctx = wave.Open())
                {
                    ctx.BeginFigure(new Point(0, h * 0.68), false, false);
                    ctx.BezierTo(new Point(w * 0.25, h * 0.68), new Point(w * 0.32, h * 0.24), new Point(w * 0.5, h * 0.24), true, false);
                    ctx.BezierTo(new Point(w * 0.68, h * 0.24), new Point(w * 0.75, h * 0.68), new Point(w, h * 0.68), true, false);
                }
                wave.Freeze();

                var glowPen = CreatePen(Color.FromArgb(0x45, primary.R, primary.G, primary.B), 7);
                var linePen = CreatePen(Color.FromArgb(0xF0, primary.R, primary.G, primary.B), 2.2);
                dc.DrawGeometry(null, glowPen, wave);
                dc.DrawGeometry(null, linePen, wave);
                break;
            }
            case LightingMode.Rainbow:
            {
                dc.DrawRectangle(RainbowBrush, null, rect);
                dc.DrawRectangle(SoftBottomBrush, null, rect);
                break;
            }
            case LightingMode.SmoothGradient:
            {
                var primary = ParseColor(PrimaryHex, Color.FromRgb(0xD4, 0xA7, 0x3A));
                var secondary = ParseColor(SecondaryHex, Color.FromRgb(0x4B, 0x73, 0x99));
                var blend = FreezeGradient(primary, secondary, new Point(0, 0.2), new Point(1, 0.8));
                dc.DrawRectangle(blend, null, rect);
                dc.DrawRectangle(GradientVignetteBrush, null, rect);
                break;
            }
            case LightingMode.TempReactive:
            {
                var cool = ParseColor(CoolHex, Color.FromRgb(0x52, 0x9E, 0xD6));
                var warm = ParseColor(WarmHex, Color.FromRgb(0xD4, 0xA7, 0x3A));
                var hot = ParseColor(HotHex, Color.FromRgb(0xE2, 0x5B, 0x5B));

                var thermal = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                thermal.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, cool.R, cool.G, cool.B), 0.0));
                thermal.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, warm.R, warm.G, warm.B), 0.55));
                thermal.GradientStops.Add(new GradientStop(Color.FromArgb(0x60, hot.R, hot.G, hot.B), 1.0));
                thermal.Freeze();
                dc.DrawRectangle(thermal, null, rect);

                var curve = new StreamGeometry();
                using (var ctx = curve.Open())
                {
                    ctx.BeginFigure(new Point(0, h * 0.72), false, false);
                    ctx.BezierTo(new Point(w * 0.35, h * 0.70), new Point(w * 0.62, h * 0.38), new Point(w, h * 0.22), true, false);
                }
                curve.Freeze();

                var thermalStroke = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                thermalStroke.GradientStops.Add(new GradientStop(cool, 0.0));
                thermalStroke.GradientStops.Add(new GradientStop(warm, 0.55));
                thermalStroke.GradientStops.Add(new GradientStop(hot, 1.0));
                thermalStroke.Freeze();

                var linePen = new Pen(thermalStroke, 2.4);
                linePen.Freeze();
                dc.DrawGeometry(null, linePen, curve);
                break;
            }
            case LightingMode.Off:
            {
                dc.DrawRectangle(OffBgBrush, null, rect);

                var cx = w / 2.0;
                var cy = h / 2.0;
                dc.DrawLine(DimPowerPen, new Point(cx, cy - 9), new Point(cx, cy - 2));
                var arc = new StreamGeometry();
                using (var ctx = arc.Open())
                {
                    ctx.BeginFigure(new Point(cx - 5.5, cy - 5.5), false, false);
                    ctx.ArcTo(new Point(cx + 5.5, cy - 5.5), new Size(8, 8), 0, true, SweepDirection.Counterclockwise, true, false);
                }
                arc.Freeze();
                dc.DrawGeometry(null, DimPowerPen, arc);
                break;
            }
        }

        dc.DrawRoundedRectangle(null, FramePen, new Rect(0.5, 0.5, w - 1, h - 1), 4, 4);
        dc.Pop();
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeGradient(Color c1, Color c2, Point start, Point end)
    {
        var g = new LinearGradientBrush(c1, c2, start, end);
        g.Freeze();
        return g;
    }

    private static Pen CreatePen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness);
        p.Freeze();
        return p;
    }

    private static Pen CreateRoundPen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    private static LinearGradientBrush CreateRainbowBrush()
    {
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0xE0, 0x52, 0x63), 0.0));
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0xE5, 0x94, 0x42), 0.22));
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0xD9, 0xBE, 0x48), 0.42));
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0x45, 0xBE, 0x8F), 0.62));
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0x52, 0x9E, 0xD6), 0.80));
        rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0x9A, 0x6B, 0xD6), 1.0));
        rainbow.Freeze();
        return rainbow;
    }
}

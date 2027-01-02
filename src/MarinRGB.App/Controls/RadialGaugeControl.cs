using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MarinRGB.App.Controls;

/// <summary>
/// Crisp circular radial gauge ring for cooling cards displaying temperature &amp; duty %.
/// Caches frozen pens and typography resources across 1 Hz telemetry renders.
/// </summary>
public sealed class RadialGaugeControl : FrameworkElement
{
    private bool _resourcesCached;
    private Pen _trackPen = new(Brushes.DimGray, 4.0);
    private Pen _cyanPen = new(Brushes.DeepSkyBlue, 4.2);
    private Pen _goldPen = new(Brushes.Gold, 4.2);
    private Pen _coralPen = new(Brushes.IndianRed, 4.2);
    private Brush _textPrimary = Brushes.White;
    private Brush _textMuted = Brushes.LightGray;
    private Typeface _typeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static readonly DependencyProperty DutyPercentProperty = DependencyProperty.Register(
        nameof(DutyPercent), typeof(double), typeof(RadialGaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TempCProperty = DependencyProperty.Register(
        nameof(TempC), typeof(double), typeof(RadialGaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double DutyPercent
    {
        get => (double)GetValue(DutyPercentProperty);
        set => SetValue(DutyPercentProperty, value);
    }

    public double TempC
    {
        get => (double)GetValue(TempCProperty);
        set => SetValue(TempCProperty, value);
    }

    public RadialGaugeControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => CacheResources();
    }

    private void CacheResources()
    {
        var trackBrush = TryFindResource("BorderStrongBrush") as Brush ?? Brushes.DimGray;
        var cyan = TryFindResource("CoolCyanBrush") as Brush ?? Brushes.DeepSkyBlue;
        var gold = TryFindResource("AccentBrush") as Brush ?? Brushes.Gold;
        var coral = TryFindResource("StatusFaultBrush") as Brush ?? Brushes.IndianRed;
        _textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        _textMuted = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.LightGray;

        var trackPen = new Pen(trackBrush, 4.0);
        trackPen.Freeze();
        _trackPen = trackPen;

        _cyanPen = MakeArcPen(cyan);
        _goldPen = MakeArcPen(gold);
        _coralPen = MakeArcPen(coral);

        var mono = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas");
        _typeface = new Typeface(mono, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        _resourcesCached = true;
    }

    private static Pen MakeArcPen(Brush brush)
    {
        var pen = new Pen(brush, 4.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 8) return;

        if (!_resourcesCached)
        {
            CacheResources();
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (size / 2) - 3.5;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Track ring
        dc.DrawEllipse(null, _trackPen, center, radius, radius);

        // Active arc
        var pct = double.IsFinite(DutyPercent) ? Math.Clamp(DutyPercent, 0, 100) : 0.0;
        var safeTemp = double.IsFinite(TempC) ? TempC : 0.0;
        var sweepAngle = (pct / 100.0) * 359.5;
        var arcPen = safeTemp >= 78 ? _coralPen : (safeTemp >= 60 ? _goldPen : _cyanPen);

        if (sweepAngle > 1)
        {
            var startRad = -Math.PI / 2.0;
            var endRad = startRad + (sweepAngle * Math.PI / 180.0);
            var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
            var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(startPt, false, false);
                ctx.ArcTo(endPt, new Size(radius, radius), 0, sweepAngle > 180, SweepDirection.Clockwise, true, false);
            }
            geom.Freeze();
            dc.DrawGeometry(null, arcPen, geom);
        }

        // Center labels (Temp° / Duty%) scaled to fit inside the ring without clipping (including 3-digit temps)
        var tempText = safeTemp > 0 ? $"{safeTemp:0}°" : "--°";
        var scaleFactor = tempText.Length >= 4 ? 0.20 : 0.24;
        var tempFontSize = Math.Clamp(size * scaleFactor, 8.5, 12.5);
        var dutyFontSize = Math.Clamp(size * 0.18, 7.5, 9.5);
        var ftTemp = new FormattedText(tempText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, tempFontSize, _textPrimary, dpi);
        var ftDuty = new FormattedText($"{pct:0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, dutyFontSize, _textMuted, dpi);
        var totalH = ftTemp.Height + ftDuty.Height - 2;
        var topY = center.Y - totalH / 2;
        dc.DrawText(ftTemp, new Point(center.X - ftTemp.Width / 2, topY));
        dc.DrawText(ftDuty, new Point(center.X - ftDuty.Width / 2, topY + ftTemp.Height - 2));
    }
}

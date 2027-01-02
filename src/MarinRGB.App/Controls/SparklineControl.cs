using System.Windows;
using System.Windows.Media;

namespace MarinRGB.App.Controls;

/// <summary>
/// Native vector sparkline with optional soft vertical gradient area fill.
/// Caches frozen pens and default brushes to minimize per-tick allocations.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    private bool _resourcesCached;
    private Pen _idlePen = new(Brushes.Gray, 1.0);
    private Brush _defaultStroke = Brushes.DeepSkyBlue;
    private Brush? _defaultFill;
    private Brush? _cachedStrokeSource;
    private Pen? _cachedStrokePen;

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(SparklineControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SparklineControl),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public SparklineControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => CacheResources();
    }

    private void CacheResources()
    {
        var idle = new Pen(TryFindResource("BorderBrush") as Brush ?? Brushes.Gray, 1.0);
        idle.Freeze();
        _idlePen = idle;

        _defaultStroke = TryFindResource("CoolCyanBrush") as Brush ?? Brushes.DeepSkyBlue;
        _defaultFill = TryFindResource("GpuAreaFill") as Brush;
        _resourcesCached = true;
    }

    private Pen GetStrokePen(Brush strokeBrush)
    {
        if (ReferenceEquals(_cachedStrokeSource, strokeBrush) && _cachedStrokePen is not null)
        {
            return _cachedStrokePen;
        }

        var pen = new Pen(strokeBrush, 1.6) { LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        _cachedStrokeSource = strokeBrush;
        _cachedStrokePen = pen;
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        if (!_resourcesCached)
        {
            CacheResources();
        }

        var values = Values;
        if (values is null || values.Count < 2)
        {
            dc.DrawLine(_idlePen, new Point(0, h - 1), new Point(w, h - 1));
            return;
        }

        var min = double.IsFinite(Minimum) ? Minimum : 0.0;
        var max = double.IsFinite(Maximum) ? Math.Max(min + 1.0, Maximum) : Math.Max(min + 1.0, 100.0);
        var pen = GetStrokePen(Stroke ?? _defaultStroke);

        var lineGeom = new StreamGeometry();
        var areaGeom = new StreamGeometry();

        using (var lctx = lineGeom.Open())
        using (var actx = areaGeom.Open())
        {
            var lastIdx = values.Count - 1;
            var lastFinite = min;
            for (var i = 0; i < values.Count; i++)
            {
                var sample = double.IsFinite(values[i]) ? values[i] : lastFinite;
                lastFinite = sample;
                var x = (i / (double)lastIdx) * w;
                var norm = Math.Clamp((sample - min) / (max - min), 0.0, 1.0);
                var y = h - 2 - norm * (h - 6);
                var pt = new Point(x, y);

                if (i == 0)
                {
                    lctx.BeginFigure(pt, false, false);
                    actx.BeginFigure(new Point(x, h), true, true);
                    actx.LineTo(pt, false, false);
                }
                else
                {
                    lctx.LineTo(pt, true, false);
                    actx.LineTo(pt, true, false);
                }

                if (i == lastIdx)
                {
                    actx.LineTo(new Point(x, h), false, false);
                }
            }
        }

        lineGeom.Freeze();
        areaGeom.Freeze();

        var fillBrush = Fill ?? _defaultFill;
        if (fillBrush is not null)
        {
            dc.DrawGeometry(fillBrush, null, areaGeom);
        }
        dc.DrawGeometry(null, pen, lineGeom);
    }
}

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Controls;

/// <summary>
/// Interactive fan curve editor:
/// - Drag nodes (or focus + arrow keys / Delete) to adjust (Temp C, Duty %).
/// - Double-click empty canvas to add a point; right-click a point to remove it.
/// - Displays live sensor temperature as a vertical moving line + shaded safety floor band.
/// - Caches frozen pens and resources to minimize per-frame GC churn.
/// </summary>
public sealed class FanCurveCanvas : FrameworkElement
{
    private const double PadLeft = 40;
    private const double PadRight = 14;
    private const double PadTop = 14;
    private const double PadBottom = 26;
    private const double MinTemp = 20;
    private const double MaxTemp = 100;
    private const double HitRadius = 10;

    private static readonly int[] DutyTicks = [0, 25, 50, 75, 100];
    private static readonly int[] TempTicks = [20, 35, 50, 65, 80, 95];

    private int _dragIndex = -1;
    private int _selectedIndex = -1;
    private bool _resourcesCached;
    private Brush _bgBrush = Brushes.Black;
    private Brush _mutedBrush = Brushes.Gray;
    private Brush _accentBrush = Brushes.Gold;
    private Brush _accentSubtleBrush = Brushes.DarkGoldenrod;
    private Brush _safetyBandBrush = Brushes.Transparent;
    private Brush _faultBrush = Brushes.IndianRed;
    private Pen _borderPen = new(Brushes.Gray, 1.0);
    private Pen _gridPen = new(Brushes.Gray, 0.6);
    private Pen _livePen = new(Brushes.Gold, 1.25);
    private Pen _liveDotPen = new(Brushes.Black, 1.5);
    private Pen _curvePen = new(Brushes.White, 1.8);
    private Pen _activeNodePen = new(Brushes.White, 1.6);
    private Pen _idleNodePen = new(Brushes.Gold, 1.6);
    private Typeface _typeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(ObservableCollection<CurvePoint>), typeof(FanCurveCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPointsChanged));

    public static readonly DependencyProperty LiveTempCProperty = DependencyProperty.Register(
        nameof(LiveTempC), typeof(double), typeof(FanCurveCanvas),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TargetDutyProperty = DependencyProperty.Register(
        nameof(TargetDuty), typeof(double), typeof(FanCurveCanvas),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SafetyFloorProperty = DependencyProperty.Register(
        nameof(SafetyFloor), typeof(double), typeof(FanCurveCanvas),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ObservableCollection<CurvePoint>? Points
    {
        get => (ObservableCollection<CurvePoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public double LiveTempC
    {
        get => (double)GetValue(LiveTempCProperty);
        set => SetValue(LiveTempCProperty, value);
    }

    public double TargetDuty
    {
        get => (double)GetValue(TargetDutyProperty);
        set => SetValue(TargetDutyProperty, value);
    }

    public double SafetyFloor
    {
        get => (double)GetValue(SafetyFloorProperty);
        set => SetValue(SafetyFloorProperty, value);
    }

    public event Action? CurveChanged;

    public FanCurveCanvas()
    {
        Focusable = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        CacheResources();
        if (Points is not null)
        {
            Points.CollectionChanged -= OnCollectionChanged;
            Points.CollectionChanged += OnCollectionChanged;
        }
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Points is not null)
        {
            Points.CollectionChanged -= OnCollectionChanged;
        }
    }

    private void CacheResources()
    {
        _bgBrush = Res("InsetBrush", Brushes.Black);
        var border = Res("BorderBrush", Brushes.Gray);
        _mutedBrush = Res("TextSecondaryBrush", Brushes.Gray);
        _accentBrush = Res("AccentBrush", Brushes.Gold);
        _accentSubtleBrush = Res("AccentSubtleBrush", Brushes.DarkGoldenrod);
        _safetyBandBrush = Res("CurveSafetyBandBrush", Brushes.Transparent);
        _faultBrush = Res("StatusFaultBrush", Brushes.IndianRed);
        var primary = Res("TextPrimaryBrush", Brushes.White);

        _borderPen = MakeFrozenPen(border, 1.0);
        _gridPen = MakeFrozenPen(border, 0.6);
        _liveDotPen = MakeFrozenPen(_bgBrush, 1.5);
        _curvePen = MakeFrozenPen(primary, 1.8);
        _activeNodePen = MakeFrozenPen(primary, 1.6);
        _idleNodePen = MakeFrozenPen(_accentBrush, 1.6);

        var dash = new DashStyle([3, 3], 0);
        dash.Freeze();
        var livePen = new Pen(_accentBrush, 1.25) { DashStyle = dash };
        livePen.Freeze();
        _livePen = livePen;

        var mono = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas");
        _typeface = new Typeface(mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _resourcesCached = true;
    }

    private static Pen MakeFrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (FanCurveCanvas)d;
        if (e.OldValue is ObservableCollection<CurvePoint> oldCol)
        {
            oldCol.CollectionChanged -= canvas.OnCollectionChanged;
        }
        if (e.NewValue is ObservableCollection<CurvePoint> newCol)
        {
            newCol.CollectionChanged += canvas.OnCollectionChanged;
        }
        canvas.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private Rect PlotRect => new(
        PadLeft,
        PadTop,
        Math.Max(10, ActualWidth - PadLeft - PadRight),
        Math.Max(10, ActualHeight - PadTop - PadBottom));

    private Point ToScreen(double tempC, double dutyPercent)
    {
        var r = PlotRect;
        var nx = Math.Clamp((tempC - MinTemp) / (MaxTemp - MinTemp), 0, 1);
        var ny = Math.Clamp(dutyPercent / 100.0, 0, 1);
        return new Point(r.Left + nx * r.Width, r.Bottom - ny * r.Height);
    }

    private (double TempC, double Duty) FromScreen(Point pt)
    {
        var r = PlotRect;
        var nx = Math.Clamp((pt.X - r.Left) / r.Width, 0, 1);
        var ny = Math.Clamp((r.Bottom - pt.Y) / r.Height, 0, 1);
        return (Math.Round(MinTemp + nx * (MaxTemp - MinTemp)), Math.Round(ny * 100.0));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_resourcesCached)
        {
            CacheResources();
        }

        var r = PlotRect;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.DrawRectangle(_bgBrush, _borderPen, r);

        // Safety floor band
        var floor = Math.Clamp(SafetyFloor, 0, 100);
        if (floor > 0)
        {
            var topY = ToScreen(MinTemp, floor).Y;
            dc.DrawRectangle(_safetyBandBrush, null, new Rect(r.Left + 1, topY, Math.Max(0, r.Width - 2), Math.Max(0, r.Bottom - topY)));
            var ftFloor = new FormattedText($"Safety Floor {floor:0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10, _faultBrush, dpi);
            dc.DrawText(ftFloor, new Point(r.Left + 6, Math.Max(r.Top + 2, topY - 14)));
        }

        // Horizontal grid lines (duty %)
        foreach (var pct in DutyTicks)
        {
            var y = ToScreen(MinTemp, pct).Y;
            dc.DrawLine(pct is 0 or 100 ? _borderPen : _gridPen, new Point(r.Left, y), new Point(r.Right, y));
            var ft = new FormattedText($"{pct}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10.5, _mutedBrush, dpi);
            dc.DrawText(ft, new Point(4, y - ft.Height / 2));
        }

        // Vertical grid lines (temp C)
        foreach (var temp in TempTicks)
        {
            var x = ToScreen(temp, 0).X;
            dc.DrawLine(_gridPen, new Point(x, r.Top), new Point(x, r.Bottom));
            var ft = new FormattedText($"{temp}°C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10.5, _mutedBrush, dpi);
            dc.DrawText(ft, new Point(x - ft.Width / 2, r.Bottom + 5));
        }

        // Live sensor vertical marker line
        if (LiveTempC > 0)
        {
            var lx = ToScreen(LiveTempC, 0).X;
            dc.DrawLine(_livePen, new Point(lx, r.Top), new Point(lx, r.Bottom));
            var livePt = ToScreen(LiveTempC, TargetDuty);
            dc.DrawEllipse(_accentBrush, _liveDotPen, livePt, 4, 4);
            var tag = new FormattedText($"{LiveTempC:0.0}°C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10, _accentBrush, dpi);
            dc.DrawText(tag, new Point(Math.Clamp(lx + 4, r.Left + 2, r.Right - tag.Width - 2), r.Top + 3));
        }

        // Curve polyline & nodes
        var pts = Points;
        if (pts is null || pts.Count == 0) return;

        var isSorted = true;
        for (var i = 1; i < pts.Count; i++)
        {
            if (pts[i].TempC < pts[i - 1].TempC)
            {
                isSorted = false;
                break;
            }
        }
        IReadOnlyList<CurvePoint> sorted = isSorted ? pts : pts.OrderBy(p => p.TempC).ToList();

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            var p0 = ToScreen(MinTemp, sorted[0].DutyPercent);
            ctx.BeginFigure(p0, false, false);
            for (var i = 0; i < sorted.Count; i++)
            {
                ctx.LineTo(ToScreen(sorted[i].TempC, sorted[i].DutyPercent), true, false);
            }
            ctx.LineTo(ToScreen(MaxTemp, sorted[sorted.Count - 1].DutyPercent), true, false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, _curvePen, geom);

        for (var i = 0; i < pts.Count; i++)
        {
            var sp = ToScreen(pts[i].TempC, pts[i].DutyPercent);
            var isActive = i == _selectedIndex || i == _dragIndex;
            var fill = isActive ? _accentBrush : _accentSubtleBrush;
            var stroke = isActive ? _activeNodePen : _idleNodePen;
            var radius = isActive ? 6 : 5;
            dc.DrawEllipse(fill, stroke, sp, radius, radius);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var pts = Points;
        if (pts is null || pts.Count == 0) return;

        if (_selectedIndex < 0 || _selectedIndex >= pts.Count)
        {
            _selectedIndex = 0;
        }

        var pt = pts[_selectedIndex];
        switch (e.Key)
        {
            case Key.OemOpenBrackets:
                _selectedIndex = (_selectedIndex - 1 + pts.Count) % pts.Count;
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                _selectedIndex = (_selectedIndex + 1) % pts.Count;
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Left:
                pts[_selectedIndex] = new CurvePoint(Math.Clamp(pt.TempC - 1, MinTemp, MaxTemp), pt.DutyPercent);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Right:
                pts[_selectedIndex] = new CurvePoint(Math.Clamp(pt.TempC + 1, MinTemp, MaxTemp), pt.DutyPercent);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Up:
                pts[_selectedIndex] = new CurvePoint(pt.TempC, Math.Clamp(pt.DutyPercent + 2, SafetyFloor, 100));
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Down:
                pts[_selectedIndex] = new CurvePoint(pt.TempC, Math.Clamp(pt.DutyPercent - 2, SafetyFloor, 100));
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Delete when pts.Count > 2:
                pts.RemoveAt(_selectedIndex);
                _selectedIndex = Math.Min(_selectedIndex, pts.Count - 1);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (Points is null) return;

        var pos = e.GetPosition(this);
        var hit = FindHitNode(pos);

        if (e.ClickCount == 2 && hit == -1 && PlotRect.Contains(pos))
        {
            var (t, d) = FromScreen(pos);
            d = Math.Max(d, SafetyFloor);
            Points.Add(new CurvePoint(t, d));
            _selectedIndex = Points.Count - 1;
            CurveChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (hit >= 0)
        {
            _dragIndex = hit;
            _selectedIndex = hit;
            CaptureMouse();
            InvalidateVisual();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragIndex < 0 || Points is null || _dragIndex >= Points.Count) return;

        var (t, d) = FromScreen(e.GetPosition(this));
        d = Math.Max(d, SafetyFloor);
        Points[_dragIndex] = new CurvePoint(t, d);
        CurveChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            ReleaseMouseCapture();
            InvalidateVisual();
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (Points is null || Points.Count <= 2) return;

        var hit = FindHitNode(e.GetPosition(this));
        if (hit >= 0)
        {
            Points.RemoveAt(hit);
            _selectedIndex = -1;
            CurveChanged?.Invoke();
            InvalidateVisual();
        }
    }

    private int FindHitNode(Point pos)
    {
        if (Points is null) return -1;
        for (var i = 0; i < Points.Count; i++)
        {
            var sp = ToScreen(Points[i].TempC, Points[i].DutyPercent);
            if ((sp - pos).Length <= HitRadius) return i;
        }
        return -1;
    }

    private Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
}

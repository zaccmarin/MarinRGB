using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Controls;

/// <summary>
/// Interactive fan curve editor:
/// - Drag nodes (or focus + PageUp/PageDown/[ / ] + arrow keys + Insert/Delete) to adjust (Temp C, Duty %).
/// - Double-click empty canvas to add a point; right-click a point to remove it.
/// - Displays live sensor temperature as a vertical moving line, shaded safety floor band, and floating coordinate badge.
/// - Caches frozen pens, resources, and static axis labels per DPI to minimize per-frame GC churn.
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
    private double _cachedLabelDpi = -1;
    private FormattedText[]? _dutyLabels;
    private FormattedText[]? _tempLabels;

    private Brush _bgBrush = Brushes.Black;
    private Brush _elevatedBrush = Brushes.Black;
    private Brush _primaryBrush = Brushes.White;
    private Brush _mutedBrush = Brushes.Gray;
    private Brush _accentBrush = Brushes.Gold;
    private Brush _accentSubtleBrush = Brushes.DarkGoldenrod;
    private Brush _safetyBandBrush = Brushes.Transparent;
    private Brush _faultBrush = Brushes.IndianRed;
    private Pen _borderPen = new(Brushes.Gray, 1.0);
    private Pen _focusPen = new(Brushes.Gold, 1.8);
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
        FocusVisualStyle = null;
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FanCurveCanvasAutomationPeer(this);

    internal string GetAccessibilitySummary()
    {
        var pts = Points;
        if (pts is null || pts.Count == 0) return "Fan curve graph (no points)";
        if (_selectedIndex >= 0 && _selectedIndex < pts.Count)
        {
            var pt = pts[_selectedIndex];
            return $"Fan curve point {_selectedIndex + 1} of {pts.Count}: {pt.TempC:0}°C at {pt.DutyPercent:0}%";
        }
        return $"Fan curve graph ({pts.Count} points)";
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

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_selectedIndex < 0 && Points is { Count: > 0 })
        {
            _selectedIndex = 0;
        }
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            InvalidateVisual();
        }
    }

    private void CacheResources()
    {
        _bgBrush = Res("InsetBrush", Brushes.Black);
        _elevatedBrush = Res("ElevatedBrush", Brushes.Black);
        _primaryBrush = Res("TextPrimaryBrush", Brushes.White);
        var border = Res("BorderStrongBrush", Brushes.Gray);
        var subtleBorder = Res("BorderBrush", Brushes.Gray);
        _mutedBrush = Res("TextSecondaryBrush", Brushes.Gray);
        _accentBrush = Res("AccentBrush", Brushes.Gold);
        var accentHover = Res("AccentHoverBrush", Brushes.Gold);
        _accentSubtleBrush = Res("AccentSubtleBrush", Brushes.DarkGoldenrod);
        _safetyBandBrush = Res("CurveSafetyBandBrush", Brushes.Transparent);
        _faultBrush = Res("StatusFaultBrush", Brushes.IndianRed);

        _borderPen = MakeFrozenPen(border, 1.0);
        _focusPen = MakeFrozenPen(accentHover, 1.8);
        _gridPen = MakeFrozenPen(subtleBorder, 0.7);
        _liveDotPen = MakeFrozenPen(_bgBrush, 1.5);
        _curvePen = MakeFrozenPen(_primaryBrush, 1.8);
        _activeNodePen = MakeFrozenPen(_primaryBrush, 1.6);
        _idleNodePen = MakeFrozenPen(_accentBrush, 1.6);

        var dash = new DashStyle([3, 3], 0);
        dash.Freeze();
        var livePen = new Pen(_accentBrush, 1.25) { DashStyle = dash };
        livePen.Freeze();
        _livePen = livePen;

        var mono = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas");
        _typeface = new Typeface(mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _cachedLabelDpi = -1;
        _resourcesCached = true;
    }

    private void EnsureAxisLabels(double dpi)
    {
        if (Math.Abs(_cachedLabelDpi - dpi) < 0.01 && _dutyLabels is not null && _tempLabels is not null)
        {
            return;
        }

        _dutyLabels = new FormattedText[DutyTicks.Length];
        for (var i = 0; i < DutyTicks.Length; i++)
        {
            _dutyLabels[i] = new FormattedText($"{DutyTicks[i]}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10.5, _mutedBrush, dpi);
        }

        _tempLabels = new FormattedText[TempTicks.Length];
        for (var i = 0; i < TempTicks.Length; i++)
        {
            _tempLabels[i] = new FormattedText($"{TempTicks[i]}°C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10.5, _mutedBrush, dpi);
        }

        _cachedLabelDpi = dpi;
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
        canvas._dragIndex = -1;
        canvas._selectedIndex = -1;
        canvas.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private Rect PlotRect => new(
        PadLeft,
        PadTop,
        Math.Max(10, ActualWidth - PadLeft - PadRight),
        Math.Max(10, ActualHeight - PadTop - PadBottom));

    private double SafeFloor => double.IsFinite(SafetyFloor) ? Math.Clamp(SafetyFloor, 0, 100) : 20.0;

    private Point ToScreen(double tempC, double dutyPercent)
    {
        var r = PlotRect;
        var safeT = double.IsFinite(tempC) ? tempC : MinTemp;
        var safeD = double.IsFinite(dutyPercent) ? dutyPercent : 0.0;
        var nx = Math.Clamp((safeT - MinTemp) / (MaxTemp - MinTemp), 0, 1);
        var ny = Math.Clamp(safeD / 100.0, 0, 1);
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
        if (ActualWidth <= PadLeft + PadRight + 10 || ActualHeight <= PadTop + PadBottom + 10)
        {
            return;
        }

        if (!_resourcesCached)
        {
            CacheResources();
        }

        var r = PlotRect;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        EnsureAxisLabels(dpi);

        dc.DrawRectangle(_bgBrush, IsKeyboardFocused ? _focusPen : _borderPen, r);

        // Safety floor band
        var floor = SafeFloor;
        if (floor > 0)
        {
            var topY = ToScreen(MinTemp, floor).Y;
            dc.DrawRectangle(_safetyBandBrush, null, new Rect(r.Left + 1, topY, Math.Max(0, r.Width - 2), Math.Max(0, r.Bottom - topY)));
            var ftFloor = new FormattedText($"Safety Floor {floor:0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10, _faultBrush, dpi);
            dc.DrawText(ftFloor, new Point(r.Left + 6, Math.Max(r.Top + 2, topY - 14)));
        }

        // Horizontal grid lines (duty %)
        for (var i = 0; i < DutyTicks.Length; i++)
        {
            var pct = DutyTicks[i];
            var y = ToScreen(MinTemp, pct).Y;
            dc.DrawLine(pct is 0 or 100 ? _borderPen : _gridPen, new Point(r.Left, y), new Point(r.Right, y));
            var ft = _dutyLabels![i];
            dc.DrawText(ft, new Point(4, y - ft.Height / 2));
        }

        // Vertical grid lines (temp C)
        for (var i = 0; i < TempTicks.Length; i++)
        {
            var temp = TempTicks[i];
            var x = ToScreen(temp, 0).X;
            dc.DrawLine(_gridPen, new Point(x, r.Top), new Point(x, r.Bottom));
            var ft = _tempLabels![i];
            dc.DrawText(ft, new Point(x - ft.Width / 2, r.Bottom + 5));
        }

        // Live sensor vertical marker line
        if (double.IsFinite(LiveTempC) && LiveTempC > 0)
        {
            var safeDuty = double.IsFinite(TargetDuty) ? Math.Clamp(TargetDuty, 0, 100) : 0;
            var lx = ToScreen(LiveTempC, 0).X;
            dc.DrawLine(_livePen, new Point(lx, r.Top), new Point(lx, r.Bottom));
            var livePt = ToScreen(LiveTempC, safeDuty);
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

        // Floating coordinate badge for the active / dragged node
        var activeIdx = _dragIndex >= 0 ? _dragIndex : _selectedIndex;
        if (activeIdx >= 0 && activeIdx < pts.Count && (_dragIndex >= 0 || IsKeyboardFocused))
        {
            var activePt = pts[activeIdx];
            var sp = ToScreen(activePt.TempC, activePt.DutyPercent);
            var badgeFt = new FormattedText($"{activePt.TempC:0}°C · {activePt.DutyPercent:0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10.5, _primaryBrush, dpi);
            var bw = badgeFt.Width + 10;
            var bh = badgeFt.Height + 6;
            var bx = Math.Clamp(sp.X - bw / 2, r.Left + 3, r.Right - bw - 3);
            var by = sp.Y - bh - 10;
            if (by < r.Top + 3) by = sp.Y + 10;
            dc.DrawRoundedRectangle(_elevatedBrush, _idleNodePen, new Rect(bx, by, bw, bh), 4, 4);
            dc.DrawText(badgeFt, new Point(bx + 5, by + 3));
        }
    }

    private void SortPointsTrackingIndex(ref int trackedIndex)
    {
        var pts = Points;
        if (pts is null || pts.Count <= 1 || trackedIndex < 0 || trackedIndex >= pts.Count) return;

        // Maintain ascending temperature order via adjacent swaps while keeping trackedIndex pointed at the moved node.
        while (trackedIndex > 0 && pts[trackedIndex].TempC < pts[trackedIndex - 1].TempC)
        {
            (pts[trackedIndex - 1], pts[trackedIndex]) = (pts[trackedIndex], pts[trackedIndex - 1]);
            trackedIndex--;
        }
        while (trackedIndex < pts.Count - 1 && pts[trackedIndex].TempC > pts[trackedIndex + 1].TempC)
        {
            (pts[trackedIndex + 1], pts[trackedIndex]) = (pts[trackedIndex], pts[trackedIndex + 1]);
            trackedIndex++;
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
        var floor = SafeFloor;
        switch (e.Key)
        {
            case Key.OemOpenBrackets:
            case Key.PageUp:
                _selectedIndex = (_selectedIndex - 1 + pts.Count) % pts.Count;
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
            case Key.PageDown:
                _selectedIndex = (_selectedIndex + 1) % pts.Count;
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Left:
                pts[_selectedIndex] = new CurvePoint(Math.Clamp(pt.TempC - 1, MinTemp, MaxTemp), pt.DutyPercent);
                SortPointsTrackingIndex(ref _selectedIndex);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Right:
                pts[_selectedIndex] = new CurvePoint(Math.Clamp(pt.TempC + 1, MinTemp, MaxTemp), pt.DutyPercent);
                SortPointsTrackingIndex(ref _selectedIndex);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Up:
                pts[_selectedIndex] = new CurvePoint(pt.TempC, Math.Clamp(pt.DutyPercent + 2, floor, 100));
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Down:
                pts[_selectedIndex] = new CurvePoint(pt.TempC, Math.Clamp(pt.DutyPercent - 2, floor, 100));
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Insert:
            case Key.Add:
            case Key.OemPlus:
            {
                var nextIdx = Math.Min(_selectedIndex + 1, pts.Count - 1);
                var pA = pts[_selectedIndex];
                var pB = pts[nextIdx];
                var newTemp = nextIdx != _selectedIndex
                    ? Math.Round((pA.TempC + pB.TempC) / 2.0)
                    : Math.Clamp(pA.TempC + 5, MinTemp, MaxTemp);
                var newDuty = Math.Clamp(Math.Round((pA.DutyPercent + pB.DutyPercent) / 2.0), floor, 100);
                pts.Add(new CurvePoint(newTemp, newDuty));
                _selectedIndex = pts.Count - 1;
                SortPointsTrackingIndex(ref _selectedIndex);
                CurveChanged?.Invoke();
                InvalidateVisual();
                e.Handled = true;
                break;
            }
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
            d = Math.Max(d, SafeFloor);
            Points.Add(new CurvePoint(t, d));
            _selectedIndex = Points.Count - 1;
            SortPointsTrackingIndex(ref _selectedIndex);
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
        d = Math.Max(d, SafeFloor);
        Points[_dragIndex] = new CurvePoint(t, d);
        SortPointsTrackingIndex(ref _dragIndex);
        _selectedIndex = _dragIndex;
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

    private sealed class FanCurveCanvasAutomationPeer(FanCurveCanvas owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(FanCurveCanvas);
        protected override string GetHelpTextCore() => owner.GetAccessibilitySummary();
    }
}

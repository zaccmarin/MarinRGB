using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Controls;

/// <summary>
/// GPU-accelerated flat HSV color square + hue bar control emitting true RGB hex strings.
/// Zero bitmap allocations on hue drag and supports keyboard arrow-key navigation.
/// </summary>
public sealed class FlatColorPicker : UserControl
{
    private static readonly LinearGradientBrush SaturationOverlayBrush = CreateSaturationOverlay();
    private static readonly LinearGradientBrush ValueOverlayBrush = CreateValueOverlay();
    private static readonly LinearGradientBrush HueSpectrumBrush = CreateHueSpectrum();
    private static readonly SolidColorBrush DarkMarkerStroke = CreateFrozenBrush(Color.FromArgb(0xCC, 0x00, 0x00, 0x00));

    private readonly Grid _svSurface;
    private readonly Border _svBorder;
    private readonly Border _hueBorder;
    private readonly SolidColorBrush _hueBaseBrush = new(Color.FromRgb(0xFF, 0xB8, 0x00));
    private readonly Border _hueSurface;
    private readonly Border _svMarker;
    private readonly Border _hueMarker;
    private bool _draggingSv;
    private bool _draggingHue;
    private bool _updatingFromHex;
    private double _hue = 42.0;
    private double _sat = 0.72;
    private double _val = 0.83;

    public static readonly DependencyProperty ColorHexProperty = DependencyProperty.Register(
        nameof(ColorHex), typeof(string), typeof(FlatColorPicker),
        new FrameworkPropertyMetadata("#D4A73A", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnColorHexChanged));

    public string ColorHex
    {
        get => (string)GetValue(ColorHexProperty);
        set => SetValue(ColorHexProperty, value);
    }

    public FlatColorPicker()
    {
        Focusable = true;
        FocusVisualStyle = null;

        var grid = new Grid { MinHeight = 110 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

        // High-contrast double-ring marker (dark outer border + white inner border) visible over both bright and dark colors.
        _svMarker = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            BorderBrush = DarkMarkerStroke,
            BorderThickness = new Thickness(1.5),
            IsHitTestVisible = false,
            Child = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.6)
            }
        };
        var svOverlay = new Canvas { IsHitTestVisible = false };
        svOverlay.Children.Add(_svMarker);

        // GPU-composited exact HSV saturation/value surface: Base Hue -> White-to-Transparent X -> Transparent-to-Black Y.
        _svSurface = new Grid { Cursor = Cursors.Cross, ClipToBounds = true, Background = _hueBaseBrush };
        _svSurface.Children.Add(new Rectangle { Fill = SaturationOverlayBrush, IsHitTestVisible = false });
        _svSurface.Children.Add(new Rectangle { Fill = ValueOverlayBrush, IsHitTestVisible = false });
        _svSurface.Children.Add(svOverlay);

        _svBorder = new Border
        {
            BorderBrush = TryFindResource("InputBorderBrush") as Brush ?? TryFindResource("BorderStrongBrush") as Brush ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = _svSurface
        };

        _svSurface.MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            _draggingSv = true;
            _svSurface.CaptureMouse();
            UpdateSv(e.GetPosition(_svSurface));
        };
        _svSurface.MouseMove += (_, e) => { if (_draggingSv) UpdateSv(e.GetPosition(_svSurface)); };
        _svSurface.MouseLeftButtonUp += (_, _) => { _draggingSv = false; _svSurface.ReleaseMouseCapture(); };
        _svSurface.LostMouseCapture += (_, _) => _draggingSv = false;

        _hueMarker = new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            Background = Brushes.White,
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0.8),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };
        _hueSurface = new Border { Background = HueSpectrumBrush, Cursor = Cursors.SizeNS, CornerRadius = new CornerRadius(3) };
        var hueGrid = new Grid();
        hueGrid.Children.Add(_hueSurface);
        hueGrid.Children.Add(_hueMarker);

        _hueBorder = new Border
        {
            BorderBrush = TryFindResource("InputBorderBrush") as Brush ?? TryFindResource("BorderStrongBrush") as Brush ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = hueGrid
        };
        Grid.SetColumn(_hueBorder, 2);

        _hueSurface.MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            _draggingHue = true;
            _hueSurface.CaptureMouse();
            UpdateHue(e.GetPosition(_hueSurface));
        };
        _hueSurface.MouseMove += (_, e) => { if (_draggingHue) UpdateHue(e.GetPosition(_hueSurface)); };
        _hueSurface.MouseLeftButtonUp += (_, _) => { _draggingHue = false; _hueSurface.ReleaseMouseCapture(); };
        _hueSurface.LostMouseCapture += (_, _) => _draggingHue = false;

        grid.Children.Add(_svBorder);
        grid.Children.Add(_hueBorder);
        Content = grid;

        UpdateHueBrush();
        Loaded += (_, _) => UpdateMarkers();
        SizeChanged += (_, _) => UpdateMarkers();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FlatColorPickerAutomationPeer(this);

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        var focusBrush = TryFindResource("AccentHoverBrush") as Brush ?? Brushes.Gold;
        _svBorder.BorderBrush = focusBrush;
        _svBorder.BorderThickness = new Thickness(1.5);
        _hueBorder.BorderBrush = focusBrush;
        _hueBorder.BorderThickness = new Thickness(1.5);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        var idleBrush = TryFindResource("InputBorderBrush") as Brush ?? TryFindResource("BorderStrongBrush") as Brush ?? Brushes.Gray;
        _svBorder.BorderBrush = idleBrush;
        _svBorder.BorderThickness = new Thickness(1);
        _hueBorder.BorderBrush = idleBrush;
        _hueBorder.BorderThickness = new Thickness(1);
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private sealed class FlatColorPickerAutomationPeer(FlatColorPicker owner) : UserControlAutomationPeer(owner)
    {
        protected override string GetHelpTextCore() => $"Selected color {owner.ColorHex}. Use arrow keys for shade and Shift+Up/Down for hue.";
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        const double svStep = 0.02;
        const double hueStep = 5.0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        switch (e.Key)
        {
            case Key.Left:
                _sat = Math.Clamp(_sat - svStep, 0, 1);
                EmitAndRefresh();
                e.Handled = true;
                break;
            case Key.Right:
                _sat = Math.Clamp(_sat + svStep, 0, 1);
                EmitAndRefresh();
                e.Handled = true;
                break;
            case Key.Up when shift:
                _hue = (_hue - hueStep + 360.0) % 360.0;
                UpdateHueBrush();
                EmitAndRefresh();
                e.Handled = true;
                break;
            case Key.Down when shift:
                _hue = (_hue + hueStep) % 360.0;
                UpdateHueBrush();
                EmitAndRefresh();
                e.Handled = true;
                break;
            case Key.Up:
                _val = Math.Clamp(_val + svStep, 0, 1);
                EmitAndRefresh();
                e.Handled = true;
                break;
            case Key.Down:
                _val = Math.Clamp(_val - svStep, 0, 1);
                EmitAndRefresh();
                e.Handled = true;
                break;
        }
    }

    private void EmitAndRefresh()
    {
        EmitHex();
        UpdateMarkers();
    }

    private static void OnColorHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (FlatColorPicker)d;
        if (picker._updatingFromHex) return;
        if (e.NewValue is string hex && RgbColor.TryParseHex(hex, out var c))
        {
            var (h, s, v) = c.ToHsv();
            if (s > 0.01) picker._hue = h;
            picker._sat = s;
            picker._val = v;
            picker.UpdateHueBrush();
            picker.UpdateMarkers();
        }
    }

    private void UpdateSv(Point p)
    {
        if (_svSurface.ActualWidth <= 0 || _svSurface.ActualHeight <= 0) return;
        _sat = Math.Clamp(p.X / _svSurface.ActualWidth, 0, 1);
        _val = Math.Clamp(1.0 - (p.Y / _svSurface.ActualHeight), 0, 1);
        EmitHex();
        UpdateMarkers();
    }

    private void UpdateHue(Point p)
    {
        if (_hueSurface.ActualHeight <= 0) return;
        _hue = Math.Clamp((p.Y / _hueSurface.ActualHeight) * 360.0, 0, 359.9);
        UpdateHueBrush();
        EmitHex();
        UpdateMarkers();
    }

    private void EmitHex()
    {
        _updatingFromHex = true;
        ColorHex = RgbColor.FromHsv(_hue, _sat, _val).ToHex();
        _updatingFromHex = false;
    }

    private void UpdateHueBrush()
    {
        var pure = RgbColor.FromHsv(_hue, 1.0, 1.0);
        _hueBaseBrush.Color = Color.FromRgb(pure.R, pure.G, pure.B);
    }

    private void UpdateMarkers()
    {
        if (_svSurface.ActualWidth > 0 && _svSurface.ActualHeight > 0)
        {
            Canvas.SetLeft(_svMarker, _sat * _svSurface.ActualWidth - 7);
            Canvas.SetTop(_svMarker, (1.0 - _val) * _svSurface.ActualHeight - 7);
        }
        if (_hueSurface.ActualHeight > 0)
        {
            _hueMarker.Margin = new Thickness(0, Math.Clamp((_hue / 360.0) * _hueSurface.ActualHeight - 2.5, 0, Math.Max(0, _hueSurface.ActualHeight - 5)), 0, 0);
        }
    }

    private static LinearGradientBrush CreateSaturationOverlay()
    {
        var brush = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0), new Point(1, 0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateValueOverlay()
    {
        var brush = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateHueSpectrum()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 0.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 1.0));
        brush.Freeze();
        return brush;
    }
}

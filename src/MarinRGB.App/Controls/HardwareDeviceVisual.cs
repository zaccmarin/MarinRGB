using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Controls;

/// <summary>
/// Renders bespoke, crisp multi-layer industrial hardware illustrations (motherboard, RGB fan/controller,
/// triple-fan GPU, condenser microphone, mechanical keyboard, ergonomic mouse, desk mat)
/// illuminated in real time by the device's live RGB output color.
/// </summary>
public sealed class HardwareDeviceVisual : FrameworkElement
{
    private static readonly SolidColorBrush BodyDark = FreezeBrush(Color.FromRgb(0x16, 0x18, 0x1C));
    private static readonly SolidColorBrush BodyMid = FreezeBrush(Color.FromRgb(0x22, 0x25, 0x2B));
    private static readonly SolidColorBrush BodyLight = FreezeBrush(Color.FromRgb(0x2E, 0x33, 0x3B));
    private static readonly SolidColorBrush MetalTrim = FreezeBrush(Color.FromRgb(0x45, 0x4C, 0x57));
    private static readonly SolidColorBrush SlotDark = FreezeBrush(Color.FromRgb(0x0E, 0x10, 0x13));
    private static readonly Pen OutlinePen = FreezePen(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF), 1.1);
    private static readonly Pen SubtlePen = FreezePen(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF), 0.9);
    private static readonly Pen DarkPen = FreezePen(Color.FromRgb(0x0D, 0x0E, 0x11), 1.0);
    private static readonly Pen MicYokePen = CreateRoundPen(MetalTrim, 2.5);
    private static readonly Pen MicGrillePen = FreezePen(Color.FromArgb(0xAA, 0x12, 0x14, 0x18), 1.6);

    private static readonly Point[] FanScrewPoints = [new(41, 19), new(99, 19), new(41, 77), new(99, 77)];
    private static readonly double[] GpuFanCentersX = [40.0, 72.0, 104.0];
    private static readonly StreamGeometry FanBladeGeometry = CreateFanBladeGeometry();
    private static readonly RotateTransform[] FanBladeTransforms = CreateFanBladeTransforms();
    private static readonly RotateTransform[][] GpuBladeTransforms = CreateGpuBladeTransforms();
    private static readonly StreamGeometry MicYokeGeometry = CreateMicYokeGeometry();
    private static readonly StreamGeometry MousePalmArcGeometry = CreateMousePalmArcGeometry();
    private static readonly StreamGeometry DeskMatGeometry = CreateDeskMatGeometry();

    private VisualKind _cachedKind = VisualKind.Generic;

    public static readonly DependencyProperty DeviceIdProperty = DependencyProperty.Register(
        nameof(DeviceId), typeof(string), typeof(HardwareDeviceVisual),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender, OnIdentityChanged));

    public static readonly DependencyProperty DeviceNameProperty = DependencyProperty.Register(
        nameof(DeviceName), typeof(string), typeof(HardwareDeviceVisual),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender, OnIdentityChanged));

    public static readonly DependencyProperty GlowHexProperty = DependencyProperty.Register(
        nameof(GlowHex), typeof(string), typeof(HardwareDeviceVisual),
        new FrameworkPropertyMetadata("#D4A73A", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPoweredOnProperty = DependencyProperty.Register(
        nameof(IsPoweredOn), typeof(bool), typeof(HardwareDeviceVisual),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public string DeviceId
    {
        get => (string)GetValue(DeviceIdProperty);
        set => SetValue(DeviceIdProperty, value);
    }

    public string DeviceName
    {
        get => (string)GetValue(DeviceNameProperty);
        set => SetValue(DeviceNameProperty, value);
    }

    public string GlowHex
    {
        get => (string)GetValue(GlowHexProperty);
        set => SetValue(GlowHexProperty, value);
    }

    public bool IsPoweredOn
    {
        get => (bool)GetValue(IsPoweredOnProperty);
        set => SetValue(IsPoweredOnProperty, value);
    }

    public HardwareDeviceVisual()
    {
        ClipToBounds = true;
    }

    private enum VisualKind
    {
        Motherboard,
        FanController,
        Gpu,
        Microphone,
        Keyboard,
        Mouse,
        DeskMat,
        Generic
    }

    private static void OnIdentityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var visual = (HardwareDeviceVisual)d;
        visual._cachedKind = ResolveKind(visual.DeviceId, visual.DeviceName);
    }

    private static bool HasWord(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![a-z0-9]){Regex.Escape(word)}(?![a-z0-9])", RegexOptions.CultureInvariant);

    private static VisualKind ResolveKind(string? deviceId, string? deviceName)
    {
        var key = $"{deviceId} {deviceName}".ToLowerInvariant();
        if (key.Contains("asus") || key.Contains("gigabyte") || key.Contains("asrock") ||
            key.Contains("aura") || key.Contains("fusion") || key.Contains("polychrome") ||
            key.Contains("motherboard") || key.Contains("strix") || key.Contains("b550") || key.Contains("x570") || key.Contains("z790"))
            return VisualKind.Motherboard;

        if (key.Contains("quadcast") || key.Contains("duocast") || key.Contains("hyperx-mic") ||
            HasWord(key, "mic") || key.Contains("microphone"))
            return VisualKind.Microphone;

        if (key.Contains("radeon") || key.Contains("geforce") || HasWord(key, "gpu") ||
            HasWord(key, "rx") || key.Contains("rx6") || key.Contains("rx7") || key.Contains("rx9") || HasWord(key, "rtx"))
            return VisualKind.Gpu;

        if (key.Contains("mouse") || key.Contains("g502") || key.Contains("gpro") || key.Contains("g pro") ||
            key.Contains("deathadder") || key.Contains("viper") || key.Contains("basilisk") ||
            key.Contains("cobra") || key.Contains("mamba") || key.Contains("naga") || key.Contains("pulsefire"))
            return VisualKind.Mouse;

        if (key.Contains("keyboard") || key.Contains("hyperx-kb") || HasWord(key, "tkl") ||
            key.Contains("g915") || key.Contains("g512") || key.Contains("g515") ||
            key.Contains("blackwidow") || key.Contains("huntsman") || key.Contains("ornata") ||
            key.Contains("cynosa") || key.Contains("deathstalker") || key.Contains("alloy") || key.Contains("tartarus"))
            return VisualKind.Keyboard;

        if (key.Contains("goliathus") || key.Contains("firefly") || key.Contains("strider") ||
            key.Contains("powerplay") || HasWord(key, "mat") || HasWord(key, "mousepad") || HasWord(key, "pad"))
            return VisualKind.DeskMat;

        if (key.Contains("corsair") || key.Contains("node") || key.Contains("commander") || HasWord(key, "fan") || key.Contains("controller"))
            return VisualKind.FanController;

        if (key.Contains("logitech"))
            return VisualKind.Keyboard;

        return VisualKind.Generic;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 12 || h < 12) return;

        var glowColor = ResolveGlowColor(out var isLit);
        var scale = Math.Min(w / 140.0, h / 96.0);
        var offsetX = (w - 140.0 * scale) / 2.0;
        var offsetY = (h - 96.0 * scale) / 2.0;

        dc.PushTransform(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(new ScaleTransform(scale, scale));

        // Soft ambient studio halo behind the hardware silhouette
        if (isLit)
        {
            var halo = new RadialGradientBrush(
                Color.FromArgb(0x46, glowColor.R, glowColor.G, glowColor.B),
                Color.FromArgb(0x00, glowColor.R, glowColor.G, glowColor.B));
            halo.Freeze();
            dc.DrawEllipse(halo, null, new Point(70, 48), 58, 38);
        }

        var glowBrush = FreezeBrush(glowColor);
        var glowPen = CreateRoundPen(glowBrush, 2.2);
        var glowSoftPen = CreateRoundPen(FreezeBrush(Color.FromArgb(0x55, glowColor.R, glowColor.G, glowColor.B)), 5.5);

        switch (_cachedKind)
        {
            case VisualKind.Motherboard:
                DrawMotherboard(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
            case VisualKind.FanController:
                DrawFanController(dc, glowColor, glowBrush, isLit);
                break;
            case VisualKind.Gpu:
                DrawGpu(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
            case VisualKind.Microphone:
                DrawMicrophone(dc, glowColor, glowBrush, isLit);
                break;
            case VisualKind.Keyboard:
                DrawKeyboard(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
            case VisualKind.Mouse:
                DrawMouse(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
            case VisualKind.DeskMat:
                DrawDeskMat(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
            default:
                DrawGenericController(dc, glowBrush, glowPen, glowSoftPen, isLit);
                break;
        }

        dc.Pop();
        dc.Pop();
    }

    private Color ResolveGlowColor(out bool isLit)
    {
        if (!IsPoweredOn || !RgbColor.TryParseHex(GlowHex, out var parsed) || (parsed.R == 0 && parsed.G == 0 && parsed.B == 0))
        {
            isLit = false;
            return Color.FromRgb(0x3A, 0x3F, 0x48);
        }
        isLit = true;
        return Color.FromRgb(parsed.R, parsed.G, parsed.B);
    }

    private static void DrawMotherboard(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        // PCB plate
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, new Rect(34, 8, 72, 80), 4, 4);
        // I/O shroud & top VRM heatsink
        dc.DrawRoundedRectangle(BodyLight, SubtlePen, new Rect(38, 12, 16, 36), 2, 2);
        dc.DrawRoundedRectangle(BodyLight, SubtlePen, new Rect(57, 12, 24, 10), 2, 2);

        // CPU socket
        dc.DrawRoundedRectangle(BodyMid, OutlinePen, new Rect(59, 27, 22, 22), 2, 2);
        dc.DrawRoundedRectangle(SlotDark, SubtlePen, new Rect(63, 31, 14, 14), 1, 1);

        // 4 DIMM RAM slots
        for (var i = 0; i < 4; i++)
        {
            dc.DrawRectangle(i % 2 == 0 ? BodyLight : BodyMid, DarkPen, new Rect(86 + i * 4, 16, 2.6, 34));
        }

        // PCIe x16 slots
        dc.DrawRoundedRectangle(MetalTrim, DarkPen, new Rect(42, 57, 42, 4.5), 1, 1);
        dc.DrawRoundedRectangle(BodyLight, DarkPen, new Rect(42, 66, 34, 3.5), 1, 1);
        dc.DrawRoundedRectangle(BodyLight, DarkPen, new Rect(42, 74, 34, 3.5), 1, 1);

        // Chipset heatsink
        dc.DrawRoundedRectangle(BodyLight, SubtlePen, new Rect(82, 60, 20, 22), 2.5, 2.5);

        // Live RGB accents (I/O shroud diagonal + chipset accent bar)
        if (isLit)
        {
            dc.DrawLine(glowSoftPen, new Point(46, 17), new Point(46, 43));
            dc.DrawLine(glowSoftPen, new Point(86, 75), new Point(98, 65));
        }
        dc.DrawLine(glowPen, new Point(46, 17), new Point(46, 43));
        dc.DrawLine(glowPen, new Point(86, 75), new Point(98, 65));
        dc.DrawEllipse(glowBrush, null, new Point(70, 38), 2.2, 2.2);
    }

    private static void DrawFanController(DrawingContext dc, Color glowColor, Brush glowBrush, bool isLit)
    {
        // Square fan housing
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, new Rect(33, 11, 74, 74), 10, 10);
        // Corner mounting screw holes
        foreach (var pt in FanScrewPoints)
        {
            dc.DrawEllipse(SlotDark, SubtlePen, pt, 3, 3);
        }

        var center = new Point(70, 48);
        // Inner housing bore
        dc.DrawEllipse(SlotDark, SubtlePen, center, 30, 30);

        // Soft diffused RGB ring
        if (isLit)
        {
            var outerGlowPen = new Pen(FreezeBrush(Color.FromArgb(0x45, glowColor.R, glowColor.G, glowColor.B)), 8.5);
            outerGlowPen.Freeze();
            dc.DrawEllipse(null, outerGlowPen, center, 27.5, 27.5);
        }
        var ringPen = new Pen(glowBrush, 3.2);
        ringPen.Freeze();
        dc.DrawEllipse(null, ringPen, center, 27.5, 27.5);

        // 7 cached curved fan blades (zero per-frame geometry/transform allocation)
        for (var i = 0; i < FanBladeTransforms.Length; i++)
        {
            dc.PushTransform(FanBladeTransforms[i]);
            dc.DrawGeometry(BodyLight, DarkPen, FanBladeGeometry);
            dc.Pop();
        }

        // Center hub with subtle glow ring
        dc.DrawEllipse(BodyMid, OutlinePen, center, 10, 10);
        var hubRingPen = new Pen(glowBrush, 1.5);
        hubRingPen.Freeze();
        dc.DrawEllipse(BodyDark, hubRingPen, center, 6, 6);
    }

    private static void DrawGpu(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        // Rear PCIe bracket
        dc.DrawRectangle(MetalTrim, DarkPen, new Rect(14, 23, 5, 50));
        // Main GPU shroud
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, new Rect(19, 25, 106, 44), 5, 5);
        // Chamfered metal accent fascia
        dc.DrawRoundedRectangle(BodyMid, SubtlePen, new Rect(23, 29, 98, 36), 3, 3);
        // PCIe connector fingers
        dc.DrawRoundedRectangle(MetalTrim, DarkPen, new Rect(30, 69, 44, 4.5), 1, 1);

        // Triple cooling fans (cached blade rotation transforms)
        for (var f = 0; f < GpuFanCentersX.Length; f++)
        {
            var cx = GpuFanCentersX[f];
            var c = new Point(cx, 48);
            dc.DrawEllipse(SlotDark, SubtlePen, c, 13.5, 13.5);
            var transforms = GpuBladeTransforms[f];
            var bladeRect = new Rect(cx - 1.5, 36.5, 3, 10);
            for (var b = 0; b < transforms.Length; b++)
            {
                dc.PushTransform(transforms[b]);
                dc.DrawRoundedRectangle(BodyLight, null, bladeRect, 1.5, 1.5);
                dc.Pop();
            }
            dc.DrawEllipse(BodyLight, OutlinePen, c, 4.5, 4.5);
        }

        // Top shroud live RGB edge strip
        if (isLit)
        {
            dc.DrawLine(glowSoftPen, new Point(28, 28), new Point(116, 28));
        }
        dc.DrawLine(glowPen, new Point(28, 28), new Point(116, 28));
        // End logo accent
        dc.DrawRoundedRectangle(glowBrush, null, new Rect(106, 26.5, 12, 3), 1.5, 1.5);
    }

    private static void DrawMicrophone(DrawingContext dc, Color glowColor, Brush glowBrush, bool isLit)
    {
        // Desk base stand
        dc.DrawRoundedRectangle(BodyMid, OutlinePen, new Rect(46, 80, 48, 7), 3.5, 3.5);
        dc.DrawRectangle(BodyLight, DarkPen, new Rect(67, 68, 6, 13));

        // Shock-mount yoke arms (cached)
        dc.DrawGeometry(null, MicYokePen, MicYokeGeometry);

        // Condenser pill capsule
        var capsuleRect = new Rect(55, 12, 30, 52);
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, capsuleRect, 15, 15);

        // Illuminated inner RGB acoustic core
        var coreRect = new Rect(59, 17, 22, 42);
        if (isLit)
        {
            var micGrad = new LinearGradientBrush(
                Color.FromArgb(0xEE, glowColor.R, glowColor.G, glowColor.B),
                Color.FromArgb(0x99, glowColor.R, glowColor.G, glowColor.B),
                90);
            micGrad.Freeze();
            dc.DrawRoundedRectangle(micGrad, null, coreRect, 11, 11);
        }
        else
        {
            dc.DrawRoundedRectangle(BodyMid, null, coreRect, 11, 11);
        }

        // Mesh grille horizontal bands over the glowing core
        for (var y = 22.0; y <= 54.0; y += 4.5)
        {
            dc.DrawLine(MicGrillePen, new Point(58, y), new Point(82, y));
        }

        // Top tap-to-mute cap
        dc.DrawRoundedRectangle(BodyLight, SubtlePen, new Rect(58, 12, 24, 5), 2.5, 2.5);
        if (isLit)
        {
            dc.DrawEllipse(glowBrush, null, new Point(70, 62), 2, 2);
        }
    }

    private static void DrawKeyboard(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        // Angled chassis
        var boardRect = new Rect(14, 24, 112, 48);
        if (isLit)
        {
            dc.DrawLine(glowSoftPen, new Point(20, 73), new Point(120, 73));
        }
        dc.DrawLine(glowPen, new Point(20, 73), new Point(120, 73));

        dc.DrawRoundedRectangle(BodyDark, OutlinePen, boardRect, 5, 5);
        dc.DrawRoundedRectangle(SlotDark, SubtlePen, new Rect(18, 28, 104, 40), 3, 3);

        // Keycap rows with subtle backlit glow underneath
        var keyGlowBrush = isLit ? glowBrush : BodyLight;
        for (var row = 0; row < 4; row++)
        {
            var y = 31 + row * 9;
            if (row == 3)
            {
                // Bottom modifier + spacebar row
                dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(21, y, 12, 6.5), 1.2, 1.2);
                dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(35, y, 10, 6.5), 1.2, 1.2);
                dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(47, y, 36, 6.5), 1.2, 1.2);
                dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(85, y, 10, 6.5), 1.2, 1.2);
                dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(97, y, 22, 6.5), 1.2, 1.2);
                dc.DrawRectangle(keyGlowBrush, null, new Rect(55, y + 2.4, 20, 1.4));
            }
            else
            {
                for (var col = 0; col < 12; col++)
                {
                    var x = 21 + col * 8.2;
                    dc.DrawRoundedRectangle(BodyMid, DarkPen, new Rect(x, y, 6.8, 6.5), 1.2, 1.2);
                    dc.DrawRectangle(keyGlowBrush, null, new Rect(x + 1.8, y + 2.3, 3.2, 1.3));
                }
            }
        }
    }

    private static void DrawMouse(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        // Mouse body silhouette
        var bodyRect = new Rect(48, 12, 44, 72);
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, bodyRect, 22, 22);
        // Button split seam
        dc.DrawLine(SubtlePen, new Point(70, 13), new Point(70, 39));
        dc.DrawLine(SubtlePen, new Point(50, 39), new Point(90, 39));

        // Scroll wheel illuminated
        dc.DrawRoundedRectangle(BodyLight, OutlinePen, new Rect(66, 20, 8, 14), 4, 4);
        dc.DrawRoundedRectangle(glowBrush, null, new Rect(68.2, 23, 3.6, 8), 1.8, 1.8);

        // Palm RGB strip & logo accent (cached arc geometry)
        if (isLit)
        {
            dc.DrawGeometry(null, glowSoftPen, MousePalmArcGeometry);
        }
        dc.DrawGeometry(null, glowPen, MousePalmArcGeometry);
        dc.DrawEllipse(glowBrush, null, new Point(70, 56), 3.2, 3.2);
    }

    private static void DrawDeskMat(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        if (isLit)
        {
            dc.DrawGeometry(null, glowSoftPen, DeskMatGeometry);
        }
        dc.DrawGeometry(BodyDark, glowPen, DeskMatGeometry);

        // Subtle woven mat surface detail + top-left cable controller pod
        dc.DrawRoundedRectangle(BodyLight, OutlinePen, new Rect(22, 27, 14, 7), 2, 2);
        dc.DrawLine(SubtlePen, new Point(26, 42), new Point(114, 42));
        dc.DrawLine(SubtlePen, new Point(20, 56), new Point(120, 56));
        dc.DrawEllipse(glowBrush, null, new Point(110, 61), 2.5, 2.5);
    }

    private static void DrawGenericController(DrawingContext dc, Brush glowBrush, Pen glowPen, Pen glowSoftPen, bool isLit)
    {
        dc.DrawRoundedRectangle(BodyDark, OutlinePen, new Rect(26, 20, 88, 56), 8, 8);
        dc.DrawRoundedRectangle(BodyMid, SubtlePen, new Rect(34, 28, 72, 26), 4, 4);
        if (isLit)
        {
            dc.DrawLine(glowSoftPen, new Point(38, 65), new Point(102, 65));
        }
        dc.DrawLine(glowPen, new Point(38, 65), new Point(102, 65));
        for (var i = 0; i < 4; i++)
        {
            dc.DrawEllipse(glowBrush, null, new Point(44 + i * 17, 41), 3.5, 3.5);
        }
    }

    private static StreamGeometry CreateFanBladeGeometry()
    {
        var blade = new StreamGeometry();
        using (var ctx = blade.Open())
        {
            ctx.BeginFigure(new Point(70, 40), true, true);
            ctx.QuadraticBezierTo(new Point(82, 26), new Point(88, 36), true, false);
            ctx.QuadraticBezierTo(new Point(80, 43), new Point(70, 44), true, false);
        }
        blade.Freeze();
        return blade;
    }

    private static RotateTransform[] CreateFanBladeTransforms()
    {
        var arr = new RotateTransform[7];
        for (var i = 0; i < arr.Length; i++)
        {
            var rt = new RotateTransform(i * (360.0 / 7.0), 70, 48);
            rt.Freeze();
            arr[i] = rt;
        }
        return arr;
    }

    private static RotateTransform[][] CreateGpuBladeTransforms()
    {
        var result = new RotateTransform[GpuFanCentersX.Length][];
        for (var f = 0; f < GpuFanCentersX.Length; f++)
        {
            var cx = GpuFanCentersX[f];
            result[f] = new RotateTransform[5];
            for (var b = 0; b < 5; b++)
            {
                var rt = new RotateTransform(b * 72.0, cx, 48);
                rt.Freeze();
                result[f][b] = rt;
            }
        }
        return result;
    }

    private static StreamGeometry CreateMicYokeGeometry()
    {
        var yoke = new StreamGeometry();
        using (var ctx = yoke.Open())
        {
            ctx.BeginFigure(new Point(50, 42), false, false);
            ctx.ArcTo(new Point(90, 42), new Size(20, 24), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        yoke.Freeze();
        return yoke;
    }

    private static StreamGeometry CreateMousePalmArcGeometry()
    {
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(new Point(53, 66), false, false);
            ctx.ArcTo(new Point(87, 66), new Size(20, 18), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        arc.Freeze();
        return arc;
    }

    private static StreamGeometry CreateDeskMatGeometry()
    {
        var mat = new StreamGeometry();
        using (var ctx = mat.Open())
        {
            ctx.BeginFigure(new Point(22, 32), true, true);
            ctx.LineTo(new Point(118, 32), true, false);
            ctx.LineTo(new Point(128, 68), true, false);
            ctx.LineTo(new Point(12, 68), true, false);
        }
        mat.Freeze();
        return mat;
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FreezePen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness);
        p.Freeze();
        return p;
    }

    private static Pen CreateRoundPen(Brush brush, double thickness)
    {
        var p = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }
}

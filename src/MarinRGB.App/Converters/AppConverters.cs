using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    private const int MaxCacheEntries = 512;
    private static readonly ConcurrentDictionary<int, SolidColorBrush> BrushCache = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is RgbColor rc)
        {
            return GetFrozenBrush(rc);
        }

        if (value is string s && RgbColor.TryParseHex(s, out var parsed))
        {
            return GetFrozenBrush(parsed);
        }

        return Brushes.Transparent;
    }

    private static SolidColorBrush GetFrozenBrush(RgbColor c)
    {
        var key = (c.R << 16) | (c.G << 8) | c.B;
        if (BrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        brush.Freeze();

        if (BrushCache.Count >= MaxCacheEntries)
        {
            BrushCache.Clear();
        }
        BrushCache[key] = brush;
        return brush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class PresetToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not LightingPreset preset) return Brushes.Transparent;

        if (preset.Mode == LightingMode.Rainbow)
        {
            return Application.Current?.TryFindResource("RainbowPreviewBrush") as Brush ?? Brushes.DeepSkyBlue;
        }

        var c1 = RgbColor.TryParseHex(preset.PrimaryColorHex, out var p1) ? Color.FromRgb(p1.R, p1.G, p1.B) : Colors.Gold;
        if (preset.Mode == LightingMode.SmoothGradient && RgbColor.TryParseHex(preset.SecondaryColorHex, out var p2))
        {
            var grad = new LinearGradientBrush(c1, Color.FromRgb(p2.R, p2.G, p2.B), 0);
            grad.Freeze();
            return grad;
        }

        if (preset.Mode == LightingMode.TempReactive)
        {
            var cool = RgbColor.TryParseHex(preset.CoolColorHex, out var cc) ? Color.FromRgb(cc.R, cc.G, cc.B) : Colors.DeepSkyBlue;
            var hot = RgbColor.TryParseHex(preset.HotColorHex, out var hc) ? Color.FromRgb(hc.R, hc.G, hc.B) : Colors.IndianRed;
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            grad.GradientStops.Add(new GradientStop(cool, 0.0));
            grad.GradientStops.Add(new GradientStop(c1, 0.5));
            grad.GradientStops.Add(new GradientStop(hot, 1.0));
            grad.Freeze();
            return grad;
        }

        var solid = new SolidColorBrush(c1);
        solid.Freeze();
        return solid;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class FriendlyModeNameConverter : IValueConverter
{
    public static string Format(object? value) => value switch
    {
        LightingMode.Static => "Static",
        LightingMode.Breathing => "Breathing",
        LightingMode.TempReactive => "Temperature",
        LightingMode.SmoothGradient => "Gradient",
        LightingMode.Rainbow => "Rainbow",
        LightingMode.Off => "Off",
        FanControlMode.Curve => "Fan curve",
        FanControlMode.Fixed => "Fixed speed",
        FanControlMode.BiosAuto => "BIOS Auto",
        CoolingPresetMode.Quiet => "Quiet",
        CoolingPresetMode.Balanced => "Balanced",
        CoolingPresetMode.Performance => "Performance",
        CoolingPresetMode.Custom => "Custom",
        CoolingPresetMode.BiosAuto => "BIOS Auto",
        ModuleLifecycleMode.RuntimeToggleable => "Live toggle",
        ModuleLifecycleMode.RestartRequired => "Requires restart",
        ModuleLoadStatus.Loaded => "Loaded",
        ModuleLoadStatus.SkippedDisabled => "Disabled",
        ModuleLoadStatus.SkippedIncompatibleAbi => "Incompatible",
        ModuleLoadStatus.Failed => "Error",
        _ => value?.ToString() ?? string.Empty
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Format(value);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class DeviceIdToIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var id = (value as string ?? string.Empty).ToLowerInvariant();
        var key = id switch
        {
            var s when s.Contains("asus") => "IconHwMotherboard",
            var s when s.Contains("corsair") => "IconHwController",
            var s when s.Contains("logitech") || s.Contains("tkl") => "IconHwKeyboard",
            var s when s.Contains("hyperx") || s.Contains("quadcast") => "IconHwMic",
            var s when s.Contains("razer") || s.Contains("goliathus") => "IconHwMat",
            var s when s.Contains("radeon") || s.Contains("gpu") => "IconHwGpu",
            _ => "IconDevices"
        };
        return Application.Current?.TryFindResource(key) as Geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var invert = parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase);
        var b = value is bool flag && flag;
        if (invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasText = !string.IsNullOrWhiteSpace(value as string);
        var invert = parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase);
        if (invert) hasText = !hasText;
        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return false;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string param && targetType.IsEnum)
        {
            return Enum.Parse(targetType, param, ignoreCase: true);
        }
        return Binding.DoNothing;
    }
}

public sealed class PercentFormatConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is double d) return $"{Math.Round(d * 100):0}%";
        return "0%";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class IntEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int i && parameter is string s && int.TryParse(s, out var target))
        {
            return i == target;
        }
        return false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string s && int.TryParse(s, out var target))
        {
            return target;
        }
        return Binding.DoNothing;
    }
}

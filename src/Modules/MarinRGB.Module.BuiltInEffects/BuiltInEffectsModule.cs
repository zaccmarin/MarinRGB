using System.Runtime.InteropServices;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Module.BuiltInEffects;

public sealed class BuiltInEffectsModule : IAppModule
{
    public const string Id = "builtin-effects";
    public string ModuleId => Id;

    public void Register(IServiceCollection services, IModuleContext context)
    {
        services.AddSingleton<ILightingEffectPlugin, BuiltInEffectsPlugin>();
    }
}

public sealed class BuiltInEffectsPlugin : ILightingEffectPlugin
{
    public string ModuleId => BuiltInEffectsModule.Id;

    public IReadOnlyList<ILightingEffect> CreateEffects() =>
    [
        new StaticEffect(),
        new BreathingEffect(),
        new TempReactiveEffect(),
        new SmoothGradientEffect(),
        new RainbowEffect(),
        new OffEffect()
    ];
}

internal static class EffectMath
{
    public static double SafeClamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public static double SafeElapsed(double elapsedSeconds) =>
        double.IsFinite(elapsedSeconds) ? elapsedSeconds : 0.0;
}

public sealed class StaticEffect : ILightingEffect
{
    public LightingMode Mode => LightingMode.Static;
    public string DisplayName => "Static";
    public bool IsAnimated => false;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => Array.Empty<EffectParameterDescriptor>();

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
    {
        var baseColor = RgbColor.TryParseHex(context.Config.PrimaryColorHex, out var c) ? c : RgbColor.Gold;
        var scaled = baseColor.Scale(EffectMath.SafeClamp(context.Config.Brightness, 0.0, 1.0, 1.0));
        return RenderFrame.Uniform(context.FrameNumber, timestampUtc, scaled, Math.Max(1, context.ZoneCount));
    }
}

public sealed class BreathingEffect : ILightingEffect
{
    private static readonly IReadOnlyList<EffectParameterDescriptor> EffectParameters =
    [
        new("speedHz", "Speed", ControlKind.Slider, "Hz", 0.05, 2.0, 0.05, "0.4")
    ];

    public LightingMode Mode => LightingMode.Breathing;
    public string DisplayName => "Breath";
    public bool IsAnimated => true;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => EffectParameters;

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
    {
        var baseColor = RgbColor.TryParseHex(context.Config.PrimaryColorHex, out var c) ? c : RgbColor.Gold;
        var speed = EffectMath.SafeClamp(context.Config.SpeedHz, 0.05, 2.0, 0.4);
        var elapsed = EffectMath.SafeElapsed(context.ElapsedSeconds);
        // Smooth cosine wave in [0.12, 1.0] so LEDs gently dim without harsh full blackouts.
        var wave = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * speed * elapsed);
        var brightness = EffectMath.SafeClamp(context.Config.Brightness, 0.0, 1.0, 1.0);
        var factor = (0.12 + 0.88 * wave) * brightness;
        return RenderFrame.Uniform(context.FrameNumber, timestampUtc, baseColor.Scale(factor), Math.Max(1, context.ZoneCount));
    }
}

public sealed class TempReactiveEffect : ILightingEffect
{
    public LightingMode Mode => LightingMode.TempReactive;
    public string DisplayName => "Temp";
    public bool IsAnimated => true;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => Array.Empty<EffectParameterDescriptor>();

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
    {
        var cool = RgbColor.TryParseHex(context.Config.CoolColorHex, out var cc) ? cc : new RgbColor(0x2B, 0x9E, 0xD8);
        var warm = RgbColor.TryParseHex(context.Config.WarmColorHex, out var wc) ? wc : RgbColor.Gold;
        var hot = RgbColor.TryParseHex(context.Config.HotColorHex, out var hc) ? hc : new RgbColor(0xD9, 0x4B, 0x43);

        var minT = EffectMath.SafeClamp(context.Config.TempMinC, -50.0, 150.0, 35.0);
        var maxT = Math.Max(minT + 1.0, EffectMath.SafeClamp(context.Config.TempMaxC, minT + 1.0, 200.0, 85.0));

        var temp = minT;
        if (!string.IsNullOrEmpty(context.Config.TempSensorId) &&
            context.Telemetry.TemperaturesC.TryGetValue(context.Config.TempSensorId, out var t) &&
            double.IsFinite(t))
        {
            temp = t;
        }
        else if (context.Telemetry.TemperaturesC.Count > 0)
        {
            double? maxTemp = null;
            foreach (var v in context.Telemetry.TemperaturesC.Values)
            {
                if (double.IsFinite(v) && (!maxTemp.HasValue || v > maxTemp.Value))
                {
                    maxTemp = v;
                }
            }
            if (maxTemp.HasValue)
            {
                temp = maxTemp.Value;
            }
        }

        var span = maxT - minT;
        var norm = span > 1e-6 ? EffectMath.SafeClamp((temp - minT) / span, 0.0, 1.0, 0.0) : 0.0;

        var blended = norm <= 0.5
            ? RgbColor.Lerp(cool, warm, norm * 2.0)
            : RgbColor.Lerp(warm, hot, (norm - 0.5) * 2.0);

        var brightness = EffectMath.SafeClamp(context.Config.Brightness, 0.0, 1.0, 1.0);
        return RenderFrame.Uniform(context.FrameNumber, timestampUtc, blended.Scale(brightness), Math.Max(1, context.ZoneCount));
    }
}

public sealed class SmoothGradientEffect : ILightingEffect
{
    private static readonly IReadOnlyList<EffectParameterDescriptor> EffectParameters =
    [
        new("speedHz", "Speed", ControlKind.Slider, "Hz", 0.05, 2.0, 0.05, "0.25")
    ];

    public LightingMode Mode => LightingMode.SmoothGradient;
    public string DisplayName => "Gradient";
    public bool IsAnimated => true;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => EffectParameters;

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
    {
        var a = RgbColor.TryParseHex(context.Config.PrimaryColorHex, out var ca) ? ca : RgbColor.Gold;
        var b = RgbColor.TryParseHex(context.Config.SecondaryColorHex, out var cb) ? cb : new RgbColor(0x3C, 0x6E, 0x9C);
        var speed = EffectMath.SafeClamp(context.Config.SpeedHz, 0.05, 2.0, 0.25);
        var elapsed = EffectMath.SafeElapsed(context.ElapsedSeconds);
        var count = Math.Max(1, context.ZoneCount);
        var brightness = EffectMath.SafeClamp(context.Config.Brightness, 0.0, 1.0, 1.0);

        var colors = new RgbColor[count];
        for (var i = 0; i < count; i++)
        {
            var phase = (elapsed * speed) + (i / (double)count);
            var t = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * phase);
            colors[i] = RgbColor.Lerp(a, b, t).Scale(brightness);
        }

        return new RenderFrame(context.FrameNumber, timestampUtc, ImmutableCollectionsMarshal.AsImmutableArray(colors));
    }
}

public sealed class RainbowEffect : ILightingEffect
{
    private static readonly IReadOnlyList<EffectParameterDescriptor> EffectParameters =
    [
        new("speedHz", "Speed", ControlKind.Slider, "Hz", 0.05, 2.0, 0.05, "0.2")
    ];

    public LightingMode Mode => LightingMode.Rainbow;
    public string DisplayName => "Rainbow";
    public bool IsAnimated => true;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => EffectParameters;

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
    {
        var speed = EffectMath.SafeClamp(context.Config.SpeedHz, 0.05, 2.0, 0.2);
        var elapsed = EffectMath.SafeElapsed(context.ElapsedSeconds);
        var brightness = EffectMath.SafeClamp(context.Config.Brightness, 0.0, 1.0, 1.0);
        var count = Math.Max(1, context.ZoneCount);

        var colors = new RgbColor[count];
        for (var i = 0; i < count; i++)
        {
            var hue = ((elapsed * speed * 120.0) + (i * (360.0 / count))) % 360.0;
            colors[i] = RgbColor.FromHsv(hue, 0.9, 1.0).Scale(brightness);
        }

        return new RenderFrame(context.FrameNumber, timestampUtc, ImmutableCollectionsMarshal.AsImmutableArray(colors));
    }
}

public sealed class OffEffect : ILightingEffect
{
    public LightingMode Mode => LightingMode.Off;
    public string DisplayName => "Off";
    public bool IsAnimated => false;
    public IReadOnlyList<EffectParameterDescriptor> Parameters => Array.Empty<EffectParameterDescriptor>();

    public RenderFrame Evaluate(EffectContext context, DateTimeOffset timestampUtc)
        => RenderFrame.Uniform(context.FrameNumber, timestampUtc, RgbColor.Black, Math.Max(1, context.ZoneCount));
}

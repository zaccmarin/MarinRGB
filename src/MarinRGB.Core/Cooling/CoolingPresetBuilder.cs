using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Cooling;

/// <summary>
/// Hardware-aware cooling preset generator that preserves each fan header's sensor binding
/// and safe minimum duty floor while differentiating CPU/AIO/pump headers from case fans.
/// </summary>
public static class CoolingPresetBuilder
{
    public static bool IsPumpOrWaterHeader(string? name) =>
        DefaultFanSafetyPolicy.IsPumpHeader(name);

    public static bool IsPumpOrWaterHeader(FanCurveConfig config) =>
        DefaultFanSafetyPolicy.IsPumpHeader(config.HardwareName) ||
        DefaultFanSafetyPolicy.IsPumpHeader(config.Alias);

    public static bool IsCpuOrAioHeader(string? name) =>
        DefaultFanSafetyPolicy.IsCpuHeader(name);

    public static bool IsCpuHeader(FanCurveConfig config) =>
        !IsPumpOrWaterHeader(config) &&
        (DefaultFanSafetyPolicy.IsCpuHeader(config.HardwareName) ||
         DefaultFanSafetyPolicy.IsCpuHeader(config.Alias));

    public static double ResolveSafeFloor(FanCurveConfig config, double? recommendedMinFloor = null)
    {
        var configuredFloor = double.IsFinite(config.MinSafetyFloorPercent) ? config.MinSafetyFloorPercent : 20.0;
        var recFloor = recommendedMinFloor.HasValue && double.IsFinite(recommendedMinFloor.Value)
            ? recommendedMinFloor.Value
            : 0.0;
        var baseFloor = Math.Max(configuredFloor, recFloor);
        if (IsPumpOrWaterHeader(config))
        {
            return Math.Clamp(Math.Max(baseFloor, DefaultFanSafetyPolicy.PumpHardFloorPercent), 0.0, 100.0);
        }
        if (IsCpuHeader(config))
        {
            return Math.Clamp(Math.Max(baseFloor, 25.0), 0.0, 100.0);
        }
        return Math.Clamp(Math.Max(baseFloor, 20.0), 0.0, 100.0);
    }

    public static void ApplyPreset(FanCurveConfig config, CoolingPresetMode preset, double? recommendedMinFloor = null)
    {
        if (preset == CoolingPresetMode.Custom)
        {
            return;
        }

        if (preset == CoolingPresetMode.BiosAuto)
        {
            config.Enabled = false;
            config.Mode = FanControlMode.BiosAuto;
            return;
        }

        var safeFloor = ResolveSafeFloor(config, recommendedMinFloor);
        config.MinSafetyFloorPercent = safeFloor;
        config.Enabled = true;
        config.Mode = FanControlMode.Curve;

        var isPump = IsPumpOrWaterHeader(config);
        var isCpu = IsCpuHeader(config);

        var spec = preset switch
        {
            CoolingPresetMode.Quiet when isPump => new PresetCurveSpec(
                [new(35, 50), new(55, 65), new(70, 82), new(82, 100)],
                2.0, 8.0, 4.0),
            CoolingPresetMode.Quiet when isCpu => new PresetCurveSpec(
                [new(35, 30), new(55, 45), new(70, 68), new(80, 88), new(88, 100)],
                2.5, 7.0, 3.5),
            CoolingPresetMode.Quiet => new PresetCurveSpec(
                [new(35, 25), new(55, 35), new(70, 55), new(82, 80), new(90, 100)],
                3.0, 6.0, 3.0),

            CoolingPresetMode.Performance when isPump => new PresetCurveSpec(
                [new(30, 75), new(55, 90), new(68, 100)],
                1.5, 14.0, 6.0),
            CoolingPresetMode.Performance when isCpu => new PresetCurveSpec(
                [new(30, 50), new(48, 70), new(62, 88), new(72, 100)],
                1.5, 14.0, 6.0),
            CoolingPresetMode.Performance => new PresetCurveSpec(
                [new(30, 45), new(50, 65), new(65, 85), new(75, 100)],
                1.5, 12.0, 5.0),

            // Balanced (default)
            _ when isPump => new PresetCurveSpec(
                [new(30, 60), new(55, 75), new(70, 90), new(80, 100)],
                2.0, 10.0, 5.0),
            _ when isCpu => new PresetCurveSpec(
                [new(30, 35), new(50, 50), new(65, 72), new(76, 90), new(85, 100)],
                2.0, 9.0, 4.5),
            _ => new PresetCurveSpec(
                [new(30, 30), new(50, 45), new(65, 65), new(78, 85), new(88, 100)],
                2.0, 8.0, 4.0)
        };

        config.HysteresisC = spec.Hysteresis;
        config.StepUpPercentPerSec = spec.StepUp;
        config.StepDownPercentPerSec = spec.StepDown;
        config.Points = spec.Points
            .Select(p => new CurvePoint(p.TempC, Math.Clamp(Math.Max(p.DutyPercent, safeFloor), 0.0, 100.0)))
            .ToList();
    }

    private sealed record PresetCurveSpec(CurvePoint[] Points, double Hysteresis, double StepUp, double StepDown);

    public static CoolingPresetMode InferPresetMode(AppProfile profile)
    {
        if (profile.CoolingPreset.HasValue)
        {
            return profile.CoolingPreset.Value;
        }

        if (profile.FanCurves.Count == 0)
        {
            return CoolingPresetMode.Balanced;
        }

        if (profile.FanCurves.Values.All(c => !c.Enabled || c.Mode == FanControlMode.BiosAuto))
        {
            return CoolingPresetMode.BiosAuto;
        }

        return CoolingPresetMode.Custom;
    }

    public static string DescribePreset(CoolingPresetMode preset) => preset switch
    {
        CoolingPresetMode.Quiet =>
            "Prioritises quiet acoustics during everyday browsing and light work, ramping fans smoothly only when temperatures climb above 70°C. Safe minimum fan speeds and CPU/pump headroom are preserved automatically.",
        CoolingPresetMode.Balanced =>
            "Balances low idle noise with steady cooling for everyday work and gaming. Each fan keeps its assigned sensor (CPU, GPU, or Max) and safe minimum speed.",
        CoolingPresetMode.Performance =>
            "Ramps fans earlier and faster to hold lower CPU and GPU temperatures during heavy gaming or rendering workloads. Fan noise will be more noticeable under load.",
        CoolingPresetMode.Custom =>
            "Uses your custom per-header fan curves and settings from Advanced Mode. Switch to Advanced Mode to edit individual fans or curves.",
        CoolingPresetMode.BiosAuto =>
            "Fans are currently managed by your motherboard BIOS. Choose Quiet, Balanced, or Performance to let MarinRGB control them.",
        _ => string.Empty
    };
}

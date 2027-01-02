using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Cooling;

public sealed class DefaultFanSafetyPolicy : IFanSafetyPolicy
{
    public const double PumpHardFloorPercent = 40.0;
    public const double CpuHardFloorPercent = 20.0;
    public const double PumpFailSafeDutyPercent = 80.0;
    public const double StandardFailSafeDutyPercent = 65.0;

    public double ClampDuty(string controlId, FanCurveConfig config, double requestedDutyPercent)
    {
        var rawFloor = double.IsFinite(config.MinSafetyFloorPercent) ? config.MinSafetyFloorPercent : 20.0;
        var floor = Math.Clamp(rawFloor, 0.0, 100.0);

        if (IsPumpHeader(config.HardwareName) || IsPumpHeader(config.Alias))
        {
            floor = Math.Max(floor, PumpHardFloorPercent);
        }
        else if (IsCpuHeader(config.HardwareName) || IsCpuHeader(config.Alias))
        {
            floor = Math.Max(floor, CpuHardFloorPercent);
        }

        if (!double.IsFinite(requestedDutyPercent))
        {
            return Math.Clamp(GetFailSafeDuty(config), floor, 100.0);
        }

        return Math.Clamp(requestedDutyPercent, floor, 100.0);
    }

    public double GetFailSafeDuty(FanCurveConfig config)
    {
        return IsPumpHeader(config.HardwareName) || IsPumpHeader(config.Alias)
            ? PumpFailSafeDutyPercent
            : StandardFailSafeDutyPercent;
    }

    public static bool IsPumpHeader(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (name.Contains("pump", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("water", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("w_pump", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("aio", StringComparison.OrdinalIgnoreCase));

    public static bool IsCpuHeader(string? name) =>
        !string.IsNullOrEmpty(name) &&
        name.Contains("cpu", StringComparison.OrdinalIgnoreCase) &&
        !IsPumpHeader(name);
}

/// <summary>
/// Thread-safe, deterministic fan curve math: piecewise-linear interpolation, hysteresis deadband,
/// and asymmetric ramp smoothing (step up faster than step down).
/// </summary>
public sealed class FanCurveEvaluator
{
    private readonly IFanSafetyPolicy _safetyPolicy;
    private readonly object _gate = new();
    private readonly Dictionary<string, double> _latchedTempC = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lastDutyPercent = new(StringComparer.OrdinalIgnoreCase);

    public FanCurveEvaluator(IFanSafetyPolicy? safetyPolicy = null)
    {
        _safetyPolicy = safetyPolicy ?? new DefaultFanSafetyPolicy();
    }

    private static double SafeDuty(double duty) =>
        double.IsFinite(duty) ? Math.Clamp(duty, 0.0, 100.0) : 50.0;

    public static double InterpolateCurve(IReadOnlyList<CurvePoint> points, double tempC)
    {
        if (!double.IsFinite(tempC))
        {
            return 65.0;
        }

        var count = points.Count;
        if (count == 0)
        {
            return 50.0;
        }

        // Fast-path zero-allocation check when curve points are finite and already sorted (normal case).
        var isSortedAndFinite = double.IsFinite(points[0].TempC) && double.IsFinite(points[0].DutyPercent);
        if (isSortedAndFinite)
        {
            for (var i = 1; i < count; i++)
            {
                if (!double.IsFinite(points[i].TempC) || !double.IsFinite(points[i].DutyPercent) ||
                    points[i].TempC < points[i - 1].TempC)
                {
                    isSortedAndFinite = false;
                    break;
                }
            }
        }

        IReadOnlyList<CurvePoint> ordered;
        if (isSortedAndFinite)
        {
            ordered = points;
        }
        else
        {
            var filtered = points
                .Where(p => double.IsFinite(p.TempC) && double.IsFinite(p.DutyPercent))
                .OrderBy(p => p.TempC)
                .ToList();
            if (filtered.Count == 0)
            {
                return 50.0;
            }
            ordered = filtered;
        }

        var n = ordered.Count;
        if (tempC <= ordered[0].TempC)
        {
            return SafeDuty(ordered[0].DutyPercent);
        }

        if (tempC >= ordered[n - 1].TempC)
        {
            return SafeDuty(ordered[n - 1].DutyPercent);
        }

        for (var i = 0; i < n - 1; i++)
        {
            var p0 = ordered[i];
            var p1 = ordered[i + 1];
            if (tempC >= p0.TempC && tempC <= p1.TempC)
            {
                var span = p1.TempC - p0.TempC;
                if (span <= 1e-6) return SafeDuty(p1.DutyPercent);
                var t = (tempC - p0.TempC) / span;
                return SafeDuty(p0.DutyPercent + (p1.DutyPercent - p0.DutyPercent) * t);
            }
        }

        return SafeDuty(ordered[n - 1].DutyPercent);
    }

    public double EvaluateNextDuty(FanCurveConfig config, double? currentTempC, double deltaSeconds)
    {
        lock (_gate)
        {
            if (config.Mode == FanControlMode.Fixed)
            {
                _latchedTempC.Remove(config.ControlId);
                var fixedTarget = _safetyPolicy.ClampDuty(config.ControlId, config, config.FixedDutyPercent);
                _lastDutyPercent[config.ControlId] = fixedTarget;
                return fixedTarget;
            }

            if (!currentTempC.HasValue || !double.IsFinite(currentTempC.Value))
            {
                var failSafe = _safetyPolicy.ClampDuty(config.ControlId, config, _safetyPolicy.GetFailSafeDuty(config));
                // Never drop cooling below current fan demand if a sensor drops out under heavy thermal load.
                if (_lastDutyPercent.TryGetValue(config.ControlId, out var currentDuty) && double.IsFinite(currentDuty))
                {
                    failSafe = Math.Max(failSafe, currentDuty);
                }
                failSafe = _safetyPolicy.ClampDuty(config.ControlId, config, failSafe);
                _lastDutyPercent[config.ControlId] = failSafe;
                return failSafe;
            }

            var rawTemp = currentTempC.Value;
            var hysteresis = double.IsFinite(config.HysteresisC) ? Math.Max(0.0, config.HysteresisC) : 2.0;
            double effectiveTemp;

            if (!_latchedTempC.TryGetValue(config.ControlId, out var latched))
            {
                effectiveTemp = rawTemp;
            }
            else if (rawTemp >= latched)
            {
                // React immediately to rising temperatures.
                effectiveTemp = rawTemp;
            }
            else if ((latched - rawTemp) >= hysteresis)
            {
                effectiveTemp = rawTemp;
            }
            else
            {
                // Stay latched inside hysteresis band to prevent RPM hunting.
                effectiveTemp = latched;
            }

            _latchedTempC[config.ControlId] = effectiveTemp;

            var rawTarget = InterpolateCurve(config.Points, effectiveTemp);
            var clampedTarget = _safetyPolicy.ClampDuty(config.ControlId, config, rawTarget);

            if (!_lastDutyPercent.TryGetValue(config.ControlId, out var prevDuty) || !double.IsFinite(prevDuty))
            {
                _lastDutyPercent[config.ControlId] = clampedTarget;
                return clampedTarget;
            }

            var dt = double.IsFinite(deltaSeconds) ? Math.Max(0.0, deltaSeconds) : 0.0;
            var stepUp = double.IsFinite(config.StepUpPercentPerSec) ? Math.Max(0.1, config.StepUpPercentPerSec) : 8.0;
            var stepDown = double.IsFinite(config.StepDownPercentPerSec) ? Math.Max(0.1, config.StepDownPercentPerSec) : 4.0;
            double nextDuty;
            if (clampedTarget > prevDuty)
            {
                var maxRise = stepUp * dt;
                nextDuty = Math.Min(clampedTarget, prevDuty + maxRise);
            }
            else
            {
                var maxDrop = stepDown * dt;
                nextDuty = Math.Max(clampedTarget, prevDuty - maxDrop);
            }

            nextDuty = _safetyPolicy.ClampDuty(config.ControlId, config, nextDuty);
            _lastDutyPercent[config.ControlId] = nextDuty;
            return nextDuty;
        }
    }

    public void ResetHeader(string controlId)
    {
        lock (_gate)
        {
            _latchedTempC.Remove(controlId);
            _lastDutyPercent.Remove(controlId);
        }
    }

    public void ResetAll()
    {
        lock (_gate)
        {
            _latchedTempC.Clear();
            _lastDutyPercent.Clear();
        }
    }
}

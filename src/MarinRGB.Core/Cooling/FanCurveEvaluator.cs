using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Cooling;

public sealed class DefaultFanSafetyPolicy : IFanSafetyPolicy
{
    public double ClampDuty(string controlId, FanCurveConfig config, double requestedDutyPercent)
    {
        var floor = Math.Clamp(config.MinSafetyFloorPercent, 0.0, 100.0);
        if (IsPumpHeader(config.HardwareName) || IsPumpHeader(config.Alias))
        {
            floor = Math.Max(floor, 40.0);
        }

        return Math.Clamp(requestedDutyPercent, floor, 100.0);
    }

    public double GetFailSafeDuty(FanCurveConfig config)
    {
        return IsPumpHeader(config.HardwareName) || IsPumpHeader(config.Alias) ? 80.0 : 65.0;
    }

    public static bool IsPumpHeader(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (name.Contains("pump", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("aio", StringComparison.OrdinalIgnoreCase));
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

    public static double InterpolateCurve(IReadOnlyList<CurvePoint> points, double tempC)
    {
        var count = points.Count;
        if (count == 0)
        {
            return 50.0;
        }

        // Fast-path zero-allocation check when curve points are already sorted (normal case).
        var isSorted = true;
        for (var i = 1; i < count; i++)
        {
            if (points[i].TempC < points[i - 1].TempC)
            {
                isSorted = false;
                break;
            }
        }

        var ordered = isSorted ? points : points.OrderBy(p => p.TempC).ToList();
        if (tempC <= ordered[0].TempC)
        {
            return Math.Clamp(ordered[0].DutyPercent, 0.0, 100.0);
        }

        if (tempC >= ordered[count - 1].TempC)
        {
            return Math.Clamp(ordered[count - 1].DutyPercent, 0.0, 100.0);
        }

        for (var i = 0; i < count - 1; i++)
        {
            var p0 = ordered[i];
            var p1 = ordered[i + 1];
            if (tempC >= p0.TempC && tempC <= p1.TempC)
            {
                var span = p1.TempC - p0.TempC;
                if (span <= 1e-6) return Math.Clamp(p1.DutyPercent, 0.0, 100.0);
                var t = (tempC - p0.TempC) / span;
                return Math.Clamp(p0.DutyPercent + (p1.DutyPercent - p0.DutyPercent) * t, 0.0, 100.0);
            }
        }

        return Math.Clamp(ordered[count - 1].DutyPercent, 0.0, 100.0);
    }

    public double EvaluateNextDuty(FanCurveConfig config, double? currentTempC, double deltaSeconds)
    {
        lock (_gate)
        {
            if (config.Mode == FanControlMode.Fixed)
            {
                var fixedTarget = _safetyPolicy.ClampDuty(config.ControlId, config, config.FixedDutyPercent);
                _lastDutyPercent[config.ControlId] = fixedTarget;
                return fixedTarget;
            }

            if (!currentTempC.HasValue || double.IsNaN(currentTempC.Value))
            {
                var failSafe = _safetyPolicy.ClampDuty(config.ControlId, config, _safetyPolicy.GetFailSafeDuty(config));
                _lastDutyPercent[config.ControlId] = failSafe;
                return failSafe;
            }

            var rawTemp = currentTempC.Value;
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
            else if ((latched - rawTemp) >= Math.Max(0.0, config.HysteresisC))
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

            if (!_lastDutyPercent.TryGetValue(config.ControlId, out var prevDuty))
            {
                _lastDutyPercent[config.ControlId] = clampedTarget;
                return clampedTarget;
            }

            var dt = Math.Max(0.0, deltaSeconds);
            double nextDuty;
            if (clampedTarget > prevDuty)
            {
                var maxRise = Math.Max(0.1, config.StepUpPercentPerSec) * dt;
                nextDuty = Math.Min(clampedTarget, prevDuty + maxRise);
            }
            else
            {
                var maxDrop = Math.Max(0.1, config.StepDownPercentPerSec) * dt;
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

using System.Collections.Concurrent;
using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>
/// Read-only mathematics port of Raw Accel's Jump and Synchronous curves and the speed processor.
/// The processor accepts PRE-driver mouse deltas. Game telemetry is post-driver / game-observed and must not be fed
/// here as if it were physical input. Its purpose is formula validation, theoretical curve analysis, and future
/// use when a verified pre-driver stream is available.
/// </summary>
public static class RawAccelCurveMath
{
    const double TwoPi = 2.0 * Math.PI;
    const double TrendDampening = 0.75;
    const double InputTrendHalfLifeMs = 1.25;
    const double OutputTrendHalfLifeMs = 0.7;
    static readonly ConcurrentDictionary<(bool Gain, double Motivity, double Gamma, double SyncSpeed, double Smooth), RawAccelSyncAxis> SyncAxisCache = new();

    public readonly record struct AxisResult(string Mode, double InputSpeed, double CurveMultiplier,
        double RangeAdjustedMultiplier, bool Supported);

    public readonly record struct ProcessResult(
        double InputX,
        double InputY,
        double OutputX,
        double OutputY,
        double InputSpeed,
        double XMultiplier,
        double YMultiplier,
        double RangeWeight,
        double OutputDpiScale,
        bool Supported,
        string Status);

    /// <summary>
    /// Exact Raw Accel Jump curve from common/accel-jump.hpp.
    /// Input/output are the Jump X/Y values from "Cap / Jump"; output is a multiplier plateau.
    /// </summary>
    public static double EvaluateJump(double inputSpeed, double jumpInput, double jumpOutput, double smooth, bool gain)
    {
        ValidateFinite(inputSpeed, nameof(inputSpeed));
        ValidateFinite(jumpInput, nameof(jumpInput));
        ValidateFinite(jumpOutput, nameof(jumpOutput));
        ValidateFinite(smooth, nameof(smooth));
        if (inputSpeed < 0) throw new ArgumentOutOfRangeException(nameof(inputSpeed));
        if (jumpInput <= 0) throw new ArgumentOutOfRangeException(nameof(jumpInput));
        if (jumpOutput < 0) throw new ArgumentOutOfRangeException(nameof(jumpOutput));
        if (smooth < 0 || smooth > 1) throw new ArgumentOutOfRangeException(nameof(smooth));

        double step = jumpOutput - 1.0;
        double rateInverse = smooth * jumpInput;
        double smoothRate = rateInverse < 1.0 ? 0.0 : TwoPi / rateInverse;
        if (inputSpeed <= 0)
        {
            if (gain) return 1.0;
            if (smoothRate == 0) return 1.0;
        }

        double Decay(double x)
        {
            double exponent = smoothRate * (jumpInput - x);
            if (exponent > 700) return double.PositiveInfinity;
            if (exponent < -700) return 0;
            return Math.Exp(exponent);
        }

        double Smooth(double x)
        {
            double decay = Decay(x);
            if (double.IsPositiveInfinity(decay)) return 0;
            return step / (1.0 + decay);
        }

        double SmoothAntiDerivative(double x)
        {
            double decay = Decay(x);
            double logTerm = double.IsPositiveInfinity(decay) ? smoothRate * (jumpInput - x)
                : LogOnePlus(decay);
            return step * (x + logTerm / smoothRate);
        }

        // Raw Accel LEGACY mode is a sensitivity curve with an abrupt or smoothed step.
        if (!gain)
        {
            if (smoothRate == 0) return inputSpeed < jumpInput ? 1.0 : 1.0 + step;
            return 1.0 + Smooth(inputSpeed);
        }

        // Raw Accel GAIN mode integrates the sensitivity curve and divides by speed.
        if (inputSpeed <= 0) return 1.0;
        if (smoothRate != 0)
        {
            double c = -SmoothAntiDerivative(0);
            return 1.0 + (SmoothAntiDerivative(inputSpeed) + c) / inputSpeed;
        }
        if (inputSpeed < jumpInput) return 1.0;
        return 1.0 + step * (inputSpeed - jumpInput) / inputSpeed;
    }

    /// <summary>Exact Raw Accel Synchronous LEGACY activation from common/accel-synchronous.hpp.</summary>
    public static double EvaluateSynchronous(double inputSpeed, double motivity, double gamma,
        double syncSpeed, double smooth)
    {
        ValidateFinite(inputSpeed, nameof(inputSpeed));
        ValidateFinite(motivity, nameof(motivity));
        ValidateFinite(gamma, nameof(gamma));
        ValidateFinite(syncSpeed, nameof(syncSpeed));
        ValidateFinite(smooth, nameof(smooth));
        if (inputSpeed < 0) throw new ArgumentOutOfRangeException(nameof(inputSpeed));
        if (motivity <= 1) throw new ArgumentOutOfRangeException(nameof(motivity));
        if (gamma <= 0) throw new ArgumentOutOfRangeException(nameof(gamma));
        if (syncSpeed <= 0) throw new ArgumentOutOfRangeException(nameof(syncSpeed));
        if (smooth < 0 || smooth > 1) throw new ArgumentOutOfRangeException(nameof(smooth));

        double logMotivity = Math.Log(motivity);
        double gammaConstant = gamma / logMotivity;
        double sharpness = smooth == 0 ? 16.0 : 0.5 / smooth;
        double logSpace = gammaConstant * (Math.Log(Math.Max(inputSpeed, double.Epsilon)) - Math.Log(syncSpeed));

        if (sharpness >= 16)
        {
            if (logSpace < -1) return 1.0 / motivity;
            if (logSpace > 1) return motivity;
            return Math.Exp(logSpace * logMotivity);
        }

        if (Math.Abs(inputSpeed - syncSpeed) < 1e-12) return 1.0;
        double logDifference = Math.Log(Math.Max(inputSpeed, double.Epsilon)) - Math.Log(syncSpeed);
        if (logDifference > 0)
        {
            logSpace = gammaConstant * logDifference;
            double exponent = Math.Pow(Math.Tanh(Math.Pow(logSpace, sharpness)), 1.0 / sharpness);
            return Math.Exp(exponent * logMotivity);
        }

        logSpace = -gammaConstant * logDifference;
        double negativeExponent = -Math.Pow(Math.Tanh(Math.Pow(logSpace, sharpness)), 1.0 / sharpness);
        return Math.Exp(negativeExponent * logMotivity);
    }

    /// <summary>
    /// Exact Synchronous GAIN curve. Raw Accel integrates its LEGACY activation into a fixed logarithmic LUT
    /// (range {-3, 9, 8}) and linearly interpolates the integral before dividing by input speed.
    /// </summary>
    public static double EvaluateSynchronousGain(double inputSpeed, double motivity, double gamma,
        double syncSpeed, double smooth)
    {
        ValidateFinite(inputSpeed, nameof(inputSpeed));
        if (inputSpeed < 0) throw new ArgumentOutOfRangeException(nameof(inputSpeed));
        if (inputSpeed <= 0) return 0;

        const int start = -3, stop = 9, pointsPerOctave = 8;
        const double xStart = 0.125;
        var table = BuildSynchronousGainTable(motivity, gamma, syncSpeed, smooth);
        if (inputSpeed < xStart) return table[0] / xStart;

        int exponent = Math.Min((int)Math.Floor(Math.Log2(inputSpeed)), stop - 1);
        double indexFloat = pointsPerOctave *
            ((exponent - start) + (inputSpeed / Math.Pow(2, exponent) - 1.0));
        int index = Math.Clamp((int)Math.Floor(indexFloat), 0, table.Length - 2);
        double fraction = indexFloat - index;
        double integral = table[index] + (table[index + 1] - table[index]) * fraction;
        return integral / inputSpeed;
    }

    static double[] BuildSynchronousGainTable(double motivity, double gamma, double syncSpeed, double smooth)
    {
        const int start = -3, stop = 9, pointsPerOctave = 8;
        var table = new double[(stop - start) * pointsPerOctave + 1];
        double sum = 0, previous = 0;
        int n = 0;
        for (int exponent = start; exponent < stop; exponent++)
        {
            double expScale = Math.Pow(2, exponent) / pointsPerOctave;
            for (int i = 0; i < pointsPerOctave; i++)
            {
                double next = (i + pointsPerOctave) * expScale;
                double interval = (next - previous) / 2.0;
                // Keep the two evaluations / weights identical to Raw Accel's LUT builder.
                sum += EvaluateSynchronous(previous + interval, motivity, gamma, syncSpeed, smooth) * interval;
                sum += EvaluateSynchronous(previous + 2.0 * interval, motivity, gamma, syncSpeed, smooth) * interval;
                previous = next;
                table[n++] = sum;
            }
        }
        table[n] = sum;
        return table;
    }

    /// <summary>Evaluates a selected profile axis, including its Range weight. No stateful smoothing is applied here.</summary>
    public static AxisResult EvaluateAxis(RawAccelSettingsService.Profile profile, bool vertical,
        double domainWeightedInputSpeed, double rangeWeight)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ValidateFinite(domainWeightedInputSpeed, nameof(domainWeightedInputSpeed));
        ValidateFinite(rangeWeight, nameof(rangeWeight));
        if (domainWeightedInputSpeed < 0) throw new ArgumentOutOfRangeException(nameof(domainWeightedInputSpeed));

        var axis = vertical && profile.CombinedInput != true ? profile.Vertical : profile.Horizontal;
        string mode = (axis.Mode ?? "").Trim().ToLowerInvariant();
        double curve = mode switch
        {
            "noaccel" => 1.0,
            "jump" when axis.JumpInput is { } ji && axis.JumpOutput is { } jo =>
                EvaluateJump(domainWeightedInputSpeed, ji, jo, axis.Smooth ?? 0, axis.GainEnabled ?? true),
            "synchronous" when axis.Motivity is { } m && axis.Gamma is { } g && axis.SyncSpeed is { } ss =>
                GetSyncAxis(axis).EvaluateMultiplier(domainWeightedInputSpeed, rangeWeight),
            _ => double.NaN,
        };
        bool supported = double.IsFinite(curve);
        // Synchronous EvaluateMultiplier already includes Range Weight; Jump and No Accel need it applied here.
        double adjusted = mode == "synchronous" ? curve
            : supported ? 1.0 + (curve - 1.0) * rangeWeight : double.NaN;
        double rawCurve = mode == "synchronous" && supported
            ? GetSyncAxis(axis).EvaluateMultiplier(domainWeightedInputSpeed, 1.0)
            : curve;
        return new AxisResult(mode, domainWeightedInputSpeed, rawCurve, adjusted, supported);
    }

    static RawAccelSyncAxis GetSyncAxis(RawAccelSettingsService.Axis axis)
    {
        bool gain = axis.GainEnabled ?? true;
        double m = axis.Motivity ?? 1.5, g = axis.Gamma ?? 1, ss = axis.SyncSpeed ?? 5, smooth = axis.Smooth ?? 0;
        return SyncAxisCache.GetOrAdd((gain, m, g, ss, smooth),
            key => RawAccelSyncAxis.Create(key.Gain, key.Motivity, key.Gamma, key.SyncSpeed, key.Smooth));
    }

    /// <summary>
    /// Builds a stateful Raw Accel processor for pre-driver mouse counts. For each packet pass its dx/dy counts and
    /// elapsed packet interval in milliseconds. Use a fresh state at each device/session reset.
    /// </summary>
    public static Processor CreateProcessor(RawAccelSettingsService.Profile profile, double deviceDpi)
        => new(profile, deviceDpi);

    public sealed class Processor
    {
        readonly RawAccelSettingsService.Profile profile;
        readonly double dpiFactor;
        readonly bool whole;
        readonly LinearEmaState inputX, inputY, outputX, outputY;
        readonly SimpleEmaState scaleX, scaleY;

        internal Processor(RawAccelSettingsService.Profile p, double deviceDpi)
        {
            profile = p ?? throw new ArgumentNullException(nameof(p));
            if (!double.IsFinite(deviceDpi) || deviceDpi < 0) throw new ArgumentOutOfRangeException(nameof(deviceDpi));
            dpiFactor = deviceDpi > 0 ? 1000.0 / deviceDpi : 1.0;
            whole = p.CombinedInput ?? true;
            inputX = new LinearEmaState(p.InputHalfLifeMs ?? 0, InputTrendHalfLifeMs);
            inputY = new LinearEmaState(p.InputHalfLifeMs ?? 0, InputTrendHalfLifeMs);
            scaleX = new SimpleEmaState(p.ScaleHalfLifeMs ?? 0);
            scaleY = new SimpleEmaState(p.ScaleHalfLifeMs ?? 0);
            outputX = new LinearEmaState(p.OutputHalfLifeMs ?? 0, OutputTrendHalfLifeMs);
            outputY = new LinearEmaState(p.OutputHalfLifeMs ?? 0, OutputTrendHalfLifeMs);
        }

        public ProcessResult Process(double dxCounts, double dyCounts, double elapsedMs)
        {
            ValidateFinite(dxCounts, nameof(dxCounts));
            ValidateFinite(dyCounts, nameof(dyCounts));
            ValidateFinite(elapsedMs, nameof(elapsedMs));
            if (elapsedMs <= 0) throw new ArgumentOutOfRangeException(nameof(elapsedMs));

            double x = dxCounts, y = dyCounts;
            double rotation = (profile.RotationDegrees ?? 0) * Math.PI / 180.0;
            if (rotation != 0)
            {
                double c = Math.Cos(rotation), s = Math.Sin(rotation);
                (x, y) = (x * c - y * s, x * s + y * c);
            }

            // Reference angle is computed from the rotated input vector before Domain X/Y weighting.
            double referenceAngle = 0;
            if (y != 0)
            {
                referenceAngle = x == 0 ? Math.PI / 2.0 : Math.Atan(Math.Abs(y / x));
                double snap = Math.Max(0, profile.AngleSnappingDegrees ?? 0) * Math.PI / 180.0;
                if (snap > 0)
                {
                    if (referenceAngle > Math.PI / 2 - snap)
                    {
                        referenceAngle = Math.PI / 2;
                        y = Math.CopySign(Hypot(x, y), y);
                        x = 0;
                    }
                    else if (referenceAngle < snap)
                    {
                        referenceAngle = 0;
                        x = Math.CopySign(Hypot(x, y), x);
                        y = 0;
                    }
                }
            }

            double inputSpeed = Hypot(x, y) * dpiFactor / elapsedMs;
            if ((profile.InputSpeedCap ?? 0) > 0 && inputSpeed > 0)
            {
                double capped = Math.Min(inputSpeed, profile.InputSpeedCap!.Value);
                double ratio = capped / inputSpeed;
                x *= ratio;
                y *= ratio;
            }

            double scaleXWeight = profile.DomainX ?? 1;
            double scaleYWeight = profile.DomainY ?? 1;
            double vx = Math.Abs(x * dpiFactor / elapsedMs * scaleXWeight);
            double vy = Math.Abs(y * dpiFactor / elapsedMs * scaleYWeight);
            double outputScaleX, outputScaleY, multiplierX, multiplierY, usedSpeed, rangeWeight;

            if (!whole)
            {
                if ((profile.InputHalfLifeMs ?? 0) > 0)
                {
                    vx = inputX.Smooth(vx, elapsedMs);
                    vy = inputY.Smooth(vy, elapsedMs);
                }
                var rx = EvaluateAxis(profile, vertical: false, vx, profile.RangeX ?? 1);
                var ry = EvaluateAxis(profile, vertical: true, vy, profile.RangeY ?? 1);
                if (!rx.Supported || !ry.Supported)
                    return Unsupported(dxCounts, dyCounts, vx, rx, ry);

                multiplierX = rx.RangeAdjustedMultiplier;
                multiplierY = ry.RangeAdjustedMultiplier;
                outputScaleX = multiplierX;
                outputScaleY = multiplierY;
                if ((profile.ScaleHalfLifeMs ?? 0) > 0)
                {
                    outputScaleX = scaleX.Smooth(outputScaleX, elapsedMs);
                    outputScaleY = scaleY.Smooth(outputScaleY, elapsedMs);
                }

                x *= outputScaleX;
                y *= outputScaleY;
                if ((profile.OutputHalfLifeMs ?? 0) > 0)
                {
                    x = Math.CopySign(outputX.Smooth(Math.Abs(x), elapsedMs), x);
                    y = Math.CopySign(outputY.Smooth(Math.Abs(y), elapsedMs), y);
                }
                usedSpeed = Math.Max(vx, vy);
                rangeWeight = double.NaN;
            }
            else
            {
                double lp = profile.LpNorm ?? 2;
                usedSpeed = lp >= 16 ? Math.Max(vx, vy)
                    : Math.Abs(lp - 2) < 1e-12 ? Hypot(vx, vy)
                    : Math.Pow(Math.Pow(vx, lp) + Math.Pow(vy, lp), 1.0 / lp);
                if ((profile.InputHalfLifeMs ?? 0) > 0)
                    usedSpeed = inputX.Smooth(usedSpeed, elapsedMs);

                rangeWeight = (profile.RangeX ?? 1)
                    + (2.0 / Math.PI) * referenceAngle * ((profile.RangeY ?? 1) - (profile.RangeX ?? 1));
                var shared = EvaluateAxis(profile, vertical: false, usedSpeed, rangeWeight);
                if (!shared.Supported) return Unsupported(dxCounts, dyCounts, usedSpeed, shared, shared);
                multiplierX = multiplierY = shared.RangeAdjustedMultiplier;
                outputScaleX = outputScaleY = shared.RangeAdjustedMultiplier;
                if ((profile.ScaleHalfLifeMs ?? 0) > 0)
                    outputScaleX = outputScaleY = scaleX.Smooth(shared.RangeAdjustedMultiplier, elapsedMs);

                x *= outputScaleX;
                y *= outputScaleY;
                if ((profile.OutputHalfLifeMs ?? 0) > 0)
                {
                    double magnitude = Hypot(x, y);
                    if (magnitude > 0)
                    {
                        double smoothedMagnitude = outputX.Smooth(magnitude, elapsedMs);
                        double ratio = smoothedMagnitude / magnitude;
                        x *= ratio;
                        y *= ratio;
                    }
                }
            }

            // Raw Accel applies global output DPI, Y/X and directional ratios after all smoothing.
            double outputDpiScale = (profile.OutputDpi ?? 1000) / 1000.0 * dpiFactor;
            x *= outputDpiScale;
            y *= outputDpiScale * (profile.YxOutputDpiRatio ?? 1);
            if (x < 0) x *= profile.LrOutputDpiRatio ?? 1;
            if (y < 0) y *= profile.UdOutputDpiRatio ?? 1;
            return new ProcessResult(dxCounts, dyCounts, x, y, usedSpeed, multiplierX, multiplierY,
                rangeWeight, outputDpiScale, true, "Evaluated from caller-supplied pre-driver mouse counts.");
        }

        static ProcessResult Unsupported(double x, double y, double speed, AxisResult a, AxisResult b) =>
            new(x, y, double.NaN, double.NaN, speed, a.CurveMultiplier, b.CurveMultiplier,
                double.NaN, double.NaN, false, $"Unsupported Raw Accel curve mode: {a.Mode} / {b.Mode}.");
    }

    sealed class SimpleEmaState
    {
        readonly double windowCoefficient, cutoffCoefficient;
        double windowTotal, cutoffTotal;
        public SimpleEmaState(double halfLife)
        {
            windowCoefficient = halfLife > 0 ? Math.Pow(0.5, 1.0 / halfLife) : 0;
            cutoffCoefficient = 1.0 - Math.Sqrt(1.0 - windowCoefficient);
        }
        public double Smooth(double speed, double elapsedMs)
        {
            double a = 1.0 - Math.Pow(windowCoefficient, elapsedMs);
            double b = 1.0 - Math.Pow(cutoffCoefficient, elapsedMs);
            windowTotal += a * (speed - windowTotal);
            cutoffTotal += b * (speed - cutoffTotal);
            return Math.Min(windowTotal, cutoffTotal);
        }
    }

    sealed class LinearEmaState
    {
        readonly double windowCoefficient, cutoffCoefficient;
        readonly double windowTrendCoefficient, cutoffTrendCoefficient;
        double windowTotal, cutoffTotal, windowTrendTotal, cutoffTrendTotal;

        public LinearEmaState(double halfLife, double trendHalfLife)
        {
            windowCoefficient = halfLife > 0 ? Math.Pow(0.5, 1.0 / halfLife) : 0;
            windowTrendCoefficient = trendHalfLife > 0 ? Math.Pow(0.5, 1.0 / trendHalfLife) : 0;
            cutoffCoefficient = 1.0 - Math.Sqrt(1.0 - windowCoefficient);
            cutoffTrendCoefficient = 1.0 - Math.Sqrt(1.0 - windowTrendCoefficient);
        }

        public double Smooth(double speed, double elapsedMs)
        {
            double a = 1.0 - Math.Pow(windowCoefficient, elapsedMs);
            double b = 1.0 - Math.Pow(cutoffCoefficient, elapsedMs);
            double at = 1.0 - Math.Pow(windowTrendCoefficient, elapsedMs);
            double bt = 1.0 - Math.Pow(cutoffTrendCoefficient, elapsedMs);
            double oldWindow = windowTotal, oldCutoff = cutoffTotal;

            windowTrendTotal *= TrendDampening;
            cutoffTrendTotal *= TrendDampening;
            windowTotal += windowTrendTotal * elapsedMs;
            cutoffTotal += cutoffTrendTotal * elapsedMs;
            windowTotal += a * (speed - windowTotal);
            cutoffTotal += b * (speed - cutoffTotal);
            windowTotal = Math.Max(windowTotal, 0);
            cutoffTotal = Math.Max(cutoffTotal, 0);

            double windowTrend = elapsedMs > 0 ? (windowTotal - oldWindow) / elapsedMs : 0;
            double cutoffTrend = elapsedMs > 0 ? (cutoffTotal - oldCutoff) / elapsedMs : 0;
            windowTrendTotal += at * (windowTrend - windowTrendTotal);
            cutoffTrendTotal += bt * (cutoffTrend - cutoffTrendTotal);
            return Math.Min(windowTotal, cutoffTotal);
        }
    }

    static double LogOnePlus(double value) => value > 1e-8 ? Math.Log(1.0 + value) : value - value * value / 2.0;

    static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    static void ValidateFinite(double value, string name)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name, "Value must be finite.");
    }
}

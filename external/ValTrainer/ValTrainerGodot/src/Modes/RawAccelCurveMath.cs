using System.Collections.Concurrent;
using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>
/// Pure, read-only evaluation of theoretical Raw Accel curve multipliers. This class does not accept mouse deltas,
/// maintain an input-processing state, or produce transformed movement. Game-observed input belongs to telemetry only;
/// do not run these curve functions on the movement stream that already reached the game.
/// </summary>
public static class RawAccelCurveMath
{
    const double TwoPi = 2.0 * Math.PI;
    static readonly ConcurrentDictionary<(bool Gain, double Motivity, double Gamma, double SyncSpeed, double Smooth), RawAccelSyncAxis> SyncAxisCache = new();

    public readonly record struct AxisResult(string Mode, double InputSpeed, double CurveMultiplier,
        double RangeAdjustedMultiplier, bool Supported);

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

    static double LogOnePlus(double value) => value > 1e-8 ? Math.Log(1.0 + value) : value - value * value / 2.0;

    static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    static void ValidateFinite(double value, string name)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name, "Value must be finite.");
    }
}

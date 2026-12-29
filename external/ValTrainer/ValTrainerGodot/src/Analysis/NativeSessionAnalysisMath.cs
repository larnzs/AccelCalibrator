namespace ValTrainer.Analysis;

/// <summary>A measured, normalized per-axis response sample. Speed is observed game-input counts/second.</summary>
public readonly record struct NativeResponseObservation(double SpeedCountsPerSecond, double Gain);

public sealed class NativeResponseModelResult
{
    public int Samples { get; init; }
    public double? MinimumSpeed { get; init; }
    public double? MaximumSpeed { get; init; }
    public int DistinctLogSpeedBands { get; init; }
    public bool Sufficient { get; init; }
    public string PreferredModel { get; init; } = "insufficient_data";
    public double? ConstantBic { get; init; }
    public double? SmoothLogSpeedBic { get; init; }
    public double? SlopePerLogSpeed { get; init; }
    public double? MeanGain { get; init; }
}

/// <summary>
/// Pure mathematical helpers shared by the Native analyzer and CI checks.
/// These functions never read or write device input and never interact with Raw Accel.
/// </summary>
public static class NativeSessionAnalysisMath
{
    public const double DegreesPerCount = 0.07;

    public static double ExpectedDegreesPerCount(double sensitivity, double zoomMultiplier, double viewZoom)
    {
        if (!double.IsFinite(sensitivity) || sensitivity <= 0) return 0;
        double zoomScale = viewZoom > 1.0 && double.IsFinite(zoomMultiplier) && zoomMultiplier > 0
            ? zoomMultiplier / viewZoom
            : 1.0;
        return DegreesPerCount * sensitivity * zoomScale;
    }

    public static double WrapDegrees(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        degrees %= 360.0;
        if (degrees > 180.0) degrees -= 360.0;
        if (degrees < -180.0) degrees += 360.0;
        return degrees;
    }

    public static double? Pearson(IReadOnlyList<double> left, IReadOnlyList<double> right)
    {
        if (left.Count != right.Count || left.Count < 3) return null;
        double meanLeft = left.Average();
        double meanRight = right.Average();
        double covariance = 0, varianceLeft = 0, varianceRight = 0;
        for (int i = 0; i < left.Count; i++)
        {
            double x = left[i] - meanLeft;
            double y = right[i] - meanRight;
            covariance += x * y;
            varianceLeft += x * x;
            varianceRight += y * y;
        }
        double denominator = Math.Sqrt(varianceLeft * varianceRight);
        if (!double.IsFinite(denominator) || denominator <= 1e-12) return null;
        double value = covariance / denominator;
        return double.IsFinite(value) ? Math.Clamp(value, -1.0, 1.0) : null;
    }

    /// <summary>
    /// Compares a constant response against a descriptive linear trend over log observed game-input speed.
    /// This describes ValTrainer's applied-input-to-camera path only; it cannot identify a Raw Accel driver curve.
    /// </summary>
    public static NativeResponseModelResult FitResponse(IEnumerable<NativeResponseObservation> source)
    {
        var samples = source
            .Where(s => double.IsFinite(s.SpeedCountsPerSecond) && s.SpeedCountsPerSecond > 0
                     && double.IsFinite(s.Gain) && s.Gain >= 0)
            .ToArray();

        if (samples.Length == 0) return new NativeResponseModelResult();

        double[] x = samples.Select(s => Math.Log(s.SpeedCountsPerSecond)).ToArray();
        double[] y = samples.Select(s => s.Gain).ToArray();
        double minSpeed = samples.Min(s => s.SpeedCountsPerSecond);
        double maxSpeed = samples.Max(s => s.SpeedCountsPerSecond);
        int bands = x.Select(v => Math.Round(v, 1)).Distinct().Count();
        double meanX = x.Average();
        double meanY = y.Average();
        double sxx = 0, sxy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double dx = x[i] - meanX;
            sxx += dx * dx;
            sxy += dx * (y[i] - meanY);
        }

        double slope = sxx > 1e-12 ? sxy / sxx : 0;
        double intercept = meanY - slope * meanX;
        double constantSse = 0, smoothSse = 0;
        for (int i = 0; i < y.Length; i++)
        {
            double constantError = y[i] - meanY;
            double smoothError = y[i] - (intercept + slope * x[i]);
            constantSse += constantError * constantError;
            smoothSse += smoothError * smoothError;
        }

        double n = samples.Length;
        double constantBic = n * Math.Log(Math.Max(1e-12, constantSse / n)) + Math.Log(n);
        double smoothBic = n * Math.Log(Math.Max(1e-12, smoothSse / n)) + 2.0 * Math.Log(n);
        bool sufficient = samples.Length >= 20
            && maxSpeed / Math.Max(1e-9, minSpeed) >= 1.5
            && bands >= 6;

        return new NativeResponseModelResult
        {
            Samples = samples.Length,
            MinimumSpeed = minSpeed,
            MaximumSpeed = maxSpeed,
            DistinctLogSpeedBands = bands,
            Sufficient = sufficient,
            PreferredModel = !sufficient ? "insufficient_data"
                : smoothBic + 2.0 < constantBic ? "smooth_log_speed_trend" : "constant",
            ConstantBic = constantBic,
            SmoothLogSpeedBic = smoothBic,
            SlopePerLogSpeed = slope,
            MeanGain = meanY,
        };
    }
}

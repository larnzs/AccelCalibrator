namespace ValTrainer.Analysis;

/// <summary>
/// Time-weighted target-hitbox accuracy derived from the original Replay frame timeline.
/// A sample is on-target when the recorded aim-ray centre is inside the angular target radius.
/// This is not pixel overlap of the crosshair artwork, nor physical mouse / HID accuracy.
/// </summary>
public sealed class AimAccuracyReport
{
    public int SchemaVersion { get; set; } = 1;
    public string TaskKind { get; set; } = "target acquisition";
    public int FocusIntervals { get; set; }
    public int InvalidIntervals { get; set; }
    public float TargetObservedSeconds { get; set; }
    public float OnTargetSeconds { get; set; }
    public float? OnTargetTimePercent { get; set; }
    public float CenterHalfRadiusSeconds { get; set; }
    public float? CenterHalfRadiusTimePercent { get; set; }
    public float? MeanNormalizedTargetError { get; set; }
    public float? CenteringQualityPercent { get; set; }
    public float LongestOnTargetStreakSeconds { get; set; }
    public int Reacquisitions { get; set; }
    public int AcquiredTargets { get; set; }
    public float? MeanAcquisitionDelayMilliseconds { get; set; }
    public string MeasurementNote { get; set; } =
        "Time-weighted centre-ray inclusion in the recorded angular target hitbox. The visible crosshair lines / dot are not rasterized, and this does not measure physical hand input.";
}

/// <summary>Computes task-specific aim accuracy from valid same-target intervals in the saved frame timeline.</summary>
public static class AimAccuracyMetrics
{
    public static AimAccuracyReport Build(IReadOnlyList<RunMetricFrame> frames, string? mode)
    {
        ArgumentNullException.ThrowIfNull(frames);
        string normalizedMode = (mode ?? "").Trim().ToLowerInvariant();
        bool tracking = normalizedMode.Contains("tracking", StringComparison.Ordinal)
            || normalizedMode is "track" or "strafe_tracking";
        var report = new AimAccuracyReport
        {
            TaskKind = tracking ? "tracking pursuit" : "target acquisition",
        };
        if (frames.Count < 2) return report;

        double observed = 0, onTarget = 0, centre = 0, weightedError = 0, weightedCenterQuality = 0;
        double currentStreak = 0, longestStreak = 0;
        int reacquisitions = 0, acquisitions = 0, validIntervals = 0, invalidIntervals = 0;
        var acquisitionDelays = new List<double>();
        int segmentTarget = 0;
        double segmentStart = 0;
        bool everAcquired = false, previousIntervalOnTarget = false;

        for (int i = 1; i < frames.Count; i++)
        {
            var previous = frames[i - 1];
            var current = frames[i];
            bool previousValid = previous.FocusId != 0
                && previous.TargetErrorRadii is { } previousError
                && double.IsFinite(previousError) && previousError >= 0;
            bool currentValid = current.FocusId != 0
                && current.TargetErrorRadii is { } errorRadii
                && double.IsFinite(errorRadii) && errorRadii >= 0
                && float.IsFinite(current.T);
            if (!currentValid)
            {
                currentStreak = 0;
                segmentTarget = 0;
                everAcquired = false;
                previousIntervalOnTarget = false;
                continue;
            }

            if (!previousValid || previous.FocusId != current.FocusId)
            {
                currentStreak = 0;
                segmentTarget = current.FocusId;
                segmentStart = current.T;
                everAcquired = false;
                previousIntervalOnTarget = false;
                continue;
            }

            double dt = (double)current.T - previous.T;
            if (!double.IsFinite(dt) || dt <= 0.0001 || dt > 0.25)
            {
                invalidIntervals++;
                currentStreak = 0;
                segmentTarget = current.FocusId;
                segmentStart = current.T;
                previousIntervalOnTarget = false;
                continue;
            }

            validIntervals++;
            observed += dt;
            double ratio = current.TargetErrorRadii!.Value;
            bool on = ratio <= 1.0;
            bool centreOn = ratio <= 0.5;
            weightedError += ratio * dt;
            weightedCenterQuality += Math.Clamp(1.0 - ratio, 0.0, 1.0) * dt;

            if (on)
            {
                onTarget += dt;
                currentStreak += dt;
                longestStreak = Math.Max(longestStreak, currentStreak);
                if (!previousIntervalOnTarget)
                {
                    if (everAcquired) reacquisitions++;
                    else
                    {
                        acquisitions++;
                        acquisitionDelays.Add(Math.Max(0, current.T - segmentStart) * 1000.0);
                        everAcquired = true;
                    }
                }
            }
            else
            {
                currentStreak = 0;
            }

            if (centreOn) centre += dt;
            previousIntervalOnTarget = on;
        }

        report.FocusIntervals = validIntervals;
        report.InvalidIntervals = invalidIntervals;
        report.TargetObservedSeconds = (float)observed;
        report.OnTargetSeconds = (float)onTarget;
        report.OnTargetTimePercent = observed > 0 ? (float)(100.0 * onTarget / observed) : null;
        report.CenterHalfRadiusSeconds = (float)centre;
        report.CenterHalfRadiusTimePercent = observed > 0 ? (float)(100.0 * centre / observed) : null;
        report.MeanNormalizedTargetError = observed > 0 ? (float)(weightedError / observed) : null;
        report.CenteringQualityPercent = observed > 0 ? (float)(100.0 * weightedCenterQuality / observed) : null;
        report.LongestOnTargetStreakSeconds = (float)longestStreak;
        report.Reacquisitions = reacquisitions;
        report.AcquiredTargets = acquisitions;
        report.MeanAcquisitionDelayMilliseconds = acquisitionDelays.Count > 0
            ? (float)acquisitionDelays.Average() : null;
        return report;
    }
}

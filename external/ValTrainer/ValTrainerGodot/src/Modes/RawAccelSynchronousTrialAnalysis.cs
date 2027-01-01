using System;
using System.Collections.Generic;
using System.Linq;

namespace ValTrainer.Modes;

/// <summary>
/// A timestamped target-relative sample. Error components are angular degrees in the local yaw/pitch plane.
/// Applied input / HID counts are deliberately absent: this record describes observed game geometry only.
/// </summary>
public sealed record RawAccelSyncAimSample(
    int TargetId,
    string Task,
    double TimeSeconds,
    double ErrorYawDeg,
    double ErrorPitchDeg,
    double TargetRadiusDeg,
    double WorldDistance,
    double TargetAmplitudeDeg,
    string DistanceStratum,
    string SizeStratum,
    string AmplitudeStratum,
    string DirectionStratum,
    double TargetYawVelocityDegPerSecond = 0,
    double TargetPitchVelocityDegPerSecond = 0,
    double ViewYawDeg = 0,
    double ViewPitchDeg = 0,
    bool Clicked = false,
    bool? ColliderHit = null)
{
    public double RadialErrorDeg => Math.Sqrt(ErrorYawDeg * ErrorYawDeg + ErrorPitchDeg * ErrorPitchDeg);
    public double NormalizedError => TargetRadiusDeg > 0 ? RadialErrorDeg / TargetRadiusDeg : double.NaN;
    public double EdgeMarginDeg => TargetRadiusDeg - RadialErrorDeg;
    public bool AngularOnTarget => TargetRadiusDeg > 0 && RadialErrorDeg <= TargetRadiusDeg;
    public string StratumKey => string.Join("|", Task, DistanceStratum, SizeStratum, AmplitudeStratum, DirectionStratum);

    // Continuous Tracking cross-factor identity is separate from the discrete Flick/Micro OA72 fields.
    public string TrackingDesignId { get; init; } = "";
    public int TrackingDesignRowIndex { get; init; } = -1;
    public int TrackingPlannedDistanceLevel { get; init; } = -1;
    public int TrackingPlannedSpeedLevel { get; init; } = -1;
    public int TrackingPlannedReversalLevel { get; init; } = -1;
    public double? TrackingPlannedWorldDistance { get; init; }
    public double? TrackingPlannedAngularSpeed { get; init; }
    public double? TrackingPlannedReversalInterval { get; init; }
    public double? TrackingObservedTargetYawDeg { get; init; }
    public double? TrackingObservedTargetPitchDeg { get; init; }
}

public sealed record RawAccelSyncSpectrumBin(double FrequencyHz, double Power);

/// <summary>
/// Per-trial derived measurements. Null means that the measurement was not estimable; it is never replaced
/// with zero. Time values are relative to the first stimulus sample unless their name says otherwise.
/// </summary>
public sealed record RawAccelSyncTrialAnalysis
{
    public int SampleCount { get; init; }
    public int ValidSampleCount { get; init; }
    public int TimestampGapCount { get; init; }
    public double? ValidSampleRatio { get; init; }
    public double? NormalizedErrorMinimum { get; init; }
    public double? NormalizedErrorMedian { get; init; }
    public double? NormalizedErrorMean { get; init; }
    public double? NormalizedErrorRms { get; init; }
    public double? NormalizedErrorP95 { get; init; }
    public double? EdgeMarginMinimumDeg { get; init; }
    public double? EdgeMarginMedianDeg { get; init; }
    public double? EdgeMarginP95Deg { get; init; }
    public double? AngularOnTargetRatio { get; init; }
    public double? TotalOnTargetDwellMs { get; init; }
    public double? LongestOnTargetDwellMs { get; init; }
    public int TargetExitCount { get; init; }
    public int TargetReentryCount { get; init; }
    public double? FirstEntryTimeMs { get; init; }
    public double? FirstCentreCrossingTimeMs { get; init; }
    public double? MovementOnsetLatencyMs { get; init; }
    public double? MovementTimeToFirstEntryMs { get; init; }
    public double? StableAcquisitionTimeMs { get; init; }
    public double? TimeToStableFromOnsetMs { get; init; }
    public double? FirstEntryToStableMs { get; init; }
    public double? FirstEntryToClickMs { get; init; }
    public double? MovementTimeToClickMs { get; init; }
    public double? OnTargetDwellBeforeClickMs { get; init; }
    public double? TimeOutsideAfterFirstEntryMs { get; init; }
    public double? ClickNormalizedError { get; init; }
    public double? ClickEdgeMarginDeg { get; init; }
    public double? EndpointNormalizedError { get; init; }
    public double? EndpointAlongAxisResidualDeg { get; init; }
    public double? EndpointCrossTrackResidualDeg { get; init; }
    public double? AlongAxisOvershootDepthRadii { get; init; }
    public double? UndershootDepthRadii { get; init; }
    public double? CrossTrackMissRadii { get; init; }
    public int CentreCrossingCount { get; init; }
    public double? AngularPathLengthDeg { get; init; }
    public double? NetAngularDisplacementDeg { get; init; }
    public double? PathEfficiency { get; init; }
    public double? CrossTrackPathDeviationMeanDeg { get; init; }
    public double? PathCurvatureRadiansPerDeg { get; init; }
    public double? TargetProgressEfficiency { get; init; }
    public int CorrectionCount { get; init; }
    public int TaskAxisCrossingCount { get; init; }
    public int MovementDirectionChangeCount { get; init; }
    public int OrthogonalDirectionChangeCount { get; init; }
    public double? MovementVariabilityDeg { get; init; }
    public double? MovementErrorDeg { get; init; }
    public double? MovementOffsetDeg { get; init; }
    public double? PeakAngularSpeedDegPerSec { get; init; }
    public double? TimeToPeakAngularSpeedMs { get; init; }
    public double? BrakingOnsetMs { get; init; }
    public double? StoppingDistanceDeg { get; init; }
    public double? ClickSelectionCoordinateDeg { get; init; }
    public double? InitialAmplitudeDeg { get; init; }
    public double? WorldDistance { get; init; }
    public double? TargetRadiusDeg { get; init; }
    public string DistanceStratum { get; init; } = "";
    public string SizeStratum { get; init; } = "";
    public string AmplitudeStratum { get; init; } = "";
    public string DirectionStratum { get; init; } = "";
}

public sealed record RawAccelSyncTrackingAnalysis
{
    public RawAccelSyncTrialAnalysis Geometry { get; init; } = new();
    public double? JitterResidualRmsDeg { get; init; }
    public double? JitterResidualRmsRadii { get; init; }
    public double? JitterResidualP95Deg { get; init; }
    public double? JitterResidualP95Radii { get; init; }
    public double? SpectralSampleRateHz { get; init; }
    public double? DominantJitterFrequencyHz { get; init; }
    public double? TotalSpectralPower { get; init; }
    public bool SpectrumValid { get; init; }
    public string SpectrumStatus { get; init; } = "unavailable";
    public IReadOnlyList<RawAccelSyncSpectrumBin> Spectrum { get; init; } = Array.Empty<RawAccelSyncSpectrumBin>();
    public int TargetReversalCount { get; init; }
    public double? MedianReversalErrorBeforeRadii { get; init; }
    public double? MedianReversalErrorAfterRadii { get; init; }
    public double? MedianReversalOverrunRadii { get; init; }
    public double? MedianCrosshairResponseLagMs { get; init; }
    public double? MedianCrosshairResponseLeadMs { get; init; }
    public double? MedianReacquisitionAfterReversalMs { get; init; }
    public double? MedianStableReacquisitionAfterReversalMs { get; init; }
    public int StableReacquisitionCount { get; init; }
    public double JitterTrendWindowSeconds { get; init; }
}

/// <summary>
/// A complete discrete trial capture. Samples are preserved with the derived result so later analysis can be
/// corrected or extended without rerunning the player's session.
/// </summary>
public sealed record RawAccelSyncTrialCapture(
    string Task,
    int TargetId,
    bool Hit,
    string CompletionReason,
    double WorldDistance,
    double AngularRadiusDeg,
    double TargetAmplitudeDeg,
    string DistanceStratum,
    string SizeStratum,
    string AmplitudeStratum,
    string DirectionStratum,
    RawAccelSyncTrialAnalysis Analysis,
    IReadOnlyList<RawAccelSyncAimSample> Samples)
{
    public string StratumKey => string.Join("|", Task, DistanceStratum, SizeStratum, AmplitudeStratum, DirectionStratum);
    // Only compact in-memory review copies carry this projection. The on-disk
    // record keeps all samples for replay and independent re-analysis.
    internal double[]? ReviewErrors { get; init; }
    internal int ReviewSampleCount => ReviewErrors?.Length ?? Samples.Count;
    internal RawAccelSyncTrialCapture ForReview() => ReviewErrors != null ? this : this with
    {
        ReviewErrors = Samples.Select(x => x.NormalizedError).ToArray(),
        Samples = Array.Empty<RawAccelSyncAimSample>()
    };

    public string FittsSequenceKey => string.Join("|", Task, SizeStratum);

    // Versioned target-design identity is stored beside each discrete trial so histories can be
    // revalidated and analyzed without reconstructing the generator used at capture time.
    public string TargetDesignId { get; init; } = "";
    public int TargetDesignRowIndex { get; init; } = -1;
    public int PlannedDistanceLevel { get; init; } = -1;
    public int PlannedSizeLevel { get; init; } = -1;
    public int PlannedAmplitudeLevel { get; init; } = -1;
    public int PlannedDirectionLevel { get; init; } = -1;
    public string PlannedDistanceStratum { get; init; } = "";
    public string PlannedSizeStratum { get; init; } = "";
    public string PlannedAmplitudeStratum { get; init; } = "";
    public string PlannedDirectionStratum { get; init; } = "";
    public double? PlannedAmplitudeMinimumDeg { get; init; }
    public double? PlannedAmplitudeMaximumDeg { get; init; }
}

public sealed record RawAccelSyncFittsThroughput(
    string Task,
    string StratumKey,
    int SuccessfulSelections,
    double EffectiveAmplitudeDeg,
    double EffectiveTargetWidthDeg,
    double EffectiveIndexOfDifficultyBits,
    double MeanMovementTimeMs,
    double ThroughputBitsPerSecond);

public sealed record RawAccelSyncStratumSummary(
    string Task,
    string DistanceStratum,
    string SizeStratum,
    string AmplitudeStratum,
    string DirectionStratum,
    string SummaryDimension,
    string SummaryValue,
    int Trials,
    double? HitRate,
    double? MedianNormalizedError,
    double? P95NormalizedError,
    double? MedianFirstEntryMs,
    double? MedianStableAcquisitionMs,
    double? MedianOvershootDepthRadii,
    double? MedianUndershootDepthRadii);

/// <summary>
/// Shared target-relative analysis used by Flick, Micro and Tracking. It operates only on angular geometry
/// captured by the game and does not claim to measure physical mouse motion.
/// </summary>
public static class RawAccelSyncTrialAnalyzer
{
    public const double InitialJitterTrendWindowSeconds = 0.25;

    sealed record DwellSegment(double Start, double End)
    {
        public double Duration => Math.Max(0, End - Start);
    }

    public static RawAccelSyncTrialAnalysis AnalyzeDiscrete(
        IReadOnlyList<RawAccelSyncAimSample> samples,
        double? stableDwellSeconds)
    {
        return AnalyzeGeometry(samples, stableDwellSeconds);
    }

    public static RawAccelSyncTrackingAnalysis AnalyzeTracking(
        IReadOnlyList<RawAccelSyncAimSample> samples,
        double trendWindowSeconds = InitialJitterTrendWindowSeconds) =>
        AnalyzeTracking(samples, stableDwellSeconds: null, reacquisitionDwellSeconds: null, trendWindowSeconds);

    public static RawAccelSyncTrackingAnalysis AnalyzeTracking(
        IReadOnlyList<RawAccelSyncAimSample> samples,
        double? stableDwellSeconds,
        double? reacquisitionDwellSeconds,
        double trendWindowSeconds = InitialJitterTrendWindowSeconds)
    {
        var geometry = AnalyzeGeometry(samples, stableDwellSeconds);
        var ordered = Clean(samples, out int gaps, out double medianDt);
        if (ordered.Count < 120 || gaps > 3 || medianDt <= 0)
        {
            return new RawAccelSyncTrackingAnalysis
            {
                Geometry = geometry,
                SpectrumStatus = "insufficient samples or timestamp gaps",
                JitterTrendWindowSeconds = trendWindowSeconds,
            };
        }

        var residuals = BuildHighFrequencyResiduals(ordered, trendWindowSeconds);
        // Residuals are radial magnitudes of the two-dimensional target-relative yaw/pitch high-frequency vector.
        // They are game-observed angular error, not raw device or physical hand jitter.
        var residualMagnitudes = residuals;
        var normalizedResiduals = residuals.Select((v, i) =>
            v / Math.Max(ordered[i].TargetRadiusDeg, 1e-9)).ToArray();
        var jitterRmsDeg = Rms(residualMagnitudes);
        var jitterRmsRadii = Rms(normalizedResiduals);
        var jitterP95Deg = Percentile(residualMagnitudes, 0.95);
        var jitterP95Radii = Percentile(normalizedResiduals, 0.95);

        var spectrum = ComputeSpectrum(ordered, residuals, medianDt);
        var reversal = AnalyzeReversals(ordered, reacquisitionDwellSeconds, medianDt);

        return new RawAccelSyncTrackingAnalysis
        {
            Geometry = geometry,
            JitterResidualRmsDeg = jitterRmsDeg,
            JitterResidualRmsRadii = jitterRmsRadii,
            JitterResidualP95Deg = jitterP95Deg,
            JitterResidualP95Radii = jitterP95Radii,
            SpectralSampleRateHz = spectrum.SampleRateHz,
            DominantJitterFrequencyHz = spectrum.DominantFrequencyHz,
            TotalSpectralPower = spectrum.TotalPower,
            SpectrumValid = spectrum.Valid,
            SpectrumStatus = spectrum.Status,
            Spectrum = spectrum.Bins,
            TargetReversalCount = reversal.Count,
            MedianReversalErrorBeforeRadii = Median(reversal.Before),
            MedianReversalErrorAfterRadii = Median(reversal.After),
            MedianReversalOverrunRadii = Median(reversal.Overrun),
            MedianCrosshairResponseLagMs = Median(reversal.LagMs.Where(x => x >= 0).ToArray()),
            MedianCrosshairResponseLeadMs = Median(reversal.LagMs.Where(x => x < 0).Select(Math.Abs).ToArray()),
            MedianReacquisitionAfterReversalMs = Median(reversal.ReacquisitionEntryMs),
            MedianStableReacquisitionAfterReversalMs = Median(reversal.StableReacquisitionMs),
            StableReacquisitionCount = reversal.StableReacquisitionMs.Count,
            JitterTrendWindowSeconds = trendWindowSeconds,
        };
    }

    static RawAccelSyncTrialAnalysis AnalyzeGeometry(
        IReadOnlyList<RawAccelSyncAimSample> source,
        double? stableDwellSeconds)
    {
        var samples = Clean(source, out int gaps, out double medianDt);
        if (samples.Count < 2)
            return new RawAccelSyncTrialAnalysis
            {
                SampleCount = source?.Count ?? 0,
                ValidSampleCount = samples.Count,
                TimestampGapCount = gaps,
                ValidSampleRatio = source == null || source.Count == 0 ? 0 : (double)samples.Count / source.Count,
            };

        int n = samples.Count;
        var radial = samples.Select(x => x.NormalizedError).ToArray();
        var edge = samples.Select(x => x.EdgeMarginDeg).ToArray();
        var inside = samples.Select(x => x.AngularOnTarget).ToArray();
        var axis = ApproachAxis(samples[0]);
        var along = samples.Select(x => -(x.ErrorYawDeg * axis.X + x.ErrorPitchDeg * axis.Y)).ToArray();
        var cross = samples.Select(x => x.ErrorYawDeg * -axis.Y + x.ErrorPitchDeg * axis.X).ToArray();
        var angularSpeeds = new double[n];
        var alongSpeeds = new double[n];
        var crossSpeeds = new double[n];
        var pathLength = 0.0;
        var crossTrackAbs = new List<double>(n);
        var turns = 0.0;
        var movementDirectionChanges = 0;
        var orthogonalDirectionChanges = 0;
        var taskAxisCrossings = 0;
        var centreCrossings = 0;
        var beneficialSteps = 0;
        var meaningfulSteps = 0;

        for (int i = 0; i < n; i++)
        {
            crossTrackAbs.Add(Math.Abs(cross[i]));
            if (i == 0) continue;
            double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
            if (dt <= 0) continue;
            double dx = samples[i].ErrorYawDeg - samples[i - 1].ErrorYawDeg;
            double dy = samples[i].ErrorPitchDeg - samples[i - 1].ErrorPitchDeg;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            pathLength += distance;
            angularSpeeds[i] = distance / dt;
            alongSpeeds[i] = -(along[i] - along[i - 1]) / dt;
            crossSpeeds[i] = -(cross[i] - cross[i - 1]) / dt;
            if (radial[i] < radial[i - 1]) beneficialSteps++;
            meaningfulSteps++;
            if (along[i - 1] > 0 && along[i] <= 0 || along[i - 1] < 0 && along[i] >= 0) centreCrossings++;
            if (cross[i - 1] > 0 && cross[i] <= 0 || cross[i - 1] < 0 && cross[i] >= 0) taskAxisCrossings++;
            if (i > 1)
            {
                double ax = samples[i - 1].ErrorYawDeg - samples[i - 2].ErrorYawDeg;
                double ay = samples[i - 1].ErrorPitchDeg - samples[i - 2].ErrorPitchDeg;
                double bx = dx, by = dy;
                double denom = Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by);
                if (denom > 1e-8)
                    turns += Math.Acos(Math.Clamp((ax * bx + ay * by) / denom, -1, 1));
            }
        }

        double peakSpeed = angularSpeeds.Max();
        double onsetThreshold = EstimateOnsetThreshold(angularSpeeds);
        int onsetIndex = FindMovementOnset(angularSpeeds, onsetThreshold);
        double? onset = onsetIndex >= 0 ? samples[onsetIndex].TimeSeconds : null;
        var segments = BuildDwellSegments(samples, inside, medianDt);
        double totalDwell = segments.Sum(x => x.Duration);
        double longestDwell = segments.Count == 0 ? 0 : segments.Max(x => x.Duration);
        int entries = 0;
        int exits = 0;
        int reentries = 0;
        bool firstObservedAcquisition = inside[0];
        for (int i = 1; i < inside.Length; i++)
        {
            double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
            if (medianDt > 0 && dt > medianDt * 3.0)
            {
                // The first in-target sample after an unobserved interval is not a measured
                // boundary crossing. It can establish the first observed acquisition state,
                // but must not be counted as a re-entry.
                if (!firstObservedAcquisition && inside[i]) firstObservedAcquisition = true;
                continue;
            }
            if (!inside[i - 1] && inside[i])
            {
                entries++;
                if (firstObservedAcquisition) reentries++;
                else firstObservedAcquisition = true;
            }
            else if (inside[i - 1] && !inside[i]) exits++;
        }
        double? firstEntry = segments.Count > 0 ? segments[0].Start : null;
        double? stableAt = null;
        if (stableDwellSeconds is > 0 && double.IsFinite(stableDwellSeconds.Value))
        {
            var stableSegment = segments.FirstOrDefault(x => x.Duration >= stableDwellSeconds.Value);
            if (stableSegment != null) stableAt = stableSegment.Start + stableDwellSeconds.Value;
        }

        double? firstCentre = InterpolatedSignCrossing(samples, along, positiveToNegative: true);
        double maxOvershoot = 0;
        for (int i = 0; i < n; i++)
        {
            double radius = Math.Max(samples[i].TargetRadiusDeg, 1e-9);
            maxOvershoot = Math.Max(maxOvershoot, Math.Max(0, (-along[i] - radius) / radius));
        }
        double endpointAlong = along[^1];
        double endpointCross = cross[^1];
        double endpointRadius = Math.Max(samples[^1].TargetRadiusDeg, 1e-9);
        // Underreach is an endpoint / pre-entry state, not the initial distance at stimulus.
        double maxUndershoot = Math.Max(0, (endpointAlong - endpointRadius) / endpointRadius);
        int clickIndex = Array.FindLastIndex(samples.ToArray(), x => x.Clicked);
        int endpointIndex = clickIndex >= 0 ? clickIndex : n - 1;
        double endpointNorm = radial[endpointIndex];
        double endpointEdge = edge[endpointIndex];
        double radiusEnd = Math.Max(samples[endpointIndex].TargetRadiusDeg, 1e-9);
        double initialNorm = radial[0];
        double netDisplacement = Math.Sqrt(
            Math.Pow(samples[0].ErrorYawDeg - samples[^1].ErrorYawDeg, 2)
            + Math.Pow(samples[0].ErrorPitchDeg - samples[^1].ErrorPitchDeg, 2));
        double pathEfficiency = pathLength > 1e-9 ? Math.Clamp(netDisplacement / pathLength, 0, 1) : 0;
        double progressEfficiency = pathLength > 1e-9
            ? (initialNorm - radial[endpointIndex]) / (pathLength / radiusEnd) : 0;

        // The threshold is constant within a trace. Recomputing both peaks on
        // every frame made long high-refresh Tracking sessions quadratic.
        double alongThreshold = alongSpeeds.Select(Math.Abs).DefaultIfEmpty(0).Max() * 0.05;
        double crossThreshold = crossSpeeds.Select(Math.Abs).DefaultIfEmpty(0).Max() * 0.05;
        for (int i = 2; i < n; i++)
        {
            if (HasMeaningfulSignChange(alongSpeeds, i, alongThreshold)) movementDirectionChanges++;
            if (HasMeaningfulSignChange(crossSpeeds, i, crossThreshold)) orthogonalDirectionChanges++;
        }
        int corrections = movementDirectionChanges + orthogonalDirectionChanges;
        double? peakTime = null;
        int peakIndex = Array.IndexOf(angularSpeeds, peakSpeed);
        if (peakIndex >= 0) peakTime = (samples[peakIndex].TimeSeconds - (onset ?? samples[0].TimeSeconds)) * 1000;
        double? brakingTime = null;
        double? stoppingDistance = null;
        if (peakIndex >= 0 && peakSpeed > 0)
        {
            int sustained = 0;
            for (int i = peakIndex + 1; i < n; i++)
            {
                if (angularSpeeds[i] <= peakSpeed * 0.75) sustained++;
                else sustained = 0;
                if (sustained >= 3)
                {
                    int brakeStart = i - 2;
                    brakingTime = (samples[brakeStart].TimeSeconds - (onset ?? samples[0].TimeSeconds)) * 1000;
                    double remaining = 0;
                    for (int j = brakeStart + 1; j < n; j++)
                    {
                        double dt = samples[j].TimeSeconds - samples[j - 1].TimeSeconds;
                        remaining += angularSpeeds[j] * dt;
                    }
                    stoppingDistance = remaining;
                    break;
                }
            }
        }

        double onTargetRatio = totalDwell / Math.Max(samples[^1].TimeSeconds - samples[0].TimeSeconds, 1e-9);
        double? clickTime = clickIndex >= 0 ? samples[clickIndex].TimeSeconds : null;
        double? firstEntryMs = firstEntry is { } fe ? (fe - samples[0].TimeSeconds) * 1000 : null;
        double? movementOnsetMs = onset is { } on ? (on - samples[0].TimeSeconds) * 1000 : null;
        double? movementToEntry = onset is { } onsetT && firstEntry is { } entryT
            ? (entryT - onsetT) * 1000 : null;
        double? firstEntryToClick = firstEntry is { } entry && clickTime is { } click
            ? (click - entry) * 1000 : null;
        double? movementToClick = onset is { } onsetAtClick && clickTime is { } clickedAt
            ? (clickedAt - onsetAtClick) * 1000 : null;
        double? firstEntryToStable = firstEntry is { } first && stableAt is { } stable
            ? (stable - first) * 1000 : null;
        double? onsetToStable = onset is { } onsetValue && stableAt is { } stableValue
            ? (stableValue - onsetValue) * 1000 : null;
        double? onTargetBeforeClick = clickTime is { } c
            ? CalculateDwellUntil(samples, inside, c) * 1000 : null;
        double? outsideAfterEntry = firstEntry is { } f && clickTime is { } c2
            ? Math.Max(0, c2 - f - (onTargetBeforeClick ?? 0) / 1000) * 1000 : null;

        var movement = new List<double>();
        for (int i = 1; i < n; i++)
        {
            double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
            movement.Add(dt > 0 ? angularSpeeds[i] : 0);
        }
        double meanCross = cross.Average();
        double movementVariability = Math.Sqrt(cross.Select(x => (x - meanCross) * (x - meanCross)).Average());
        double correctionEfficiency = meaningfulSteps > 0 ? (double)beneficialSteps / meaningfulSteps : 0;

        return new RawAccelSyncTrialAnalysis
        {
            SampleCount = source?.Count ?? 0,
            ValidSampleCount = n,
            TimestampGapCount = gaps,
            ValidSampleRatio = source == null || source.Count == 0 ? 0 : (double)n / source.Count,
            NormalizedErrorMinimum = radial.Min(),
            NormalizedErrorMedian = Median(radial),
            NormalizedErrorMean = radial.Average(),
            NormalizedErrorRms = Rms(radial),
            NormalizedErrorP95 = Percentile(radial, 0.95),
            EdgeMarginMinimumDeg = edge.Min(),
            EdgeMarginMedianDeg = Median(edge),
            EdgeMarginP95Deg = Percentile(edge, 0.95),
            AngularOnTargetRatio = onTargetRatio,
            TotalOnTargetDwellMs = totalDwell * 1000,
            LongestOnTargetDwellMs = longestDwell * 1000,
            TargetExitCount = exits,
            TargetReentryCount = reentries,
            FirstEntryTimeMs = firstEntryMs,
            FirstCentreCrossingTimeMs = firstCentre is { } centre ? (centre - samples[0].TimeSeconds) * 1000 : null,
            MovementOnsetLatencyMs = movementOnsetMs,
            MovementTimeToFirstEntryMs = movementToEntry,
            StableAcquisitionTimeMs = stableAt is { } st ? (st - samples[0].TimeSeconds) * 1000 : null,
            TimeToStableFromOnsetMs = onsetToStable,
            FirstEntryToStableMs = firstEntryToStable,
            FirstEntryToClickMs = firstEntryToClick,
            MovementTimeToClickMs = movementToClick,
            OnTargetDwellBeforeClickMs = onTargetBeforeClick,
            TimeOutsideAfterFirstEntryMs = outsideAfterEntry,
            ClickNormalizedError = clickIndex >= 0 ? endpointNorm : null,
            ClickEdgeMarginDeg = clickIndex >= 0 ? endpointEdge : null,
            EndpointNormalizedError = endpointNorm,
            EndpointAlongAxisResidualDeg = endpointAlong,
            EndpointCrossTrackResidualDeg = endpointCross,
            AlongAxisOvershootDepthRadii = maxOvershoot,
            UndershootDepthRadii = maxUndershoot,
            CrossTrackMissRadii = Math.Abs(endpointCross) / radiusEnd,
            CentreCrossingCount = centreCrossings,
            AngularPathLengthDeg = pathLength,
            NetAngularDisplacementDeg = netDisplacement,
            PathEfficiency = pathEfficiency,
            CrossTrackPathDeviationMeanDeg = crossTrackAbs.Average(),
            PathCurvatureRadiansPerDeg = pathLength > 1e-9 ? turns / pathLength : 0,
            TargetProgressEfficiency = progressEfficiency,
            CorrectionCount = corrections,
            TaskAxisCrossingCount = taskAxisCrossings,
            MovementDirectionChangeCount = movementDirectionChanges,
            OrthogonalDirectionChangeCount = orthogonalDirectionChanges,
            MovementVariabilityDeg = movementVariability,
            MovementErrorDeg = crossTrackAbs.Average(),
            MovementOffsetDeg = meanCross,
            PeakAngularSpeedDegPerSec = peakSpeed,
            TimeToPeakAngularSpeedMs = peakTime,
            BrakingOnsetMs = brakingTime,
            StoppingDistanceDeg = stoppingDistance,
            // Signed terminal crosshair error projected onto the task axis, relative to target centre.
            // Do not add initial amplitude: that would contaminate endpoint spread with amplitude variation.
            ClickSelectionCoordinateDeg = clickIndex >= 0 ? -endpointAlong : null,
            InitialAmplitudeDeg = samples[0].TargetAmplitudeDeg,
            WorldDistance = samples[0].WorldDistance,
            TargetRadiusDeg = samples[0].TargetRadiusDeg,
            DistanceStratum = samples[0].DistanceStratum,
            SizeStratum = samples[0].SizeStratum,
            AmplitudeStratum = samples[0].AmplitudeStratum,
            DirectionStratum = samples[0].DirectionStratum,
        };
    }

    static List<RawAccelSyncAimSample> Clean(
        IReadOnlyList<RawAccelSyncAimSample> source, out int gaps, out double medianDt)
    {
        gaps = 0;
        medianDt = 0;
        if (source == null || source.Count == 0) return new List<RawAccelSyncAimSample>();
        var result = source.Where(x =>
                double.IsFinite(x.TimeSeconds)
                && double.IsFinite(x.ErrorYawDeg)
                && double.IsFinite(x.ErrorPitchDeg)
                && double.IsFinite(x.TargetRadiusDeg) && x.TargetRadiusDeg > 0)
            .OrderBy(x => x.TimeSeconds)
            .ToList();
        result = result.GroupBy(x => x.TimeSeconds).Select(x => x.Last()).OrderBy(x => x.TimeSeconds).ToList();
        if (result.Count < 2) return result;
        var dts = new List<double>();
        for (int i = 1; i < result.Count; i++)
        {
            double dt = result[i].TimeSeconds - result[i - 1].TimeSeconds;
            if (dt > 0)
            {
                dts.Add(dt);
                if (dt > 0.05) gaps++;
            }
        }
        medianDt = Median(dts) ?? 0;
        return result;
    }

    static List<DwellSegment> BuildDwellSegments(
        IReadOnlyList<RawAccelSyncAimSample> samples,
        IReadOnlyList<bool> inside,
        double medianDt)
    {
        var result = new List<DwellSegment>();
        if (samples.Count == 0 || samples.Count != inside.Count) return result;
        double maximumContinuousGap = medianDt > 0 && double.IsFinite(medianDt)
            ? medianDt * 3.0 : 0;
        double? start = inside[0] ? samples[0].TimeSeconds : null;
        for (int i = 1; i < samples.Count; i++)
        {
            bool wasInside = inside[i - 1], isInside = inside[i];
            double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
            // A missing observation breaks continuous dwell. Do not interpolate through an interval
            // that is materially longer than the local sampling cadence.
            if (maximumContinuousGap > 0 && dt > maximumContinuousGap)
            {
                if (wasInside && start is { } gapStart)
                    result.Add(new DwellSegment(gapStart, samples[i - 1].TimeSeconds));
                start = isInside ? samples[i].TimeSeconds : null;
                continue;
            }
            if (wasInside == isInside) continue;
            double n0 = samples[i - 1].NormalizedError;
            double n1 = samples[i].NormalizedError;
            double fraction = Math.Abs(n1 - n0) > 1e-9 ? Math.Clamp((1 - n0) / (n1 - n0), 0, 1) : 0.5;
            double crossing = samples[i - 1].TimeSeconds
                + dt * fraction;
            if (!wasInside && isInside) start = crossing;
            else if (wasInside && !isInside && start is { } begin)
            {
                result.Add(new DwellSegment(begin, crossing));
                start = null;
            }
        }
        if (start is { } finalStart)
            result.Add(new DwellSegment(finalStart, samples[^1].TimeSeconds));
        return result;
    }

    static double CalculateDwellUntil(
        IReadOnlyList<RawAccelSyncAimSample> samples, IReadOnlyList<bool> inside, double until)
    {
        var clipped = new List<RawAccelSyncAimSample>();
        for (int i = 0; i < samples.Count && samples[i].TimeSeconds <= until; i++)
            clipped.Add(samples[i]);
        if (clipped.Count == 0) return 0;
        if (clipped[^1].TimeSeconds < until)
            clipped.Add(clipped[^1] with { TimeSeconds = until });
        var clean = Clean(clipped, out _, out double medianDt);
        var flags = clean.Select(x => x.AngularOnTarget).ToArray();
        return clean.Count >= 2 ? BuildDwellSegments(clean, flags, medianDt).Sum(x => x.Duration) : 0;
    }

    static System.Numerics.Vector2 ApproachAxis(RawAccelSyncAimSample first)
    {
        double length = Math.Sqrt(first.ErrorYawDeg * first.ErrorYawDeg + first.ErrorPitchDeg * first.ErrorPitchDeg);
        if (length <= 1e-9) return System.Numerics.Vector2.Zero;
        return new System.Numerics.Vector2((float)(-first.ErrorYawDeg / length), (float)(-first.ErrorPitchDeg / length));
    }

    static double? InterpolatedSignCrossing(
        IReadOnlyList<RawAccelSyncAimSample> samples, IReadOnlyList<double> values, bool positiveToNegative)
    {
        for (int i = 1; i < values.Count; i++)
        {
            bool crossed = positiveToNegative
                ? values[i - 1] > 0 && values[i] <= 0
                : values[i - 1] < 0 && values[i] >= 0;
            if (!crossed) continue;
            double fraction = values[i - 1] / (values[i - 1] - values[i]);
            return samples[i - 1].TimeSeconds
                + (samples[i].TimeSeconds - samples[i - 1].TimeSeconds) * fraction;
        }
        return null;
    }

    static double EstimateOnsetThreshold(IReadOnlyList<double> speeds)
    {
        var positive = speeds.Where(x => double.IsFinite(x) && x > 0).OrderBy(x => x).ToArray();
        if (positive.Length == 0) return double.PositiveInfinity;
        double lowQuantile = Percentile(positive, 0.20);
        double peak = positive[^1];
        // Relative-to-peak threshold plus a low-speed noise floor; clamp prevents a uniform-speed
        // short path from producing a threshold above its own peak.
        return Math.Min(peak * 0.5, Math.Max(lowQuantile * 3, peak * 0.03));
    }

    static int FindMovementOnset(IReadOnlyList<double> speeds, double threshold)
    {
        for (int i = 1; i < speeds.Count; i++)
            if (speeds[i - 1] >= threshold && speeds[i] >= threshold)
                return i - 1;
        return -1;
    }

    static bool HasMeaningfulSignChange(IReadOnlyList<double> values, int index, double threshold)
    {
        int a = Math.Abs(values[index - 1]) >= threshold ? Math.Sign(values[index - 1]) : 0;
        int b = Math.Abs(values[index]) >= threshold ? Math.Sign(values[index]) : 0;
        return a != 0 && b != 0 && a != b;
    }

    static double[] BuildHighFrequencyResiduals(IReadOnlyList<RawAccelSyncAimSample> samples, double windowSeconds)
    {
        var result = new double[samples.Count];
        double half = Math.Max(0.05, windowSeconds / 2);
        int left = 0, right = 0;
        double sx = 0, sy = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            while (right < samples.Count && samples[right].TimeSeconds <= samples[i].TimeSeconds + half)
            {
                sx += samples[right].ErrorYawDeg;
                sy += samples[right++].ErrorPitchDeg;
            }
            while (left < right && samples[left].TimeSeconds < samples[i].TimeSeconds - half)
            {
                sx -= samples[left].ErrorYawDeg;
                sy -= samples[left++].ErrorPitchDeg;
            }
            int count = right - left;
            double trendX = count > 0 ? sx / count : samples[i].ErrorYawDeg;
            double trendY = count > 0 ? sy / count : samples[i].ErrorPitchDeg;
            double rx = samples[i].ErrorYawDeg - trendX;
            double ry = samples[i].ErrorPitchDeg - trendY;
            result[i] = Math.Sqrt(rx * rx + ry * ry);
        }
        return result;
    }

    static (bool Valid, string Status, double? SampleRateHz, double? DominantFrequencyHz,
        double? TotalPower, IReadOnlyList<RawAccelSyncSpectrumBin> Bins) ComputeSpectrum(
        IReadOnlyList<RawAccelSyncAimSample> samples, IReadOnlyList<double> residualMagnitude, double medianDt)
    {
        if (samples.Count < 120 || medianDt <= 0)
            return (false, "at least 120 valid samples required", null, null, null, Array.Empty<RawAccelSyncSpectrumBin>());
        double sampleRate = 1 / medianDt;
        if (sampleRate < 10)
            return (false, "sample rate is too low for a useful spectrum", sampleRate, null, null, Array.Empty<RawAccelSyncSpectrumBin>());
        double maxGap = 0;
        var intervals = new List<double>();
        for (int i = 1; i < samples.Count; i++)
        {
            double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
            intervals.Add(dt);
            maxGap = Math.Max(maxGap, dt);
        }
        double cv = StandardDeviation(intervals) / Math.Max(Median(intervals) ?? 0, 1e-9);
        if (maxGap > Math.Max(0.05, medianDt * 3) || cv > 0.25)
            return (false, "irregular timestamps or excessive gaps; spectrum withheld", sampleRate, null, null, Array.Empty<RawAccelSyncSpectrumBin>());

        int count = 1;
        while (count * 2 <= samples.Count) count *= 2;
        if (count < 128)
            return (false, "at least 128 uniformly sampled points required", sampleRate, null, null, Array.Empty<RawAccelSyncSpectrumBin>());
        var uniform = new double[count];
        double start = samples[0].TimeSeconds;
        for (int i = 0; i < count; i++)
        {
            double t = start + i * medianDt;
            uniform[i] = InterpolateResidual(samples, residualMagnitude, t);
        }
        double mean = uniform.Average();
        var real = new double[count];
        var imaginary = new double[count];
        for (int i = 0; i < count; i++)
        {
            double hann = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1));
            real[i] = (uniform[i] - mean) * hann;
        }
        Fft(real, imaginary);
        var bins = new List<RawAccelSyncSpectrumBin>();
        double total = 0, maxPower = double.NegativeInfinity, dominant = 0;
        for (int k = 1; k <= count / 2; k++)
        {
            double frequency = k * sampleRate / count;
            double power = (real[k] * real[k] + imaginary[k] * imaginary[k]) / ((double)count * count);
            bins.Add(new RawAccelSyncSpectrumBin(frequency, power));
            total += power;
            if (frequency >= 0.2 && power > maxPower)
            {
                maxPower = power;
                dominant = frequency;
            }
        }
        return (true, "valid uniformized one-sided spectrum; bands intentionally not pre-labelled", sampleRate,
            maxPower > double.NegativeInfinity ? dominant : null, total, bins);
    }

    static double InterpolateResidual(IReadOnlyList<RawAccelSyncAimSample> samples, IReadOnlyList<double> residuals, double t)
    {
        int lo = 0, hi = samples.Count - 1;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (samples[mid].TimeSeconds < t) lo = mid; else hi = mid;
        }
        double dt = samples[hi].TimeSeconds - samples[lo].TimeSeconds;
        if (dt <= 0) return residuals[lo];
        double f = Math.Clamp((t - samples[lo].TimeSeconds) / dt, 0, 1);
        return residuals[lo] + (residuals[hi] - residuals[lo]) * f;
    }

    static void Fft(double[] real, double[] imaginary)
    {
        int n = real.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2 * Math.PI / len;
            double wlenR = Math.Cos(angle), wlenI = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double wr = 1, wi = 0;
                for (int j = 0; j < len / 2; j++)
                {
                    int u = i + j, v = i + j + len / 2;
                    double vr = real[v] * wr - imaginary[v] * wi;
                    double vi = real[v] * wi + imaginary[v] * wr;
                    real[v] = real[u] - vr;
                    imaginary[v] = imaginary[u] - vi;
                    real[u] += vr;
                    imaginary[u] += vi;
                    double nextWr = wr * wlenR - wi * wlenI;
                    wi = wr * wlenI + wi * wlenR;
                    wr = nextWr;
                }
            }
        }
    }

    static (int Count, List<double> Before, List<double> After, List<double> Overrun,
        List<double> LagMs, List<double> ReacquisitionEntryMs, List<double> StableReacquisitionMs)
        AnalyzeReversals(
            IReadOnlyList<RawAccelSyncAimSample> samples,
            double? reacquisitionDwellSeconds,
            double medianDt)
    {
        var before = new List<double>();
        var after = new List<double>();
        var overrun = new List<double>();
        var lag = new List<double>();
        var reacquisitionEntry = new List<double>();
        var stableReacquisition = new List<double>();
        var dwellSegments = BuildDwellSegments(samples,
            samples.Select(x => x.AngularOnTarget).ToArray(), medianDt);
        int count = 0;

        // Treat yaw and pitch as separate reversal channels. This keeps a vertical reversal visible even
        // when yaw velocity is near zero; a 2-D target can reverse either component independently.
        AnalyzeAxis(
            x => x.TargetYawVelocityDegPerSecond,
            x => x.ViewYawDeg);
        AnalyzeAxis(
            x => x.TargetPitchVelocityDegPerSecond,
            x => x.ViewPitchDeg);

        return (count, before, after, overrun, lag, reacquisitionEntry, stableReacquisition);

        void AnalyzeAxis(
            Func<RawAccelSyncAimSample, double> targetVelocity,
            Func<RawAccelSyncAimSample, double> viewAngle)
        {
            var cameraVelocity = new double[samples.Count];
            for (int i = 1; i < samples.Count; i++)
            {
                double dt = samples[i].TimeSeconds - samples[i - 1].TimeSeconds;
                if (dt <= 0) continue;
                cameraVelocity[i] = ShortestAngleDelta(viewAngle(samples[i - 1]), viewAngle(samples[i])) / dt;
            }

            int previousIndex = -1;
            double previousVelocity = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                double velocity = targetVelocity(samples[i]);
                if (Math.Abs(velocity) < 1e-6) continue;
                if (previousIndex >= 0 && medianDt > 0
                    && samples[i].TimeSeconds - samples[previousIndex].TimeSeconds > medianDt * 3.0)
                {
                    // Do not infer a reversal across an interval whose intervening motion was unobserved.
                    previousIndex = i;
                    previousVelocity = velocity;
                    continue;
                }
                if (previousIndex >= 0 && Math.Sign(previousVelocity) != Math.Sign(velocity))
                {
                    count++;
                    // Interpolate between the nearest non-zero velocities. A zero-velocity sample at
                    // the turning point is skipped so one physical reversal is not counted twice.
                    double fraction = Math.Clamp(
                        previousVelocity / (previousVelocity - velocity), 0, 1);
                    double reversalTime = samples[previousIndex].TimeSeconds
                        + (samples[i].TimeSeconds - samples[previousIndex].TimeSeconds) * fraction;
                    double nextDirection = Math.Sign(velocity);
                    double beforeError = NearestNormalizedError(samples, reversalTime - 0.1);
                    double afterError = NearestNormalizedError(samples, reversalTime + 0.1);
                    if (double.IsFinite(beforeError)) before.Add(beforeError);
                    if (double.IsFinite(afterError)) after.Add(afterError);
                    double maxAfter = 0;
                    for (int j = i; j < samples.Count && samples[j].TimeSeconds <= reversalTime + 0.5; j++)
                        maxAfter = Math.Max(maxAfter, samples[j].NormalizedError);
                    overrun.Add(maxAfter);

                    // Reacquisition is meaningful only after an actual post-reversal exit. Being
                    // on-target at the reversal is not a zero-ms reacquisition event.
                    bool exitedAfterReversal = !samples[i].AngularOnTarget;
                    for (int j = i + 1; j < samples.Count && samples[j].TimeSeconds <= reversalTime + 2; j++)
                    {
                        if (!samples[j].AngularOnTarget)
                        {
                            exitedAfterReversal = true;
                            continue;
                        }
                        if (!exitedAfterReversal) continue;
                        var entrySegment = dwellSegments.FirstOrDefault(segment =>
                            segment.Start >= reversalTime && segment.Start <= samples[j].TimeSeconds
                            && segment.Duration > 0);
                        if (entrySegment == null) continue;
                        reacquisitionEntry.Add((entrySegment.Start - reversalTime) * 1000);
                        if (reacquisitionDwellSeconds is > 0 && double.IsFinite(reacquisitionDwellSeconds.Value))
                        {
                            // The first re-entry must occur in the existing two-second reversal window.
                            // Its stable dwell may finish later, provided the complete dwell is observed
                            // within this Tracking capture (the segment duration already enforces that).
                            var stableSegment = dwellSegments.FirstOrDefault(segment =>
                                segment.Start >= entrySegment.Start
                                && segment.Duration >= reacquisitionDwellSeconds.Value);
                            if (stableSegment != null)
                                stableReacquisition.Add(
                                    (stableSegment.Start + reacquisitionDwellSeconds.Value - reversalTime) * 1000);
                        }
                        break;
                    }

                    int responseIndex = -1;
                    double responseDistance = double.PositiveInfinity;
                    for (int j = 1; j < samples.Count; j++)
                    {
                        if (samples[j].TimeSeconds < reversalTime - 0.75 || samples[j].TimeSeconds > reversalTime + 1.5)
                            continue;
                        if (Math.Sign(cameraVelocity[j]) != nextDirection || Math.Abs(cameraVelocity[j]) < 0.2) continue;
                        double dist = Math.Abs(samples[j].TimeSeconds - reversalTime);
                        if (dist < responseDistance)
                        {
                            responseDistance = dist;
                            responseIndex = j;
                        }
                    }
                    if (responseIndex >= 0)
                        lag.Add((samples[responseIndex].TimeSeconds - reversalTime) * 1000);
                }
                previousIndex = i;
                previousVelocity = velocity;
            }
        }
    }

    static double NearestNormalizedError(IReadOnlyList<RawAccelSyncAimSample> samples, double time)
    {
        var nearest = samples.OrderBy(x => Math.Abs(x.TimeSeconds - time)).FirstOrDefault();
        return nearest?.NormalizedError ?? double.NaN;
    }

    static double ShortestAngleDelta(double from, double to)
    {
        double delta = (to - from) % 360.0;
        if (delta > 180) delta -= 360;
        if (delta < -180) delta += 360;
        return delta;
    }

    /// <summary>
    /// Fitts throughput is calculated over repeated comparable target conditions, never a single trial.
    /// Effective width follows We = 4.133 * SD(selection coordinate); at least five successful selections are required.
    /// </summary>
    public static IReadOnlyList<RawAccelSyncFittsThroughput> AnalyzeFittsSequences(
        IReadOnlyList<RawAccelSyncTrialCapture> captures,
        int minimumSuccessfulSelections = 5)
    {
        minimumSuccessfulSelections = Math.Clamp(minimumSuccessfulSelections, 5, 100);
        if (captures == null || captures.Count == 0) return Array.Empty<RawAccelSyncFittsThroughput>();
        var result = new List<RawAccelSyncFittsThroughput>();
        foreach (var group in captures
                     .Where(x => x.Hit
                         && x.Analysis.ClickSelectionCoordinateDeg is { } coordinate && double.IsFinite(coordinate)
                         && x.Analysis.MovementTimeToClickMs is > 0)
                     .GroupBy(x => x.FittsSequenceKey, StringComparer.Ordinal))
        {
            var trials = group.ToArray();
            if (trials.Length < minimumSuccessfulSelections) continue;
            double[] selections = trials.Select(x => x.Analysis.ClickSelectionCoordinateDeg!.Value).ToArray();
            double meanSelection = selections.Average();
            double sd = Math.Sqrt(selections.Sum(x => (x - meanSelection) * (x - meanSelection)) / (selections.Length - 1));
            double effectiveWidth = 4.133 * sd;
            double effectiveAmplitude = trials.Average(x => x.TargetAmplitudeDeg);
            double movementTimeMs = trials.Average(x => x.Analysis.MovementTimeToClickMs!.Value);
            if (!double.IsFinite(effectiveWidth) || effectiveWidth <= 1e-9
                || !double.IsFinite(effectiveAmplitude) || effectiveAmplitude <= 0
                || !double.IsFinite(movementTimeMs) || movementTimeMs <= 0) continue;
            double effectiveId = Math.Log2(effectiveAmplitude / effectiveWidth + 1);
            double throughput = effectiveId / (movementTimeMs / 1000.0);
            var first = trials[0];
            result.Add(new RawAccelSyncFittsThroughput(
                first.Task, group.Key, trials.Length, effectiveAmplitude, effectiveWidth,
                effectiveId, movementTimeMs, throughput));
        }
        return result;
    }

    public static IReadOnlyList<RawAccelSyncStratumSummary> SummarizeStrata(
        IReadOnlyList<RawAccelSyncTrialCapture> captures)
    {
        if (captures == null || captures.Count == 0) return Array.Empty<RawAccelSyncStratumSummary>();
        var dimensions = new (string Name, Func<RawAccelSyncTrialCapture, string> Select)[]
        {
            ("overall", _ => "all"),
            ("distance", x => x.DistanceStratum),
            ("angular size", x => x.SizeStratum),
            ("amplitude", x => x.AmplitudeStratum),
            ("direction", x => x.DirectionStratum),
        };
        var result = new List<RawAccelSyncStratumSummary>();
        foreach (var (dimension, selector) in dimensions)
        foreach (var group in captures.GroupBy(x => (x.Task, Value: selector(x))))
        {
            var trials = group.ToArray();
            var first = trials[0];
            var stable = trials.Select(x => x.Analysis.StableAcquisitionTimeMs)
                .Where(x => x.HasValue && double.IsFinite(x.Value)).Select(x => x!.Value).ToArray();
            var overshoot = trials.Select(x => x.Analysis.AlongAxisOvershootDepthRadii ?? 0).ToArray();
            var underreach = trials.Select(x => x.Analysis.UndershootDepthRadii ?? 0).ToArray();
            var allSampleErrors = trials.SelectMany(x => x.ReviewErrors ?? x.Samples.Select(s => s.NormalizedError)).ToArray();
            result.Add(new RawAccelSyncStratumSummary(
                first.Task,
                dimension == "distance" ? group.Key.Value : "all",
                dimension == "angular size" ? group.Key.Value : "all",
                dimension == "amplitude" ? group.Key.Value : "all",
                dimension == "direction" ? group.Key.Value : "all",
                dimension,
                group.Key.Value,
                trials.Length,
                trials.Length > 0 ? (double)trials.Count(x => x.Hit) / trials.Length : null,
                Median(trials.Select(x => x.Analysis.NormalizedErrorMedian ?? double.NaN)),
                allSampleErrors.Any(double.IsFinite) ? Percentile(allSampleErrors, 0.95) : null,
                Median(trials.Select(x => x.Analysis.FirstEntryTimeMs ?? double.NaN)),
                Median(stable),
                Median(overshoot),
                Median(underreach)));
        }
        return result;
    }

    internal static double? Median(IEnumerable<double> source)
    {
        if (source == null) return null;
        var values = source.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (values.Length == 0) return null;
        int m = values.Length / 2;
        return values.Length % 2 == 0 ? (values[m - 1] + values[m]) / 2 : values[m];
    }

    static double Rms(IEnumerable<double> source)
    {
        var a = source.Where(double.IsFinite).ToArray();
        return a.Length == 0 ? double.NaN : Math.Sqrt(a.Select(x => x * x).Average());
    }

    static double Percentile(IEnumerable<double> source, double p)
    {
        var a = source.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (a.Length == 0) return double.NaN;
        double position = Math.Clamp(p, 0, 1) * (a.Length - 1);
        int low = (int)Math.Floor(position), high = (int)Math.Ceiling(position);
        return a[low] + (a[high] - a[low]) * (position - low);
    }

    static double StandardDeviation(IReadOnlyList<double> source)
    {
        if (source.Count < 2) return 0;
        double mean = source.Average();
        return Math.Sqrt(source.Sum(x => (x - mean) * (x - mean)) / (source.Count - 1));
    }
}

/// <summary>
/// Uncertainty summaries use independent session/block observations, never per-frame samples as independent units.
/// A two-sided Student-t interval is withheld until at least three independent observations exist.
/// FamilywiseAlpha and SimultaneousComparisons identify the Bonferroni-adjusted coverage when a family is registered.
/// </summary>
public sealed record RawAccelSyncConfidenceInterval(
    int IndependentSessions,
    double Mean,
    double StandardDeviation,
    double StandardError,
    double LowerBound,
    double UpperBound,
    double FamilywiseAlpha = 0.05,
    int SimultaneousComparisons = 1)
{
    // Compatibility aliases for older UI/tests; bounds may be Bonferroni-adjusted beyond nominal 95%.
    public double Lower95 => LowerBound;
    public double Upper95 => UpperBound;
    public double ConfidenceLevel => 1.0 - FamilywiseAlpha;
}

public sealed record RawAccelSyncIndependentEffectSize(
    int BaselineSessions,
    int CandidateSessions,
    double BaselineMean,
    double CandidateMean,
    double PooledStandardDeviation,
    double CohenD);

public sealed record RawAccelSyncMeanDifferenceInterval(
    int BaselineSessions,
    int CandidateSessions,
    double CandidateMinusBaselineMean,
    double StandardError,
    double LowerBound,
    double UpperBound,
    double FamilywiseAlpha = 0.05,
    int SimultaneousComparisons = 1)
{
    public double Lower95 => LowerBound;
    public double Upper95 => UpperBound;
    public double ConfidenceLevel => 1.0 - FamilywiseAlpha;
}

public sealed record RawAccelSyncLinearContrastInterval(
    IReadOnlyList<int> CellSessions,
    double Estimate,
    double StandardError,
    double DegreesOfFreedom,
    double LowerBound,
    double UpperBound,
    double FamilywiseAlpha,
    int SimultaneousComparisons);

public static class RawAccelSyncStatistics
{
    static readonly double[] T975 = {
        double.NaN, 12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262,
        2.228, 2.201, 2.179, 2.160, 2.145, 2.131, 2.120, 2.110, 2.101, 2.093,
        2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056, 2.052, 2.048, 2.045, 2.042
    };

    public static RawAccelSyncConfidenceInterval? MeanConfidenceInterval(
        IEnumerable<double> independentSessionValues,
        double familywiseAlpha = 0.05,
        int simultaneousComparisons = 1)
    {
        if (!double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 1
            || simultaneousComparisons < 1)
            return null;
        var values = independentSessionValues.Where(double.IsFinite).ToArray();
        if (values.Length < 3) return null;
        double mean = values.Average();
        double sd = Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / (values.Length - 1));
        if (!double.IsFinite(sd) || sd <= 1e-12) return null;
        double se = sd / Math.Sqrt(values.Length);
        double tailProbability = 1.0 - familywiseAlpha / (2.0 * simultaneousComparisons);
        double critical = TCritical(values.Length - 1, tailProbability);
        if (!double.IsFinite(critical)) return null;
        return new RawAccelSyncConfidenceInterval(
            values.Length, mean, sd, se, mean - critical * se, mean + critical * se,
            familywiseAlpha, simultaneousComparisons);
    }

    /// <summary>
    /// Welch two-sample interval. familywiseAlpha and simultaneousComparisons provide a Bonferroni
    /// family-wise interval when several guardrails are checked together.
    /// </summary>
    public static RawAccelSyncMeanDifferenceInterval? IndependentMeanDifferenceConfidenceInterval(
        IReadOnlyList<double> baseline,
        IReadOnlyList<double> candidate,
        double familywiseAlpha = 0.05,
        int simultaneousComparisons = 1)
    {
        var b = baseline.Where(double.IsFinite).ToArray();
        var c = candidate.Where(double.IsFinite).ToArray();
        if (b.Length < 3 || c.Length < 3
            || !double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 1
            || simultaneousComparisons < 1)
            return null;

        double bm = b.Average(), cm = c.Average();
        double bVar = b.Sum(x => (x - bm) * (x - bm)) / (b.Length - 1);
        double cVar = c.Sum(x => (x - cm) * (x - cm)) / (c.Length - 1);
        double v1 = bVar / b.Length, v2 = cVar / c.Length;
        double se = Math.Sqrt(v1 + v2);
        if (!double.IsFinite(se) || se <= 1e-12) return null;

        double denominator = v1 * v1 / (b.Length - 1) + v2 * v2 / (c.Length - 1);
        double degreesFreedom = denominator > 0
            ? (v1 + v2) * (v1 + v2) / denominator
            : b.Length + c.Length - 2;
        double tailProbability = 1.0 - familywiseAlpha / (2.0 * simultaneousComparisons);
        double critical = TCritical(degreesFreedom, tailProbability);
        double difference = cm - bm;
        return new RawAccelSyncMeanDifferenceInterval(
            b.Length, c.Length, difference, se, difference - critical * se, difference + critical * se,
            familywiseAlpha, simultaneousComparisons);
    }

    /// <summary>
    /// Approximate balanced two-sample planning calculation. It requires the user's pre-registered
    /// smallest meaningful difference, pilot SD, alpha and power; no project defaults are invented.
    /// This normal approximation is a planning aid, not a substitute for a final design review.
    /// </summary>
    public static int? RequiredSessionsPerCondition(
        double pilotStandardDeviation,
        double smallestMeaningfulDifference,
        double familywiseAlpha,
        double targetPower,
        int simultaneousComparisons = 1)
    {
        if (!double.IsFinite(pilotStandardDeviation) || pilotStandardDeviation <= 0
            || !double.IsFinite(smallestMeaningfulDifference) || smallestMeaningfulDifference <= 0
            || !double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 1
            || !double.IsFinite(targetPower) || targetPower <= 0.5 || targetPower >= 1
            || simultaneousComparisons < 1)
            return null;

        double zAlpha = NormalQuantile(1.0 - familywiseAlpha / (2.0 * simultaneousComparisons));
        double zPower = NormalQuantile(targetPower);
        double raw = 2.0 * Math.Pow(zAlpha + zPower, 2)
            * pilotStandardDeviation * pilotStandardDeviation
            / (smallestMeaningfulDifference * smallestMeaningfulDifference);
        if (!double.IsFinite(raw) || raw > 1_000_000) return null;
        return Math.Max(3, (int)Math.Ceiling(raw));
    }

    /// <summary>
    /// Welch-Satterthwaite interval for a linear contrast of independent cell means.
    /// The caller supplies one independent-session value array per cell and fixed contrast weights.
    /// </summary>
    public static RawAccelSyncLinearContrastInterval? LinearContrastConfidenceInterval(
        IReadOnlyList<double[]> independentCellValues,
        IReadOnlyList<double> weights,
        double familywiseAlpha = 0.05,
        int simultaneousComparisons = 1)
    {
        if (independentCellValues == null || weights == null
            || independentCellValues.Count < 2 || independentCellValues.Count != weights.Count
            || !double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 1
            || simultaneousComparisons < 1
            || weights.Any(x => !double.IsFinite(x)))
            return null;

        var values = independentCellValues.Select(x => (x ?? Array.Empty<double>())
            .Where(double.IsFinite).ToArray()).ToArray();
        if (values.Any(x => x.Length < 3)) return null;

        double estimate = 0;
        double variance = 0;
        var varianceTerms = new double[values.Length];
        var counts = new int[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            int n = values[i].Length;
            counts[i] = n;
            double mean = values[i].Average();
            double sampleVariance = values[i].Sum(x => (x - mean) * (x - mean)) / (n - 1);
            double term = weights[i] * weights[i] * sampleVariance / n;
            estimate += weights[i] * mean;
            varianceTerms[i] = term;
            variance += term;
        }

        double denominator = 0;
        for (int i = 0; i < varianceTerms.Length; i++)
            denominator += varianceTerms[i] * varianceTerms[i] / (counts[i] - 1);
        if (!double.IsFinite(variance) || variance <= 1e-24
            || !double.IsFinite(denominator) || denominator <= 0)
            return null;

        double degreesFreedom = variance * variance / denominator;
        double standardError = Math.Sqrt(variance);
        double tail = 1.0 - familywiseAlpha / (2.0 * simultaneousComparisons);
        double critical = TCritical(degreesFreedom, tail);
        if (!double.IsFinite(degreesFreedom) || degreesFreedom <= 0 || !double.IsFinite(critical))
            return null;

        return new RawAccelSyncLinearContrastInterval(
            counts, estimate, standardError, degreesFreedom,
            estimate - critical * standardError, estimate + critical * standardError,
            familywiseAlpha, simultaneousComparisons);
    }

    static double TCritical(double degreesFreedom, double cumulativeProbability)
    {
        if (!double.IsFinite(degreesFreedom) || degreesFreedom <= 0.0
            || !double.IsFinite(cumulativeProbability) || cumulativeProbability <= 0.5
            || cumulativeProbability >= 1.0)
            return double.NaN;

        if (Math.Abs(cumulativeProbability - 0.975) < 1e-12
            && degreesFreedom <= T975.Length - 1)
        {
            if (degreesFreedom <= 1) return T975[1];
            int low = (int)Math.Floor(degreesFreedom);
            if (low >= T975.Length - 1) return T975[^1];
            double fraction = degreesFreedom - low;
            return T975[low] + (T975[low + 1] - T975[low]) * fraction;
        }

        double lowBound = 0.0, highBound = 1.0;
        while (StudentTCdf(highBound, degreesFreedom) < cumulativeProbability && highBound < 1e8)
            highBound *= 2.0;
        for (int i = 0; i < 100; i++)
        {
            double mid = (lowBound + highBound) * 0.5;
            if (StudentTCdf(mid, degreesFreedom) < cumulativeProbability) lowBound = mid;
            else highBound = mid;
        }
        return (lowBound + highBound) * 0.5;
    }

    static double StudentTCdf(double t, double degreesFreedom)
    {
        if (t == 0) return 0.5;
        double x = degreesFreedom / (degreesFreedom + t * t);
        double beta = RegularizedBeta(x, degreesFreedom * 0.5, 0.5);
        return t > 0 ? 1.0 - 0.5 * beta : 0.5 * beta;
    }

    static double RegularizedBeta(double x, double a, double b)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double factor = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b)
            + a * Math.Log(x) + b * Math.Log(1 - x));
        if (x < (a + 1) / (a + b + 2))
            return factor * BetaContinuedFraction(a, b, x) / a;
        return 1 - factor * BetaContinuedFraction(b, a, 1 - x) / b;
    }

    static double BetaContinuedFraction(double a, double b, double x)
    {
        const int maxIterations = 300;
        const double epsilon = 3e-14;
        const double minValue = 1e-300;
        double qab = a + b, qap = a + 1, qam = a - 1;
        double c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < minValue) d = minValue;
        d = 1 / d;
        double h = d;
        for (int m = 1; m <= maxIterations; m++)
        {
            int m2 = 2 * m;
            double aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d;
            if (Math.Abs(d) < minValue) d = minValue;
            c = 1 + aa / c;
            if (Math.Abs(c) < minValue) c = minValue;
            d = 1 / d;
            h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d;
            if (Math.Abs(d) < minValue) d = minValue;
            c = 1 + aa / c;
            if (Math.Abs(c) < minValue) c = minValue;
            d = 1 / d;
            double delta = d * c;
            h *= delta;
            if (Math.Abs(delta - 1) < epsilon) break;
        }
        return h;
    }

    static double LogGamma(double value)
    {
        double[] coefficients = {
            676.5203681218851, -1259.1392167224028, 771.32342877765313,
            -176.61502916214059, 12.507343278686905, -0.13857109526572012,
            9.9843695780195716e-6, 1.5056327351493116e-7
        };
        if (value < 0.5)
            return Math.Log(Math.PI) - Math.Log(Math.Sin(Math.PI * value)) - LogGamma(1 - value);
        value -= 1;
        double sum = 0.99999999999980993;
        for (int i = 0; i < coefficients.Length; i++)
            sum += coefficients[i] / (value + i + 1);
        double t = value + coefficients.Length - 0.5;
        return 0.5 * Math.Log(2 * Math.PI) + (value + 0.5) * Math.Log(t) - t + Math.Log(sum);
    }

    static double NormalQuantile(double p)
    {
        // Peter Acklam's inverse-normal approximation; only used by the approximate power-planning helper.
        if (p <= 0 || p >= 1) return double.NaN;
        const double plow = 0.02425, phigh = 1 - plow;
        double[] a = { -39.69683028665376, 220.9460984245205, -275.9285104469687,
            138.3577518672690, -30.66479806614716, 2.506628277459239 };
        double[] b = { -54.47609879822406, 161.5858368580409, -155.6989798598866,
            66.80131188771972, -13.28068155288572 };
        double[] c = { -0.007784894002430293, -0.3223964580411365, -2.400758277161838,
            -2.549732539343734, 4.374664141464968, 2.938163982698783 };
        double[] d = { 0.007784695709041462, 0.3224671290700398, 2.445134137142996, 3.754408661907416 };
        if (p < plow)
        {
            double q = Math.Sqrt(-2 * Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5])
                / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        if (p > phigh)
        {
            double q = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5])
                / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        double r = p - 0.5, s = r * r;
        return (((((a[0] * s + a[1]) * s + a[2]) * s + a[3]) * s + a[4]) * s + a[5]) * r
            / (((((b[0] * s + b[1]) * s + b[2]) * s + b[3]) * s + b[4]) * s + 1);
    }

    public static RawAccelSyncIndependentEffectSize? IndependentCohenD(
        IReadOnlyList<double> baseline, IReadOnlyList<double> candidate)
    {
        var b = baseline.Where(double.IsFinite).ToArray();
        var c = candidate.Where(double.IsFinite).ToArray();
        if (b.Length < 3 || c.Length < 3) return null;
        double bm = b.Average(), cm = c.Average();
        double bss = b.Sum(x => (x - bm) * (x - bm));
        double css = c.Sum(x => (x - cm) * (x - cm));
        int df = b.Length + c.Length - 2;
        double pooled = Math.Sqrt((bss + css) / df);
        if (!double.IsFinite(pooled) || pooled <= 1e-12) return null;
        return new RawAccelSyncIndependentEffectSize(b.Length, c.Length, bm, cm, pooled, (cm - bm) / pooled);
    }

    public static double? PairedStandardizedEffectSize(
        IReadOnlyList<double> baseline, IReadOnlyList<double> candidate)
    {
        if (baseline.Count != candidate.Count || baseline.Count < 3) return null;
        var differences = candidate.Zip(baseline, (c, b) => c - b).ToArray();
        double mean = differences.Average();
        double sd = Math.Sqrt(differences.Sum(x => (x - mean) * (x - mean)) / (differences.Length - 1));
        return sd > 1e-12 ? mean / sd : null;
    }
}

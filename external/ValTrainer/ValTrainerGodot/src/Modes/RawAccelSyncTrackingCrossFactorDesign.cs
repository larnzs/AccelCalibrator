using System;
using System.Collections.Generic;
using System.Linq;

namespace ValTrainer.Modes;

public enum RawAccelTrackingDirection { Horizontal, Vertical, DiagonalUp, DiagonalDown, BothAxes }

/// <summary>
/// Versioned 3×3×3 continuous Tracking trajectory design. It crosses world distance,
/// angular target speed and the time between direction reversals. Target angular radius is
/// held constant across distance levels. Sweep amplitude is derived from speed × reversal
/// interval and is not treated as a fourth independent factor.
/// </summary>
public static class RawAccelSyncTrackingCrossFactorDesign
{
    public const string DesignId = "tracking-3x3x3-v1";
    public const int Version = 1;
    public const int RowsPerSession = 27;
    public const double ScoredSecondsPerRow = 4.0;
    public const double TransitionSecondsPerRow = 0.5;
    public const double SegmentSeconds = ScoredSecondsPerRow + TransitionSecondsPerRow;
    public const double SessionDurationSeconds = RowsPerSession * SegmentSeconds;
    public const int ModelColumnCount = 19;

    // Rows 0..26 retain the original layout. Rows 27..53 repeat the same
    // condition table vertically. Historical single-direction groups keep their IDs.
    public static int RowCount(RawAccelTrackingDirection direction) =>
        direction == RawAccelTrackingDirection.BothAxes ? RowsPerSession * 2 : RowsPerSession;

    public static RawAccelTrackingDirection RowDirection(RawAccelTrackingDirection direction, int row) =>
        direction != RawAccelTrackingDirection.BothAxes ? direction
            : row < RowsPerSession ? RawAccelTrackingDirection.Horizontal : RawAccelTrackingDirection.Vertical;

    public static (double Yaw, double Pitch) DirectionVector(RawAccelTrackingDirection direction)
    {
        double diagonal = Math.Sqrt(0.5);
        return direction switch
        {
            RawAccelTrackingDirection.Horizontal => (1, 0),
            RawAccelTrackingDirection.Vertical => (0, 1),
            RawAccelTrackingDirection.DiagonalUp => (diagonal, diagonal),
            RawAccelTrackingDirection.DiagonalDown => (diagonal, -diagonal),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
    }

    static readonly double[] Distances = { 12.0, 18.0, 24.0 };
    static readonly double[] AngularSpeeds = { 4.0, 8.0, 12.0 };
    static readonly double[] ReversalIntervals = { 0.5, 0.75, 1.0 };
    static readonly string[] FactorNames = { "World distance", "Angular speed", "Reversal interval" };

    public sealed record Condition(
        int RowIndex,
        int DistanceLevel,
        int SpeedLevel,
        int ReversalLevel,
        double WorldDistance,
        double AngularSpeedDegPerSecond,
        double ReversalIntervalSeconds,
        double SweepAmplitudeDeg,
        double TargetRadiusWorld,
        double TargetAngularRadiusDeg);

    public sealed record CellSummary(
        int RowIndex,
        int DistanceLevel,
        int SpeedLevel,
        int ReversalLevel,
        double WorldDistance,
        double AngularSpeedDegPerSecond,
        double ReversalIntervalSeconds,
        double SweepAmplitudeDeg,
        double TargetAngularRadiusDeg,
        int SampleCount,
        int ReversalCount,
        double? NormalizedErrorRms,
        double? NormalizedErrorP95,
        double? JitterResidualRmsRadii,
        double? JitterResidualRmsDeg,
        double? JitterResidualP95Radii,
        double? JitterResidualP95Deg,
        double? ReversalErrorBeforeRadii,
        double? ReversalErrorAfterRadii,
        double? ReversalOverrunRadii,
        double? ResponseLagMs,
        double? ResponseLeadMs,
        double? ReacquisitionMs,
        double? StableReacquisitionMs,
        int StableReacquisitionCount);

    public sealed record ValidationResult(
        bool IsValid,
        IReadOnlyList<CellSummary> Cells,
        IReadOnlyList<string> Errors)
    {
        public string Status => IsValid
            ? $"PASS · {Cells.Count} Tracking conditions validated"
            : $"FAIL · {string.Join("; ", Errors.Take(4))}";
    }

    public sealed record InteractionSummary(
        string MetricKey,
        string MetricLabel,
        string Unit,
        string FactorA,
        string FactorB,
        int ValidSessions,
        double? MeanInteractionRms,
        double? MeanMaximumAbsoluteInteraction);

    sealed record MetricDefinition(
        string Key,
        string Label,
        string Unit,
        Func<CellSummary, double?> Select);

    static readonly MetricDefinition[] Metrics =
    {
        new("NormalizedErrorRms", "Tracking normalized-error RMS", "target radii",
            x => x.NormalizedErrorRms),
        new("NormalizedErrorP95", "Tracking normalized-error P95", "target radii",
            x => x.NormalizedErrorP95),
        new("JitterResidualRmsRadii", "Tracking high-frequency jitter residual RMS", "target radii",
            x => x.JitterResidualRmsRadii),
        new("ReversalOverrun", "Median reversal overrun", "target radii",
            x => x.ReversalOverrunRadii),
        new("ResponseLag", "Median crosshair response lag", "ms",
            x => x.ResponseLagMs),
    };

    static readonly (int A, int B)[] FactorPairs = { (0, 1), (0, 2), (1, 2) };

    internal static IEnumerable<RawAccelSyncCrossFactorPowerPlanning.EndpointDefinition> PowerEndpoints =>
        from metric in Metrics
        from pair in FactorPairs
        let first = FactorNames[pair.A]
        let second = FactorNames[pair.B]
        select new RawAccelSyncCrossFactorPowerPlanning.EndpointDefinition(
            RawAccelSyncCrossFactorPowerPlanning.BuildMetricKey("Tracking", metric.Key, first, second),
            "Tracking", metric.Key, first, second, metric.Unit);

    internal static IEnumerable<RawAccelSyncCrossFactorDesign.SessionInteractionValue> SessionValues(
        IEnumerable<RawAccelSyncSettingsRunRecord> runs)
    {
        foreach (var run in runs.Where(HasValidCells))
        foreach (var metric in Metrics)
        foreach (var pair in FactorPairs)
        {
            var result = ComputeInteraction(run.TrackingCrossFactorCells!, metric, pair);
            if (result is not { } value) continue;
            string first = FactorNames[pair.A], second = FactorNames[pair.B];
            yield return new RawAccelSyncCrossFactorDesign.SessionInteractionValue(
                run.RunId, run.CandidateId, run.IsBaseline,
                RawAccelSyncCrossFactorPowerPlanning.BuildMetricKey("Tracking", metric.Key, first, second),
                "Tracking", metric.Label, first, second, value.Rms, value.MaximumAbsolute);
        }
    }

    public static IReadOnlyList<Condition> Build(double referenceAngularRadiusDeg)
    {
        if (!double.IsFinite(referenceAngularRadiusDeg) || referenceAngularRadiusDeg <= 0
            || referenceAngularRadiusDeg >= 45)
            throw new ArgumentOutOfRangeException(nameof(referenceAngularRadiusDeg));

        double tangent = Math.Tan(referenceAngularRadiusDeg * Math.PI / 180.0);
        var rows = new List<Condition>(RowsPerSession);
        int index = 0;
        for (int distance = 0; distance < 3; distance++)
        for (int speed = 0; speed < 3; speed++)
        for (int reversal = 0; reversal < 3; reversal++)
        {
            double d = Distances[distance];
            double v = AngularSpeeds[speed];
            double interval = ReversalIntervals[reversal];
            rows.Add(new Condition(
                index++, distance, speed, reversal, d, v, interval,
                v * interval, tangent * d, referenceAngularRadiusDeg));
        }
        return rows;
    }

    public static IReadOnlyList<Condition> BuildSequence(
        double referenceAngularRadiusDeg,
        Random random, RawAccelTrackingDirection direction = RawAccelTrackingDirection.Horizontal)
    {
        if (random == null) throw new ArgumentNullException(nameof(random));
        var rows = Build(referenceAngularRadiusDeg).ToArray();
        for (int i = rows.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (rows[i], rows[j]) = (rows[j], rows[i]);
        }
        if (direction != RawAccelTrackingDirection.BothAxes) return rows;
        // Match conditions across axes and alternate which axis leads each pair.
        bool yFirst = random.Next(2) == 0;
        return rows.SelectMany((row, i) =>
        {
            var vertical = row with { RowIndex = row.RowIndex + RowsPerSession };
            return (i % 2 == 0) == yFirst ? new[] { vertical, row } : new[] { row, vertical };
        }).ToArray();
    }

    public static bool ValidateDesign(out string reason)
    {
        reason = "";
        double referenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var rows = Build(referenceRadius);
        if (rows.Count != RowsPerSession || rows.Select(x => x.RowIndex).Distinct().Count() != RowsPerSession)
        {
            reason = "Tracking design must contain 27 unique condition rows.";
            return false;
        }

        foreach (var row in rows)
        {
            if (Math.Abs(row.SweepAmplitudeDeg
                    - row.AngularSpeedDegPerSecond * row.ReversalIntervalSeconds) > 1e-9
                || !(row.WorldDistance > 0) || !(row.TargetRadiusWorld > 0)
                || Math.Abs(row.TargetAngularRadiusDeg - referenceRadius) > 1e-9)
            {
                reason = "A Tracking row has inconsistent derived sweep amplitude or target geometry.";
                return false;
            }
        }

        // Treatment-coded intercept + three 2-df main effects + three 4-df pair interactions.
        var matrix = BuildModelMatrix(rows);
        if (MatrixRank(matrix) != ModelColumnCount)
        {
            reason = "The Tracking main-effect + pairwise model is aliased (expected rank 19).";
            return false;
        }

        foreach (var pair in new[] { (0, 1), (0, 2), (1, 2) })
        {
            var pairCounts = rows.GroupBy(x => (Level(x, pair.Item1), Level(x, pair.Item2)))
                .Select(x => x.Count()).ToArray();
            if (pairCounts.Length != 9 || pairCounts.Any(x => x != 3))
            {
                reason = "A Tracking factor-pair cross-product is incomplete or unbalanced.";
                return false;
            }
        }
        return true;
    }

    public static ValidationResult ValidateAndSummarize(
        IReadOnlyList<RawAccelSyncAimSample>? samples,
        IReadOnlyList<Condition>? sequence,
        double? stableReacquisitionDwellSeconds = null,
        double? reacquisitionDwellSeconds = null,
        RawAccelTrackingDirection direction = RawAccelTrackingDirection.Horizontal)
    {
        if (!Enum.IsDefined(direction))
            return new(false, Array.Empty<CellSummary>(), new[] { "Unknown tracking direction." });
        int expectedRows = RowCount(direction);
        var errors = new List<string>();
        if (sequence == null || sequence.Count != expectedRows || sequence.Any(x => x == null))
            return new(false, Array.Empty<CellSummary>(), new[] { "The planned Tracking sequence must contain the registered number of rows." });
        if (sequence.Select(x => x.RowIndex).Distinct().Count() != expectedRows)
            return new(false, Array.Empty<CellSummary>(), new[] { "The Tracking sequence has duplicate row identities." });
        if (!ValidateDesign(out string designError))
            return new(false, Array.Empty<CellSummary>(), new[] { designError });

        double canonicalRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        if (!double.IsFinite(sequence[0].TargetAngularRadiusDeg)
            || Math.Abs(sequence[0].TargetAngularRadiusDeg - canonicalRadius) > 1e-4)
            return new(false, Array.Empty<CellSummary>(), new[] { "The Tracking target angular radius differs from the registered anchor." });
        var expectedByIndex = Build(sequence[0].TargetAngularRadiusDeg).ToDictionary(x => x.RowIndex);
        if (direction == RawAccelTrackingDirection.BothAxes)
            foreach (var row in expectedByIndex.Values.ToArray())
                expectedByIndex.Add(row.RowIndex + RowsPerSession, row with { RowIndex = row.RowIndex + RowsPerSession });
        var sequenceSlotByRow = sequence.Select((condition, slot) => (condition.RowIndex, slot))
            .ToDictionary(x => x.RowIndex, x => x.slot);
        if (samples == null || samples.Count == 0
            || samples.Any(x => x == null || x.Task != "Tracking" || x.TrackingDesignRowIndex < 0
                || !double.IsFinite(x.TimeSeconds) || !double.IsFinite(x.NormalizedError)
                || !double.IsFinite(x.ViewYawDeg) || !double.IsFinite(x.ViewPitchDeg)
                || (x.TrackingObservedTargetPitchDeg.HasValue && !double.IsFinite(x.TrackingObservedTargetPitchDeg.Value)))
            || samples.Zip(samples.Skip(1), (previous, next) => next.TimeSeconds <= previous.TimeSeconds).Any(x => x))
            return new(false, Array.Empty<CellSummary>(), new[] { "Tracking requires finite samples in strictly increasing capture order." });
        var observed = samples
            .GroupBy(x => x.TrackingDesignRowIndex)
            .ToDictionary(x => x.Key, x => x.ToArray());
        if (observed.Count != expectedRows)
            errors.Add($"Only {observed.Count}/{expectedRows} planned Tracking segments contain samples.");

        var summaries = new List<CellSummary>(expectedRows);
        foreach (var condition in sequence)
        {
            if (!expectedByIndex.TryGetValue(condition.RowIndex, out var expected)
                || condition != expected)
            {
                errors.Add($"Tracking row {condition.RowIndex} does not match the registered condition table.");
                continue;
            }
            if (!observed.TryGetValue(condition.RowIndex, out var rowSamples))
            {
                errors.Add($"Tracking row {condition.RowIndex} is missing.");
                continue;
            }

            var (yawUnit, pitchUnit) = DirectionVector(RowDirection(direction, condition.RowIndex));
            bool identityValid = rowSamples.All(x =>
                x.TrackingDesignId == DesignId
                && x.TrackingDesignRowIndex == condition.RowIndex
                && x.TrackingPlannedDistanceLevel == condition.DistanceLevel
                && x.TrackingPlannedSpeedLevel == condition.SpeedLevel
                && x.TrackingPlannedReversalLevel == condition.ReversalLevel
                && x.TrackingPlannedWorldDistance is { } d && Math.Abs(d - condition.WorldDistance) < 0.01
                && x.TrackingPlannedAngularSpeed is { } v && Math.Abs(v - condition.AngularSpeedDegPerSecond) < 0.01
                && x.TrackingPlannedReversalInterval is { } interval && Math.Abs(interval - condition.ReversalIntervalSeconds) < 1e-6
                && Math.Abs(x.WorldDistance - condition.WorldDistance) < 0.05
                && Math.Abs(x.TargetRadiusDeg - condition.TargetAngularRadiusDeg) < 0.05
                && Math.Abs(x.TargetAmplitudeDeg - condition.SweepAmplitudeDeg) < 0.1
                && x.TrackingObservedTargetYawDeg is { } targetYaw && double.IsFinite(targetYaw)
                && (pitchUnit == 0 || x.TrackingObservedTargetPitchDeg is { } pitch && double.IsFinite(pitch))
                && Math.Abs(x.TargetYawVelocityDegPerSecond * pitchUnit - x.TargetPitchVelocityDegPerSecond * yawUnit) < 0.01
                && Math.Abs(Math.Abs(x.TargetYawVelocityDegPerSecond * yawUnit
                    + x.TargetPitchVelocityDegPerSecond * pitchUnit) - condition.AngularSpeedDegPerSecond) < 0.1);
            if (!identityValid)
            {
                errors.Add($"Tracking row {condition.RowIndex} has a planned/observed geometry or velocity mismatch.");
                continue;
            }
            int expectedSlot = sequenceSlotByRow[condition.RowIndex];
            double expectedSegmentStart = expectedSlot * SegmentSeconds + TransitionSecondsPerRow;
            double expectedSegmentEnd = (expectedSlot + 1) * SegmentSeconds;
            if (rowSamples.Any(x => x.TimeSeconds < expectedSegmentStart - 0.05
                || x.TimeSeconds > expectedSegmentEnd + 0.05))
            {
                errors.Add($"Tracking row {condition.RowIndex} samples do not belong to its registered sequence slot.");
                continue;
            }

            const int minimumSamplesPerRow = 120;
            if (rowSamples.Length < minimumSamplesPerRow)
            {
                errors.Add($"Tracking row {condition.RowIndex} has only {rowSamples.Length}/{minimumSamplesPerRow} scored samples.");
                continue;
            }
            double[] intervals = rowSamples.Zip(rowSamples.Skip(1),
                    (a, b) => b.TimeSeconds - a.TimeSeconds)
                .Where(x => double.IsFinite(x) && x > 0).ToArray();
            if (intervals.Length != rowSamples.Length - 1)
            {
                errors.Add($"Tracking row {condition.RowIndex} has non-monotonic or duplicate timestamps.");
                continue;
            }
            double medianInterval = Median(intervals);
            double maximumGap = Math.Max(0.05, medianInterval * 3.0);
            if (!double.IsFinite(medianInterval) || intervals.Any(x => x > maximumGap)
                || rowSamples[0].TimeSeconds - expectedSegmentStart > maximumGap
                || expectedSegmentEnd - rowSamples[^1].TimeSeconds > maximumGap)
            {
                errors.Add($"Tracking row {condition.RowIndex} contains a scored-sample gap beyond the integrity limit.");
                continue;
            }
            // Resolve the observed motion along the registered yaw/pitch axis. Keep the
            // orthogonal error for radial accuracy, and count one reversal per diagonal turn.
            double originYaw = rowSamples[0].TrackingObservedTargetYawDeg!.Value;
            double originPitch = rowSamples[0].TrackingObservedTargetPitchDeg ?? 0;
            double Along(RawAccelSyncAimSample sample) =>
                (sample.TrackingObservedTargetYawDeg!.Value - originYaw) * yawUnit
                + ((sample.TrackingObservedTargetPitchDeg ?? 0) - originPitch) * pitchUnit;
            double observedSweep = rowSamples.Max(Along) - rowSamples.Min(Along);
            if (rowSamples.Any(x => Math.Abs((x.TrackingObservedTargetYawDeg!.Value - originYaw) * pitchUnit
                - ((x.TrackingObservedTargetPitchDeg ?? 0) - originPitch) * yawUnit) > 0.05))
            {
                errors.Add($"Tracking row {condition.RowIndex} departed from its registered movement axis.");
                continue;
            }
            double amplitudeTolerance = Math.Max(0.25, condition.AngularSpeedDegPerSecond * medianInterval * 2.1);
            if (Math.Abs(observedSweep - condition.SweepAmplitudeDeg) > amplitudeTolerance)
            {
                errors.Add($"Tracking row {condition.RowIndex} observed sweep amplitude does not match the registered trajectory.");
                continue;
            }

            if (pitchUnit != 0)
            {
                rowSamples = rowSamples.Select(x => x with
                {
                    TargetYawVelocityDegPerSecond = x.TargetYawVelocityDegPerSecond * yawUnit
                        + x.TargetPitchVelocityDegPerSecond * pitchUnit,
                    TargetPitchVelocityDegPerSecond = 0,
                    ViewYawDeg = Math.IEEERemainder(x.ViewYawDeg - originYaw, 360) * yawUnit
                        + (x.ViewPitchDeg - originPitch) * pitchUnit,
                }).ToArray();
            }
            var reversalTimes = new List<double>();
            int previousDirection = 0;
            foreach (var sample in rowSamples)
            {
                int sign = Math.Sign(sample.TargetYawVelocityDegPerSecond);
                if (sign == 0) continue;
                if (previousDirection != 0 && sign != previousDirection)
                    reversalTimes.Add(sample.TimeSeconds);
                previousDirection = sign;
            }
            if (reversalTimes.Count < 2)
            {
                errors.Add($"Tracking row {condition.RowIndex} contains fewer than two observed target reversals.");
                continue;
            }
            double reversalTolerance = Math.Max(0.05, medianInterval * 3.0);
            var observedReversalIntervals = reversalTimes.Zip(reversalTimes.Skip(1),
                (a, b) => b - a).ToArray();
            if (observedReversalIntervals.Any(x =>
                Math.Abs(x - condition.ReversalIntervalSeconds) > reversalTolerance))
            {
                errors.Add($"Tracking row {condition.RowIndex} reversal intervals do not match the registered target kinematics.");
                continue;
            }

            var rowAnalysis = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
                rowSamples, stableReacquisitionDwellSeconds, reacquisitionDwellSeconds);
            if (rowAnalysis.TargetReversalCount < 2)
            {
                errors.Add($"Tracking row {condition.RowIndex} reversal metrics could not be estimated.");
                continue;
            }

            double[] normalized = rowSamples.Select(x => x.NormalizedError)
                .Where(double.IsFinite).ToArray();
            double? rms = normalized.Length > 0
                ? Math.Sqrt(normalized.Average(x => x * x)) : null;
            double? p95 = normalized.Length > 0 ? Percentile(normalized, 0.95) : null;
            summaries.Add(new CellSummary(
                condition.RowIndex, condition.DistanceLevel, condition.SpeedLevel,
                condition.ReversalLevel, condition.WorldDistance,
                condition.AngularSpeedDegPerSecond, condition.ReversalIntervalSeconds,
                condition.SweepAmplitudeDeg, condition.TargetAngularRadiusDeg,
                rowSamples.Length, rowAnalysis.TargetReversalCount, rms, p95,
                rowAnalysis.JitterResidualRmsRadii, rowAnalysis.JitterResidualRmsDeg,
                rowAnalysis.JitterResidualP95Radii, rowAnalysis.JitterResidualP95Deg,
                rowAnalysis.MedianReversalErrorBeforeRadii,
                rowAnalysis.MedianReversalErrorAfterRadii,
                rowAnalysis.MedianReversalOverrunRadii,
                rowAnalysis.MedianCrosshairResponseLagMs,
                rowAnalysis.MedianCrosshairResponseLeadMs,
                rowAnalysis.MedianReacquisitionAfterReversalMs,
                rowAnalysis.MedianStableReacquisitionAfterReversalMs,
                rowAnalysis.StableReacquisitionCount));
        }

        bool complete = summaries.Count == expectedRows
            && summaries.Select(x => x.RowIndex).Distinct().Count() == expectedRows;
        if (!complete && errors.Count == 0) errors.Add("The Tracking session did not produce all required unique valid condition summaries.");
        return new(complete && errors.Count == 0, summaries, errors);
    }

    internal static bool HasValidCells(RawAccelSyncSettingsRunRecord run)
    {
        if (!Enum.IsDefined(run.TrackingDirection) || run.TrackingCrossFactorDesignId != DesignId || run.TrackingCrossFactorDesignVersion != Version
            || !(run.TrackingCrossFactorValidationStatus ?? "").StartsWith("PASS", StringComparison.Ordinal)
            || run.TrackingCrossFactorCells is not { } cells || cells.Count != RowCount(run.TrackingDirection))
            return false;

        double referenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var indices = new HashSet<int>();
        foreach (var cell in cells)
        {
            if (cell == null || cell.RowIndex < 0 || cell.RowIndex >= cells.Count || !indices.Add(cell.RowIndex)
                || cell.DistanceLevel != cell.RowIndex % RowsPerSession / 9 || cell.SpeedLevel != cell.RowIndex / 3 % 3
                || cell.ReversalLevel != cell.RowIndex % 3 || cell.SampleCount < 120 || cell.ReversalCount < 2
                || cell.WorldDistance != Distances[cell.DistanceLevel]
                || cell.AngularSpeedDegPerSecond != AngularSpeeds[cell.SpeedLevel]
                || cell.ReversalIntervalSeconds != ReversalIntervals[cell.ReversalLevel]
                || cell.SweepAmplitudeDeg != cell.AngularSpeedDegPerSecond * cell.ReversalIntervalSeconds
                || !double.IsFinite(cell.TargetAngularRadiusDeg)
                || Math.Abs(cell.TargetAngularRadiusDeg - referenceRadius) > 1e-4
                || cell.NormalizedErrorP95 is not { } p95 || !double.IsFinite(p95) || p95 < 0
                || cell.JitterResidualRmsRadii is not { } jitter || !double.IsFinite(jitter) || jitter < 0
                || cell.NormalizedErrorRms is not { } rms || !double.IsFinite(rms) || rms < 0)
                return false;
        }
        return true;
    }

    public static IReadOnlyList<InteractionSummary> Analyze(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records)
    {
        if (records == null || records.Count == 0) return Array.Empty<InteractionSummary>();
        var valid = records.Where(x => !x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                && x.OrderStage == RawAccelSyncProfileOrder.StageScreening
                && HasValidCells(x))
            .GroupBy(x => x.RunId, StringComparer.Ordinal)
            .Select(x => x.First()).ToArray();

        if (valid.Length == 0 || valid.Any(x => x.TrackingDirection != valid[0].TrackingDirection))
            return Array.Empty<InteractionSummary>();
        var output = new List<InteractionSummary>();
        foreach (var metric in Metrics)
        foreach (var pair in FactorPairs)
        {
            var values = valid.Select(run => ComputeInteraction(run.TrackingCrossFactorCells!, metric, pair))
                .Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            output.Add(new InteractionSummary(
                metric.Key, metric.Label, metric.Unit,
                FactorNames[pair.A], FactorNames[pair.B], values.Length,
                values.Length > 0 ? values.Average(x => x.Rms) : null,
                values.Length > 0 ? values.Average(x => x.MaximumAbsolute) : null));
        }
        return output;
    }

    static (double Rms, double MaximumAbsolute)? ComputeInteraction(
        IReadOnlyList<CellSummary> cells,
        MetricDefinition metric,
        (int A, int B) pair)
    {
        // Each dual session contributes one estimate, never two independent samples.
        if (cells.Count == 2 * RowsPerSession)
        {
            var horizontal = ComputeInteraction(cells.Where(c => c.RowIndex < RowsPerSession).ToArray(), metric, pair);
            var vertical = ComputeInteraction(cells.Where(c => c.RowIndex >= RowsPerSession).ToArray(), metric, pair);
            if (horizontal is not { } x || vertical is not { } y) return null;
            return (Math.Sqrt((x.Rms * x.Rms + y.Rms * y.Rms) / 2), Math.Max(x.MaximumAbsolute, y.MaximumAbsolute));
        }
        var values = cells.Select(x => (Cell: x, Value: metric.Select(x)))
            .Where(x => x.Value is { } value && double.IsFinite(value))
            .ToArray();
        if (values.Length != RowsPerSession) return null;

        var means = values.ToDictionary(x => (x.Cell.DistanceLevel, x.Cell.SpeedLevel, x.Cell.ReversalLevel),
            x => x.Value!.Value);
        var pairMeans = new double[3, 3];
        var meanA = new double[3];
        var meanB = new double[3];
        double grand = means.Values.Average();
        for (int a = 0; a < 3; a++)
        for (int b = 0; b < 3; b++)
        {
            var selected = means.Where(x => PairLevel(x.Key, pair.A) == a && PairLevel(x.Key, pair.B) == b)
                .Select(x => x.Value).ToArray();
            if (selected.Length != 3) return null;
            pairMeans[a, b] = selected.Average();
        }
        for (int a = 0; a < 3; a++)
        {
            meanA[a] = Enumerable.Range(0, 3).Select(b => pairMeans[a, b]).Average();
            meanB[a] = Enumerable.Range(0, 3).Select(b => pairMeans[b, a]).Average();
        }
        var effects = new List<double>(9);
        for (int a = 0; a < 3; a++)
        for (int b = 0; b < 3; b++)
            effects.Add(pairMeans[a, b] - meanA[a] - meanB[b] + grand);
        return (Math.Sqrt(effects.Average(x => x * x)), effects.Max(x => Math.Abs(x)));
    }

    static int PairLevel((int Distance, int Speed, int Reversal) key, int factor) => factor switch
    {
        0 => key.Distance,
        1 => key.Speed,
        2 => key.Reversal,
        _ => throw new ArgumentOutOfRangeException(nameof(factor)),
    };

    static int Level(Condition row, int factor) => factor switch
    {
        0 => row.DistanceLevel,
        1 => row.SpeedLevel,
        2 => row.ReversalLevel,
        _ => throw new ArgumentOutOfRangeException(nameof(factor)),
    };

    static double[,] BuildModelMatrix(IReadOnlyList<Condition> rows)
    {
        var matrix = new double[rows.Count, ModelColumnCount];
        for (int i = 0; i < rows.Count; i++)
        {
            int col = 0;
            int[] levels = { rows[i].DistanceLevel, rows[i].SpeedLevel, rows[i].ReversalLevel };
            matrix[i, col++] = 1.0;
            for (int factor = 0; factor < 3; factor++)
            for (int level = 1; level < 3; level++)
                matrix[i, col++] = levels[factor] == level ? 1.0 : 0.0;
            for (int a = 0; a < 3; a++)
            for (int b = a + 1; b < 3; b++)
            for (int la = 1; la < 3; la++)
            for (int lb = 1; lb < 3; lb++)
                matrix[i, col++] = levels[a] == la && levels[b] == lb ? 1.0 : 0.0;
            if (col != ModelColumnCount) throw new InvalidOperationException("Unexpected Tracking model column count.");
        }
        return matrix;
    }

    static int MatrixRank(double[,] source)
    {
        int rows = source.GetLength(0), columns = source.GetLength(1), rank = 0;
        var matrix = (double[,])source.Clone();
        const double tolerance = 1e-9;
        for (int column = 0; column < columns && rank < rows; column++)
        {
            int pivot = rank;
            double maximum = Math.Abs(matrix[pivot, column]);
            for (int row = rank + 1; row < rows; row++)
            {
                double value = Math.Abs(matrix[row, column]);
                if (value > maximum) { maximum = value; pivot = row; }
            }
            if (maximum <= tolerance) continue;
            if (pivot != rank)
                for (int c = column; c < columns; c++)
                    (matrix[rank, c], matrix[pivot, c]) = (matrix[pivot, c], matrix[rank, c]);
            double divisor = matrix[rank, column];
            for (int c = column; c < columns; c++) matrix[rank, c] /= divisor;
            for (int row = rank + 1; row < rows; row++)
            {
                double factor = matrix[row, column];
                for (int c = column; c < columns; c++) matrix[row, c] -= factor * matrix[rank, c];
            }
            rank++;
        }
        return rank;
    }

    static double Median(IEnumerable<double> values)
    {
        var sorted = values.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (sorted.Length == 0) return double.NaN;
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2.0 : sorted[mid];
    }

    static double Percentile(IReadOnlyList<double> values, double probability)
    {
        var sorted = values.OrderBy(x => x).ToArray();
        if (sorted.Length == 0) return double.NaN;
        double index = Math.Clamp(probability, 0, 1) * (sorted.Length - 1);
        int lo = (int)Math.Floor(index), hi = (int)Math.Ceiling(index);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (index - lo);
    }
}

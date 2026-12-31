using System;
using System.Collections.Generic;
using System.Linq;

namespace ValTrainer.Modes;

/// <summary>
/// Pairwise-balanced orthogonal target design for the discrete Synchronous Flick and Micro tasks.
/// It covers every main effect and every two-factor interaction among distance, angular size,
/// target-amplitude band, and approach direction. It deliberately does not estimate three- or
/// four-factor interactions, and it is not a substitute for a full 216-cell factorial.
/// </summary>
public static class RawAccelSyncCrossFactorDesign
{
    public const string DesignId = "oa72-pb-v1";
    public const int Version = 1;
    public const int RowsPerTask = 72;
    public const int PairwiseFamilySize = 6;

    public sealed record Condition(
        int RowIndex,
        int DistanceLevel,
        int SizeLevel,
        int AmplitudeLevel,
        int DirectionLevel,
        string DistanceStratum,
        float DistanceMinimum,
        float DistanceMaximum,
        string SizeStratum,
        double TargetAngularRadiusDeg,
        string AmplitudeStratum,
        float AmplitudeMinimumDeg,
        float AmplitudeMaximumDeg,
        string DirectionStratum);

    public sealed record ValidationResult(
        bool IsValid,
        int FlickRows,
        int MicroRows,
        IReadOnlyList<string> Errors)
    {
        public string Status => IsValid
            ? $"PASS · {FlickRows} Flick + {MicroRows} Micro OA rows"
            : $"FAIL · {string.Join("; ", Errors.Take(4))}";
    }

    public sealed record InteractionSummary(
        string Task,
        string MetricKey,
        string MetricLabel,
        string Unit,
        string FactorA,
        string FactorB,
        int PairCells,
        int ValidSessions,
        double? MeanInteractionRms,
        double? MeanMaximumAbsoluteInteraction,
        RawAccelSyncConfidenceInterval? InteractionRmsInterval);

    sealed record PairDefinition(string A, string B, int ALevels, int BLevels);
    sealed record MetricDefinition(string Task, string Key, string Label, string Unit,
        Func<RawAccelSyncTrialCapture, double?> Value);

    static readonly string[] Directions =
    {
        "Horizontal Left", "Horizontal Right",
        "Vertical Up", "Vertical Down",
        "Diagonal Up-Left", "Diagonal Up-Right",
        "Diagonal Down-Left", "Diagonal Down-Right",
    };

    static readonly string[] ThreeLevelNames = { "near", "medium", "far" };
    static readonly string[] SizeNames = { "small", "medium", "large" };
    static readonly string[] AmplitudeNames = { "short", "medium", "long" };

    static readonly PairDefinition[] Pairs =
    {
        new("Distance", "Angular size", 3, 3),
        new("Distance", "Amplitude", 3, 3),
        new("Distance", "Direction", 3, 8),
        new("Angular size", "Amplitude", 3, 3),
        new("Angular size", "Direction", 3, 8),
        new("Amplitude", "Direction", 3, 8),
    };

    static readonly MetricDefinition[] Metrics =
    {
        new("Flick", "HitRate", "Flick hit rate", "proportion",
            x => x.Hit ? 1.0 : 0.0),
        new("Flick", "OvershootRate", "Flick overshoot rate", "proportion",
            x => (x.Analysis.AlongAxisOvershootDepthRadii ?? 0) > 0 ? 1.0 : 0.0),
        new("Flick", "UnderreachRate", "Flick underreach rate", "proportion",
            x => (x.Analysis.UndershootDepthRadii ?? 0) > 0 ? 1.0 : 0.0),
        new("Micro", "HitRate", "Micro hit rate", "proportion",
            x => x.Hit ? 1.0 : 0.0),
        new("Micro", "EndpointError", "Micro endpoint error", "target radii",
            x => x.Analysis.ClickNormalizedError ?? x.Analysis.EndpointNormalizedError),
    };

    public static IReadOnlyList<Condition> Build(bool flick, double referenceAngularRadiusDeg)
    {
        if (!double.IsFinite(referenceAngularRadiusDeg) || referenceAngularRadiusDeg <= 0)
            throw new ArgumentOutOfRangeException(nameof(referenceAngularRadiusDeg));

        float distanceMin = flick ? 18f : 10f;
        float distanceMax = flick ? 32f : 18f;
        float distanceStep = (distanceMax - distanceMin) / 3f;
        double taskAmplitudeMin = flick ? 8.0 : 1.2;
        double taskAmplitudeMax = flick ? 34.0 : 5.5;
        var rows = new List<Condition>(RowsPerTask);
        int row = 0;

        // D, S and R span all combinations. A is assigned by a cyclic Latin rule:
        // A = (D + S + (R mod 3)) mod 3. This makes each of the six two-factor
        // cross-products exactly balanced while keeping the run to 72 rather than 216 rows.
        for (int distance = 0; distance < 3; distance++)
        for (int size = 0; size < 3; size++)
        for (int direction = 0; direction < 8; direction++)
        {
            int amplitude = (distance + size + direction % 3) % 3;
            double directionMaximum = flick
                ? direction switch
                {
                    0 or 1 => 34.0,
                    2 or 3 => 14.0,
                    _ => 20.0,
                }
                : taskAmplitudeMax;
            double feasibleMaximum = Math.Min(taskAmplitudeMax, directionMaximum);
            double bandWidth = (feasibleMaximum - taskAmplitudeMin) / 3.0;
            float amplitudeMinimum = (float)(taskAmplitudeMin + amplitude * bandWidth);
            float amplitudeMaximum = (float)(taskAmplitudeMin + (amplitude + 1) * bandWidth);

            rows.Add(new Condition(
                row++,
                distance,
                size,
                amplitude,
                direction,
                ThreeLevelNames[distance],
                distanceMin + distance * distanceStep,
                distanceMin + (distance + 1) * distanceStep,
                SizeNames[size],
                referenceAngularRadiusDeg * (0.75 + size * 0.25),
                AmplitudeNames[amplitude],
                amplitudeMinimum,
                amplitudeMaximum,
                Directions[direction]));
        }

        return rows;
    }

    public static bool ValidateOrthogonality(out string reason)
    {
        reason = "";
        double referenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var rows = Build(flick: true, referenceRadius);
        if (rows.Count != RowsPerTask || rows.Select(x => x.RowIndex).Distinct().Count() != RowsPerTask)
        {
            reason = "The design must contain exactly 72 uniquely indexed rows.";
            return false;
        }

        foreach (var pair in Pairs)
        {
            var counts = rows.GroupBy(x => (A: Level(x, pair.A), B: Level(x, pair.B)))
                .ToDictionary(x => x.Key, x => x.Count());
            if (counts.Count != pair.ALevels * pair.BLevels
                || counts.Values.Distinct().Count() != 1)
            {
                reason = $"The {pair.A} × {pair.B} cross-product is incomplete or unbalanced.";
                return false;
            }
            int expected = RowsPerTask / (pair.ALevels * pair.BLevels);
            if (counts.Values.Any(x => x != expected))
            {
                reason = $"The {pair.A} × {pair.B} cells must each contain {expected} rows.";
                return false;
            }
        }

        foreach (var factor in new[] { "Distance", "Angular size", "Amplitude", "Direction" })
        {
            int levels = factor == "Direction" ? 8 : 3;
            var counts = rows.GroupBy(x => Level(x, factor)).Select(x => x.Count()).ToArray();
            if (counts.Length != levels || counts.Distinct().Count() != 1)
            {
                reason = $"The {factor} marginal is not balanced.";
                return false;
            }
        }

        return true;
    }

    public static ValidationResult ValidateRun(
        IReadOnlyList<RawAccelSyncTrialCapture>? captures,
        string designId)
    {
        if (!string.Equals(designId, DesignId, StringComparison.Ordinal))
            return new(false, 0, 0, new[] { "Unknown or missing target-design identity." });
        if (!ValidateOrthogonality(out string designError))
            return new(false, 0, 0, new[] { designError });

        double referenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var expected = new[]
        {
            Build(flick: true, referenceRadius).ToDictionary(x => x.RowIndex),
            Build(flick: false, referenceRadius).ToDictionary(x => x.RowIndex),
        };
        string[] tasks = { "Flick", "Micro" };
        int[] counts = new int[2];
        var errors = new List<string>();

        for (int taskIndex = 0; taskIndex < tasks.Length; taskIndex++)
        {
            var taskRows = (captures ?? Array.Empty<RawAccelSyncTrialCapture>())
                .Where(x => string.Equals(x.Task, tasks[taskIndex], StringComparison.Ordinal))
                .ToArray();
            counts[taskIndex] = taskRows.Length;
            if (taskRows.Length != RowsPerTask)
            {
                errors.Add($"{tasks[taskIndex]} has {taskRows.Length}/{RowsPerTask} rows.");
                continue;
            }
            if (taskRows.Select(x => x.TargetDesignRowIndex).Distinct().Count() != RowsPerTask)
            {
                errors.Add($"{tasks[taskIndex]} has missing or duplicate design row IDs.");
                continue;
            }

            foreach (var capture in taskRows)
            {
                if (capture.TargetDesignRowIndex < 0
                    || !expected[taskIndex].TryGetValue(capture.TargetDesignRowIndex, out var plan))
                {
                    errors.Add($"{tasks[taskIndex]} contains an unknown row ID.");
                    break;
                }

                bool identityMatches =
                    capture.TargetDesignId == DesignId
                    && capture.PlannedDistanceLevel == plan.DistanceLevel
                    && capture.PlannedSizeLevel == plan.SizeLevel
                    && capture.PlannedAmplitudeLevel == plan.AmplitudeLevel
                    && capture.PlannedDirectionLevel == plan.DirectionLevel
                    && capture.PlannedDistanceStratum == plan.DistanceStratum
                    && capture.PlannedSizeStratum == plan.SizeStratum
                    && capture.PlannedAmplitudeStratum == plan.AmplitudeStratum
                    && capture.PlannedDirectionStratum == plan.DirectionStratum
                    && capture.PlannedAmplitudeMinimumDeg is { } plannedMinimum
                    && capture.PlannedAmplitudeMaximumDeg is { } plannedMaximum
                    && Math.Abs(plannedMinimum - plan.AmplitudeMinimumDeg) <= 1e-6
                    && Math.Abs(plannedMaximum - plan.AmplitudeMaximumDeg) <= 1e-6;
                bool observedMatches =
                    capture.DistanceStratum == plan.DistanceStratum
                    && capture.SizeStratum == plan.SizeStratum
                    && capture.AmplitudeStratum == plan.AmplitudeStratum
                    && capture.DirectionStratum == plan.DirectionStratum
                    && capture.WorldDistance >= plan.DistanceMinimum - 0.01
                    && capture.WorldDistance <= plan.DistanceMaximum + 0.01
                    && Math.Abs(capture.AngularRadiusDeg - plan.TargetAngularRadiusDeg) <= 0.05
                    && capture.TargetAmplitudeDeg >= plan.AmplitudeMinimumDeg - 0.25
                    && capture.TargetAmplitudeDeg <= plan.AmplitudeMaximumDeg + 0.25;
                if (!identityMatches || !observedMatches)
                {
                    errors.Add($"{tasks[taskIndex]} row {capture.TargetDesignRowIndex} failed planned/observed condition validation.");
                    break;
                }
            }
        }

        return new(errors.Count == 0, counts[0], counts[1], errors);
    }

    public static IReadOnlyList<InteractionSummary> Analyze(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records,
        double? familywiseAlpha)
    {
        if (records == null || records.Count == 0)
            return Array.Empty<InteractionSummary>();

        var validRuns = records
            .Where(x => !x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && string.Equals(x.TargetDesignId, DesignId, StringComparison.Ordinal)
                && ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid)
            .GroupBy(x => x.RunId, StringComparer.Ordinal)
            .Select(x => x.First())
            .ToArray();
        var summaries = new List<InteractionSummary>();

        foreach (var metric in Metrics)
        foreach (var pair in Pairs)
        {
            var observations = validRuns
                .Select(run => ComputeInteraction(run.TrialCaptures!, metric, pair))
                .Where(x => x != null)
                .Select(x => x!)
                .ToArray();

            double[] rmsValues = observations.Select(x => x.Rms).ToArray();
            double[] maximumValues = observations.Select(x => x.MaximumAbsolute).ToArray();
            RawAccelSyncConfidenceInterval? interval = familywiseAlpha is { } alpha
                ? RawAccelSyncStatistics.MeanConfidenceInterval(rmsValues, alpha, PairwiseFamilySize)
                : null;

            summaries.Add(new InteractionSummary(
                metric.Task,
                metric.Key,
                metric.Label,
                metric.Unit,
                pair.A,
                pair.B,
                pair.ALevels * pair.BLevels,
                observations.Length,
                rmsValues.Length > 0 ? rmsValues.Average() : null,
                maximumValues.Length > 0 ? maximumValues.Average() : null,
                interval));
        }

        return summaries;
    }

    public static int Level(Condition row, string factor) => factor switch
    {
        "Distance" => row.DistanceLevel,
        "Angular size" => row.SizeLevel,
        "Amplitude" => row.AmplitudeLevel,
        "Direction" => row.DirectionLevel,
        _ => throw new ArgumentOutOfRangeException(nameof(factor)),
    };

    static int Level(RawAccelSyncTrialCapture capture, string factor) => factor switch
    {
        "Distance" => capture.PlannedDistanceLevel,
        "Angular size" => capture.PlannedSizeLevel,
        "Amplitude" => capture.PlannedAmplitudeLevel,
        "Direction" => capture.PlannedDirectionLevel,
        _ => throw new ArgumentOutOfRangeException(nameof(factor)),
    };

    static (double Rms, double MaximumAbsolute)? ComputeInteraction(
        IReadOnlyList<RawAccelSyncTrialCapture> captures,
        MetricDefinition metric,
        PairDefinition pair)
    {
        var rows = captures
            .Where(x => string.Equals(x.Task, metric.Task, StringComparison.Ordinal))
            .Select(x => (Capture: x, Value: metric.Value(x)))
            .Where(x => x.Value.HasValue && double.IsFinite(x.Value.Value))
            .Select(x => (x.Capture, Value: x.Value!.Value))
            .ToArray();
        var cells = rows.GroupBy(x => (
                A: Level(x.Capture, pair.A),
                B: Level(x.Capture, pair.B)))
            .ToDictionary(x => x.Key, x => x.Select(y => y.Value).ToArray());

        int expectedPerCell = RowsPerTask / (pair.ALevels * pair.BLevels);
        if (cells.Count != pair.ALevels * pair.BLevels
            || cells.Values.Any(x => x.Length != expectedPerCell))
            return null;

        double grandMean = cells.Values.SelectMany(x => x).Average();
        var rowMeans = Enumerable.Range(0, pair.ALevels).ToDictionary(
            a => a, a => cells.Where(x => x.Key.A == a).SelectMany(x => x.Value).Average());
        var columnMeans = Enumerable.Range(0, pair.BLevels).ToDictionary(
            b => b, b => cells.Where(x => x.Key.B == b).SelectMany(x => x.Value).Average());

        var residuals = new List<double>(pair.ALevels * pair.BLevels);
        foreach (var cell in cells)
        {
            double cellMean = cell.Value.Average();
            double residual = cellMean - rowMeans[cell.Key.A] - columnMeans[cell.Key.B] + grandMean;
            residuals.Add(residual);
        }

        return (
            Math.Sqrt(residuals.Average(x => x * x)),
            residuals.Max(x => Math.Abs(x)));
    }
}

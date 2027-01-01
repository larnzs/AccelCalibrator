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

    // Eight selected order-3 Latin squares. Every distance × size slice is a Latin square,
    // while the chosen set gives a full-rank 68-column model containing the intercept,
    // all four main effects and all six two-factor interactions.
    static readonly int[][][] LatinSquaresByDirection =
    {
        new[] { new[] { 0, 1, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 } },
        new[] { new[] { 0, 2, 1 }, new[] { 2, 1, 0 }, new[] { 1, 0, 2 } },
        new[] { new[] { 1, 0, 2 }, new[] { 0, 2, 1 }, new[] { 2, 1, 0 } },
        new[] { new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 0, 1, 2 } },
        new[] { new[] { 2, 0, 1 }, new[] { 0, 1, 2 }, new[] { 1, 2, 0 } },
        new[] { new[] { 2, 1, 0 }, new[] { 1, 0, 2 }, new[] { 0, 2, 1 } },
        new[] { new[] { 1, 0, 2 }, new[] { 2, 1, 0 }, new[] { 0, 2, 1 } },
        new[] { new[] { 2, 1, 0 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 } },
    };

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
            x => !x.Hit && (x.Analysis.UndershootDepthRadii ?? 0) > 0 ? 1.0 : 0.0),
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

        // D, S and R span all combinations. A is taken from one Latin square per
        // direction. The eight selected squares keep every pairwise cross-product balanced
        // and make the complete two-factor model identifiable (rank 68 of 68).
        for (int distance = 0; distance < 3; distance++)
        for (int size = 0; size < 3; size++)
        for (int direction = 0; direction < 8; direction++)
        {
            int amplitude = LatinSquaresByDirection[direction][distance][size];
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

    static readonly (int First, int Second)[] OppositeDirectionPairs =
    {
        (0, 1), // Horizontal left / right
        (2, 3), // Vertical up / down
        (4, 7), // Diagonal up-left / down-right
        (5, 6), // Diagonal up-right / down-left
    };

    public static bool AreOppositeDirections(int first, int second) =>
        OppositeDirectionPairs.Any(x =>
            (x.First == first && x.Second == second)
            || (x.First == second && x.Second == first));

    /// <summary>
    /// Returns the OA72 rows in a seeded order that places opposite directions with the
    /// same amplitude level next to each other. This reduces cumulative camera-pitch drift
    /// while preserving the row set and all marginal / pairwise balance.
    /// </summary>
    public static IReadOnlyList<Condition> BuildBalancedSequence(
        bool flick,
        double referenceAngularRadiusDeg,
        Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var conditions = Build(flick, referenceAngularRadiusDeg);
        var pairs = new List<(Condition First, Condition Second)>(RowsPerTask / 2);

        foreach (var directionPair in OppositeDirectionPairs)
        for (int amplitude = 0; amplitude < 3; amplitude++)
        {
            var first = conditions.Where(x =>
                x.DirectionLevel == directionPair.First
                && x.AmplitudeLevel == amplitude).ToArray();
            var second = conditions.Where(x =>
                x.DirectionLevel == directionPair.Second
                && x.AmplitudeLevel == amplitude).ToArray();
            if (first.Length != 3 || second.Length != 3)
                throw new InvalidOperationException("Each opposite-direction / amplitude group must contain exactly three rows.");

            Shuffle(first, random);
            Shuffle(second, random);
            for (int i = 0; i < first.Length; i++)
                pairs.Add((first[i], second[i]));
        }

        var orderedPairs = pairs.ToArray();
        Shuffle(orderedPairs, random);
        var result = new List<Condition>(RowsPerTask);
        foreach (var pair in orderedPairs)
        {
            if (random.Next(2) == 0)
            {
                result.Add(pair.First);
                result.Add(pair.Second);
            }
            else
            {
                result.Add(pair.Second);
                result.Add(pair.First);
            }
        }
        return result;
    }

    static void Shuffle<T>(T[] values, Random random)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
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

        if (!HasFullPairwiseModelRank(rows))
        {
            reason = "The complete main-effect + six two-factor model is aliased (rank below 68).";
            return false;
        }

        return true;
    }

    static bool HasFullPairwiseModelRank(IReadOnlyList<Condition> rows)
    {
        const int columns = 68;
        var matrix = new double[RowsPerTask, columns];
        string[] factors = { "Distance", "Angular size", "Amplitude", "Direction" };
        int[] levelsByFactor = { 3, 3, 3, 8 };

        for (int r = 0; r < rows.Count; r++)
        {
            int column = 0;
            matrix[r, column++] = 1.0;
            foreach (string factor in factors)
            {
                int level = Level(rows[r], factor);
                for (int candidate = 1; candidate < levelsByFactor[Array.IndexOf(factors, factor)]; candidate++)
                    matrix[r, column++] = level == candidate ? 1.0 : 0.0;
            }

            for (int a = 0; a < factors.Length; a++)
            for (int b = a + 1; b < factors.Length; b++)
            {
                int levelA = Level(rows[r], factors[a]);
                int levelB = Level(rows[r], factors[b]);
                for (int candidateA = 1; candidateA < levelsByFactor[a]; candidateA++)
                for (int candidateB = 1; candidateB < levelsByFactor[b]; candidateB++)
                    matrix[r, column++] = levelA == candidateA && levelB == candidateB ? 1.0 : 0.0;
            }

            if (column != columns) return false;
        }

        int rank = 0;
        const double tolerance = 1e-9;
        for (int column = 0; column < columns && rank < RowsPerTask; column++)
        {
            int pivot = rank;
            double maximum = Math.Abs(matrix[pivot, column]);
            for (int row = rank + 1; row < RowsPerTask; row++)
            {
                double value = Math.Abs(matrix[row, column]);
                if (value > maximum)
                {
                    maximum = value;
                    pivot = row;
                }
            }
            if (maximum <= tolerance) continue;

            if (pivot != rank)
            {
                for (int c = column; c < columns; c++)
                    (matrix[rank, c], matrix[pivot, c]) = (matrix[pivot, c], matrix[rank, c]);
            }

            double divisor = matrix[rank, column];
            for (int c = column; c < columns; c++) matrix[rank, c] /= divisor;
            for (int row = rank + 1; row < RowsPerTask; row++)
            {
                double factor = matrix[row, column];
                if (Math.Abs(factor) <= tolerance) continue;
                for (int c = column; c < columns; c++)
                    matrix[row, c] -= factor * matrix[rank, c];
            }
            rank++;
        }
        return rank == columns;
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

    public sealed record SessionInteractionValue(
        string RunId,
        string CandidateId,
        bool IsBaseline,
        string MetricKey,
        string Task,
        string MetricLabel,
        string FactorA,
        string FactorB,
        double InteractionRms,
        double MaximumAbsoluteInteraction);

    /// <summary>
    /// Returns one independent session-level interaction summary per metric and factor pair.
    /// The caller must preserve schedule pairing and must not treat the 72 target rows as n.
    /// </summary>
    public static IReadOnlyList<SessionInteractionValue> GetSessionInteractionValues(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records)
    {
        if (records == null || records.Count == 0) return Array.Empty<SessionInteractionValue>();
        var validRuns = records
            .Where(x => !x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                && string.Equals(x.OrderStage, RawAccelSyncProfileOrder.StageScreening, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(x.InteractionStudyId)
                && string.Equals(x.TargetDesignId, DesignId, StringComparison.Ordinal)
                && x.TargetDesignVersion == Version
                && ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid)
            .GroupBy(x => x.RunId, StringComparer.Ordinal)
            .Select(x => x.First())
            .ToArray();
        return ComputeSessionValues(validRuns);
    }

    internal static IReadOnlyList<SessionInteractionValue> ComputeSessionValues(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> validRuns)
    {
        var result = new List<SessionInteractionValue>();
        foreach (var run in validRuns)
        foreach (var metric in Metrics)
        foreach (var pair in Pairs)
        {
            var value = ComputeInteraction(run.TrialCaptures!, metric, pair);
            if (value is not { } summary) continue;
            result.Add(new SessionInteractionValue(
                run.RunId, run.CandidateId, run.IsBaseline,
                RawAccelSyncCrossFactorPowerPlanning.BuildMetricKey(
                    metric.Task, metric.Key, pair.A, pair.B),
                metric.Task, metric.Label, pair.A, pair.B,
                summary.Rms, summary.MaximumAbsolute));
        }
        return result;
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
                && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                && string.Equals(x.OrderStage, RawAccelSyncProfileOrder.StageScreening, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(x.InteractionStudyId)
                && string.Equals(x.TargetDesignId, DesignId, StringComparison.Ordinal)
                && x.TargetDesignVersion == Version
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
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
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

    const int PairwiseModelColumnCount = 68;

    static readonly string[] FactorNames = { "Distance", "Angular size", "Amplitude", "Direction" };
    static readonly int[] FactorLevelCounts = { 3, 3, 3, 8 };

    static (double Rms, double MaximumAbsolute)? ComputeInteraction(
        IReadOnlyList<RawAccelSyncTrialCapture> captures,
        MetricDefinition metric,
        PairDefinition pair)
    {
        var observations = captures
            .Where(x => string.Equals(x.Task, metric.Task, StringComparison.Ordinal))
            .Select(x => (Capture: x, Value: metric.Value(x)))
            .Where(x => x.Value.HasValue && double.IsFinite(x.Value.Value))
            .Select(x => (x.Capture, Value: x.Value!.Value))
            .ToArray();
        if (observations.Length != RowsPerTask) return null;

        // Fit all four main effects and all six two-factor interaction blocks together.
        // The OA72 generator is checked for full rank (68 columns) before this solver is used.
        var coefficients = FitPairwiseModel(observations);
        if (coefficients == null) return null;

        int pairIndex = Array.FindIndex(Pairs, x =>
            string.Equals(x.A, pair.A, StringComparison.Ordinal)
            && string.Equals(x.B, pair.B, StringComparison.Ordinal));
        if (pairIndex < 0) return null;

        int columnStart = 1 + FactorLevelCounts.Sum(x => x - 1);
        for (int index = 0; index < pairIndex; index++)
            columnStart += (Pairs[index].ALevels - 1) * (Pairs[index].BLevels - 1);

        // Treatment-coded coefficients are converted to a zero-sum interaction table
        // so RMS / maximum are comparable across pairs with different level counts.
        var table = new double[pair.ALevels, pair.BLevels];
        for (int a = 1; a < pair.ALevels; a++)
        for (int b = 1; b < pair.BLevels; b++)
            table[a, b] = coefficients[columnStart
                + (a - 1) * (pair.BLevels - 1) + (b - 1)];

        double grandMean = table.Cast<double>().Average();
        var rowMeans = new double[pair.ALevels];
        var columnMeans = new double[pair.BLevels];
        for (int a = 0; a < pair.ALevels; a++)
        for (int b = 0; b < pair.BLevels; b++)
        {
            rowMeans[a] += table[a, b] / pair.BLevels;
            columnMeans[b] += table[a, b] / pair.ALevels;
        }

        var residuals = new List<double>(pair.ALevels * pair.BLevels);
        for (int a = 0; a < pair.ALevels; a++)
        for (int b = 0; b < pair.BLevels; b++)
            residuals.Add(table[a, b] - rowMeans[a] - columnMeans[b] + grandMean);

        return (
            Math.Sqrt(residuals.Average(x => x * x)),
            residuals.Max(x => Math.Abs(x)));
    }

    static double[]? FitPairwiseModel(
        IReadOnlyList<(RawAccelSyncTrialCapture Capture, double Value)> observations)
    {
        int parameterCount = PairwiseModelColumnCount;
        var normal = new double[parameterCount, parameterCount + 1];

        foreach (var observation in observations)
        {
            double[] features = BuildPairwiseFeatures(observation.Capture);
            if (features.Length != parameterCount) return null;
            for (int row = 0; row < parameterCount; row++)
            {
                double weighted = features[row] * observation.Value;
                normal[row, parameterCount] += weighted;
                if (features[row] == 0) continue;
                for (int column = 0; column < parameterCount; column++)
                    normal[row, column] += features[row] * features[column];
            }
        }

        double scale = 0;
        for (int i = 0; i < parameterCount; i++)
            scale = Math.Max(scale, Math.Abs(normal[i, i]));
        double tolerance = Math.Max(1e-12, scale * 1e-12);

        // Partial-pivoted Gaussian elimination on X'X β = X'y.
        // X is the fixed, full-rank OA72 model; double precision is sufficient for this
        // small, deterministic design and the result is labelled exploratory.
        for (int pivotColumn = 0; pivotColumn < parameterCount; pivotColumn++)
        {
            int pivotRow = pivotColumn;
            double maximum = Math.Abs(normal[pivotRow, pivotColumn]);
            for (int row = pivotColumn + 1; row < parameterCount; row++)
            {
                double candidate = Math.Abs(normal[row, pivotColumn]);
                if (candidate > maximum)
                {
                    maximum = candidate;
                    pivotRow = row;
                }
            }
            if (!double.IsFinite(maximum) || maximum <= tolerance) return null;

            if (pivotRow != pivotColumn)
            {
                for (int column = pivotColumn; column <= parameterCount; column++)
                    (normal[pivotColumn, column], normal[pivotRow, column]) =
                        (normal[pivotRow, column], normal[pivotColumn, column]);
            }

            double pivot = normal[pivotColumn, pivotColumn];
            for (int row = pivotColumn + 1; row < parameterCount; row++)
            {
                double factor = normal[row, pivotColumn] / pivot;
                if (Math.Abs(factor) <= tolerance) continue;
                normal[row, pivotColumn] = 0;
                for (int column = pivotColumn + 1; column <= parameterCount; column++)
                    normal[row, column] -= factor * normal[pivotColumn, column];
            }
        }

        var solution = new double[parameterCount];
        for (int row = parameterCount - 1; row >= 0; row--)
        {
            double value = normal[row, parameterCount];
            for (int column = row + 1; column < parameterCount; column++)
                value -= normal[row, column] * solution[column];
            double diagonal = normal[row, row];
            if (!double.IsFinite(diagonal) || Math.Abs(diagonal) <= tolerance) return null;
            solution[row] = value / diagonal;
            if (!double.IsFinite(solution[row])) return null;
        }
        return solution;
    }

    static double[] BuildPairwiseFeatures(RawAccelSyncTrialCapture capture)
    {
        int[] levels = {
            capture.PlannedDistanceLevel,
            capture.PlannedSizeLevel,
            capture.PlannedAmplitudeLevel,
            capture.PlannedDirectionLevel,
        };
        var features = new double[PairwiseModelColumnCount];
        int column = 0;
        features[column++] = 1.0;

        for (int factor = 0; factor < FactorNames.Length; factor++)
        {
            if (levels[factor] < 0 || levels[factor] >= FactorLevelCounts[factor])
                return Array.Empty<double>();
            for (int level = 1; level < FactorLevelCounts[factor]; level++)
                features[column++] = levels[factor] == level ? 1.0 : 0.0;
        }

        for (int a = 0; a < FactorNames.Length; a++)
        for (int b = a + 1; b < FactorNames.Length; b++)
        for (int levelA = 1; levelA < FactorLevelCounts[a]; levelA++)
        for (int levelB = 1; levelB < FactorLevelCounts[b]; levelB++)
            features[column++] = levels[a] == levelA && levels[b] == levelB ? 1.0 : 0.0;

        return column == PairwiseModelColumnCount ? features : Array.Empty<double>();
    }
}

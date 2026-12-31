using System.Reflection;
using ValTrainer.Game;

namespace ValTrainer.Modes;

/// <summary>
/// The axis whose Synchronous curve is being calibrated. In Whole mode only X is a real curve;
/// Y is rejected rather than being treated as an independent curve.
/// </summary>
public enum RawAccelSyncTuningAxis { X, Y }

/// <summary>A blind candidate profile for one isolated Synchronous parameter experiment.</summary>
public sealed class RawAccelSyncTuningCandidate
{
    public int Condition { get; init; }
    public char BlindLabel { get; init; }
    public double Motivity { get; init; }
    public RawAccelSyncProfile Profile { get; init; } = null!;
    public RawAccelProfileSnapshot ProfileSnapshot { get; init; } = null!;
}

/// <summary>The condition and expected profile for one repeated block in a tuning stage.</summary>
public sealed class RawAccelSyncTuningBlockPlan
{
    public int BlockIndex { get; init; }
    public int Condition { get; init; }
    public char BlindLabel { get; init; }
    public bool MirrorTracking { get; init; }
    public RawAccelSyncTuningCandidate Candidate { get; init; } = null!;
}

/// <summary>
/// A complete, read-only experimental plan for comparing two Motivity candidates.
/// Candidate profile values are instructions for manual application in Raw Accel; this plan never writes settings.json
/// or controls the external driver.
/// </summary>
public sealed class RawAccelSyncTuningStage
{
    public int StepIndex { get; init; }
    public RawAccelSyncTuningAxis Axis { get; init; }
    public double Centre { get; init; }
    public double MultiplicativeHalfWidth { get; init; }
    public RawAccelSyncTuningCandidate[] Candidates { get; init; } = Array.Empty<RawAccelSyncTuningCandidate>();
    public int[] Order { get; init; } = Array.Empty<int>();
    public string VisibleOrder => string.Concat(Order.Select(condition => Candidates[condition].BlindLabel));

    public RawAccelSyncTuningBlockPlan GetBlock(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= Order.Length)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        int condition = Order[blockIndex];
        return new RawAccelSyncTuningBlockPlan
        {
            BlockIndex = blockIndex,
            Condition = condition,
            BlindLabel = Candidates[condition].BlindLabel,
            MirrorTracking = blockIndex % 2 == 1,
            Candidate = Candidates[condition],
        };
    }
}

/// <summary>
/// The settings-file snapshot observed for a block. A matching snapshot means the imported JSON matches the
/// planned candidate; manual confirmation is still a user attestation and never verifies active kernel-driver state.
/// </summary>
public sealed class RawAccelSyncTuningBlockSnapshot
{
    public int StageIndex { get; init; }
    public int BlockIndex { get; init; }
    public int Condition { get; init; }
    public string BlindLabel { get; init; } = "";
    public string Parameter { get; init; } = "motivity";
    public string Axis { get; init; } = "";
    public double ExpectedValue { get; init; }
    public RawAccelProfileSnapshot ExpectedProfileSnapshot { get; init; } = new();
    public RawAccelProfileSnapshot ActualProfileSnapshot { get; init; } = new();
    public bool SettingsSnapshotMatchesCandidate { get; init; }
    public bool ProfileManuallyConfirmed { get; init; }
    public bool ActiveDriverProfileVerified { get; init; }
    public string Status { get; init; } = "";
}

/// <summary>One block-level score and its exact expected/observed profile snapshots.</summary>
public sealed class RawAccelSyncTuningBlockResult
{
    public RawAccelSyncTuningBlockSnapshot Snapshot { get; init; } = new();
    public double CompositeScore { get; init; }
}

/// <summary>Persistable result of one isolated Motivity comparison stage.</summary>
public sealed class RawAccelSyncTuningStageResult
{
    public int StepIndex { get; init; }
    public string Parameter { get; init; } = "motivity";
    public string Axis { get; init; } = "";
    public double CentreBefore { get; init; }
    public double MultiplicativeHalfWidth { get; init; }
    public double Candidate0Value { get; init; }
    public double Candidate1Value { get; init; }
    public string Candidate0Label { get; init; } = "";
    public string Candidate1Label { get; init; } = "";
    public int[] BlockOrder { get; init; } = Array.Empty<int>();
    public double MeanScore0 { get; init; }
    public double MeanScore1 { get; init; }
    public double Difference { get; init; }
    public double StandardError { get; init; }
    public double TStatistic { get; init; }
    public double DegreesOfFreedom { get; init; }
    public int Winner { get; init; } = -1;
    public string Confidence { get; init; } = "";
    public double CentreAfter { get; init; }
    public List<RawAccelSyncTuningBlockResult> Blocks { get; init; } = new();
}

/// <summary>A completed block observation supplied to the statistical comparison.</summary>
public sealed class RawAccelSyncTuningBlockObservation
{
    public int BlockIndex { get; init; }
    public double CompositeScore { get; init; }
    public RawAccelSyncTuningBlockSnapshot Snapshot { get; init; } = new();
}

/// <summary>Welch comparison of the two Motivity candidates, using blocks—not individual trials—as samples.</summary>
public sealed record RawAccelSyncTuningComparison(
    double MeanScore0,
    double MeanScore1,
    double Difference,
    double StandardError,
    double TStatistic,
    double DegreesOfFreedom,
    int Winner,
    string Confidence,
    double CentreBefore,
    double CentreAfter);

/// <summary>
/// First-stage Synchronous parameter tuning logic. This implementation deliberately tunes Motivity alone:
/// Gamma, Sync Speed, Smooth, Gain/Legacy, Domain/Range, input cap and temporal smoothing remain fixed.
/// </summary>
public static class RawAccelSyncTuningCore
{
    public const double EdgeT = 1.0;
    public const double ClearT = 2.0;
    public const double StrongT = 3.0;
    public const double ProfileMatchTolerance = 1e-6;
    // RawAccelSyncAxis.EvaluateLegacy treats Motivity <= 1.000000001 as neutral.
    public const double MinimumEffectiveMotivityExclusive = 1.000000001;

    /// <summary>
    /// Creates a two-candidate Motivity comparison around the current log-space centre.
    /// Four blocks are randomized as balanced ABBA or BAAB; each condition is repeated exactly twice.
    /// </summary>
    public static RawAccelSyncTuningStage CreateMotivityStage(
        RawAccelSyncProfile baselineProfile,
        RawAccelSyncTuningAxis axis,
        double? centre = null,
        double multiplicativeHalfWidth = 1.15,
        int seed = 0,
        int stepIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(baselineProfile);
        if (stepIndex < 0) throw new ArgumentOutOfRangeException(nameof(stepIndex));
        if (!double.IsFinite(multiplicativeHalfWidth) || multiplicativeHalfWidth <= 1.0)
            throw new ArgumentOutOfRangeException(nameof(multiplicativeHalfWidth),
                "The multiplicative half-width must be finite and greater than 1.");

        if (baselineProfile.Combined && axis == RawAccelSyncTuningAxis.Y)
            throw new InvalidOperationException(
                "Whole / Combined mode uses the X Synchronous curve for the full vector; Y cannot be tuned independently.");

        RawAccelSyncAxis sourceAxis = axis == RawAccelSyncTuningAxis.X
            ? baselineProfile.X
            : baselineProfile.Y;
        ValidateSynchronousAxis(sourceAxis, axis);

        double current = centre ?? sourceAxis.Motivity;
        if (!double.IsFinite(current) || current <= 1.0)
            throw new ArgumentOutOfRangeException(nameof(centre), "Motivity must be finite and greater than 1.");

        // Do not manufacture an almost-neutral candidate when the centre is close to the evaluator's
        // neutral boundary. In that case compare the current centre against the higher candidate.
        // There is no invented upper limit; overflow is rejected.
        double proposedLower = current / multiplicativeHalfWidth;
        double lower = proposedLower > MinimumEffectiveMotivityExclusive ? proposedLower : current;
        double upper = current * multiplicativeHalfWidth;
        if (!double.IsFinite(upper) || !(lower < upper))
            throw new ArgumentOutOfRangeException(nameof(multiplicativeHalfWidth),
                "The requested step does not produce two distinct finite Motivity candidates.");

        RawAccelSyncProfile lowProfile = WithMotivity(baselineProfile, axis, lower);
        RawAccelSyncProfile highProfile = WithMotivity(baselineProfile, axis, upper);

        var rng = new Random(seed);
        bool condition0IsA = rng.Next(2) == 0;
        char[] labels = condition0IsA ? new[] { 'A', 'B' } : new[] { 'B', 'A' };
        int conditionA = condition0IsA ? 0 : 1;
        int conditionB = 1 - conditionA;
        bool abba = rng.Next(2) == 0;
        int[] order = abba
            ? new[] { conditionA, conditionB, conditionB, conditionA }
            : new[] { conditionB, conditionA, conditionA, conditionB };

        var candidates = new[]
        {
            new RawAccelSyncTuningCandidate
            {
                Condition = 0,
                BlindLabel = labels[0],
                Motivity = lower,
                Profile = lowProfile,
                ProfileSnapshot = RawAccelProfileSnapshot.From(lowProfile),
            },
            new RawAccelSyncTuningCandidate
            {
                Condition = 1,
                BlindLabel = labels[1],
                Motivity = upper,
                Profile = highProfile,
                ProfileSnapshot = RawAccelProfileSnapshot.From(highProfile),
            },
        };

        return new RawAccelSyncTuningStage
        {
            StepIndex = stepIndex,
            Axis = axis,
            Centre = current,
            MultiplicativeHalfWidth = multiplicativeHalfWidth,
            Candidates = candidates,
            Order = order,
        };
    }

    /// <summary>
    /// Captures the selected settings.json profile at block start and compares it with the expected blind candidate.
    /// The driver remains external; even a matching file plus manual confirmation does not verify its active state.
    /// </summary>
    public static RawAccelSyncTuningBlockSnapshot CaptureBlockSnapshot(
        RawAccelSyncTuningStage stage,
        int blockIndex,
        RawAccelSyncProfile actualProfile,
        bool profileManuallyConfirmed)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(actualProfile);
        var block = stage.GetBlock(blockIndex);
        var actual = RawAccelProfileSnapshot.From(actualProfile);
        bool matches = ProfileSnapshotsMatch(block.Candidate.ProfileSnapshot, actual);
        string status = !matches
            ? "The imported settings.json snapshot does not match the planned candidate; this block must not be scored."
            : !profileManuallyConfirmed
                ? "The settings snapshot matches, but manual confirmation in the Raw Accel application is missing."
                : "The imported settings snapshot matches and the user manually confirmed it; active driver state is still unverified.";

        return new RawAccelSyncTuningBlockSnapshot
        {
            StageIndex = stage.StepIndex,
            BlockIndex = block.BlockIndex,
            Condition = block.Condition,
            BlindLabel = block.BlindLabel.ToString(),
            Parameter = "motivity",
            Axis = stage.Axis.ToString(),
            ExpectedValue = block.Candidate.Motivity,
            ExpectedProfileSnapshot = block.Candidate.ProfileSnapshot,
            ActualProfileSnapshot = actual,
            SettingsSnapshotMatchesCandidate = matches,
            ProfileManuallyConfirmed = profileManuallyConfirmed,
            ActiveDriverProfileVerified = false,
            Status = status,
        };
    }

    /// <summary>
    /// Compares four repeated block scores. Each candidate must have two complete, manually confirmed blocks
    /// whose settings snapshots exactly match its planned profile (within the documented numeric tolerance).
    /// A higher composite score is better. |t| &lt; 1 is a tie; the search centre moves halfway in log-space on a win.
    /// </summary>
    public static RawAccelSyncTuningComparison Compare(
        RawAccelSyncTuningStage stage,
        IReadOnlyList<RawAccelSyncTuningBlockObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(observations);
        if (observations.Count != 4)
            throw new InvalidOperationException("A Motivity stage requires exactly four completed blocks.");

        var byBlock = new RawAccelSyncTuningBlockObservation?[4];
        foreach (var observation in observations)
        {
            if (observation == null) throw new InvalidOperationException("A block observation is missing.");
            if (observation.BlockIndex < 0 || observation.BlockIndex >= byBlock.Length || byBlock[observation.BlockIndex] != null)
                throw new InvalidOperationException("Each block index must appear exactly once.");
            if (!double.IsFinite(observation.CompositeScore))
                throw new InvalidOperationException("Block scores must be finite.");
            var planned = stage.GetBlock(observation.BlockIndex);
            var snapshot = observation.Snapshot ?? throw new InvalidOperationException("A block profile snapshot is missing.");
            if (snapshot.StageIndex != stage.StepIndex
                || snapshot.BlockIndex != planned.BlockIndex
                || snapshot.Condition != planned.Condition
                || !string.Equals(snapshot.BlindLabel, planned.BlindLabel.ToString(), StringComparison.Ordinal)
                || !snapshot.SettingsSnapshotMatchesCandidate
                || !snapshot.ProfileManuallyConfirmed
                || snapshot.ActiveDriverProfileVerified)
                throw new InvalidOperationException(
                    "A block cannot be scored without its matching profile snapshot and manual confirmation.");
            byBlock[observation.BlockIndex] = observation;
        }

        var condition0 = byBlock.Select(x => x!).Where(x => x.Snapshot.Condition == 0)
            .Select(x => x.CompositeScore).ToArray();
        var condition1 = byBlock.Select(x => x!).Where(x => x.Snapshot.Condition == 1)
            .Select(x => x.CompositeScore).ToArray();
        if (condition0.Length != 2 || condition1.Length != 2)
            throw new InvalidOperationException("The balanced stage must contain two repeated blocks per condition.");

        double mean0 = Mean(condition0), mean1 = Mean(condition1);
        double variance0 = SampleVariance(condition0, mean0), variance1 = SampleVariance(condition1, mean1);
        double difference = mean0 - mean1;
        double standardError = Math.Sqrt(variance0 / condition0.Length + variance1 / condition1.Length);
        double t = standardError > 1e-9 ? difference / standardError : 0;
        double df = WelchDegreesOfFreedom(variance0, condition0.Length, variance1, condition1.Length);
        int winner = double.IsFinite(t) && Math.Abs(t) >= EdgeT ? (t > 0 ? 0 : 1) : -1;
        double absT = Math.Abs(t);
        string confidence = absT >= StrongT ? "High"
            : absT >= ClearT ? "Medium"
            : absT >= EdgeT ? "Low"
            : "";

        double nextCentre = stage.Centre;
        if (winner == 0)
            nextCentre *= Math.Exp(-Math.Log(stage.MultiplicativeHalfWidth) / 2.0);
        else if (winner == 1)
            nextCentre *= Math.Exp(Math.Log(stage.MultiplicativeHalfWidth) / 2.0);

        return new RawAccelSyncTuningComparison(
            mean0, mean1, difference, standardError, t, df, winner, confidence, stage.Centre, nextCentre);
    }

    /// <summary>Builds a compact serializable stage result, preserving the expected and observed profile snapshot per block.</summary>
    public static RawAccelSyncTuningStageResult ToResult(
        RawAccelSyncTuningStage stage,
        IReadOnlyList<RawAccelSyncTuningBlockObservation> observations,
        RawAccelSyncTuningComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(comparison);
        return new RawAccelSyncTuningStageResult
        {
            StepIndex = stage.StepIndex,
            Axis = stage.Axis.ToString(),
            CentreBefore = stage.Centre,
            MultiplicativeHalfWidth = stage.MultiplicativeHalfWidth,
            Candidate0Value = stage.Candidates[0].Motivity,
            Candidate1Value = stage.Candidates[1].Motivity,
            Candidate0Label = stage.Candidates[0].BlindLabel.ToString(),
            Candidate1Label = stage.Candidates[1].BlindLabel.ToString(),
            BlockOrder = stage.Order.ToArray(),
            MeanScore0 = comparison.MeanScore0,
            MeanScore1 = comparison.MeanScore1,
            Difference = comparison.Difference,
            StandardError = comparison.StandardError,
            TStatistic = comparison.TStatistic,
            DegreesOfFreedom = comparison.DegreesOfFreedom,
            Winner = comparison.Winner,
            Confidence = comparison.Confidence,
            CentreAfter = comparison.CentreAfter,
            Blocks = observations.OrderBy(x => x.BlockIndex).Select(x => new RawAccelSyncTuningBlockResult
            {
                Snapshot = x.Snapshot,
                CompositeScore = x.CompositeScore,
            }).ToList(),
        };
    }

    /// <summary>Compares every field in the persisted profile snapshot, not just the tuned Motivity value.</summary>
    public static bool ProfileSnapshotsMatch(
        RawAccelProfileSnapshot expected,
        RawAccelProfileSnapshot actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        foreach (PropertyInfo property in typeof(RawAccelProfileSnapshot).GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            object? left = property.GetValue(expected);
            object? right = property.GetValue(actual);
            if (left is double leftNumber && right is double rightNumber)
            {
                if (!NearlyEqual(leftNumber, rightNumber)) return false;
            }
            else if (left is null || right is null)
            {
                if (left is not null || right is not null) return false;
            }
            else if (!Equals(left, right))
            {
                return false;
            }
        }
        return true;
    }

    static RawAccelSyncProfile WithMotivity(
        RawAccelSyncProfile source,
        RawAccelSyncTuningAxis axis,
        double motivity)
    {
        RawAccelSyncAxis x = axis == RawAccelSyncTuningAxis.X
            ? CopyAxis(source.X, motivity)
            : CopyAxis(source.X);
        RawAccelSyncAxis y;
        if (source.Combined)
        {
            // Combined mode has one shared curve. Keep X/Y aliases semantically identical.
            y = x;
        }
        else
        {
            y = axis == RawAccelSyncTuningAxis.Y
                ? CopyAxis(source.Y, motivity)
                : CopyAxis(source.Y);
        }

        return new RawAccelSyncProfile
        {
            Name = source.Name,
            Combined = source.Combined,
            LpNorm = source.LpNorm,
            DomainX = source.DomainX,
            DomainY = source.DomainY,
            RangeX = source.RangeX,
            RangeY = source.RangeY,
            OutputDpi = source.OutputDpi,
            YxOutputDpiRatio = source.YxOutputDpiRatio,
            LrOutputDpiRatio = source.LrOutputDpiRatio,
            UdOutputDpiRatio = source.UdOutputDpiRatio,
            RotationDegrees = source.RotationDegrees,
            SnapDegrees = source.SnapDegrees,
            InputSpeedCap = source.InputSpeedCap,
            InputSmoothHalfLife = source.InputSmoothHalfLife,
            ScaleSmoothHalfLife = source.ScaleSmoothHalfLife,
            OutputSmoothHalfLife = source.OutputSmoothHalfLife,
            X = x,
            Y = y,
        };
    }

    static RawAccelSyncAxis CopyAxis(RawAccelSyncAxis source, double? motivity = null) => new()
    {
        Enabled = source.Enabled,
        Mode = source.Mode,
        Gain = source.Gain,
        Motivity = motivity ?? source.Motivity,
        Gamma = source.Gamma,
        SyncSpeed = source.SyncSpeed,
        Smooth = source.Smooth,
        JumpInput = source.JumpInput,
        JumpOutput = source.JumpOutput,
        Acceleration = source.Acceleration,
        DecayRate = source.DecayRate,
        ExponentClassic = source.ExponentClassic,
        Scale = source.Scale,
        ExponentPower = source.ExponentPower,
        Limit = source.Limit,
        InputOffset = source.InputOffset,
        OutputOffset = source.OutputOffset,
        CapMode = source.CapMode,
    };

    static void ValidateSynchronousAxis(RawAccelSyncAxis axis, RawAccelSyncTuningAxis selectedAxis)
    {
        if (!axis.Enabled || !axis.Mode.Equals("synchronous", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The selected {selectedAxis} axis is not an enabled Synchronous curve.");
        if (!double.IsFinite(axis.Motivity) || axis.Motivity <= MinimumEffectiveMotivityExclusive)
            throw new InvalidOperationException($"The selected {selectedAxis} Motivity must be finite and above the evaluator neutral threshold ({MinimumEffectiveMotivityExclusive:R}).");
        if (!double.IsFinite(axis.Gamma) || axis.Gamma <= 0
            || !double.IsFinite(axis.SyncSpeed) || axis.SyncSpeed <= 0
            || !double.IsFinite(axis.Smooth) || axis.Smooth < 0 || axis.Smooth > 1)
            throw new InvalidOperationException($"The selected {selectedAxis} Synchronous curve has invalid fixed parameters.");
    }

    static bool NearlyEqual(double a, double b) =>
        Math.Abs(a - b) <= ProfileMatchTolerance * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));

    static double Mean(IReadOnlyList<double> values) => values.Count == 0 ? 0 : values.Average();

    static double SampleVariance(IReadOnlyList<double> values, double mean)
    {
        if (values.Count < 2) return 0;
        double sum = values.Sum(value => (value - mean) * (value - mean));
        return sum / (values.Count - 1);
    }

    static double WelchDegreesOfFreedom(double variance0, int count0, double variance1, int count1)
    {
        double term0 = variance0 / count0, term1 = variance1 / count1;
        double denominator = term0 * term0 / (count0 - 1) + term1 * term1 / (count1 - 1);
        double numerator = (term0 + term1) * (term0 + term1);
        return denominator > 1e-18 ? numerator / denominator : 0;
    }
}

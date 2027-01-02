using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ValTrainer.Core;

namespace ValTrainer.Modes;

public enum RawAccelSyncFactor
{
    SyncSpeed,
    Motivity,
    Gamma,
    Smooth, JumpInput, JumpOutput
}

public enum RawAccelSyncFactorPair
{
    SyncSpeedMotivity,
    GammaSmooth,
    MotivityGamma,
    SyncSpeedGamma,
    SyncSpeedSmooth,
    MotivitySmooth, JumpInputOutput, JumpInputSmooth, JumpOutputSmooth
}

public sealed record RawAccelSyncFactorialCell(
    int Index, string Code, string CandidateId, string ProfileSignature, RawAccelSyncProfile Profile);

public sealed record RawAccelSyncFactorialEndpointPlan(
    string MetricKey, string DisplayName, string Unit, bool HigherIsBetter,
    double PilotStandardDeviation, double SmallestMeaningfulDifference, int RequiredSessionsPerCell);

/// <summary>
/// Immutable 2×2 study plan. Four cells are ordered 00, 10, 01, 11.
/// SessionOrder is fixed at registration; only valid independent sessions advance CompletedRunIds.
/// </summary>
public sealed record RawAccelSyncFactorialInteractionPlan(
    int SchemaVersion,
    string StudyId,
    string SourceExperimentGroupId,
    string SourceBaselineRunId,
    string ExperimentContextId,
    string BaselineCandidateId,
    string BaselineProfileSignature,
    RawAccelSyncFactorPair FactorPair,
    RawAccelSyncTuningAxis Axis,
    RawAccelSyncFactor FactorA,
    RawAccelSyncFactor FactorB,
    double FactorALevel0,
    double FactorALevel1,
    double FactorBLevel0,
    double FactorBLevel1,
    IReadOnlyList<RawAccelSyncFactorialCell> Cells,
    DateTimeOffset RegisteredUtc,
    double FamilywiseAlpha,
    double TargetPower,
    int SimultaneousHypotheses,
    IReadOnlyList<RawAccelSyncFactorialEndpointPlan> Endpoints,
    int MaximumRequiredSessionsPerCell,
    int TargetSessionsPerCell,
    string PilotDataSource,
    string MdeRationale,
    string SampleSizeMethod,
    string StoppingRule,
    double WarmupSeconds,
    double MinimumRestSeconds,
    IReadOnlyList<int> SessionOrder,
    IReadOnlyList<string> CompletedRunIds,
    DateTimeOffset? LastCompletedUtc = null,
    RawAccelSyncAcquisitionPolicy? AcquisitionPolicy = null);

public sealed record RawAccelSyncFactorialContrast(
    string Name, double Estimate, double StandardError, double DegreesOfFreedom,
    double LowerBound, double UpperBound, double Mde, bool Meaningful);

public sealed record RawAccelSyncFactorialEndpointResult(
    string MetricKey, string DisplayName, string Unit,
    IReadOnlyList<double> CellMeans,
    RawAccelSyncFactorialContrast? FactorA,
    RawAccelSyncFactorialContrast? FactorB,
    RawAccelSyncFactorialContrast? Interaction);

public sealed record RawAccelSyncFactorialAnalysis(
    string StudyId, string Status,
    IReadOnlyList<RawAccelSyncFactorialEndpointResult> Endpoints,
    IReadOnlyList<string> ParetoCells,
    string? UniqueParetoCell,
    string RefinementGuidance,
    string? SuggestedRefinementBaselineCell = null,
    double? SuggestedFactorAAlternative = null,
    double? SuggestedFactorBAlternative = null);

public static class RawAccelSyncFactorialInteraction
{
    public const int ContrastsPerEndpoint = 3;
    public const int SimultaneousHypotheses = 18;
    public const string SampleSizeMethod =
        "Conservative balanced 2×2 planning: 6 primary endpoints × 3 contrasts = 18 simultaneous hypotheses. " +
        "Pilot SD is multiplied by √2 before the two-group normal approximation, covering interaction variance 4σ²/n; " +
        "this intentionally over-plans the two main effects rather than under-powering A×B.";
    public const string StoppingRule =
        "Fixed N per cell, no interim efficacy looks and no early stopping. Invalid sessions do not count. " +
        "If an interval remains inconclusive at fixed N, report inconclusive; do not extend N retrospectively.";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static IReadOnlyList<(string MetricKey, string DisplayName, string Unit, bool HigherIsBetter)> Endpoints =>
        RawAccelSyncPowerPlanning.EndpointDefinitions;

    // Keep the first two persisted enum values stable. Use one mapping for setup,
    // UI and validation so a saved pair can never be interpreted as another pair.
    public static (RawAccelSyncFactor A, RawAccelSyncFactor B) Factors(RawAccelSyncFactorPair pair) => pair switch
    {
        RawAccelSyncFactorPair.JumpInputOutput => (RawAccelSyncFactor.JumpInput,RawAccelSyncFactor.JumpOutput),
        RawAccelSyncFactorPair.JumpInputSmooth => (RawAccelSyncFactor.JumpInput,RawAccelSyncFactor.Smooth),
        RawAccelSyncFactorPair.JumpOutputSmooth => (RawAccelSyncFactor.JumpOutput,RawAccelSyncFactor.Smooth),
        RawAccelSyncFactorPair.SyncSpeedMotivity => (RawAccelSyncFactor.SyncSpeed, RawAccelSyncFactor.Motivity),
        RawAccelSyncFactorPair.GammaSmooth => (RawAccelSyncFactor.Gamma, RawAccelSyncFactor.Smooth),
        RawAccelSyncFactorPair.MotivityGamma => (RawAccelSyncFactor.Motivity, RawAccelSyncFactor.Gamma),
        RawAccelSyncFactorPair.SyncSpeedGamma => (RawAccelSyncFactor.SyncSpeed, RawAccelSyncFactor.Gamma),
        RawAccelSyncFactorPair.SyncSpeedSmooth => (RawAccelSyncFactor.SyncSpeed, RawAccelSyncFactor.Smooth),
        RawAccelSyncFactorPair.MotivitySmooth => (RawAccelSyncFactor.Motivity, RawAccelSyncFactor.Smooth),
        _ => throw new ArgumentOutOfRangeException(nameof(pair))
    };

    internal static bool ForJump(RawAccelSyncFactorPair pair) => pair is RawAccelSyncFactorPair.JumpInputOutput
        or RawAccelSyncFactorPair.JumpInputSmooth or RawAccelSyncFactorPair.JumpOutputSmooth;
    public static string PairLabel(RawAccelSyncFactorPair pair)
    {
        var (a, b) = Factors(pair);
        return $"{a} × {b}".Replace("SyncSpeed", "Sync Speed").Replace("JumpInput","Jump Input").Replace("JumpOutput","Jump Output");
    }

    public static bool TryCreate(
        RawAccelSyncSettingsRunRecord source,
        RawAccelSyncFactorPair pair,
        RawAccelSyncTuningAxis axis,
        double alternativeA,
        double alternativeB,
        double alpha,
        double power,
        IReadOnlyList<RawAccelSyncPowerEndpointInput> inputs,
        string pilotSource,
        string mdeRationale,
        double warmupSeconds,
        double restSeconds,
        out RawAccelSyncFactorialInteractionPlan? plan,
        out string reason)
    {
        plan = null;
        reason = "";
        if (source == null || !source.IsBaseline || source.IsHoldout || source.Metrics.ValidBlocks <= 0
            || !source.DriverProfileManuallyConfirmed || !string.IsNullOrWhiteSpace(source.InteractionStudyId))
        {
            reason = "A valid, manually confirmed exploratory baseline is required as the source profile.";
            return false;
        }

        var acquisitionPolicy = RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(source.ExperimentGroupId);
        if (acquisitionPolicy == null)
        {
            reason = "Register a valid immutable 15.5 acquisition policy on the source baseline group before creating a factorial study.";
            return false;
        }

        if (!Enum.IsDefined(pair))
        {
            reason = "Unknown interaction factor pair.";
            return false;
        }
        var (factorA, factorB) = Factors(pair);

        string sourceSignature = RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(source, source.Profile);
        if (!string.Equals(source.ProfileSignature, sourceSignature, StringComparison.Ordinal)
            || !string.Equals(source.CandidateId, RawAccelSynchronousSettingsFinderMode.BuildCandidateId(sourceSignature), StringComparison.Ordinal)
            || !string.Equals(source.Metrics.CandidateId, source.CandidateId, StringComparison.Ordinal))
        {
            reason = "The source baseline's profile signature, candidate identity and metrics identity must agree.";
            return false;
        }

        RawAccelSyncProfile baseline = source.Profile;
        if (baseline.Combined && axis != RawAccelSyncTuningAxis.X)
        {
            reason = "Whole / Combined mode has one shared curve; select its X curve.";
            return false;
        }
        RawAccelSyncAxis sourceAxis = axis == RawAccelSyncTuningAxis.X ? baseline.X : baseline.Y;
        if (!sourceAxis.Enabled || !sourceAxis.Mode.Equals(ForJump(pair)?"jump":"synchronous", StringComparison.OrdinalIgnoreCase))
        {
            reason = "The selected curve must be enabled and match the factor pair.";
            return false;
        }
        if (factorA == RawAccelSyncFactor.SyncSpeed)
        {
            bool neutral = baseline.Combined
                ? NearOne(baseline.DomainX) && NearOne(baseline.DomainY)
                    && NearOne(baseline.RangeX) && NearOne(baseline.RangeY)
                : NearOne(axis == RawAccelSyncTuningAxis.X ? baseline.DomainX : baseline.DomainY)
                    && NearOne(axis == RawAccelSyncTuningAxis.X ? baseline.RangeX : baseline.RangeY);
            if (!neutral)
            {
                reason = $"{PairLabel(pair)} requires Domain = 1 and Range = 1 on the tested curve.";
                return false;
            }
        }

        double levelA0 = Get(sourceAxis, factorA);
        double levelB0 = Get(sourceAxis, factorB);
        if (!Valid(factorA, alternativeA) || !Valid(factorB, alternativeB)
            || NearlyEqual(levelA0, alternativeA) || NearlyEqual(levelB0, alternativeB))
        {
            reason = "Both alternative levels must be valid, finite and different from their baseline levels.";
            return false;
        }
        if (!double.IsFinite(alpha) || alpha <= 0 || alpha >= 0.5
            || !double.IsFinite(power) || power <= 0.5 || power >= 1)
        {
            reason = "Family-wise alpha and target power are required; no defaults are assumed.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(pilotSource) || string.IsNullOrWhiteSpace(mdeRationale))
        {
            reason = "Record the pilot-SD source and practical rationale for all six MDEs.";
            return false;
        }
        if (!RawAccelSyncProfileOrder.IsValidTiming(warmupSeconds, restSeconds))
        {
            reason = "Warm-up and minimum rest must be finite positive durations.";
            return false;
        }
        if (inputs == null || inputs.Count != Endpoints.Count
            || inputs.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != Endpoints.Count)
        {
            reason = "Provide exactly one pilot SD and MDE for each of the six primary endpoints.";
            return false;
        }

        var endpointPlans = new List<RawAccelSyncFactorialEndpointPlan>();
        int maximum = 0;
        foreach (var definition in Endpoints)
        {
            var input = inputs.FirstOrDefault(x => x.MetricKey == definition.MetricKey);
            if (input == null || !double.IsFinite(input.PilotStandardDeviation) || input.PilotStandardDeviation <= 0
                || !double.IsFinite(input.SmallestMeaningfulDifference) || input.SmallestMeaningfulDifference <= 0)
            {
                reason = $"Positive finite pilot SD and MDE are required for {definition.MetricKey}.";
                return false;
            }
            int? required = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                input.PilotStandardDeviation * Math.Sqrt(2), input.SmallestMeaningfulDifference,
                alpha, power, SimultaneousHypotheses);
            if (required == null)
            {
                reason = $"Could not calculate a finite fixed-N target for {definition.MetricKey}.";
                return false;
            }
            endpointPlans.Add(new(definition.MetricKey, definition.DisplayName, definition.Unit,
                definition.HigherIsBetter, input.PilotStandardDeviation,
                input.SmallestMeaningfulDifference, required.Value));
            maximum = Math.Max(maximum, required.Value);
        }

        int target = RoundN(maximum);
        if (target < 4)
        {
            reason = "The calculated target could not be rounded to complete balanced factorial blocks.";
            return false;
        }

        RawAccelSyncProfile Set(RawAccelSyncProfile p, RawAccelSyncFactor f, double value)
        {
            RawAccelSyncAxis old = axis == RawAccelSyncTuningAxis.X ? p.X : p.Y;
            RawAccelSyncAxis changed = SetFactor(old,f,value);
            if (p.Combined) return p with { X = changed, Y = changed };
            return axis == RawAccelSyncTuningAxis.X ? p with { X = changed } : p with { Y = changed };
        }

        var levels = new[]
        {
            (A: levelA0, B: levelB0), (A: alternativeA, B: levelB0),
            (A: levelA0, B: alternativeB), (A: alternativeA, B: alternativeB)
        };
        var cells = new List<RawAccelSyncFactorialCell>(4);
        for (int i = 0; i < 4; i++)
        {
            RawAccelSyncProfile profile = Set(Set(baseline, factorA, levels[i].A), factorB, levels[i].B);
            string signature = RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(source, profile);
            string candidate = RawAccelSynchronousSettingsFinderMode.BuildCandidateId(signature);
            cells.Add(new(i, Code(i), candidate, signature, profile));
        }
        if (cells[0].ProfileSignature != source.ProfileSignature
            || cells.Select(x => x.CandidateId).Distinct(StringComparer.Ordinal).Count() != 4)
        {
            reason = "The 00 cell must exactly match the source baseline and all four profile identities must be unique.";
            return false;
        }

        string id = Guid.NewGuid().ToString("N");
        int seed = BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(id)), 0) & int.MaxValue;
        int[] order = BuildOrder(target, seed);
        plan = new(2, id, source.ExperimentGroupId, source.RunId, source.ExperimentContextId,
            source.CandidateId, source.ProfileSignature, pair, axis, factorA, factorB,
            levelA0, alternativeA, levelB0, alternativeB, cells, DateTimeOffset.UtcNow,
            alpha, power, SimultaneousHypotheses, endpointPlans, maximum, target,
            pilotSource.Trim(), mdeRationale.Trim(), SampleSizeMethod, StoppingRule,
            warmupSeconds, restSeconds, order, Array.Empty<string>(), null, acquisitionPolicy);
        if (!ValidateAgainstSource(plan, source, out reason)) { plan = null; return false; }
        return true;
    }

    public static bool ValidateAgainstSource(
        RawAccelSyncFactorialInteractionPlan? plan,
        RawAccelSyncSettingsRunRecord? source,
        out string reason)
    {
        reason = "";
        if (!Validate(plan, out reason)) return false;
        if (source == null || !source.IsBaseline || source.IsHoldout || source.Metrics.ValidBlocks <= 0
            || !source.DriverProfileManuallyConfirmed
            || source.RunId != plan!.SourceBaselineRunId
            || source.ExperimentGroupId != plan.SourceExperimentGroupId
            || source.ExperimentContextId != plan.ExperimentContextId
            || source.CandidateId != plan.BaselineCandidateId
            || source.ProfileSignature != plan.BaselineProfileSignature
            || source.Metrics.CandidateId != source.CandidateId
            || (plan.SchemaVersion >= 2
                ? plan.AcquisitionPolicy == null
                    || !RawAccelSyncAcquisitionPolicyValidation.Validate(
                        plan.AcquisitionPolicy, plan.SourceExperimentGroupId, out _)
                    || plan.AcquisitionPolicy.RegisteredUtc > plan.RegisteredUtc
                    || (RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(plan.SourceExperimentGroupId)
                        && RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(plan.SourceExperimentGroupId) != plan.AcquisitionPolicy)
                : plan.AcquisitionPolicy != null
                    || RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(plan.SourceExperimentGroupId)))
        {
            reason = "The original independently confirmed baseline run is missing or its recorded identity/context no longer matches the preregistration.";
            return false;
        }

        string sourceSignature = RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(source, source.Profile);
        if (!string.Equals(sourceSignature, plan.BaselineProfileSignature, StringComparison.Ordinal)
            || !string.Equals(RawAccelSynchronousSettingsFinderMode.BuildCandidateId(sourceSignature), plan.BaselineCandidateId, StringComparison.Ordinal))
        {
            reason = "The source baseline profile no longer reproduces its registered profile signature.";
            return false;
        }

        foreach (var cell in plan.Cells)
        {
            string signature = RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(source, cell.Profile);
            if (!string.Equals(signature, cell.ProfileSignature, StringComparison.Ordinal)
                || !string.Equals(RawAccelSynchronousSettingsFinderMode.BuildCandidateId(signature), cell.CandidateId, StringComparison.Ordinal))
            {
                reason = $"Factorial cell {cell.Code} no longer reproduces its registered profile signature and candidate identity.";
                return false;
            }
        }
        return true;
    }

    public static RawAccelSyncProfileOrderSchedule CreateSessionProxy(
        RawAccelSyncFactorialInteractionPlan plan, int slot)
    {
        int condition = ConditionAt(plan, slot);
        var cell = plan.Cells[condition];
        return new RawAccelSyncProfileOrderSchedule(
            2, plan.StudyId, plan.StudyId, plan.ExperimentContextId,
            plan.Cells[0].CandidateId, plan.BaselineProfileSignature,
            cell.CandidateId, cell.ProfileSignature,
            "FactorialInteraction", "2x2-factorial",
            plan.WarmupSeconds, plan.MinimumRestSeconds, plan.RegisteredUtc,
            plan.CompletedRunIds, plan.LastCompletedUtc,
            checked(plan.TargetSessionsPerCell * 2), plan.StudyId);
    }

    public static int RoundN(int required) => required < 3 || required > int.MaxValue - 3
        ? 0 : ((required + 3) / 4) * 4;

    public static int TotalSessions(RawAccelSyncFactorialInteractionPlan? plan) => plan?.SessionOrder.Count ?? 0;
    public static int ConditionAt(RawAccelSyncFactorialInteractionPlan plan, int slot) => plan.SessionOrder[slot];
    public static string ConditionCode(RawAccelSyncFactorialInteractionPlan plan, int slot) =>
        Code(ConditionAt(plan, slot));
    public static string Code(int index) => index switch { 0 => "00", 1 => "10", 2 => "01", 3 => "11", _ => "??" };

    public static bool Validate(RawAccelSyncFactorialInteractionPlan? p, out string reason)
    {
        reason = "";
        if (p == null || p.SchemaVersion is not (1 or 2) || string.IsNullOrWhiteSpace(p.StudyId)
            || string.IsNullOrWhiteSpace(p.SourceExperimentGroupId) || string.IsNullOrWhiteSpace(p.SourceBaselineRunId)
            || string.IsNullOrWhiteSpace(p.ExperimentContextId) || string.IsNullOrWhiteSpace(p.BaselineCandidateId)
            || string.IsNullOrWhiteSpace(p.BaselineProfileSignature)
            || !Enum.IsDefined(p.FactorPair) || Factors(p.FactorPair) != (p.FactorA, p.FactorB)
            || p.Axis is not (RawAccelSyncTuningAxis.X or RawAccelSyncTuningAxis.Y)
            || (p.Cells != null && p.Cells.Count > 0 && p.Cells[0]?.Profile?.Combined == true
                && p.Axis != RawAccelSyncTuningAxis.X)
            || !Valid(p.FactorA, p.FactorALevel0) || !Valid(p.FactorA, p.FactorALevel1)
            || !Valid(p.FactorB, p.FactorBLevel0) || !Valid(p.FactorB, p.FactorBLevel1)
            || NearlyEqual(p.FactorALevel0, p.FactorALevel1)
            || NearlyEqual(p.FactorBLevel0, p.FactorBLevel1)
            || p.RegisteredUtc == default || !double.IsFinite(p.FamilywiseAlpha) || p.FamilywiseAlpha <= 0 || p.FamilywiseAlpha >= 0.5
            || !double.IsFinite(p.TargetPower) || p.TargetPower <= 0.5 || p.TargetPower >= 1
            || p.SimultaneousHypotheses != SimultaneousHypotheses
            || p.Cells == null || p.Cells.Count != 4
            || !p.Cells.Select((cell, index) => cell != null && cell.Index == index).All(x => x)
            || p.Cells[0].Profile==null || p.Cells[0].Profile.IsJump!=ForJump(p.FactorPair)
            || p.Cells.Select(x => x.CandidateId).Distinct(StringComparer.Ordinal).Count() != 4
            || p.Cells.Select(x => x.ProfileSignature).Distinct(StringComparer.Ordinal).Count() != 4
            || p.Endpoints == null || p.Endpoints.Count != Endpoints.Count
            || p.Endpoints.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != Endpoints.Count
            || p.TargetSessionsPerCell != RoundN(p.MaximumRequiredSessionsPerCell)
            || p.MaximumRequiredSessionsPerCell != p.Endpoints.Max(x => x.RequiredSessionsPerCell)
            || p.TargetSessionsPerCell < 4
            || !RawAccelSyncProfileOrder.IsValidTiming(p.WarmupSeconds, p.MinimumRestSeconds)
            || string.IsNullOrWhiteSpace(p.PilotDataSource) || string.IsNullOrWhiteSpace(p.MdeRationale)
            || !string.Equals(p.SampleSizeMethod, SampleSizeMethod, StringComparison.Ordinal)
            || !string.Equals(p.StoppingRule, StoppingRule, StringComparison.Ordinal)
            || (p.SchemaVersion == 1 && p.AcquisitionPolicy != null)
            || (p.SchemaVersion == 2
                && (!RawAccelSyncAcquisitionPolicyValidation.Validate(p.AcquisitionPolicy, p.SourceExperimentGroupId, out _)
                    || p.AcquisitionPolicy!.RegisteredUtc > p.RegisteredUtc))
            || p.SessionOrder == null || p.SessionOrder.Count != p.TargetSessionsPerCell * 4
            || p.SessionOrder.Any(x => x < 0 || x > 3)
            || p.CompletedRunIds == null || p.CompletedRunIds.Count > p.SessionOrder.Count
            || p.CompletedRunIds.Any(string.IsNullOrWhiteSpace)
            || p.CompletedRunIds.Distinct(StringComparer.Ordinal).Count() != p.CompletedRunIds.Count
            || (p.CompletedRunIds.Count == 0) != (p.LastCompletedUtc == null)
            || (p.LastCompletedUtc is { } last && last < p.RegisteredUtc))
        {
            reason = "Factorial plan failed schema, identities, fixed-N, endpoint, timing or progress validation.";
            return false;
        }

        foreach (var definition in Endpoints)
        {
            var endpoint = p.Endpoints.FirstOrDefault(x => x.MetricKey == definition.MetricKey);
            if (endpoint == null || endpoint.DisplayName != definition.DisplayName
                || endpoint.Unit != definition.Unit || endpoint.HigherIsBetter != definition.HigherIsBetter
                || !double.IsFinite(endpoint.PilotStandardDeviation) || endpoint.PilotStandardDeviation <= 0
                || !double.IsFinite(endpoint.SmallestMeaningfulDifference) || endpoint.SmallestMeaningfulDifference <= 0)
            {
                reason = $"Factorial endpoint {definition.MetricKey} is invalid.";
                return false;
            }
            int? expected = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                endpoint.PilotStandardDeviation * Math.Sqrt(2.0),
                endpoint.SmallestMeaningfulDifference, p.FamilywiseAlpha, p.TargetPower, SimultaneousHypotheses);
            if (expected == null || endpoint.RequiredSessionsPerCell != expected.Value)
            {
                reason = $"Factorial endpoint {definition.MetricKey} has a power target inconsistent with its pilot SD, MDE and multiplicity.";
                return false;
            }
        }

        if (p.Cells[0].CandidateId != p.BaselineCandidateId
            || p.Cells[0].ProfileSignature != p.BaselineProfileSignature)
        {
            reason = "Cell 00 must exactly match the immutable source baseline signature and candidate identity.";
            return false;
        }

        double[] expectedA = { p.FactorALevel0, p.FactorALevel1, p.FactorALevel0, p.FactorALevel1 };
        double[] expectedB = { p.FactorBLevel0, p.FactorBLevel0, p.FactorBLevel1, p.FactorBLevel1 };
        for (int i = 0; i < 4; i++)
        {
            var cell = p.Cells[i];
            if (cell.Code != Code(i) || cell.Profile == null
                || cell.CandidateId != RawAccelSynchronousSettingsFinderMode.BuildCandidateId(cell.ProfileSignature)
                || !Valid(p.FactorA, Get(p.Axis == RawAccelSyncTuningAxis.X ? cell.Profile.X : cell.Profile.Y, p.FactorA))
                || !Valid(p.FactorB, Get(p.Axis == RawAccelSyncTuningAxis.X ? cell.Profile.X : cell.Profile.Y, p.FactorB)))
            {
                reason = $"Factorial cell {i} has invalid factor values or profile identity.";
                return false;
            }
            var cellAxis = p.Axis == RawAccelSyncTuningAxis.X ? cell.Profile.X : cell.Profile.Y;
            if (!NearlyEqual(Get(cellAxis, p.FactorA), expectedA[i])
                || !NearlyEqual(Get(cellAxis, p.FactorB), expectedB[i]))
            {
                reason = $"Factorial cell {Code(i)} does not contain its registered factor levels.";
                return false;
            }
            if (p.Cells[0].Profile.Name != cell.Profile.Name
                || p.Cells[0].Profile.Combined != cell.Profile.Combined
                || p.Cells[0].Profile.LpNorm != cell.Profile.LpNorm
                || p.Cells[0].Profile.DomainX != cell.Profile.DomainX
                || p.Cells[0].Profile.DomainY != cell.Profile.DomainY
                || p.Cells[0].Profile.RangeX != cell.Profile.RangeX
                || p.Cells[0].Profile.RangeY != cell.Profile.RangeY
                || p.Cells[0].Profile.OutputDpi != cell.Profile.OutputDpi
                || p.Cells[0].Profile.YxOutputDpiRatio != cell.Profile.YxOutputDpiRatio
                || p.Cells[0].Profile.LrOutputDpiRatio != cell.Profile.LrOutputDpiRatio
                || p.Cells[0].Profile.UdOutputDpiRatio != cell.Profile.UdOutputDpiRatio
                || p.Cells[0].Profile.RotationDegrees != cell.Profile.RotationDegrees
                || p.Cells[0].Profile.SnapDegrees != cell.Profile.SnapDegrees
                || p.Cells[0].Profile.InputSpeedCap != cell.Profile.InputSpeedCap
                || p.Cells[0].Profile.InputSmoothHalfLife != cell.Profile.InputSmoothHalfLife
                || p.Cells[0].Profile.ScaleSmoothHalfLife != cell.Profile.ScaleSmoothHalfLife
                || p.Cells[0].Profile.OutputSmoothHalfLife != cell.Profile.OutputSmoothHalfLife)
            {
                reason = $"Factorial cell {Code(i)} changed an uncontrolled profile setting.";
                return false;
            }

            RawAccelSyncAxis baselineX = p.Cells[0].Profile.X;
            RawAccelSyncAxis baselineY = p.Cells[0].Profile.Y;
            RawAccelSyncAxis candidateX = cell.Profile.X;
            RawAccelSyncAxis candidateY = cell.Profile.Y;
            RawAccelSyncAxis RestoreRegisteredFactors(
                RawAccelSyncAxis candidateAxis, RawAccelSyncAxis baselineAxis) =>
                SetFactor(SetFactor(candidateAxis, p.FactorA, Get(baselineAxis, p.FactorA)),
                    p.FactorB, Get(baselineAxis, p.FactorB));

            if (p.Axis == RawAccelSyncTuningAxis.X)
            {
                candidateX = RestoreRegisteredFactors(candidateX, baselineX);
                if (cell.Profile.Combined)
                    candidateY = RestoreRegisteredFactors(candidateY, baselineY);
                if (candidateX != baselineX || candidateY != baselineY)
                {
                    reason = $"Factorial cell {Code(i)} changed an axis field outside the two registered factors.";
                    return false;
                }
            }
            else
            {
                candidateY = RestoreRegisteredFactors(candidateY, baselineY);
                if (candidateY != baselineY || candidateX != baselineX)
                {
                    reason = $"Factorial cell {Code(i)} changed an axis field outside the two registered factors.";
                    return false;
                }
            }
        }

        for (int start = 0; start < p.SessionOrder.Count; start += 8)
        {
            if (start + 8 > p.SessionOrder.Count) { reason = "Only complete 8-session mirrored blocks are valid."; return false; }
            var block = p.SessionOrder.Skip(start).Take(8).ToArray();
            for (int cell = 0; cell < 4; cell++)
            {
                var positions = block.Select((x, i) => (x, i)).Where(x => x.x == cell).Select(x => x.i + 1).ToArray();
                if (positions.Length != 2 || positions.Sum() != 9)
                {
                    reason = "Each 8-session block must repeat every cell twice in mirrored, position-balanced slots.";
                    return false;
                }
            }
        }
        if (Enumerable.Range(0, 4).Any(i => p.SessionOrder.Count(x => x == i) != p.TargetSessionsPerCell))
        {
            reason = "The pre-registered sequence is not balanced at the fixed-N target.";
            return false;
        }
        return true;
    }

    static int[] BuildOrder(int n, int seed)
    {
        var random = new Random(seed);
        var order = new List<int>(n * 4);
        for (int b = 0; b < n / 2; b++)
        {
            int[] half = { 0, 1, 2, 3 };
            for (int i = 3; i > 0; i--) { int j = random.Next(i + 1); (half[i], half[j]) = (half[j], half[i]); }
            order.AddRange(half);
            int[] mirrored = (int[])half.Clone();
            Array.Reverse(mirrored);
            order.AddRange(mirrored);
        }
        return order.ToArray();
    }

    static bool Valid(RawAccelSyncFactor f, double x) => double.IsFinite(x) && (f switch
    {
        RawAccelSyncFactor.SyncSpeed or RawAccelSyncFactor.JumpInput or RawAccelSyncFactor.JumpOutput => x > 0,
        RawAccelSyncFactor.Motivity => x > 1.000000001,
        RawAccelSyncFactor.Gamma => x > 0,
        RawAccelSyncFactor.Smooth => x >= 0 && x <= 1,
        _ => false
    });
    static RawAccelSyncAxis SetFactor(RawAccelSyncAxis axis, RawAccelSyncFactor factor, double value) =>
        factor switch
        {
            RawAccelSyncFactor.JumpInput => axis with {JumpInput=value},
            RawAccelSyncFactor.JumpOutput => axis with {JumpOutput=value},
            RawAccelSyncFactor.SyncSpeed => axis with { SyncSpeed = value },
            RawAccelSyncFactor.Motivity => axis with { Motivity = value },
            RawAccelSyncFactor.Gamma => axis with { Gamma = value },
            RawAccelSyncFactor.Smooth => axis with { Smooth = value },
            _ => axis
        };

    static double Get(RawAccelSyncAxis a, RawAccelSyncFactor f) => f switch
    {
        RawAccelSyncFactor.JumpInput => a.JumpInput,
        RawAccelSyncFactor.JumpOutput => a.JumpOutput,
        RawAccelSyncFactor.SyncSpeed => a.SyncSpeed,
        RawAccelSyncFactor.Motivity => a.Motivity,
        RawAccelSyncFactor.Gamma => a.Gamma,
        RawAccelSyncFactor.Smooth => a.Smooth,
        _ => double.NaN
    };
    static bool NearOne(double x) => double.IsFinite(x) && Math.Abs(x - 1) < 1e-8;
    static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 1e-8;

    public static string DirectoryPath => Paths.DataSubDir("rawaccel/sync-settings-finder");
    static string PathFor(string id) => Path.Combine(DirectoryPath,
        "factorial-interaction-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".json");

    public static IReadOnlyList<RawAccelSyncFactorialInteractionPlan> LoadAll()
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<RawAccelSyncFactorialInteractionPlan>();
            var result = new List<RawAccelSyncFactorialInteractionPlan>();
            foreach (string path in Directory.GetFiles(DirectoryPath, "factorial-interaction-*.json"))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var item = JsonSerializer.Deserialize<RawAccelSyncFactorialInteractionPlan>(stream, Json);
                    if (Validate(item, out _)) result.Add(item!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<RawAccelSyncFactorialInteractionPlan>(); }
    }

    public static RawAccelSyncFactorialInteractionPlan? Load(string id) =>
        LoadAll().FirstOrDefault(x => x.StudyId == id);
    public static RawAccelSyncFactorialInteractionPlan? LoadByBaseline(string runId) =>
        LoadAll().FirstOrDefault(x => x.SourceBaselineRunId == runId);

    public static bool HasStudyForSourceGroup(string experimentGroupId) =>
        !string.IsNullOrWhiteSpace(experimentGroupId)
        && LoadAll().Any(x => string.Equals(x.SourceExperimentGroupId, experimentGroupId, StringComparison.Ordinal));

    public static bool TrySave(RawAccelSyncFactorialInteractionPlan plan, out string reason)
    {
        reason = "";
        if (!Validate(plan, out reason)) return false;
        if (LoadByBaseline(plan.SourceBaselineRunId) != null)
        {
            reason = "This source baseline already has an immutable factorial study. Create a new independent baseline for another design.";
            return false;
        }
        string path = PathFor(plan.StudyId);
        string? temp = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (File.Exists(path)) { reason = "This factorial study ID already exists."; return false; }
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, plan, Json);
            File.Move(temp, path, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temp != null && File.Exists(temp)) File.Delete(temp); } catch { }
            reason = "Could not save factorial interaction plan: " + ex.Message;
            return false;
        }
    }

    public static bool TryComplete(
        string studyId, RawAccelSyncSettingsRunRecord run, DateTimeOffset completedUtc,
        out RawAccelSyncFactorialInteractionPlan? updated, out string reason)
    {
        updated = null; reason = "";
        var plan = Load(studyId);
        if (plan == null) { reason = "Factorial plan is missing or invalid."; return false; }
        var source = RawAccelSyncSettingsHistory.LoadByRunIds(new[] { plan.SourceBaselineRunId }).FirstOrDefault();
        if (!ValidateAgainstSource(plan, source, out reason)) return false;
        int slot = plan.CompletedRunIds.Count;
        if (slot >= plan.SessionOrder.Count) { reason = "The fixed-N factorial schedule is complete."; return false; }
        int cellIndex = plan.SessionOrder[slot];
        var cell = plan.Cells[cellIndex];
        bool acquisitionPolicyMatches = run != null && (plan.SchemaVersion >= 2
            ? plan.AcquisitionPolicy != null && run.SchemaVersion >= 7
                && run.AcquisitionPolicy == plan.AcquisitionPolicy
            : plan.SchemaVersion == 1 && plan.AcquisitionPolicy == null
                && run.SchemaVersion >= 6 && run.AcquisitionPolicy == null);
        bool valid = acquisitionPolicyMatches
            && run != null && run.Metrics.ValidBlocks > 0
            && run.DriverProfileManuallyConfirmed && run.Metrics.CandidateId == cell.CandidateId
            && !run.IsHoldout && run.IsBaseline == (cellIndex == 0)
            && run.CreatedUtc == completedUtc && run.InteractionStudyId == studyId
            && run.InteractionSlotIndex == slot && run.InteractionConditionIndex == cellIndex
            && run.CandidateId == cell.CandidateId && run.ProfileSignature == cell.ProfileSignature
            && run.ExperimentGroupId == studyId && run.ExperimentContextId == plan.ExperimentContextId
            && run.OrderScheduleId == studyId && run.OrderPairCandidateId == cell.CandidateId
            && run.OrderStage == "FactorialInteraction"
            && run.OrderSlotIndex == slot && run.OrderCondition == cell.Code
            && Math.Abs(run.OrderWarmupSeconds - plan.WarmupSeconds) < 1e-9
            && Math.Abs(run.OrderMinimumRestSeconds - plan.MinimumRestSeconds) < 1e-9
            && run.OrderRestAcknowledged
            && (slot == 0 || run.OrderRestElapsedSeconds is { } rest
                && double.IsFinite(rest) && rest >= plan.MinimumRestSeconds)
            && !string.IsNullOrWhiteSpace(run.RunId) && !plan.CompletedRunIds.Contains(run.RunId, StringComparer.Ordinal);
        if (!valid || run == null) { reason = "Run failed the next-cell, profile, manual-confirmation, warm-up/rest or valid-data gate. The slot remains due."; return false; }
        if (plan.LastCompletedUtc is { } previous && (completedUtc - previous).TotalSeconds < plan.MinimumRestSeconds)
        { reason = "Minimum rest since the previous valid session has not elapsed."; return false; }

        var next = plan with
        {
            CompletedRunIds = plan.CompletedRunIds.Concat(new[] { run.RunId }).ToArray(),
            LastCompletedUtc = completedUtc
        };
        if (!Validate(next, out reason)) return false;
        string path = PathFor(studyId);
        string? temp = null;
        try
        {
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, next, Json);
            File.Move(temp, path, overwrite: true);
            updated = next;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temp != null && File.Exists(temp)) File.Delete(temp); } catch { }
            reason = "Could not commit factorial session slot: " + ex.Message;
            return false;
        }
    }

    public static RawAccelSyncFactorialAnalysis? Analyze(
        RawAccelSyncFactorialInteractionPlan plan, IReadOnlyList<RawAccelSyncSettingsRunRecord> allRuns)
    {
        if (allRuns == null || !Validate(plan, out _)
            || plan.CompletedRunIds.Count != plan.SessionOrder.Count) return null;
        var source = allRuns.FirstOrDefault(x => x.RunId == plan.SourceBaselineRunId);
        if (!ValidateAgainstSource(plan, source, out _)) return null;
        var byId = allRuns.Where(x => x.InteractionStudyId == plan.StudyId)
            .GroupBy(x => x.RunId, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var records = new RawAccelSyncSettingsRunRecord[plan.SessionOrder.Count];
        DateTimeOffset previousSessionUtc = plan.RegisteredUtc;
        for (int slot = 0; slot < records.Length; slot++)
        {
            int condition = plan.SessionOrder[slot];
            var cell = plan.Cells[condition];
            if (!byId.TryGetValue(plan.CompletedRunIds[slot], out var run)
                || run.SchemaVersion < 6
                || run.InteractionSlotIndex != slot || run.InteractionConditionIndex != condition
                || run.Metrics.ValidBlocks <= 0 || !run.DriverProfileManuallyConfirmed
                || run.Metrics.CandidateId != cell.CandidateId
                || run.CandidateId != cell.CandidateId
                || run.ProfileSignature != cell.ProfileSignature
                || run.AcquisitionPolicy != plan.AcquisitionPolicy
                || run.ExperimentGroupId != plan.StudyId
                || run.ExperimentContextId != plan.ExperimentContextId
                || run.OrderScheduleId != plan.StudyId
                || run.OrderPairCandidateId != cell.CandidateId
                || run.OrderStage != "FactorialInteraction"
                || run.OrderSlotIndex != slot
                || run.OrderCondition != cell.Code
                || run.OrderWarmupSeconds != plan.WarmupSeconds
                || run.OrderMinimumRestSeconds != plan.MinimumRestSeconds
                || !run.OrderRestAcknowledged
                || (slot > 0 && (run.OrderRestElapsedSeconds is not { } rest
                    || !double.IsFinite(rest) || rest < plan.MinimumRestSeconds))
                || run.IsHoldout
                || run.IsBaseline != (condition == 0)
                || run.CreatedUtc <= previousSessionUtc
                || (slot > 0 && (run.CreatedUtc - previousSessionUtc).TotalSeconds < plan.MinimumRestSeconds))
                return null;
            records[slot] = run;
            previousSessionUtc = run.CreatedUtc;
        }
        var byCell = Enumerable.Range(0, 4).Select(i => records.Where(x => x.InteractionConditionIndex == i).ToArray()).ToArray();
        if (byCell.Any(x => x.Length != plan.TargetSessionsPerCell)) return null;

        double? GetValue(RawAccelSyncTaskMetrics m, string key) => key switch
        {
            "FlickHitRate" => m.FlickHitRate is { } a ? a * 100 : null,
            "MicroHitRate" => m.MicroHitRate is { } b ? b * 100 : null,
            "FlickOvershootRate" => m.FlickOvershootRate is { } c ? c * 100 : null,
            "FlickUnderreachRate" => m.FlickUnderreachRate is { } d ? d * 100 : null,
            "MicroEndpointError" => m.MedianMicroEndpointErrorRadii,
            "TrackingNormalizedErrorRms" => m.TrackingNormalizedErrorRms,
            _ => null
        };

        var results = new List<RawAccelSyncFactorialEndpointResult>();
        var meansByCell = new double[4][];
        for (int i = 0; i < 4; i++) meansByCell[i] = new double[Endpoints.Count];
        for (int e = 0; e < Endpoints.Count; e++)
        {
            var endpoint = Endpoints[e];
            double[][] values = byCell.Select(cell => cell.Select(x => GetValue(x.Metrics, endpoint.MetricKey) ?? double.NaN)
                .Where(double.IsFinite).ToArray()).ToArray();
            if (values.Any(x => x.Length != plan.TargetSessionsPerCell)) return null;
            double[] means = values.Select(x => x.Average()).ToArray();
            for (int i = 0; i < 4; i++) meansByCell[i][e] = means[i];
            var a = RawAccelSyncStatistics.LinearContrastConfidenceInterval(values, new[] { -0.5, 0.5, -0.5, 0.5 }, plan.FamilywiseAlpha, SimultaneousHypotheses);
            var b = RawAccelSyncStatistics.LinearContrastConfidenceInterval(values, new[] { -0.5, -0.5, 0.5, 0.5 }, plan.FamilywiseAlpha, SimultaneousHypotheses);
            var interaction = RawAccelSyncStatistics.LinearContrastConfidenceInterval(values, new[] { 1.0, -1.0, -1.0, 1.0 }, plan.FamilywiseAlpha, SimultaneousHypotheses);
            var mde = plan.Endpoints.First(x => x.MetricKey == endpoint.MetricKey).SmallestMeaningfulDifference;
            RawAccelSyncFactorialContrast? C(string name, RawAccelSyncLinearContrastInterval? x) =>
                x == null ? null : new(name, x.Estimate, x.StandardError, x.DegreesOfFreedom,
                    x.LowerBound, x.UpperBound, mde,
                    x.LowerBound > mde || x.UpperBound < -mde);
            results.Add(new(endpoint.MetricKey, endpoint.DisplayName, endpoint.Unit, means,
                C("Factor A", a), C("Factor B", b), C("A × B", interaction)));
        }

        bool Dominates(int a, int b)
        {
            bool strictly = false;
            for (int i = 0; i < Endpoints.Count; i++)
            {
                double x = meansByCell[a][i], y = meansByCell[b][i];
                bool worse = Endpoints[i].HigherIsBetter ? x < y : x > y;
                bool better = Endpoints[i].HigherIsBetter ? x > y : x < y;
                if (worse) return false;
                if (better) strictly = true;
            }
            return strictly;
        }
        var pareto = Enumerable.Range(0, 4)
            .Where(i => !Enumerable.Range(0, 4).Any(j => j != i && Dominates(j, i))).ToArray();
        bool missing = results.Any(x => x.FactorA == null || x.FactorB == null || x.Interaction == null);
        bool interactionResolved = results.Any(x => x.Interaction?.Meaningful == true);
        bool mainResolved = results.Any(x => x.FactorA?.Meaningful == true || x.FactorB?.Meaningful == true);
        string guidance = missing
            ? "Inconclusive: one or more adjusted contrast intervals are unavailable. Do not refine from incomplete uncertainty."
            : interactionResolved
                ? "A practical A×B interaction is resolved for at least one endpoint. Review all six outcomes and the Pareto cells, then manually register a narrower 2×2 around a defensible region. No driver setting is changed automatically."
                : mainResolved
                    ? "A main effect is resolved, but no A×B interaction met both the registered MDE and adjusted-interval rule. Refine the supported factor separately."
                    : "No main effect or interaction met the registered MDE plus adjusted-interval rule. Stop this local refinement; prefer the baseline/current Pareto trade-off over an unsupported optimum.";
        string? refinementBaseline = pareto.Length == 1 ? Code(pareto[0]) : null;
        double? midpointA = pareto.Length == 1 ? (plan.FactorALevel0 + plan.FactorALevel1) / 2.0 : null;
        double? midpointB = pareto.Length == 1 ? (plan.FactorBLevel0 + plan.FactorBLevel1) / 2.0 : null;
        if (refinementBaseline != null && !missing && (interactionResolved || mainResolved))
            guidance += $" Suggested coarse-to-fine follow-up: manually establish a new independent baseline using Pareto cell {refinementBaseline}, then register a fresh 2×2 using the bracket midpoints A={midpointA:0.####}, B={midpointB:0.####}.";
        else if (refinementBaseline == null && !missing && (interactionResolved || mainResolved))
            guidance += " Multiple Pareto cells remain; do not auto-select a refinement centre. Choose a trade-off deliberately and establish it as a new independent baseline before narrowing.";
        return new(plan.StudyId,
            missing ? "Inconclusive contrasts" : interactionResolved ? "Meaningful interaction detected"
                : mainResolved ? "Main effect detected · no resolved interaction" : "No meaningful local effect resolved",
            results, pareto.Select(i => Code(i)).ToArray(), refinementBaseline, guidance,
            !missing && (interactionResolved || mainResolved) ? refinementBaseline : null,
            !missing && (interactionResolved || mainResolved) ? midpointA : null,
            !missing && (interactionResolved || mainResolved) ? midpointB : null);
    }
}

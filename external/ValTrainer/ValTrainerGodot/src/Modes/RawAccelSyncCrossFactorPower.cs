using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ValTrainer.Modes;

public sealed record RawAccelSyncCrossFactorPowerEndpointInput(
    string MetricKey,
    double PilotStandardDeviation,
    double SmallestMeaningfulDifference);

public sealed record RawAccelSyncCrossFactorPowerEndpointPlan(
    string MetricKey,
    string Task,
    string Metric,
    string FactorA,
    string FactorB,
    string Unit,
    double PilotStandardDeviation,
    double SmallestMeaningfulDifference,
    int RequiredSessionsPerCondition);

public sealed record RawAccelSyncCrossFactorPowerPlan(
    int SchemaVersion,
    string PlanId,
    string ExperimentGroupId,
    string ExperimentContextId,
    string TargetDesignId,
    int TargetDesignVersion,
    string BaselineCandidateId,
    string BaselineProfileSignature,
    IReadOnlyList<string> CandidateIds,
    IReadOnlyList<string> CandidateProfileSignatures,
    DateTimeOffset RegisteredUtc,
    double FamilywiseAlpha,
    double TargetPower,
    int SimultaneousHypotheses,
    IReadOnlyList<RawAccelSyncCrossFactorPowerEndpointPlan> Endpoints,
    int MaximumRequiredSessionsPerCondition,
    int PlannedSessionsPerCondition,
    string PilotDataSource,
    string MdeRationale,
    string SampleSizeMethod,
    string StoppingRule);

public sealed record RawAccelSyncCrossFactorPowerComparison(
    string MetricKey,
    string Task,
    string Metric,
    string FactorA,
    string FactorB,
    string Unit,
    int BaselineSessions,
    int CandidateSessions,
    double? Estimate,
    double? LowerBound,
    double? UpperBound,
    double Mde,
    string Status);

/// <summary>
/// Independent pre-registration for the 30 OA72 target-interaction outcomes. The estimand is
/// candidate-minus-baseline change in the mean per-session interaction RMS, not RMS-versus-zero.
/// Trials and frames are never treated as independent replications.
/// </summary>
public static class RawAccelSyncCrossFactorPowerPlanning
{
    public const string SampleSizeMethod =
        "Balanced independent-session two-sample normal approximation with Bonferroni correction over candidate × 30 interaction hypotheses. Matched-session covariance is not used.";
    public const string JointSampleSizeMethod =
        "Balanced two-sample normal approximation with Bonferroni correction over candidate × 45 interactions (30 OA72 and 15 Tracking). Matched-session covariance is not used.";
    public const string FixedNStoppingRule =
        "Fixed N: no interim efficacy looks and no early stopping. Stop only after the planned number of valid independent sessions per condition; invalid attempts do not count. An inconclusive completed result remains inconclusive; retrospective sample extension is not permitted.";
    public const string MdeEstimand =
        "Smallest practically meaningful absolute candidate-minus-baseline difference in the mean per-session interaction RMS, in the endpoint's registered unit.";

    public sealed record EndpointDefinition(
        string MetricKey, string Task, string Metric, string FactorA, string FactorB, string Unit);

    static readonly (string A, string B)[] Pairs =
    {
        ("Distance", "Angular size"),
        ("Distance", "Amplitude"),
        ("Distance", "Direction"),
        ("Angular size", "Amplitude"),
        ("Angular size", "Direction"),
        ("Amplitude", "Direction"),
    };

    static readonly (string Task, string Metric, string Unit)[] Metrics =
    {
        ("Flick", "HitRate", "proportion"),
        ("Flick", "OvershootRate", "proportion"),
        ("Flick", "UnderreachRate", "proportion"),
        ("Micro", "HitRate", "proportion"),
        ("Micro", "EndpointError", "target radii"),
    };

    public static IReadOnlyList<EndpointDefinition> EndpointDefinitions =>
        Metrics.SelectMany(metric => Pairs.Select(pair => new EndpointDefinition(
                BuildMetricKey(metric.Task, metric.Metric, pair.A, pair.B),
                metric.Task, metric.Metric, pair.A, pair.B, metric.Unit)))
            .ToArray();

    public static IReadOnlyList<EndpointDefinition> DefinitionsFor(bool includeTracking) =>
        includeTracking ? EndpointDefinitions.Concat(RawAccelSyncTrackingCrossFactorDesign.PowerEndpoints).ToArray()
            : EndpointDefinitions;

    public static string BuildMetricKey(string task, string metric, string factorA, string factorB) =>
        string.Join("|", task, metric, factorA, factorB);

    public static int? RoundToBalancedSessionsPerCondition(int requiredSessions)
    {
        const int blockSize = RawAccelSyncProfileOrder.SessionsPerConditionPerBlock;
        if (requiredSessions < 3 || requiredSessions > int.MaxValue - blockSize + 1) return null;
        return ((requiredSessions + blockSize - 1) / blockSize) * blockSize;
    }

    public static string PlanFilePath(string groupId)
    {
        byte[] identity = Encoding.UTF8.GetBytes(groupId ?? "");
        string key = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(RawAccelSyncSettingsHistory.DirectoryPath, "cross-factor-power-plan-" + key + ".json");
    }

    public static RawAccelSyncCrossFactorPowerPlan? Load(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return null;
        try
        {
            string path = PlanFilePath(groupId);
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var plan = JsonSerializer.Deserialize<RawAccelSyncCrossFactorPowerPlan>(stream);
            return Validate(plan, groupId, out _) ? plan : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static bool Validate(
        RawAccelSyncCrossFactorPowerPlan? plan,
        string expectedGroupId,
        out string reason)
    {
        reason = "";
        bool includeTracking = plan?.SchemaVersion == 2;
        var definitions = DefinitionsFor(includeTracking);
        if (plan == null || plan.SchemaVersion is not (1 or 2)
            || string.IsNullOrWhiteSpace(expectedGroupId)
            || !string.Equals(plan.ExperimentGroupId, expectedGroupId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(plan.PlanId)
            || string.IsNullOrWhiteSpace(plan.ExperimentContextId)
            || !string.Equals(plan.TargetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal)
            || plan.TargetDesignVersion != RawAccelSyncCrossFactorDesign.Version
            || string.IsNullOrWhiteSpace(plan.BaselineCandidateId)
            || string.IsNullOrWhiteSpace(plan.BaselineProfileSignature)
            || plan.CandidateIds == null || plan.CandidateIds.Count == 0
            || plan.CandidateIds.Any(string.IsNullOrWhiteSpace)
            || plan.CandidateIds.Distinct(StringComparer.Ordinal).Count() != plan.CandidateIds.Count
            || plan.CandidateProfileSignatures == null
            || plan.CandidateProfileSignatures.Count != plan.CandidateIds.Count
            || plan.CandidateProfileSignatures.Any(string.IsNullOrWhiteSpace)
            || plan.CandidateProfileSignatures.Distinct(StringComparer.Ordinal).Count() != plan.CandidateProfileSignatures.Count
            || plan.CandidateProfileSignatures.Contains(plan.BaselineProfileSignature, StringComparer.Ordinal)
            || plan.CandidateIds.Contains(plan.BaselineCandidateId, StringComparer.Ordinal)
            || plan.RegisteredUtc == default
            || !double.IsFinite(plan.FamilywiseAlpha) || plan.FamilywiseAlpha <= 0 || plan.FamilywiseAlpha >= 0.5
            || !double.IsFinite(plan.TargetPower) || plan.TargetPower <= 0.5 || plan.TargetPower >= 1
            || plan.SimultaneousHypotheses != plan.CandidateIds.Count * definitions.Count
            || plan.Endpoints == null || plan.Endpoints.Count != definitions.Count || plan.Endpoints.Any(x => x == null)
            || plan.Endpoints.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != definitions.Count
            || string.IsNullOrWhiteSpace(plan.PilotDataSource)
            || string.IsNullOrWhiteSpace(plan.MdeRationale)
            || !string.Equals(plan.SampleSizeMethod, includeTracking ? JointSampleSizeMethod : SampleSizeMethod, StringComparison.Ordinal)
            || !string.Equals(plan.StoppingRule, FixedNStoppingRule, StringComparison.Ordinal))
        {
            reason = "The cross-factor power plan failed schema, OA72 identity, multiplicity, fixed-N or required-input validation.";
            return false;
        }

        int maximum = 0;
        foreach (var definition in definitions)
        {
            var endpoint = plan.Endpoints.FirstOrDefault(x =>
                string.Equals(x.MetricKey, definition.MetricKey, StringComparison.Ordinal));
            if (endpoint == null
                || endpoint.Task != definition.Task || endpoint.Metric != definition.Metric
                || endpoint.FactorA != definition.FactorA || endpoint.FactorB != definition.FactorB
                || endpoint.Unit != definition.Unit
                || !double.IsFinite(endpoint.PilotStandardDeviation) || endpoint.PilotStandardDeviation <= 0
                || !double.IsFinite(endpoint.SmallestMeaningfulDifference) || endpoint.SmallestMeaningfulDifference <= 0)
            {
                reason = $"Interaction endpoint '{definition.MetricKey}' has missing or invalid SD/MDE inputs or metadata.";
                return false;
            }

            int? expected = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                endpoint.PilotStandardDeviation,
                endpoint.SmallestMeaningfulDifference,
                plan.FamilywiseAlpha,
                plan.TargetPower,
                plan.SimultaneousHypotheses);
            if (expected == null || expected.Value != endpoint.RequiredSessionsPerCondition)
            {
                reason = $"Interaction endpoint '{definition.MetricKey}' has an inconsistent sample-size calculation.";
                return false;
            }
            maximum = Math.Max(maximum, expected.Value);
        }

        int? rounded = RoundToBalancedSessionsPerCondition(maximum);
        if (rounded == null || maximum != plan.MaximumRequiredSessionsPerCondition
            || rounded.Value != plan.PlannedSessionsPerCondition)
        {
            reason = "The interaction fixed-N target does not match the maximum endpoint requirement rounded to complete balanced blocks.";
            return false;
        }
        return true;
    }

    public static bool TrySave(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        double familywiseAlpha,
        double targetPower,
        string pilotDataSource,
        string mdeRationale,
        IReadOnlyList<RawAccelSyncCrossFactorPowerEndpointInput> endpointInputs,
        out RawAccelSyncCrossFactorPowerPlan? savedPlan,
        out string reason,
        bool includeTracking = false)
    {
        savedPlan = null;
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupRecords[0].ExperimentGroupId, StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(groupRecords[0].ExperimentGroupId))
        {
            reason = "A single non-empty experiment group is required.";
            return false;
        }

        string groupId = groupRecords[0].ExperimentGroupId;
        string path = PlanFilePath(groupId);
        if (File.Exists(path) || Load(groupId) != null)
        {
            reason = "An OA72 interaction Power/MDE plan already exists for this group and is immutable.";
            return false;
        }
        if (RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId).Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId)))
        {
            reason = "Interaction Power/MDE must be registered before any scheduled screening or holdout run. Existing observations remain exploratory; start a fresh OA72 baseline group.";
            return false;
        }
        var primaryPlan = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        if (primaryPlan == null || !RawAccelSyncPowerPlanning.Validate(primaryPlan, groupId, out _))
        {
            reason = "Register the existing six-primary-endpoint Power plan first. The OA72 interaction plan is separate and does not replace it.";
            return false;
        }
        if (!double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 0.5
            || !double.IsFinite(targetPower) || targetPower <= 0.5 || targetPower >= 1
            || string.IsNullOrWhiteSpace(pilotDataSource) || string.IsNullOrWhiteSpace(mdeRationale))
        {
            reason = "Enter a valid family-wise alpha, target power, pilot source and practical MDE rationale.";
            return false;
        }

        var baselineRecords = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout
            && x.Metrics.ValidBlocks > 0 && x.DriverProfileManuallyConfirmed).OrderBy(x => x.CreatedUtc).ToArray();
        var baseline = baselineRecords.FirstOrDefault();
        if (baseline == null
            || baseline.TargetDesignId != RawAccelSyncCrossFactorDesign.DesignId
            || baseline.TargetDesignVersion != RawAccelSyncCrossFactorDesign.Version
            || !string.Equals(baseline.CandidateId, primaryPlan.BaselineCandidateId, StringComparison.Ordinal)
            || !string.Equals(baseline.ProfileSignature, primaryPlan.BaselineProfileSignature, StringComparison.Ordinal)
            || !string.Equals(baseline.ExperimentContextId, primaryPlan.ExperimentContextId, StringComparison.Ordinal)
            || !RawAccelSyncCrossFactorDesign.ValidateRun(baseline.TrialCaptures, baseline.TargetDesignId).IsValid)
        {
            reason = "A valid OA72 baseline matching the primary Power plan is required.";
            return false;
        }
        if (baselineRecords.Any(x => !string.Equals(x.ProfileSignature, baseline.ProfileSignature, StringComparison.Ordinal)
            || !string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)
            || x.TargetDesignId != RawAccelSyncCrossFactorDesign.DesignId
            || x.TargetDesignVersion != RawAccelSyncCrossFactorDesign.Version
            || !string.Equals(x.ExperimentContextId, baseline.ExperimentContextId, StringComparison.Ordinal)
            || !RawAccelSyncCrossFactorDesign.ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid))
        {
            reason = "Exploratory baseline runs do not share one OA72 identity, profile signature and experiment context.";
            return false;
        }

        foreach (var candidateId in primaryPlan.CandidateIds)
        {
            int index = Array.FindIndex(primaryPlan.CandidateIds.ToArray(), x => x == candidateId);
            var previews = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout
                && x.Metrics.ValidBlocks > 0 && x.CandidateId == candidateId).ToArray();
            var signature = index >= 0 ? primaryPlan.CandidateProfileSignatures[index] : "";
            if (previews.Length == 0 || previews.Any(x => !x.DriverProfileManuallyConfirmed
                || x.TargetDesignId != RawAccelSyncCrossFactorDesign.DesignId
                || x.TargetDesignVersion != RawAccelSyncCrossFactorDesign.Version
                || x.ProfileSignature != signature
                || x.ExperimentContextId != baseline.ExperimentContextId
                || !RawAccelSyncCrossFactorDesign.ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid))
            {
                reason = $"Candidate '{candidateId}' needs at least one valid OA72 preview with the exact pre-registered profile signature and experiment context.";
                return false;
            }
        }

        if (includeTracking && groupRecords.Any(x => x.Metrics.ValidBlocks > 0
            && (x.IsBaseline || primaryPlan.CandidateIds.Contains(x.CandidateId))
            && !RawAccelSyncTrackingCrossFactorDesign.HasValidCells(x)))
        {
            reason = "Tracking power requires the same complete, validated 27-condition design for every preview.";
            return false;
        }
        var definitions = DefinitionsFor(includeTracking);
        if (endpointInputs == null || endpointInputs.Count != definitions.Count
            || endpointInputs.Any(x => x == null)
            || endpointInputs.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != definitions.Count
            || definitions.Any(x => !endpointInputs.Any(input => input.MetricKey == x.MetricKey)))
        {
            reason = $"Enter one session-level pilot SD and one practical MDE for each of the {definitions.Count} interaction outcomes.";
            return false;
        }

        int hypotheses;
        try { hypotheses = checked(primaryPlan.CandidateIds.Count * definitions.Count); }
        catch (OverflowException) { reason = "The candidate × interaction endpoint family is too large."; return false; }

        var endpointPlans = new List<RawAccelSyncCrossFactorPowerEndpointPlan>(definitions.Count);
        int maximumRequired = 0;
        foreach (var definition in definitions)
        {
            var input = endpointInputs.First(x => x.MetricKey == definition.MetricKey);
            if (!double.IsFinite(input.PilotStandardDeviation) || input.PilotStandardDeviation <= 0
                || !double.IsFinite(input.SmallestMeaningfulDifference) || input.SmallestMeaningfulDifference <= 0)
            {
                reason = $"{definition.MetricKey}: pilot SD and MDE must be finite positive values in {definition.Unit}.";
                return false;
            }
            int? required = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                input.PilotStandardDeviation, input.SmallestMeaningfulDifference,
                familywiseAlpha, targetPower, hypotheses);
            if (required == null)
            {
                reason = $"{definition.MetricKey}: sample-size calculation failed. Review pilot SD, MDE, alpha and power.";
                return false;
            }
            maximumRequired = Math.Max(maximumRequired, required.Value);
            endpointPlans.Add(new RawAccelSyncCrossFactorPowerEndpointPlan(
                definition.MetricKey, definition.Task, definition.Metric,
                definition.FactorA, definition.FactorB, definition.Unit,
                input.PilotStandardDeviation, input.SmallestMeaningfulDifference, required.Value));
        }

        int? planned = RoundToBalancedSessionsPerCondition(maximumRequired);
        if (planned == null)
        {
            reason = "The calculated interaction N cannot be represented in complete four-per-condition balance blocks.";
            return false;
        }

        var plan = new RawAccelSyncCrossFactorPowerPlan(
            includeTracking ? 2 : 1, Guid.NewGuid().ToString("N"), groupId, baseline.ExperimentContextId,
            RawAccelSyncCrossFactorDesign.DesignId, RawAccelSyncCrossFactorDesign.Version,
            baseline.CandidateId, baseline.ProfileSignature,
            primaryPlan.CandidateIds.ToArray(), primaryPlan.CandidateProfileSignatures.ToArray(),
            DateTimeOffset.UtcNow, familywiseAlpha, targetPower, hypotheses,
            endpointPlans, maximumRequired, planned.Value,
            pilotDataSource.Trim(), mdeRationale.Trim(), includeTracking ? JointSampleSizeMethod : SampleSizeMethod, FixedNStoppingRule);

        if (!Validate(plan, groupId, out reason)) return false;
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(RawAccelSyncSettingsHistory.DirectoryPath);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, plan, new JsonSerializerOptions { WriteIndented = true });
            File.Move(temporary, path, overwrite: false);
            savedPlan = plan;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the immutable OA72 interaction Power/MDE plan: " + ex.Message;
            return false;
        }
    }

    // Pilot variability uses one unscheduled baseline per prior group plus the
    // current preview, never candidate outcomes or committed schedule sessions.
    internal static RawAccelSyncSettingsRunRecord[] PilotBaselines(
        IEnumerable<RawAccelSyncSettingsRunRecord> history, RawAccelSyncSettingsRunRecord reference) =>
        history.Where(x => x.IsBaseline && !x.IsHoldout && x.DriverProfileManuallyConfirmed
                && x.CreatedUtc <= reference.CreatedUtc && x.Metrics.ValidBlocks > 0
                && !string.IsNullOrWhiteSpace(x.RunId) && !string.IsNullOrWhiteSpace(x.ExperimentGroupId)
                && string.IsNullOrWhiteSpace(x.OrderScheduleId) && string.IsNullOrWhiteSpace(x.InteractionStudyId)
                && x.CandidateId == reference.CandidateId && x.ProfileSignature == reference.ProfileSignature
                && x.TargetDesignId == reference.TargetDesignId && x.TargetDesignVersion == reference.TargetDesignVersion
                && x.TrackingCrossFactorDesignId == reference.TrackingCrossFactorDesignId
                && x.TrackingCrossFactorDesignVersion == reference.TrackingCrossFactorDesignVersion
                && x.AcquisitionPolicy == reference.AcquisitionPolicy
                && RawAccelSyncSettingsHistory.SameExperimentContext(reference, x, out _))
            .OrderBy(x => x.CreatedUtc).DistinctBy(x => x.RunId).DistinctBy(x => x.ExperimentGroupId).ToArray();

    internal static Dictionary<string, double> PilotDeviations(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> sessions, bool interactions)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (sessions.Count < 2) return result;
        void Add(string key, IEnumerable<double> observations)
        {
            var values = observations.ToArray();
            if (values.Length != sessions.Count || !values.All(double.IsFinite)) return;
            double mean = values.Average();
            double sd = Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / (values.Length - 1));
            if (sd > 0 && double.IsFinite(sd)) result[key] = sd;
        }
        if (!interactions)
        {
            foreach (var endpoint in RawAccelSyncPowerPlanning.EndpointDefinitions)
                Add(endpoint.MetricKey, sessions.Select(x => (endpoint.MetricKey switch
                {
                    "FlickHitRate" => x.Metrics.FlickHitRate * 100,
                    "MicroHitRate" => x.Metrics.MicroHitRate * 100,
                    "FlickOvershootRate" => x.Metrics.FlickOvershootRate * 100,
                    "FlickUnderreachRate" => x.Metrics.FlickUnderreachRate * 100,
                    "MicroEndpointError" => x.Metrics.MedianMicroEndpointErrorRadii,
                    "TrackingNormalizedErrorRms" => x.Metrics.TrackingNormalizedErrorRms,
                    _ => null
                }) ?? double.NaN));
            return result;
        }
        if (sessions.Any(x => x.TargetDesignId != RawAccelSyncCrossFactorDesign.DesignId
            || !RawAccelSyncCrossFactorDesign.ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid)) return result;
        var values = RawAccelSyncCrossFactorDesign.ComputeSessionValues(sessions)
            .Concat(RawAccelSyncTrackingCrossFactorDesign.SessionValues(sessions));
        foreach (var group in values.GroupBy(x => x.MetricKey))
            Add(group.Key, group.Select(x => x.InteractionRms));
        return result;
    }

    public static IReadOnlyList<RawAccelSyncCrossFactorPowerComparison> Compare(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records,
        RawAccelSyncCrossFactorPowerPlan plan,
        string candidateId,
        int effectiveTarget = 0)
    {
        if (plan == null || !Validate(plan, plan.ExperimentGroupId, out _))
            return Array.Empty<RawAccelSyncCrossFactorPowerComparison>();
        int candidateIndex = Array.IndexOf(plan.CandidateIds.ToArray(), candidateId);
        if (candidateIndex < 0) return Array.Empty<RawAccelSyncCrossFactorPowerComparison>();
        int target = Math.Max(effectiveTarget, plan.PlannedSessionsPerCondition);
        string candidateSignature = plan.CandidateProfileSignatures[candidateIndex];

        var candidateRuns = records.Where(x => x.ExperimentGroupId == plan.ExperimentGroupId
            && !x.IsHoldout && x.DriverProfileManuallyConfirmed && string.IsNullOrWhiteSpace(x.InteractionStudyId)
            && x.OrderStage == RawAccelSyncProfileOrder.StageScreening
            && x.OrderPairCandidateId == candidateId
            && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
            && x.TargetDesignId == plan.TargetDesignId
            && x.TargetDesignVersion == plan.TargetDesignVersion
            && x.ExperimentContextId == plan.ExperimentContextId
            && (x.IsBaseline
                ? x.CandidateId == plan.BaselineCandidateId
                    && x.ProfileSignature == plan.BaselineProfileSignature
                : x.CandidateId == candidateId && x.ProfileSignature == candidateSignature)
            && x.Metrics.ValidBlocks > 0
            && RawAccelSyncCrossFactorDesign.ValidateRun(x.TrialCaptures, x.TargetDesignId).IsValid)
            .ToArray();
        if (candidateRuns.Length == 0) return Array.Empty<RawAccelSyncCrossFactorPowerComparison>();
        if (candidateRuns.Select(x => x.OrderScheduleId).Distinct(StringComparer.Ordinal).Count() != 1)
            return Array.Empty<RawAccelSyncCrossFactorPowerComparison>();
        candidateRuns = candidateRuns.DistinctBy(x => x.RunId).ToArray();
        var sessionValues = RawAccelSyncCrossFactorDesign.GetSessionInteractionValues(candidateRuns).ToList();
        if (plan.SchemaVersion == 2)
            sessionValues.AddRange(RawAccelSyncTrackingCrossFactorDesign.SessionValues(candidateRuns));
        var definitions = DefinitionsFor(plan.SchemaVersion == 2);
        var results = new List<RawAccelSyncCrossFactorPowerComparison>(definitions.Count);

        foreach (var definition in definitions)
        {
            var baseline = sessionValues.Where(x => x.MetricKey == definition.MetricKey && x.IsBaseline)
                .Select(x => x.InteractionRms).ToArray();
            var candidate = sessionValues.Where(x => x.MetricKey == definition.MetricKey && !x.IsBaseline
                    && x.CandidateId == candidateId)
                .Select(x => x.InteractionRms).ToArray();
            var endpoint = plan.Endpoints.First(x => x.MetricKey == definition.MetricKey);
            // Fixed-N inference is intentionally unavailable until both independent arms
            // have reached the pre-registered count. No interim efficacy looks are reported.
            bool fixedNReached = baseline.Count(double.IsFinite) == target && candidate.Count(double.IsFinite) == target;
            var interval = fixedNReached
                ? RawAccelSyncStatistics.IndependentMeanDifferenceConfidenceInterval(
                    baseline, candidate, plan.FamilywiseAlpha, plan.SimultaneousHypotheses)
                : null;

            string status = !fixedNReached
                ? $"INCONCLUSIVE · fixed-N incomplete (need {target} per condition)"
                : interval == null ? "INCONCLUSIVE · insufficient independent sessions or estimable variance"
                : interval.LowerBound > endpoint.SmallestMeaningfulDifference
                    || interval.UpperBound < -endpoint.SmallestMeaningfulDifference
                    ? "PRACTICALLY RESOLVED · adjusted interval lies beyond the ±MDE band"
                    : interval.LowerBound > -endpoint.SmallestMeaningfulDifference
                        && interval.UpperBound < endpoint.SmallestMeaningfulDifference
                        ? "WITHIN MDE · adjusted interval is fully inside the practical-equivalence band"
                        : "INCONCLUSIVE · adjusted interval overlaps an MDE boundary";

            results.Add(new RawAccelSyncCrossFactorPowerComparison(
                definition.MetricKey, definition.Task, definition.Metric,
                definition.FactorA, definition.FactorB, definition.Unit,
                baseline.Count(double.IsFinite), candidate.Count(double.IsFinite),
                interval?.CandidateMinusBaselineMean, interval?.LowerBound, interval?.UpperBound,
                endpoint.SmallestMeaningfulDifference, status));
        }
        return results;
    }
}

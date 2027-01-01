using ValTrainer.Core;

namespace ValTrainer.Modes;

public enum RawAccelDpiNormalizationState
{
    Unknown,
    Disabled,
    Enabled
}

public enum RawAccelSyncSpeedUnit
{
    Unknown,
    CountsPerMillisecond,
    NormalizedInchesPerSecond
}

public sealed record RawAccelSyncSpeedBracket(
    double Minimum,
    double Maximum,
    double ScaleFromReference,
    int MouseSensorDpi,
    RawAccelDpiNormalizationState Normalization,
    RawAccelSyncSpeedUnit Unit)
{
    public IReadOnlyList<double> CoarseCandidates(int count = 5)
    {
        count = Math.Clamp(count, 2, 21);
        var values = new List<double>(count);
        for (int i = 0; i < count; i++)
            values.Add(Minimum + (Maximum - Minimum) * i / (count - 1));
        return values;
    }

    public IReadOnlyList<double> RefinementCandidates(double centre, double referenceStep = 0.5)
    {
        if (!double.IsFinite(centre) || !double.IsFinite(referenceStep) || referenceStep <= 0)
            return Array.Empty<double>();
        double step = referenceStep * ScaleFromReference;
        return new[] { centre - step, centre - step / 2, centre, centre + step / 2, centre + step }
            .Where(x => x >= Minimum && x <= Maximum)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
    }
}

public sealed record RawAccelSyncDpiResolution(
    bool IsKnown,
    string Status,
    int MouseSensorDpi,
    double? RawAccelDeviceDpi,
    RawAccelDpiNormalizationState Normalization,
    RawAccelSyncSpeedUnit Unit,
    string Source,
    string DeviceIdentity,
    double? ScaleFrom400Dpi,
    double? SyncSpeedMinimum,
    double? SyncSpeedMaximum)
{
    public double DomainScale { get; init; } = 1.0;

    public RawAccelSyncSpeedBracket? Bracket => IsKnown
        && ScaleFrom400Dpi is { } scale
        && SyncSpeedMinimum is { } min
        && SyncSpeedMaximum is { } max
        ? new RawAccelSyncSpeedBracket(min, max, scale, MouseSensorDpi, Normalization, Unit)
        : null;
}

public sealed record RawAccelSynchronousPreflight(
    bool CanRun,
    string Status,
    RawAccelSettingsService.Profile? Profile,
    RawAccelSettingsService.Device? MatchedDevice,
    string ProfileResolution,
    RawAccelSyncDpiResolution Dpi,
    double? OutputDpi,
    bool OutputDpiIsStandard,
    bool HasStatefulSmoothing,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> BlockingReasons);

public readonly record struct RawAccelSyncCurveResponse(
    double InputSpeed,
    double OutputVelocity,
    double EffectiveSensitivity,
    double ActualGain,
    double? ResponseElasticity,
    double TransitionProgress);

public sealed record RawAccelSyncSpeedCandidateCurve(
    double SyncSpeed,
    IReadOnlyList<RawAccelSyncCurveResponse> Samples);

public sealed record RawAccelSyncCurveSummary(
    double LowPlateau,
    double HighPlateau,
    double? TransitionStartSpeed,
    double? TransitionEndSpeed,
    double? TransitionWidthRatio,
    double? SteepestTransitionSpeed,
    double? MaximumResponseElasticity,
    double? SpeedAtMaximumElasticity,
    int LowRegionSamples,
    int TransitionRegionSamples,
    int HighRegionSamples);

public sealed record RawAccelSyncDiagnosis(
    string Pattern,
    IReadOnlyList<string> PlausibleCauses,
    string DiscriminatingNextTest,
    string Confidence)
{
    public string TheoreticalEvidence { get; init; } = "Not supplied.";
    public string GameplayEvidence { get; init; } = "Not supplied.";
    public string ContextEvidence { get; init; } = "Not supplied.";
}

public sealed record RawAccelSyncTaskMetrics(
    string CandidateId,
    int FlickTrials = 0,
    int FlickHits = 0,
    double? MedianFlickSpawnToClickMs = null,
    double? FlickOvershootRate = null,
    double? MedianFlickOvershootRadii = null,
    double? FlickUnderreachRate = null,
    double? MedianFlickUnderreachRadii = null,
    int MicroTrials = 0,
    int MicroHits = 0,
    double? MedianMicroEndpointErrorRadii = null,
    double? MicroCorrectionCount = null,
    double? MicroPathEfficiency = null,
    double? TrackingNormalizedErrorRms = null,
    double? TrackingJitterRms = null,
    double? TrackingLagMs = null,
    double? TrackingReversalError = null,
    double? ComfortScore = null,
    int ValidBlocks = 0,
    int DroppedSamples = 0,
    double? MedianFlickStableAcquisitionMs = null,
    int FlickStableAcquisitionCount = 0,
    double? FlickFirstEntryTimeMs = null,
    double? FlickMovementOnsetLatencyMs = null,
    double? FlickMovementToFirstEntryMs = null,
    double? FlickFirstEntryToClickMs = null,
    double? FlickOnTargetDwellBeforeClickMs = null,
    double? FlickMeanNormalizedError = null,
    double? FlickP95NormalizedError = null,
    double? FlickMeanCrossTrackErrorDeg = null,
    double? MicroFirstEntryTimeMs = null,
    double? MicroMovementOnsetLatencyMs = null,
    double? MicroMovementToFirstEntryMs = null,
    double? MicroFirstEntryToClickMs = null,
    double? MicroOnTargetDwellBeforeClickMs = null,
    double? MicroMeanNormalizedError = null,
    double? MicroP95NormalizedError = null,
    double? MicroCrossTrackMissRadii = null,
    double? TrackingMeanNormalizedError = null,
    double? TrackingP95NormalizedError = null,
    double? TrackingJitterRmsDegrees = null,
    double? TrackingJitterP95Radii = null,
    double? TrackingDominantJitterFrequencyHz = null,
    double? TrackingReversalLagMs = null,
    double? TrackingReversalLeadMs = null,
    double? TrackingReacquisitionMs = null,
    double? FittsMeanThroughputBitsPerSecond = null,
    int FittsSequenceCount = 0,
    double? MedianMicroStableAcquisitionMs = null,
    int MicroStableAcquisitionCount = 0,
    double? MicroFirstEntryToStableMs = null,
    double? TrackingFirstEntryMs = null,
    double? TrackingStableAcquisitionMs = null,
    double? TrackingFirstEntryToStableMs = null,
    double? TrackingStableReacquisitionMs = null,
    int TrackingStableReacquisitionCount = 0,
    int TrackingTargetExitCount = 0,
    int TrackingTargetReentryCount = 0,
    int TrackingStableAcquisitionCount = 0,
    int TrackingTargetReversalCount = 0,
    int MicroAcquisitionCriteriaTrials = 0,
    int TrackingAcquisitionCriteriaSessions = 0)
{
    public double? FlickStableAcquisitionRate => FlickTrials > 0
        ? (double)FlickStableAcquisitionCount / FlickTrials : null;
    public double? MicroStableAcquisitionRate => MicroAcquisitionCriteriaTrials > 0
        ? (double)MicroStableAcquisitionCount / MicroAcquisitionCriteriaTrials : null;
    public double? TrackingStableAcquisitionRate => TrackingAcquisitionCriteriaSessions > 0
        ? (double)TrackingStableAcquisitionCount / TrackingAcquisitionCriteriaSessions : null;
    public double? FlickHitRate => FlickTrials > 0 ? (double)FlickHits / FlickTrials : null;
    public double? MicroHitRate => MicroTrials > 0 ? (double)MicroHits / MicroTrials : null;
}

/// <summary>
/// Immutable task-specific stable-acquisition criteria. Flick retains the existing 80 ms criterion;
/// Micro and Tracking dwell durations are explicitly registered by the player before any scheduled comparison.
/// </summary>
public sealed record RawAccelSyncAcquisitionPolicy(
    int SchemaVersion,
    string ExperimentGroupId,
    DateTimeOffset RegisteredUtc,
    double FlickStableDwellMs,
    double MicroStableDwellMs,
    double TrackingStableDwellMs,
    double TrackingReacquisitionDwellMs,
    string Rationale);

public static class RawAccelSyncAcquisitionPolicyValidation
{
    public const double ExistingFlickStableDwellMs = 80.0;
    public const double MaximumTaskDwellMs = 20_000.0;

    public static bool Validate(
        RawAccelSyncAcquisitionPolicy? policy, string expectedExperimentGroupId, out string reason)
    {
        reason = "";
        bool ValidDwell(double value) => double.IsFinite(value) && value > 0 && value <= MaximumTaskDwellMs;
        if (policy == null || policy.SchemaVersion != 1
            || string.IsNullOrWhiteSpace(expectedExperimentGroupId)
            || !string.Equals(policy.ExperimentGroupId, expectedExperimentGroupId, StringComparison.Ordinal)
            || policy.RegisteredUtc == default
            || !double.IsFinite(policy.FlickStableDwellMs)
            || Math.Abs(policy.FlickStableDwellMs - ExistingFlickStableDwellMs) > 1e-9
            || !ValidDwell(policy.MicroStableDwellMs)
            || !ValidDwell(policy.TrackingStableDwellMs)
            || !ValidDwell(policy.TrackingReacquisitionDwellMs)
            || string.IsNullOrWhiteSpace(policy.Rationale)
            || policy.Rationale.Trim().Length > 1000)
        {
            reason = "Acquisition policy must match this experiment group, retain Flick at 80 ms, provide finite positive Micro/Tracking dwell values no greater than the 20 s task window, and include a rationale.";
            return false;
        }
        return true;
    }
}

public sealed record RawAccelSyncRecommendation(
    string Status,
    string? CandidateId,
    IReadOnlyList<string> ParetoCandidateIds,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Tradeoffs,
    string Confidence);


public sealed record RawAccelSyncTaskExperience(
    string Task,
    DateTimeOffset CapturedUtc,
    int ControlQuality,
    int Smoothness,
    int Confidence,
    int Effort,
    int Fatigue,
    bool Interrupted,
    double RestDurationSeconds);

public static class RawAccelSyncTaskExperienceValidation
{
    public static readonly IReadOnlyList<string> RequiredTasks = new[] { "Flick", "Micro", "Tracking" };

    public static bool Validate(IReadOnlyList<RawAccelSyncTaskExperience>? captures, out string reason)
    {
        reason = "";
        if (captures == null || captures.Count != RequiredTasks.Count
            || captures.Any(x => x == null)
            || captures.Select(x => x.Task).Distinct(StringComparer.Ordinal).Count() != RequiredTasks.Count
            || RequiredTasks.Any(task => !captures.Any(x => string.Equals(x.Task, task, StringComparison.Ordinal))))
        {
            reason = "Human feedback must contain exactly one capture for each scored task: Flick, Micro and Tracking.";
            return false;
        }

        foreach (var capture in captures)
        {
            if (capture == null || capture.CapturedUtc == default
                || capture.ControlQuality is < 1 or > 7
                || capture.Smoothness is < 1 or > 7
                || capture.Confidence is < 1 or > 7
                || capture.Effort is < 1 or > 7
                || capture.Fatigue is < 1 or > 7
                || !double.IsFinite(capture.RestDurationSeconds)
                || capture.RestDurationSeconds < 0)
            {
                reason = $"Human feedback for '{capture?.Task ?? "unknown"}' has a missing timestamp, invalid 1–7 rating, or invalid rest duration.";
                return false;
            }
        }
        return true;
    }
}

public sealed record RawAccelSyncTaskPriorityPolicy(
    int SchemaVersion,
    string ExperimentGroupId,
    DateTimeOffset RegisteredUtc,
    string PriorityMode,
    double FlickWeightPercent,
    double MicroWeightPercent,
    double TrackingWeightPercent,
    string Rationale);

public sealed record RawAccelSyncTaskPriorityScore(
    string CandidateId,
    double FlickScore,
    double MicroScore,
    double TrackingScore,
    double OverallScore);

/// <summary>
/// Applies the player's pre-registered task preference only within the objective Pareto frontier.
/// Each task score is the mean of practical improvements measured in the corresponding registered MDE units.
/// This is a transparent decision utility, not an inferential endpoint or a replacement for holdout guardrails.
/// </summary>
public static class RawAccelSyncTaskPriority
{
    public const string Balanced = "Balanced";
    public const string FlickPriority = "Flick";
    public const string TrackingPriority = "Tracking";
    public const string WeightingMethod =
        "For each task, average its endpoint improvements divided by their registered MDE; combine the three task scores using the pre-registered positive task weights.";
    public const string GuardrailPolicy =
        "Weights are applied only among objective Pareto candidates. The six registered holdout non-inferiority guardrails remain mandatory and cannot be overridden by task weights.";

    public static bool Validate(
        RawAccelSyncTaskPriorityPolicy? policy,
        string expectedGroupId,
        out string reason)
    {
        reason = "";
        if (policy == null
            || policy.SchemaVersion != 1
            || string.IsNullOrWhiteSpace(expectedGroupId)
            || !string.Equals(policy.ExperimentGroupId, expectedGroupId, StringComparison.Ordinal)
            || policy.RegisteredUtc == default
            || policy.PriorityMode is not (Balanced or FlickPriority or TrackingPriority)
            || !double.IsFinite(policy.FlickWeightPercent)
            || !double.IsFinite(policy.MicroWeightPercent)
            || !double.IsFinite(policy.TrackingWeightPercent)
            || policy.FlickWeightPercent <= 0
            || policy.MicroWeightPercent <= 0
            || policy.TrackingWeightPercent <= 0
            || Math.Abs(policy.FlickWeightPercent + policy.MicroWeightPercent + policy.TrackingWeightPercent - 100.0) > 1e-6
            || string.IsNullOrWhiteSpace(policy.Rationale)
            || policy.Rationale.Trim().Length > 1000)
        {
            reason = "The task-priority policy failed its schema, group, weights, or rationale validation.";
            return false;
        }

        if (policy.PriorityMode == Balanced)
        {
            double equalWeight = 100.0 / 3.0;
            if (Math.Abs(policy.FlickWeightPercent - equalWeight) > 1e-6
                || Math.Abs(policy.MicroWeightPercent - equalWeight) > 1e-6
                || Math.Abs(policy.TrackingWeightPercent - equalWeight) > 1e-6)
            {
                reason = "Balanced mode requires exactly equal one-third weights for Flick, Micro and Tracking.";
                return false;
            }
        }
        else if (policy.PriorityMode == FlickPriority
            && !(policy.FlickWeightPercent > policy.MicroWeightPercent
                && policy.FlickWeightPercent > policy.TrackingWeightPercent))
        {
            reason = "Flick-priority mode requires the Flick weight to be strictly greater than both other positive task weights.";
            return false;
        }
        else if (policy.PriorityMode == TrackingPriority
            && !(policy.TrackingWeightPercent > policy.FlickWeightPercent
                && policy.TrackingWeightPercent > policy.MicroWeightPercent))
        {
            reason = "Tracking-priority mode requires the Tracking weight to be strictly greater than both other positive task weights.";
            return false;
        }
        return true;
    }

    public static bool TryScore(
        RawAccelSyncTaskMetrics candidate,
        RawAccelSyncTaskMetrics baseline,
        RawAccelSyncPowerPlan plan,
        RawAccelSyncTaskPriorityPolicy policy,
        out RawAccelSyncTaskPriorityScore? score,
        out string reason)
    {
        score = null;
        reason = "";
        if (candidate == null || baseline == null || plan == null || policy == null || plan.Endpoints == null)
        {
            reason = "Candidate, baseline, power plan and task-priority policy are all required.";
            return false;
        }
        if (!Validate(policy, plan.ExperimentGroupId, out reason)
            || policy.RegisteredUtc < plan.RegisteredUtc
            || !string.Equals(baseline.CandidateId, plan.BaselineCandidateId, StringComparison.Ordinal)
            || (!string.Equals(candidate.CandidateId, plan.BaselineCandidateId, StringComparison.Ordinal)
                && !plan.CandidateIds.Contains(candidate.CandidateId, StringComparer.Ordinal)))
        {
            reason = string.IsNullOrWhiteSpace(reason)
                ? "The baseline, candidate or task-priority registration does not match the locked power-plan family."
                : reason;
            return false;
        }

        double? flickHitMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "FlickHitRate")?.SmallestMeaningfulDifference;
        double? flickOvershootMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "FlickOvershootRate")?.SmallestMeaningfulDifference;
        double? flickUnderreachMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "FlickUnderreachRate")?.SmallestMeaningfulDifference;
        double? microHitMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "MicroHitRate")?.SmallestMeaningfulDifference;
        double? microEndpointMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "MicroEndpointError")?.SmallestMeaningfulDifference;
        double? trackingErrorMde = plan.Endpoints.FirstOrDefault(x => x.MetricKey == "TrackingNormalizedErrorRms")?.SmallestMeaningfulDifference;
        if (!ValidMde(flickHitMde) || !ValidMde(flickOvershootMde)
            || !ValidMde(flickUnderreachMde) || !ValidMde(microHitMde)
            || !ValidMde(microEndpointMde) || !ValidMde(trackingErrorMde))
        {
            reason = "The six registered MDE values are not all finite and positive; a task-priority score cannot be calculated.";
            return false;
        }

        if (!Finite(candidate.FlickHitRate) || !Finite(baseline.FlickHitRate)
            || !Finite(candidate.FlickOvershootRate) || !Finite(baseline.FlickOvershootRate)
            || !Finite(candidate.FlickUnderreachRate) || !Finite(baseline.FlickUnderreachRate)
            || !Finite(candidate.MicroHitRate) || !Finite(baseline.MicroHitRate)
            || !Finite(candidate.MedianMicroEndpointErrorRadii) || !Finite(baseline.MedianMicroEndpointErrorRadii)
            || !Finite(candidate.TrackingNormalizedErrorRms) || !Finite(baseline.TrackingNormalizedErrorRms))
        {
            reason = $"Candidate '{candidate.CandidateId}' or the baseline is missing one or more finite task endpoints.";
            return false;
        }

        double flick = (
            (candidate.FlickHitRate!.Value - baseline.FlickHitRate!.Value) * 100.0 / flickHitMde!.Value
            + (baseline.FlickOvershootRate!.Value - candidate.FlickOvershootRate!.Value) * 100.0 / flickOvershootMde!.Value
            + (baseline.FlickUnderreachRate!.Value - candidate.FlickUnderreachRate!.Value) * 100.0 / flickUnderreachMde!.Value) / 3.0;
        double micro = (
            (candidate.MicroHitRate!.Value - baseline.MicroHitRate!.Value) * 100.0 / microHitMde!.Value
            + (baseline.MedianMicroEndpointErrorRadii!.Value - candidate.MedianMicroEndpointErrorRadii!.Value) / microEndpointMde!.Value) / 2.0;
        double tracking = (baseline.TrackingNormalizedErrorRms!.Value - candidate.TrackingNormalizedErrorRms!.Value) / trackingErrorMde!.Value;
        double overall = (policy.FlickWeightPercent * flick
            + policy.MicroWeightPercent * micro
            + policy.TrackingWeightPercent * tracking) / 100.0;
        if (!double.IsFinite(flick) || !double.IsFinite(micro)
            || !double.IsFinite(tracking) || !double.IsFinite(overall))
        {
            reason = $"Candidate '{candidate.CandidateId}' produced a non-finite task-priority score.";
            return false;
        }

        score = new RawAccelSyncTaskPriorityScore(candidate.CandidateId, flick, micro, tracking, overall);
        return true;
    }

    public static RawAccelSyncRecommendation Apply(
        RawAccelSyncRecommendation recommendation,
        IReadOnlyList<RawAccelSyncTaskMetrics> candidateMetrics,
        RawAccelSyncTaskMetrics? baseline,
        RawAccelSyncPowerPlan plan,
        RawAccelSyncTaskPriorityPolicy policy)
    {
        if (recommendation.ParetoCandidateIds.Count <= 1)
            return recommendation;

        var frontier = candidateMetrics.Where(x => recommendation.ParetoCandidateIds.Contains(x.CandidateId, StringComparer.Ordinal))
            .ToArray();
        if (frontier.Length != recommendation.ParetoCandidateIds.Count || baseline == null)
            return new("Task-priority score unavailable", null, recommendation.ParetoCandidateIds,
                recommendation.Reasons.Concat(new[] { "The objective Pareto set or baseline metrics are incomplete; no weighted selection was made." }).ToArray(),
                recommendation.Tradeoffs, "Low");

        var scores = new List<RawAccelSyncTaskPriorityScore>();
        foreach (var candidate in frontier)
        {
            if (!TryScore(candidate, baseline, plan, policy, out var score, out string reason) || score == null)
                return new("Task-priority score unavailable", null, recommendation.ParetoCandidateIds,
                    recommendation.Reasons.Concat(new[] { reason }).ToArray(),
                    recommendation.Tradeoffs, "Low");
            scores.Add(score);
        }

        var ranked = scores.OrderByDescending(x => x.OverallScore).ThenBy(x => x.CandidateId, StringComparer.Ordinal).ToArray();
        if (ranked.Length < 2 || Math.Abs(ranked[0].OverallScore - ranked[1].OverallScore) <= 1e-9)
            return new("No unique winner", null, recommendation.ParetoCandidateIds,
                recommendation.Reasons.Concat(new[]
                {
                    "The pre-registered task-priority utility is tied within numerical tolerance; retain the Pareto trade-off and do not invent a winner.",
                    FormatScores(scores)
                }).ToArray(),
                recommendation.Tradeoffs, "Low");

        var selected = ranked[0];
        return new("Priority-selected provisional candidate", selected.CandidateId, recommendation.ParetoCandidateIds,
            recommendation.Reasons.Concat(new[]
            {
                $"The pre-registered {policy.PriorityMode} policy selected {selected.CandidateId} within the objective Pareto frontier.",
                FormatScores(scores),
                WeightDescription(policy),
                "Scores are practical improvements in registered MDE units, not probabilities, p-values, confidence intervals or guarantees of improvement. The six holdout non-inferiority guardrails remain mandatory."
            }).ToArray(),
            recommendation.Tradeoffs, recommendation.Confidence);
    }

    static bool ValidMde(double? value) => value is { } x && double.IsFinite(x) && x > 0;
    static bool Finite(double? value) => value is { } x && double.IsFinite(x);

    static string WeightDescription(RawAccelSyncTaskPriorityPolicy policy) =>
        $"Weights: Flick {policy.FlickWeightPercent:0.###}%, Micro {policy.MicroWeightPercent:0.###}%, Tracking {policy.TrackingWeightPercent:0.###}%. {WeightingMethod}";

    static string FormatScores(IEnumerable<RawAccelSyncTaskPriorityScore> scores) =>
        "Task-priority utility (Flick / Micro / Tracking / overall, MDE units): "
        + string.Join("; ", scores.OrderBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(x => $"{x.CandidateId}: {x.FlickScore:0.###} / {x.MicroScore:0.###} / {x.TrackingScore:0.###} / {x.OverallScore:0.###}"));
}


/// <summary>
/// Read-only Synchronous Settings Finder domain logic. It resolves the input-speed scale, evaluates the official
/// Synchronous response semantics, builds controlled search brackets, and compares measured task outcomes.
/// It never writes settings.json, changes G.TrialSens, or transforms game input.
/// </summary>
public static class RawAccelSynchronousSettingsFinder
{
    public const double FixedGameSensitivity = 3.1818181818;
    public const double StandardOutputDpi = 1000.0;
    public const double ReferenceMouseDpi = 400.0;
    public const double ReferenceSyncSpeedMinimum = 1.0;
    public const double ReferenceSyncSpeedMaximum = 5.0;
    const double DpiTolerance = 1e-6;
    const double ParameterTolerance = 1e-8;

    public static RawAccelSynchronousPreflight BuildPreflight(
        int mouseSensorDpi,
        double currentGameSensitivity,
        RawAccelSettingsService.State? state,
        string? preferredProfileName = null,
        bool mouseSensorDpiConfirmed = true,
        bool directionalStudy = false)
    {
        var warnings = new List<string>();
        var blockers = new List<string>();

        if (!mouseSensorDpiConfirmed)
            blockers.Add("Mouse Sensor DPI has not been explicitly confirmed. Open Game Settings, enter the actual sensor DPI and press Enter; the default displayed value is not proof of the hardware DPI.");
        if (mouseSensorDpi <= 0 || mouseSensorDpi > 100_000)
            blockers.Add("Mouse Sensor DPI is missing or invalid. Set the actual mouse sensor DPI in ValTrainer Game Settings; no fallback DPI is assumed.");

        if (!double.IsFinite(currentGameSensitivity)
            || Math.Abs(currentGameSensitivity - FixedGameSensitivity) > DpiTolerance)
            blockers.Add($"Game Sensitivity must already be {FixedGameSensitivity.ToString("0.0000000000", System.Globalization.CultureInfo.InvariantCulture)}. The Finder will not change G.TrialSens.");

        if (state == null || !state.Discovery.Found || state.ParseStatus != "valid")
            blockers.Add("A valid, read-only Raw Accel settings.json snapshot is required.");

        RawAccelSettingsService.Profile? selected = null;
        RawAccelSettingsService.Device? matchedDevice = null;
        string resolutionText = "not resolved";
        double? outputDpi = null;
        bool standardOutput = false;
        bool hasTemporalSmoothing = false;
        RawAccelSyncDpiResolution dpi = UnknownDpi(mouseSensorDpi, "DPI resolution has not run.");

        if (state != null && state.ParseStatus == "valid")
        {
            var resolved = state.ResolveSelectedProfile(preferredProfileName);
            selected = resolved.Profile;
            matchedDevice = resolved.Device;
            resolutionText = resolved.Source;

            if (selected == null)
            {
                blockers.Add("The Raw Accel profile assignment is ambiguous or no Synchronous profile was resolved. Select the profile assigned to the mouse, or fix the device assignment in Raw Accel.");
            }
            else
            {
                outputDpi = selected.OutputDpi;
                standardOutput = outputDpi.HasValue
                    && Math.Abs(outputDpi.Value - StandardOutputDpi) <= ParameterTolerance;
                if (!standardOutput)
                    blockers.Add("Raw Accel Output DPI must be exactly 1000 for this Finder. Change it in the Raw Accel application; ValTrainer will not modify the driver profile.");

                bool combined = selected.CombinedInput ?? true;
                var axes = combined
                    ? new[] { selected.Horizontal }
                    : new[] { selected.Horizontal, selected.Vertical };
                foreach (var axis in axes)
                {
                    if (!string.Equals(axis.Mode, "synchronous", StringComparison.OrdinalIgnoreCase))
                        blockers.Add("Every axis used by the selected input mode must be set to Synchronous.");
                    if (axis.Motivity is not { } m || !double.IsFinite(m) || m <= 1)
                        blockers.Add("Synchronous Motivity is missing or invalid (must be greater than 1).");
                    if (axis.Gamma is not { } g || !double.IsFinite(g) || g <= 0)
                        blockers.Add("Synchronous Gamma is missing or invalid (must be greater than 0).");
                    if (axis.SyncSpeed is not { } ss || !double.IsFinite(ss) || ss <= 0)
                        blockers.Add("Synchronous Sync Speed is missing or invalid (must be greater than 0).");
                    if (axis.Smooth is not { } sm || !double.IsFinite(sm) || sm < 0 || sm > 1)
                        blockers.Add("Synchronous Smooth is missing or outside the supported 0..1 range.");
                }

                hasTemporalSmoothing = (selected.InputHalfLifeMs ?? 0) > 0
                    || (selected.ScaleHalfLifeMs ?? 0) > 0
                    || (selected.OutputHalfLifeMs ?? 0) > 0;
                if (hasTemporalSmoothing)
                    warnings.Add("This profile uses temporal input/scale/output smoothing. The static curve remains analyzable, but live output is history-dependent; keep all half-life values fixed across candidates.");

                if (!combined && !directionalStudy)
                    blockers.Add("By Component mode is not supported by this single-profile experiment. It requires independent X and Y candidate series.");

                dpi = ResolveDpi(mouseSensorDpi, state, selected, resolved.Source);
                if (!dpi.IsKnown)
                    blockers.Add(dpi.Status);

                if (matchedDevice != null)
                    ValidateTimeClamp(blockers, "Matched Raw Accel device",
                        matchedDevice.MinimumTimeMs, matchedDevice.MaximumTimeMs);
                else
                    ValidateTimeClamp(blockers, "Raw Accel Default Device",
                        state.DefaultMinimumTimeMs, state.DefaultMaximumTimeMs);

                double domainScale = selected.DomainX ?? 1.0;
                if (dpi.IsKnown && IsFinitePositive(domainScale))
                {
                    dpi = dpi with
                    {
                        ScaleFrom400Dpi = dpi.ScaleFrom400Dpi * domainScale,
                        SyncSpeedMinimum = dpi.SyncSpeedMinimum * domainScale,
                        SyncSpeedMaximum = dpi.SyncSpeedMaximum * domainScale,
                        DomainScale = domainScale,
                        Status = dpi.Status + $" {(directionalStudy ? "Domain X" : "Shared Domain X/Y")} weight scales the input-speed bracket by ×{domainScale:0.###}."
                    };
                    if (dpi.SyncSpeedMinimum is not { } scaledMinimum
                        || dpi.SyncSpeedMaximum is not { } scaledMaximum
                        || !double.IsFinite(scaledMinimum) || !double.IsFinite(scaledMaximum)
                        || scaledMinimum <= 0 || scaledMaximum <= scaledMinimum)
                        blockers.Add("The combined DPI and Domain scaling produces an invalid Sync Speed bracket.");
                }
            }
        }

        if (selected != null)
        {
            if (!IsFinitePositive(selected.DomainX ?? 1) || !IsFinitePositive(selected.DomainY ?? 1))
                blockers.Add("Domain weights must be finite and greater than zero.");
            if (!IsFiniteNonNegative(selected.RangeX ?? 1) || !IsFiniteNonNegative(selected.RangeY ?? 1))
                blockers.Add("Range weights must be finite and non-negative.");
            if (!IsFinitePositive(selected.YxOutputDpiRatio ?? 1)
                || !IsFinitePositive(selected.LrOutputDpiRatio ?? 1)
                || !IsFinitePositive(selected.UdOutputDpiRatio ?? 1)
                || !IsFiniteNonNegative(selected.InputSpeedCap ?? 0)
                || !double.IsFinite(selected.RotationDegrees ?? 0)
                || !IsFiniteNonNegative(selected.AngleSnappingDegrees ?? 0)
                || (selected.AngleSnappingDegrees ?? 0) > 45)
                blockers.Add("Check directional settings. Ratios must be positive, cap non-negative, snap 0–45° and all parameters finite.");
            if (directionalStudy)
            {
                if ((selected.LpNorm ?? 2) is < 1 or > 16 || !double.IsFinite(selected.LpNorm ?? 2))
                    blockers.Add("The directional study supports Lp from 1 to 16 (maximum norm at 16).");
                if (dpi.Bracket is { } xBracket && VerticalBracket(xBracket, selected.DomainX ?? 1, selected.DomainY ?? 1) == null)
                    blockers.Add("The Y-axis reference bracket is invalid.");
                if (blockers.Count == 0)
                {
                    var probe = RawAccelSyncProfile.FromSettingsProfile(selected);
                    if (Enumerable.Range(0, 8).Any(i => !IsFinitePositive(probe.StaticDirectionalResponse(
                            probe.X.SyncSpeed / probe.DomainX, i * 45.0))))
                        blockers.Add("The directional model produced an invalid reference response.");
                }
                warnings.Add("Directional study. Compare one axis or directional parameter per group. Theoretical response excludes temporal filtering and packet rounding.");
            }
            if (!directionalStudy && Math.Abs((selected.RangeX ?? 1) - (selected.RangeY ?? 1)) > ParameterTolerance)
                blockers.Add("Unequal X/Y Range weights are not supported in the initial Whole/Combined curve model.");
            if (!IsFinitePositive(selected.LpNorm ?? 2))
                blockers.Add("The Lp norm must be finite and greater than zero.");
            else if (!directionalStudy && Math.Abs((selected.LpNorm ?? 2) - 2.0) > ParameterTolerance)
                blockers.Add("The initial Sync Speed search supports Euclidean LpNorm = 2 only.");

            if (!directionalStudy && Math.Abs((selected.DomainX ?? 1) - (selected.DomainY ?? 1)) > ParameterTolerance)
                blockers.Add("Unequal X/Y Domain weights are not supported by the single-anchor Sync Speed search.");

            if (!directionalStudy && (selected.InputSpeedCap ?? 0) > ParameterTolerance)
                blockers.Add("Input Speed Cap must be disabled (0) for the initial Sync Speed bracket; capped input-speed distributions are not yet calibrated.");

            if (!directionalStudy && Math.Abs(selected.RotationDegrees ?? 0) > ParameterTolerance)
                blockers.Add("Non-zero Rotation is not supported by the initial Synchronous Finder.");
            if (!directionalStudy && Math.Abs(selected.AngleSnappingDegrees ?? 0) > ParameterTolerance)
                blockers.Add("Non-zero Angle Snapping is not supported by the initial Synchronous Finder.");

            if (!directionalStudy && (Math.Abs((selected.YxOutputDpiRatio ?? 1) - 1) > ParameterTolerance
                || Math.Abs((selected.LrOutputDpiRatio ?? 1) - 1) > ParameterTolerance
                || Math.Abs((selected.UdOutputDpiRatio ?? 1) - 1) > ParameterTolerance))
                blockers.Add("Directional output DPI ratios must remain neutral (1.0) for the initial Synchronous Finder.");
        }

        return new RawAccelSynchronousPreflight(
            blockers.Count == 0,
            blockers.Count == 0 ? "Ready for a controlled Synchronous experiment." : "Preflight blocked. Resolve the listed requirements before testing.",
            selected,
            matchedDevice,
            resolutionText,
            dpi,
            outputDpi,
            standardOutput,
            hasTemporalSmoothing,
            warnings.Distinct().ToArray(),
            blockers.Distinct().ToArray());
    }

    static RawAccelSyncDpiResolution ResolveDpi(
        int mouseSensorDpi,
        RawAccelSettingsService.State state,
        RawAccelSettingsService.Profile selected,
        string profileResolution)
    {
        var assigned = state.Devices
            .Where(d => d.Disabled != true
                && !string.IsNullOrWhiteSpace(d.ProfileName)
                && string.Equals(d.ProfileName, selected.Name, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (assigned.Length > 1)
            return UnknownDpi(mouseSensorDpi,
                $"More than one enabled Raw Accel device uses profile '{selected.Name}'. The mouse device cannot be identified unambiguously; normalization is not guessed.");

        double? rawDpi;
        string source;
        string identity;
        if (assigned.Length == 1)
        {
            // A device-specific configuration is authoritative. Do not silently inherit the default
            // configuration when this matched device omits DPI: it may intentionally be independent.
            rawDpi = assigned[0].Dpi;
            if (rawDpi == null)
                return UnknownDpi(mouseSensorDpi,
                    "The matched Raw Accel device has no explicit Device DPI value. Default Device DPI is not inherited for a matched device.");
            source = "matched Raw Accel device configuration";
            identity = string.IsNullOrWhiteSpace(assigned[0].Id)
                ? assigned[0].Name ?? "matched device (no ID)"
                : assigned[0].Id!;
        }
        else
        {
            bool hasEnabledDeviceRecords = state.Devices.Any(d => d.Disabled != true);
            if (hasEnabledDeviceRecords)
                return UnknownDpi(mouseSensorDpi,
                    "No unique enabled device assignment matches the selected profile. The default-device DPI cannot safely be assumed for this mouse.");

            if (state.DefaultDeviceDisabled != false)
                return UnknownDpi(mouseSensorDpi,
                    "No matched device exists and Raw Accel Default Device is not explicitly enabled; default-device DPI cannot be assumed.");

            rawDpi = state.DefaultDpi;
            if (rawDpi == null)
                return UnknownDpi(mouseSensorDpi, "Raw Accel Default Device DPI is missing or invalid.");
            source = "enabled Raw Accel default-device configuration";
            identity = "default device configuration";
        }

        if (rawDpi is null || !double.IsFinite(rawDpi.Value) || rawDpi.Value < 0 || rawDpi.Value > 100_000)
            return UnknownDpi(mouseSensorDpi, "Raw Accel Device DPI normalization value is missing or invalid; no default could be resolved safely.");

        bool normalized = rawDpi.Value > 0;
        if (normalized)
        {
            // Raw Accel's DPI normalization maps the device to the 1000-DPI reference domain.
            // Do not multiply the candidate bracket by the physical mouse DPI a second time.
            const double normalizedScale = StandardOutputDpi / ReferenceMouseDpi;
            return new RawAccelSyncDpiResolution(
                true,
                "DPI normalization is ON. Use the 1000-DPI-normalized reference bracket; do not scale it again by the mouse DPI.",
                mouseSensorDpi,
                rawDpi,
                RawAccelDpiNormalizationState.Enabled,
                RawAccelSyncSpeedUnit.NormalizedInchesPerSecond,
                source,
                identity,
                normalizedScale,
                ReferenceSyncSpeedMinimum * normalizedScale,
                ReferenceSyncSpeedMaximum * normalizedScale);
        }

        double scale = mouseSensorDpi / ReferenceMouseDpi;
        return new RawAccelSyncDpiResolution(
            true,
            "DPI normalization is OFF. The empirical 400-DPI bracket is scaled by the actual mouse sensor DPI.",
            mouseSensorDpi,
            rawDpi,
            RawAccelDpiNormalizationState.Disabled,
            RawAccelSyncSpeedUnit.CountsPerMillisecond,
            source,
            identity,
            scale,
            ReferenceSyncSpeedMinimum * scale,
            ReferenceSyncSpeedMaximum * scale);
    }

    static RawAccelSyncDpiResolution UnknownDpi(int dpi, string reason) => new(
        false, reason, dpi, null, RawAccelDpiNormalizationState.Unknown,
        RawAccelSyncSpeedUnit.Unknown, "unresolved", "unresolved", null, null, null);

    static void ValidateTimeClamp(
        List<string> blockers, string label, double? minimumTimeMs, double? maximumTimeMs)
    {
        if (minimumTimeMs is not { } minimum || maximumTimeMs is not { } maximum
            || !double.IsFinite(minimum) || !double.IsFinite(maximum)
            || minimum <= 0 || maximum < minimum)
            blockers.Add($"{label} minimum/maximum time clamp is missing or invalid. Use finite positive millisecond values with maximum >= minimum.");
    }

    static bool IsFinitePositive(double x) => double.IsFinite(x) && x > 0;
    static bool IsFiniteNonNegative(double x) => double.IsFinite(x) && x >= 0;

    public static RawAccelSyncCurveResponse EvaluateCurve(
        RawAccelSyncAxis axis,
        double curveInputSpeed,
        double rangeWeight = 1.0)
    {
        ArgumentNullException.ThrowIfNull(axis);
        if (!double.IsFinite(curveInputSpeed) || curveInputSpeed < 0)
            throw new ArgumentOutOfRangeException(nameof(curveInputSpeed));
        if (!double.IsFinite(rangeWeight) || rangeWeight < 0)
            throw new ArgumentOutOfRangeException(nameof(rangeWeight));
        if (!axis.Mode.Equals("synchronous", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The response evaluator accepts Synchronous axes only.");

        double speed = curveInputSpeed;
        double effectiveSensitivity;
        double actualGain;

        if (axis.Gain)
        {
            // Gain ON: Effective Sensitivity is the driver's integrated LUT / speed;
            // Actual Gain is the derivative of the driver's piecewise-linear output-velocity LUT.
            double rawAverageSensitivity = axis.EvaluateGain(speed);
            effectiveSensitivity = ApplyRange(rawAverageSensitivity, rangeWeight);
            actualGain = ApplyRange(axis.EvaluateIntegratedGainDerivative(speed), rangeWeight);
        }
        else
        {
            // Gain OFF: the selected Legacy activation is sensitivity, not actual Gain.
            double rawActivation = axis.EvaluateLegacy(speed);
            effectiveSensitivity = ApplyRange(rawActivation, rangeWeight);
            double derivative = Derivative(axis, speed);
            actualGain = effectiveSensitivity + speed * derivative * rangeWeight;
        }

        double outputVelocity = speed * effectiveSensitivity;
        double elasticity = speed > 0 && effectiveSensitivity > 0
            ? actualGain / effectiveSensitivity
            : double.NaN;
        // Transition progress describes the effective sensitivity actually presented by the curve,
        // including Gain's integrated LUT and the configured Range weight.
        double low = ApplyRange(1.0 / axis.Motivity, rangeWeight);
        double high = ApplyRange(axis.Motivity, rangeWeight);
        double progress = high > low
            ? Math.Clamp((effectiveSensitivity - low) / (high - low), 0, 1)
            : 0;

        return new RawAccelSyncCurveResponse(
            speed,
            outputVelocity,
            effectiveSensitivity,
            actualGain,
            double.IsFinite(elasticity) ? elasticity : null,
            progress);
    }

    static double ApplyRange(double multiplier, double rangeWeight) =>
        1.0 + (multiplier - 1.0) * rangeWeight;

    static double Derivative(RawAccelSyncAxis axis, double speed)
    {
        if (speed <= 0) return 0;
        double h = Math.Max(1e-7, speed * 1e-5);
        double lo = Math.Max(0, speed - h);
        double hi = speed + h;
        if (!(hi > lo)) return 0;
        return (axis.EvaluateLegacy(hi) - axis.EvaluateLegacy(lo)) / (hi - lo);
    }

    public static IReadOnlyList<RawAccelSyncCurveResponse> BuildCurve(
        RawAccelSyncAxis axis,
        double syncSpeed,
        double rangeWeight = 1.0,
        int points = 129,
        double minimumRatio = 0.125,
        double maximumRatio = 8.0)
    {
        if (!IsFinitePositive(syncSpeed))
            throw new ArgumentOutOfRangeException(nameof(syncSpeed));
        if (points < 3 || points > 2049)
            throw new ArgumentOutOfRangeException(nameof(points));
        if (!IsFinitePositive(minimumRatio) || !IsFinitePositive(maximumRatio) || maximumRatio <= minimumRatio)
            throw new ArgumentOutOfRangeException(nameof(minimumRatio));

        var samples = new List<RawAccelSyncCurveResponse>(points);
        double logMin = Math.Log(minimumRatio);
        double logMax = Math.Log(maximumRatio);
        for (int i = 0; i < points; i++)
        {
            double ratio = Math.Exp(logMin + (logMax - logMin) * i / (points - 1));
            samples.Add(EvaluateCurve(axis, syncSpeed * ratio, rangeWeight));
        }
        return samples;
    }

    public static IReadOnlyList<RawAccelSyncSpeedCandidateCurve> EvaluateSyncSpeedCandidates(
        RawAccelSyncAxis baseline,
        RawAccelSyncSpeedBracket bracket,
        double rangeWeight = 1.0)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(bracket);
        return bracket.CoarseCandidates()
            .Select(candidate => new RawAccelSyncSpeedCandidateCurve(
                candidate,
                BuildCurve(
                    RawAccelSyncAxis.Create(baseline.Gain, baseline.Motivity, baseline.Gamma, candidate, baseline.Smooth),
                    candidate,
                    rangeWeight,
                    points: 65)))
            .ToArray();
    }

    /// <summary>
    /// Builds a per-axis curve from the imported profile. Sync Speed and the curve input are in the post-Domain
    /// speed domain. The input speed cap is applied before Domain, so the maximum curve-domain speed is cap × Domain.
    /// </summary>
    public static IReadOnlyList<RawAccelSyncCurveResponse> BuildProfileCurve(
        RawAccelSettingsService.Profile profile,
        bool vertical,
        int points = 129,
        double minimumRatio = 0.125,
        double maximumRatio = 8.0)
    {
        ArgumentNullException.ThrowIfNull(profile);
        bool combined = profile.CombinedInput ?? true;
        var sourceAxis = vertical && !combined ? profile.Vertical : profile.Horizontal;
        var axis = RawAccelSyncAxis.FromSettingsAxis(sourceAxis);
        if (!string.Equals(axis.Mode, "synchronous", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected profile axis is not Synchronous.");

        // Whole/Combined shares one activation curve, but Domain and Range are still applied per output axis.
        double domain = vertical ? profile.DomainY ?? 1 : profile.DomainX ?? 1;
        double range = vertical ? profile.RangeY ?? 1 : profile.RangeX ?? 1;
        double syncSpeed = axis.SyncSpeed;
        if (!IsFinitePositive(domain) || !IsFinitePositive(syncSpeed))
            throw new InvalidOperationException("The selected axis has invalid Domain or Sync Speed.");
        if (points < 3 || points > 2049)
            throw new ArgumentOutOfRangeException(nameof(points));
        if (!IsFinitePositive(minimumRatio) || !IsFinitePositive(maximumRatio) || maximumRatio <= minimumRatio)
            throw new ArgumentOutOfRangeException(nameof(minimumRatio));

        double cap = profile.InputSpeedCap ?? 0;
        var samples = new List<RawAccelSyncCurveResponse>(points);
        double logMin = Math.Log(minimumRatio);
        double logMax = Math.Log(maximumRatio);
        for (int i = 0; i < points; i++)
        {
            double ratio = Math.Exp(logMin + (logMax - logMin) * i / (points - 1));
            double curveSpeed = syncSpeed * ratio;
            if (cap > 0) curveSpeed = Math.Min(curveSpeed, cap * domain);
            samples.Add(EvaluateCurve(axis, curveSpeed, range));
        }
        return samples;
    }

    public static RawAccelSyncCurveSummary SummarizeCurve(
        RawAccelSyncAxis axis,
        double syncSpeed,
        double rangeWeight = 1.0)
    {
        var samples = BuildCurve(axis, syncSpeed, rangeWeight, points: 257, minimumRatio: 0.0625, maximumRatio: 16);
        if (samples.Count == 0)
            return new(1, 1, null, null, null, null, null, null, 0, 0, 0);

        double low = 1.0 / axis.Motivity;
        double high = axis.Motivity;
        double? start = null, end = null;
        double? steepestSpeed = null, maxElasticity = null, maxElasticitySpeed = null;
        double maxSlope = double.NegativeInfinity;
        int lowCount = 0, transitionCount = 0, highCount = 0;

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.TransitionProgress < 0.1) lowCount++;
            else if (s.TransitionProgress > 0.9) highCount++;
            else transitionCount++;

            if (start == null && s.TransitionProgress >= 0.1) start = s.InputSpeed;
            if (end == null && s.TransitionProgress >= 0.9) end = s.InputSpeed;
            if (s.ResponseElasticity is { } elasticity && double.IsFinite(elasticity)
                && (maxElasticity == null || elasticity > maxElasticity))
            {
                maxElasticity = elasticity;
                maxElasticitySpeed = s.InputSpeed;
            }

            if (i > 0)
            {
                var previous = samples[i - 1];
                double dx = Math.Log(s.InputSpeed) - Math.Log(previous.InputSpeed);
                if (dx > 0)
                {
                    double y0 = axis.Gain ? previous.ActualGain : previous.EffectiveSensitivity;
                    double y1 = axis.Gain ? s.ActualGain : s.EffectiveSensitivity;
                    double slope = Math.Abs((y1 - y0) / dx);
                    if (slope > maxSlope)
                    {
                        maxSlope = slope;
                        steepestSpeed = Math.Sqrt(s.InputSpeed * previous.InputSpeed);
                    }
                }
            }
        }

        double? widthRatio = start is { } lo && end is { } hi && hi >= lo && lo > 0
            ? hi / lo : null;
        return new(
            ApplyRange(1.0 / axis.Motivity, rangeWeight),
            ApplyRange(axis.Motivity, rangeWeight),
            start,
            end,
            widthRatio,
            steepestSpeed,
            maxElasticity,
            maxElasticitySpeed,
            lowCount,
            transitionCount,
            highCount);
    }

    /// <summary>
    /// Produces cautious, multi-cause interpretations from task outcomes. These are hypotheses and always
    /// name the next single-variable experiment; no parameter is changed automatically.
    /// </summary>
    public static IReadOnlyList<RawAccelSyncDiagnosis> Diagnose(RawAccelSyncTaskMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        var results = new List<RawAccelSyncDiagnosis>();
        double over = metrics.FlickOvershootRate ?? 0;
        double under = metrics.FlickUnderreachRate ?? 0;
        double microError = metrics.MedianMicroEndpointErrorRadii ?? 0;
        double tracking = metrics.TrackingNormalizedErrorRms ?? 0;

        if (over >= 0.20 && under < 0.10)
            results.Add(new(
                "Fast-side flick overshoot",
                new[]
                {
                    "Sync Speed may be too low for the player's normal fast-movement range.",
                    "Motivity may be expanding the high-speed response too far.",
                    "Gamma may be making the transition too concentrated."
                },
                "First compare Sync Speed candidates while holding Gain, Motivity, Gamma, Smooth, Domain, Range, DPI, Output DPI and temporal filters fixed. Do not change Motivity or Gamma in the same comparison.",
                "Hypothesis · requires a matched candidate comparison"));

        if (under >= 0.20 && over < 0.10)
            results.Add(new(
                "Large-flick underreach",
                new[]
                {
                    "Sync Speed may be too high for the player's fast-movement range.",
                    "Motivity or Range may provide insufficient high-speed output.",
                    "The input-speed cap may be truncating the upper response region."
                },
                "Check cap and profile validity first. Then test a lower Sync Speed in isolation; only investigate Motivity or Range in a separate stage.",
                "Hypothesis · requires a matched candidate comparison"));

        if (microError >= 0.55 && (metrics.MicroHitRate ?? 1) < 0.85)
            results.Add(new(
                "Micro-control regression",
                new[]
                {
                    "The low-speed response envelope may be too aggressive or too weak for the player's fine corrections.",
                    "Motivity and Smooth may be interacting with the speed region used for micro-adjustments."
                },
                "Keep Sync Speed and Gamma fixed. Compare a conservative Motivity change first; revisit Smooth only after the Motivity result is stable.",
                "Low · task-specific sample confirmation required"));

        if (tracking >= 0.8)
            results.Add(new(
                "Tracking error elevated",
                new[]
                {
                    "The curve may be placing ordinary tracking movement on an unsuitable part of the response.",
                    "Temporal input or output half-life settings may be contributing to lag; static Smooth is not a temporal filter."
                },
                "Inspect target-relative tracking error and reversal behaviour. Keep all half-life settings fixed and test Sync Speed separately before attributing lag to Smooth.",
                "Low · driver timing and profile context must be verified"));

        if (results.Count == 0)
            results.Add(new(
                "No dominant failure pattern",
                new[] { "The current run does not provide a strong, isolated symptom signature." },
                "Repeat the baseline or continue with a controlled Sync Speed comparison. Prefer no change over a weakly supported recommendation.",
                "Low"));
        return results;
    }

    /// <summary>
    /// Three-layer explanation: theoretical driver curve, observed target-relative gameplay, and experiment
    /// context / telemetry limits. No physical input-speed inference is made without a verified pre-driver source.
    /// </summary>
    public static IReadOnlyList<RawAccelSyncDiagnosis> Diagnose(
        RawAccelSyncTaskMetrics metrics,
        RawAccelSyncProfile? profile,
        RawAccelSynchronousPreflight? preflight,
        RawAccelSyncCurveSummary? curveSummary)
    {
        var baseDiagnoses = Diagnose(metrics);
        string theoretical = profile == null
            ? "Theoretical curve unavailable because no immutable Synchronous profile snapshot was supplied."
            : $"Static X curve model: Gain {(profile.X.Gain ? "ON" : "OFF")}; Motivity={profile.X.Motivity:0.###}; Gamma={profile.X.Gamma:0.###}; Sync Speed={profile.X.SyncSpeed:0.###}; Smooth={profile.X.Smooth:0.###}; Domain X/Y={profile.DomainX:0.###}/{profile.DomainY:0.###}; Range X/Y={profile.RangeX:0.###}/{profile.RangeY:0.###}; Output DPI={profile.OutputDpi:0.###}. "
              + (curveSummary == null ? "Transition summary unavailable."
                  : $"10–90% transition={curveSummary.TransitionStartSpeed?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}–{curveSummary.TransitionEndSpeed?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}; steepest change={curveSummary.SteepestTransitionSpeed?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}; peak elasticity={curveSummary.MaximumResponseElasticity?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}.")
              + " This is a static model descriptor, not a measured hand-speed distribution.";
        string gameplay =
            $"Flick: hit={metrics.FlickHitRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, overshoot={metrics.FlickOvershootRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"} ({metrics.MedianFlickOvershootRadii?.ToString("0.000 R", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}), underreach={metrics.FlickUnderreachRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, first-entry={metrics.FlickFirstEntryTimeMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, stable dwell={metrics.MedianFlickStableAcquisitionMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}. "
            + $"Micro: hit={metrics.MicroHitRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, endpoint={metrics.MedianMicroEndpointErrorRadii?.ToString("0.000 R", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, corrections={metrics.MicroCorrectionCount?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, stable acquisition={metrics.MedianMicroStableAcquisitionMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"} ({metrics.MicroStableAcquisitionRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}). "
            + $"Tracking: normalized RMS={metrics.TrackingNormalizedErrorRms?.ToString("0.000 R", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, target-relative jitter={metrics.TrackingJitterRms?.ToString("0.000 R", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, stable acquisition={metrics.TrackingStableAcquisitionMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, stable reacquisition={metrics.TrackingStableReacquisitionMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}, reversal lag={metrics.TrackingReversalLagMs?.ToString("0.0 ms", System.Globalization.CultureInfo.InvariantCulture) ?? "—"}.";
        string context = preflight == null
            ? "Experimental context preflight was unavailable."
            : $"DPI normalization={preflight.Dpi.Normalization}; resolved device={preflight.Dpi.DeviceIdentity}; resolution={preflight.Dpi.Status}; output DPI standard={preflight.OutputDpiIsStandard}; temporal smoothing={profile?.HasStatefulSmoothing.ToString() ?? "unknown"}; preflight={(preflight.CanRun ? "passed" : "blocked")}. "
              + "See the separate consent and coverage report for Original X/Y. Game-side trajectories cannot establish physical hand speed or sensor jitter. "
              + (preflight.Warnings.Count > 0 ? "Warnings: " + string.Join("; ", preflight.Warnings) : "No preflight warnings.");
        return baseDiagnoses.Select(d => d with
        {
            TheoreticalEvidence = theoretical,
            GameplayEvidence = gameplay,
            ContextEvidence = context,
            DiscriminatingNextTest = d.DiscriminatingNextTest
                + " Keep all untested settings and the target-seed context fixed; compare independent sessions before attributing causality."
        }).ToArray();
    }

    public static RawAccelSyncSpeedBracket? VerticalBracket(RawAccelSyncSpeedBracket horizontal, double domainX, double domainY)
    {
        double scale = domainY / domainX;
        double min = horizontal.Minimum * scale, max = horizontal.Maximum * scale;
        return IsFinitePositive(min) && IsFinitePositive(max) && max > min
            ? horizontal with { Minimum = min, Maximum = max, ScaleFromReference = horizontal.ScaleFromReference * scale }
            : null;
    }

    public static bool OnlyOneControlledParameterChanged(
        RawAccelSyncProfile baseline,
        RawAccelSyncProfile candidate,
        out string changedParameter)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        var changes = new List<string>();

        if (!string.Equals(baseline.Name, candidate.Name, StringComparison.Ordinal)) changes.Add("Profile Name");
        if (baseline.Combined != candidate.Combined) changes.Add("Input Mode");
        if (baseline.Combined && !Same(baseline.LpNorm, candidate.LpNorm)) changes.Add("Lp Norm");
        void CompareWeights(string name, double x0, double y0, double x1, double y1)
        {
            if (Same(x0, y0) && Same(x1, y1))
            {
                if (!Same(x0, x1)) changes.Add(name);
                return;
            }
            if (!Same(x0, x1)) changes.Add("X " + name);
            if (!Same(y0, y1)) changes.Add("Y " + name);
        }
        CompareWeights("Domain", baseline.DomainX, baseline.DomainY, candidate.DomainX, candidate.DomainY);
        CompareWeights("Range", baseline.RangeX, baseline.RangeY, candidate.RangeX, candidate.RangeY);
        if (!Same(baseline.OutputDpi, candidate.OutputDpi)) changes.Add("Output DPI");
        if (!Same(baseline.YxOutputDpiRatio, candidate.YxOutputDpiRatio)) changes.Add("Y/X Output Ratio");
        if (!Same(baseline.LrOutputDpiRatio, candidate.LrOutputDpiRatio)) changes.Add("L/R Output Ratio");
        if (!Same(baseline.UdOutputDpiRatio, candidate.UdOutputDpiRatio)) changes.Add("U/D Output Ratio");
        if (!Same(baseline.RotationDegrees, candidate.RotationDegrees)) changes.Add("Rotation");
        if (!Same(baseline.SnapDegrees, candidate.SnapDegrees)) changes.Add("Angle Snapping");
        if (!Same(baseline.InputSpeedCap, candidate.InputSpeedCap)) changes.Add("Input Speed Cap");
        if (!Same(baseline.InputSmoothHalfLife, candidate.InputSmoothHalfLife)
            || !Same(baseline.ScaleSmoothHalfLife, candidate.ScaleSmoothHalfLife)
            || !Same(baseline.OutputSmoothHalfLife, candidate.OutputSmoothHalfLife)) changes.Add("Temporal Smoothing");

        CompareAxis(baseline.X, candidate.X, "X", changes);
        // Whole/Combined mode evaluates only the X Synchronous curve for the full input vector.
        // RawAccelSyncProfile.FromSettingsProfile therefore aliases Y to X in this mode; a standalone
        // Y edit is inert and must neither count as a parameter nor veto an isolated X change.
        if (!baseline.Combined)
            CompareAxis(baseline.Y, candidate.Y, "Y", changes);

        changedParameter = changes.Count == 1 ? changes[0] : changes.Count == 0 ? "No change" : "Confounded: " + string.Join(", ", changes);
        return changes.Count == 1;
    }

    // Only interpolate inside measured brackets. A proposal always requires a
    // fresh independent study and cannot change an existing fixed-N family.
    internal static double? NumericLevel(RawAccelSyncProfile p, string parameter)
    {
        var axis = parameter.StartsWith("Y ", StringComparison.Ordinal) ? p.Y : p.X;
        return parameter switch
        {
            "X Sync Speed" or "Y Sync Speed" => axis.SyncSpeed,
            "X Motivity" or "Y Motivity" => axis.Motivity,
            "X Gamma" or "Y Gamma" => axis.Gamma,
            "X Smooth" or "Y Smooth" => axis.Smooth,
            "X Domain" or "Domain" => p.DomainX, "Y Domain" => p.DomainY,
            "X Range" or "Range" => p.RangeX, "Y Range" => p.RangeY,
            "Y/X Output Ratio" => p.YxOutputDpiRatio, "L/R Output Ratio" => p.LrOutputDpiRatio,
            "U/D Output Ratio" => p.UdOutputDpiRatio, "Angle Snapping" => p.SnapDegrees,
            "Input Speed Cap" => p.InputSpeedCap, "Lp Norm" => p.LpNorm,
            _ => null
        };
    }

    internal static IReadOnlyList<double> LocalAlternatives(
        RawAccelSyncProfile winner, string parameter, IEnumerable<RawAccelSyncProfile> tested)
    {
        if (NumericLevel(winner, parameter) is not { } centre || !double.IsFinite(centre)) return Array.Empty<double>();
        var levels = tested.Select(p => NumericLevel(p, parameter) ?? double.NaN)
            .Where(x => double.IsFinite(x) && !Same(x, centre))
            // A zero cap disables the clamp. It is not a continuous lower anchor.
            .Where(x => parameter != "Input Speed Cap" || (centre > 0 && x > 0))
            .GroupBy(x => x < centre);
        return levels.Select(g => g.OrderBy(x => Math.Abs(x - centre)).First())
            .Select(neighbor => (Neighbor: neighbor, Mid: centre + (neighbor - centre) / 2))
            .Where(x => double.IsFinite(x.Mid) && !Same(x.Mid, centre) && !Same(x.Mid, x.Neighbor))
            .Select(x => x.Mid).OrderBy(x => x).ToArray();
    }

    static void CompareAxis(RawAccelSyncAxis a, RawAccelSyncAxis b, string prefix, List<string> changes)
    {
        if (a.Mode != b.Mode) changes.Add(prefix + " Mode");
        if (a.Gain != b.Gain) changes.Add(prefix + " Gain");
        if (!Same(a.Motivity, b.Motivity)) changes.Add(prefix + " Motivity");
        if (!Same(a.Gamma, b.Gamma)) changes.Add(prefix + " Gamma");
        if (!Same(a.SyncSpeed, b.SyncSpeed)) changes.Add(prefix + " Sync Speed");
        if (!Same(a.Smooth, b.Smooth)) changes.Add(prefix + " Smooth");
    }

    static bool Same(double a, double b) => Math.Abs(a - b) <= ParameterTolerance;

    public static IReadOnlyList<RawAccelSyncTaskMetrics> ParetoFrontier(
        IReadOnlyList<RawAccelSyncTaskMetrics> candidates)
    {
        if (candidates == null || candidates.Count == 0) return Array.Empty<RawAccelSyncTaskMetrics>();
        // Exclude sessions that failed the independent-session data-quality gate from optimization.
        return candidates.Where(candidate => candidate.ValidBlocks > 0
            && !candidates.Any(other => other.ValidBlocks > 0
                && !ReferenceEquals(candidate, other)
                && !string.Equals(candidate.CandidateId, other.CandidateId, StringComparison.Ordinal)
                && Dominates(other, candidate)))
            .OrderByDescending(x => x.ValidBlocks)
            .ToArray();
    }

    static bool Dominates(RawAccelSyncTaskMetrics a, RawAccelSyncTaskMetrics b)
    {
        var objectives = new (double? A, double? B, bool HigherIsBetter)[]
        {
            (a.FlickHitRate, b.FlickHitRate, true),
            (a.MedianFlickSpawnToClickMs, b.MedianFlickSpawnToClickMs, false),
            (a.MedianFlickStableAcquisitionMs, b.MedianFlickStableAcquisitionMs, false),
            (a.FlickOvershootRate, b.FlickOvershootRate, false),
            (a.MedianFlickOvershootRadii, b.MedianFlickOvershootRadii, false),
            (a.FlickUnderreachRate, b.FlickUnderreachRate, false),
            (a.MedianFlickUnderreachRadii, b.MedianFlickUnderreachRadii, false),
            (a.MicroHitRate, b.MicroHitRate, true),
            (a.MedianMicroEndpointErrorRadii, b.MedianMicroEndpointErrorRadii, false),
            (a.MicroCorrectionCount, b.MicroCorrectionCount, false),
            (a.MicroPathEfficiency, b.MicroPathEfficiency, true),
            (a.MedianMicroStableAcquisitionMs, b.MedianMicroStableAcquisitionMs, false),
            (a.MicroStableAcquisitionRate, b.MicroStableAcquisitionRate, true),
            (a.TrackingNormalizedErrorRms, b.TrackingNormalizedErrorRms, false),
            (a.TrackingStableAcquisitionMs, b.TrackingStableAcquisitionMs, false),
            (a.TrackingStableAcquisitionRate, b.TrackingStableAcquisitionRate, true),
            (a.TrackingStableReacquisitionMs, b.TrackingStableReacquisitionMs, false),
            (a.TrackingJitterRms, b.TrackingJitterRms, false),
            (a.TrackingLagMs, b.TrackingLagMs, false),
            (a.TrackingReversalError, b.TrackingReversalError, false),
        };

        bool strictlyBetter = false;
        bool compared = false;
        foreach (var (av, bv, higher) in objectives)
        {
            if (av is not { } x || bv is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
                continue;
            compared = true;
            if (higher ? x < y - 1e-9 : x > y + 1e-9) return false;
            if (higher ? x > y + 1e-9 : x < y - 1e-9) strictlyBetter = true;
        }

        // A candidate with materially worse data integrity cannot dominate a cleaner candidate.
        if (a.DroppedSamples > b.DroppedSamples) return false;
        if (a.ValidBlocks < b.ValidBlocks) return false;
        return compared && strictlyBetter;
    }

    public static RawAccelSyncRecommendation Recommend(
        IReadOnlyList<RawAccelSyncTaskMetrics> candidates,
        bool holdoutConfirmed)
    {
        var frontier = ParetoFrontier(candidates);
        if (frontier.Count == 0)
            return new("Insufficient data", null, Array.Empty<string>(),
                new[] { "No valid candidate-level results are available." },
                Array.Empty<string>(), "None");

        if (frontier.Count > 1)
            return new("No unique winner", null, frontier.Select(x => x.CandidateId).ToArray(),
                new[] { "The remaining candidates trade off different task objectives; the Pareto frontier contains more than one candidate." },
                new[] { "Do not collapse Flick, Micro and Tracking into one unqualified score. Use the player's declared task priority and comfort." },
                "Low");

        var winner = frontier[0];
        if (!holdoutConfirmed)
            return new("Provisional candidate", winner.CandidateId, new[] { winner.CandidateId },
                new[] { "This candidate is non-dominated on the recorded blocks, but a fresh holdout run is required before adopting it." },
                Array.Empty<string>(), winner.ValidBlocks >= 4 ? "Medium" : "Low");

        string confidence = winner.ValidBlocks >= 8 && winner.DroppedSamples == 0 ? "High"
            : winner.ValidBlocks >= 4 ? "Medium" : "Low";
        return new("Holdout-confirmed candidate", winner.CandidateId, new[] { winner.CandidateId },
            new[] { "The candidate is the only non-dominated result and passed an independent holdout run." },
            Array.Empty<string>(), confidence);
    }
}

using ValTrainer.Game;

namespace ValTrainer.Analysis;

/// <summary>Per-sensitivity task metrics extracted from Sens Finder's saved, scored trials.</summary>
public sealed class NativeSensFinderCandidateSummary
{
    public float Sensitivity { get; init; }
    public double? BaselineCm360 { get; init; }
    public double MeanBlockScore { get; init; }
    public double BlockScoreStandardError { get; init; }
    public int Blocks { get; init; }
    public int Stages { get; init; }
    public bool WithinOneStandardError { get; init; }
    public int FlickTrials { get; init; }
    public int FlickHits { get; init; }
    public double? FlickHitRatePercent { get; init; }
    public double? MedianFlickMovementMilliseconds { get; init; }
    public int MicroTrials { get; init; }
    public int MicroHits { get; init; }
    public double? MicroHitRatePercent { get; init; }
    public double? MedianMicroMovementMilliseconds { get; init; }
    public double? MedianMicroSettleMilliseconds { get; init; }
    public double? MeanMicroClickErrorRadii { get; init; }
    public int MicroOvershoots { get; init; }
    public int MicroUndershoots { get; init; }
    public int MicroUndershootSamples { get; init; }
    public int MicroExits { get; init; }
    public int TrackingFrames { get; init; }
    public double? TrackingOnTargetPercent { get; init; }
    public double? MeanTrackingAngularErrorDegrees { get; init; }
}

public sealed class NativeSensFinderPerformanceSummary
{
    public bool IsRawAccel { get; init; }
    public bool UsesBaselineCm360 { get; init; }
    public int Dpi { get; init; }
    public float BestObservedSensitivity { get; init; }
    public float RangeMinSensitivity { get; init; }
    public float RangeMaxSensitivity { get; init; }
    public bool HasCompetitiveRange { get; init; }
    public int CompetitiveCandidateCount { get; init; }
    public int TotalBlocks { get; init; }
    public List<float> TestedSensitivities { get; init; } = new();
    public List<float> CompetitiveSensitivities { get; init; } = new();
    public List<NativeSensFinderCandidateSummary> Candidates { get; init; } = new();
    public string Status { get; init; } = "";
}

/// <summary>
/// Builds the mode-specific report for standard Sens Finder and Raw Accel Sens Finder.
/// Composite scores are aggregated from repeated blocks, not treated as independent individual trials.
/// </summary>
public static class NativeSensFinderAnalyzer
{
    sealed class Trial
    {
        public int SensitivityKey { get; init; }
        public int FocusId { get; init; }
        public bool Scored { get; init; }
        public string Task { get; init; } = "";
        public double? MovementMilliseconds { get; set; }
        public bool Hit { get; set; }
        public double? ClickErrorRadii { get; set; }
        public double? SettleMilliseconds { get; set; }
        public bool Overshot { get; set; }
        public bool? Undershot { get; set; }
        public int Exits { get; set; }
    }

    public static NativeSensFinderPerformanceSummary? Analyze(
        IReadOnlyList<SessionAnalysisEvent> events,
        IReadOnlyList<SessionAnalysisFrame> frames,
        int dpi,
        bool rawAccelMode)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(frames);

        string prefix = rawAccelMode ? "rawaccel_" : "sf_";
        string stageEvent = rawAccelMode ? "rawaccel_sens_stage_start" : "sens_stage_start";
        string blockPerformanceEvent = rawAccelMode ? "rawaccel_block_performance" : "sens_block_performance";

        var blockScores = new List<SensitivityBlockScore>();
        int currentStage = -1;
        foreach (var e in events.OrderBy(x => x.Index))
        {
            if (e.Kind == stageEvent && e.A is > 0)
                currentStage = (int)e.A.Value - 1;
            else if (e.Kind == blockPerformanceEvent && e.A is > 0 && e.B.HasValue
                     && float.IsFinite(e.A.Value) && float.IsFinite(e.B.Value))
                blockScores.Add(new SensitivityBlockScore(e.A.Value, e.B.Value, currentStage));
        }

        var profile = SensitivityPerformanceProfileBuilder.Build(blockScores);
        if (!profile.Available) return null;

        var trials = new Dictionary<(int Sensitivity, int FocusId), Trial>();
        Trial? pendingFlick = null;
        Trial? pendingMicro = null;

        int SensitivityKey(float value) =>
            (int)Math.Round(value * 1000.0, MidpointRounding.AwayFromZero);

        Trial? FindTrial(float sensitivity, float? focusId, string task)
        {
            if (!focusId.HasValue || !float.IsFinite(focusId.Value)) return null;
            var key = (SensitivityKey(sensitivity), (int)focusId.Value);
            return trials.TryGetValue(key, out var trial) && trial.Task == task ? trial : null;
        }

        foreach (var e in events.OrderBy(x => x.Index))
        {
            if (e.Kind == prefix + "flick_identity" && e.A is { } flickId && e.B is { } flickScored)
            {
                pendingFlick = new Trial
                {
                    SensitivityKey = SensitivityKey(e.CurrentSensitivity),
                    FocusId = (int)flickId,
                    Scored = flickScored > 0,
                    Task = "flick",
                };
                trials[(pendingFlick.SensitivityKey, pendingFlick.FocusId)] = pendingFlick;
            }
            else if (e.Kind == prefix + "flick" && e.B.HasValue)
            {
                if (pendingFlick != null && pendingFlick.SensitivityKey == SensitivityKey(e.CurrentSensitivity))
                {
                    pendingFlick.MovementMilliseconds = Math.Abs(e.B.Value);
                    pendingFlick.Hit = e.B.Value >= 0;
                    pendingFlick = null;
                }
            }
            else if (e.Kind == prefix + "micro_identity" && e.A is { } microId && e.B is { } microScored)
            {
                pendingMicro = new Trial
                {
                    SensitivityKey = SensitivityKey(e.CurrentSensitivity),
                    FocusId = (int)microId,
                    Scored = microScored > 0,
                    Task = "micro",
                };
                trials[(pendingMicro.SensitivityKey, pendingMicro.FocusId)] = pendingMicro;
            }
            else if (e.Kind == prefix + "micro" && e.B.HasValue)
            {
                if (pendingMicro != null && pendingMicro.SensitivityKey == SensitivityKey(e.CurrentSensitivity))
                {
                    pendingMicro.MovementMilliseconds = Math.Abs(e.B.Value);
                    pendingMicro.Hit = e.B.Value >= 0;
                    pendingMicro = null;
                }
            }
            else if (e.Kind == prefix + "micro_detail" && e.A is { } detailId && e.B is { } error)
            {
                var trial = FindTrial(e.CurrentSensitivity, detailId, "micro");
                if (trial != null) trial.ClickErrorRadii = error;
            }
            else if (e.Kind == prefix + "micro_overshoot" && e.A is { } overshootId && e.B is { } overshot)
            {
                var trial = FindTrial(e.CurrentSensitivity, overshootId, "micro");
                if (trial != null) trial.Overshot = overshot > 0;
            }
            else if (e.Kind == prefix + "micro_settle_ms" && e.A is { } settleId && e.B is { } settle)
            {
                var trial = FindTrial(e.CurrentSensitivity, settleId, "micro");
                if (trial != null) trial.SettleMilliseconds = settle;
            }
            else if (e.Kind == prefix + "micro_undershoot" && e.A is { } undershootId && e.B is { } undershot)
            {
                var trial = FindTrial(e.CurrentSensitivity, undershootId, "micro");
                if (trial != null && undershot >= 0)
                    trial.Undershot = undershot > 0;
            }
            else if (e.Kind == prefix + "micro_exits" && e.A is { } exitsId && e.B is { } exits)
            {
                var trial = FindTrial(e.CurrentSensitivity, exitsId, "micro");
                if (trial != null && float.IsFinite(exits))
                    trial.Exits = Math.Max(0, (int)exits);
            }
        }

        var trialIds = trials.Keys.Select(x => x.FocusId).ToHashSet();
        var summaryCandidates = new List<NativeSensFinderCandidateSummary>();
        foreach (var candidate in profile.Candidates.OrderBy(x => x.Sensitivity))
        {
            int key = SensitivityKey(candidate.Sensitivity);
            var candidateTrials = trials.Values.Where(x => x.SensitivityKey == key && x.Scored).ToList();
            var flicks = candidateTrials.Where(x => x.Task == "flick").ToList();
            var micros = candidateTrials.Where(x => x.Task == "micro").ToList();
            var trackFrames = frames.Where(x => x.TrialSensitivity.HasValue
                && SensitivityKey(x.TrialSensitivity.Value) == key
                && x.FocusId != 0 && !trialIds.Contains(x.FocusId)
                && float.IsFinite(x.TargetErrorDeg)).ToList();

            int flickHits = flicks.Count(x => x.Hit);
            int microHits = micros.Count(x => x.Hit);
            summaryCandidates.Add(new NativeSensFinderCandidateSummary
            {
                Sensitivity = candidate.Sensitivity,
                BaselineCm360 = !rawAccelMode && dpi > 0
                    ? 360.0 / (0.07 * candidate.Sensitivity) / dpi * 2.54
                    : null,
                MeanBlockScore = candidate.MeanScore,
                BlockScoreStandardError = candidate.StandardError,
                Blocks = candidate.BlockCount,
                Stages = candidate.StageCount,
                WithinOneStandardError = candidate.WithinOneStandardError,
                FlickTrials = flicks.Count,
                FlickHits = flickHits,
                FlickHitRatePercent = flicks.Count > 0 ? 100.0 * flickHits / flicks.Count : null,
                MedianFlickMovementMilliseconds = Median(flicks.Where(x => x.Hit)
                    .Select(x => x.MovementMilliseconds).Where(x => x.HasValue).Select(x => x!.Value)),
                MicroTrials = micros.Count,
                MicroHits = microHits,
                MicroHitRatePercent = micros.Count > 0 ? 100.0 * microHits / micros.Count : null,
                MedianMicroMovementMilliseconds = Median(micros.Where(x => x.Hit)
                    .Select(x => x.MovementMilliseconds).Where(x => x.HasValue).Select(x => x!.Value)),
                MedianMicroSettleMilliseconds = Median(micros.Where(x => x.Hit && x.SettleMilliseconds.HasValue)
                    .Select(x => x.SettleMilliseconds!.Value)),
                MeanMicroClickErrorRadii = Mean(micros.Where(x => x.Hit && x.ClickErrorRadii.HasValue)
                    .Select(x => x.ClickErrorRadii!.Value)),
                MicroOvershoots = micros.Count(x => x.Overshot),
                MicroUndershoots = micros.Count(x => x.Undershot == true),
                MicroUndershootSamples = micros.Count(x => x.Undershot.HasValue),
                MicroExits = micros.Sum(x => x.Exits),
                TrackingFrames = trackFrames.Count,
                TrackingOnTargetPercent = trackFrames.Count > 0
                    ? 100.0 * trackFrames.Count(x => x.OnTarget) / trackFrames.Count
                    : null,
                MeanTrackingAngularErrorDegrees = Mean(trackFrames.Select(x => (double)x.TargetErrorDeg)),
            });
        }

        var competitive = profile.CompetitiveCandidates.Select(x => x.Sensitivity).OrderBy(x => x).ToList();
        return new NativeSensFinderPerformanceSummary
        {
            IsRawAccel = rawAccelMode,
            UsesBaselineCm360 = !rawAccelMode,
            Dpi = dpi,
            BestObservedSensitivity = profile.BestSensitivity,
            RangeMinSensitivity = profile.RangeMinSensitivity,
            RangeMaxSensitivity = profile.RangeMaxSensitivity,
            HasCompetitiveRange = profile.HasCompetitiveRange,
            CompetitiveCandidateCount = profile.CompetitiveCandidates.Count,
            TotalBlocks = profile.TotalBlocks,
            TestedSensitivities = profile.Candidates.Select(x => x.Sensitivity).OrderBy(x => x).ToList(),
            CompetitiveSensitivities = competitive,
            Candidates = summaryCandidates,
            Status = rawAccelMode
                ? "Base Sens candidates are ranked using per-block composite scores for the captured DPI and imported Synchronous profile. The range contains only tested values within one standard error of the highest observed mean; it is descriptive, not a guaranteed optimum."
                : "Sensitivity candidates are ranked using per-block composite scores. The range contains only tested values within one standard error of the highest observed mean; it is descriptive, not a guaranteed optimum.",
        };
    }

    static double? Mean(IEnumerable<double> values)
    {
        var items = values.Where(double.IsFinite).ToArray();
        return items.Length == 0 ? null : items.Average();
    }

    static double? Median(IEnumerable<double> values)
    {
        var items = values.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (items.Length == 0) return null;
        int middle = items.Length / 2;
        return items.Length % 2 == 0 ? (items[middle - 1] + items[middle]) / 2.0 : items[middle];
    }
}

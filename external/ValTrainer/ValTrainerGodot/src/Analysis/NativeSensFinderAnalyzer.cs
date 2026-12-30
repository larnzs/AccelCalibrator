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
    public int FlickReplayOvershoots { get; init; }
    public int FlickReplayUndershoots { get; init; }
    public int MicroReplayOvershoots { get; init; }
    public int MicroReplayUndershoots { get; init; }
    public int ReplayFramesAnalyzed { get; init; }
    public double? MedianFlickOvershootDegrees { get; init; }
    public double? MedianFlickUndershootDegrees { get; init; }
    public double? MedianMicroOvershootDegrees { get; init; }
    public double? MedianMicroUndershootDegrees { get; init; }
    public double? ReplayStartTimeSeconds { get; init; }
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
        public bool ReplayOvershot { get; set; }
        public bool ReplayUndershot { get; set; }
        public double ReplayOvershootDegrees { get; set; }
        public double ReplayUndershootDegrees { get; set; }
        public double ReplayStartTimeSeconds { get; set; } = double.NaN;
        public int ReplayFrameCount { get; set; }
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
                    ReplayStartTimeSeconds = e.T,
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
                    ReplayStartTimeSeconds = e.T,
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
            else if (e.Kind == prefix + "micro_undershoot" && e.A is { } undershootId && e.B is { } undershot)
            {
                var trial = FindTrial(e.CurrentSensitivity, undershootId, "micro");
                if (trial != null && float.IsFinite(undershot) && undershot >= 0)
                    trial.Undershot = undershot > 0;
            }
            else if (e.Kind == prefix + "micro_exits" && e.A is { } exitsId && e.B is { } exits)
            {
                var trial = FindTrial(e.CurrentSensitivity, exitsId, "micro");
                if (trial != null && float.IsFinite(exits))
                    trial.Exits = Math.Max(0, (int)exits);
            }
            else if (e.Kind == prefix + "micro_settle_ms" && e.A is { } settleId && e.B is { } settle)
            {
                var trial = FindTrial(e.CurrentSensitivity, settleId, "micro");
                if (trial != null) trial.SettleMilliseconds = settle;
            }
        }

        // Reconstruct each flick/micro aim path from the same full-rate focus/camera samples written to
        // the .vtt timeline. The .vtr target track supplies the 3D Rewind; these samples retain render-frame
        // precision, so static target crossings are not quantized to the 60 Hz entity-pose cadence.
        var replayFrames = new Dictionary<(int Sensitivity, int FocusId), List<SessionAnalysisFrame>>();
        foreach (var frame in frames)
        {
            if (frame.FocusId == 0 || frame.TrialSensitivity is not { } tested
                || !float.IsFinite(tested) || !float.IsFinite(frame.FocusYaw) || !float.IsFinite(frame.FocusPitch))
                continue;
            var key = (SensitivityKey(tested), frame.FocusId);
            if (!trials.ContainsKey(key)) continue;
            if (!replayFrames.TryGetValue(key, out var list))
                replayFrames[key] = list = new List<SessionAnalysisFrame>();
            list.Add(frame);
        }

        foreach (var pair in replayFrames)
        {
            if (!trials.TryGetValue(pair.Key, out var trial) || pair.Value.Count < 2) continue;
            var path = pair.Value.OrderBy(x => x.T).ToList();
            trial.ReplayStartTimeSeconds = path[0].T;
            trial.ReplayFrameCount = path.Count;

            var first = path[0];
            double initialLength = Math.Sqrt(first.FocusYaw * first.FocusYaw + first.FocusPitch * first.FocusPitch);
            if (!double.IsFinite(initialLength) || initialLength < 1e-5) continue;
            double ux = first.FocusYaw / initialLength;
            double uy = first.FocusPitch / initialLength;
            double radius = double.IsFinite(first.FocusRadiusDeg) ? Math.Max(0.05, first.FocusRadiusDeg) : 0.05;
            double minimumProjection = double.PositiveInfinity;
            double finalProjection = 0;
            foreach (var frame in path)
            {
                double projection = frame.FocusYaw * ux + frame.FocusPitch * uy;
                minimumProjection = Math.Min(minimumProjection, projection);
                finalProjection = projection;
            }

            trial.ReplayOvershot = minimumProjection < -radius;
            trial.ReplayUndershot = !trial.Hit && !trial.ReplayOvershot && finalProjection > radius;
            trial.ReplayOvershootDegrees = Math.Max(0, -minimumProjection - radius);
            trial.ReplayUndershootDegrees = trial.ReplayUndershot ? Math.Max(0, finalProjection - radius) : 0;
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
            double replayStart = candidateTrials.Where(x => double.IsFinite(x.ReplayStartTimeSeconds))
                .Select(x => x.ReplayStartTimeSeconds).DefaultIfEmpty(double.NaN).Min();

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
                FlickReplayOvershoots = flicks.Count(x => x.ReplayOvershot),
                FlickReplayUndershoots = flicks.Count(x => x.ReplayUndershot),
                MicroReplayOvershoots = micros.Count(x => x.ReplayOvershot),
                MicroReplayUndershoots = micros.Count(x => x.ReplayUndershot),
                ReplayFramesAnalyzed = candidateTrials.Sum(x => x.ReplayFrameCount),
                MedianFlickOvershootDegrees = Median(flicks.Where(x => x.ReplayOvershot).Select(x => x.ReplayOvershootDegrees)),
                MedianFlickUndershootDegrees = Median(flicks.Where(x => x.ReplayUndershot).Select(x => x.ReplayUndershootDegrees)),
                MedianMicroOvershootDegrees = Median(micros.Where(x => x.ReplayOvershot).Select(x => x.ReplayOvershootDegrees)),
                MedianMicroUndershootDegrees = Median(micros.Where(x => x.ReplayUndershot).Select(x => x.ReplayUndershootDegrees)),
                ReplayStartTimeSeconds = double.IsFinite(replayStart) ? replayStart : null,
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
                ? "Base Sens candidates are ranked using per-block composite scores for the captured DPI and imported Synchronous profile. Flick/Micro over- and undershoots are derived from the full-rate target-relative replay timeline; the linked .vtr/.vtt Rewind lets you inspect the same candidate path in 3D."
                : "Sensitivity candidates are ranked using per-block composite scores. Flick/Micro over- and undershoots are derived from the full-rate target-relative replay timeline; the linked .vtr/.vtt Rewind lets you inspect the same candidate path in 3D. The near-best band contains tested values only; it is not a guaranteed optimum.",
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

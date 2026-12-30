using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Analysis;

/// <summary>
/// Lightweight index for every saved Raw Accel Sens Finder run. Full telemetry is loaded only
/// when the player opens one entry, so the history can grow without retaining every frame in memory.
/// </summary>
public sealed class RawAccelSensHistoryEntry
{
    public string FilePath { get; init; } = "";
    public DateTimeOffset StartedUtc { get; init; }
    public string ProfileName { get; init; } = "";
    public string InputMode { get; init; } = "";
    public string RunStatus { get; init; } = "";
    public string ExitReason { get; init; } = "";
    public float StartingBaseSens { get; init; }
    public int Dpi { get; init; }
    public int PollingHz { get; init; }
    public string AimingStyle { get; init; } = "";
    public float MousepadWidthCm { get; init; }
    public float MousepadHeightCm { get; init; }
    public int BaseSensRangePadCm { get; init; }
    public float RecommendedBaseSens { get; init; }
    public float BestObservedBaseSens { get; init; }
    public float NearBestMin { get; init; }
    public float NearBestMax { get; init; }
    public string Confidence { get; init; } = "";
    public bool Aborted { get; init; }
    public string AbortReason { get; init; } = "";
    public float ChangePercent { get; init; }
    public int SearchSteps { get; init; }
    public int DecisiveSteps { get; init; }
    public int StageCount { get; init; }
    public int BlockCount { get; init; }
    public int TrialCount { get; init; }
    public int MovementSamples { get; init; }
    public int EventCount { get; init; }
    public int FlickTrials { get; init; }
    public int FlickHits { get; init; }
    public double? FlickHitRatePercent { get; init; }
    public double? MedianFlickMovementMs { get; init; }
    public int MicroTrials { get; init; }
    public int MicroHits { get; init; }
    public double? MicroHitRatePercent { get; init; }
    public double? MedianMicroMovementMs { get; init; }
    public double? MeanMicroSettleMs { get; init; }
    public double? MeanMicroClickErrorRadii { get; init; }
    public int MicroOvershoots { get; init; }
    public int MicroUndershoots { get; init; }
    public int MicroUndershootSamples { get; init; }
    public int MicroExits { get; init; }
    public double? TrackingOnTargetPercent { get; init; }
    public double? MeanTrackingErrorDegrees { get; init; }
    public double? MeanTargetRadiusDegrees { get; init; }
    public bool ProfileManuallyConfirmed { get; init; }
    public string ProfileSelectionStatus { get; init; } = "";
    public bool HardwareMovementAvailable { get; init; }
    public string HardwareMovementStatus { get; init; } = "";

    public bool HasUndershootData => MicroUndershootSamples > 0;
    public double? MicroUndershootRatePercent => HasUndershootData
        ? 100.0 * MicroUndershoots / MicroUndershootSamples
        : null;

    public static RawAccelSensHistoryEntry FromFile(string filePath, RawAccelSessionTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        var scoredFlicks = telemetry.Trials.Where(x => x.Scored
            && string.Equals(x.Task, "flick", StringComparison.OrdinalIgnoreCase)).ToList();
        var scoredMicros = telemetry.Trials.Where(x => x.Scored
            && string.Equals(x.Task, "micro", StringComparison.OrdinalIgnoreCase)).ToList();
        var search = telemetry.SearchResult;
        var compare = telemetry.Comparison;
        var trackingBlocks = telemetry.Blocks;
        var tracking = telemetry.AppliedMovement.Where(x =>
            string.Equals(x.Task, "tracking", StringComparison.OrdinalIgnoreCase)).ToList();
        var microUndershootTrials = scoredMicros.Where(x => x.Undershot.HasValue).ToList();

        double? trackingOn = tracking.Count > 0
            ? 100.0 * tracking.Count(x => x.OnTarget) / tracking.Count
            : trackingBlocks.Count > 0 ? trackingBlocks.Average(x => x.TrackingOnPercent) : null;
        double? trackingError = tracking.Count > 0
            ? Mean(tracking.Select(x => (double)x.TargetErrorDeg))
            : Mean(trackingBlocks.Select(x => (double)x.MeanErrorDeg).Where(x => x > 0));
        double? targetRadius = Mean(trackingBlocks.Select(x => (double)x.MeanTargetRadiusDeg).Where(x => x > 0));

        float recommended = search?.RecommendedBaseSens
            ?? compare?.SuggestedBaseSens
            ?? telemetry.StartingBaseSens;
        float best = search?.BestObservedBaseSens
            ?? compare?.SuggestedBaseSens
            ?? telemetry.StartingBaseSens;

        return new RawAccelSensHistoryEntry
        {
            FilePath = filePath,
            StartedUtc = telemetry.StartedUtc,
            ProfileName = telemetry.ProfileName,
            InputMode = telemetry.InputMode,
            RunStatus = telemetry.RunStatus,
            ExitReason = telemetry.ExitReason ?? "",
            StartingBaseSens = telemetry.StartingBaseSens,
            Dpi = telemetry.Dpi,
            PollingHz = telemetry.PollingHzConfigured,
            AimingStyle = search?.AimingStyle ?? telemetry.Playstyle,
            MousepadWidthCm = search?.MousepadWidthCm ?? telemetry.MousepadWidthCm,
            MousepadHeightCm = search?.MousepadHeightCm ?? telemetry.MousepadHeightCm,
            BaseSensRangePadCm = search?.BaseSensRangePadCm ?? 0,
            RecommendedBaseSens = recommended,
            BestObservedBaseSens = best,
            NearBestMin = search?.NearBestRangeMinBaseSens ?? best,
            NearBestMax = search?.NearBestRangeMaxBaseSens ?? best,
            Confidence = search?.Confidence ?? compare?.Confidence ?? "",
            Aborted = search?.Aborted == true || compare?.Aborted == true
                || (!string.IsNullOrWhiteSpace(telemetry.RunStatus)
                    && !string.Equals(telemetry.RunStatus, "completed", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(telemetry.RunStatus, "complete", StringComparison.OrdinalIgnoreCase)),
            AbortReason = !string.IsNullOrWhiteSpace(search?.AbortReason)
                ? search!.AbortReason
                : telemetry.ExitReason ?? "",
            ChangePercent = search?.ChangePercent ?? (telemetry.StartingBaseSens > 0
                ? (recommended / telemetry.StartingBaseSens - 1f) * 100f : 0),
            SearchSteps = search?.SearchSteps ?? telemetry.Stages.Count(x => !x.Compare && !x.Confirm),
            DecisiveSteps = search?.DecisiveSteps ?? 0,
            StageCount = telemetry.Stages.Count,
            BlockCount = telemetry.Blocks.Count,
            TrialCount = telemetry.Trials.Count,
            MovementSamples = telemetry.AppliedMovement.Count,
            EventCount = telemetry.Events.Count,
            FlickTrials = scoredFlicks.Count,
            FlickHits = scoredFlicks.Count(x => x.Hit),
            FlickHitRatePercent = scoredFlicks.Count > 0
                ? 100.0 * scoredFlicks.Count(x => x.Hit) / scoredFlicks.Count : null,
            MedianFlickMovementMs = Median(scoredFlicks.Where(x => x.Hit)
                .Select(x => (double)x.MovementTimeSeconds * 1000.0)),
            MicroTrials = scoredMicros.Count,
            MicroHits = scoredMicros.Count(x => x.Hit),
            MicroHitRatePercent = scoredMicros.Count > 0
                ? 100.0 * scoredMicros.Count(x => x.Hit) / scoredMicros.Count : null,
            MedianMicroMovementMs = Median(scoredMicros.Where(x => x.Hit)
                .Select(x => (double)x.MovementTimeSeconds * 1000.0)),
            MeanMicroSettleMs = Mean(scoredMicros.Where(x => x.Hit && x.SettleMilliseconds.HasValue)
                .Select(x => (double)x.SettleMilliseconds!.Value)),
            MeanMicroClickErrorRadii = Mean(scoredMicros.Where(x => x.Hit)
                .Select(x => (double)x.ErrorInTargetRadii)),
            MicroOvershoots = scoredMicros.Count(x => x.Overshot),
            MicroUndershoots = microUndershootTrials.Count(x => x.Undershot == true),
            MicroUndershootSamples = microUndershootTrials.Count,
            MicroExits = scoredMicros.Sum(x => x.Exits),
            TrackingOnTargetPercent = trackingOn,
            MeanTrackingErrorDegrees = trackingError,
            MeanTargetRadiusDegrees = targetRadius,
            ProfileManuallyConfirmed = telemetry.ProfileManuallyConfirmed,
            ProfileSelectionStatus = telemetry.ProfileSelectionStatus,
            HardwareMovementAvailable = telemetry.HardwareMovementAvailable,
            HardwareMovementStatus = telemetry.HardwareMovementStatus,
        };
    }

    static double? Mean(IEnumerable<double> values)
    {
        var items = values.Where(double.IsFinite).ToArray();
        return items.Length > 0 ? items.Average() : null;
    }

    static double? Median(IEnumerable<double> values)
    {
        var items = values.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (items.Length == 0) return null;
        int middle = items.Length / 2;
        return items.Length % 2 == 0 ? (items[middle - 1] + items[middle]) / 2.0 : items[middle];
    }
}

/// <summary>One-file-at-a-time history reader. There is deliberately no "latest N" cap.</summary>
public static class RawAccelSensHistoryStore
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<RawAccelSensHistoryEntry> LoadAll(string directory, out int unreadableFiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        unreadableFiles = 0;
        if (!Directory.Exists(directory)) return Array.Empty<RawAccelSensHistoryEntry>();

        string[] files;
        try { files = Directory.GetFiles(directory, "*.ratt.json", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[rawaccel-history] could not list {directory}: {ex.Message}");
            unreadableFiles++;
            return Array.Empty<RawAccelSensHistoryEntry>();
        }

        var entries = new List<RawAccelSensHistoryEntry>(files.Length);
        foreach (string file in files)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var telemetry = JsonSerializer.Deserialize<RawAccelSessionTelemetry>(stream, Json);
                if (telemetry == null) { unreadableFiles++; continue; }
                // This archive is specifically Raw Accel Sens Finder history. Do not list the universal
                // per-run sidecars from Flick, Tracking, normal Sens Finder, Practice or other modes.
                bool isRawAccelSensFinder =
                    string.Equals(telemetry.SessionKind, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(telemetry.Mode, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase);
                if (!isRawAccelSensFinder) continue;
                entries.Add(RawAccelSensHistoryEntry.FromFile(file, telemetry));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                unreadableFiles++;
                Log.Error($"[rawaccel-history] skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return entries.OrderByDescending(x => x.StartedUtc).ToList();
    }

    public static RawAccelSessionTelemetry? LoadDetails(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<RawAccelSessionTelemetry>(stream, Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Log.Error($"[rawaccel-history] could not load {Path.GetFileName(filePath)}: {ex.Message}");
            return null;
        }
    }
}
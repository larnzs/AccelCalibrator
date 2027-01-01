using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Analysis;

/// <summary>
/// Native analyzer for observable ValTrainer telemetry only.
/// Windows Raw Input is post-driver. No pre-driver/ExtraInformation signal is assumed or decoded.
/// </summary>
public static class NativeSessionAnalyzer
{
    const double BinSeconds = 0.010;
    const int MaximumLagBins = 5;
    const double MaximumEpisodeGapSeconds = 0.250;

    static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // JSON Lines must be compact: each report occupies exactly one physical line.
    static readonly JsonSerializerOptions SensFinderHistoryJson = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly record struct VectorSum(double X, double Y);
    sealed record Episode(
        int FocusId, float Start, float End, float InitialError, int Frames, int OnTargetFrames,
        double? AcquisitionMs, bool StableSettle, bool OvershootProxy, bool UndershootProxy,
        int Shots, int Hits, int Misses, double FinalResidualError,
        double MeanAngularError, double RmsAngularError, double P95AngularError,
        double MeanNormalizedError, double[] AngularErrors, double[] NormalizedErrors,
        int ApproachDirectionReversals);

    public static NativeSessionAnalysisReport Analyze(SessionAnalysisTelemetry session)
    {
        ArgumentNullException.ThrowIfNull(session);

        int devices = session.RawInputEvents
            .Select(x => x.DevicePath)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var episodes = AnalyzeEpisodes(session.Frames, session.Shots);
        RawAccelOriginalInputSummary originalInput = RawAccelOriginalInputAnalyzer.Analyze(session);
        return new NativeSessionAnalysisReport
        {
            SessionId = session.SessionId,
            ModeKey = session.ModeKey,
            ModeName = session.ModeName,
            SessionKind = session.SessionKind,
            StartedAtUtc = session.StartedAtUtc,
            Status = session.Status,
            DurationSeconds = session.DurationSeconds,
            StartingSensitivity = session.StartingSensitivity,
            Dpi = session.Dpi,
            PollingRateHzConfigured = session.PollingRateHzConfigured,
            SensitivitySource = session.SensitivitySource,
            UserSelectedRawAccelProfile = session.UserSelectedRawAccelProfile,
            UserConfiguredRawAccelBaseSensitivity = session.UserConfiguredRawAccelBaseSensitivity,
            RawAccelProfile = session.RawAccelProfile,
            RawAccelSearchResult = session.RawAccelSearchResult,
            RawAccelComparison = session.RawAccelComparison,
            RawAccelTelemetryFilePath = session.RawAccelTelemetryFilePath,
            RawAccelStyle = session.RawAccelSearchResult?.AimingStyle ?? ReadRawAccelStyle(session.Events),
            RawAccelMousepadWidthCm = session.RawAccelSearchResult?.MousepadWidthCm,
            RawAccelMousepadHeightCm = session.RawAccelSearchResult?.MousepadHeightCm,
            RawAccelBaseSensRangePadCm = session.RawAccelSearchResult?.BaseSensRangePadCm
                ?? (int?)ReadRawAccelRange(session.Events)?.B,
            RawAccelMinimumBaseSens = ReadRawAccelBaseRange(session.Events)?.A,
            RawAccelMaximumBaseSens = ReadRawAccelBaseRange(session.Events)?.B,
            RawAccelInitialMinimumBaseSens = ReadRawAccelInitialRange(session.Events)?.A,
            RawAccelInitialMaximumBaseSens = ReadRawAccelInitialRange(session.Events)?.B,
            RawAccelOriginalInput = originalInput,
            DataQuality = new NativeDataQualitySummary
            {
                FrameCount = session.Frames.Count,
                AppliedInputEventCount = session.AppliedInputEvents.Count,
                RawInputEventCount = session.RawInputEvents.Count,
                DroppedAppliedInputEvents = session.DroppedAppliedInputEvents,
                DroppedRawInputEvents = session.DroppedRawInputEvents,
                DistinctRawInputDevices = devices,
                RawInputCaptureStatus = session.RawInputCaptureStatus,
                RawInputCaptureMessage = session.RawInputCaptureMessage,
                RawInputCallbackErrors = session.RawInputCaptureCallbackErrors,
                RawInputReadErrors = session.RawInputCaptureReadErrors,
                HasCameraSamples = session.AppliedInputEvents.Count > 0,
                HasTargetPerformanceSamples = session.Frames.Count > 0,
                HasPostDriverRawInput = session.RawInputEvents.Count > 0,
                OriginalInputConsentGranted = session.OriginalInputConsentGranted,
                OriginalInputCandidatePackets = originalInput.CandidatePackets,
                TrustedOriginalInputPackets = originalInput.TrustedPackets,
                RejectedOriginalInputPackets = originalInput.RejectedPackets,
                RawAccelOriginalInputAvailable = originalInput.TrustedPackets > 0,
                OriginalInputTimingConfidence = originalInput.TimingConfidence,
                // This remains false: setExtraInfo is Raw Accel's preserved original count channel,
                // not a raw USB/HID report capture or independently verified sensor stream.
                PreDriverPhysicalInputAvailable = false,
                RawAccelDriverCurveReplayAvailable = false,
            },
            StreamCorrelation = AnalyzeStreamCorrelation(session),
            CameraResponse = AnalyzeCameraResponse(session),
            TargetPerformance = SummarizeEpisodes(episodes),
            InputMovement = AnalyzeInputMovement(session),
            CameraPathModels = AnalyzeCameraPathModels(session),
            SensFinderPerformance = session.ModeKey is "sensfinder" or "rawaccel_sensfinder"
                ? NativeSensFinderAnalyzer.Analyze(session.Events, session.Frames, session.Dpi,
                    session.ModeKey == "rawaccel_sensfinder")
                : null,
            Limitations = BuildLimitations(session, devices),
        };
    }

    static string? ReadRawAccelStyle(IReadOnlyList<SessionAnalysisEvent> events)
    {
        var e = events.LastOrDefault(x => x.Kind == "rawaccel_sensfinder_range");
        return e == null ? null : (int)(e.A ?? -1f) switch
        {
            0 => "Wrist",
            1 => "Hybrid",
            2 => "Arm",
            _ => null,
        };
    }

    static SessionAnalysisEvent? ReadRawAccelRange(IReadOnlyList<SessionAnalysisEvent> events) =>
        events.LastOrDefault(x => x.Kind == "rawaccel_sensfinder_range");

    static SessionAnalysisEvent? ReadRawAccelBaseRange(IReadOnlyList<SessionAnalysisEvent> events) =>
        events.LastOrDefault(x => x.Kind == "rawaccel_sensfinder_base_range");

    static SessionAnalysisEvent? ReadRawAccelInitialRange(IReadOnlyList<SessionAnalysisEvent> events) =>
        events.LastOrDefault(x => x.Kind == "rawaccel_sensfinder_initial_base_range");

    static readonly object SensFinderHistoryGate = new();

    static bool IsSensFinderReport(NativeSessionAnalysisReport report) =>
        report.ModeKey is "sensfinder" or "rawaccel_sensfinder";

    static string SensFinderHistoryPath =>
        Path.Combine(Paths.DataDir, "telemetry", "sensfinder-history.jsonl");

    static void AppendSensFinderHistory(NativeSessionAnalysisReport report)
    {
        try
        {
            string path = SensFinderHistoryPath;
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            lock (SensFinderHistoryGate)
                File.AppendAllText(path, JsonSerializer.Serialize(report, SensFinderHistoryJson) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Log.Error($"[native-analysis] could not append Sens Finder history: {ex.Message}");
        }
    }

    public static bool SaveSidecar(string telemetryPath, NativeSessionAnalysisReport report)
    {
        try
        {
            string path = telemetryPath.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)
                ? telemetryPath[..^8] + ".analysis.json"
                : telemetryPath + ".analysis.json";
            if (!NativeSessionArtifactStore.SaveReport(path, JsonSerializer.Serialize(report, ReportJson)))
                return false;
            if (IsSensFinderReport(report)) AppendSensFinderHistory(report);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"[native-analysis] could not save report sidecar: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Loads every saved Sens Finder summary (standard and Raw Accel). A compact append-only index keeps test rows
    /// available even after the larger compressed session bundles age out of their per-folder retention window.
    /// Existing sidecars are also scanned so history created before the index was introduced is backfilled.
    /// </summary>
    public static IReadOnlyList<NativeSessionAnalysisReport> LoadSensFinderHistory() =>
        LoadSensFinderHistory(includeLegacySidecars: true);

    public static IReadOnlyList<NativeSessionAnalysisReport> LoadSensFinderHistory(bool includeLegacySidecars)
    {
        var reports = new Dictionary<string, NativeSessionAnalysisReport>(StringComparer.Ordinal);
        void Add(NativeSessionAnalysisReport? report, string? reportPath = null)
        {
            if (report == null || !IsSensFinderReport(report) || string.IsNullOrWhiteSpace(report.SessionId)) return;
            if (!string.IsNullOrWhiteSpace(reportPath)) report.ReportFilePath = reportPath;
            if (!reports.TryGetValue(report.SessionId, out var existing)
                || (existing.ReportFilePath == null && report.ReportFilePath != null))
                reports[report.SessionId] = report;
        }

        string[] folders = { "telemetry/sensfinder", "rawaccel/telemetry" };
        lock (SensFinderHistoryGate)
        {
            try
            {
                if (File.Exists(SensFinderHistoryPath))
                {
                    foreach (string line in File.ReadLines(SensFinderHistoryPath))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try { Add(JsonSerializer.Deserialize<NativeSessionAnalysisReport>(line)); }
                        catch (JsonException ex) { Log.Error($"[native-analysis] skipped a malformed Sens Finder history row: {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[native-analysis] Sens Finder history index could not be read: {ex.Message}");
            }

            if (includeLegacySidecars)
            foreach (string folder in folders)
            {
                string directory = Path.Combine(Paths.DataDir, folder);
                if (!Directory.Exists(directory)) continue;
                string[] files;
                try { files = Directory.GetFiles(directory, "*.analysis.json", SearchOption.TopDirectoryOnly); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error($"[native-analysis] Sens Finder sidecar listing failed: {ex.Message}");
                    continue;
                }

                foreach (string file in files.OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    try { Add(JsonSerializer.Deserialize<NativeSessionAnalysisReport>(File.ReadAllText(file)), file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        Log.Error($"[native-analysis] skipped unreadable Sens Finder report {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
            }
        }

        return reports.Values.OrderByDescending(x => x.StartedAtUtc).ToList();
    }

    /// <summary>Exports a self-contained ZIP with this report and its original compressed session telemetry.</summary>
    public static bool ExportBundle(string reportFilePath, string destinationPath)
    {
        bool exported = NativeSessionArtifactStore.ExportBundle(reportFilePath, destinationPath);
        if (!exported)
            Log.Error($"[native-analysis] export failed or original session telemetry is missing for {Path.GetFileName(reportFilePath)}");
        return exported;
    }

    /// <summary>Loads recent compact reports without decompressing the high-volume session telemetry.</summary>
    public static IReadOnlyList<NativeSessionAnalysisReport> LoadRecent(int maximum = 20)
    {
        string[] folders =
        {
            "telemetry/drills",
            "telemetry/practice",
            "telemetry/sensfinder",
            "rawaccel/telemetry",
        };
        var files = new List<string>();
        foreach (string folder in folders)
        {
            string dir = Path.Combine(Paths.DataDir, folder);
            if (!Directory.Exists(dir)) continue;
            try { files.AddRange(Directory.GetFiles(dir, "*.analysis.json", SearchOption.TopDirectoryOnly)); }
            catch (Exception ex) { Log.Error($"[native-analysis] report listing failed: {ex.Message}"); }
        }

        var reports = new List<NativeSessionAnalysisReport>();
        foreach (string file in files.OrderByDescending(File.GetLastWriteTimeUtc).Take(Math.Clamp(maximum, 1, 100)))
        {
            try
            {
                if (!NativeSessionArtifactStore.HasCompletePair(file)) continue;
                var report = JsonSerializer.Deserialize<NativeSessionAnalysisReport>(File.ReadAllText(file));
                if (report != null)
                {
                    report.ReportFilePath = file;
                    reports.Add(report);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Log.Error($"[native-analysis] skipped unreadable report {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return reports.OrderByDescending(x => x.StartedAtUtc).ToList();
    }

    static NativeStreamCorrelationSummary AnalyzeStreamCorrelation(SessionAnalysisTelemetry session)
    {
        var result = new NativeStreamCorrelationSummary();
        long frequency = session.ClockFrequencyHz;
        if (frequency <= 0)
        {
            result.Status = "Unavailable: invalid Windows QPC frequency.";
            return result;
        }

        long binTicks = Math.Max(1, (long)Math.Round(frequency * BinSeconds));
        var rawBins = new Dictionary<long, VectorSum>();
        var gameBins = new Dictionary<long, VectorSum>();

        foreach (var sample in session.RawInputEvents)
        {
            if (sample.MonotonicTimestampTicks <= 0) continue;
            long bin = sample.MonotonicTimestampTicks / binTicks;
            Add(rawBins, bin, sample.OutputDx, sample.OutputDy);
        }

        foreach (var sample in session.AppliedInputEvents)
        {
            if (sample.MonotonicTimestampTicks <= 0 || sample.GameState is not (1 or 2)) continue;
            if (!float.IsFinite(sample.Dx) || !float.IsFinite(sample.Dy)) continue;
            long bin = sample.MonotonicTimestampTicks / binTicks;
            Add(gameBins, bin, sample.Dx, sample.Dy);
        }

        result.RawInputBins = rawBins.Count;
        result.AppliedInputBins = gameBins.Count;
        result.MultiplePhysicalDevices = session.RawInputEvents
            .Select(x => x.DevicePath)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Skip(1).Any();

        if (rawBins.Count < 5 || gameBins.Count < 5)
        {
            result.Status = "Unavailable: not enough post-driver Raw Input and game-applied movement.";
            return result;
        }

        double bestScore = double.NegativeInfinity;
        double? bestX = null, bestY = null;
        int bestLag = 0, bestCount = 0;
        for (int lag = -MaximumLagBins; lag <= MaximumLagBins; lag++)
        {
            var rawX = new List<double>();
            var rawY = new List<double>();
            var gameX = new List<double>();
            var gameY = new List<double>();

            foreach (var item in rawBins)
            {
                if (!gameBins.TryGetValue(item.Key + lag, out var game)) continue;
                rawX.Add(item.Value.X);
                rawY.Add(item.Value.Y);
                gameX.Add(game.X);
                gameY.Add(game.Y);
            }

            var corrX = NativeSessionAnalysisMath.Pearson(rawX, gameX);
            var corrY = NativeSessionAnalysisMath.Pearson(rawY, gameY);
            double score = (corrX.HasValue ? Math.Abs(corrX.Value) : 0)
                         + (corrY.HasValue ? Math.Abs(corrY.Value) : 0);
            if (rawX.Count >= 5 && score > bestScore)
            {
                bestScore = score;
                bestX = corrX;
                bestY = corrY;
                bestLag = lag;
                bestCount = rawX.Count;
            }
        }

        if (bestCount < 5)
        {
            result.Status = "Unavailable: fewer than five shared 10 ms QPC bins within the lag window.";
            return result;
        }

        result.Available = true;
        result.SharedBins = bestCount;
        result.BestLagMilliseconds = bestLag * 10;
        result.HorizontalPearson = bestX;
        result.VerticalPearson = bestY;
        result.Status = result.MultiplePhysicalDevices
            ? "Diagnostic only: multiple mice contributed to Raw Input; the game stream cannot be assigned to one device."
            : "Diagnostic temporal/vector correlation; 10 ms bins are not one-to-one packet matches.";
        return result;
    }

    static void Add(Dictionary<long, VectorSum> bins, long key, double x, double y)
    {
        bins.TryGetValue(key, out var previous);
        bins[key] = new VectorSum(previous.X + x, previous.Y + y);
    }

    static NativeCameraResponseSummary AnalyzeCameraResponse(SessionAnalysisTelemetry session)
    {
        var yawErrors = new List<double>();
        var pitchErrors = new List<double>();
        var yawGains = new List<double>();
        var pitchGains = new List<double>();
        var expected = new List<double>();

        foreach (var e in session.AppliedInputEvents)
        {
            if (e.GameState != 2 || !Finite(e.Dx, e.Dy, e.CurrentSensitivity,
                    e.ZoomSensitivityMultiplier, e.ViewZoom, e.BaseYawBefore, e.BaseYawAfter,
                    e.BasePitchBefore, e.BasePitchAfter))
                continue;

            double scale = NativeSessionAnalysisMath.ExpectedDegreesPerCount(
                e.CurrentSensitivity, e.ZoomSensitivityMultiplier, e.ViewZoom);
            if (scale <= 0) continue;
            expected.Add(scale);

            if (Math.Abs(e.Dx) > 1e-4)
            {
                double actual = NativeSessionAnalysisMath.WrapDegrees(e.BaseYawAfter - e.BaseYawBefore);
                double wanted = e.Dx * scale;
                yawErrors.Add(actual - wanted);
                yawGains.Add(actual / e.Dx);
            }

            // VALORANT clamps pitch at ±89°; samples touching the clamp are excluded.
            if (Math.Abs(e.Dy) > 1e-4 && Math.Abs(e.BasePitchBefore) < 88.5
                && Math.Abs(e.BasePitchAfter) < 88.5)
            {
                double actual = e.BasePitchAfter - e.BasePitchBefore;
                double wanted = -e.Dy * scale * e.VerticalRatio;
                pitchErrors.Add(actual - wanted);
                pitchGains.Add(-actual / e.Dy);
            }
        }

        if (yawErrors.Count == 0 && pitchErrors.Count == 0)
            return new NativeCameraResponseSummary
            {
                Status = "Unavailable: no valid running-state camera input events."
            };

        double? yawMae = Mean(yawErrors.Select(Math.Abs));
        double? pitchMae = Mean(pitchErrors.Select(Math.Abs));
        double? combinedMae = Mean(new[] { yawMae, pitchMae }.Where(x => x.HasValue).Select(x => x!.Value));
        return new NativeCameraResponseSummary
        {
            Available = true,
            HorizontalSamples = yawErrors.Count,
            VerticalSamples = pitchErrors.Count,
            ExpectedDegreesPerCount = Mean(expected),
            ObservedYawDegreesPerCount = Mean(yawGains),
            ObservedPitchDegreesPerCount = Mean(pitchGains),
            HorizontalMeanAbsoluteErrorDegrees = yawMae,
            VerticalMeanAbsoluteErrorDegrees = pitchMae,
            HorizontalRootMeanSquareErrorDegrees = Rmse(yawErrors),
            VerticalRootMeanSquareErrorDegrees = Rmse(pitchErrors),
            TransformConsistent = combinedMae is <= 0.01,
            Status = combinedMae is <= 0.01
                ? "Observed camera deltas match the VALORANT-style mouse-to-view transform within 0.01° mean absolute error."
                : "Camera transform deviations were measured; check zoom, pitch clamp and event timing before interpreting them.",
        };
    }

    static NativeTargetPerformanceSummary SummarizeEpisodes(List<Episode> episodes)
    {
        if (episodes.Count == 0)
            return new NativeTargetPerformanceSummary
            {
                Status = "Unavailable: no valid target-focus episodes were recorded."
            };

        int totalFrames = episodes.Sum(x => x.Frames);
        int onTarget = episodes.Sum(x => x.OnTargetFrames);
        int shots = episodes.Sum(x => x.Shots);
        int hits = episodes.Sum(x => x.Hits);
        int misses = episodes.Sum(x => x.Misses);
        double[] angularErrors = episodes.SelectMany(x => x.AngularErrors).ToArray();
        double[] normalizedErrors = episodes.SelectMany(x => x.NormalizedErrors).ToArray();

        return new NativeTargetPerformanceSummary
        {
            Available = true,
            EpisodeCount = episodes.Count,
            FocusFrames = totalFrames,
            OnTargetPercentage = totalFrames > 0 ? 100.0 * onTarget / totalFrames : null,
            MeanAngularErrorDegrees = Mean(angularErrors),
            RootMeanSquareAngularErrorDegrees = Rmse(angularErrors),
            P95AngularErrorDegrees = Percentile(angularErrors, 0.95),
            MeanNormalizedAngularError = Mean(normalizedErrors),
            MedianFinalResidualErrorDegrees = Median(episodes.Select(x => x.FinalResidualError)),
            MedianAcquisitionMilliseconds = Median(episodes.Where(x => x.AcquisitionMs.HasValue).Select(x => x.AcquisitionMs!.Value)),
            StableSettleEpisodes = episodes.Count(x => x.StableSettle),
            OvershootProxyEpisodes = episodes.Count(x => x.OvershootProxy),
            UndershootProxyEpisodes = episodes.Count(x => x.UndershootProxy),
            ApproachDirectionReversals = episodes.Sum(x => x.ApproachDirectionReversals),
            Shots = shots,
            Hits = hits,
            Misses = misses,
            HitRatePercentage = hits + misses > 0 ? 100.0 * hits / (hits + misses) : null,
            Short = SummarizeRange(episodes.Where(x => x.InitialError < 2.0), "short (<2°)"),
            Medium = SummarizeRange(episodes.Where(x => x.InitialError >= 2.0 && x.InitialError < 8.0), "medium (2–8°)"),
            Long = SummarizeRange(episodes.Where(x => x.InitialError >= 8.0), "long (≥8°)"),
            Status = "Angular error is measured in degrees and normalized by target angular radius. Range labels are initial angular offsets, not mouse travel or world distance.",
        };
    }

    static NativeTargetRangeSummary SummarizeRange(IEnumerable<Episode> source, string label)
    {
        var episodes = source.ToList();
        int frames = episodes.Sum(x => x.Frames);
        int onTarget = episodes.Sum(x => x.OnTargetFrames);
        int hits = episodes.Sum(x => x.Hits);
        int misses = episodes.Sum(x => x.Misses);
        double[] angularErrors = episodes.SelectMany(x => x.AngularErrors).ToArray();
        double[] normalizedErrors = episodes.SelectMany(x => x.NormalizedErrors).ToArray();
        return new NativeTargetRangeSummary
        {
            Label = label,
            Episodes = episodes.Count,
            OnTargetPercentage = frames > 0 ? 100.0 * onTarget / frames : null,
            MeanAngularErrorDegrees = Mean(angularErrors),
            RootMeanSquareAngularErrorDegrees = Rmse(angularErrors),
            P95AngularErrorDegrees = Percentile(angularErrors, 0.95),
            MeanNormalizedAngularError = Mean(normalizedErrors),
            MedianFinalResidualErrorDegrees = Median(episodes.Select(x => x.FinalResidualError)),
            MedianAcquisitionMilliseconds = Median(episodes.Where(x => x.AcquisitionMs.HasValue).Select(x => x.AcquisitionMs!.Value)),
            StableSettleEpisodes = episodes.Count(x => x.StableSettle),
            OvershootProxyEpisodes = episodes.Count(x => x.OvershootProxy),
            UndershootProxyEpisodes = episodes.Count(x => x.UndershootProxy),
            ApproachDirectionReversals = episodes.Sum(x => x.ApproachDirectionReversals),
            Shots = episodes.Sum(x => x.Shots),
            Hits = hits,
            Misses = misses,
            HitRatePercentage = hits + misses > 0 ? 100.0 * hits / (hits + misses) : null,
        };
    }

    static List<Episode> AnalyzeEpisodes(
        IReadOnlyList<SessionAnalysisFrame> frames,
        IReadOnlyList<SessionAnalysisShot> shots)
    {
        var episodes = new List<Episode>();
        int i = 0;
        while (i < frames.Count)
        {
            var first = frames[i];
            if (first.FocusId == 0 || !float.IsFinite(first.T) || !float.IsFinite(first.TargetErrorDeg))
            {
                i++;
                continue;
            }

            int focusId = first.FocusId;
            int j = i;
            while (j + 1 < frames.Count)
            {
                var previous = frames[j];
                var next = frames[j + 1];
                if (next.FocusId != focusId || !float.IsFinite(next.T)
                    || next.T - previous.T > MaximumEpisodeGapSeconds)
                    break;
                j++;
            }

            var span = frames.Skip(i).Take(j - i + 1)
                .Where(x => float.IsFinite(x.T) && float.IsFinite(x.TargetErrorDeg))
                .ToList();

            if (span.Count > 0) episodes.Add(AnalyzeEpisode(span, shots));
            i = j + 1;
        }
        return episodes;
    }

    static Episode AnalyzeEpisode(List<SessionAnalysisFrame> frames, IReadOnlyList<SessionAnalysisShot> allShots)
    {
        var first = frames[0];
        var last = frames[^1];
        double initialError = Math.Max(0, first.TargetErrorDeg);
        int onTarget = frames.Count(x => x.OnTarget);
        double? acquisition = frames.Where(x => x.OnTarget)
            .Select(x => (double?)(x.T - first.T) * 1000.0).FirstOrDefault();

        bool stable = false;
        float? settleStart = null;
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            if (!frame.OnTarget) { settleStart = null; continue; }
            settleStart ??= frame.T;
            if (frame.T - settleStart.Value >= 0.05f) { stable = true; break; }
            if (i + 1 < frames.Count && frames[i + 1].T - frame.T > MaximumEpisodeGapSeconds)
                settleStart = null;
        }

        bool overshoot = false, undershoot = false;
        int approachReversals = 0;
        double initialYaw = first.FocusYaw, initialPitch = first.FocusPitch;
        double initialLength = Math.Sqrt(initialYaw * initialYaw + initialPitch * initialPitch);
        double radius = double.IsFinite(first.FocusRadiusDeg) ? Math.Max(0.05, first.FocusRadiusDeg) : 0.05;
        if (initialLength > 1e-5)
        {
            double ux = initialYaw / initialLength;
            double uy = initialPitch / initialLength;
            double[] projections = frames.Select(f => f.FocusYaw * ux + f.FocusPitch * uy).ToArray();
            double minimumProjection = projections.Min();
            double finalProjection = projections[^1];
            overshoot = minimumProjection < -radius;
            undershoot = acquisition == null && !overshoot && finalProjection > radius;
            int previousDirection = 0;
            for (int i = 1; i < projections.Length; i++)
            {
                double delta = projections[i] - projections[i - 1];
                int direction = Math.Abs(delta) < 1e-4 ? 0 : Math.Sign(delta);
                if (direction != 0 && previousDirection != 0 && direction != previousDirection)
                    approachReversals++;
                if (direction != 0) previousDirection = direction;
            }
        }

        double[] angularErrors = frames.Select(f => Math.Max(0.0, f.TargetErrorDeg)).ToArray();
        double[] normalizedErrors = frames.Select((f, index) =>
        {
            double radiusForFrame = double.IsFinite(f.FocusRadiusDeg) ? Math.Max(0.05, f.FocusRadiusDeg) : 0.05;
            return angularErrors[index] / radiusForFrame;
        }).ToArray();
        double meanError = angularErrors.Average();
        double rmsError = Math.Sqrt(angularErrors.Average(x => x * x));
        double p95Error = Percentile(angularErrors, 0.95) ?? meanError;

        var matchingShots = allShots.Where(s => s.FocusId == first.FocusId
            && float.IsFinite(s.T) && s.T >= first.T && s.T <= last.T).ToList();
        int hits = matchingShots.Count(s => s.Zone > 0);
        int misses = matchingShots.Count(s => s.Zone < 0);

        return new Episode(first.FocusId, first.T, last.T, (float)initialError, frames.Count, onTarget,
            acquisition, stable, overshoot, undershoot, hits + misses, hits, misses,
            angularErrors[^1], meanError, rmsError, p95Error, normalizedErrors.Average(),
            angularErrors, normalizedErrors, approachReversals);
    }

    static NativeInputMovementSummary AnalyzeInputMovement(SessionAnalysisTelemetry session)
    {
        var events = session.AppliedInputEvents
            .Where(x => x.GameState == 2 && double.IsFinite(x.Dx) && double.IsFinite(x.Dy))
            .OrderBy(x => x.MonotonicTimestampTicks)
            .ToList();

        double travelX = 0, travelY = 0, vectorPath = 0;
        int reversalsX = 0, reversalsY = 0;
        int previousX = 0, previousY = 0;
        foreach (var e in events)
        {
            travelX += Math.Abs(e.Dx);
            travelY += Math.Abs(e.Dy);
            vectorPath += Math.Sqrt(e.Dx * e.Dx + e.Dy * e.Dy);
            int signX = Math.Abs(e.Dx) < 1e-4 ? 0 : Math.Sign(e.Dx);
            int signY = Math.Abs(e.Dy) < 1e-4 ? 0 : Math.Sign(e.Dy);
            if (signX != 0 && previousX != 0 && signX != previousX) reversalsX++;
            if (signY != 0 && previousY != 0 && signY != previousY) reversalsY++;
            if (signX != 0) previousX = signX;
            if (signY != 0) previousY = signY;
        }

        return new NativeInputMovementSummary
        {
            Samples = events.Count,
            HorizontalTravelCounts = travelX,
            VerticalTravelCounts = travelY,
            VectorPathCounts = vectorPath,
            HorizontalDirectionReversals = reversalsX,
            VerticalDirectionReversals = reversalsY,
            Status = "Game-applied ScreenRelative movement in counts; this is not physical hand travel or pre-driver HID input.",
        };
    }

    static NativeCameraPathModelsSummary AnalyzeCameraPathModels(SessionAnalysisTelemetry session)
    {
        var events = session.AppliedInputEvents
            .Where(x => x.GameState == 2 && x.MonotonicTimestampTicks > 0)
            .OrderBy(x => x.MonotonicTimestampTicks)
            .ToList();

        var horizontal = new List<NativeResponseObservation>();
        var vertical = new List<NativeResponseObservation>();
        long frequency = session.ClockFrequencyHz;
        if (frequency <= 0)
            return new NativeCameraPathModelsSummary
            {
                Status = "Unavailable: invalid QPC frequency.",
                DriverCurveIdentifiable = false,
            };

        for (int i = 1; i < events.Count; i++)
        {
            var previous = events[i - 1];
            var current = events[i];
            double dt = (current.MonotonicTimestampTicks - previous.MonotonicTimestampTicks) / (double)frequency;
            if (!double.IsFinite(dt) || dt <= 0 || dt > MaximumEpisodeGapSeconds) continue;

            double scale = NativeSessionAnalysisMath.ExpectedDegreesPerCount(
                current.CurrentSensitivity, current.ZoomSensitivityMultiplier, current.ViewZoom);
            if (scale <= 0) continue;

            if (Math.Abs(current.Dx) > 1e-4)
            {
                double actualYaw = NativeSessionAnalysisMath.WrapDegrees(current.BaseYawAfter - current.BaseYawBefore);
                double gain = Math.Abs(actualYaw / current.Dx) / scale;
                double speed = Math.Abs(current.Dx) / dt;
                horizontal.Add(new NativeResponseObservation(speed, gain));
            }

            if (Math.Abs(current.Dy) > 1e-4 && Math.Abs(current.BasePitchBefore) < 88.5
                && Math.Abs(current.BasePitchAfter) < 88.5)
            {
                double actualPitch = current.BasePitchAfter - current.BasePitchBefore;
                double gain = Math.Abs(actualPitch / current.Dy) / (scale * current.VerticalRatio);
                double speed = Math.Abs(current.Dy) / dt;
                vertical.Add(new NativeResponseObservation(speed, gain));
            }
        }

        return new NativeCameraPathModelsSummary
        {
            Horizontal = ToAxisModel(horizontal),
            Vertical = ToAxisModel(vertical),
            DriverCurveIdentifiable = false,
            Status = "These models describe the already-applied game-input-to-camera path. They do not identify or replay Raw Accel's internal curve.",
        };
    }

    static NativeResponseAxisSummary ToAxisModel(List<NativeResponseObservation> observations)
    {
        var model = NativeSessionAnalysisMath.FitResponse(observations);
        return new NativeResponseAxisSummary
        {
            Samples = model.Samples,
            MinimumSpeedCountsPerSecond = model.MinimumSpeed,
            MaximumSpeedCountsPerSecond = model.MaximumSpeed,
            DistinctLogSpeedBands = model.DistinctLogSpeedBands,
            MeanNormalizedGain = model.MeanGain,
            PreferredModel = model.PreferredModel,
            ConstantBic = model.ConstantBic,
            SmoothLogSpeedBic = model.SmoothLogSpeedBic,
            SlopePerLogSpeed = model.SlopePerLogSpeed,
            Sufficient = model.Sufficient,
            DriverCurveIdentifiable = false,
            Status = model.Sufficient
                ? "Sufficient observations for a descriptive camera-path comparison only."
                : "More varied valid in-game movement is required; target-performance metrics remain available independently.",
        };
    }

    static List<string> BuildLimitations(SessionAnalysisTelemetry session, int devices)
    {
        var notes = new List<string>
        {
            "Windows WM_INPUT LastX/LastY values are observed after the filter/driver stack and may already be transformed.",
            "The optional Raw Accel setExtraInfo channel preserves the signed original counts before that driver's transform only for a matched device/configuration and an explicitly consented recording; it is not a USB/HID report capture.",
            "The settings.json file is a read-only snapshot and does not prove which profile was active in the kernel driver during the recording.",
            "When Poll Time Lock is disabled, Original Input speed uses WM_INPUT inter-arrival timing estimates; kernel callback batching cannot be reconstructed.",
            "Stream correlation uses 10 ms QPC bins; event coalescing means bins are not one-to-one packet matches.",
            "X/Y models describe the game-input-to-camera path, not Raw Accel's internal acceleration curve.",
            "Overshoot and undershoot are conservative target-relative geometry proxies, not physical-hand classifications.",
        };
        if (session.RawInputEvents.Count == 0)
            notes.Add($"No post-driver WM_INPUT packets were saved (capture status: {session.RawInputCaptureStatus}).");
        if (!session.OriginalInputConsentGranted && session.RawInputEvents.Count > 0)
            notes.Add("Original Input consent was not active; ExtraInformation was not retained for this recording.");
        else if (session.OriginalInputConsentGranted
            && session.RawInputEvents.All(x => !x.OriginalInputTrusted))
            notes.Add("Original Input consent was active, but no packet passed the device/configuration and payload validation gates.");
        if (session.OriginalInputConsentRevoked)
            notes.Add("Original Input consent was revoked during this recording; previously buffered original-count values were scrubbed.");
        if (devices > 1)
            notes.Add("Multiple physical mouse devices were seen; the logical game-input stream cannot be attributed to one device.");
        if (session.DroppedAppliedInputEvents > 0 || session.DroppedRawInputEvents > 0)
            notes.Add("One or more telemetry streams reached their safety cap; reported totals include dropped-event counters.");
        return notes;
    }

    static bool Finite(params double[] values) => values.All(double.IsFinite);

    static double? Mean(IEnumerable<double> values)
    {
        var array = values.Where(double.IsFinite).ToArray();
        return array.Length == 0 ? null : array.Average();
    }

    static double? Rmse(IEnumerable<double> values)
    {
        var array = values.Where(double.IsFinite).ToArray();
        return array.Length == 0 ? null : Math.Sqrt(array.Average(x => x * x));
    }

    static double? Median(IEnumerable<double> values)
    {
        var array = values.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (array.Length == 0) return null;
        int middle = array.Length / 2;
        return array.Length % 2 == 0 ? (array[middle - 1] + array[middle]) / 2.0 : array[middle];
    }

    static double? Percentile(IEnumerable<double> values, double percentile)
    {
        var array = values.Where(double.IsFinite).OrderBy(x => x).ToArray();
        if (array.Length == 0) return null;
        double position = Math.Clamp(percentile, 0, 1) * (array.Length - 1);
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return array[lower];
        double weight = position - lower;
        return array[lower] * (1 - weight) + array[upper] * weight;
    }
}

public sealed class NativeSessionAnalysisReport
{
    [JsonIgnore] public string? ReportFilePath { get; set; }
    public int SchemaVersion { get; init; } = 2;
    public string SessionId { get; init; } = "";
    public string ModeKey { get; init; } = "";
    public string ModeName { get; init; } = "";
    public string SessionKind { get; init; } = "";
    public DateTimeOffset StartedAtUtc { get; init; }
    public string Status { get; init; } = "";
    public float DurationSeconds { get; init; }
    public float StartingSensitivity { get; init; }
    public int Dpi { get; init; }
    public int PollingRateHzConfigured { get; init; }
    public string SensitivitySource { get; init; } = "";
    public string? UserSelectedRawAccelProfile { get; init; }
    public float? UserConfiguredRawAccelBaseSensitivity { get; init; }
    public string? ReplayFilePath { get; set; }
    public RawAccelProfileSnapshot? RawAccelProfile { get; init; }
    public RawAccelSensFinderResult? RawAccelSearchResult { get; init; }
    public RawAccelComparisonResult? RawAccelComparison { get; init; }
    public string? RawAccelTelemetryFilePath { get; init; }
    public string? RawAccelStyle { get; init; }
    /// <summary>Physical mousepad dimensions entered by the user, separate from usable Sens Finder range.</summary>
    public float? RawAccelMousepadWidthCm { get; init; }
    public float? RawAccelMousepadHeightCm { get; init; }
    public int? RawAccelBaseSensRangePadCm { get; init; }
    public float? RawAccelMinimumBaseSens { get; init; }
    public float? RawAccelMaximumBaseSens { get; init; }
    public float? RawAccelInitialMinimumBaseSens { get; init; }
    public float? RawAccelInitialMaximumBaseSens { get; init; }
    public RawAccelOriginalInputSummary RawAccelOriginalInput { get; init; } = new();
    public NativeDataQualitySummary DataQuality { get; init; } = new();
    public NativeStreamCorrelationSummary StreamCorrelation { get; init; } = new();
    public NativeCameraResponseSummary CameraResponse { get; init; } = new();
    public NativeTargetPerformanceSummary TargetPerformance { get; init; } = new();
    public NativeInputMovementSummary InputMovement { get; init; } = new();
    public NativeCameraPathModelsSummary CameraPathModels { get; init; } = new();
    public NativeSensFinderPerformanceSummary? SensFinderPerformance { get; init; }
    public List<string> Limitations { get; init; } = new();
}

public sealed class NativeDataQualitySummary
{
    public int FrameCount { get; init; }
    public int AppliedInputEventCount { get; init; }
    public int RawInputEventCount { get; init; }
    public int DroppedAppliedInputEvents { get; init; }
    public int DroppedRawInputEvents { get; init; }
    public int DistinctRawInputDevices { get; init; }
    public string RawInputCaptureStatus { get; init; } = "";
    public string RawInputCaptureMessage { get; init; } = "";
    public int RawInputCallbackErrors { get; init; }
    public int RawInputReadErrors { get; init; }
    public bool HasCameraSamples { get; init; }
    public bool HasTargetPerformanceSamples { get; init; }
    public bool HasPostDriverRawInput { get; init; }
    public bool OriginalInputConsentGranted { get; init; }
    public int OriginalInputCandidatePackets { get; init; }
    public int TrustedOriginalInputPackets { get; init; }
    public int RejectedOriginalInputPackets { get; init; }
    public bool RawAccelOriginalInputAvailable { get; init; }
    public string OriginalInputTimingConfidence { get; init; } = "unavailable";
    public bool PreDriverPhysicalInputAvailable { get; init; }
    public bool RawAccelDriverCurveReplayAvailable { get; init; }
}

public sealed class NativeStreamCorrelationSummary
{
    public bool Available { get; set; }
    public int RawInputBins { get; set; }
    public int AppliedInputBins { get; set; }
    public int SharedBins { get; set; }
    public int? BestLagMilliseconds { get; set; }
    public double? HorizontalPearson { get; set; }
    public double? VerticalPearson { get; set; }
    public bool MultiplePhysicalDevices { get; set; }
    public string Status { get; set; } = "";
}

public sealed class NativeCameraResponseSummary
{
    public bool Available { get; init; }
    public int HorizontalSamples { get; init; }
    public int VerticalSamples { get; init; }
    public double? ExpectedDegreesPerCount { get; init; }
    public double? ObservedYawDegreesPerCount { get; init; }
    public double? ObservedPitchDegreesPerCount { get; init; }
    public double? HorizontalMeanAbsoluteErrorDegrees { get; init; }
    public double? VerticalMeanAbsoluteErrorDegrees { get; init; }
    public double? HorizontalRootMeanSquareErrorDegrees { get; init; }
    public double? VerticalRootMeanSquareErrorDegrees { get; init; }
    public bool? TransformConsistent { get; init; }
    public string Status { get; init; } = "";
}

public sealed class NativeTargetPerformanceSummary
{
    public bool Available { get; init; }
    public int EpisodeCount { get; init; }
    public int FocusFrames { get; init; }
    public double? OnTargetPercentage { get; init; }
    public double? MeanAngularErrorDegrees { get; init; }
    public double? RootMeanSquareAngularErrorDegrees { get; init; }
    public double? P95AngularErrorDegrees { get; init; }
    public double? MeanNormalizedAngularError { get; init; }
    public double? MedianFinalResidualErrorDegrees { get; init; }
    public double? MedianAcquisitionMilliseconds { get; init; }
    public int ApproachDirectionReversals { get; init; }
    public int StableSettleEpisodes { get; init; }
    public int OvershootProxyEpisodes { get; init; }
    public int UndershootProxyEpisodes { get; init; }
    public int Shots { get; init; }
    public int Hits { get; init; }
    public int Misses { get; init; }
    public double? HitRatePercentage { get; init; }
    public NativeTargetRangeSummary Short { get; init; } = new();
    public NativeTargetRangeSummary Medium { get; init; } = new();
    public NativeTargetRangeSummary Long { get; init; } = new();
    public string Status { get; init; } = "";
}

public sealed class NativeTargetRangeSummary
{
    public string Label { get; init; } = "";
    public int Episodes { get; init; }
    public double? OnTargetPercentage { get; init; }
    public double? MeanAngularErrorDegrees { get; init; }
    public double? RootMeanSquareAngularErrorDegrees { get; init; }
    public double? P95AngularErrorDegrees { get; init; }
    public double? MeanNormalizedAngularError { get; init; }
    public double? MedianFinalResidualErrorDegrees { get; init; }
    public double? MedianAcquisitionMilliseconds { get; init; }
    public int ApproachDirectionReversals { get; init; }
    public int StableSettleEpisodes { get; init; }
    public int OvershootProxyEpisodes { get; init; }
    public int UndershootProxyEpisodes { get; init; }
    public int Shots { get; init; }
    public int Hits { get; init; }
    public int Misses { get; init; }
    public double? HitRatePercentage { get; init; }
}

public sealed class NativeInputMovementSummary
{
    public int Samples { get; init; }
    public double HorizontalTravelCounts { get; init; }
    public double VerticalTravelCounts { get; init; }
    public double VectorPathCounts { get; init; }
    public int HorizontalDirectionReversals { get; init; }
    public int VerticalDirectionReversals { get; init; }
    public string Status { get; init; } = "";
}

public sealed class NativeCameraPathModelsSummary
{
    public NativeResponseAxisSummary Horizontal { get; init; } = new();
    public NativeResponseAxisSummary Vertical { get; init; } = new();
    public bool DriverCurveIdentifiable { get; init; }
    public string Status { get; init; } = "";
}

public sealed class NativeResponseAxisSummary
{
    public int Samples { get; init; }
    public double? MinimumSpeedCountsPerSecond { get; init; }
    public double? MaximumSpeedCountsPerSecond { get; init; }
    public int DistinctLogSpeedBands { get; init; }
    public double? MeanNormalizedGain { get; init; }
    public string PreferredModel { get; init; } = "insufficient_data";
    public double? ConstantBic { get; init; }
    public double? SmoothLogSpeedBic { get; init; }
    public double? SlopePerLogSpeed { get; init; }
    public bool Sufficient { get; init; }
    public bool DriverCurveIdentifiable { get; init; }
    public string Status { get; init; } = "";
}

using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.Game;

/// <summary>
/// Detailed, shareable per-session analysis data. Separate from compact .vtt Coach history.
/// Records live frames for drills, Practice and calibration modes; writes compressed JSON.
/// Mouse deltas come from Godot ScreenRelative and may already include an external driver transformation.
/// </summary>
public sealed record RawAccelOriginalInputConsentEvent(
    string Action,
    long? MonotonicTimestampTicks,
    DateTimeOffset AtUtc,
    string Source);

public sealed class SessionAnalysisTelemetry
{
    const int KeepPerFolder = int.MaxValue; // Session reports and raw telemetry are permanent history; ReplayArchive has no age/count pruning.
    const int MaximumAppliedInputEvents = 1_000_000;
    const int MaximumRawInputEvents = 2_000_000;
    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public int SchemaVersion { get; init; } = 2;
    public string SessionId { get; init; } = Guid.NewGuid().ToString("N");
    public string ModeKey { get; init; } = "";
    public string ModeName { get; init; } = "";
    public string ModeCategory { get; init; } = "";
    public string SessionKind { get; init; } = "drill";
    public DateTimeOffset StartedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAtUtc { get; private set; }
    public string ClockDomain { get; init; } = "windows_qpc";
    public long ClockFrequencyHz { get; init; } = Stopwatch.Frequency;
    public long StartedAtMonotonicTicks { get; init; }
    public long StartedAtMonotonicTimestampNs { get; init; }
    public string InputSource { get; init; } =
        "Godot InputEventMouseMotion.ScreenRelative; may already be transformed by Windows mouse filters / Raw Accel; not raw HID counts.";
    public string RawInputCaptureMethod { get; init; } =
        "Passive WM_INPUT observation by subclassing Godot's existing Windows window procedure; no separate Raw Input registration; raw messages are always forwarded.";
    public string RawInputCaptureStatus { get; private set; } = "not_started";
    public string RawInputCaptureMessage { get; private set; } = "";
    public long? RawInputCaptureStartedAtTicks { get; private set; }
    public long? RawInputCaptureEndedAtTicks { get; private set; }
    public int RawInputCaptureCallbackErrors { get; private set; }
    public int RawInputCaptureReadErrors { get; private set; }
    public int RawInputDistinctDeviceCount => rawInputDevicePaths.Count;
    /// <summary>Number of WM_INPUT packets with non-zero ExtraInformation; this is a candidate count, not a trusted HID count.</summary>
    public int RawInputExtraInformationCandidateCount => RawInputEvents.Count(x => x.ExtraInformation != 0);
    public string RawInputExtraInformationInterpretation { get; init; } =
        "Raw ulExtraInformation is retained only after explicit per-recording opt-in and is trusted only when a unique Raw Accel device/default configuration enables setExtraInfo. This is Raw Accel original input before its transform, not a raw USB/HID report.";
    public bool OriginalInputConsentGranted { get; private set; }
    public bool OriginalInputConsentRevoked { get; private set; }
    public string OriginalInputConsentStatus { get; private set; } = "not_consented";
    public string OriginalInputConsentSource { get; private set; } = "";
    public long? OriginalInputConsentAtTicks { get; private set; }
    public DateTimeOffset? OriginalInputConsentAtUtc { get; private set; }
    public long? OriginalInputConsentRevokedAtTicks { get; private set; }
    public List<RawAccelOriginalInputConsentEvent> OriginalInputConsentEvents { get; } = new();
    [JsonIgnore] public RawAccelSettingsService.State? RawAccelSettingsSnapshot { get; private set; }
    public List<RawInputMouseSample> RawInputEvents { get; } = new(4096);
    public int DroppedRawInputEvents { get; private set; }
    [JsonIgnore] readonly HashSet<string> rawInputDevicePaths = new(StringComparer.OrdinalIgnoreCase);
    public float StartingSensitivity { get; private set; }
    public int Dpi { get; init; }
    public int PollingRateHzConfigured { get; init; }
    public string SensitivitySource { get; init; } = "VALORANT/imported";
    public string Weapon { get; init; } = "";
    public string Map { get; init; } = "";
    public int Tier { get; init; }
    public float HorizontalFovDegrees { get; init; }
    public float ZoomSensitivityMultiplier { get; init; } = 1f;
    public bool UsesStandardRunHistory { get; init; }
    public bool FreePlay { get; init; }
    public bool IsPractice { get; private set; }
    public bool IsRealRun { get; private set; }
    public string Status { get; private set; } = "running";
    public string? ExitReason { get; private set; }
    public float DurationSeconds { get; private set; }
    public List<SessionAnalysisFrame> Frames { get; } = new(16384);
    public List<SessionAnalysisAppliedInputEvent> AppliedInputEvents { get; } = new(4096);
    public int DroppedAppliedInputEvents { get; private set; }
    public List<SessionAnalysisShot> Shots { get; } = new(512);
    public List<SessionAnalysisEvent> Events { get; } = new(512);
    public SessionAnalysisResult? Result { get; private set; }
    public NativeSessionAnalysisReport? NativeAnalysis { get; private set; }
    public RawAccelProfileSnapshot? RawAccelProfile { get; private set; }
    public RawAccelSensFinderResult? RawAccelSearchResult { get; private set; }
    public RawAccelComparisonResult? RawAccelComparison { get; private set; }
    public string? RawAccelTelemetryFilePath { get; private set; }

    [JsonIgnore] public bool IsSaved { get; private set; }
    [JsonIgnore] public string? SavedFile { get; private set; }

    public static SessionAnalysisTelemetry Create(
        TrainingMode mode, int tier, float startingSensitivity, int dpi, int pollingHz,
        string weapon, string map, bool freePlay, bool useCustomSensitivity,
        bool usesStandardRunHistory, float horizontalFov, float zoomSensitivityMultiplier,
        string? userSelectedRawAccelProfile = null, float? userConfiguredRawAccelBaseSensitivity = null)
    {
        long startedTicks = Stopwatch.GetTimestamp();
        string kind = mode.Key switch
        {
            "sensfinder" => "sensfinder",
            "rawaccel_sensfinder" => "rawaccel_sensfinder",
            _ when freePlay => "practice",
            _ => "drill",
        };
        return new SessionAnalysisTelemetry
        {
            ModeKey = mode.Key,
            ModeName = mode.Name,
            ModeCategory = mode.Category,
            SessionKind = kind,
            StartedAtMonotonicTicks = startedTicks,
            StartedAtMonotonicTimestampNs = QpcToNanoseconds(startedTicks),
            ClockDomain = "windows_qpc",
            ClockFrequencyHz = Stopwatch.Frequency,
            StartingSensitivity = startingSensitivity,
            UserSelectedRawAccelProfile = userSelectedRawAccelProfile,
            UserConfiguredRawAccelBaseSensitivity = userConfiguredRawAccelBaseSensitivity,
            Dpi = dpi,
            PollingRateHzConfigured = Math.Max(0, pollingHz),
            SensitivitySource = mode.Key == "rawaccel_sensfinder"
                ? "Raw Accel Base Sens"
                : useCustomSensitivity ? "ValTrainer custom override" : "VALORANT imported sensitivity",
            Weapon = weapon,
            Map = map,
            Tier = Math.Clamp(tier, 0, 4),
            FreePlay = freePlay,
            IsPractice = freePlay,
            UsesStandardRunHistory = usesStandardRunHistory,
            HorizontalFovDegrees = horizontalFov,
            ZoomSensitivityMultiplier = zoomSensitivityMultiplier,
        };
    }

    public string? UserSelectedRawAccelProfile { get; init; }
    public float? UserConfiguredRawAccelBaseSensitivity { get; init; }

    public static long QpcToNanoseconds(long qpcTicks)
    {
        long frequency = Stopwatch.Frequency;
        if (qpcTicks <= 0 || frequency <= 0) return 0;
        long seconds = qpcTicks / frequency;
        long remainder = qpcTicks % frequency;
        return checked(seconds * 1_000_000_000L +
            remainder * 1_000_000_000L / frequency);
    }

    public void SetStartingSensitivity(float sensitivity)
    {
        if (float.IsFinite(sensitivity) && sensitivity > 0) StartingSensitivity = sensitivity;
    }

    public void SetRawInputCaptureState(
        string status, string message, long? startedAtTicks = null, long? endedAtTicks = null)
    {
        RawInputCaptureStatus = status;
        RawInputCaptureMessage = message;
        if (startedAtTicks is > 0) RawInputCaptureStartedAtTicks ??= startedAtTicks;
        if (endedAtTicks is > 0) RawInputCaptureEndedAtTicks = endedAtTicks;
    }

    public void SetRawAccelSettingsSnapshot(RawAccelSettingsService.State? snapshot) =>
        RawAccelSettingsSnapshot = snapshot;

    /// <summary>
    /// Per-recording opt-in for the Raw Accel setExtraInfo original-count channel.
    /// Revocation immediately scrubs every original-count candidate already buffered in this session.
    /// </summary>
    public void SetOriginalInputConsent(
        bool granted,
        long timestampTicks,
        DateTimeOffset timestampUtc,
        string source = "F9 session consent")
    {
        if (granted)
        {
            if (!OriginalInputConsentGranted)
            {
                OriginalInputConsentGranted = true;
                OriginalInputConsentRevoked = false;
                OriginalInputConsentStatus = "granted";
                OriginalInputConsentSource = source;
                OriginalInputConsentAtTicks = timestampTicks > 0 ? timestampTicks : null;
                OriginalInputConsentAtUtc = timestampUtc;
                OriginalInputConsentRevokedAtTicks = null;
                OriginalInputConsentEvents.Add(new RawAccelOriginalInputConsentEvent(
                    "granted", timestampTicks > 0 ? timestampTicks : null, timestampUtc, source));
            }
            return;
        }

        if (!OriginalInputConsentGranted) return;
        OriginalInputConsentGranted = false;
        OriginalInputConsentRevoked = true;
        OriginalInputConsentStatus = "revoked";
        OriginalInputConsentRevokedAtTicks = timestampTicks > 0 ? timestampTicks : null;
        OriginalInputConsentEvents.Add(new RawAccelOriginalInputConsentEvent(
            "revoked", timestampTicks > 0 ? timestampTicks : null, timestampUtc, source));
        foreach (RawInputMouseSample existing in RawInputEvents)
            existing.ClearOriginalInput();
    }

    public void AddRawInputSample(RawInputMouseSample sample, string? task = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (!string.IsNullOrWhiteSpace(task)) sample.Task = task;

        if (!OriginalInputConsentGranted || !sample.OriginalInputConsentActive)
        {
            sample.ClearOriginalInput();
            sample.OriginalInputStatus = OriginalInputConsentRevoked ? "consent_revoked" : "not_consented";
        }
        else if (RawAccelSettingsSnapshot == null)
        {
            sample.ClearOriginalInput();
            sample.OriginalInputStatus = "settings_snapshot_unavailable";
        }
        else
        {
            RawAccelSettingsService.ExtraInfoResolution resolution =
                RawAccelSettingsSnapshot.ResolveExtraInfo(sample.DevicePath);
            sample.OriginalInputConfigSource = resolution.Source;
            sample.OriginalInputDeviceId = resolution.DeviceId;
            sample.OriginalInputDeviceName = resolution.DeviceName;
            sample.OriginalInputProfileName = resolution.ProfileName;
            sample.OriginalInputDeviceDpi = resolution.DeviceDpi;
            sample.OriginalInputPollingRateHz = resolution.PollingRateHz;
            sample.OriginalInputPollTimeLock = resolution.PollTimeLock;
            sample.OriginalInputMinimumTimeMs = resolution.MinimumTimeMs;
            sample.OriginalInputMaximumTimeMs = resolution.MaximumTimeMs;

            if (!resolution.Resolved || !resolution.Enabled)
            {
                sample.ExtraInformation = 0;
                sample.OriginalDx = null;
                sample.OriginalDy = null;
                sample.OriginalInputTrusted = false;
                sample.OriginalInputStatus = resolution.Status;
            }
            else if (sample.ExtraInformation == 0)
            {
                sample.OriginalInputStatus = "no_original_payload";
            }
            else
            {
                var original = WindowsRawInputCapture.DecodeExtraInformationCandidate(sample.ExtraInformation);
                if (original.X == 0 && original.Y == 0
                    && (sample.OutputDx != 0 || sample.OutputDy != 0))
                {
                    sample.ExtraInformation = 0;
                    sample.OriginalInputStatus = "zero_original_pair_conflicts_with_output";
                }
                else
                {
                    sample.OriginalDx = original.X;
                    sample.OriginalDy = original.Y;
                    sample.OriginalInputTrusted = true;
                    sample.OriginalInputStatus = "trusted_rawaccel_original_input";
                }
            }
        }

        if (RawInputEvents.Count >= MaximumRawInputEvents)
        {
            DroppedRawInputEvents++;
            return;
        }
        RawInputEvents.Add(sample);
        if (!string.IsNullOrWhiteSpace(sample.DevicePath))
            rawInputDevicePaths.Add(sample.DevicePath);
    }

    public void SetRawInputCaptureDiagnostics(int callbackErrors, int readErrors)
    {
        RawInputCaptureCallbackErrors = Math.Max(0, callbackErrors);
        RawInputCaptureReadErrors = Math.Max(0, readErrors);
    }

    public void AddAppliedInputEvent(
        long timestampTicks, int frameIndex, float sessionTime, byte gameState,
        float dx, float dy, float currentSensitivity, float zoomSensitivityMultiplier,
        float viewYawBefore, float viewPitchBefore,
        float viewYaw, float viewPitch,
        float baseYawBefore, float basePitchBefore,
        float baseYawAfter, float basePitchAfter, float viewZoom, float verticalRatio = 1)
    {
        if (AppliedInputEvents.Count >= MaximumAppliedInputEvents)
        {
            DroppedAppliedInputEvents++;
            return;
        }
        AppliedInputEvents.Add(new SessionAnalysisAppliedInputEvent
        {
            Index = AppliedInputEvents.Count,
            FrameIndex = frameIndex,
            MonotonicTimestampTicks = timestampTicks,
            MonotonicTimestampNs = QpcToNanoseconds(timestampTicks),
            T = sessionTime,
            GameState = gameState,
            Dx = dx,
            Dy = dy,
            DeltaMagnitude = MathF.Sqrt(dx * dx + dy * dy),
            CurrentSensitivity = currentSensitivity,
            VerticalRatio = verticalRatio,
            ZoomSensitivityMultiplier = zoomSensitivityMultiplier,
            ViewYawBefore = viewYawBefore,
            ViewPitchBefore = viewPitchBefore,
            ViewYaw = viewYaw,
            ViewPitch = viewPitch,
            BaseYawBefore = baseYawBefore,
            BasePitchBefore = basePitchBefore,
            BaseYawAfter = baseYawAfter,
            BasePitchAfter = basePitchAfter,
            ViewZoom = viewZoom,
        });
    }

    public void AddFrame(
        FrameSample frame, float simulationDeltaSeconds, float realFrameDeltaSeconds,
        float currentSensitivity, float? trialSensitivity, bool triggerHeld, bool firePressed,
        bool adsHeld, bool crouching, bool grounded, bool alive, float moveSpeedScale, float engineTimeScale,
        long monotonicTimestampTicks)
    {
        float realDt = Math.Max(0.0001f, realFrameDeltaSeconds);
        float magnitude = MathF.Sqrt(frame.Dx * frame.Dx + frame.Dy * frame.Dy);
        Frames.Add(new SessionAnalysisFrame
        {
            Index = Frames.Count,
            MonotonicTimestampTicks = monotonicTimestampTicks,
            MonotonicTimestampNs = QpcToNanoseconds(monotonicTimestampTicks),
            T = frame.T,
            SimulationDeltaSeconds = Math.Max(0, simulationDeltaSeconds),
            RealFrameDeltaSeconds = realDt,
            ObservedFrameRateHz = 1f / realDt,
            ViewYaw = frame.Yaw,
            ViewPitch = frame.Pitch,
            AppliedDx = frame.Dx,
            AppliedDy = frame.Dy,
            AppliedDeltaMagnitude = magnitude,
            AppliedDeltaMagnitudePerSecond = magnitude / realDt,
            CurrentSensitivity = currentSensitivity,
            TrialSensitivity = trialSensitivity,
            FocusId = frame.FocusId,
            FocusYaw = frame.FocusYaw,
            FocusPitch = frame.FocusPitch,
            FocusRadiusDeg = frame.FocusRadius,
            TargetErrorDeg = frame.FocusErr,
            OnTarget = frame.FocusId != 0 && frame.FocusErr <= frame.FocusRadius,
            PlayerGroundSpeed = frame.Speed,
            Flags = frame.Flags,
            TriggerHeld = triggerHeld,
            FirePressedThisFrame = firePressed,
            AdsHeld = adsHeld,
            Crouching = crouching,
            Grounded = grounded,
            Alive = alive,
            MoveSpeedScale = moveSpeedScale,
            EngineTimeScale = engineTimeScale,
        });
    }

    public void AddEvent(float t, string kind, float a, float b, float currentSensitivity)
    {
        long timestampTicks = Stopwatch.GetTimestamp();
        Events.Add(new SessionAnalysisEvent
        {
            Index = Events.Count,
            MonotonicTimestampTicks = timestampTicks,
            MonotonicTimestampNs = QpcToNanoseconds(timestampTicks),
            T = t,
            Kind = kind,
            A = float.IsFinite(a) ? a : null,
            B = float.IsFinite(b) ? b : null,
            CurrentSensitivity = currentSensitivity,
        });
    }

    public void AddShots(IEnumerable<ShotSample> shots, IReadOnlyList<long>? timestampTicks = null)
    {
        int index = 0;
        foreach (var shot in shots)
        {
            long ticks = timestampTicks != null && index < timestampTicks.Count
                ? timestampTicks[index]
                : 0;
            Shots.Add(new SessionAnalysisShot
            {
                Index = Shots.Count,
                MonotonicTimestampTicks = ticks,
                MonotonicTimestampNs = ticks > 0 ? QpcToNanoseconds(ticks) : 0,
                T = shot.T,
                Yaw = shot.Yaw,
                Pitch = shot.Pitch,
                Zone = shot.Zone,
                FocusId = shot.FocusId,
                ErrorYaw = shot.ErrYaw,
                ErrorPitch = shot.ErrPitch,
                FocusRadiusDeg = shot.FocusRadius,
                PlayerGroundSpeed = shot.Speed,
                Accurate = shot.Accurate,
            });
            index++;
        }
    }

    public void Complete(
        string status, string? exitReason, float durationSeconds, bool isPractice, bool isRealRun,
        int score, int shots, int hits, int kills, int deaths, IEnumerable<(string Label, string Value)> resultLines)
    {
        bool calibration = SessionKind is "sensfinder" or "rawaccel_sensfinder";
        if (calibration && status == "practice_completed") status = "calibration_completed";
        Status = status;
        ExitReason = exitReason;
        DurationSeconds = Math.Max(0, durationSeconds);
        IsPractice = isPractice && !calibration;
        IsRealRun = isRealRun;
        EndedAtUtc = DateTimeOffset.UtcNow;
        Result = new SessionAnalysisResult
        {
            Score = score,
            Shots = shots,
            Hits = hits,
            Kills = kills,
            Deaths = deaths,
            Accuracy = shots > 0 ? (float)hits / shots : 0,
            IsPractice = IsPractice,
            IsRealRun = IsRealRun,
            Lines = resultLines.Select(x => new SessionAnalysisValue { Label = x.Label, Value = x.Value }).ToList(),
        };
    }

    public void SetNativeAnalysisReport(NativeSessionAnalysisReport report) => NativeAnalysis = report;

    public void SetRawAccelDetails(
        RawAccelProfileSnapshot? profile,
        RawAccelSensFinderResult? searchResult,
        RawAccelComparisonResult? comparison,
        string? telemetryFilePath)
    {
        RawAccelProfile = profile;
        RawAccelSearchResult = searchResult;
        RawAccelComparison = comparison;
        RawAccelTelemetryFilePath = telemetryFilePath;
    }

    string Folder => ModeKey switch
    {
        "rawaccel_sensfinder" => "rawaccel/telemetry",
        "sensfinder" => "telemetry/sensfinder",
        _ when IsPractice || FreePlay => "telemetry/practice",
        _ => "telemetry/drills",
    };

    public string? Save()
    {
        if (IsSaved) return SavedFile;
        string dir = Paths.DataSubDir(Folder);
        string safeMode = string.Concat(ModeKey.Select(c =>
            char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        string stamp = StartedAtUtc.UtcDateTime.ToString("yyyyMMdd_HHmmss_fff",
            System.Globalization.CultureInfo.InvariantCulture);
        string file = Path.Combine(dir, $"{stamp}_{safeMode}_{SessionId[..8]}.json.gz");
        string temp = file + ".tmp";
        try
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(this, Json);
            if (!NativeSessionArtifactStore.SaveCompressedSession(file, payload))
                throw new IOException("Could not write compressed session telemetry.");
            SavedFile = file;
            IsSaved = true;
            Prune(dir);
            return file;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            Log.Error($"[session-telemetry] save failed for {ModeKey}: {ex.Message}");
            return null;
        }
    }

    static void Prune(string dir)
    {
        _ = NativeSessionArtifactStore.Prune(dir, KeepPerFolder);
    }
}

public struct SessionAnalysisFrame
{
    public int Index { get; init; }
    public long MonotonicTimestampTicks { get; init; }
    public long MonotonicTimestampNs { get; init; }
    public float T { get; init; }
    public float SimulationDeltaSeconds { get; init; }
    public float RealFrameDeltaSeconds { get; init; }
    public float ObservedFrameRateHz { get; init; }
    public float ViewYaw { get; init; }
    public float ViewPitch { get; init; }
    public float AppliedDx { get; init; }
    public float AppliedDy { get; init; }
    public float AppliedDeltaMagnitude { get; init; }
    public float AppliedDeltaMagnitudePerSecond { get; init; }
    public float CurrentSensitivity { get; init; }
    public float? TrialSensitivity { get; init; }
    public int FocusId { get; init; }
    public float FocusYaw { get; init; }
    public float FocusPitch { get; init; }
    public float FocusRadiusDeg { get; init; }
    public float TargetErrorDeg { get; init; }
    public bool OnTarget { get; init; }
    public float PlayerGroundSpeed { get; init; }
    public byte Flags { get; init; }
    public bool TriggerHeld { get; init; }
    public bool FirePressedThisFrame { get; init; }
    public bool AdsHeld { get; init; }
    public bool Crouching { get; init; }
    public bool Grounded { get; init; }
    public bool Alive { get; init; }
    public float MoveSpeedScale { get; init; }
    public float EngineTimeScale { get; init; }
}

public struct SessionAnalysisAppliedInputEvent
{
    public SessionAnalysisAppliedInputEvent() { }
    public int Index { get; init; }
    public int FrameIndex { get; init; }
    public long MonotonicTimestampTicks { get; init; }
    public long MonotonicTimestampNs { get; init; }
    public float T { get; init; }
    public byte GameState { get; init; } // 1=countdown, 2=running
    public float Dx { get; init; }
    public float Dy { get; init; }
    public float DeltaMagnitude { get; init; }
    public float CurrentSensitivity { get; init; }
    public float VerticalRatio { get; init; } = 1;
    public float ZoomSensitivityMultiplier { get; init; }
    public float ViewYawBefore { get; init; }
    public float ViewPitchBefore { get; init; }
    public float ViewYaw { get; init; }
    public float ViewPitch { get; init; }
    /// <summary>Base PlayerView angles before/after Look, excluding recoil offsets.</summary>
    public float BaseYawBefore { get; init; }
    public float BasePitchBefore { get; init; }
    public float BaseYawAfter { get; init; }
    public float BasePitchAfter { get; init; }
    public float ViewZoom { get; init; }
}

public struct SessionAnalysisShot
{
    public int Index { get; init; }
    public long MonotonicTimestampTicks { get; init; }
    public long MonotonicTimestampNs { get; init; }
    public float T { get; init; }
    public float Yaw { get; init; }
    public float Pitch { get; init; }
    public sbyte Zone { get; init; }
    public int FocusId { get; init; }
    public float ErrorYaw { get; init; }
    public float ErrorPitch { get; init; }
    public float FocusRadiusDeg { get; init; }
    public float PlayerGroundSpeed { get; init; }
    public bool Accurate { get; init; }
}

public sealed class SessionAnalysisEvent
{
    public int Index { get; init; }
    public long MonotonicTimestampTicks { get; init; }
    public long MonotonicTimestampNs { get; init; }
    public float T { get; init; }
    public string Kind { get; init; } = "";
    public float? A { get; init; }
    public float? B { get; init; }
    public float CurrentSensitivity { get; init; }
}

public sealed class SessionAnalysisResult
{
    public int Score { get; init; }
    public int Shots { get; init; }
    public int Hits { get; init; }
    public int Kills { get; init; }
    public int Deaths { get; init; }
    public float Accuracy { get; init; }
    public bool IsPractice { get; init; }
    public bool IsRealRun { get; init; }
    public List<SessionAnalysisValue> Lines { get; init; } = new();
}

public sealed class SessionAnalysisValue
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

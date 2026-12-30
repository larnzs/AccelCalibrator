using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Modes;

namespace ValTrainer.Analysis;

/// <summary>Per-frame values derived only from fields present in the game's saved replay timeline.</summary>
public sealed class RunMetricFrame
{
    public float T { get; set; }
    public float DeltaSeconds { get; set; }
    public bool TimingValid { get; set; }
    public float InputDxObserved { get; set; }
    public float InputDyObserved { get; set; }
    public float InputDeltaObserved { get; set; }
    public float? InputSpeedObservedCountsPerSecond { get; set; }
    public float? CameraDeltaYawDeg { get; set; }
    public float? CameraDeltaPitchDeg { get; set; }
    public float? CameraAngularSpeedDegPerSecond { get; set; }
    public float? CameraAngularAccelerationDegPerSecond2 { get; set; }
    public float? CameraAngularJerkDegPerSecond3 { get; set; }
    public int FocusId { get; set; }
    public float? TargetErrorDeg { get; set; }
    public float? TargetErrorRadii { get; set; }
    public float? TargetErrorRateDegPerSecond { get; set; }
    public bool? OnTarget { get; set; }
    public float PlayerSpeedMetersPerSecond { get; set; }
    public byte Flags { get; set; }
}

/// <summary>Engagement details retained with the metric report, including stationary-target over / undershoot.</summary>
public sealed class RunMetricTrial
{
    public int Id { get; set; }
    public bool Bot { get; set; }
    public bool Static { get; set; }
    public bool Predictable { get; set; }
    public bool Hit { get; set; }
    public bool Head { get; set; }
    public bool HasPrimary { get; set; }
    public float StartSeconds { get; set; }
    public float? OnsetSeconds { get; set; }
    public float? PrimaryEndSeconds { get; set; }
    public float? OnTargetSeconds { get; set; }
    public float? FirstShotSeconds { get; set; }
    public float? HitSeconds { get; set; }
    public float EndSeconds { get; set; }
    public float AmplitudeDeg { get; set; }
    public float TargetRadiusDeg { get; set; }
    public float? DirectionDeg { get; set; }
    public float? Gain { get; set; }
    public bool Overshoot { get; set; }
    public bool Undershoot { get; set; }
    public int Corrections { get; set; }
    public bool HasFirstShot { get; set; }
    public bool FirstShotHit { get; set; }
    public float? FirstShotErrorRadii { get; set; }
}

public sealed class RunMetricMoment
{
    public float StartSeconds { get; set; }
    public float EndSeconds { get; set; }
    public string Code { get; set; } = "";
    public string Label { get; set; } = "";
    public int TrialIndex { get; set; } = -1;
}

public sealed class RunMetricSummary
{
    public int FrameCount { get; set; }
    public int ValidTimingFrames { get; set; }
    public int ShotCount { get; set; }
    public int EventCount { get; set; }
    public int TargetFrameCount { get; set; }
    public int OnTargetFrames { get; set; }
    public float? OnTargetPercent { get; set; }
    public float ObservedMousePathCounts { get; set; }
    public float ObservedNetDxCounts { get; set; }
    public float ObservedNetDyCounts { get; set; }
    public int ObservedXDirectionReversals { get; set; }
    public int ObservedYDirectionReversals { get; set; }
    public float? MeanObservedInputSpeedCountsPerSecond { get; set; }
    public float? P95ObservedInputSpeedCountsPerSecond { get; set; }
    public float? MeanCameraAngularSpeedDegPerSecond { get; set; }
    public float? P95CameraAngularSpeedDegPerSecond { get; set; }
    public float? MeanCameraAngularAccelerationDegPerSecond2 { get; set; }
    public float? P95CameraAngularAccelerationDegPerSecond2 { get; set; }
    public float? MeanCameraAngularJerkDegPerSecond3 { get; set; }
    public float? P95CameraAngularJerkDegPerSecond3 { get; set; }
    public float? MeanTargetErrorDeg { get; set; }
    public float? P95TargetErrorDeg { get; set; }
    public float? MeanTargetErrorRadii { get; set; }
    public int EngagementCount { get; set; }
    public int StaticTargetFlicks { get; set; }
    public int StaticTargetOvershoots { get; set; }
    public int StaticTargetUndershoots { get; set; }
}

/// <summary>One point on the official profile's theoretical curve; it is not a measured physical-driver sample.</summary>
public sealed class RawAccelCurveReference
{
    public string Axis { get; set; } = "";
    public string Mode { get; set; } = "";
    public string SpeedReference { get; set; } = "";
    public double SpeedRatio { get; set; }
    public double InputSpeedAfterDomain { get; set; }
    public double CurveMultiplier { get; set; }
    public double RangeAdjustedMultiplier { get; set; }
    public double OutputDpiRatio { get; set; }
}

/// <summary>
/// Complete per-run metrics sidecar. The .vtt stores the original high-rate replay frames; this file stores their
/// analytical derivatives, all available RunAnalysis metric families, issue moments, engagement details and the
/// read-only Raw Accel profile / theoretical curve snapshot.
/// </summary>
public sealed class RunMetricsReport
{
    public int SchemaVersion { get; set; } = 1;
    public string SessionId { get; set; } = "";
    public string ReplayFile { get; set; } = "";
    public string Mode { get; set; } = "";
    public int Tier { get; set; }
    public DateTime When { get; set; }
    public float Duration { get; set; }
    public float Sensitivity { get; set; }
    public int Dpi { get; set; }
    public string Weapon { get; set; } = "";
    public string Map { get; set; } = "";
    public int FrameRateSampleCount { get; set; }
    public Dictionary<string, float> Metrics { get; set; } = new(StringComparer.Ordinal);
    public RunMetricSummary Summary { get; set; } = new();
    public AimAccuracyReport AimAccuracy { get; set; } = new();
    public List<RunMetricFrame> Frames { get; set; } = new();
    public List<RunMetricTrial> Trials { get; set; } = new();
    public List<RunMetricMoment> Moments { get; set; } = new();
    public NativeSessionAnalysisReport? NativeAnalysis { get; set; }
    public RawAccelSettingsService.Profile? RawAccelProfile { get; set; }
    public RawAccelSettingsService.Device? RawAccelDevice { get; set; }
    public string RawAccelProfileStatus { get; set; } = "";
    public bool PreDriverPhysicalInputAvailable { get; set; }
    public string InputInterpretation { get; set; } =
        "Dx/Dy are Godot ScreenRelative values recorded by ValTrainer; with Raw Accel enabled they may already be driver-transformed. Derived speed is game-observed, not physical hand speed.";
    public string? RawAccelTelemetryFile { get; set; }
    public RawAccelRunTelemetryInfo? RawAccelRunTelemetry { get; set; }
    public List<RawAccelCurvePoint> RawAccelRunCurve { get; set; } = new();
    public List<RawAccelCurveReference> RawAccelTheoreticalCurve { get; set; } = new();
    public string RawAccelCurveNote { get; set; } =
        "Theoretical curve values are evaluated from the imported settings.json profile. Stateful smoothing depends on the preceding physical input stream; actual per-frame driver multipliers are not claimed without verified pre-driver input.";

    // Raw Accel Sens Finder's dedicated sidecar is folded into this Replay-linked report.
    // These are recorded experiment samples/results, not reconstructed physical HID input.
    public RawAccelProfileSnapshot? RawAccelSensFinderProfile { get; set; }
    public List<RawAccelCurvePoint> RawAccelSensFinderCurve { get; set; } = new();
    public List<RawAccelAppliedSample> RawAccelAppliedMovement { get; set; } = new();
    public List<RawAccelEvent> RawAccelEvents { get; set; } = new();
    public List<RawAccelBlockResult> RawAccelBlocks { get; set; } = new();
    public List<RawAccelTrialResult> RawAccelTrials { get; set; } = new();
    public List<RawAccelStageResult> RawAccelStages { get; set; } = new();
    public RawAccelSensFinderResult? RawAccelSearchResult { get; set; }
    public RawAccelComparisonResult? RawAccelComparison { get; set; }
}

/// <summary>Lightweight summary read by Coach / Issues; it intentionally omits the high-rate frame arrays.</summary>
public sealed class RunMetricsOverview
{
    public int SchemaVersion { get; set; }
    public string SessionId { get; set; } = "";
    public string ReplayFile { get; set; } = "";
    public string Mode { get; set; } = "";
    public int Tier { get; set; }
    public DateTime When { get; set; }
    public float Duration { get; set; }
    public float Sensitivity { get; set; }
    public int Dpi { get; set; }
    public string Weapon { get; set; } = "";
    public string Map { get; set; } = "";
    public Dictionary<string, float> Metrics { get; set; } = new(StringComparer.Ordinal);
    public RunMetricSummary Summary { get; set; } = new();
    public AimAccuracyReport AimAccuracy { get; set; } = new();
    public RawAccelSettingsService.Profile? RawAccelProfile { get; set; }
    public RawAccelProfileSnapshot? RawAccelSensFinderProfile { get; set; }
    public RawAccelSensFinderResult? RawAccelSearchResult { get; set; }
    public RawAccelComparisonResult? RawAccelComparison { get; set; }
    public RawAccelRunTelemetryInfo? RawAccelRunTelemetry { get; set; }
    public string RawAccelProfileStatus { get; set; } = "";
    public NativeSessionAnalysisReport? NativeAnalysis { get; set; }
}

/// <summary>Builds, persists, and retrieves the detailed analysis next to each .vtt Replay.</summary>
public static class RunMetricsStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    public static string FileFor(string replayFile) => Path.ChangeExtension(replayFile, ".metrics.json");

    public static RunMetricsReport Build(RunTelemetry run, RunInsights? insights = null, string? replayFile = null,
        NativeSessionAnalysisReport? nativeAnalysis = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        insights ??= RunInsights.Build(run);
        var metrics = RunAnalysis.Run(run);
        var report = new RunMetricsReport
        {
            SessionId = run.SessionId,
            ReplayFile = replayFile ?? run.SourceFile ?? "",
            Mode = run.Mode,
            Tier = run.Tier,
            When = run.When,
            Duration = run.Duration,
            Sensitivity = run.Sens,
            Dpi = run.Dpi,
            Weapon = run.Weapon,
            Map = run.Map,
            Metrics = metrics,
            NativeAnalysis = nativeAnalysis,
            RawAccelProfile = run.RawAccelProfile,
            RawAccelDevice = run.RawAccelDevice,
            RawAccelProfileStatus = run.RawAccelProfileStatus,
            PreDriverPhysicalInputAvailable = false,
            RawAccelTelemetryFile = run.RawAccelTelemetryFile,
            RawAccelRunTelemetry = run.RawAccelRunTelemetry,
        };

        report.Trials = insights.Trials.Select(t => new RunMetricTrial
        {
            Id = t.Id,
            Bot = t.Bot,
            Static = t.Static,
            Predictable = t.Predictable,
            Hit = t.Hit,
            Head = t.Head,
            HasPrimary = t.HasPrimary,
            StartSeconds = t.T0,
            OnsetSeconds = Finite(t.TOnset),
            PrimaryEndSeconds = Finite(t.TPrimEnd),
            OnTargetSeconds = Finite(t.TOnTarget),
            FirstShotSeconds = Finite(t.TShot),
            HitSeconds = Finite(t.THit),
            EndSeconds = Finite(t.TEnd) ?? 0,
            AmplitudeDeg = Finite(t.AmpDeg) ?? 0,
            TargetRadiusDeg = Finite(t.RadiusDeg) ?? 0,
            DirectionDeg = Finite(t.DirDeg),
            Gain = Finite(t.Gain),
            Overshoot = t.Over,
            Undershoot = t.Under,
            Corrections = t.Corrections,
            HasFirstShot = t.HasFirstShot,
            FirstShotHit = t.FirstHit,
            FirstShotErrorRadii = Finite(t.FirstShotErrR),
        }).ToList();
        report.Moments = insights.Moments.Select(m => new RunMetricMoment
        {
            StartSeconds = m.T0, EndSeconds = m.T1, Code = m.Code, Label = m.Label, TrialIndex = m.Trial,
        }).ToList();

        BuildFrameMetrics(run, report);
        report.AimAccuracy = AimAccuracyMetrics.Build(report.Frames, report.Mode);
        if (run.RawAccelProfile != null)
            report.RawAccelTheoreticalCurve = BuildRawAccelCurve(run.RawAccelProfile);

        // Generic run metadata and the theoretical curve come from the compact .vtt header and the read-only
        // settings snapshot above. Do not open the potentially large high-rate .ratt sidecar while building metrics.
        // Only Raw Accel Sens Finder's specialized (comparatively small) experiment payload needs expansion here.
        bool hasDedicatedRawAccelSensFinderTrace =
            string.Equals(report.RawAccelRunTelemetry?.SessionKind, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase)
            || report.RawAccelRunTelemetry == null
                && string.Equals(report.Mode, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase);
        if (hasDedicatedRawAccelSensFinderTrace)
            LoadRawAccelTelemetry(report.RawAccelTelemetryFile, report);

        report.FrameRateSampleCount = report.Frames.Count;
        return report;
    }

    static void BuildFrameMetrics(RunTelemetry run, RunMetricsReport report)
    {
        var frames = run.Frames;
        report.Frames.Capacity = frames.Count;
        double previousAngularSpeed = double.NaN, previousAngularAcceleration = double.NaN;
        int previousSignX = 0, previousSignY = 0;
        double px = 0, py = 0;
        var inputSpeeds = new List<float>(frames.Count);
        var angularSpeeds = new List<float>(frames.Count);
        var angularAccelerations = new List<float>(frames.Count);
        var angularJerks = new List<float>(frames.Count);
        var targetErrors = new List<float>(frames.Count);
        var targetErrorRadii = new List<float>(frames.Count);
        int targetFrames = 0, onTarget = 0, reversalX = 0, reversalY = 0, validTiming = 0;
        double totalPath = 0;

        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            float dx = Finite(f.Dx) ?? 0, dy = Finite(f.Dy) ?? 0;
            float inputDelta = (float)Hypot(dx, dy);
            float focusError = Finite(f.FocusErr) ?? float.NaN;
            float focusRadius = Finite(f.FocusRadius) ?? 0;
            var sample = new RunMetricFrame
            {
                T = Finite(f.T) ?? (i > 0 ? report.Frames[^1].T : 0),
                InputDxObserved = dx,
                InputDyObserved = dy,
                InputDeltaObserved = inputDelta,
                FocusId = f.FocusId,
                PlayerSpeedMetersPerSecond = Finite(f.Speed) ?? 0,
                Flags = f.Flags,
            };
            totalPath += sample.InputDeltaObserved;
            px += f.Dx;
            py += f.Dy;
            if (i > 0)
            {
                var prev = frames[i - 1];
                double dt = f.T - prev.T;
                if (double.IsFinite(dt) && dt > 0.0001 && dt <= 0.25
                    && float.IsFinite(f.Yaw) && float.IsFinite(prev.Yaw)
                    && float.IsFinite(f.Pitch) && float.IsFinite(prev.Pitch))
                {
                    validTiming++;
                    sample.TimingValid = true;
                    sample.DeltaSeconds = (float)dt;
                    sample.InputSpeedObservedCountsPerSecond = (float)(sample.InputDeltaObserved / dt);
                    inputSpeeds.Add(sample.InputSpeedObservedCountsPerSecond.Value);

                    double dyaw = WrapDegrees(f.Yaw - prev.Yaw);
                    double dpitch = f.Pitch - prev.Pitch;
                    sample.CameraDeltaYawDeg = (float)dyaw;
                    sample.CameraDeltaPitchDeg = (float)dpitch;
                    double angularSpeed = Hypot(dyaw, dpitch) / dt;
                    sample.CameraAngularSpeedDegPerSecond = (float)angularSpeed;
                    angularSpeeds.Add((float)angularSpeed);

                    if (double.IsFinite(previousAngularSpeed))
                    {
                        double acceleration = (angularSpeed - previousAngularSpeed) / dt;
                        sample.CameraAngularAccelerationDegPerSecond2 = (float)acceleration;
                        angularAccelerations.Add((float)Math.Abs(acceleration));
                        if (double.IsFinite(previousAngularAcceleration))
                        {
                            double jerk = (acceleration - previousAngularAcceleration) / dt;
                            sample.CameraAngularJerkDegPerSecond3 = (float)jerk;
                            angularJerks.Add((float)Math.Abs(jerk));
                        }
                        previousAngularAcceleration = acceleration;
                    }
                    previousAngularSpeed = angularSpeed;
                    if (f.Dx != 0)
                    {
                        int sign = Math.Sign(f.Dx);
                        if (previousSignX != 0 && sign != previousSignX) reversalX++;
                        previousSignX = sign;
                    }
                    if (f.Dy != 0)
                    {
                        int sign = Math.Sign(f.Dy);
                        if (previousSignY != 0 && sign != previousSignY) reversalY++;
                        previousSignY = sign;
                    }
                }
                else
                {
                    sample.TimingValid = false;
                    sample.DeltaSeconds = double.IsFinite(dt) && dt > 0 ? (float)dt : 0;
                    previousAngularSpeed = double.NaN;
                    previousAngularAcceleration = double.NaN;
                    previousSignX = previousSignY = 0;
                }
            }

            if (f.FocusId != 0 && focusRadius > 0 && float.IsFinite(focusError))
            {
                targetFrames++;
                float error = focusError;
                sample.TargetErrorDeg = error;
                sample.TargetErrorRadii = error / Math.Max(0.001f, focusRadius);
                sample.OnTarget = error <= focusRadius;
                targetErrors.Add(error);
                targetErrorRadii.Add(sample.TargetErrorRadii.Value);
                if (sample.OnTarget == true) onTarget++;
                if (i > 0 && sample.TimingValid && frames[i - 1].FocusId == f.FocusId)
                {
                    float before = Finite(frames[i - 1].FocusErr) ?? float.NaN;
                    if (float.IsFinite(before))
                        sample.TargetErrorRateDegPerSecond = (before - error) / sample.DeltaSeconds;
                }
            }
            report.Frames.Add(sample);
        }

        report.Summary.FrameCount = frames.Count;
        report.Summary.ValidTimingFrames = validTiming;
        report.Summary.ShotCount = run.Shots.Count;
        report.Summary.EventCount = run.Events.Count;
        report.Summary.TargetFrameCount = targetFrames;
        report.Summary.OnTargetFrames = onTarget;
        report.Summary.OnTargetPercent = targetFrames > 0 ? 100f * onTarget / targetFrames : null;
        report.Summary.ObservedMousePathCounts = (float)totalPath;
        report.Summary.ObservedNetDxCounts = (float)px;
        report.Summary.ObservedNetDyCounts = (float)py;
        report.Summary.ObservedXDirectionReversals = reversalX;
        report.Summary.ObservedYDirectionReversals = reversalY;
        report.Summary.MeanObservedInputSpeedCountsPerSecond = Mean(inputSpeeds);
        report.Summary.P95ObservedInputSpeedCountsPerSecond = Percentile(inputSpeeds, 0.95);
        report.Summary.MeanCameraAngularSpeedDegPerSecond = Mean(angularSpeeds);
        report.Summary.P95CameraAngularSpeedDegPerSecond = Percentile(angularSpeeds, 0.95);
        report.Summary.MeanCameraAngularAccelerationDegPerSecond2 = Mean(angularAccelerations);
        report.Summary.P95CameraAngularAccelerationDegPerSecond2 = Percentile(angularAccelerations, 0.95);
        report.Summary.MeanCameraAngularJerkDegPerSecond3 = Mean(angularJerks);
        report.Summary.P95CameraAngularJerkDegPerSecond3 = Percentile(angularJerks, 0.95);
        report.Summary.MeanTargetErrorDeg = Mean(targetErrors);
        report.Summary.P95TargetErrorDeg = Percentile(targetErrors, 0.95);
        report.Summary.MeanTargetErrorRadii = Mean(targetErrorRadii);
        report.Summary.EngagementCount = report.Trials.Count;
        report.Summary.StaticTargetFlicks = report.Trials.Count(t => t.Static && t.HasPrimary);
        report.Summary.StaticTargetOvershoots = report.Trials.Count(t => t.Static && t.HasPrimary && t.Overshoot);
        report.Summary.StaticTargetUndershoots = report.Trials.Count(t => t.Static && t.HasPrimary && t.Undershoot);
    }

    static void LoadRawAccelTelemetry(string? path, RunMetricsReport report, bool includeExperimentPayload = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            // Generic high-rate arrays are read only when a Replay is opened. They are deliberately not
            // copied into the persistent .metrics.json file; the .ratt.json remains the canonical source.
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (TryProperty(root, "SessionId", out var sidecarSession)
                && sidecarSession.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(sidecarSession.GetString())
                && !string.Equals(sidecarSession.GetString(), report.SessionId, StringComparison.Ordinal))
            {
                Log.Error("[run-metrics] Raw Accel detail file SessionId does not match the Replay; ignoring sidecar.");
                return;
            }

            report.RawAccelRunTelemetry ??= JsonSerializer.Deserialize<RawAccelRunTelemetryInfo>(
                root.GetRawText(), Json);
            report.RawAccelRunCurve = ReadArray<RawAccelCurvePoint>(root, "TheoreticalCurve");
            report.RawAccelAppliedMovement = ReadArray<RawAccelAppliedSample>(root, "AppliedMovement");
            report.RawAccelEvents = ReadArray<RawAccelEvent>(root, "Events");
            if (!includeExperimentPayload) return;

            report.RawAccelSensFinderProfile = ReadObject<RawAccelProfileSnapshot>(root, "Profile");
            report.RawAccelSensFinderCurve = report.RawAccelRunCurve;
            report.RawAccelBlocks = ReadArray<RawAccelBlockResult>(root, "Blocks");
            report.RawAccelTrials = ReadArray<RawAccelTrialResult>(root, "Trials");
            report.RawAccelStages = ReadArray<RawAccelStageResult>(root, "Stages");
            report.RawAccelSearchResult = ReadObject<RawAccelSensFinderResult>(root, "SearchResult");
            report.RawAccelComparison = ReadObject<RawAccelComparisonResult>(root, "Comparison");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Error($"[run-metrics] Raw Accel detail file could not be read: {ex.Message}");
        }
    }

    static T? ReadObject<T>(JsonElement root, string name) where T : class
    {
        if (!TryProperty(root, name, out var value) || value.ValueKind != JsonValueKind.Object) return null;
        return JsonSerializer.Deserialize<T>(value.GetRawText(), Json);
    }

    static List<T> ReadArray<T>(JsonElement root, string name)
    {
        if (!TryProperty(root, name, out var value) || value.ValueKind != JsonValueKind.Array) return new();
        return JsonSerializer.Deserialize<List<T>>(value.GetRawText(), Json) ?? new();
    }

    static bool TryProperty(JsonElement root, string name, out JsonElement value)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    static List<RawAccelCurveReference> BuildRawAccelCurve(RawAccelSettingsService.Profile profile)
    {
        var result = new List<RawAccelCurveReference>(194);
        for (int axisIndex = 0; axisIndex < 2; axisIndex++)
        {
            bool vertical = axisIndex == 1;
            var axis = vertical && profile.CombinedInput != true ? profile.Vertical : profile.Horizontal;
            string mode = (axis.Mode ?? "").Trim().ToLowerInvariant();
            if (mode is not ("jump" or "synchronous" or "noaccel")) continue;
            double reference = mode == "synchronous" ? axis.SyncSpeed ?? 0
                : mode == "jump" ? axis.JumpInput ?? 0 : 1;
            if (reference <= 0) reference = 1;
            double range = vertical ? profile.RangeY ?? 1 : profile.RangeX ?? 1;
            double domain = Math.Max(1e-9, vertical ? profile.DomainY ?? 1 : profile.DomainX ?? 1);
            for (int i = 0; i <= 96; i++)
            {
                double ratio = 0.125 * Math.Pow(2, i / 8.0);
                // Sync Speed / Jump Input are compared after Domain weighting; convert the reference ratio back
                // to the normalized pre-Domain input before calling the shared evaluator.
                double inputSpeed = reference * ratio / domain;
                var evaluated = RawAccelCurveMath.EvaluateAxis(profile, vertical, inputSpeed, range);
                if (!evaluated.Supported) continue;
                double cappedInputSpeed = profile.InputSpeedCap is > 0
                    ? Math.Min(inputSpeed, profile.InputSpeedCap.Value) : inputSpeed;
                result.Add(new RawAccelCurveReference
                {
                    Axis = vertical ? "Y" : "X",
                    Mode = mode,
                    SpeedReference = mode == "synchronous" ? "Sync Speed" : mode == "jump" ? "Jump Input" : "No Accel",
                    SpeedRatio = ratio,
                    InputSpeedAfterDomain = cappedInputSpeed * domain,
                    CurveMultiplier = evaluated.CurveMultiplier,
                    RangeAdjustedMultiplier = evaluated.RangeAdjustedMultiplier,
                    OutputDpiRatio = (profile.OutputDpi ?? 1000) / 1000.0 * (vertical ? profile.YxOutputDpiRatio ?? 1 : 1),
                });
            }
        }
        return result;
    }

    static float? Finite(float value) => float.IsFinite(value) ? value : null;

    static float? Mean(List<float> values)
    {
        var finite = values.Where(float.IsFinite).ToList();
        return finite.Count == 0 ? null : finite.Average();
    }

    static float? Percentile(List<float> values, double q)
    {
        if (values.Count == 0) return null;
        var sorted = values.OrderBy(x => x).ToArray();
        double position = Math.Clamp(q, 0, 1) * (sorted.Length - 1);
        int lower = (int)Math.Floor(position), upper = (int)Math.Ceiling(position);
        return (float)(sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower));
    }

    static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
    static double WrapDegrees(double v)
    {
        v %= 360.0;
        if (v > 180) v -= 360;
        else if (v < -180) v += 360;
        return v;
    }

    public static string? Save(RunMetricsReport report, string replayFile)
    {
        string? path = null;
        try
        {
            path = FileFor(replayFile);
            string temp = path + ".tmp";
            report.ReplayFile = Path.GetFullPath(replayFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(report, Json), new System.Text.UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Error($"[run-metrics] save failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Cheap existence check for background archive backfill; avoids deserializing full reports just to test for a sidecar.</summary>
    public static bool HasFile(string replayFile) =>
        !string.IsNullOrWhiteSpace(replayFile) && File.Exists(FileFor(replayFile));

    public static RunMetricsReport? Load(string replayFile)
    {
        string path = FileFor(replayFile);
        try
        {
            if (!File.Exists(path)) return null;
            var report = JsonSerializer.Deserialize<RunMetricsReport>(File.ReadAllText(path), Json);
            if (report is not { SchemaVersion: 1 }) return null;
            var header = RunTelemetry.ReadHeader(replayFile);
            if (header != null && !string.Equals(header.SessionId, report.SessionId, StringComparison.Ordinal))
                return null;
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Error($"[run-metrics] load failed: {ex.Message}");
            return null;
        }
    }

    public static RunMetricsReport? LoadOrBuild(RunTelemetry run)
    {
        if (!string.IsNullOrWhiteSpace(run.SourceFile))
        {
            var existing = Load(run.SourceFile);
            if (existing != null) return existing;
        }
        var report = Build(run);
        if (!string.IsNullOrWhiteSpace(run.SourceFile) && File.Exists(run.SourceFile))
            Save(report, run.SourceFile);
        return report;
    }

    /// <summary>
    /// Expands the linked .ratt.json high-rate trace for an open Replay. This mutates only the in-memory
    /// report used by Rewind; it never writes the samples back into .metrics.json.
    /// </summary>
    public static void LoadRawAccelReplayDetails(RunMetricsReport report, RunTelemetry? run = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (run != null)
        {
            report.RawAccelProfile ??= run.RawAccelProfile;
            report.RawAccelDevice ??= run.RawAccelDevice;
            report.RawAccelRunTelemetry ??= run.RawAccelRunTelemetry;
            if (string.IsNullOrWhiteSpace(report.RawAccelTelemetryFile))
                report.RawAccelTelemetryFile = run.RawAccelTelemetryFile;
            if (string.IsNullOrWhiteSpace(report.RawAccelProfileStatus))
                report.RawAccelProfileStatus = run.RawAccelProfileStatus;
        }

        if (string.IsNullOrWhiteSpace(report.RawAccelTelemetryFile)) return;
        bool dedicatedSensFinder =
            string.Equals(report.RawAccelRunTelemetry?.SessionKind, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase)
            || string.Equals(report.Mode, "rawaccel_sensfinder", StringComparison.OrdinalIgnoreCase);
        LoadRawAccelTelemetry(report.RawAccelTelemetryFile, report, includeExperimentPayload: dedicatedSensFinder);
    }

    public static RunMetricsOverview? LoadOverview(string replayFile)
    {
        string path = FileFor(replayFile);
        return LoadOverviewFile(path);
    }

    public static RunMetricsOverview? LoadOverviewFile(string metricsFile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(metricsFile) || !File.Exists(metricsFile)) return null;
            var report = JsonSerializer.Deserialize<RunMetricsOverview>(File.ReadAllText(metricsFile), Json);
            return report is { SchemaVersion: 1 } ? report : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Error($"[run-metrics] summary load failed: {ex.Message}");
            return null;
        }
    }

    public static IReadOnlyList<RunMetricsOverview> LoadRecentOverview(int maximum = 12)
    {
        var reports = new Dictionary<string, RunMetricsOverview>(StringComparer.Ordinal);
        foreach (string dir in new[] { RunTelemetry.Dir, RunTelemetry.ReplaysDir, Paths.DataSubDir("telemetry/sensfinder-replays") })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.metrics.json", SearchOption.TopDirectoryOnly))
                {
                    var summary = LoadOverviewFile(file);
                    if (summary is { SchemaVersion: 1 } && !string.IsNullOrWhiteSpace(summary.SessionId))
                        reports[summary.SessionId] = summary;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[run-metrics] could not list summary folder {dir}: {ex.Message}");
            }
        }
        return reports.Values.OrderByDescending(x => x.When).Take(Math.Clamp(maximum, 1, 200)).ToList();
    }

    public static IReadOnlyList<RunMetricsReport> LoadRecent(int maximum = 20)
    {
        var reports = new Dictionary<string, RunMetricsReport>(StringComparer.Ordinal);
        foreach (string dir in new[] { RunTelemetry.Dir, RunTelemetry.ReplaysDir, Paths.DataSubDir("telemetry/sensfinder-replays") })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.metrics.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var report = JsonSerializer.Deserialize<RunMetricsReport>(File.ReadAllText(file), Json);
                        if (report is { SchemaVersion: 1 } && !string.IsNullOrWhiteSpace(report.SessionId))
                            reports[report.SessionId] = report;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        Log.Error($"[run-metrics] ignored unreadable file {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[run-metrics] could not list {dir}: {ex.Message}");
            }
        }
        return reports.Values.OrderByDescending(x => x.When).Take(Math.Clamp(maximum, 1, 200)).ToList();
    }
}

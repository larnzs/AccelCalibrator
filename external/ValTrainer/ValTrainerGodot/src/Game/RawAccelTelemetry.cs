using System.Text.Json;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.Game;

/// <summary>
/// Per-run Raw Accel telemetry sidecar for all live ValTrainer modes. Theoretical curve X values are dimensionless
/// multiples of each axis's configured reference speed. Hardware HID movement is absent until a verified capture
/// bridge is connected. AppliedMovement is what ValTrainer received from Godot; with Raw Accel active it may already
/// have been transformed by the driver.
/// </summary>
public sealed class RawAccelSessionTelemetry
{
    public int SchemaVersion { get; init; } = 3;
    public string SessionId { get; set; } = "";
    public string Mode { get; init; } = "rawaccel_sensfinder";
    public string ModeName { get; set; } = "";
    public string ModeCategory { get; set; } = "";
    public string SessionKind { get; set; } = "drill";
    public string RunStatus { get; set; } = "running";
    public string? ExitReason { get; set; }
    public bool FreePlay { get; set; }
    public bool IsPractice { get; set; }
    public bool IsRealRun { get; set; }
    public int Tier { get; init; }
    public string Weapon { get; init; } = "";
    public string Map { get; init; } = "";
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedUtc { get; set; }
    public float DurationSeconds { get; set; }
    public string ProfileName { get; init; } = "";
    public string AccelMode { get; init; } = "unknown";
    public string InputMode { get; init; } = "";
    public float StartingBaseSens { get; init; }
    /// <summary>
    /// Mouse sensor DPI declared in ValTrainer Game Settings. This is the player's actual device-DPI value used by
    /// the Finder; ValTrainer does not independently probe the sensor hardware.
    /// </summary>
    public int Dpi { get; init; }
    public string DpiSource { get; init; } = "ValTrainer Game Settings · user-declared mouse sensor DPI";
    public double? RawAccelDefaultDeviceDpi { get; init; }
    public double? RawAccelMatchedDeviceDpi { get; init; }
    public string DpiNormalizationState { get; init; } = "unknown";
    public string SyncSpeedUnit { get; init; } = "unknown";
    public double OutputDpiFactor { get; init; } = 1.0;
    /// <summary>Polling rate entered in ValTrainer settings; not read from the mouse.</summary>
    public int PollingHzConfigured { get; init; }
    public float MousepadWidthCm { get; set; }
    public float MousepadHeightCm { get; set; }
    public string Playstyle { get; set; } = "Hybrid";
    /// <summary>Godot ScreenRelative values may already have been transformed by Raw Accel; not raw HID counts.</summary>
    public string AppliedInputSource { get; init; } =
        "GameSession InputEventMouseMotion.ScreenRelative; may be driver-transformed; not raw HID counts.";
    public bool ActiveDriverProfileVerified { get; init; }
    public bool ProfileManuallyConfirmed { get; set; }
    public string ProfileSelectionStatus { get; set; } =
        "Manual profile confirmation has not been recorded; active kernel-driver profile is not programmatically verified.";
    public bool HardwareMovementAvailable { get; init; }
    public string HardwareMovementStatus { get; init; } =
        "Not captured: the USB/HID hardware capture bridge is not connected in this build.";
    public RawAccelSettingsService.Profile? SettingsProfile { get; init; }
    public RawAccelSettingsService.Device? Device { get; init; }
    public string RawAccelProfileStatus { get; set; } =
        "Read-only settings.json profile snapshot; active kernel-driver assignment is not programmatically verified.";
    public RawAccelProfileSnapshot Profile { get; init; } = new();
    public List<RawAccelCurvePoint> TheoreticalCurve { get; } = new();
    public List<RawAccelAppliedSample> AppliedMovement { get; } = new();
    public int AppliedMovementSampleCount => AppliedMovement.Count;
    public int DroppedAppliedMovementSamples { get; private set; }
    public List<RawAccelEvent> Events { get; } = new();
    public int EventCount => Events.Count;
    public int TheoreticalCurvePointCount => TheoreticalCurve.Count;
    public List<RawAccelBlockResult> Blocks { get; } = new();
    public List<RawAccelTrialResult> Trials { get; } = new();
    public List<RawAccelStageResult> Stages { get; } = new();
    /// <summary>Separate Synchronous parameter-tuning experiments; each block retains its expected and observed profile snapshot.</summary>
    public List<RawAccelSyncTuningStageResult> SyncTuningStages { get; } = new();
    public RawAccelSensFinderResult? SearchResult { get; set; }
    public RawAccelComparisonResult? Comparison { get; set; }
    public RawAccelOriginalInputSummary? OriginalInput { get; set; }
    public string? SavedFile { get; private set; }

    /// <summary>Compact metadata for the corresponding .vtt / .metrics.json header.</summary>
    public RawAccelRunTelemetryInfo ToInfo() => new()
    {
        SchemaVersion = SchemaVersion,
        SessionId = SessionId,
        Mode = Mode,
        ModeName = ModeName,
        ModeCategory = ModeCategory,
        SessionKind = SessionKind,
        RunStatus = RunStatus,
        ExitReason = ExitReason,
        FreePlay = FreePlay,
        IsPractice = IsPractice,
        IsRealRun = IsRealRun,
        Tier = Tier,
        Weapon = Weapon,
        Map = Map,
        StartedUtc = StartedUtc,
        EndedUtc = EndedUtc,
        DurationSeconds = DurationSeconds,
        ProfileName = ProfileName,
        AccelMode = AccelMode,
        InputMode = InputMode,
        StartingBaseSens = StartingBaseSens,
        Dpi = Dpi,
        DpiSource = DpiSource,
        RawAccelDefaultDeviceDpi = RawAccelDefaultDeviceDpi,
        RawAccelMatchedDeviceDpi = RawAccelMatchedDeviceDpi,
        DpiNormalizationState = DpiNormalizationState,
        SyncSpeedUnit = SyncSpeedUnit,
        OutputDpiFactor = OutputDpiFactor,
        PollingHzConfigured = PollingHzConfigured,
        MousepadWidthCm = MousepadWidthCm,
        MousepadHeightCm = MousepadHeightCm,
        Playstyle = Playstyle,
        AppliedInputSource = AppliedInputSource,
        ActiveDriverProfileVerified = ActiveDriverProfileVerified,
        ProfileManuallyConfirmed = ProfileManuallyConfirmed,
        ProfileSelectionStatus = ProfileSelectionStatus,
        HardwareMovementAvailable = HardwareMovementAvailable,
        HardwareMovementStatus = HardwareMovementStatus,
        RawAccelProfileStatus = RawAccelProfileStatus,
        Profile = Profile,
        OriginalInput = OriginalInput,
        AppliedMovementSampleCount = AppliedMovement.Count,
        EventCount = Events.Count,
        TheoreticalCurvePointCount = TheoreticalCurve.Count,
        DroppedAppliedMovementSamples = DroppedAppliedMovementSamples,
        SyncTuningStageCount = SyncTuningStages.Count,
    };

    public string? Save()
    {
        string? temporaryFile = null;
        try
        {
            string dir = Paths.DataSubDir("rawaccel/telemetry");
            string stamp = StartedUtc.UtcDateTime.ToString("yyyyMMdd_HHmmss_fff",
                System.Globalization.CultureInfo.InvariantCulture);
            string safeMode = string.Concat(Mode.Select(c =>
                char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
            string file = !string.IsNullOrWhiteSpace(SavedFile)
                ? SavedFile
                : Path.Combine(dir, $"{stamp}_{safeMode}_{Guid.NewGuid():N}.ratt.json");
            temporaryFile = file + ".tmp";
            var options = new JsonSerializerOptions { WriteIndented = true };
            using (var stream = new FileStream(temporaryFile, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, options: FileOptions.SequentialScan))
                JsonSerializer.Serialize(stream, this, options);
            File.Move(temporaryFile, file, overwrite: true);
            SavedFile = file;
            return file;
        }
        catch (Exception ex)
        {
            try { if (temporaryFile != null && File.Exists(temporaryFile)) File.Delete(temporaryFile); } catch { }
            Log.Error($"[rawaccel] telemetry save failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Creates a per-run capture from the read-only settings.json model. This overload covers every ValTrainer mode;
    /// the Synchronous-only overload below remains for the dedicated Raw Accel Sens Finder experiment.
    /// </summary>
    public static RawAccelSessionTelemetry Create(
        RawAccelSettingsService.Profile? profile, float baseSens, int dpi, int pollingHz,
        string mode, string sessionId, RawAccelSettingsService.Device? device,
        string? profileSelectionStatus, string modeName, string modeCategory,
        int tier, string weapon, string map, bool freePlay,
        float mousepadWidthCm = 0, float mousepadHeightCm = 0, string playstyle = "Hybrid",
        double? defaultDeviceDpi = null, bool defaultDeviceDpiApplies = false)
    {
        var yAxis = profile == null ? null : profile.CombinedInput == true ? profile.Horizontal : profile.Vertical;
        double? resolvedDeviceDpi = device != null
            ? device.Dpi
            : defaultDeviceDpiApplies ? defaultDeviceDpi : null;
        string modeX = (profile?.Horizontal.Mode ?? "").Trim().ToLowerInvariant();
        string modeY = (yAxis?.Mode ?? "").Trim().ToLowerInvariant();
        string accelMode = profile == null ? "unavailable"
            : modeX == modeY ? modeX : $"{modeX}/{modeY}";
        var t = new RawAccelSessionTelemetry
        {
            SessionId = sessionId,
            Mode = string.IsNullOrWhiteSpace(mode) ? "unknown" : mode,
            ModeName = modeName ?? "",
            ModeCategory = modeCategory ?? "",
            SessionKind = freePlay ? "practice" : mode == "sensfinder" ? "sensfinder" : "drill",
            FreePlay = freePlay,
            IsPractice = freePlay,
            Tier = Math.Clamp(tier, 0, 4),
            Weapon = weapon ?? "",
            Map = map ?? "",
            ProfileName = profile?.Name ?? "",
            AccelMode = accelMode,
            InputMode = profile == null ? "unknown" : profile.CombinedInput == true ? "Combined" : "By Component",
            StartingBaseSens = baseSens,
            Dpi = dpi,
            RawAccelDefaultDeviceDpi = defaultDeviceDpi,
            RawAccelMatchedDeviceDpi = device?.Dpi,
            DpiNormalizationState = profile == null || !resolvedDeviceDpi.HasValue ? "unknown"
                : resolvedDeviceDpi.Value > 0 ? "enabled" : "disabled",
            SyncSpeedUnit = profile == null || !resolvedDeviceDpi.HasValue ? "unknown"
                : resolvedDeviceDpi.Value > 0 ? "normalized inches/second" : "counts/millisecond",
            OutputDpiFactor = profile?.OutputDpi is { } outDpi ? outDpi / 1000.0 : 1.0,
            PollingHzConfigured = Math.Max(0, pollingHz),
            MousepadWidthCm = Math.Max(0, mousepadWidthCm),
            MousepadHeightCm = Math.Max(0, mousepadHeightCm),
            Playstyle = string.IsNullOrWhiteSpace(playstyle) ? "Hybrid" : playstyle,
            SettingsProfile = profile,
            Device = device,
            RawAccelProfileStatus = string.IsNullOrWhiteSpace(profileSelectionStatus)
                ? "No Raw Accel settings profile was available for this run."
                : profileSelectionStatus,
            ProfileSelectionStatus = profile == null
                ? "No Raw Accel settings profile was available; active kernel-driver state is not verified."
                : "A read-only settings.json profile was selected for analysis; manual driver confirmation is not recorded.",
            Profile = profile == null ? new RawAccelProfileSnapshot() : RawAccelProfileSnapshot.From(profile),
        };

        // Each axis is plotted against its configured reference speed: Sync Speed, Jump Input,
        // or a unity reference for No Accel. These are theoretical values, never physical samples.
        if (profile != null && yAxis != null)
        {
            var (referenceX, labelX) = ReferenceSpeed(profile.Horizontal);
            var (referenceY, labelY) = ReferenceSpeed(yAxis);
            double domainX = Math.Max(1e-9, profile.DomainX ?? 1);
            double domainY = Math.Max(1e-9, profile.DomainY ?? 1);
            for (int i = 0; i <= 96; i++)
            {
                double ratio = 0.125 * Math.Pow(2, i / 8.0);
                // ReferenceSpeed is already in the post-Domain curve domain. The theoretical curve evaluator
                // consumes that value directly; divide-by-Domain here would shift the curve a second time.
                double xSpeed = referenceX * ratio;
                double ySpeed = referenceY * ratio;
                if (profile.InputSpeedCap is > 0)
                {
                    xSpeed = Math.Min(xSpeed, profile.InputSpeedCap.Value * domainX);
                    ySpeed = Math.Min(ySpeed, profile.InputSpeedCap.Value * domainY);
                }
                var x = RawAccelCurveMath.EvaluateAxis(profile, vertical: false,
                    xSpeed, profile.RangeX ?? 1);
                var y = RawAccelCurveMath.EvaluateAxis(profile, vertical: true,
                    ySpeed, profile.RangeY ?? 1);
                t.TheoreticalCurve.Add(new RawAccelCurvePoint
                {
                    InputSpeedSyncRatio = ratio,
                    HorizontalMultiplier = x.Supported ? x.RangeAdjustedMultiplier : 1,
                    VerticalMultiplier = y.Supported ? y.RangeAdjustedMultiplier : 1,
                    HorizontalSupported = x.Supported,
                    VerticalSupported = y.Supported,
                    HorizontalSpeedReference = labelX,
                    VerticalSpeedReference = labelY,
                });
            }
        }
        return t;
    }

    static (double Speed, string Label) ReferenceSpeed(RawAccelSettingsService.Axis axis)
    {
        string mode = (axis.Mode ?? "").Trim().ToLowerInvariant();
        return mode switch
        {
            "synchronous" => (Math.Max(1e-9, axis.SyncSpeed ?? 1), "Sync Speed"),
            "jump" => (Math.Max(1e-9, axis.JumpInput ?? 1), "Jump Input"),
            "noaccel" => (1, "No Accel reference"),
            _ => (1, "Unsupported mode reference"),
        };
    }

    /// <summary>Append one game-observed frame. Dx/Dy are not raw HID counts or driver-output measurements.</summary>
    public void AddObservedFrame(
        float t, string task, string gameState, float simulationDeltaSeconds, float realFrameDeltaSeconds,
        float baseSens, int targetId, bool clicked, float dx, float dy, float playerMovementSpeed,
        float viewYaw, float viewPitch, float focusYaw, float focusPitch, float focusRadiusDeg,
        float targetErrorDeg)
    {
        const int maximumSamples = 1_000_000;
        if (AppliedMovement.Count >= maximumSamples)
        {
            DroppedAppliedMovementSamples++;
            return;
        }
        float realDelta = Math.Max(0.0001f, realFrameDeltaSeconds);
        float magnitude = MathF.Sqrt(dx * dx + dy * dy);
        AppliedMovement.Add(new RawAccelAppliedSample
        {
            T = t,
            Task = task ?? "",
            GameState = gameState ?? "",
            BaseSens = baseSens,
            TargetId = targetId,
            Clicked = clicked,
            AppliedDx = dx,
            AppliedDy = dy,
            SimulationDeltaSeconds = Math.Max(0, simulationDeltaSeconds),
            RealFrameDeltaSeconds = realDelta,
            AppliedDeltaMagnitude = magnitude,
            AppliedDeltaMagnitudePerSecond = magnitude / realDelta,
            ObservedFrameRateHz = 1f / realDelta,
            PlayerMovementSpeed = playerMovementSpeed,
            ViewYaw = viewYaw,
            ViewPitch = viewPitch,
            FocusYaw = focusYaw,
            FocusPitch = focusPitch,
            FocusRadiusDeg = focusRadiusDeg,
            TargetErrorDeg = targetErrorDeg,
            OnTarget = targetId != 0 && focusRadiusDeg > 0 && targetErrorDeg <= focusRadiusDeg,
        });
    }

    /// <summary>Record a game event without reinterpreting its A/B payload.</summary>
    public void AddEvent(float t, string kind, float a = 0, float b = 0)
    {
        if (Events.Count >= 500_000) return;
        Events.Add(new RawAccelEvent { T = t, Kind = kind ?? "", A = a, B = b });
    }

    public static RawAccelSessionTelemetry Create(RawAccelSyncProfile profile, float baseSens, int dpi, int pollingHz)
    {
        var t = new RawAccelSessionTelemetry
        {
            ProfileName = profile.Name,
            InputMode = profile.Combined ? "Combined" : "By Component",
            StartingBaseSens = baseSens,
            Dpi = dpi,
            PollingHzConfigured = Math.Max(0, pollingHz),
            Profile = RawAccelProfileSnapshot.From(profile),
        };

        // These are theoretical curve samples from the imported settings, not measured device movement.
        for (int i = 0; i <= 96; i++)
        {
            double syncRatio = 0.125 * Math.Pow(2, i / 8.0);
            double horizontal = profile.EvaluateAxisMultiplierAtSyncRatio(syncRatio, vertical: false);
            double vertical = profile.EvaluateAxisMultiplierAtSyncRatio(syncRatio, vertical: true);
            bool horizontalSupported = double.IsFinite(horizontal);
            bool verticalSupported = double.IsFinite(vertical);
            t.TheoreticalCurve.Add(new RawAccelCurvePoint
            {
                InputSpeedSyncRatio = syncRatio,
                HorizontalMultiplier = horizontalSupported ? horizontal : 1,
                VerticalMultiplier = verticalSupported ? vertical : 1,
                HorizontalSupported = horizontalSupported,
                VerticalSupported = verticalSupported,
                HorizontalSpeedReference = profile.X.ReferenceLabel,
                VerticalSpeedReference = (profile.Combined ? profile.X : profile.Y).ReferenceLabel,
            });
        }
        return t;
    }
}

/// <summary>
/// Compact header projection embedded into each Replay metrics report. High-rate movement remains in the
/// .ratt.json sidecar and is loaded separately, so Coach / Issues can inspect session identity and capture quality
/// without copying the entire trace into their lightweight overview.
/// </summary>
public sealed class RawAccelRunTelemetryInfo
{
    public int SchemaVersion { get; set; }
    public string SessionId { get; set; } = "";
    public string Mode { get; set; } = "";
    public string ModeName { get; set; } = "";
    public string ModeCategory { get; set; } = "";
    public string SessionKind { get; set; } = "";
    public string RunStatus { get; set; } = "";
    public string? ExitReason { get; set; }
    public bool FreePlay { get; set; }
    public bool IsPractice { get; set; }
    public bool IsRealRun { get; set; }
    public int Tier { get; set; }
    public string Weapon { get; set; } = "";
    public string Map { get; set; } = "";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public float DurationSeconds { get; set; }
    public string ProfileName { get; set; } = "";
    public string AccelMode { get; set; } = "";
    public string InputMode { get; set; } = "";
    public float StartingBaseSens { get; set; }
    public int Dpi { get; set; }
    public string DpiSource { get; set; } = "";
    public double? RawAccelDefaultDeviceDpi { get; set; }
    public double? RawAccelMatchedDeviceDpi { get; set; }
    public string DpiNormalizationState { get; set; } = "unknown";
    public string SyncSpeedUnit { get; set; } = "unknown";
    public double OutputDpiFactor { get; set; } = 1.0;
    public int PollingHzConfigured { get; set; }
    public float MousepadWidthCm { get; set; }
    public float MousepadHeightCm { get; set; }
    public string Playstyle { get; set; } = "Hybrid";
    public string AppliedInputSource { get; set; } = "";
    public bool ActiveDriverProfileVerified { get; set; }
    public bool ProfileManuallyConfirmed { get; set; }
    public string ProfileSelectionStatus { get; set; } = "";
    public bool HardwareMovementAvailable { get; set; }
    public string HardwareMovementStatus { get; set; } = "";
    public string RawAccelProfileStatus { get; set; } = "";
    public RawAccelProfileSnapshot? Profile { get; set; }
    public RawAccelOriginalInputSummary? OriginalInput { get; set; }
    public int AppliedMovementSampleCount { get; set; }
    public int EventCount { get; set; }
    public int TheoreticalCurvePointCount { get; set; }
    public int DroppedAppliedMovementSamples { get; set; }
    public int SyncTuningStageCount { get; set; }
}

public sealed class RawAccelProfileSnapshot
{
    public string Name { get; init; } = "";
    public string InputMode { get; init; } = "";
    public double JumpInputX { get; init; }
    public double JumpOutputX { get; init; }
    public double? AccelerationX { get; init; }
    public double? DecayRateX { get; init; }
    public double? ExponentClassicX { get; init; }
    public double? ScaleX { get; init; }
    public double? ExponentPowerX { get; init; }
    public double? LimitX { get; init; }
    public string? CapModeX { get; init; }
    public double? InputOffsetX { get; init; }
    public double? OutputOffsetX { get; init; }
    public double JumpInputY { get; init; }
    public double JumpOutputY { get; init; }
    public double? AccelerationY { get; init; }
    public double? DecayRateY { get; init; }
    public double? ExponentClassicY { get; init; }
    public double? ScaleY { get; init; }
    public double? ExponentPowerY { get; init; }
    public double? LimitY { get; init; }
    public string? CapModeY { get; init; }
    public double? InputOffsetY { get; init; }
    public double? OutputOffsetY { get; init; }
    public double MotivityX { get; init; }
    public double GammaX { get; init; }
    public double SyncSpeedX { get; init; }
    public double SmoothX { get; init; }
    public bool GainX { get; init; }
    public string ModeX { get; init; } = "";
    public double MotivityY { get; init; }
    public double GammaY { get; init; }
    public double SyncSpeedY { get; init; }
    public double SmoothY { get; init; }
    public bool GainY { get; init; }
    public string ModeY { get; init; } = "";
    public double DomainX { get; init; }
    public double DomainY { get; init; }
    public double RangeX { get; init; }
    public double RangeY { get; init; }
    public double LpNorm { get; init; }
    public double OutputDpi { get; init; }
    public double YxOutputDpiRatio { get; init; }
    public double LrOutputDpiRatio { get; init; }
    public double UdOutputDpiRatio { get; init; }
    public double InputSpeedCap { get; init; }
    public double RotationDegrees { get; init; }
    public double AngleSnappingDegrees { get; init; }
    public string InputSpeedFloorAssumption { get; init; } =
        "Raw Accel's official JSON omits its hidden minimum speed floor; this analysis assumes the default floor of zero.";
    public double InputSmoothHalfLife { get; init; }
    public double ScaleSmoothHalfLife { get; init; }
    public double OutputSmoothHalfLife { get; init; }

    public static RawAccelProfileSnapshot From(RawAccelSyncProfile p) => new()
    {
        Name = p.Name,
        InputMode = p.Combined ? "Combined" : "By Component",
        JumpInputX = p.X.JumpInput,
        JumpOutputX = p.X.JumpOutput,
        AccelerationX = p.X.Acceleration,
        DecayRateX = p.X.DecayRate,
        ExponentClassicX = p.X.ExponentClassic,
        ScaleX = p.X.Scale,
        ExponentPowerX = p.X.ExponentPower,
        LimitX = p.X.Limit,
        CapModeX = p.X.CapMode,
        InputOffsetX = p.X.InputOffset,
        OutputOffsetX = p.X.OutputOffset,
        JumpInputY = p.Y.JumpInput,
        JumpOutputY = p.Y.JumpOutput,
        AccelerationY = p.Y.Acceleration,
        DecayRateY = p.Y.DecayRate,
        ExponentClassicY = p.Y.ExponentClassic,
        ScaleY = p.Y.Scale,
        ExponentPowerY = p.Y.ExponentPower,
        LimitY = p.Y.Limit,
        CapModeY = p.Y.CapMode,
        InputOffsetY = p.Y.InputOffset,
        OutputOffsetY = p.Y.OutputOffset,
        MotivityX = p.X.Motivity,
        GammaX = p.X.Gamma,
        SyncSpeedX = p.X.SyncSpeed,
        SmoothX = p.X.Smooth,
        GainX = p.X.Gain,
        ModeX = p.X.Mode,
        MotivityY = p.Y.Motivity,
        GammaY = p.Y.Gamma,
        SyncSpeedY = p.Y.SyncSpeed,
        SmoothY = p.Y.Smooth,
        GainY = p.Y.Gain,
        ModeY = p.Y.Mode,
        DomainX = p.DomainX,
        DomainY = p.DomainY,
        RangeX = p.RangeX,
        RangeY = p.RangeY,
        LpNorm = p.LpNorm,
        OutputDpi = p.OutputDpi,
        YxOutputDpiRatio = p.YxOutputDpiRatio,
        LrOutputDpiRatio = p.LrOutputDpiRatio,
        UdOutputDpiRatio = p.UdOutputDpiRatio,
        InputSpeedCap = p.InputSpeedCap,
        InputSmoothHalfLife = p.InputSmoothHalfLife,
        ScaleSmoothHalfLife = p.ScaleSmoothHalfLife,
        OutputSmoothHalfLife = p.OutputSmoothHalfLife,
        RotationDegrees = p.RotationDegrees,
        AngleSnappingDegrees = p.SnapDegrees,
    };

    public static RawAccelProfileSnapshot From(RawAccelSettingsService.Profile p)
    {
        var x = p.Horizontal;
        var y = p.CombinedInput == true ? p.Horizontal : p.Vertical;
        return new RawAccelProfileSnapshot
        {
            Name = p.Name,
            InputMode = p.CombinedInput == true ? "Combined" : "By Component",
            JumpInputX = x.JumpInput ?? 1,
            JumpOutputX = x.JumpOutput ?? 1,
            AccelerationX = x.Acceleration,
            DecayRateX = x.DecayRate,
            ExponentClassicX = x.ExponentClassic,
            ScaleX = x.Scale,
            ExponentPowerX = x.ExponentPower,
            LimitX = x.Limit,
            CapModeX = x.CapMode,
            InputOffsetX = x.InputOffset,
            OutputOffsetX = x.OutputOffset,
            JumpInputY = y.JumpInput ?? 1,
            JumpOutputY = y.JumpOutput ?? 1,
            AccelerationY = y.Acceleration,
            DecayRateY = y.DecayRate,
            ExponentClassicY = y.ExponentClassic,
            ScaleY = y.Scale,
            ExponentPowerY = y.ExponentPower,
            LimitY = y.Limit,
            CapModeY = y.CapMode,
            InputOffsetY = y.InputOffset,
            OutputOffsetY = y.OutputOffset,
            MotivityX = x.Motivity ?? 0,
            GammaX = x.Gamma ?? 0,
            SyncSpeedX = x.SyncSpeed ?? 0,
            SmoothX = x.Smooth ?? 0,
            GainX = x.GainEnabled ?? false,
            ModeX = x.Mode ?? "",
            MotivityY = y.Motivity ?? 0,
            GammaY = y.Gamma ?? 0,
            SyncSpeedY = y.SyncSpeed ?? 0,
            SmoothY = y.Smooth ?? 0,
            GainY = y.GainEnabled ?? false,
            ModeY = y.Mode ?? "",
            DomainX = p.DomainX ?? 1,
            DomainY = p.DomainY ?? 1,
            RangeX = p.RangeX ?? 1,
            RangeY = p.RangeY ?? 1,
            LpNorm = p.LpNorm ?? 2,
            OutputDpi = p.OutputDpi ?? 1000,
            YxOutputDpiRatio = p.YxOutputDpiRatio ?? 1,
            LrOutputDpiRatio = p.LrOutputDpiRatio ?? 1,
            UdOutputDpiRatio = p.UdOutputDpiRatio ?? 1,
            InputSpeedCap = p.InputSpeedCap ?? 0,
            InputSmoothHalfLife = p.InputHalfLifeMs ?? 0,
            ScaleSmoothHalfLife = p.ScaleHalfLifeMs ?? 0,
            OutputSmoothHalfLife = p.OutputHalfLifeMs ?? 0,
            RotationDegrees = p.RotationDegrees ?? 0,
            AngleSnappingDegrees = p.AngleSnappingDegrees ?? 0,
        };
    }
}

public sealed class RawAccelCurvePoint
{
    /// <summary>
    /// Ratio to each axis's configured reference (Sync Speed, Jump Input, or the No Accel reference).
    /// The historical JSON property name is retained for compatibility; this is not an absolute device speed.
    /// </summary>
    public double InputSpeedSyncRatio { get; init; }
    public double HorizontalMultiplier { get; init; }
    public double VerticalMultiplier { get; init; }
    public bool HorizontalSupported { get; init; } = true;
    public bool VerticalSupported { get; init; } = true;
    public string HorizontalSpeedReference { get; init; } = "";
    public string VerticalSpeedReference { get; init; } = "";
}

/// <summary>Applied input + game aim state at one ValTrainer frame. Dx/Dy are not raw HID counts.</summary>
public sealed class RawAccelAppliedSample
{
    public float T { get; init; }
    public string Task { get; init; } = "";
    public int StageIndex { get; init; } = -1;
    public int BlockIndex { get; init; } = -1;
    public string GameState { get; init; } = "";
    public float BaseSens { get; init; }
    public int TargetId { get; init; }
    public bool Clicked { get; init; }
    public float AppliedDx { get; init; }
    public float AppliedDy { get; init; }
    /// <summary>GameSession's simulation delta (clamped to at most 50 ms).</summary>
    public float SimulationDeltaSeconds { get; init; }
    /// <summary>Wall-clock frame interval measured with Time.GetTicksUsec.</summary>
    public float RealFrameDeltaSeconds { get; init; }
    /// <summary>Magnitude of this frame's ScreenRelative delta; not raw HID counts.</summary>
    public float AppliedDeltaMagnitude { get; init; }
    /// <summary>Applied delta magnitude divided by wall-clock interval; not physical mouse speed.</summary>
    public float AppliedDeltaMagnitudePerSecond { get; init; }
    public float ObservedFrameRateHz { get; init; }
    /// <summary>In-game movement speed from IGame.Mover; zero in stationary drills.</summary>
    public float PlayerMovementSpeed { get; init; }
    public float ViewYaw { get; init; }
    public float ViewPitch { get; init; }
    public float FocusYaw { get; init; }
    public float FocusPitch { get; init; }
    public float FocusRadiusDeg { get; init; }
    public float TargetErrorDeg { get; init; }
    public bool OnTarget { get; init; }
}

public sealed class RawAccelBlockResult
{
    public int BlockIndex { get; init; }
    public int StageIndex { get; init; }
    public string BlindLabel { get; init; } = "";
    public float BaseSens { get; init; }
    public float TrackingOnPercent { get; init; }
    public float MeanErrorDeg { get; init; }
    public float MeanTargetRadiusDeg { get; init; }
    public float MeanFlickMovementTimeMs { get; init; }
    public int FlickSamples { get; init; }
    public int MicroSamples { get; init; }
    public float MicroSettleMs { get; init; }
    public int MicroOvershoots { get; init; }
    public int MicroExits { get; init; }
    public double Score { get; set; }
    public bool Mirrored { get; init; }
}

public sealed class RawAccelComparisonResult
{
    public float SensA { get; init; }
    public float SensB { get; init; }
    public float SuggestedBaseSens { get; init; }
    public int Winner { get; init; } = -1;
    public int Strength { get; init; }
    public double TStatistic { get; init; }
    public double Difference { get; init; }
    public double StandardError { get; init; }
    public double FlickT { get; init; }
    public double MicroT { get; init; }
    public double TrackT { get; init; }
    public bool HasMicro { get; init; }
    public string Confidence { get; init; } = "";
    public bool Aborted { get; init; }
    public float FlickMedianMsA { get; init; }
    public float FlickMedianMsB { get; init; }
    public float FlickHitPercentA { get; init; }
    public float FlickHitPercentB { get; init; }
    public float MicroSettleMsA { get; init; }
    public float MicroSettleMsB { get; init; }
    public float MicroHitPercentA { get; init; }
    public float MicroHitPercentB { get; init; }
    public float TrackingOnPercentA { get; init; }
    public float TrackingOnPercentB { get; init; }
}


public sealed class RawAccelTrialResult
{
    public string Task { get; init; } = "";
    public int? TargetId { get; init; }
    public int StageIndex { get; init; }
    public int BlockIndex { get; init; }
    public int Condition { get; init; }
    public float BaseSens { get; init; }
    public float TargetAmplitudeDeg { get; init; }
    public float TargetRadiusDeg { get; init; }
    public float MovementTimeSeconds { get; init; }
    public float? SettleMilliseconds { get; init; }
    public float ErrorInTargetRadii { get; init; }
    public bool Hit { get; init; }
    public bool Scored { get; init; }
    public int MissesBeforeHit { get; init; }
    public bool Overshot { get; init; }
    public bool? Undershot { get; init; }
    public int Exits { get; init; }
}

public sealed class RawAccelStageResult
{
    public int Step { get; init; }
    public bool Confirm { get; init; }
    public bool Compare { get; init; }
    public float Centre { get; init; }
    public float HalfWidth { get; init; }
    public float Sens0 { get; init; }
    public float Sens1 { get; init; }
    public int Winner { get; init; }
    public double Difference { get; init; }
    public double StandardError { get; init; }
    public double TStatistic { get; init; }
    public double FlickT { get; init; }
    public double MicroT { get; init; }
    public double TrackT { get; init; }
    public float Accuracy { get; init; }
    public int FlickN0 { get; init; }
    public int FlickN1 { get; init; }
    public int MicroN0 { get; init; }
    public int MicroN1 { get; init; }
    public int TrackN0 { get; init; }
    public int TrackN1 { get; init; }
}

public sealed class RawAccelSensFinderResult
{
    public float StartingBaseSens { get; init; }
    public float RecommendedBaseSens { get; init; }
    public float BestObservedBaseSens { get; init; }
    public float NearBestRangeMinBaseSens { get; init; }
    public float NearBestRangeMaxBaseSens { get; init; }
    public List<float> TestedBaseSens { get; init; } = new();
    public List<float> CompetitiveBaseSens { get; init; } = new();
    public float ChangePercent { get; init; }
    public string Confidence { get; init; } = "";
    public bool Aborted { get; init; }
    public string AbortReason { get; init; } = "";
    public bool Confirmed { get; init; }
    public float ConfirmationT { get; init; }
    public int SearchSteps { get; init; }
    public int DecisiveSteps { get; init; }
    public int DirectionFlips { get; init; }
    public bool AtSearchLimit { get; init; }
    public bool MicroEnabled { get; init; }
    public bool ShortProtocol { get; init; }
    public float? FlickBestBaseSens { get; init; }
    public float? MicroBestBaseSens { get; init; }
    public string AimingStyle { get; init; } = "Hybrid";
    public float MousepadWidthCm { get; init; }
    public float MousepadHeightCm { get; init; }
    public int BaseSensRangePadCm { get; init; }
    public float MinimumBaseSens { get; init; }
    public float MaximumBaseSens { get; init; }
    public float InitialMinimumBaseSens { get; init; }
    public float InitialMaximumBaseSens { get; init; }
}

/// <summary>Raw Accel-only events; normal GameSession .vtt event storage is intentionally bypassed.</summary>
public sealed class RawAccelEvent
{
    public float T { get; init; }
    public string Kind { get; init; } = "";
    public float A { get; init; }
    public float B { get; init; }
}

using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.Game;

/// <summary>
/// Raw Accel-only session telemetry. Theoretical curve X values are dimensionless multiples of Sync Speed.
/// Hardware HID movement is absent until the USB/HID capture bridge is connected and verified. AppliedMovement is
/// what ValTrainer received from Godot; with Raw Accel active it may already have been transformed by the driver.
/// </summary>
public sealed class RawAccelSessionTelemetry
{
    public int SchemaVersion { get; init; } = 3;
    public string Mode { get; init; } = "rawaccel_sensfinder";
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ProfileName { get; init; } = "";
    public string AccelMode { get; init; } = "synchronous";
    public string InputMode { get; init; } = "";
    public float StartingBaseSens { get; init; }
    /// <summary>DPI entered in ValTrainer settings; not hardware-probed.</summary>
    public int Dpi { get; init; }
    /// <summary>Polling rate entered in ValTrainer settings; not read from the mouse.</summary>
    public int PollingHzConfigured { get; init; }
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
    public RawAccelProfileSnapshot Profile { get; init; } = new();
    public List<RawAccelCurvePoint> TheoreticalCurve { get; } = new();
    public List<RawAccelAppliedSample> AppliedMovement { get; } = new();
    public List<RawAccelEvent> Events { get; } = new();
    public List<RawAccelBlockResult> Blocks { get; } = new();
    public List<RawAccelTrialResult> Trials { get; } = new();
    public List<RawAccelStageResult> Stages { get; } = new();
    public RawAccelSensFinderResult? SearchResult { get; set; }
    public RawAccelComparisonResult? Comparison { get; set; }
    public string? SavedFile { get; private set; }

    public string? Save()
    {
        try
        {
            string dir = Paths.DataSubDir("rawaccel/telemetry");
            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss_fff",
                System.Globalization.CultureInfo.InvariantCulture);
            string file = Path.Combine(dir, $"{stamp}_synchronous_{Guid.NewGuid():N}.ratt.json");
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            if (!Paths.TryWriteAllText(file, json)) return null;
            SavedFile = file;
            return file;
        }
        catch (Exception ex)
        {
            Log.Error($"[rawaccel] telemetry save failed: {ex.Message}");
            return null;
        }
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
            t.TheoreticalCurve.Add(new RawAccelCurvePoint
            {
                InputSpeedSyncRatio = syncRatio,
                HorizontalMultiplier = profile.EvaluateAxisMultiplierAtSyncRatio(syncRatio, vertical: false),
                VerticalMultiplier = profile.EvaluateAxisMultiplierAtSyncRatio(syncRatio, vertical: true),
            });
        }
        return t;
    }
}

public sealed class RawAccelProfileSnapshot
{
    public string Name { get; init; } = "";
    public string InputMode { get; init; } = "";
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
    public string InputSpeedFloorAssumption { get; init; } =
        "Raw Accel's official JSON omits its hidden minimum speed floor; this analysis assumes the default floor of zero.";
    public double InputSmoothHalfLife { get; init; }
    public double ScaleSmoothHalfLife { get; init; }
    public double OutputSmoothHalfLife { get; init; }

    public static RawAccelProfileSnapshot From(RawAccelSyncProfile p) => new()
    {
        Name = p.Name,
        InputMode = p.Combined ? "Combined" : "By Component",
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
    };
}

public sealed class RawAccelCurvePoint
{
    /// <summary>Input speed divided by the relevant axis's Sync Speed; not an absolute device speed.</summary>
    public double InputSpeedSyncRatio { get; init; }
    public double HorizontalMultiplier { get; init; }
    public double VerticalMultiplier { get; init; }
}

/// <summary>Applied input + game aim state at one ValTrainer frame. Dx/Dy are not raw HID counts.</summary>
public sealed class RawAccelAppliedSample
{
    public float T { get; init; }
    public string Task { get; init; } = "";
    public int StageIndex { get; init; }
    public int BlockIndex { get; init; }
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
    public int MicroUndershoots { get; init; }
    public int MicroUndershootSamples { get; init; }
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
    /// <summary>Directional undershoot proxy. Null means the older session schema did not record this measure or it was not classifiable.</summary>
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
    public int MousepadWidthCm { get; init; }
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

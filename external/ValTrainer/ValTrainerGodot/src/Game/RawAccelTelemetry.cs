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
    public int SchemaVersion { get; init; } = 1;
    public string Mode { get; init; } = "rawaccel_sensfinder";
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ProfileName { get; init; } = "";
    public string AccelMode { get; init; } = "synchronous";
    public string InputMode { get; init; } = "";
    public float StartingBaseSens { get; init; }
    public int Dpi { get; init; }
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
    public List<RawAccelBlockResult> Blocks { get; } = new();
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

    public static RawAccelSessionTelemetry Create(RawAccelSyncProfile profile, float baseSens, int dpi)
    {
        var t = new RawAccelSessionTelemetry
        {
            ProfileName = profile.Name,
            InputMode = profile.Combined ? "Combined" : "By Component",
            StartingBaseSens = baseSens,
            Dpi = dpi,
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
    public float AppliedDx { get; init; }
    public float AppliedDy { get; init; }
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
    public string BlindLabel { get; init; } = "";
    public float BaseSens { get; init; }
    public float TrackingOnPercent { get; init; }
    public float MeanErrorDeg { get; init; }
    public double Score { get; init; }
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
}

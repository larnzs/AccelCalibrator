using System.Text.Json;
using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>
/// Read-only representation of one official Raw Accel profile. This is profile metadata and an
/// analytical evaluator only: it never writes to, activates, or emulates the Raw Accel driver.
/// </summary>
public sealed record RawAccelSyncProfile
{
    public string Name { get; init; } = "default";
    public bool Combined { get; init; }
    public double LpNorm { get; init; } = 2;
    public double DomainX { get; init; } = 1;
    public double DomainY { get; init; } = 1;
    public double RangeX { get; init; } = 1;
    public double RangeY { get; init; } = 1;
    public double OutputDpi { get; init; } = 1000;
    public double YxOutputDpiRatio { get; init; } = 1;
    public double LrOutputDpiRatio { get; init; } = 1;
    public double UdOutputDpiRatio { get; init; } = 1;
    public double RotationDegrees { get; init; }
    public double SnapDegrees { get; init; }
    public double InputSpeedCap { get; init; }
    public double InputSmoothHalfLife { get; init; }
    public double ScaleSmoothHalfLife { get; init; }
    public double OutputSmoothHalfLife { get; init; }
    public RawAccelSyncAxis X { get; init; } = new();
    public RawAccelSyncAxis Y { get; init; } = new();

    public bool HasStatefulSmoothing =>
        InputSmoothHalfLife > 0 || ScaleSmoothHalfLife > 0 || OutputSmoothHalfLife > 0;

    public bool IsCombined => Combined;
    public double ReferenceInputSpeed() => X.Enabled ? X.ReferenceSpeed / DomainX : Y.ReferenceSpeed / DomainY;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsJump => X?.Mode == "jump" || !Combined && Y?.Mode == "jump";

    /// <summary>
    /// Raw Accel's instantaneous curve multiplier for one axis. Input speed uses the device's configured Raw Accel
    /// speed units (normalized IPS when its device DPI is set, otherwise counts/ms). Stateful smoothing is not guessed.
    /// </summary>
    public double EvaluateAxisMultiplier(double inputSpeed, bool vertical)
    {
        double domain = vertical ? DomainY : DomainX;
        double weight = vertical ? RangeY : RangeX;
        var axis = Combined ? X : (vertical ? Y : X);
        if (!axis.Enabled) return 1;
        double speed = Math.Max(0, inputSpeed);
        // Raw Accel clamps the device-space input vector before applying Domain X/Y weights.
        if (InputSpeedCap > 0) speed = Math.Min(speed, InputSpeedCap);
        return axis.EvaluateMultiplier(speed * domain, weight);
    }

    /// <summary>
    /// Evaluates a point at a dimensionless multiple of the relevant Synchronous axis's Sync Speed.
    /// This keeps the theoretical graph valid whether the active device is configured in normalized IPS or counts/ms.
    /// </summary>
    public double EvaluateAxisMultiplierAtSyncRatio(double ratio, bool vertical)
    {
        if (!double.IsFinite(ratio) || ratio < 0) return 1;
        RawAccelSyncAxis axis = Combined ? X : (vertical ? Y : X);
        if (!axis.Enabled || axis.Mode.Equals("noaccel", StringComparison.OrdinalIgnoreCase)) return 1;
        double domain = vertical ? DomainY : DomainX;
        double weight = vertical ? RangeY : RangeX;
        // The graph is normalized to the reference point relevant to the selected curve:
        // Sync Speed for Synchronous, Jump Input for Jump. Unsupported modes are explicitly flagged.
        double referenceSpeed = axis.ReferenceSpeed;
        if (!double.IsFinite(referenceSpeed) || referenceSpeed <= 0) return double.NaN;
        double effectiveSpeed = referenceSpeed * ratio;
        if (InputSpeedCap > 0 && domain > 0)
            effectiveSpeed = Math.Min(effectiveSpeed, InputSpeedCap * domain);
        return axis.EvaluateMultiplier(effectiveSpeed, weight);
    }

    public double EvaluateCombinedMultiplier(double horizontalSpeed, double verticalSpeed)
    {
        if (!Combined) throw new InvalidOperationException("The selected profile uses By Component mode.");
        double rawX = Math.Abs(horizontalSpeed);
        double rawY = Math.Abs(verticalSpeed);
        if (InputSpeedCap > 0)
        {
            double rawMagnitude = Math.Sqrt(rawX * rawX + rawY * rawY);
            if (rawMagnitude > InputSpeedCap && rawMagnitude > 1e-12)
            {
                double clampRatio = InputSpeedCap / rawMagnitude;
                rawX *= clampRatio;
                rawY *= clampRatio;
            }
        }
        // Raw Accel calculates the directional reference angle from the input vector before Domain X/Y weighting.
        double angle = rawX <= 1e-12 ? Math.PI / 2 : Math.Atan(rawY / rawX);
        double x = rawX * DomainX;
        double y = rawY * DomainY;
        double speed = LpNorm >= 16
            ? Math.Max(x, y)
            : Math.Pow(Math.Pow(x, LpNorm) + Math.Pow(y, LpNorm), 1.0 / LpNorm);
        double rangeWeight = RangeX + (2.0 / Math.PI) * angle * (RangeY - RangeX);
        return X.EvaluateMultiplier(speed, rangeWeight);
    }

    /// <summary>Scalar probe for a hypothetical speed and heading in Raw Accel speed units.
    /// Relative to the same device at neutral output DPI. Excludes smoothing and quantization.
    /// Never reads or writes a mouse event. Positive Y points down.</summary>
    public double StaticDirectionalResponse(double speed, double headingDegrees)
    {
        if (!double.IsFinite(speed) || speed <= 0 || !double.IsFinite(headingDegrees))
            return double.NaN;
        double angle = (headingDegrees + RotationDegrees % 360) * (Math.PI / 180);
        double x = Math.Cos(angle), y = Math.Sin(angle);
        double acute = Math.Atan2(Math.Abs(y), Math.Abs(x));
        double threshold = SnapDegrees * Math.PI / 180;
        if (acute > Math.PI / 2 - threshold) (x, y) = (0, Math.CopySign(1, y));
        else if (acute < threshold) (x, y) = (Math.CopySign(1, x), 0);

        double capped = InputSpeedCap > 0 ? Math.Min(speed, InputSpeedCap) : speed;
        double sx = Combined ? EvaluateCombinedMultiplier(x * capped, y * capped)
                             : EvaluateAxisMultiplier(Math.Abs(x) * capped, false);
        double sy = Combined ? sx : EvaluateAxisMultiplier(Math.Abs(y) * capped, true);
        x *= sx;
        y *= sy * YxOutputDpiRatio;
        if (x < 0) x *= LrOutputDpiRatio;
        if (y < 0) y *= UdOutputDpiRatio;
        return (capped / speed) * (OutputDpi / 1000) * Math.Sqrt(x * x + y * y);
    }

    public static IReadOnlyList<RawAccelSyncProfile> ParseCatalog(string json)
    {
        var profiles = RawAccelSettingsService.ParseProfiles(json);
        if (profiles.Count == 0)
            throw new FormatException("No profiles were found in the Raw Accel settings file.");
        return profiles.Select(FromSettingsProfile).ToList();
    }

    public static RawAccelSyncProfile FromSettingsProfile(RawAccelSettingsService.Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        bool combined = profile.CombinedInput ?? true;
        var x = RawAccelSyncAxis.FromSettingsAxis(profile.Horizontal);
        var y = combined ? x : RawAccelSyncAxis.FromSettingsAxis(profile.Vertical);
        return new RawAccelSyncProfile
        {
            Name = profile.Name,
            Combined = combined,
            LpNorm = profile.LpNorm ?? 2,
            DomainX = profile.DomainX ?? 1,
            DomainY = profile.DomainY ?? 1,
            RangeX = profile.RangeX ?? 1,
            RangeY = profile.RangeY ?? 1,
            OutputDpi = profile.OutputDpi ?? 1000,
            YxOutputDpiRatio = profile.YxOutputDpiRatio ?? 1,
            LrOutputDpiRatio = profile.LrOutputDpiRatio ?? 1,
            UdOutputDpiRatio = profile.UdOutputDpiRatio ?? 1,
            RotationDegrees = profile.RotationDegrees ?? 0,
            SnapDegrees = profile.AngleSnappingDegrees ?? 0,
            InputSpeedCap = profile.InputSpeedCap ?? 0,
            InputSmoothHalfLife = profile.InputHalfLifeMs ?? 0,
            ScaleSmoothHalfLife = profile.ScaleHalfLifeMs ?? 0,
            OutputSmoothHalfLife = profile.OutputHalfLifeMs ?? 0,
            X = x,
            Y = y,
        };
    }

    static double GetVectorComponent(JsonElement parent, string field, string component, double fallback, string displayField)
    {
        if (!TryProperty(parent, field, out var v))
            TryProperty(parent, displayField, out v);
        return v.ValueKind == JsonValueKind.Object ? GetNumber(v, fallback, component) : fallback;
    }

    static bool TryProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    static string? GetString(JsonElement obj, string name)
    {
        if (!TryProperty(obj, name, out var e) || e.ValueKind != JsonValueKind.String) return null;
        return e.GetString();
    }

    static bool GetBool(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (TryProperty(obj, name, out var e))
            {
                if (e.ValueKind is JsonValueKind.True or JsonValueKind.False) return e.GetBoolean();
                throw new FormatException($"'{name}' must be true or false.");
            }
        throw new FormatException($"Missing required setting '{names[0]}'.");
    }

    static double GetNumber(JsonElement obj, double fallback, params string[] names)
    {
        foreach (var name in names)
            if (TryProperty(obj, name, out var e))
            {
                if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double n) && double.IsFinite(n)) return n;
                throw new FormatException($"'{name}' must be a finite number.");
            }
        return fallback;
    }
}

/// <summary>One axis of Raw Accel's official Synchronous activation curve.</summary>
public sealed record RawAccelSyncAxis
{
    // A record copy with different curve parameters must not inherit a stale LUT.
    // The cache is keyed by object identity and does not participate in record equality.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RawAccelSyncAxis, double[]> GainTables = new();
    public bool Enabled { get; init; }
    public string Mode { get; init; } = "noaccel";
    public bool Gain { get; init; }
    public double Motivity { get; init; } = 1;
    public double Gamma { get; init; } = 1;
    public double SyncSpeed { get; init; } = 5;
    public double Smooth { get; init; }

    public double JumpInput { get; init; } = 1;
    public double JumpOutput { get; init; } = 1;
    public double? Acceleration { get; init; }
    public double? DecayRate { get; init; }
    public double? ExponentClassic { get; init; }
    public double? Scale { get; init; }
    public double? ExponentPower { get; init; }
    public double? Limit { get; init; }
    public double? InputOffset { get; init; }
    public double? OutputOffset { get; init; }
    public string? CapMode { get; init; }
    public double ReferenceSpeed => Mode.ToLowerInvariant() switch
    {
        "synchronous" => SyncSpeed,
        "jump" => JumpInput,
        "noaccel" => 1,
        _ => double.NaN,
    };
    public string ReferenceLabel => Mode.ToLowerInvariant() switch
    {
        "synchronous" => "Sync Speed",
        "jump" => "Jump Input",
        "noaccel" => "Unity",
        _ => "Unsupported reference",
    };
    public bool CurveSupported => Mode.Equals("noaccel", StringComparison.OrdinalIgnoreCase)
        || Mode.Equals("jump", StringComparison.OrdinalIgnoreCase)
        || Mode.Equals("synchronous", StringComparison.OrdinalIgnoreCase);

    public RawAccelSyncAxis() { }

    public static RawAccelSyncAxis FromSettingsAxis(RawAccelSettingsService.Axis axis)
    {
        string mode = (axis.Mode ?? "").Trim().ToLowerInvariant();
        bool synchronous = mode == "synchronous";
        bool jump = mode == "jump";
        bool noAccel = mode == "noaccel";
        return new RawAccelSyncAxis
        {
            Enabled = !noAccel && mode.Length > 0,
            Mode = mode.Length == 0 ? "unknown" : mode,
            Gain = axis.GainEnabled ?? true,
            // Only populate fields consumed by this selected mode. Zero is an explicit inactive value,
            // not a guessed Synchronous default leaking into Jump / No Accel profiles.
            Motivity = synchronous ? axis.Motivity ?? 0 : 0,
            Gamma = synchronous ? axis.Gamma ?? 0 : 0,
            SyncSpeed = synchronous ? axis.SyncSpeed ?? 0 : 0,
            Smooth = synchronous || jump ? axis.Smooth ?? 0 : 0,
            JumpInput = jump ? axis.JumpInput ?? 0 : 0,
            JumpOutput = jump ? axis.JumpOutput ?? 0 : 0,
            Acceleration = mode is "classic" or "natural" or "power" ? axis.Acceleration : null,
            DecayRate = mode is "classic" or "natural" or "power" ? axis.DecayRate : null,
            ExponentClassic = mode == "classic" ? axis.ExponentClassic : null,
            Scale = mode == "power" ? axis.Scale : null,
            ExponentPower = mode == "power" ? axis.ExponentPower : null,
            Limit = mode is "classic" or "natural" or "power" ? axis.Limit : null,
            InputOffset = mode == "jump" ? axis.InputOffset : null,
            OutputOffset = mode == "jump" ? axis.OutputOffset : null,
            CapMode = jump ? axis.CapMode : null,
        };
    }

    /// <summary>Returns the active mode's curve with Raw Accel's Range Weight applied.</summary>
    public double EvaluateMultiplier(double inputSpeed, double rangeWeight)
    {
        if (!Enabled) return 1;
        double speed = Math.Max(0, inputSpeed);
        double curve = Mode.ToLowerInvariant() switch
        {
            "synchronous" => Gain ? EvaluateGain(speed) : EvaluateLegacy(speed),
            "jump" => RawAccelCurveMath.EvaluateJump(speed, JumpInput, JumpOutput, Smooth, Gain),
            _ => double.NaN,
        };
        return double.IsFinite(curve) ? 1 + (curve - 1) * rangeWeight : double.NaN;
    }

    /// <summary>Raw Accel common/accel-synchronous.hpp: activation_framework&lt;LEGACY&gt;.</summary>
    public double EvaluateLegacy(double speed)
    {
        if (!Enabled) return 1;
        if (Motivity <= 1.000000001 || Gamma <= 0) return 1;

        double logMotivity = Math.Log(Motivity);
        double gammaConst = Gamma / logMotivity;
        double sharpness = Smooth == 0 ? 16 : 0.5 / Smooth;

        double x = Math.Max(speed, double.Epsilon);
        double logSpace = gammaConst * (Math.Log(x) - Math.Log(SyncSpeed));
        if (speed == SyncSpeed) return 1;
        if (sharpness >= 16)
        {
            if (logSpace < -1) return 1 / Motivity;
            if (logSpace > 1) return Motivity;
            return Math.Exp(logSpace * logMotivity);
        }
        double logDiff = Math.Log(x) - Math.Log(SyncSpeed);
        if (logDiff > 0)
        {
            logSpace = gammaConst * logDiff;
            double exponent = Math.Pow(Math.Tanh(Math.Pow(logSpace, sharpness)), 1 / sharpness);
            return Math.Exp(exponent * logMotivity);
        }
        else
        {
            logSpace = -gammaConst * logDiff;
            double exponent = -Math.Pow(Math.Tanh(Math.Pow(logSpace, sharpness)), 1 / sharpness);
            return Math.Exp(exponent * logMotivity);
        }
    }

    /// <summary>Raw Accel's Gain variant integrates the Synchronous activation and divides by speed.</summary>
    public double EvaluateGain(double speed)
    {
        var table = GainTables.GetValue(this, static axis => axis.BuildGainTable());
        const int start = -3, stop = 9, num = 8;
        const double xStart = 0.125;
        // Use the first LUT average as the continuous low-speed limit. Zero must not be forced to zero.
        if (speed <= xStart) return table[0] / xStart;

        int exponent = Math.Min((int)Math.Floor(Math.Log2(speed)), stop - 1);
        double indexFloat = num * ((exponent - start) + (speed / Math.Pow(2, exponent) - 1));
        int index = Math.Min(Math.Max((int)Math.Floor(indexFloat), 0), table.Length - 2);
        double fraction = indexFloat - index;
        double integral = table[index] + (table[index + 1] - table[index]) * fraction;
        return integral / speed;
    }

    double[] BuildGainTable()
    {
        const int start = -3, stop = 9, num = 8;
        var table = new double[(stop - start) * num + 1];
        double sum = 0, a = 0;
        int n = 0;
        for (int exponent = start; exponent < stop; exponent++)
        {
            double expScale = Math.Pow(2, exponent) / num;
            for (int i = 0; i < num; i++)
            {
                double b = (i + num) * expScale;
                double interval = (b - a) / 2;
                sum += EvaluateLegacy(a + interval) * interval;
                sum += EvaluateLegacy(a + 2 * interval) * interval;
                a = b;
                // Raw Accel stores each cumulative LUT sample as float, not double.
                table[n++] = (double)(float)sum;
            }
        }
        table[n] = (double)(float)sum;
        return table;
    }

    /// <summary>Effective sensitivity S(v) for Gain ON: the integrated Gain LUT divided by input speed.</summary>
    public double EvaluateIntegratedGainSensitivity(double speed) => EvaluateGain(Math.Max(0, speed));

    /// <summary>
    /// Derivative of the actual piecewise-linear, float-stored Raw Accel Gain LUT.
    /// This is the driver-realized Gain f'(v), not the underlying continuous Legacy activation.
    /// </summary>
    public double EvaluateIntegratedGainDerivative(double speed)
    {
        var table = GainTables.GetValue(this, static axis => axis.BuildGainTable());
        const int start = -3, stop = 9, num = 8;
        const double xStart = 0.125;
        if (!double.IsFinite(speed) || speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));
        if (speed <= xStart) return table[0] / xStart;

        int exponent = Math.Min((int)Math.Floor(Math.Log2(speed)), stop - 1);
        double interval = Math.Pow(2, exponent) / num;
        double indexFloat = num * ((exponent - start) + (speed / Math.Pow(2, exponent) - 1));
        int index = Math.Min(Math.Max((int)Math.Floor(indexFloat), 0), table.Length - 2);
        return (table[index + 1] - table[index]) / interval;
    }

    public static RawAccelSyncAxis Create(bool gain, double motivity, double gamma, double syncSpeed, double smooth)
    {
        return new RawAccelSyncAxis
        {
            Enabled = true,
            Mode = "synchronous",
            Gain = gain,
            Motivity = motivity,
            Gamma = gamma,
            SyncSpeed = syncSpeed,
            Smooth = smooth,
        };
    }
}

/// <summary>Read-only import of the user's Raw Accel JSON. The source file is copied; the driver config is never modified.</summary>
public static class RawAccelProfileStore
{
    public static string DirectoryPath => Paths.DataSubDir("rawaccel/profiles");
    public static string ImportedConfigPath => Path.Combine(DirectoryPath, "settings.json");

    public static RawAccelSettingsService.State LoadState(string? manualPath = null)
    {
        string? path = manualPath;
        if (string.IsNullOrWhiteSpace(path) && Main.I != null)
            path = Main.I.Settings.RawAccelSettingsPath;
        var state = RawAccelSettingsService.Load(path);
        if (state.Discovery.Found || !string.IsNullOrWhiteSpace(path) || !File.Exists(ImportedConfigPath))
            return state;
        // Last-known imported copy is a fallback only; a currently discoverable source settings.json always wins.
        return RawAccelSettingsService.Load(ImportedConfigPath);
    }

    public static IReadOnlyList<RawAccelSyncProfile> Load() =>
        LoadState().Profiles.Select(RawAccelSyncProfile.FromSettingsProfile).ToList();

    public static bool TryImport(string sourcePath, out string message)
    {
        try
        {
            string json = File.ReadAllText(sourcePath);
            var state = RawAccelSettingsService.Load(sourcePath);
            if (state.ParseStatus == "error" || !state.Discovery.Found || state.Profiles.Count == 0)
                throw new FormatException(state.Error ?? "The selected settings file contains no profiles.");
            Directory.CreateDirectory(DirectoryPath);
            if (!Paths.TryWriteAllText(ImportedConfigPath, json))
            {
                message = Paths.LastWriteError ?? "Could not save the imported Raw Accel settings.";
                return false;
            }

            var settings = Main.I.Settings;
            settings.RawAccelSettingsPath = Path.GetFullPath(sourcePath);
            var resolved = state.ResolveSelectedProfile(settings.RawAccelSelectedProfile);
            settings.RawAccelSelectedProfile = resolved.Profile?.Name
                ?? (state.Profiles.Count == 1 ? state.Profiles[0].Name : null);
            settings.Save();
            message = $"Imported {state.Profiles.Count} profile(s). "
                + (resolved.Profile != null ? $"Selected: {resolved.Profile.Name} ({resolved.Source})."
                    : "Device profile assignment is ambiguous; select a profile explicitly.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            message = ex.Message;
            return false;
        }
    }
}

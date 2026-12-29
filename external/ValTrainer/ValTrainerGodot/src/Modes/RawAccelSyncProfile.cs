using System.Text.Json;
using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>
/// Read-only representation of one official Raw Accel Synchronous profile. This is profile metadata and an
/// analytical evaluator only: it never writes to, activates, or emulates the Raw Accel driver.
/// </summary>
public sealed class RawAccelSyncProfile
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
        if (!double.IsFinite(ratio) || ratio <= 0) return 1;
        RawAccelSyncAxis axis = Combined ? X : (vertical ? Y : X);
        if (!axis.Enabled) return 1;
        double domain = vertical ? DomainY : DomainX;
        double weight = vertical ? RangeY : RangeX;
        // Sync Speed is compared after Domain weighting; the speed cap is applied before that weighting.
        double effectiveSpeed = axis.SyncSpeed * ratio;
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

    public static IReadOnlyList<RawAccelSyncProfile> ParseCatalog(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("The selected file is not a Raw Accel settings object.");

        if (!TryProperty(root, "profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
            throw new FormatException("The file does not contain the official Raw Accel 'profiles' array.");

        var accepted = new List<RawAccelSyncProfile>();
        var rejected = new List<string>();
        int index = 0;
        foreach (var item in profiles.EnumerateArray())
        {
            index++;
            try
            {
                var parsed = ParseProfile(item, index);
                accepted.Add(parsed);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
            {
                rejected.Add($"Profile {index}: {ex.Message}");
            }
        }

        if (accepted.Count == 0)
        {
            string detail = rejected.Count > 0 ? " " + string.Join(" | ", rejected.Take(3)) : "";
            throw new FormatException("No supported Synchronous profile was found in this file." + detail);
        }
        return accepted;
    }

    static RawAccelSyncProfile ParseProfile(JsonElement p, int index)
    {
        string name = GetString(p, "name") ?? $"Profile {index}";
        if (!TryProperty(p, "inputSpeedArgs", out var speedArgs)
            && !TryProperty(p, "Input speed calculation parameters", out speedArgs))
            throw new FormatException("Missing input speed calculation parameters.");

        bool combined = GetBool(speedArgs, "combineMagnitudes",
            "Whole/combined accel (set false for 'by component' mode)");
        double lpNorm = GetNumber(speedArgs, 2, "lpNorm");
        double domainX = GetVectorComponent(p, "domainXY", "x", 1,
            "Stretches domain for horizontal vs vertical inputs");
        double domainY = GetVectorComponent(p, "domainXY", "y", 1,
            "Stretches domain for horizontal vs vertical inputs");
        double rangeX = GetVectorComponent(p, "rangeXY", "x", 1,
            "Stretches accel range for horizontal vs vertical inputs");
        double rangeY = GetVectorComponent(p, "rangeXY", "y", 1,
            "Stretches accel range for horizontal vs vertical inputs");

        var x = ParseAxis(p, "argsX", "Whole or horizontal accel parameters", "X");
        // Y is not consulted by Raw Accel in Combined mode; do not reject an unused Y curve of another type.
        var y = combined
            ? new RawAccelSyncAxis { Enabled = false, Mode = "unused-combined" }
            : ParseAxis(p, "argsY", "Vertical accel parameters", "Y");
        if (combined && !x.Enabled)
            throw new FormatException("Combined mode requires the horizontal/whole Synchronous curve.");
        if (!combined && !x.Enabled && !y.Enabled)
            throw new FormatException("By Component mode has no Synchronous X or Y component.");

        double rotation = GetNumber(p, 0, "rotation", "Degrees of rotation");
        double snap = GetNumber(p, 0, "snap", "Degrees of angle snapping");
        double inputSpeedCap = GetNumber(p, 0, "maximumSpeed", "Input Speed Cap");
        if (inputSpeedCap < 0) throw new FormatException("Input Speed Cap cannot be negative.");
        if (domainX <= 0 || domainY <= 0) throw new FormatException("Domain X/Y weights must be positive.");
        if (rangeX < 0 || rangeY < 0) throw new FormatException("Range X/Y weights cannot be negative.");
        if (lpNorm <= 0) throw new FormatException("Lp norm must be positive.");
        if (GetNumber(p, 1000, "outputDPI", "Output DPI") <= 0) throw new FormatException("Output DPI must be positive.");
        if (GetNumber(p, 1, "yxOutputDPIRatio", "Y/X output DPI ratio (vertical sens multiplier)") <= 0)
            throw new FormatException("Y/X output DPI ratio must be positive.");
        if (GetNumber(p, 1, "lrOutputDPIRatio", "L/R output DPI ratio (left sens multiplier)") <= 0
            || GetNumber(p, 1, "udOutputDPIRatio", "U/D output DPI ratio (up sens multiplier)") <= 0)
            throw new FormatException("Directional output DPI ratios must be positive.");
        if (Math.Abs(rotation) > 1e-9 || Math.Abs(snap) > 1e-9)
            throw new FormatException("Rotation and angle snapping are not supported by the first Synchronous analyzer build.");

        return new RawAccelSyncProfile
        {
            Name = name,
            Combined = combined,
            LpNorm = lpNorm,
            DomainX = domainX,
            DomainY = domainY,
            RangeX = rangeX,
            RangeY = rangeY,
            OutputDpi = GetNumber(p, 1000, "outputDPI", "Output DPI"),
            YxOutputDpiRatio = GetNumber(p, 1, "yxOutputDPIRatio", "Y/X output DPI ratio (vertical sens multiplier)"),
            LrOutputDpiRatio = GetNumber(p, 1, "lrOutputDPIRatio", "L/R output DPI ratio (left sens multiplier)"),
            UdOutputDpiRatio = GetNumber(p, 1, "udOutputDPIRatio", "U/D output DPI ratio (up sens multiplier)"),
            RotationDegrees = rotation,
            SnapDegrees = snap,
            InputSpeedCap = inputSpeedCap,
            InputSmoothHalfLife = GetNumber(speedArgs, 0, "inputSmoothHalflife",
                "Time in ms after which an input is weighted at half its original value."),
            ScaleSmoothHalfLife = GetNumber(speedArgs, 0, "scaleSmoothHalflife",
                "Time in ms after which scale is weighted at half its original value."),
            OutputSmoothHalfLife = GetNumber(speedArgs, 0, "outputSmoothHalflife",
                "Time in ms after which an output is weighted at half its original value."),
            X = x,
            Y = y,
        };
    }

    static RawAccelSyncAxis ParseAxis(JsonElement profile, string field, string displayField, string axisName)
    {
        if (!TryProperty(profile, field, out var args))
            TryProperty(profile, displayField, out args);

        if (args.ValueKind != JsonValueKind.Object)
            throw new FormatException($"Missing {axisName} acceleration parameters.");

        string mode = GetString(args, "mode") ?? "";
        if (mode.Equals("noaccel", StringComparison.OrdinalIgnoreCase))
            return new RawAccelSyncAxis { Enabled = false, Mode = mode };

        if (!mode.Equals("synchronous", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"{axisName} uses '{mode}', not Synchronous or No Accel.");

        bool gain = GetBool(args, "gain", "Gain / Velocity");
        double motivity = GetNumber(args, double.NaN, "motivity");
        double gamma = GetNumber(args, double.NaN, "gamma");
        double syncSpeed = GetNumber(args, double.NaN, "syncSpeed");
        double smooth = GetNumber(args, double.NaN, "smooth");

        if (!double.IsFinite(motivity) || motivity <= 1)
            throw new FormatException($"{axisName} Motivity must be greater than 1.");
        if (!double.IsFinite(gamma) || gamma <= 0)
            throw new FormatException($"{axisName} Gamma must be greater than zero.");
        if (!double.IsFinite(syncSpeed) || syncSpeed <= 0)
            throw new FormatException($"{axisName} Sync Speed must be greater than zero.");
        if (!double.IsFinite(smooth) || smooth < 0 || smooth > 1)
            throw new FormatException($"{axisName} Smooth must be between zero and one.");

        return new RawAccelSyncAxis
        {
            Enabled = true,
            Mode = mode,
            Gain = gain,
            Motivity = motivity,
            Gamma = gamma,
            SyncSpeed = syncSpeed,
            Smooth = smooth,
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
public sealed class RawAccelSyncAxis
{
    double[]? gainTable;
    public bool Enabled { get; init; }
    public string Mode { get; init; } = "noaccel";
    public bool Gain { get; init; }
    public double Motivity { get; init; } = 1;
    public double Gamma { get; init; } = 1;
    public double SyncSpeed { get; init; } = 5;
    public double Smooth { get; init; }

    public RawAccelSyncAxis() { }

    /// <summary>Returns the curve with Raw Accel's Range Weight applied, before output-DPI normalization.</summary>
    public double EvaluateMultiplier(double inputSpeed, double rangeWeight)
    {
        if (!Enabled) return 1;
        double speed = Math.Max(0, inputSpeed);
        double curve = Gain ? EvaluateGain(speed) : EvaluateLegacy(speed);
        return 1 + (curve - 1) * rangeWeight;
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
        if (sharpness >= 16)
        {
            if (logSpace < -1) return 1 / Motivity;
            if (logSpace > 1) return Motivity;
            return Math.Exp(logSpace * logMotivity);
        }

        if (Math.Abs(speed - SyncSpeed) < 1e-12) return 1;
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
    double EvaluateGain(double speed)
    {
        if (speed <= 0) return 0;
        var table = gainTable ??= BuildGainTable();
        const int start = -3, stop = 9, num = 8;
        const double xStart = 0.125;
        if (speed < xStart) return table[0] / xStart;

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
                table[n++] = sum;
            }
        }
        table[n] = sum;
        return table;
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

    public static IReadOnlyList<RawAccelSyncProfile> Load()
    {
        if (!File.Exists(ImportedConfigPath)) return Array.Empty<RawAccelSyncProfile>();
        try { return RawAccelSyncProfile.ParseCatalog(File.ReadAllText(ImportedConfigPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            Log.Error($"[rawaccel] profile load failed: {ex.Message}");
            return Array.Empty<RawAccelSyncProfile>();
        }
    }

    public static bool TryImport(string sourcePath, out string message)
    {
        try
        {
            string json = File.ReadAllText(sourcePath);
            var profiles = RawAccelSyncProfile.ParseCatalog(json);
            Directory.CreateDirectory(DirectoryPath);
            if (!Paths.TryWriteAllText(ImportedConfigPath, json))
            {
                message = Paths.LastWriteError ?? "Could not save the imported Raw Accel settings.";
                return false;
            }

            var settings = Main.I.Settings;
            settings.RawAccelSelectedProfile = profiles[0].Name;
            settings.Save();
            message = $"Imported {profiles.Count} Synchronous profile(s).";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            message = ex.Message;
            return false;
        }
    }
}

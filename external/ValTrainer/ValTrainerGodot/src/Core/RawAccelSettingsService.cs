using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ValTrainer.Core;

/// <summary>
/// Read-only discovery and parsing for Raw Accel 1.7 settings.json.
/// This reads a user-space settings file only; it never opens or changes the Raw Accel driver.
/// A file snapshot cannot verify which profile is currently assigned by the driver.
/// </summary>
public static class RawAccelSettingsService
{
    const long MaxSettingsFileBytes = 16 * 1024 * 1024;
    const string SettingsFileName = "settings.json";

    public sealed record Discovery(
        string? SettingsPath,
        bool Found,
        string Source,
        int? ProcessId,
        string? ProcessName,
        string? ExecutablePath,
        bool ManualImport,
        string Detail);

    public sealed record Axis(
        string? Mode,
        bool? GainEnabled,
        string? CapMode,
        double? InputOffset,
        double? OutputOffset,
        double? JumpInput,
        double? JumpOutput,
        double? Smooth,
        double? Acceleration,
        double? DecayRate,
        double? Gamma,
        double? Motivity,
        double? ExponentClassic,
        double? Scale,
        double? ExponentPower,
        double? Limit,
        double? SyncSpeed,
        int? LutPointCount);

    public sealed record Profile(
        string Name,
        Axis Horizontal,
        Axis Vertical,
        double? OutputDpi,
        double? YxOutputDpiRatio,
        double? LrOutputDpiRatio,
        double? UdOutputDpiRatio,
        double? DomainX,
        double? DomainY,
        double? RangeX,
        double? RangeY,
        bool? CombinedInput,
        double? LpNorm,
        double? InputHalfLifeMs,
        double? ScaleHalfLifeMs,
        double? OutputHalfLifeMs,
        double? RotationDegrees,
        double? AngleSnappingDegrees,
        double? InputSpeedCap);

    public sealed record ExtraInfoResolution(
        bool Resolved,
        bool Enabled,
        string Source,
        string Status,
        string Message,
        string? DeviceId,
        string? DeviceName,
        string? ProfileName,
        double? DeviceDpi,
        double? PollingRateHz,
        bool PollTimeLock,
        double MinimumTimeMs,
        double MaximumTimeMs)
    {
        public static ExtraInfoResolution Unresolved(string status, string message) =>
            new(false, false, "unresolved", status, message, null, null, null,
                null, null, false, 0.0625, 100.0);
    }

    /// <summary>
    /// Windows returns a full interface path; Raw Accel stores a BusQueryDeviceID hardware-ID prefix.
    /// </summary>
    public static string? NormalizeRawInputDevicePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string normalized = value.Trim().Replace('/', '\\').TrimEnd('\0').ToLowerInvariant();
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
            normalized = normalized[4..];
        return normalized;
    }

    public static string? NormalizeRawAccelDeviceId(string? value)
    {
        string? normalized = NormalizeRawInputDevicePath(value);
        return string.IsNullOrWhiteSpace(normalized)
            ? null
            : normalized.Replace('#', '\\').TrimEnd('\\');
    }

    public static bool RawInputPathMatchesRawAccelDeviceId(string? rawInputPath, string? rawAccelDeviceId)
    {
        string? path = NormalizeRawInputDevicePath(rawInputPath);
        string? deviceId = NormalizeRawAccelDeviceId(rawAccelDeviceId);
        if (path == null || deviceId == null) return false;
        string components = path.Replace('#', '\\');
        return string.Equals(components, deviceId, StringComparison.OrdinalIgnoreCase)
            || components.StartsWith(deviceId + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public sealed record Device(
        string? Name,
        string? Id,
        string? ProfileName,
        bool? Disabled,
        double? Dpi,
        double? PollingRateHz,
        bool? PollTimeLock = false,
        double? MinimumTimeMs = 0.0625,
        double? MaximumTimeMs = 100.0,
        bool? SetExtraInfo = false);

    public sealed record State(
        Discovery Discovery,
        string ParseStatus,
        string? FileVersion,
        bool? DefaultDeviceDisabled,
        bool? DefaultConstantTimeInterval,
        double? DefaultDpi,
        double? DefaultPollingRateHz,
        IReadOnlyList<Profile> Profiles,
        IReadOnlyList<Device> Devices,
        string? Error,
        bool? DefaultPollTimeLock = false,
        double? DefaultMinimumTimeMs = 0.0625,
        double? DefaultMaximumTimeMs = 100.0,
        bool? DefaultSetExtraInfo = null)
    {
        public bool IsReadOnlySnapshot => true;
        public bool ActiveProfileVerified => false;
        public bool HasAnySetExtraInfoEnabled =>
            ParseStatus == "valid" &&
            ((DefaultSetExtraInfo == true && DefaultDeviceDisabled != true)
             || Devices.Any(x => x.SetExtraInfo == true && x.Disabled != true));

        /// <summary>
        /// Resolve setExtraInfo for one Windows Raw Input interface path. Raw Accel stores a
        /// BusQueryDeviceID hardware-ID prefix, not the full interface path. This is a read-only
        /// settings snapshot, never live kernel-driver verification.
        /// </summary>
        public ExtraInfoResolution ResolveExtraInfo(string? rawInputDevicePath)
        {
            if (ParseStatus != "valid")
                return ExtraInfoResolution.Unresolved("settings_snapshot_unavailable",
                    "A valid Raw Accel settings.json snapshot is not available.");

            string? normalizedPath = NormalizeRawInputDevicePath(rawInputDevicePath);
            if (normalizedPath == null)
                return ExtraInfoResolution.Unresolved("device_path_unavailable",
                    "Windows did not provide a device interface path; Original Input cannot be trusted.");

            var matches = Devices
                .Where(device => RawInputPathMatchesRawAccelDeviceId(normalizedPath, device.Id))
                .ToList();
            if (matches.Count > 1)
                return ExtraInfoResolution.Unresolved("ambiguous_device_match",
                    "More than one Raw Accel device entry matches this interface path; Original Input is not trusted.");

            if (matches.Count == 1)
            {
                Device device = matches[0];
                bool enabled = device.SetExtraInfo == true && device.Disabled != true;
                string? profile = device.ProfileName;
                if (string.IsNullOrWhiteSpace(profile)) profile = Profiles.FirstOrDefault()?.Name;
                return new ExtraInfoResolution(
                    true, enabled, "per_device",
                    enabled ? "set_extra_info_enabled" : "set_extra_info_disabled",
                    enabled
                        ? "setExtraInfo is enabled for the uniquely matched Raw Accel device."
                        : "setExtraInfo is disabled or the matched Raw Accel device is disabled.",
                    device.Id, device.Name, profile, device.Dpi, device.PollingRateHz,
                    device.PollTimeLock == true,
                    device.MinimumTimeMs ?? DefaultMinimumTimeMs ?? 0.0625,
                    device.MaximumTimeMs ?? DefaultMaximumTimeMs ?? 100.0);
            }

            bool defaultEnabled = DefaultSetExtraInfo == true && DefaultDeviceDisabled != true;
            return new ExtraInfoResolution(
                true, defaultEnabled,
                Devices.Count == 0 ? "default_device_config" : "default_device_config_fallback",
                defaultEnabled ? "set_extra_info_enabled_default" : "set_extra_info_disabled_default",
                defaultEnabled
                    ? "No per-device override matches this interface path; the enabled defaultDeviceConfig applies."
                    : "No per-device override matches this interface path and defaultDeviceConfig does not enable setExtraInfo.",
                null, null, Profiles.FirstOrDefault()?.Name, DefaultDpi, DefaultPollingRateHz,
                DefaultPollTimeLock == true,
                DefaultMinimumTimeMs ?? 0.0625,
                DefaultMaximumTimeMs ?? 100.0);
        }

        /// <summary>
        /// Resolve the profile that the settings file assigns to an enabled device. A single unambiguous
        /// device assignment wins over a stale ValTrainer preference. If multiple devices point to different
        /// profiles, an explicit preference is accepted only when it is one of those assignments.
        /// This is a settings-file interpretation, never proof of the live kernel driver's active state.
        /// </summary>
        public (Profile? Profile, Device? Device, string Source) ResolveSelectedProfile(string? preferredName = null)
        {
            var byName = Profiles
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var assigned = Devices
                .Where(x => x.Disabled != true && !string.IsNullOrWhiteSpace(x.ProfileName)
                    && byName.ContainsKey(x.ProfileName!))
                .ToList();
            var distinct = assigned.Select(x => x.ProfileName!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (distinct.Count == 1)
            {
                var matchingDevices = assigned
                    .Where(x => string.Equals(x.ProfileName, distinct[0], StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matchingDevices.Count == 1)
                    return (byName[distinct[0]], matchingDevices[0], "single enabled device assignment");
                return (byName[distinct[0]], null,
                    "ambiguous: multiple enabled devices share this profile; device DPI is unresolved");
            }

            if (distinct.Count > 1)
            {
                if (!string.IsNullOrWhiteSpace(preferredName)
                    && distinct.Contains(preferredName, StringComparer.OrdinalIgnoreCase))
                {
                    var matchingDevices = assigned
                        .Where(x => string.Equals(x.ProfileName, preferredName, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matchingDevices.Count == 1)
                        return (byName[preferredName], matchingDevices[0],
                            "user preference among multiple enabled device assignments");
                    return (byName[preferredName], null,
                        "ambiguous: multiple enabled devices share the preferred profile; device DPI is unresolved");
                }
                return (null, null, "ambiguous: enabled devices use different profiles");
            }

            if (!string.IsNullOrWhiteSpace(preferredName) && byName.TryGetValue(preferredName, out var preferred))
                return (preferred, null, "saved ValTrainer profile preference; no device assignment found");
            if (Profiles.Count == 1)
                return (Profiles[0], null, "only profile in settings.json");
            if (Profiles.Count > 1)
                return (null, null, "ambiguous: no enabled device profile assignment");
            return (null, null, "no profiles found");
        }
    }

    sealed record Candidate(
        string Path,
        string Source,
        int? ProcessId = null,
        string? ProcessName = null,
        string? ExecutablePath = null);

    /// <summary>Parse the profile array through the same schema used by automatic discovery and Settings.</summary>
    public static IReadOnlyList<Profile> ParseProfiles(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("The settings root must be a JSON object.");
        return ReadProfiles(Get(root, "profiles"));
    }

    static IReadOnlyList<Profile> ReadProfiles(JsonElement profilesElement)
    {
        if (profilesElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("The settings file does not contain a profiles array.");
        var profiles = new List<Profile>();
        foreach (var item in profilesElement.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object)
                profiles.Add(ReadProfile(item));
        return profiles;
    }

    /// <summary>
    /// Discover a settings file. A manually imported path is pinned until the user chooses AUTO DETECT.
    /// Automatic order mirrors the old calculator: environment override, Raw Accel UI process/PID,
    /// uninstall registry entries, then common install/application-data folders.
    /// </summary>
    public static State Load(string? manualPath = null)
    {
        Discovery discovery = Discover(manualPath);
        if (!discovery.Found || string.IsNullOrWhiteSpace(discovery.SettingsPath))
            return Empty(discovery, "not_found");

        try
        {
            var info = new FileInfo(discovery.SettingsPath);
            if (info.Length > MaxSettingsFileBytes)
                throw new InvalidDataException($"settings.json is too large ({info.Length} bytes; maximum {MaxSettingsFileBytes}).");

            // Raw Accel may rewrite its own settings while ValTrainer is open. Share read access and
            // never request write access so the game cannot modify the driver's configuration file.
            using var stream = new FileStream(
                discovery.SettingsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 64 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new JsonException("The settings root must be a JSON object.");

            JsonElement defaultConfig = Get(root, "defaultDeviceConfig");
            JsonElement devicesElement = Get(root, "devices");
            var profiles = ReadProfiles(Get(root, "profiles"));

            var devices = new List<Device>();
            if (devicesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in devicesElement.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object)
                        devices.Add(ReadDevice(item));
            }

            return new State(
                discovery,
                profiles.Count > 0 ? "valid" : "valid_json_no_profiles",
                Text(Get(root, "version")),
                NullableBool(Get(defaultConfig, "disable")),
                NullableBool(Get(defaultConfig, "Use constant time interval based on polling rate")) ?? false,
                Number(Get(defaultConfig, "DPI (normalizes input speed unit: counts/ms -> in/s)")),
                Number(Get(defaultConfig, "Polling rate Hz (keep at 0 for automatic adjustment)")),
                profiles,
                devices,
                null,
                NullableBool(Get(defaultConfig, "Use constant time interval based on polling rate")),
                Number(Get(defaultConfig, "minimumTime"), 0.0625),
                Number(Get(defaultConfig, "maximumTime"), 100.0),
                NullableBool(Get(defaultConfig, "setExtraInfo")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                   or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return new State(discovery, "error", null, null, null, null, null,
                Array.Empty<Profile>(), Array.Empty<Device>(), e.Message);
        }
    }

    static Discovery Discover(string? manualPath)
    {
        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            string full = SafeFullPath(manualPath);
            bool exists = File.Exists(full);
            return new Discovery(
                full, exists, "manual import", null, null, null, true,
                exists ? "Using the manually imported settings file." : "The manually imported file no longer exists.");
        }

        string? environmentPath = Environment.GetEnvironmentVariable("RAWACCEL_SETTINGS_PATH");
        if (!string.IsNullOrWhiteSpace(environmentPath))
        {
            var found = TryCandidate(new Candidate(
                Environment.ExpandEnvironmentVariables(environmentPath),
                "RAWACCEL_SETTINGS_PATH environment override"));
            if (found != null) return found;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var candidate in RunningProcessCandidates())
            {
                var found = TryCandidate(candidate);
                if (found != null) return found;
            }

            foreach (var candidate in RegistryCandidates())
            {
                var found = TryCandidate(candidate);
                if (found != null) return found;
            }
        }

        foreach (var candidate in CommonFolderCandidates())
        {
            var found = TryCandidate(candidate);
            if (found != null) return found;
        }

        return new Discovery(
            null, false, "automatic detection", null, null, null, false,
            "Raw Accel settings.json was not found. Start the Raw Accel UI or import settings.json manually.");
    }

    static Discovery? TryCandidate(Candidate candidate)
    {
        try
        {
            string full = SafeFullPath(candidate.Path);
            if (!File.Exists(full) || !string.Equals(Path.GetFileName(full), SettingsFileName, StringComparison.OrdinalIgnoreCase))
                return null;
            return new Discovery(
                full, true, candidate.Source, candidate.ProcessId, candidate.ProcessName,
                candidate.ExecutablePath, false, "Raw Accel settings file found.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))); }
        catch { return path.Trim().Trim('"'); }
    }

    static List<Candidate> RunningProcessCandidates()
    {
        var candidates = new List<Candidate>();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return candidates; }

        foreach (var process in processes)
        {
            try
            {
                string processName = process.ProcessName;
                if (!processName.Contains("rawaccel", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? executable = null;
                try { executable = process.MainModule?.FileName; }
                catch { /* PID is still useful diagnostic context if the executable path is protected. */ }
                if (string.IsNullOrWhiteSpace(executable))
                    continue;

                string? directory = Path.GetDirectoryName(executable);
                if (string.IsNullOrWhiteSpace(directory))
                    continue;

                candidates.Add(new Candidate(
                    Path.Combine(directory, SettingsFileName),
                    "running Raw Accel process",
                    process.Id,
                    processName,
                    executable));
            }
            catch
            {
                // Processes can exit or become inaccessible while they are being enumerated.
            }
            finally
            {
                process.Dispose();
            }
        }
        return candidates;
    }

    [SupportedOSPlatform("windows")]
    static List<Candidate> RegistryCandidates()
    {
        var candidates = new List<Candidate>();
        string[] uninstallPaths =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        };
        RegistryHive[] hives = { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
        RegistryView[] views = { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        foreach (var view in views)
        foreach (var uninstallPath in uninstallPaths)
        {
            RegistryKey? baseKey = null;
            RegistryKey? root = null;
            try
            {
                baseKey = RegistryKey.OpenBaseKey(hive, view);
                root = baseKey.OpenSubKey(uninstallPath);
                if (root == null) continue;

                foreach (string subName in root.GetSubKeyNames())
                {
                    using var app = root.OpenSubKey(subName);
                    if (app == null) continue;
                    string displayName = app.GetValue("DisplayName") as string ?? "";
                    if (!displayName.Contains("raw accel", StringComparison.OrdinalIgnoreCase)
                        && !displayName.Replace(" ", "", StringComparison.OrdinalIgnoreCase)
                            .Contains("rawaccel", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string? install = app.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(install))
                        candidates.Add(new Candidate(Path.Combine(install, SettingsFileName), "Windows uninstall registry"));

                    string? icon = app.GetValue("DisplayIcon") as string;
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        icon = icon.Trim().Trim('"');
                        int comma = icon.LastIndexOf(',');
                        if (comma > 0 && int.TryParse(icon[(comma + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                            icon = icon[..comma];
                        if (Path.HasExtension(icon))
                            candidates.Add(new Candidate(Path.Combine(Path.GetDirectoryName(icon) ?? "", SettingsFileName), "Windows uninstall registry"));
                    }
                }
            }
            catch
            {
                // Some registry hives/views are absent or restricted. Continue with the remaining sources.
            }
            finally
            {
                root?.Dispose();
                baseKey?.Dispose();
            }
        }
        return candidates;
    }

    static IEnumerable<Candidate> CommonFolderCandidates()
    {
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetEnvironmentVariable("ProgramFiles") ?? "",
            Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? "",
            Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "",
            Environment.GetEnvironmentVariable("APPDATA") ?? "",
        };
        string[] folders = { "Raw Accel", "RawAccel", "Raw Accel Driver", "RawAccelDriver", "RawAccel" };

        foreach (string root in roots.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (string folder in folders)
            yield return new Candidate(Path.Combine(root, folder, SettingsFileName), "common install/application-data folder");
    }

    static Profile ReadProfile(JsonElement profile)
    {
        JsonElement speed = Get(profile, "Input speed calculation parameters");
        JsonElement domain = Get(profile, "Stretches domain for horizontal vs vertical inputs");
        JsonElement range = Get(profile, "Stretches accel range for horizontal vs vertical inputs");

        return new Profile(
            Text(Get(profile, "name")) ?? "(unnamed profile)",
            ReadAxis(Get(profile, "Whole or horizontal accel parameters")),
            ReadAxis(Get(profile, "Vertical accel parameters")),
            Number(Get(profile, "Output DPI")),
            Number(Get(profile, "Y/X output DPI ratio (vertical sens multiplier)")),
            Number(Get(profile, "L/R output DPI ratio (left sens multiplier)")),
            Number(Get(profile, "U/D output DPI ratio (up sens multiplier)")),
            Number(Get(domain, "x"), 1.0),
            Number(Get(domain, "y"), 1.0),
            Number(Get(range, "x"), 1.0),
            Number(Get(range, "y"), 1.0),
            NullableBool(Get(speed, "Whole/combined accel (set false for 'by component' mode)")),
            Number(Get(speed, "lpNorm"), 2.0),
            Number(Get(speed, "Time in ms after which an input is weighted at half its original value.")),
            Number(Get(speed, "Time in ms after which scale is weighted at half its original value.")),
            Number(Get(speed, "Time in ms after which an output is weighted at half its original value.")),
            Number(Get(profile, "Degrees of rotation")),
            Number(Get(profile, "Degrees of angle snapping")),
            Number(Get(profile, "Input Speed Cap")));
    }

    static Axis ReadAxis(JsonElement section)
    {
        JsonElement jump = Get(section, "Cap / Jump");
        JsonElement data = Get(section, "data");
        return new Axis(
            Text(Get(section, "mode")),
            NullableBool(Get(section, "Gain / Velocity")),
            Text(Get(section, "Cap mode")),
            Number(Get(section, "inputOffset")),
            Number(Get(section, "outputOffset")),
            Number(Get(jump, "x")),
            Number(Get(jump, "y")),
            Number(Get(section, "smooth")),
            Number(Get(section, "acceleration")),
            Number(Get(section, "decayRate")),
            Number(Get(section, "gamma")),
            Number(Get(section, "motivity")),
            Number(Get(section, "exponentClassic")),
            Number(Get(section, "scale")),
            Number(Get(section, "exponentPower")),
            Number(Get(section, "limit")),
            Number(Get(section, "syncSpeed")),
            data.ValueKind == JsonValueKind.Array ? data.GetArrayLength() : null);
    }

    static Device ReadDevice(JsonElement device)
    {
        JsonElement config = Get(device, "config");
        return new Device(
            Text(Get(device, "name")),
            Text(Get(device, "id")),
            Text(Get(device, "profile")),
            NullableBool(Get(config, "disable")),
            Number(Get(config, "DPI (normalizes input speed unit: counts/ms -> in/s)")),
            Number(Get(config, "Polling rate Hz (keep at 0 for automatic adjustment)")),
            NullableBool(Get(config, "Use constant time interval based on polling rate")) ?? false,
            Number(Get(config, "minimumTime"), 0.0625),
            Number(Get(config, "maximumTime"), 100.0),
            NullableBool(Get(config, "setExtraInfo")));
    }

    static State Empty(Discovery discovery, string status) =>
        new(discovery, status, null, null, null, null, null,
            Array.Empty<Profile>(), Array.Empty<Device>(), null);

    static JsonElement Get(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object) return default;
        if (value.TryGetProperty(name, out var exact)) return exact;
        foreach (var property in value.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return default;
    }

    static string? Text(JsonElement value) =>
        value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : value.ToString();

    static double? Number(JsonElement value, double? fallback = null)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            return number;
        return fallback;
    }

    static bool? NullableBool(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number != 0;
        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out bool parsed)) return parsed;
        return null;
    }
}

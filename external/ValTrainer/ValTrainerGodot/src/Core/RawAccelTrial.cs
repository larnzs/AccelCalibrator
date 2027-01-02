using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValTrainer.Core;

/// <summary>One approved edit at a time. Keep the original bytes across restarts and repeated candidates.</summary>
internal sealed class RawAccelTrial
{
    internal sealed record Field(string Label, string Section, string Key, double Value, bool JumpPoint=false);
    internal string FilePath { get; }
    internal string ProfileName { get; }
    internal List<Field> Fields { get; } = new();
    readonly byte[] current;
    readonly byte[] original;
    readonly bool pending;
    readonly string journal;
    static readonly SemaphoreSlim Gate = new(1);
    sealed record Backup(byte[] Original, string AppliedHash, string Profile);
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal string? NearbyWriter()
    {
        string path = Path.Combine(Path.GetDirectoryName(FilePath)!, "writer.exe");
        var candidate = new FileInfo(path);
        return candidate.Exists && candidate.LinkTarget == null ? path : null;
    }

    internal bool Pending => pending;
    internal string OriginalHash => Hash(original);
    internal string CurrentHash => Hash(current);
    internal bool Unchanged() => Read(FilePath).SequenceEqual(current);
    internal byte[] Snapshot() => current.ToArray();
    static byte[] Read(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null || file.Length > 24 * 1024 * 1024)
            throw new InvalidDataException("Use a regular settings file.");
        return File.ReadAllBytes(path);
    }
    static JsonObject Parse(byte[] bytes) =>
        JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'),
            new JsonNodeOptions { PropertyNameCaseInsensitive = true })?.AsObject()
            ?? throw new InvalidDataException("Invalid Raw Accel settings.");
    JsonObject Profile(JsonObject root) =>
        root["profiles"]!.AsArray().OfType<JsonObject>().Single(p =>
            string.Equals(p["name"]?.GetValue<string>(), ProfileName, StringComparison.OrdinalIgnoreCase));

    internal RawAccelTrial(string path, string profile)
    {
        FilePath = Path.GetFullPath(path);
        if (!Path.GetFileName(FilePath).Equals("settings.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select Raw Accel's settings.json in Settings.");
        journal = FilePath + ".valtrainer-backup";
        ProfileName = profile;
        original = current = Read(FilePath);
        if (File.Exists(journal))
        {
            var backup = JsonSerializer.Deserialize<Backup>(Read(journal)) ?? throw new InvalidDataException("Invalid trial backup.");
            if (backup.AppliedHash != Hash(current) || backup.Profile != profile)
                throw new IOException("External change or different profile. Review " + journal + " before continuing.");
            original = backup.Original;
            pending = true;
        }

        var p = Profile(Parse(current));
        var selected = RawAccelSettingsService.ParseProfiles(Encoding.UTF8.GetString(current).TrimStart('\uFEFF'))
            .Single(x => x.Name == profile);
        void Add(string label, string section, string key)
        {
            var node = (section == "" ? p : p[section])?[key];
            if (node != null && double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double n) && double.IsFinite(n)) Fields.Add(new(label, section, key, n));
        }
        void Curve(string axis, string section, RawAccelSettingsService.Axis a)
        {
            if (string.Equals(a.Mode,"jump",StringComparison.OrdinalIgnoreCase))
            {
                if(a.JumpInput is double x) Fields.Add(new(axis+" · Jump Input",section,"x",x,true));
                if(a.JumpOutput is double y) Fields.Add(new(axis+" · Jump Output",section,"y",y,true));
                Add(axis+" · smooth",section,"smooth");
            }
            else if (string.Equals(a.Mode, "synchronous", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var key in new[] { "syncSpeed", "motivity", "gamma", "smooth" })
                    Add(axis + " · " + key, section, key);
            }
            else return;
            if (a.GainEnabled is bool gain)
                Fields.Add(new(axis + " · Gain (0/1)", section, "Gain / Velocity", gain ? 1 : 0));
        }
        bool whole = selected.CombinedInput ?? true;
        Curve(whole ? "Whole" : "X", "Whole or horizontal accel parameters", selected.Horizontal);
        if (!whole) Curve("Y", "Vertical accel parameters", selected.Vertical);
        // The 1.7 JSON stores the driver's global sensitivity as Output DPI.
        if (selected.OutputDpi is double dpi && double.IsFinite(dpi))
            Fields.Add(new(ValTrainer.Modes.JumpCalibration.IsJump(selected) ? ValTrainer.Modes.JumpCalibration.Minimum : "Sensitivity multiplier (×)", "", "Output DPI", dpi / 1000.0));
        foreach (string axis in new[] { "x", "y" })
        {
            Add("Domain " + axis, "Stretches domain for horizontal vs vertical inputs", axis);
            Add("Range " + axis, "Stretches accel range for horizontal vs vertical inputs", axis);
        }
        Add("Y/X vertical sensitivity", "", "Y/X output DPI ratio (vertical sens multiplier)");
        Add("L/R left sensitivity", "", "L/R output DPI ratio (left sens multiplier)");
        Add("U/D up sensitivity", "", "U/D output DPI ratio (up sens multiplier)");
        Add("Speed cap", "", "Input Speed Cap");
        Add("Rotation", "", "Degrees of rotation");
        Add("Angle snapping", "", "Degrees of angle snapping");
        Add("Input half-life (ms)", "Input speed calculation parameters", "Time in ms after which an input is weighted at half its original value.");
        Add("Scale half-life (ms)", "Input speed calculation parameters", "Time in ms after which scale is weighted at half its original value.");
        Add("Output half-life (ms)", "Input speed calculation parameters", "Time in ms after which an output is weighted at half its original value.");
        if (whole) Add("Lp norm", "Input speed calculation parameters", "lpNorm");
    }

    internal byte[] Preview(Field field, double value)
        => PreviewMany(new[] { (field, value) });

    internal byte[] PreviewMany(IEnumerable<(Field Field, double Value)> changes)
    {
        var root = Parse(current);
        var profile = Profile(root);
        foreach (var (field, value) in changes) SetValue(profile, field, value);
        return JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
    }

    void SetValue(JsonObject profile, Field field, double value)
    {
        if (!Fields.Contains(field) || !double.IsFinite(value) || value == field.Value ||
            !(field.Key switch
            {
                "Gain / Velocity" => value is 0 or 1,
                "smooth" => value is >= 0 and <= 1,
                "motivity" => value > 1,
                "Output DPI" => value > 0 && double.IsFinite(value * 1000),
                "Degrees of angle snapping" => value is >= 0 and <= 45,
                "Degrees of rotation" => Math.Abs(value) <= 360,
                "lpNorm" => value is >= 1 and <= 16,
                "Input Speed Cap" => value >= 0,
                _ => field.Label.Contains("half-life") || field.Label.StartsWith("Range ", StringComparison.Ordinal) ? value >= 0 : value > 0
            })) throw new ArgumentException("Enter a different valid value for " + field.Label);
        var parent = field.Section == "" ? profile : profile[field.Section]!.AsObject();
        if(field.JumpPoint) parent=parent["Cap / Jump"]!.AsObject();
        if (field.Key == "Gain / Velocity") parent[field.Key] = value == 1;
        else parent[field.Key] = field.Key == "Output DPI" ? value * 1000.0 : value;
    }

    static void Replace(string path, byte[] contents, bool overwrite)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(contents);
                file.Flush(true);
            }
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    internal async Task Apply(byte[]? candidate, Func<string, Task<bool>> activate)
    {
        if (!await Gate.WaitAsync(0)) throw new IOException("Wait for Raw Accel writer to finish.");
        try
        {
            if (candidate == null && !pending) throw new IOException("No trial to restore.");
            byte[] next = candidate ?? original;
            if (!Read(FilePath).SequenceEqual(current) || File.Exists(journal) != pending)
                throw new IOException("Settings changed. Reload before editing.");
            var previous = pending ? Read(journal) : null;
            Replace(journal, JsonSerializer.SerializeToUtf8Bytes(new Backup(original, Hash(next), ProfileName)), pending);
            bool replaced = false;
            try
            {
                Replace(FilePath, next, true);
                replaced = true;
                if (!await activate(FilePath)) throw new IOException("Raw Accel writer rejected the change.");
                if (!Read(FilePath).SequenceEqual(next)) throw new IOException("Settings changed during activation.");
            }
            catch
            {
                if (replaced)
                {
                    if (!Read(FilePath).SequenceEqual(next))
                        throw new IOException("External edit detected. Check the driver and backup at " + journal);
                    Replace(FilePath, current, true);
                }
                if (previous == null) File.Delete(journal);
                else Replace(journal, previous, true);
                throw;
            }
            if (candidate == null) File.Delete(journal);
        }
        finally { Gate.Release(); }
    }

    internal static async Task<bool> Activate(string writer, string settings)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(writer)
            || !Path.GetFileName(writer).Equals("writer.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose Raw Accel writer.exe on Windows.");
        using var process = Process.Start(new ProcessStartInfo(writer)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(writer)!,
            ArgumentList = { settings }
        }) ?? throw new IOException("Cannot start Raw Accel writer.");
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }
}

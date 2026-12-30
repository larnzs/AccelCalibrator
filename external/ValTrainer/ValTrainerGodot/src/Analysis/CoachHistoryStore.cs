using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Analysis;

/// <summary>Permanent point-in-time snapshot of the Coach profile after a run-history revision.</summary>
public sealed class CoachHistorySnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public string SnapshotId { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; }
    public DateTime LatestRunWhen { get; set; }
    public string LatestRunMode { get; set; } = "";
    public int RunCount { get; set; }
    public int RunsAnalyzed { get; set; }
    public float CurrentSensitivity { get; set; }
    public int Dpi { get; set; }
    public int PollingHz { get; set; }
    public float OverallTier { get; set; } = -1;
    public float OverallConfidence { get; set; }
    public int ActiveIssueCount { get; set; }
    public List<CoachSkillSnapshot> Skills { get; set; } = new();
}

public sealed class CoachSkillSnapshot
{
    public Skill Skill { get; set; }
    public float Tier { get; set; } = -1;
    public float Confidence { get; set; }
    public int Samples { get; set; }
    public string Headline { get; set; } = "";
}

/// <summary>
/// Append-only Coach history. A snapshot is written when the underlying saved run history or sensitivity setup changes.
/// No automatic pruning: this powers long-term rank / skill progression views.
/// </summary>
public static class CoachHistoryStore
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    static readonly object Gate = new();
    public static string Dir => Paths.DataSubDir("telemetry/coach-history");

    public static int Count
    {
        get
        {
            try { return Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.coach.json", SearchOption.TopDirectoryOnly).Length : 0; }
            catch { return 0; }
        }
    }

    static string Id(int runCount, DateTime latestWhen, string latestMode, float sensitivity, int dpi, int pollingHz) 
    {
        string key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{runCount}|{latestWhen.Ticks}|{latestMode}|{sensitivity:0.000000}|{dpi}|{pollingHz}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    public static bool SaveIfNew(
        SkillProfile profile, int runCount, DateTime latestRunWhen, string latestRunMode,
        float sensitivity, int dpi, int pollingHz, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (runCount <= 0) return false;

        var item = new CoachHistorySnapshot
        {
            SnapshotId = Id(runCount, latestRunWhen, latestRunMode, sensitivity, dpi, pollingHz),
            CapturedAtUtc = DateTime.UtcNow,
            LatestRunWhen = latestRunWhen,
            LatestRunMode = latestRunMode,
            RunCount = runCount,
            RunsAnalyzed = profile.RunsAnalyzed,
            CurrentSensitivity = sensitivity,
            Dpi = dpi,
            PollingHz = pollingHz,
            OverallTier = profile.OverallTier,
            OverallConfidence = profile.OverallConfidence,
            ActiveIssueCount = profile.Problems.Count,
            Skills = profile.Skills.Select(s => new CoachSkillSnapshot
            {
                Skill = s.Skill,
                Tier = s.Tier,
                Confidence = s.Confidence,
                Samples = s.Samples,
                Headline = s.Headline,
            }).ToList(),
        };

        lock (Gate)
        {
            string dir = directory ?? Dir;
            string path = Path.Combine(dir, item.SnapshotId + ".coach.json");
            if (File.Exists(path)) return false;
            string temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(temporary, JsonSerializer.Serialize(item, Json), new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(path)) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                Log.Error($"[coach-history] could not save snapshot: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Loads only the newest snapshots for the Coach overview graph; older snapshots remain in the archive.</summary>
    public static IReadOnlyList<CoachHistorySnapshot> LoadRecent(int maximum = 24, string? directory = null)
    {
        string dir = directory ?? Dir;
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<CoachHistorySnapshot>();
            var files = Directory.GetFiles(dir, "*.coach.json", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc).Take(Math.Clamp(maximum, 1, 200)).ToList();
            var items = new List<CoachHistorySnapshot>();
            foreach (string file in files)
            {
                try
                {
                    var value = JsonSerializer.Deserialize<CoachHistorySnapshot>(File.ReadAllText(file), Json);
                    if (value is { SchemaVersion: 1 }) items.Add(value);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Error($"[coach-history] skipped unreadable snapshot {Path.GetFileName(file)}: {ex.Message}");
                }
            }
            return items.OrderBy(x => x.LatestRunWhen).ThenBy(x => x.RunCount).ThenBy(x => x.CapturedAtUtc).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[coach-history] could not read recent snapshots: {ex.Message}");
            return Array.Empty<CoachHistorySnapshot>();
        }
    }

    public static IReadOnlyList<CoachHistorySnapshot> LoadAll(string? directory = null)
    {
        string dir = directory ?? Dir;
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<CoachHistorySnapshot>();
            var items = new List<CoachHistorySnapshot>();
            foreach (string file in Directory.GetFiles(dir, "*.coach.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var value = JsonSerializer.Deserialize<CoachHistorySnapshot>(File.ReadAllText(file), Json);
                    if (value is { SchemaVersion: 1 }) items.Add(value);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Error($"[coach-history] skipped unreadable snapshot {Path.GetFileName(file)}: {ex.Message}");
                }
            }
            return items.OrderBy(x => x.LatestRunWhen).ThenBy(x => x.RunCount).ThenBy(x => x.CapturedAtUtc).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[coach-history] could not list history: {ex.Message}");
            return Array.Empty<CoachHistorySnapshot>();
        }
    }
}

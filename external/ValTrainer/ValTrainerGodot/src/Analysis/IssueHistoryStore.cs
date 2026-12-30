using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Analysis;

/// <summary>A durable, compact record of one run's issue moments, linked to the exact Replay timeline.</summary>
public sealed class IssueRunArchive
{
    public int SchemaVersion { get; set; } = 1;
    public string SessionId { get; set; } = "";
    public string Mode { get; set; } = "";
    public int Tier { get; set; }
    public DateTime When { get; set; }
    public float Sens { get; set; }
    public int Dpi { get; set; }
    public string Weapon { get; set; } = "";
    public string Map { get; set; } = "";
    public float Duration { get; set; }
    public string ReplayFile { get; set; } = "";
    public string MetricsFile { get; set; } = "";
    public List<IssueMomentArchive> Moments { get; set; } = new();
}

/// <summary>One issue in the run timeline. Times are seconds from run start and match the .vtt replay clock.</summary>
public sealed class IssueMomentArchive
{
    public string Code { get; set; } = "";
    public string Label { get; set; } = "";
    public float T0 { get; set; }
    public float T1 { get; set; }
    public int Trial { get; set; } = -1;
}

/// <summary>
/// Permanent issue-history sidecars. One small JSON file per recorded run; no count / age pruning.
/// The .vtt remains the source of truth for full frame data, while this index makes the issue history fast to browse.
/// </summary>
public static class IssueHistoryStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };
    static readonly object Gate = new();
    static readonly HashSet<string> PlainEvents = new(StringComparer.Ordinal)
    {
        "MISS", "KILL", "DEATH",
    };

    public static string Dir => Paths.DataSubDir("telemetry/issues");

    public static bool IsIssueCode(string code) =>
        !string.IsNullOrWhiteSpace(code) && !PlainEvents.Contains(code);

    public static string StableSessionId(string sessionId, string replayFile)
    {
        if (!string.IsNullOrWhiteSpace(sessionId)) return SafeId(sessionId);
        string source = Path.GetFullPath(replayFile).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(source));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    static string SafeId(string value)
    {
        var safe = new string(value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (safe.Length > 64) safe = safe[..64];
        return safe.Length > 0 ? safe : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16)).ToLowerInvariant();
    }

    public static string FileFor(string sessionId, string? directory = null) =>
        Path.Combine(directory ?? Dir, SafeId(sessionId) + ".issues.json");

    public static bool Save(RunTelemetry run, RunInsights insights, string replayFile, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(insights);
        if (string.IsNullOrWhiteSpace(replayFile) || !File.Exists(replayFile)) return false;

        string sessionId = StableSessionId(run.SessionId, replayFile);
        var archive = new IssueRunArchive
        {
            SessionId = sessionId,
            Mode = run.Mode,
            Tier = run.Tier,
            When = run.When,
            Sens = run.Sens,
            Dpi = run.Dpi,
            Weapon = run.Weapon,
            Map = run.Map,
            Duration = run.Duration,
            ReplayFile = Path.GetFullPath(replayFile),
            MetricsFile = RunMetricsStore.FileFor(replayFile),
            Moments = insights.Moments
                .Where(m => IsIssueCode(m.Code) && float.IsFinite(m.T0) && float.IsFinite(m.T1))
                .Select(m => new IssueMomentArchive
                {
                    Code = m.Code,
                    Label = m.Label,
                    T0 = m.T0,
                    T1 = m.T1,
                    Trial = m.Trial,
                })
                .ToList(),
        };
        return SaveArchive(archive, directory);
    }

    static bool SaveArchive(IssueRunArchive archive, string? directory)
    {
        string dir = directory ?? Dir;
        string path = FileFor(archive.SessionId, dir);
        string temporary = path + ".tmp";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(temporary, JsonSerializer.Serialize(archive, Json), new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                Log.Error($"[issues] could not save issue history for {archive.SessionId}: {ex.Message}");
                return false;
            }
        }
    }

    public static IReadOnlyList<IssueRunArchive> LoadAll(string? directory = null)
    {
        string dir = directory ?? Dir;
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<IssueRunArchive>();
            var result = new List<IssueRunArchive>();
            foreach (string file in Directory.GetFiles(dir, "*.issues.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<IssueRunArchive>(File.ReadAllText(file), Json);
                    if (item != null && item.SchemaVersion == 1 && item.Moments != null)
                    {
                        item.Moments = item.Moments.Where(m => IsIssueCode(m.Code)
                            && float.IsFinite(m.T0) && float.IsFinite(m.T1)).ToList();
                        result.Add(item);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Error($"[issues] skipped unreadable archive {Path.GetFileName(file)}: {ex.Message}");
                }
            }
            return result.OrderByDescending(x => x.When).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[issues] could not list issue history: {ex.Message}");
            return Array.Empty<IssueRunArchive>();
        }
    }

    /// <summary>
    /// Backfills the issue index for every legacy .vtt replay that predates issue-history sidecars.
    /// Runs on a worker thread; it never deletes or rewrites Replay files.
    /// </summary>
    public static int BackfillAll()
    {
        int added = 0;
        foreach (string file in RunTelemetry.ReplayFiles())
        {
            try
            {
                var header = RunTelemetry.ReadHeader(file);
                if (header == null) continue;
                string id = StableSessionId(header.SessionId, file);
                bool needsIssueIndex = !File.Exists(FileFor(id));
                bool needsMetricReport = RunMetricsStore.Load(file) == null;
                if (!needsIssueIndex && !needsMetricReport) continue;

                var run = RunTelemetry.Load(file);
                if (run == null) continue;
                run.SessionId = id;
                run.SourceFile = file;
                var insights = RunInsights.Build(run);
                if (needsIssueIndex && Save(run, insights, file)) added++;
                // Earlier releases saved the issue index before the full metrics sidecar existed; backfill both independently.
                if (needsMetricReport)
                {
                    var metrics = RunMetricsStore.Build(run, insights, file);
                    RunMetricsStore.Save(metrics, file);
                }
            }
            catch (Exception ex)
            {
                Log.Error($"[issues] backfill skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return added;
    }
}

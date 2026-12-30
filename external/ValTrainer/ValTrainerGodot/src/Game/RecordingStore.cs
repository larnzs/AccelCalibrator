using System.Globalization;
using System.Text.Json;
using ValTrainer.Analysis;
using ValTrainer.Core;

namespace ValTrainer.Game;

/// <summary>
/// Non-destructive index of Rewind recordings. The old implementation removed older / no-longer-active issue examples;
/// that is no longer allowed because Coach and Issues history must stay connected to every Replay.
/// The method keeps its old name for compatibility but now only indexes available recordings and never deletes files.
/// </summary>
public static class RecordingStore
{
    public const int KeepRecent = int.MaxValue, KeepPerProblem = int.MaxValue, MaxAgeDays = int.MaxValue;
    const int MaxAnalysedPerPass = 100; // bounded indexing work; never a deletion limit.
    static readonly HashSet<string> EventCodes = new() { "KILL", "DEATH", "MISS" };
    static readonly object gate = new();

    sealed class Index
    {
        public Dictionary<string, string[]> Runs { get; set; } = new();
    }

    public static string Dir => RunTelemetry.Dir;
    static string IndexFile(string dir) => Path.Combine(dir, "recordings.json");

    /// <summary>Indexes missing recordings without pruning them. Never throws.</summary>
    public static void Maintain(IEnumerable<string> activeProblems, string? dir = null)
    {
        dir ??= Dir;
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                _ = activeProblems; // retained for compatibility; active Issues no longer decide which Replays survive.
                var idx = LoadIndex(dir);
                var files = Directory.GetFiles(dir, "*.vtt").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();
                int analysed = 0;
                foreach (string file in files)
                {
                    string name = Path.GetFileName(file);
                    if (idx.Runs.ContainsKey(name)) continue;
                    if (Codes(idx, file, ref analysed) == null && analysed >= MaxAnalysedPerPass) break;
                }
                SaveIndex(dir, idx);
            }
            catch (Exception e) { Log.Error($"[recordings] indexing failed: {e.Message}"); }
        }
    }

    /// <summary>Kept runs known (from the index) to show problem <paramref name="code"/>, newest first — the examples
    /// kept for "Show me" beyond the most recent runs.</summary>
    public static List<string> FilesShowing(string code, string? dir = null)
    {
        dir ??= Dir;
        lock (gate)
        {
            try
            {
                return LoadIndex(dir).Runs.Where(r => r.Value.Contains(code)).Select(r => Path.Combine(dir, r.Key))
                    .Where(File.Exists).OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();
            }
            catch { return new List<string>(); }
        }
    }

    /// <summary>Number of recorded runs and their total size on disk (runs + 3D sidecars).</summary>
    public static (int Runs, long Bytes) Usage(string? dir = null)
    {
        dir ??= Dir;
        try
        {
            if (!Directory.Exists(dir)) return (0, 0);
            var di = new DirectoryInfo(dir);
            long bytes = di.GetFiles("*.vtt").Sum(f => f.Length) + di.GetFiles("*.vtr").Sum(f => f.Length);
            return (di.GetFiles("*.vtt").Length, bytes);
        }
        catch { return (0, 0); }
    }

    /// <summary>Explicit player action: deletes .vtt / .vtr Replay data. Coach and Issues history sidecars are not silently pruned.</summary>
    public static void DeleteAll(string? dir = null)
    {
        dir ??= Dir;
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, "*.vtt")) Delete(f);
                foreach (var f in Directory.GetFiles(dir, "*.vtr")) TryDelete(f);
                TryDelete(IndexFile(dir));
                Log.Info("[recordings] all run recordings deleted by the player");
            }
            catch (Exception e) { Log.Error($"[recordings] delete all failed: {e.Message}"); }
        }
    }

    /// <summary>Coach problem codes this run shows (cached); null when the run couldn't be analysed this pass.</summary>
    static string[]? Codes(Index idx, string file, ref int analysed)
    {
        string name = Path.GetFileName(file);
        if (idx.Runs.TryGetValue(name, out var c)) return c;
        if (analysed >= MaxAnalysedPerPass) return null;
        analysed++;
        string[] codes = Array.Empty<string>();
        try
        {
            if (RunTelemetry.Load(file) is { } run)
                codes = RunInsights.Build(run).Moments.Select(m => m.Code).Where(x => !EventCodes.Contains(x)).Distinct().ToArray();
        }
        catch { }
        idx.Runs[name] = codes;
        return codes;
    }

    /// <summary>When the run was recorded: from the timestamp prefix of the file name, else the file time.</summary>
    static DateTime When(string file)
    {
        var n = Path.GetFileName(file);
        if (n.Length >= 15 && DateTime.TryParseExact(n[..15], "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return t;
        try { return File.GetLastWriteTime(file); } catch { return DateTime.Now; }
    }

    static void Delete(string vtt)
    {
        TryDelete(vtt);
        TryDelete(Replay.ReplayFile.SidecarOf(vtt));
    }

    static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    static Index LoadIndex(string dir)
    {
        try
        {
            var f = IndexFile(dir);
            if (File.Exists(f)) return JsonSerializer.Deserialize<Index>(File.ReadAllText(f)) ?? new Index();
        }
        catch { }
        return new Index();
    }

    static void SaveIndex(string dir, Index idx)
    {
        // tmp + swap (not Paths.TryWriteAllText: a failure here mustn't show up as a stats-save warning)
        string f = IndexFile(dir), tmp = f + ".tmp";
        try { File.WriteAllText(tmp, JsonSerializer.Serialize(idx)); File.Move(tmp, f, overwrite: true); }
        catch { TryDelete(tmp); }
    }
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ValTrainer.Analysis;

/// <summary>
/// Pair-aware persistence helpers for compressed session telemetry and its analysis sidecar.
/// A report without its original telemetry is never considered a complete exportable session.
/// </summary>
public static class NativeSessionArtifactStore
{
    const string SessionSuffix = ".json.gz";
    const string ReportSuffix = ".analysis.json";

    public static string ReportPathFor(string telemetryPath) =>
        telemetryPath.EndsWith(SessionSuffix, StringComparison.OrdinalIgnoreCase)
            ? telemetryPath[..^SessionSuffix.Length] + ReportSuffix
            : telemetryPath + ReportSuffix;

    public static string TelemetryPathFor(string reportPath) =>
        reportPath.EndsWith(ReportSuffix, StringComparison.OrdinalIgnoreCase)
            ? reportPath[..^ReportSuffix.Length] + SessionSuffix
            : "";

    public static bool HasCompletePair(string reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath) || !reportPath.EndsWith(ReportSuffix, StringComparison.OrdinalIgnoreCase))
            return false;
        string telemetryPath = TelemetryPathFor(reportPath);
        return File.Exists(reportPath) && !string.IsNullOrEmpty(telemetryPath) && File.Exists(telemetryPath);
    }

    public static bool SaveCompressedSession(string telemetryPath, byte[] payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryPath);
        ArgumentNullException.ThrowIfNull(payload);
        string temporary = telemetryPath + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(stream, CompressionLevel.Fastest))
                gzip.Write(payload, 0, payload.Length);
            File.Move(temporary, telemetryPath, overwrite: true);
            return true;
        }
        catch
        {
            TryDelete(temporary);
            return false;
        }
    }

    public static bool SaveReport(string reportPath, string reportJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(reportJson);
        string temporary = reportPath + ".tmp";
        try
        {
            File.WriteAllText(temporary, reportJson, new UTF8Encoding(false));
            File.Move(temporary, reportPath, overwrite: true);
            return true;
        }
        catch
        {
            TryDelete(temporary);
            return false;
        }
    }

    public static T? ReadReport<T>(string reportPath, JsonSerializerOptions? options = null)
    {
        if (!File.Exists(reportPath)) return default;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(reportPath), options);
    }

    public static byte[] ReadCompressedSession(string telemetryPath)
    {
        using var source = File.OpenRead(telemetryPath);
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        using var payload = new MemoryStream();
        gzip.CopyTo(payload);
        return payload.ToArray();
    }

    /// <summary>
    /// Keeps the newest telemetry files and deletes their sidecars together.
    /// Also removes orphan sidecars left by older versions of the application.
    /// Returns the number of files deleted.
    /// </summary>
    public static int Prune(string directory, int keep)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
        keep = Math.Max(0, keep);
        int deleted = 0;

        string[] telemetryFiles;
        try
        {
            telemetryFiles = Directory.GetFiles(directory, "*" + SessionSuffix)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToArray();
        }
        catch
        {
            return 0;
        }

        foreach (string telemetryPath in telemetryFiles.Skip(keep))
        {
            if (TryDelete(telemetryPath)) deleted++;
            string reportPath = ReportPathFor(telemetryPath);
            if (TryDelete(reportPath)) deleted++;
        }

        // Clean up any orphaned reports, including leftovers from versions where pruning
        // deleted only the .json.gz file.
        try
        {
            foreach (string reportPath in Directory.GetFiles(directory, "*" + ReportSuffix))
            {
                if (!File.Exists(TelemetryPathFor(reportPath)) && TryDelete(reportPath))
                    deleted++;
            }
        }
        catch { }

        return deleted;
    }

    /// <summary>Creates a ZIP containing both analysis.json and the original session.json.gz.</summary>
    public static bool ExportBundle(string reportPath, string destinationPath)
    {
        if (!HasCompletePair(reportPath) || string.IsNullOrWhiteSpace(destinationPath))
            return false;

        string telemetryPath = TelemetryPathFor(reportPath);
        string temporary = destinationPath + ".tmp";
        try
        {
            TryDelete(temporary);
            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var reportEntry = archive.CreateEntry("analysis.json", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(reportEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(File.ReadAllText(reportPath));

                var telemetryEntry = archive.CreateEntry("session.json.gz", CompressionLevel.Optimal);
                using var source = File.OpenRead(telemetryPath);
                using var target = telemetryEntry.Open();
                source.CopyTo(target);
            }

            File.Move(temporary, destinationPath, overwrite: true);
            return true;
        }
        catch
        {
            TryDelete(temporary);
            return false;
        }
    }

    static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

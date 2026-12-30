using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ValTrainer.Analysis;
using ValTrainer.Game;

int failures = 0;
void Check(string name, bool pass)
{
    Console.WriteLine($"[native-analysis-check] {(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures++;
}

var constant = Enumerable.Range(0, 50)
    .Select(i => new NativeResponseObservation(100.0 * Math.Pow(1.06, i), 1.0))
    .ToArray();
var constantResult = NativeSessionAnalysisMath.FitResponse(constant);
Check("constant response model is sufficient and selected",
    constantResult.Sufficient && constantResult.PreferredModel == "constant");

var smooth = Enumerable.Range(0, 50)
    .Select(i =>
    {
        double speed = 80.0 * Math.Pow(1.075, i);
        double gain = 0.85 + 0.025 * Math.Log(speed);
        return new NativeResponseObservation(speed, gain);
    })
    .ToArray();
var smoothResult = NativeSessionAnalysisMath.FitResponse(smooth);
Check("smooth log-speed trend is detected when supported",
    smoothResult.Sufficient && smoothResult.PreferredModel == "smooth_log_speed_trend");

var lowCoverage = Enumerable.Range(0, 8)
    .Select(i => new NativeResponseObservation(100 + i, 1.0))
    .ToArray();
Check("insufficient coverage is not promoted to a model",
    !NativeSessionAnalysisMath.FitResponse(lowCoverage).Sufficient);

double? correlation = NativeSessionAnalysisMath.Pearson(
    new double[] { 1, 2, 3, 4, 5 }, new double[] { 2, 4, 6, 8, 10 });
Check("Pearson correlation handles aligned streams", correlation is > 0.999 and <= 1.0);

Check("camera zoom sensitivity follows multiplier / zoom",
    Math.Abs(NativeSessionAnalysisMath.ExpectedDegreesPerCount(2, 1, 2) - 0.07) < 1e-9);
Check("yaw angle wrap handles crossing +180 degrees",
    Math.Abs(NativeSessionAnalysisMath.WrapDegrees(181) + 179) < 1e-9);

// Block is the experimental unit. This produces a real tested band,
// without interpolation or a false exact-value mandate.
var candidateScores = new List<SensitivityBlockScore>();
void AddCandidate(float sens, double a, double b, int stage = 0)
{
    candidateScores.Add(new SensitivityBlockScore(sens, a, stage));
    candidateScores.Add(new SensitivityBlockScore(sens, b, stage));
}
AddCandidate(0.24f, 0.92, 0.95);
AddCandidate(0.25f, 0.90, 1.10);
AddCandidate(0.26f, 0.89, 0.94);
AddCandidate(0.22f, 0.40, 0.50);
var performance = SensitivityPerformanceProfileBuilder.Build(candidateScores);
Check("best observed candidate is highest block mean",
    performance.Available && Math.Abs(performance.BestSensitivity - 0.25f) < 0.0005f);
Check("one-standard-error band contains only tested competitive values",
    performance.HasCompetitiveRange
    && Math.Abs(performance.RangeMinSensitivity - 0.24f) < 0.0005f
    && Math.Abs(performance.RangeMaxSensitivity - 0.26f) < 0.0005f
    && performance.CompetitiveCandidates.Count == 3
    && !performance.Candidates.Single(x => Math.Abs(x.Sensitivity - 0.22f) < 0.0005f).WithinOneStandardError);

// Sens Finder analysis produces one candidate table from scored Block results and task events.
var normalEvents = new List<SessionAnalysisEvent>();
int eventIndex = 0;
void AddEvent(string kind, float current, float? a = null, float? b = null)
{
    int index = eventIndex++;
    normalEvents.Add(new SessionAnalysisEvent
    {
        Index = index,
        T = index * 0.01f,
        Kind = kind,
        CurrentSensitivity = current,
        A = a,
        B = b,
    });
}
AddEvent("sens_stage_start", 0.25f, 1, 1.4f);
foreach (var (sens, one, two) in new[]
{
    (0.24f, 0.92f, 0.95f),
    (0.25f, 0.90f, 1.10f),
    (0.26f, 0.89f, 0.94f),
    (0.22f, 0.40f, 0.50f),
})
{
    AddEvent("sens_block_performance", sens, sens, one);
    AddEvent("sens_block_performance", sens, sens, two);
}
AddEvent("sf_flick_identity", 0.25f, 101, 1);
AddEvent("sf_flick", 0.25f, 25, 210);
AddEvent("sf_flick_identity", 0.25f, 102, 1);
AddEvent("sf_flick", 0.25f, 25, -1);
AddEvent("sf_micro_identity", 0.25f, 201, 1);
AddEvent("sf_micro", 0.25f, 2, -1); // miss: replay should classify a stopped-short path
AddEvent("sf_micro_detail", 0.25f, 201, 0.25f);
AddEvent("sf_micro_overshoot", 0.25f, 201, 0);
AddEvent("sf_micro_settle_ms", 0.25f, 201, 75);
AddEvent("sf_micro_identity", 0.25f, 202, 1);
AddEvent("sf_micro", 0.25f, 2, 145); // successful Micro remains in the hit-rate sample
AddEvent("sf_micro_detail", 0.25f, 202, 0.25f);
AddEvent("sf_micro_overshoot", 0.25f, 202, 0);
AddEvent("sf_micro_settle_ms", 0.25f, 202, 75);
var normalFrames = new[]
{
    new SessionAnalysisFrame { T = 0.01f, TrialSensitivity = 0.25f, FocusId = 301, TargetErrorDeg = 0.5f, OnTarget = true },
    new SessionAnalysisFrame { T = 0.02f, TrialSensitivity = 0.25f, FocusId = 301, TargetErrorDeg = 1.5f, OnTarget = false },
    new SessionAnalysisFrame { T = 0.11f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
    new SessionAnalysisFrame { T = 0.15f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
    new SessionAnalysisFrame { T = 0.19f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = -1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
    new SessionAnalysisFrame { T = 0.21f, TrialSensitivity = 0.25f, FocusId = 201, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
    new SessionAnalysisFrame { T = 0.25f, TrialSensitivity = 0.25f, FocusId = 201, FocusYaw = 2f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 2f },
    new SessionAnalysisFrame { T = 0.29f, TrialSensitivity = 0.25f, FocusId = 201, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
};
var normalReport = NativeSensFinderAnalyzer.Analyze(normalEvents, normalFrames, 800, rawAccelMode: false);
Check("standard Sens Finder report includes candidate band, per-task metrics and standard cm/360",
    normalReport != null
    && !normalReport.IsRawAccel
    && normalReport.UsesBaselineCm360
    && Math.Abs(normalReport.BestObservedSensitivity - 0.25f) < 0.0005f
    && normalReport.Candidates.Any(x => Math.Abs(x.Sensitivity - 0.25f) < 0.0005f
        && x.BaselineCm360.HasValue
        && x.FlickHits == 1 && x.FlickTrials == 2
        && Math.Abs((x.FlickHitRatePercent ?? 0) - 50) < 0.001
        && x.MicroHits == 1 && x.MicroTrials == 2
        && Math.Abs((x.MedianMicroSettleMilliseconds ?? 0) - 75) < 0.001
        && Math.Abs((x.TrackingOnTargetPercent ?? 0) - 50) < 0.001
        && x.FlickReplayOvershoots == 1 && x.MicroReplayUndershoots == 1
        && x.MedianFlickOvershootDegrees > 0 && x.MedianMicroUndershootDegrees > 0));

// Raw Accel mode uses the same candidate ranking, but deliberately does not produce cm/360.
var rawEvents = new List<SessionAnalysisEvent>();
eventIndex = 0;
void AddRawEvent(string kind, float current, float? a = null, float? b = null)
{
    int index = eventIndex++;
    rawEvents.Add(new SessionAnalysisEvent
    {
        Index = index,
        T = index * 0.01f,
        Kind = kind,
        CurrentSensitivity = current,
        A = a,
        B = b,
    });
}
AddRawEvent("rawaccel_sens_stage_start", 0.25f, 1, 1.4f);
foreach (var (sens, one, two) in new[]
{
    (0.24f, 0.92f, 0.95f),
    (0.25f, 0.90f, 1.10f),
    (0.26f, 0.89f, 0.94f),
    (0.22f, 0.40f, 0.50f),
})
{
    AddRawEvent("rawaccel_block_performance", sens, sens, one);
    AddRawEvent("rawaccel_block_performance", sens, sens, two);
}
AddRawEvent("rawaccel_flick_identity", 0.25f, 401, 1);
AddRawEvent("rawaccel_flick", 0.25f, 25, 180);
AddRawEvent("rawaccel_micro_identity", 0.25f, 501, 1);
AddRawEvent("rawaccel_micro", 0.25f, 2, -1);
AddRawEvent("rawaccel_micro_detail", 0.25f, 501, 0.30f);
AddRawEvent("rawaccel_micro_overshoot", 0.25f, 501, 1);
AddRawEvent("rawaccel_micro_settle_ms", 0.25f, 501, 80);
var rawFrames = new[]
{
    new SessionAnalysisFrame { T = 0.01f, TrialSensitivity = 0.25f, FocusId = 301, TargetErrorDeg = 0.5f, OnTarget = true },
    new SessionAnalysisFrame { T = 0.02f, TrialSensitivity = 0.25f, FocusId = 301, TargetErrorDeg = 1.5f, OnTarget = false },
    new SessionAnalysisFrame { T = 0.31f, TrialSensitivity = 0.25f, FocusId = 401, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
    new SessionAnalysisFrame { T = 0.35f, TrialSensitivity = 0.25f, FocusId = 401, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
    new SessionAnalysisFrame { T = 0.39f, TrialSensitivity = 0.25f, FocusId = 401, FocusYaw = -1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
    new SessionAnalysisFrame { T = 0.41f, TrialSensitivity = 0.25f, FocusId = 501, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
    new SessionAnalysisFrame { T = 0.45f, TrialSensitivity = 0.25f, FocusId = 501, FocusYaw = 2f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 2f },
    new SessionAnalysisFrame { T = 0.49f, TrialSensitivity = 0.25f, FocusId = 501, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
};
var rawReport = NativeSensFinderAnalyzer.Analyze(rawEvents, rawFrames, 800, rawAccelMode: true);
Check("Raw Accel Sens Finder report is Base Sens-only and omits cm/360",
    rawReport != null
    && rawReport.IsRawAccel
    && !rawReport.UsesBaselineCm360
    && !rawReport.Status.Contains("cm/360", StringComparison.OrdinalIgnoreCase)
    && rawReport.Candidates.Any(x => Math.Abs(x.Sensitivity - 0.25f) < 0.0005f
        && !x.BaselineCm360.HasValue
        && x.MicroOvershoots == 1
        && x.FlickReplayOvershoots == 1 && x.MicroReplayUndershoots == 1
        && x.MedianFlickOvershootDegrees > 0 && x.MedianMicroUndershootDegrees > 0));

// Retention and export must preserve a complete report + source-telemetry pair.
string tempRoot = Path.Combine(Path.GetTempPath(), "native-session-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
try
{
    string sessionPath = Path.Combine(tempRoot, "session.json.gz");
    string reportPath = NativeSessionArtifactStore.ReportPathFor(sessionPath);
    byte[] sourcePayload = Encoding.UTF8.GetBytes("{\"session\":true}");
    bool sessionSaved = NativeSessionArtifactStore.SaveCompressedSession(sessionPath, sourcePayload);
    bool reportSaved = NativeSessionArtifactStore.SaveReport(reportPath, "{\"ok\":true}");
    Check("artifact store writes session and sidecar as a complete pair",
        sessionSaved && reportSaved && NativeSessionArtifactStore.HasCompletePair(reportPath));
    Check("compressed session round-trips original JSON",
        NativeSessionArtifactStore.ReadCompressedSession(sessionPath).SequenceEqual(sourcePayload));

    string zipPath = Path.Combine(tempRoot, "bundle.zip");
    bool exported = NativeSessionArtifactStore.ExportBundle(reportPath, zipPath);
    bool zipHasBoth = false;
    bool zipTelemetryMatches = false;
    if (exported)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        zipHasBoth = archive.GetEntry("analysis.json") != null && archive.GetEntry("session.json.gz") != null;
        using var stream = archive.GetEntry("session.json.gz")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        zipTelemetryMatches = buffer.ToArray().SequenceEqual(File.ReadAllBytes(sessionPath));
    }
    Check("ZIP export always includes analysis and original compressed telemetry",
        exported && zipHasBoth && zipTelemetryMatches);

    string orphanPath = Path.Combine(tempRoot, "orphan.analysis.json");
    File.WriteAllText(orphanPath, "{\"orphan\":true}");
    Check("export refuses a sidecar whose original telemetry is missing",
        !NativeSessionArtifactStore.ExportBundle(orphanPath, Path.Combine(tempRoot, "orphan.zip")));

    string pruneDir = Path.Combine(tempRoot, "prune");
    Directory.CreateDirectory(pruneDir);
    var timestamps = new[]
    {
        (Name:"old", Age:3),
        (Name:"middle", Age:2),
        (Name:"new", Age:1),
    };
    foreach (var item in timestamps)
    {
        string telemetry = Path.Combine(pruneDir, item.Name + ".json.gz");
        string report = NativeSessionArtifactStore.ReportPathFor(telemetry);
        NativeSessionArtifactStore.SaveCompressedSession(telemetry, sourcePayload);
        NativeSessionArtifactStore.SaveReport(report, "{\"ok\":true}");
        DateTime time = DateTime.UtcNow.AddDays(-item.Age);
        File.SetLastWriteTimeUtc(telemetry, time);
        File.SetLastWriteTimeUtc(report, time);
    }
    File.WriteAllText(Path.Combine(pruneDir, "legacy-orphan.analysis.json"), "{}");
    NativeSessionArtifactStore.Prune(pruneDir, keep: 2);
    Check("retention removes old telemetry, matching sidecar and legacy orphan",
        !File.Exists(Path.Combine(pruneDir, "old.json.gz"))
        && !File.Exists(Path.Combine(pruneDir, "old.analysis.json"))
        && !File.Exists(Path.Combine(pruneDir, "legacy-orphan.analysis.json"))
        && File.Exists(Path.Combine(pruneDir, "middle.json.gz"))
        && File.Exists(Path.Combine(pruneDir, "middle.analysis.json"))
        && File.Exists(Path.Combine(pruneDir, "new.json.gz"))
        && File.Exists(Path.Combine(pruneDir, "new.analysis.json")));
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

Console.WriteLine($"[native-analysis-check] {failures} failure(s)");
return failures;

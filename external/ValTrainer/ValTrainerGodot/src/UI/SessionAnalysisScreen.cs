using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;

namespace ValTrainer.UI;

/// <summary>Read-only viewer for the latest Native ValTrainer session-analysis reports.</summary>
public partial class SessionAnalysisScreen : ScreenBase
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    protected override void Build()
    {
        float k = K;
        var root = Margins(VBox(16 * k), 48 * k, 30 * k, 48 * k, 34 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var head = HBox(16 * k);
        var title = Heading("INPUT ANALYSIS", "NATIVE SESSION REPORTS · MEASURED DATA, DIAGNOSTICS AND EXPLICIT LIMITATIONS");
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(title);
        head.AddChild(Btn("REFRESH", VButton.Look.Secondary, Rebuild, 150, 48, 17));
        head.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 150, 48, 17));
        col.AddChild(head);

        var panel = new VPanel { K = k, Pad = 18, SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddChild(panel);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        panel.AddChild(scroll);
        var body = VBox(12 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        var reports = NativeSessionAnalyzer.LoadRecent(20);
        if (reports.Count == 0)
        {
            body.AddChild(Lbl("NO NATIVE SESSION REPORTS YET", UiTheme.Display, 26, UiTheme.Text));
            body.AddChild(Lbl("Complete a saved training session. Its Native analysis report will appear here automatically.",
                UiTheme.Body, 16, UiTheme.Dim));
            body.AddChild(Lbl("Reports use post-driver Raw Input, game-applied mouse events, camera response, target-focus frames and shots.",
                UiTheme.Body, 14, UiTheme.Faint));
            return;
        }

        foreach (var report in reports)
        {
            var card = new VPanel { K = k, Pad = 14, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var content = VBox(5 * k);
            card.AddChild(content);

            string when = report.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
            string mode = string.IsNullOrWhiteSpace(report.ModeName) ? report.ModeKey : report.ModeName;
            var reportHead = HBox(10 * k);
            var reportTitle = Heading(mode.ToUpperInvariant(), $"{when} · {report.SessionKind} · {report.Status}");
            reportTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            reportHead.AddChild(reportTitle);
            reportHead.AddChild(Btn("EXPORT ZIP", VButton.Look.Secondary, () => ExportReport(report), 124, 40, 14));
            content.AddChild(reportHead);

            AddSection(content, "DATA QUALITY");
            AddRow(content, "Frames / applied input",
                $"{report.DataQuality.FrameCount:N0} / {report.DataQuality.AppliedInputEventCount:N0}");
            AddRow(content, "Post-driver Raw Input",
                $"{report.DataQuality.RawInputEventCount:N0} packets · {report.DataQuality.DistinctRawInputDevices} device(s) · {report.DataQuality.RawInputCaptureStatus}");
            AddRow(content, "Dropped / callback / read errors",
                $"{report.DataQuality.DroppedRawInputEvents:N0} / {report.DataQuality.RawInputCallbackErrors:N0} / {report.DataQuality.RawInputReadErrors:N0}");
            AddRow(content, "Pre-driver input / Raw Accel replay",
                report.DataQuality.PreDriverPhysicalInputAvailable ? "Available" : "Not collected / unavailable");
            AddNote(content, report.DataQuality.RawInputCaptureMessage);

            AddSection(content, "RAW INPUT ↔ GAME INPUT");
            AddRow(content, "Shared 10 ms QPC bins", report.StreamCorrelation.Available
                ? $"{report.StreamCorrelation.SharedBins:N0} · best lag {report.StreamCorrelation.BestLagMilliseconds:+#;-#;0} ms"
                : "Unavailable");
            AddRow(content, "X / Y correlation",
                $"{Fmt(report.StreamCorrelation.HorizontalPearson)} / {Fmt(report.StreamCorrelation.VerticalPearson)}");
            AddNote(content, report.StreamCorrelation.Status);

            AddSection(content, "GAME INPUT → CAMERA RESPONSE");
            AddRow(content, "Yaw / pitch samples",
                $"{report.CameraResponse.HorizontalSamples:N0} / {report.CameraResponse.VerticalSamples:N0}");
            AddRow(content, "Yaw / pitch MAE",
                $"{Fmt(report.CameraResponse.HorizontalMeanAbsoluteErrorDegrees)}° / {Fmt(report.CameraResponse.VerticalMeanAbsoluteErrorDegrees)}°");
            AddRow(content, "Expected degrees/count", Fmt(report.CameraResponse.ExpectedDegreesPerCount));
            AddNote(content, report.CameraResponse.Status);

            AddSection(content, "TARGET PERFORMANCE");
            AddRow(content, "Focus episodes / frames",
                $"{report.TargetPerformance.EpisodeCount:N0} / {report.TargetPerformance.FocusFrames:N0}");
            AddRow(content, "On-target / median acquisition",
                $"{Fmt(report.TargetPerformance.OnTargetPercentage)}% / {Fmt(report.TargetPerformance.MedianAcquisitionMilliseconds)} ms");
            AddRow(content, "Angular error mean / RMS / P95",
                $"{Fmt(report.TargetPerformance.MeanAngularErrorDegrees)}° / {Fmt(report.TargetPerformance.RootMeanSquareAngularErrorDegrees)}° / {Fmt(report.TargetPerformance.P95AngularErrorDegrees)}°");
            AddRow(content, "Normalized error / final residual",
                $"{Fmt(report.TargetPerformance.MeanNormalizedAngularError)}× radius / {Fmt(report.TargetPerformance.MedianFinalResidualErrorDegrees)}°");
            AddRow(content, "Stable / over / under / approach reversals",
                $"{report.TargetPerformance.StableSettleEpisodes:N0} / {report.TargetPerformance.OvershootProxyEpisodes:N0} / {report.TargetPerformance.UndershootProxyEpisodes:N0} / {report.TargetPerformance.ApproachDirectionReversals:N0}");
            AddRow(content, "Hits / misses / hit rate",
                $"{report.TargetPerformance.Hits:N0} / {report.TargetPerformance.Misses:N0} / {Fmt(report.TargetPerformance.HitRatePercentage)}%");
            AddRow(content, "Short / medium / long episodes",
                $"{report.TargetPerformance.Short.Episodes} / {report.TargetPerformance.Medium.Episodes} / {report.TargetPerformance.Long.Episodes}");
            AddNote(content, report.TargetPerformance.Status);

            if (report.SensFinderPerformance is { Candidates.Count: > 0 } sf)
            {
                AddSection(content, sf.IsRawAccel ? "RAW ACCEL BASE SENS CANDIDATES" : "SENS FINDER CANDIDATES");
                AddRow(content, "Best observed candidate", sf.BestObservedSensitivity.ToString("0.000", Inv));
                AddRow(content, "Near-best tested band", sf.HasCompetitiveRange
                    ? $"{sf.RangeMinSensitivity:0.000}–{sf.RangeMaxSensitivity:0.000}"
                    : $"{sf.BestObservedSensitivity:0.000} (no wider band supported)");
                AddRow(content, "Tested sensitivities", string.Join(", ", sf.TestedSensitivities.Select(x => x.ToString("0.000", Inv))));
                AddRow(content, "Competitive tested values", string.Join(", ", sf.CompetitiveSensitivities.Select(x => x.ToString("0.000", Inv))));
                AddNote(content, sf.Status);
                foreach (var candidate in sf.Candidates)
                {
                    string sens = candidate.Sensitivity.ToString("0.000", Inv);
                    string cm360 = !sf.IsRawAccel && candidate.BaselineCm360 is { } cm ? $" · {cm:0.0} cm/360" : "";
                    AddRow(content, sens + cm360,
                        $"score {candidate.MeanBlockScore:+0.000;-0.000} ± {candidate.BlockScoreStandardError:0.000} · {candidate.Blocks} blocks · {candidate.Stages} stages");
                    AddNote(content,
                        $"Flick {candidate.FlickHits}/{candidate.FlickTrials} hits · median {Fmt(candidate.MedianFlickMovementMilliseconds)} ms" +
                        $" | Micro {candidate.MicroHits}/{candidate.MicroTrials} hits · settle {Fmt(candidate.MedianMicroSettleMilliseconds)} ms" +
                        $" · error {Fmt(candidate.MeanMicroClickErrorRadii)} radii · overshoots {candidate.MicroOvershoots}" +
                        $" | Tracking {Fmt(candidate.TrackingOnTargetPercent)}% on-target · {Fmt(candidate.MeanTrackingAngularErrorDegrees)}° mean error");
                }
            }

            AddSection(content, "GAME-APPLIED INPUT MOVEMENT");
            AddRow(content, "X / Y path · vector path",
                $"{Fmt(report.InputMovement.HorizontalTravelCounts)} / {Fmt(report.InputMovement.VerticalTravelCounts)} / {Fmt(report.InputMovement.VectorPathCounts)} counts");
            AddRow(content, "X / Y direction reversals",
                $"{report.InputMovement.HorizontalDirectionReversals:N0} / {report.InputMovement.VerticalDirectionReversals:N0}");
            AddNote(content, report.InputMovement.Status);

            AddSection(content, "X / Y CAMERA-PATH MODEL");
            AddModel(content, "X", report.CameraPathModels.Horizontal);
            AddModel(content, "Y", report.CameraPathModels.Vertical);
            AddNote(content, report.CameraPathModels.Status);

            AddSection(content, "LIMITATIONS");
            foreach (string limitation in report.Limitations) AddNote(content, "• " + limitation);

            body.AddChild(card);
        }
    }

    void ExportReport(NativeSessionAnalysisReport report)
    {
        if (string.IsNullOrWhiteSpace(report.ReportFilePath)) return;
        var picker = new FileDialog
        {
            Title = L.T("Export ValTrainer analysis bundle"),
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true,
            CurrentFile = $"ValTrainer-{report.StartedAtUtc:yyyyMMdd-HHmmss}.zip",
        };
        picker.AddFilter("*.zip", L.T("ZIP bundle"));
        picker.FileSelected += destination =>
        {
            if (NativeSessionAnalyzer.ExportBundle(report.ReportFilePath, destination))
                Log.Info($"[native-analysis] exported session bundle to {destination}");
            else
                GD.PushWarning("Could not export this session analysis bundle.");
            picker.QueueFree();
        };
        picker.Canceled += () => picker.QueueFree();
        AddChild(picker);
        picker.PopupCenteredRatio(0.72f);
    }

    void AddSection(VBoxContainer parent, string title) =>
        parent.AddChild(Lbl(title, UiTheme.HudWide, 15, UiTheme.Accent));

    void AddRow(VBoxContainer parent, string label, string value)
    {
        parent.AddChild(new InfoRow
        {
            K = K,
            H = 30,
            Label = label,
            Value = () => value,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        });
    }

    void AddNote(VBoxContainer parent, string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        var label = Lbl(note, UiTheme.Body, 13, UiTheme.Dim);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        parent.AddChild(label);
    }

    void AddModel(VBoxContainer parent, string axis, NativeResponseAxisSummary model)
    {
        AddRow(parent, axis + " axis",
            $"{model.PreferredModel} · n={model.Samples} · gain={Fmt(model.MeanNormalizedGain)} · speed {Fmt(model.MinimumSpeedCountsPerSecond)}–{Fmt(model.MaximumSpeedCountsPerSecond)} counts/s");
        AddNote(parent, model.Status);
    }

    static string Fmt(double? value) =>
        value is { } v && double.IsFinite(v) ? v.ToString("0.###", Inv) : "—";
}

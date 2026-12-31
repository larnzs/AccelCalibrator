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
        var root = Margins(VBox(12 * k), 48 * k, 26 * k, 48 * k, 30 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var head = HBox(14 * k);
        var title = Heading("INPUT ANALYSIS", "SESSION OVERVIEW · MEASURED SIGNALS · EXPAND FOR TECHNICAL DETAIL");
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(title);
        head.AddChild(Btn("REFRESH", VButton.Look.Secondary, Rebuild, 138, 42, 15));
        head.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 138, 42, 15));
        col.AddChild(head);

        var panel = new VPanel { K = k, Pad = 14, SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddChild(panel);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        panel.AddChild(scroll);
        var body = VBox(10 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        var reports = NativeSessionAnalyzer.LoadRecent(20);
        if (reports.Count == 0)
        {
            body.AddChild(Para("NO NATIVE SESSION REPORTS YET", UiTheme.Display, 24, UiTheme.Text));
            body.AddChild(Para("Complete a saved training session. Its Native analysis report will appear here automatically.",
                UiTheme.Body, 15, UiTheme.Dim));
            body.AddChild(Para("Reports use post-driver Raw Input, game-applied mouse events, camera response, target-focus frames and shots.",
                UiTheme.Body, 13, UiTheme.Faint));
            return;
        }

        int viewportWidth = (int)GetViewportRect().Size.X;
        foreach (var report in reports)
        {
            var card = new VPanel { K = k, Pad = 12, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var content = VBox(8 * k);
            content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            card.AddChild(content);

            string when = report.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
            string mode = string.IsNullOrWhiteSpace(report.ModeName) ? report.ModeKey : report.ModeName;
            var reportHead = HBox(10 * k);
            var reportTitle = Heading(mode.ToUpperInvariant(), $"{when} · {report.SessionKind} · {report.Status}");
            reportTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            reportHead.AddChild(reportTitle);
            var export = Btn("EXPORT ZIP", VButton.Look.Secondary, () => ExportReport(report), 124, 38, 13);
            export.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
            reportHead.AddChild(export);
            content.AddChild(reportHead);

            var snapshot = new GridContainer
            {
                Columns = viewportWidth < 920 ? 2 : 4,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            snapshot.AddThemeConstantOverride("h_separation", (int)(10 * k));
            snapshot.AddThemeConstantOverride("v_separation", (int)(8 * k));
            AddSummary(snapshot, "FRAMES", report.DataQuality.FrameCount.ToString("N0", Inv), UiTheme.Text);
            AddSummary(snapshot, "ON TARGET", Fmt(report.TargetPerformance.OnTargetPercentage) +
                (report.TargetPerformance.OnTargetPercentage.HasValue ? "%" : ""), UiTheme.Good);
            AddSummary(snapshot, "HIT RATE", Fmt(report.TargetPerformance.HitRatePercentage) +
                (report.TargetPerformance.HitRatePercentage.HasValue ? "%" : ""), UiTheme.Accent);
            AddSummary(snapshot, "CAMERA MAE", $"{Fmt(report.CameraResponse.HorizontalMeanAbsoluteErrorDegrees)}° / {Fmt(report.CameraResponse.VerticalMeanAbsoluteErrorDegrees)}°",
                UiTheme.Teal);
            content.AddChild(snapshot);

            AddFoldout(content, "DATA QUALITY & CAPTURE", "Raw Input, applied input and capture health", details =>
            {
                AddSection(details, "CAPTURE COUNTS");
                AddRow(details, "Frames / applied input",
                    $"{report.DataQuality.FrameCount:N0} / {report.DataQuality.AppliedInputEventCount:N0}");
                AddRow(details, "Post-driver Raw Input",
                    $"{report.DataQuality.RawInputEventCount:N0} packets · {report.DataQuality.DistinctRawInputDevices} device(s) · {report.DataQuality.RawInputCaptureStatus}");
                AddRow(details, "Dropped / callback / read errors",
                    $"{report.DataQuality.DroppedRawInputEvents:N0} / {report.DataQuality.RawInputCallbackErrors:N0} / {report.DataQuality.RawInputReadErrors:N0}");
                AddRow(details, "Pre-driver input / Raw Accel replay",
                    report.DataQuality.PreDriverPhysicalInputAvailable ? "Available" : "Not collected / unavailable");
                AddNote(details, report.DataQuality.RawInputCaptureMessage);
            });

            AddFoldout(content, "RAW INPUT ↔ GAME INPUT", "Stream correlation and timing alignment", details =>
            {
                AddRow(details, "Shared 10 ms QPC bins", report.StreamCorrelation.Available
                    ? $"{report.StreamCorrelation.SharedBins:N0} · best lag {report.StreamCorrelation.BestLagMilliseconds:+#;-#;0} ms"
                    : "Unavailable");
                AddRow(details, "X / Y correlation",
                    $"{Fmt(report.StreamCorrelation.HorizontalPearson)} / {Fmt(report.StreamCorrelation.VerticalPearson)}");
                AddNote(details, report.StreamCorrelation.Status);
            });

            AddFoldout(content, "GAME INPUT → CAMERA RESPONSE", "Yaw / pitch response and calibrated error", details =>
            {
                AddRow(details, "Yaw / pitch samples",
                    $"{report.CameraResponse.HorizontalSamples:N0} / {report.CameraResponse.VerticalSamples:N0}");
                AddRow(details, "Yaw / pitch MAE",
                    $"{Fmt(report.CameraResponse.HorizontalMeanAbsoluteErrorDegrees)}° / {Fmt(report.CameraResponse.VerticalMeanAbsoluteErrorDegrees)}°");
                AddRow(details, "Expected degrees / count", Fmt(report.CameraResponse.ExpectedDegreesPerCount));
                AddNote(details, report.CameraResponse.Status);
            });

            AddFoldout(content, "TARGET PERFORMANCE", "Acquisition, error, settling and hit outcomes", details =>
            {
                AddRow(details, "Focus episodes / frames",
                    $"{report.TargetPerformance.EpisodeCount:N0} / {report.TargetPerformance.FocusFrames:N0}");
                AddRow(details, "On-target / median acquisition",
                    $"{Fmt(report.TargetPerformance.OnTargetPercentage)}% / {Fmt(report.TargetPerformance.MedianAcquisitionMilliseconds)} ms");
                AddRow(details, "Angular error mean / RMS / P95",
                    $"{Fmt(report.TargetPerformance.MeanAngularErrorDegrees)}° / {Fmt(report.TargetPerformance.RootMeanSquareAngularErrorDegrees)}° / {Fmt(report.TargetPerformance.P95AngularErrorDegrees)}°");
                AddRow(details, "Normalized error / final residual",
                    $"{Fmt(report.TargetPerformance.MeanNormalizedAngularError)}× radius / {Fmt(report.TargetPerformance.MedianFinalResidualErrorDegrees)}°");
                AddRow(details, "Stable / over / under / approach reversals",
                    $"{report.TargetPerformance.StableSettleEpisodes:N0} / {report.TargetPerformance.OvershootProxyEpisodes:N0} / {report.TargetPerformance.UndershootProxyEpisodes:N0} / {report.TargetPerformance.ApproachDirectionReversals:N0}");
                AddRow(details, "Hits / misses / hit rate",
                    $"{report.TargetPerformance.Hits:N0} / {report.TargetPerformance.Misses:N0} / {Fmt(report.TargetPerformance.HitRatePercentage)}%");
                AddRow(details, "Short / medium / long episodes",
                    $"{report.TargetPerformance.Short.Episodes} / {report.TargetPerformance.Medium.Episodes} / {report.TargetPerformance.Long.Episodes}");
                AddNote(details, report.TargetPerformance.Status);
            });

            if (report.SensFinderPerformance is { Candidates.Count: > 0 } sf)
            {
                AddFoldout(content, sf.IsRawAccel ? "RAW ACCEL BASE SENS CANDIDATES" : "SENS FINDER CANDIDATES",
                    $"{sf.Candidates.Count} tested · best {sf.BestObservedSensitivity:0.000} · {sf.Candidates.Count(x => x.WithinOneStandardError)} near-best",
                    details =>
                {
                    AddRow(details, "Best observed candidate", sf.BestObservedSensitivity.ToString("0.000", Inv));
                    AddRow(details, "Near-best tested band", sf.HasCompetitiveRange
                        ? $"{sf.RangeMinSensitivity:0.000}–{sf.RangeMaxSensitivity:0.000}"
                        : $"{sf.BestObservedSensitivity:0.000} (no wider band supported)");
                    AddRow(details, "Tested sensitivities", string.Join(", ", sf.TestedSensitivities.Select(x => x.ToString("0.000", Inv))));
                    AddRow(details, "Competitive tested values", string.Join(", ", sf.CompetitiveSensitivities.Select(x => x.ToString("0.000", Inv))));
                    AddNote(details, sf.Status);

                    foreach (var candidate in sf.Candidates.OrderBy(x => x.Sensitivity))
                    {
                        var candidateCard = new VPanel
                        {
                            Title = $"SENSITIVITY {candidate.Sensitivity:0.000}" + (!sf.IsRawAccel && candidate.BaselineCm360 is { } cm ? $" · {cm:0.0} CM/360" : ""),
                            Caption = candidate.WithinOneStandardError ? "NEAR-BEST" :
                                Math.Abs(candidate.Sensitivity - sf.BestObservedSensitivity) < 0.0005 ? "BEST OBSERVED" : "TESTED",
                            K = k,
                            Pad = 9,
                            Fill = new Color(0.06f, 0.09f, 0.13f, 0.94f),
                            SizeFlagsHorizontal = SizeFlags.ExpandFill,
                        };
                        var candidateBody = VBox(6 * k);
                        candidateBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                        candidateCard.AddChild(candidateBody);

                        var candidateSummary = new GridContainer
                        {
                            Columns = viewportWidth < 920 ? 2 : 3,
                            SizeFlagsHorizontal = SizeFlags.ExpandFill,
                        };
                        candidateSummary.AddThemeConstantOverride("h_separation", (int)(8 * k));
                        candidateSummary.AddThemeConstantOverride("v_separation", (int)(6 * k));
                        AddSummary(candidateSummary, "SCORE ± SE",
                            $"{candidate.MeanBlockScore:+0.000;-0.000} ± {candidate.BlockScoreStandardError:0.000}", UiTheme.Text);
                        AddSummary(candidateSummary, "FLICK HIT RATE",
                            candidate.FlickTrials > 0 ? $"{candidate.FlickHits}/{candidate.FlickTrials} · {Fmt(candidate.FlickHitRatePercent)}%" : "—", UiTheme.Text);
                        AddSummary(candidateSummary, "MICRO HIT RATE",
                            candidate.MicroTrials > 0 ? $"{candidate.MicroHits}/{candidate.MicroTrials} · {Fmt(candidate.MicroHitRatePercent)}%" : "—", UiTheme.Text);
                        AddSummary(candidateSummary, "TRACKING ON TARGET",
                            Fmt(candidate.TrackingOnTargetPercent) + (candidate.TrackingOnTargetPercent.HasValue ? "%" : ""), UiTheme.Good);
                        AddSummary(candidateSummary, "BLOCKS / STAGES",
                            $"{candidate.Blocks} / {candidate.Stages}", UiTheme.Text);
                        if (!sf.IsRawAccel && candidate.BaselineCm360 is { } baseline)
                            AddSummary(candidateSummary, "BASELINE CM/360", $"{baseline:0.0} cm", UiTheme.Teal);
                        candidateBody.AddChild(candidateSummary);

                        AddFoldout(candidateBody, "DETAILED CANDIDATE METRICS", "Flick · Micro · Tracking · Replay error", metricDetails =>
                        {
                            AddSection(metricDetails, "FLICK");
                            AddRow(metricDetails, "Median movement", Fmt(candidate.MedianFlickMovementMilliseconds) + " ms");
                            AddRow(metricDetails, "Replay overshoots / undershoots",
                                $"{candidate.FlickReplayOvershoots} / {candidate.FlickReplayUndershoots}");
                            AddRow(metricDetails, "Median overshoot / undershoot",
                                $"{Fmt(candidate.MedianFlickOvershootDegrees)}° / {Fmt(candidate.MedianFlickUndershootDegrees)}°");
                            AddSection(metricDetails, "MICRO");
                            AddRow(metricDetails, "Median movement / settle",
                                $"{Fmt(candidate.MedianMicroMovementMilliseconds)} / {Fmt(candidate.MedianMicroSettleMilliseconds)} ms");
                            AddRow(metricDetails, "Mean click error", Fmt(candidate.MeanMicroClickErrorRadii) + " target radii");
                            AddRow(metricDetails, "Trial overshoots / directional undershoots",
                                $"{candidate.MicroOvershoots} / {candidate.MicroUndershoots} of {candidate.MicroUndershootSamples}");
                            AddRow(metricDetails, "Micro exits", sf.IsRawAccel ? candidate.MicroExits.ToString(Inv) : "—");
                            AddRow(metricDetails, "Replay overshoots / undershoots",
                                $"{candidate.MicroReplayOvershoots} / {candidate.MicroReplayUndershoots}");
                            AddRow(metricDetails, "Median overshoot / undershoot",
                                $"{Fmt(candidate.MedianMicroOvershootDegrees)}° / {Fmt(candidate.MedianMicroUndershootDegrees)}°");
                            AddSection(metricDetails, "TRACKING & TARGET CONTROL");
                            AddRow(metricDetails, "Tracking frames / Replay frames",
                                $"{candidate.TrackingFrames:N0} / {candidate.ReplayFramesAnalyzed:N0}");
                            AddRow(metricDetails, "Mean tracking angular error",
                                Fmt(candidate.MeanTrackingAngularErrorDegrees) + "°");
                            AddRow(metricDetails, "Target over / under episodes",
                                $"{report.TargetPerformance.OvershootProxyEpisodes} / {report.TargetPerformance.UndershootProxyEpisodes}");
                            AddRow(metricDetails, "Approach reversals",
                                report.TargetPerformance.ApproachDirectionReversals.ToString(Inv));
                            AddRow(metricDetails, "Mean / P95 target error",
                                $"{Fmt(report.TargetPerformance.MeanAngularErrorDegrees)}° / {Fmt(report.TargetPerformance.P95AngularErrorDegrees)}°");
                        });
                        details.AddChild(candidateCard);
                    }
                });
            }

            AddFoldout(content, "GAME-APPLIED INPUT MOVEMENT", "Path length and directional reversals", details =>
            {
                AddRow(details, "X / Y path · vector path",
                    $"{Fmt(report.InputMovement.HorizontalTravelCounts)} / {Fmt(report.InputMovement.VerticalTravelCounts)} / {Fmt(report.InputMovement.VectorPathCounts)} counts");
                AddRow(details, "X / Y direction reversals",
                    $"{report.InputMovement.HorizontalDirectionReversals:N0} / {report.InputMovement.VerticalDirectionReversals:N0}");
                AddNote(details, report.InputMovement.Status);
            });

            AddFoldout(content, "X / Y CAMERA-PATH MODEL", "Model fit and sampled response domains", details =>
            {
                AddModel(details, "X", report.CameraPathModels.Horizontal);
                AddModel(details, "Y", report.CameraPathModels.Vertical);
                AddNote(details, report.CameraPathModels.Status);
            });

            AddFoldout(content, "LIMITATIONS & DATA INTERPRETATION", $"{report.Limitations.Count} recorded limitation(s)", details =>
            {
                foreach (string limitation in report.Limitations)
                    AddNote(details, "• " + limitation);
            });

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

    void AddSummary(GridContainer parent, string label, string value, Color tint)
    {
        float k = K;
        var tile = VBox(2 * k);
        tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var caption = Para(label, UiTheme.HudWide, 10.5f, UiTheme.Dim);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var number = Para(value, UiTheme.Display, 15, tint);
        number.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tile.AddChild(caption);
        tile.AddChild(number);
        parent.AddChild(tile);
    }

    void AddFoldout(VBoxContainer parent, string title, string hint, Action<VBoxContainer> build)
    {
        float k = K;
        var wrapper = VBox(4 * k);
        wrapper.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var button = new VButton
        {
            Label = $"＋  {title}",
            Kind = VButton.Look.Ghost,
            K = k,
            FontPx = 13,
            Align = HorizontalAlignment.Left,
            CustomMinimumSize = new Vector2(0, 36 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = L.T(hint),
        };
        var details = VBox(6 * k);
        details.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        details.Visible = false;
        build(details);
        button.Pressed += () =>
        {
            details.Visible = !details.Visible;
            button.Label = (details.Visible ? "−  " : "＋  ") + title;
        };
        wrapper.AddChild(button);
        wrapper.AddChild(details);
        parent.AddChild(wrapper);
    }

    void AddSection(VBoxContainer parent, string title) =>
        parent.AddChild(new SectionLabel { Text = title, K = K });

    void AddRow(VBoxContainer parent, string label, string value)
    {
        float k = K;
        var row = VBox(2 * k);
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var caption = Para(label, UiTheme.HudWide, 10.5f, UiTheme.Dim);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var result = Para(value, UiTheme.Body, 13.5f, UiTheme.Text);
        result.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(caption);
        row.AddChild(result);
        parent.AddChild(row);
    }

    void AddNote(VBoxContainer parent, string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        var label = Para(note, UiTheme.Body, 12, UiTheme.Dim);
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

using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.UI;

/// <summary>
/// Complete archive of Raw Accel Sens Finder runs. The left ledger indexes every saved .ratt.json;
/// the selected run is loaded on demand, with paged movement and event streams.
/// </summary>
public partial class RawAccelSensHistoryScreen : ScreenBase
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int TrialPageSize = 50;
    const int StreamPageSize = 100;

    IReadOnlyList<RawAccelSensHistoryEntry> entries = Array.Empty<RawAccelSensHistoryEntry>();
    int unreadableFiles;
    string? selectedPath;
    RawAccelSessionTelemetry? selectedTelemetry;
    RawAccelSensHistoryEntry? selectedEntry;
    VBoxContainer? listBody, detailBody;
    int trialPage, movementPage, eventPage;

    protected override void Build()
    {
        float k = K;
        string? previousSelection = selectedPath;
        entries = RawAccelSensHistoryStore.LoadAll(
            Paths.DataSubDir("rawaccel/telemetry"), out unreadableFiles);

        selectedEntry = entries.FirstOrDefault(x => string.Equals(x.FilePath, previousSelection, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault();
        selectedPath = selectedEntry?.FilePath;
        selectedTelemetry = selectedEntry == null ? null : RawAccelSensHistoryStore.LoadDetails(selectedEntry.FilePath);
        trialPage = movementPage = eventPage = 0;

        var root = Margins(VBox(16 * k), 42 * k, 28 * k, 42 * k, 28 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(14 * k);
        var heading = Heading("RAW ACCEL SENS HISTORY", "EVERY SAVED TEST · FULL STAGE / BLOCK / TRIAL LEDGER · ORIGINAL TELEMETRY");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("REFRESH", VButton.Look.Secondary, Rebuild, 142, 46, 16));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 132, 46, 16));
        col.AddChild(header);

        bool narrow = GetViewportRect().Size.X < 900;
        BoxContainer split = narrow ? VBox(14 * k) : HBox(14 * k);
        split.SizeFlagsVertical = SizeFlags.ExpandFill;
        col.AddChild(split);

        var ledgerPanel = new VPanel
        {
            Title = "ALL RAW ACCEL TESTS",
            Caption = L.F($"{entries.Count:N0} saved run(s)"),
            K = k,
            Pad = 14,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = narrow ? 0.55f : 1f,
            CustomMinimumSize = new Vector2(narrow ? 0 : 390 * k, 0),
        };
        split.AddChild(ledgerPanel);
        var ledgerScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        ledgerPanel.AddChild(ledgerScroll);
        listBody = VBox(7 * k);
        listBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        ledgerScroll.AddChild(listBody);

        var detailsPanel = new VPanel
        {
            Title = "SELECTED TEST",
            Caption = selectedEntry == null ? "NO SELECTION" : selectedEntry.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv),
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        split.AddChild(detailsPanel);
        var detailsScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        detailsPanel.AddChild(detailsScroll);
        detailBody = VBox(10 * k);
        detailBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        detailsScroll.AddChild(detailBody);

        RenderLedger();
        RenderDetails();
    }

    void RenderLedger()
    {
        if (listBody == null) return;
        Clear(listBody);

        if (entries.Count == 0)
        {
            listBody.AddChild(Lbl("NO RAW ACCEL TESTS FOUND", UiTheme.Display, 22, UiTheme.Warn));
            listBody.AddChild(Lbl("Complete a Raw Accel Sens Finder test. Each completed or aborted result is stored as a separate .ratt.json file.",
                UiTheme.Body, 14, UiTheme.Dim));
        }
        else
        {
            int index = 0;
            foreach (var entry in entries)
            {
                int rowNumber = ++index;
                bool selected = string.Equals(entry.FilePath, selectedPath, StringComparison.OrdinalIgnoreCase);
                string date = entry.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv);
                string status = entry.Aborted ? "INCOMPLETE / ABORTED"
                    : string.IsNullOrWhiteSpace(entry.RunStatus) ? "LEGACY / STATUS UNKNOWN" : entry.RunStatus.ToUpperInvariant();
                string sub = L.F($"{date} · {status} · {entry.ProfileName} · DPI {entry.Dpi}");
                string sens = entry.RecommendedBaseSens > 0
                    ? L.F($"Base {entry.StartingBaseSens:0.000} → {entry.RecommendedBaseSens:0.000}")
                    : L.F($"Starting Base Sens {entry.StartingBaseSens:0.000}");
                if (entry.AimingStyle.Length > 0)
                    sub += L.F($" · {entry.AimingStyle}{(entry.MousepadWidthCm > 0 && entry.MousepadHeightCm > 0 ? $" · {entry.MousepadWidthCm:0.00} × {entry.MousepadHeightCm:0.00} cm pad" : "")}");

                var button = new VButton
                {
                    Label = L.F($"#{rowNumber:0000}  {sens}"),
                    Sub = sub,
                    Kind = VButton.Look.Select,
                    Selected = selected,
                    K = K,
                    FontPx = 15,
                    SubPx = 11,
                    Align = HorizontalAlignment.Left,
                    CustomMinimumSize = new Vector2(0, 62 * K),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                button.TooltipText = L.Raw(entry.FilePath);
                button.Pressed += () => SelectEntry(entry);
                listBody.AddChild(button);
            }
        }

        if (unreadableFiles > 0)
        {
            var note = Lbl(L.F($"{unreadableFiles} unreadable telemetry file(s) were skipped. They were not deleted or modified."),
                UiTheme.Body, 12, UiTheme.Warn);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            listBody.AddChild(note);
        }
    }

    void SelectEntry(RawAccelSensHistoryEntry entry)
    {
        selectedEntry = entry;
        selectedPath = entry.FilePath;
        selectedTelemetry = RawAccelSensHistoryStore.LoadDetails(entry.FilePath);
        trialPage = movementPage = eventPage = 0;
        RenderLedger();
        RenderDetails();
    }

    void RenderDetails()
    {
        if (detailBody == null) return;
        Clear(detailBody);

        var entry = selectedEntry;
        var telemetry = selectedTelemetry;
        if (entry == null || telemetry == null)
        {
            detailBody.AddChild(Lbl("SELECT A TEST", UiTheme.Display, 26, UiTheme.Text));
            detailBody.AddChild(Lbl("The original telemetry could not be loaded. The file remains untouched; use REFRESH after checking its path and permissions.",
                UiTheme.Body, 14, UiTheme.Warn));
            if (entry != null) AddNote(detailBody, entry.FilePath, UiTheme.Faint);
            return;
        }

        var title = HBox(10 * K);
        var titleColumn = VBox(2 * K);
        titleColumn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleColumn.AddChild(Lbl(entry.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv), UiTheme.Display, 23, UiTheme.Text));
        titleColumn.AddChild(Lbl(L.F($"{entry.ProfileName} · {entry.InputMode} · DPI {entry.Dpi} · polling {entry.PollingHz} Hz"),
            UiTheme.Body, 13, UiTheme.Dim));
        title.AddChild(titleColumn);
        title.AddChild(Btn("EXPORT FULL JSON", VButton.Look.Secondary, ExportSelected, 170, 40, 13));
        detailBody.AddChild(title);

        AddSection(detailBody, "TEST OVERVIEW", UiTheme.Accent);
        AddRow(detailBody, "Result / confidence",
            $"{(entry.Aborted ? "INCOMPLETE · " : "")}{Value(entry.RunStatus)} · {Value(entry.Confidence)}",
            entry.Aborted ? UiTheme.Warn : UiTheme.Good);
        AddRow(detailBody, "Session start / duration",
            $"{entry.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {telemetry.DurationSeconds:0.0}s");
        if (!string.IsNullOrWhiteSpace(entry.ExitReason))
            AddNote(detailBody, "Exit: " + entry.ExitReason, entry.Aborted ? UiTheme.Warn : UiTheme.Dim);
        AddRow(detailBody, "Starting / recommended / best observed Base Sens",
            $"{entry.StartingBaseSens:0.000} / {entry.RecommendedBaseSens:0.000} / {entry.BestObservedBaseSens:0.000}");
        AddRow(detailBody, "Near-best tested Base Sens band",
            $"{entry.NearBestMin:0.000}–{entry.NearBestMax:0.000}");
        AddRow(detailBody, "Change / search",
            $"{entry.ChangePercent:+0.0;-0.0;0.0}% · {entry.SearchSteps} step(s) · {entry.DecisiveSteps} decisive");
        AddRow(detailBody, "Playstyle / physical mousepad",
            $"{Value(entry.AimingStyle)} · {(entry.MousepadWidthCm > 0 && entry.MousepadHeightCm > 0 ? $"{entry.MousepadWidthCm:0.00} × {entry.MousepadHeightCm:0.00} cm" : "not set")}");
        AddRow(detailBody, "Base Sens search width",
            entry.BaseSensRangePadCm > 0 ? $"{entry.BaseSensRangePadCm} cm usable width" : "automatic / not specified");
        AddRow(detailBody, "Raw Accel profile / input mode",
            $"{Value(entry.ProfileName)} · {Value(entry.InputMode)}");
        AddRow(detailBody, "Profile manually confirmed",
            entry.ProfileManuallyConfirmed ? "YES (manual confirmation only)" : "NO");
        AddNote(detailBody, entry.ProfileSelectionStatus);
        AddRow(detailBody, "Hardware / pre-driver movement",
            entry.HardwareMovementAvailable ? "Available" : "Not captured in this build",
            entry.HardwareMovementAvailable ? UiTheme.Good : UiTheme.Warn);
        AddNote(detailBody, entry.HardwareMovementStatus);
        AddRow(detailBody, "Saved data counts",
            $"{entry.StageCount:N0} stages · {entry.BlockCount:N0} blocks · {entry.TrialCount:N0} trials · {entry.MovementSamples:N0} movement frames · {entry.EventCount:N0} events");
        if (entry.Aborted) AddNote(detailBody, entry.AbortReason, UiTheme.Warn);

        AddSection(detailBody, "FLICK SKILL", UiTheme.Teal);
        AddRow(detailBody, "Hit rate / hits",
            $"{Fmt(entry.FlickHitRatePercent)}% · {entry.FlickHits:N0}/{entry.FlickTrials:N0}");
        AddRow(detailBody, "Median movement time (hits only)", $"{Fmt(entry.MedianFlickMovementMs)} ms");

        AddSection(detailBody, "MICRO-ADJUSTMENT SKILL", UiTheme.Warn);
        AddRow(detailBody, "Hit rate / hits",
            $"{Fmt(entry.MicroHitRatePercent)}% · {entry.MicroHits:N0}/{entry.MicroTrials:N0}");
        AddRow(detailBody, "Median movement / mean settle",
            $"{Fmt(entry.MedianMicroMovementMs)} ms / {Fmt(entry.MeanMicroSettleMs)} ms");
        AddRow(detailBody, "Mean click error", $"{Fmt(entry.MeanMicroClickErrorRadii)} target radii");
        AddRow(detailBody, "Overshoots / exits",
            $"{entry.MicroOvershoots:N0} / {entry.MicroExits:N0}");
        AddRow(detailBody, "Undershoots",
            entry.HasUndershootData
                ? $"{entry.MicroUndershoots:N0}/{entry.MicroUndershootSamples:N0} · {Fmt(entry.MicroUndershootRatePercent)}%"
                : "NOT RECORDED BY THIS TEST VERSION",
            entry.HasUndershootData ? UiTheme.Text : UiTheme.Warn);
        AddNote(detailBody, "Undershoot is a directional target-geometry proxy from the game-space aim path. It is not physical hand movement and is not Raw Accel's pre-driver input.");

        AddSection(detailBody, "TRACKING SKILL", UiTheme.Good);
        AddRow(detailBody, "On-target time", $"{Fmt(entry.TrackingOnTargetPercent)}%");
        AddRow(detailBody, "Mean angular error / mean target radius",
            $"{Fmt(entry.MeanTrackingErrorDegrees)}° / {Fmt(entry.MeanTargetRadiusDegrees)}°");
        AddNote(detailBody, $"Tracking samples: {telemetry.AppliedMovement.Count(x => x.Task == "tracking"):N0} game-applied frames.");

        if (telemetry.Profile is { } profile)
            AddRawAccelProfile(detailBody, profile);
        else
        {
            AddSection(detailBody, "PROFILE SNAPSHOT · READ ONLY", UiTheme.Warn);
            AddNote(detailBody, telemetry.RawAccelProfileStatus.Length > 0
                ? telemetry.RawAccelProfileStatus
                : "No Raw Accel settings.json snapshot was available for this run.");
        }
        AddSearchDecision(detailBody, telemetry);
        AddCurveLedger(detailBody, telemetry);
        AddStageLedger(detailBody, telemetry);
        AddBlockLedger(detailBody, telemetry);
        AddTrialLedger(detailBody, telemetry);
        AddMovementPage(detailBody, telemetry);
        AddEventPage(detailBody, telemetry);
    }

    void AddRawAccelProfile(VBoxContainer parent, RawAccelProfileSnapshot profile)
    {
        AddSection(parent, "PROFILE SNAPSHOT · READ ONLY", UiTheme.Teal);
        AddRow(parent, "Profile / input mode", $"{Value(profile.Name)} · {Value(profile.InputMode)}");
        AddRow(parent, "Output DPI / Y:X / L:R / U:D",
            $"{profile.OutputDpi:0.###} · {profile.YxOutputDpiRatio:0.###} · {profile.LrOutputDpiRatio:0.###} · {profile.UdOutputDpiRatio:0.###}");
        AddRow(parent, "Domain X/Y · Range X/Y",
            $"{profile.DomainX:0.###}/{profile.DomainY:0.###} · {profile.RangeX:0.###}/{profile.RangeY:0.###}");
        AddRow(parent, "Lp norm / input speed cap", $"{profile.LpNorm:0.###} / {profile.InputSpeedCap:0.###}");
        AddRow(parent, "Input / scale / output half-life",
            $"{profile.InputSmoothHalfLife:0.###} / {profile.ScaleSmoothHalfLife:0.###} / {profile.OutputSmoothHalfLife:0.###} ms");
        AddRow(parent, "Rotation / angle snapping",
            $"{profile.RotationDegrees:0.###}° / {profile.AngleSnappingDegrees:0.###}°");
        AddRow(parent, "Input speed floor",
            Value(profile.InputSpeedFloorAssumption));
        AddAxis(parent, "X", profile.ModeX, profile.GainX, profile.SyncSpeedX, profile.MotivityX, profile.GammaX,
            profile.SmoothX, profile.DomainX, profile.RangeX, UiTheme.Teal);
        AddAxis(parent, "Y", profile.ModeY, profile.GainY, profile.SyncSpeedY, profile.MotivityY, profile.GammaY,
            profile.SmoothY, profile.DomainY, profile.RangeY, UiTheme.Warn);
        AddNote(parent, profile.InputSpeedFloorAssumption);
    }

    void AddAxis(VBoxContainer parent, string axis, string mode, bool gain, double syncSpeed,
        double motivity, double gamma, double smooth, double domain, double range, Color tint)
    {
        AddSection(parent, $"{axis} AXIS · {Value(mode).ToUpperInvariant()}", tint);
        AddRow(parent, $"{axis} processing / Sync Speed", $"{(gain ? "Gain" : "Velocity")} · {syncSpeed:0.###}");
        AddRow(parent, "Motivity / Gamma / Smooth", $"{motivity:0.###} / {gamma:0.###} / {smooth:0.###}");
        AddRow(parent, "Domain / Range", $"{domain:0.###} / {range:0.###}");
    }

    void AddSearchDecision(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        if (telemetry.SearchResult is { } result)
        {
            AddSection(parent, "SEARCH DECISION · BASE SENS", UiTheme.Accent);
            AddRow(parent, "Starting / recommended / best observed",
                $"{result.StartingBaseSens:0.000} / {result.RecommendedBaseSens:0.000} / {result.BestObservedBaseSens:0.000}");
            AddRow(parent, "Initial Base Sens limits",
                $"{result.InitialMinimumBaseSens:0.000}–{result.InitialMaximumBaseSens:0.000}");
            AddRow(parent, "Overall Base Sens limits",
                $"{result.MinimumBaseSens:0.000}–{result.MaximumBaseSens:0.000}");
            AddRow(parent, "Every tested Base Sens",
                result.TestedBaseSens.Count > 0
                    ? string.Join(" · ", result.TestedBaseSens.Select(x => x.ToString("0.000", Inv)))
                    : "NOT RECORDED");
            AddRow(parent, "Near-best tested Base Sens values",
                result.CompetitiveBaseSens.Count > 0
                    ? string.Join(" · ", result.CompetitiveBaseSens.Select(x => x.ToString("0.000", Inv)))
                    : "NOT RECORDED");
            AddRow(parent, "Flick / Micro preferred Base Sens",
                $"{Fmt(result.FlickBestBaseSens)} / {Fmt(result.MicroBestBaseSens)}");
            AddRow(parent, "Search steps / decisive / direction flips",
                $"{result.SearchSteps} / {result.DecisiveSteps} / {result.DirectionFlips}");
            AddRow(parent, "Final confirmation",
                result.Confirmed ? $"YES · t={Fmt(result.ConfirmationT)}σ" : "NOT CONFIRMED",
                result.Confirmed ? UiTheme.Good : UiTheme.Warn);
            AddRow(parent, "Search limit / Micro / protocol",
                $"{(result.AtSearchLimit ? "AT LIMIT" : "WITHIN LIMIT")} · {(result.MicroEnabled ? "MICRO ON" : "MICRO OFF")} · {(result.ShortProtocol ? "SHORT" : "FULL")}");
            AddRow(parent, "Playstyle / physical mousepad",
                $"{Value(result.AimingStyle)} · {(result.MousepadWidthCm > 0 && result.MousepadHeightCm > 0 ? $"{result.MousepadWidthCm:0.00} × {result.MousepadHeightCm:0.00} cm" : "not set")}");
            AddRow(parent, "Base Sens search width",
                result.BaseSensRangePadCm > 0 ? $"{result.BaseSensRangePadCm} cm usable width" : "automatic / not specified");
            if (result.Aborted) AddNote(parent, result.AbortReason, UiTheme.Warn);
        }

        if (telemetry.Comparison is { } compare)
        {
            AddSection(parent, "MANUAL TWO-VALUE COMPARISON", UiTheme.Teal);
            AddRow(parent, "Base Sens A / B / suggestion",
                $"{compare.SensA:0.000} / {compare.SensB:0.000} / {compare.SuggestedBaseSens:0.000}");
            AddRow(parent, "Winner / confidence / t statistic",
                $"{(compare.Winner < 0 ? "NO CLEAR WINNER" : compare.Winner == 0 ? "A" : "B")} · {Value(compare.Confidence)} · {compare.TStatistic:+0.00;-0.00}");
            AddRow(parent, "Difference / standard error",
                $"{compare.Difference:+0.000;-0.000} / {compare.StandardError:0.000}");
            AddRow(parent, "Flick hit rate A / B",
                $"{compare.FlickHitPercentA:0.0}% / {compare.FlickHitPercentB:0.0}%");
            AddRow(parent, "Flick median movement A / B",
                $"{compare.FlickMedianMsA:0.0} / {compare.FlickMedianMsB:0.0} ms");
            AddRow(parent, "Micro hit rate A / B",
                $"{compare.MicroHitPercentA:0.0}% / {compare.MicroHitPercentB:0.0}%");
            AddRow(parent, "Micro settle A / B",
                $"{compare.MicroSettleMsA:0.0} / {compare.MicroSettleMsB:0.0} ms");
            AddRow(parent, "Tracking on-target A / B",
                $"{compare.TrackingOnPercentA:0.0}% / {compare.TrackingOnPercentB:0.0}%");
            if (compare.Aborted) AddNote(parent, "Comparison was aborted.", UiTheme.Warn);
        }
    }

    void AddCurveLedger(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        var curve = telemetry.TheoreticalCurve;
        if (curve.Count == 0) return;
        AddSection(parent, $"THEORETICAL SYNCHRONOUS CURVE · {curve.Count:N0} SAMPLES", UiTheme.Teal);
        AddNote(parent, "Each X value is input speed divided by that axis's Sync Speed. These are calculated profile samples, not measured mouse movement.");
        for (int i = 0; i < curve.Count; i++)
        {
            var point = curve[i];
            AddRow(parent, $"CURVE {i + 1:000} · SPEED / SYNC {point.InputSpeedSyncRatio:0.000}",
                $"X {point.HorizontalMultiplier:0.000}× · Y {point.VerticalMultiplier:0.000}×");
        }
    }

    void AddStageLedger(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        AddSection(parent, $"STAGE LEDGER · {telemetry.Stages.Count:N0} STAGE(S)", UiTheme.Accent);
        for (int i = 0; i < telemetry.Stages.Count; i++)
        {
            var stage = telemetry.Stages[i];
            var card = LedgerCard(parent, $"STAGE {i + 1:000} · {(stage.Compare ? "COMPARE" : stage.Confirm ? "FINAL CONFIRMATION" : "SEARCH")}");
            AddRow(card, "Step / centre / half-width", $"{stage.Step} · {stage.Centre:0.000} · {stage.HalfWidth:0.000}");
            AddRow(card, "Sensitivity 0 / 1", $"{stage.Sens0:0.000} / {stage.Sens1:0.000}");
            AddRow(card, "Winner / accuracy", $"{stage.Winner} · {stage.Accuracy:0.0}%");
            AddRow(card, "Difference / SE / t", $"{stage.Difference:+0.000;-0.000} / {stage.StandardError:0.000} / {stage.TStatistic:+0.00;-0.00}");
            AddRow(card, "Flick t / Micro t / Tracking t", $"{stage.FlickT:+0.00;-0.00} / {stage.MicroT:+0.00;-0.00} / {stage.TrackT:+0.00;-0.00}");
            AddRow(card, "Flick n0/n1 · Micro n0/n1 · Track n0/n1",
                $"{stage.FlickN0}/{stage.FlickN1} · {stage.MicroN0}/{stage.MicroN1} · {stage.TrackN0}/{stage.TrackN1}");
        }
    }

    void AddBlockLedger(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        AddSection(parent, $"BLOCK LEDGER · {telemetry.Blocks.Count:N0} BLOCK(S)", UiTheme.Teal);
        for (int i = 0; i < telemetry.Blocks.Count; i++)
        {
            var block = telemetry.Blocks[i];
            var card = LedgerCard(parent, $"BLOCK {i + 1:000} · STAGE {block.StageIndex + 1} · {block.BlindLabel}");
            AddRow(card, "Base Sens / mirrored", $"{block.BaseSens:0.000} · {(block.Mirrored ? "YES" : "NO")}");
            AddRow(card, "Tracking on-target / mean error / target radius",
                $"{block.TrackingOnPercent:0.0}% · {block.MeanErrorDeg:0.000}° · {block.MeanTargetRadiusDeg:0.000}°");
            AddRow(card, "Flick movement / flick samples", $"{block.MeanFlickMovementTimeMs:0.0} ms · {block.FlickSamples:N0}");
            AddRow(card, "Micro samples / settle", $"{block.MicroSamples:N0} · {block.MicroSettleMs:0.0} ms");
            var microTrials = telemetry.Trials.Where(x => x.Scored
                && x.StageIndex == block.StageIndex && x.BlockIndex == block.BlockIndex
                && string.Equals(x.Task, "micro", StringComparison.OrdinalIgnoreCase)).ToList();
            int classifiedUndershoots = microTrials.Count(x => x.Undershot == true);
            int classifiedMicroSamples = microTrials.Count(x => x.Undershot.HasValue);
            AddRow(card, "Micro overshoots / undershoots / exits",
                $"{block.MicroOvershoots:N0} / {classifiedUndershoots:N0}/{classifiedMicroSamples:N0} / {block.MicroExits:N0}");
            AddRow(card, "Composite block score", $"{block.Score:+0.000;-0.000}");
        }
    }

    void AddTrialLedger(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        var trials = telemetry.Trials;
        AddSection(parent, $"TRIAL LEDGER · {trials.Count:N0} TRIAL(S)", UiTheme.Warn);
        if (trials.Count == 0)
        {
            AddNote(parent, "This file contains no trial-level records.");
            return;
        }

        int pages = Math.Max(1, (trials.Count + TrialPageSize - 1) / TrialPageSize);
        trialPage = Math.Clamp(trialPage, 0, pages - 1);
        var pager = HBox(8 * K);
        pager.AddChild(Btn("PREVIOUS", VButton.Look.Secondary,
            () => { trialPage = Math.Max(0, trialPage - 1); RenderDetails(); }, 112, 32, 12));
        pager.AddChild(Lbl(L.F($"PAGE {trialPage + 1}/{pages} · {trials.Count:N0} TOTAL"), UiTheme.HudWide, 12, UiTheme.Dim));
        pager.AddChild(Btn("NEXT", VButton.Look.Secondary,
            () => { trialPage = Math.Min(pages - 1, trialPage + 1); RenderDetails(); }, 112, 32, 12));
        parent.AddChild(pager);

        foreach (var (trial, i) in trials.Select((value, index) => (value, index))
                     .Skip(trialPage * TrialPageSize).Take(TrialPageSize))
        {
            var card = LedgerCard(parent, $"TRIAL {i + 1:00000} · {trial.Task.ToUpperInvariant()} · BASE {trial.BaseSens:0.000}");
            AddRow(card, "Target ID / stage / block / condition",
                $"{trial.TargetId?.ToString(Inv) ?? "—"} · {trial.StageIndex + 1} · {trial.BlockIndex + 1} · {trial.Condition}");
            AddRow(card, "Amplitude / target radius", $"{trial.TargetAmplitudeDeg:0.000}° / {trial.TargetRadiusDeg:0.000}°");
            AddRow(card, "Movement / settle / click error",
                $"{trial.MovementTimeSeconds * 1000f:0.0} ms / {Fmt(trial.SettleMilliseconds)} ms / {trial.ErrorInTargetRadii:0.000} radii");
            AddRow(card, "Hit / scored / misses before hit",
                $"{(trial.Hit ? "HIT" : "MISS")} / {(trial.Scored ? "SCORED" : "WARM-UP")} / {trial.MissesBeforeHit}");
            string under = trial.Undershot == null ? "UNKNOWN / NOT RECORDED"
                : trial.Undershot.Value ? "YES" : "NO";
            AddRow(card, "Overshoot / undershoot / exits",
                $"{(trial.Overshot ? "YES" : "NO")} / {under} / {trial.Exits}",
                trial.Overshot || trial.Undershot == true ? UiTheme.Warn : UiTheme.Text);
        }
    }

    void AddMovementPage(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        var samples = telemetry.AppliedMovement;
        AddSection(parent, $"GAME-APPLIED MOVEMENT · {samples.Count:N0} FRAME(S)", UiTheme.Teal);
        AddNote(parent, "This is the input stream observed by ValTrainer after the Windows mouse-filter / driver path. It is not pre-driver physical hand movement.");
        if (samples.Count == 0) return;

        int pages = Math.Max(1, (samples.Count + StreamPageSize - 1) / StreamPageSize);
        movementPage = Math.Clamp(movementPage, 0, pages - 1);
        AddPager(parent, movementPage, pages, samples.Count,
            () => { movementPage = Math.Max(0, movementPage - 1); RenderDetails(); },
            () => { movementPage = Math.Min(pages - 1, movementPage + 1); RenderDetails(); });

        foreach (var (sample, i) in samples.Select((value, index) => (value, index))
                     .Skip(movementPage * StreamPageSize).Take(StreamPageSize))
        {
            AddRow(parent, $"FRAME {i + 1:000000} · {sample.Task} · {sample.T:0.000}s",
                $"Base {sample.BaseSens:0.000} · Δ {sample.AppliedDx:0.###}/{sample.AppliedDy:0.###} · {sample.AppliedDeltaMagnitudePerSecond:0.0}/s · err {sample.TargetErrorDeg:0.000}° · {(sample.OnTarget ? "ON" : "OFF")}{(sample.Clicked ? " · CLICK" : "")}");
        }
    }

    void AddEventPage(VBoxContainer parent, RawAccelSessionTelemetry telemetry)
    {
        var events = telemetry.Events;
        AddSection(parent, $"EVENT STREAM · {events.Count:N0} EVENT(S)", UiTheme.Dim);
        if (events.Count == 0) return;

        int pages = Math.Max(1, (events.Count + StreamPageSize - 1) / StreamPageSize);
        eventPage = Math.Clamp(eventPage, 0, pages - 1);
        AddPager(parent, eventPage, pages, events.Count,
            () => { eventPage = Math.Max(0, eventPage - 1); RenderDetails(); },
            () => { eventPage = Math.Min(pages - 1, eventPage + 1); RenderDetails(); });

        foreach (var (evt, i) in events.Select((value, index) => (value, index))
                     .Skip(eventPage * StreamPageSize).Take(StreamPageSize))
            AddRow(parent, $"EVENT {i + 1:000000} · {evt.T:0.000}s · {evt.Kind}",
                $"A {evt.A:0.###} · B {evt.B:0.###}");
    }

    void AddPager(VBoxContainer parent, int current, int pages, int total, Action previous, Action next)
    {
        var pager = HBox(8 * K);
        var prev = Btn("PREVIOUS", VButton.Look.Secondary, previous, 112, 32, 12);
        var nextButton = Btn("NEXT", VButton.Look.Secondary, next, 112, 32, 12);
        prev.Disabled = current <= 0;
        nextButton.Disabled = current >= pages - 1;
        pager.AddChild(prev);
        pager.AddChild(Lbl(L.F($"PAGE {current + 1}/{pages} · {total:N0} TOTAL"), UiTheme.HudWide, 12, UiTheme.Dim));
        pager.AddChild(nextButton);
        parent.AddChild(pager);
    }

    void ExportSelected()
    {
        if (selectedEntry == null || !File.Exists(selectedEntry.FilePath)) return;
        var picker = new FileDialog
        {
            Title = L.T("Export full Raw Accel telemetry JSON"),
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true,
            CurrentFile = Path.GetFileName(selectedEntry.FilePath),
        };
        picker.AddFilter("*.ratt.json", L.T("Raw Accel telemetry JSON"));
        picker.FileSelected += destination =>
        {
            try
            {
                File.Copy(selectedEntry.FilePath, destination, overwrite: true);
                Log.Info($"[rawaccel-history] exported {selectedEntry.FilePath} to {destination}");
            }
            catch (Exception ex) { Log.Error($"[rawaccel-history] export failed: {ex.Message}"); }
            picker.QueueFree();
        };
        picker.Canceled += () => picker.QueueFree();
        AddChild(picker);
        picker.PopupCenteredRatio(0.72f);
    }

    VBoxContainer LedgerCard(VBoxContainer parent, string title)
    {
        var card = new VPanel { Title = L.T(title), K = K, Pad = 10, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var body = VBox(1 * K);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        card.AddChild(body);
        parent.AddChild(card);
        return body;
    }

    void AddSection(VBoxContainer parent, string title, Color tint)
    {
        var label = Lbl(title, UiTheme.HudWide, 14, tint);
        label.CustomMinimumSize = new Vector2(0, 27 * K);
        parent.AddChild(label);
    }

    void AddRow(VBoxContainer parent, string label, string value, Color? color = null)
    {
        parent.AddChild(new InfoRow
        {
            K = K,
            H = 30,
            Label = L.N(label),
            Tooltip = ArchiveTooltip(label),
            Value = () => value,
            ValueColor = () => color ?? UiTheme.Text,
            Stripe = parent.GetChildCount() % 2 == 0,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        });
    }

    string ArchiveTooltip(string label)
    {
        string key = label.Trim().ToUpperInvariant();
        // Archive-specific definitions take precedence over similarly named general Flick metrics.
        if (key.Contains("MICRO OVERSHOOTS") || key.Contains("MICRO UNDER"))
            return "Micro overshoot / undershoot are directional classifications of the game-space target-relative aim path. Undershoot rate uses only scored trials with a classifiable direction; exits count target departures. These are not physical hand-input measurements.";
        if (key.Contains("MEAN SETTLE"))
            return "This recorded value is the time from trial start to the first frame that the target was entered. It is a first-entry proxy, not a stable on-target dwell measurement.";
        string? glossary = RunMetricCatalog.TooltipForVisibleText(label);
        if (!string.IsNullOrWhiteSpace(glossary)) return glossary;
        if (key.Contains("RUN STATUS") || key.Contains("RESULT / CONFIDENCE"))
            return "Final state and decision metadata from this exact Raw Accel Sens Finder session. Interrupted / aborted sessions remain in the archive and must not be interpreted as completed recommendations.";
        if (key.Contains("SESSION START") || key.Contains("STARTED / ENDED"))
            return "Wall-clock start time and elapsed duration recorded by the session sidecar. These timestamps describe the run, not reaction time.";
        if (key.Contains("HARDWARE") || key.Contains("PRE-DRIVER"))
            return "No verified pre-driver physical movement channel is available in this archive build. Game-applied movement can already include driver transformation; the Raw Input ExtraInformation value remains an unverified candidate.";
        if (key.Contains("MEDIAN MOVEMENT TIME"))
            return "Median target-acquisition time for scored successful trials only. Timed-out / missed trials are not included in this median.";
        if (key.Contains("BASE SENS") || key.Contains("SENSITIVITY"))
            return "Base Sens is the game's constant base sensitivity before Raw Accel's velocity-dependent curve. It is not the final effective sensitivity at every movement speed.";
        if (key.Contains("MOVEMENT / SETTLE / CLICK ERROR"))
            return "Movement time is measured from trial onset; the stored settle field is first target entry; click error is normalized by the target radius. It is not a physical hand movement duration.";
        if (key.Contains("TARGET ID") || key.Contains("STAGE") || key.Contains("BLOCK") || key.Contains("CONDITION"))
            return "Identifiers link this trial to its target, test stage, candidate block and comparison condition in the original Raw Accel session.";
        if (key.Contains("GAME-APPLIED MOVEMENT") || key.Contains("APPLIED Δ") || key.Contains("OBSERVED Δ"))
            return "Per-frame values observed by ValTrainer after the Windows mouse-filter / driver path. They may already include Raw Accel and must not be treated as pre-driver physical HID counts.";
        if (key.Contains("EVENT") || key.Contains("A / B"))
            return "Timestamped event from the original session sidecar. A and B are preserved numeric payloads; their meaning depends on the event kind and is not guessed by the archive.";
        if (key.Contains("ROTATION") || key.Contains("ANGLE SNAP"))
            return "These are read-only values from the imported Raw Accel profile snapshot. Non-zero rotation / angle snapping may be outside the validated theoretical processor's supported subset.";
        if (key.Contains("INPUT SPEED FLOOR"))
            return "The configured input-speed floor assumption used by this profile snapshot; it is not a measured speed from the mouse.";
        return "Read-only value captured in this Raw Accel Sens Finder session. Consult the linked source Replay and original .ratt.json sidecar for the full time series.";
    }

    void AddNote(VBoxContainer parent, string note, Color? color = null)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        var label = Lbl(note, UiTheme.Body, 12.5f, color ?? UiTheme.Dim);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.TooltipText = RunMetricCatalog.TooltipForVisibleText(note) ?? "";
        parent.AddChild(label);
    }

    static void Clear(Node parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    static string Fmt(double? value) =>
        value is { } v && double.IsFinite(v) ? v.ToString("0.###", Inv) : "—";
    static string Fmt(float? value) =>
        value is { } v && float.IsFinite(v) ? v.ToString("0.###", Inv) : "—";
}
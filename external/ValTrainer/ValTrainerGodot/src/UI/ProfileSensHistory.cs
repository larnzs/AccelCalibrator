using System.IO;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Game.Replay;

namespace ValTrainer.UI;

/// <summary>
/// Coach → Sensitivity → "Your sens history" (Discord suggestion): which sens of the player's own run history they score
/// best with, drill by drill (<see cref="SensHistory"/>). A tab of the sensitivity panel, so the screen keeps its layout.
/// COMPARE BY switches the buckets to the runs' DPI, polling rate or full setup (sens + DPI + polling rate; also a
/// Discord suggestion). Runs without the value are one "unknown" row that is never compared.
/// </summary>
public partial class ProfileScreen
{
    /// <summary>The sensitivity panel shows the history tab (static: survives a rebuild and reopening the screen).</summary>
    static bool showSensHistory = Main.I?.Dev == true && Core.CmdLine.Has("--sens-history");

    /// <summary>True when the detailed per-test Sens Finder log is selected.</summary>
    static bool showSensTestLog;

    enum SensTestFilter { All, Standard, RawAccel }
    static SensTestFilter sensTestFilter;

    /// <summary>What the history compares (dev "--sens-history-by dpi|polling|setup" for screenshots).</summary>
    static SensHistory.By historyBy = (Main.I?.Dev == true ? Core.CmdLine.DevAfter("--sens-history-by") : null) switch
    {
        "dpi" => SensHistory.By.Dpi,
        "polling" => SensHistory.By.Polling,
        "setup" => SensHistory.By.Setup,
        _ => SensHistory.By.Sens,
    };

    const int HistoryRows = 4;
    const int SensTestRowsPageSize = 10;
    static int sensTestRowsLimit = SensTestRowsPageSize;

    /// <summary>RECOMMENDATION | YOUR SENS HISTORY | TEST LOG tabs on top of the sensitivity panel.</summary>
    Control SensTabs(bool history, bool testLog = false)
    {
        float k = K;
        var row = new HFlowContainer();
        row.AddThemeConstantOverride("h_separation", (int)(8 * k));
        row.AddThemeConstantOverride("v_separation", (int)(6 * k));
        VButton Tab(string label, bool on, bool toHistory, bool toTestLog, float w)
        {
            var b = new VButton { Label = label, Kind = VButton.Look.Select, Selected = on, K = k, FontPx = 14, CustomMinimumSize = new Vector2(w * k, 34 * k) };
            b.Pressed += () =>
            {
                if (toTestLog && !StandaloneSensitivity)
                {
                    OpenSensTestHistory();
                    return;
                }
                if (showSensHistory == toHistory && showSensTestLog == toTestLog) return;
                showSensHistory = toHistory;
                showSensTestLog = toTestLog;
                if (toTestLog) RequestSensFinderHistory();
                else if (StandaloneSensitivity)
                {
                    if (profile == null) CoachData.Request();
                    if (archiveData == null && archiveDataTask == null) RequestArchiveData();
                }
                Rebuild();
            };
            return b;
        }
        row.AddChild(Tab(L.N("RECOMMENDATION"), !history, false, false, 190));
        var h = Tab(L.N("YOUR SENS HISTORY"), history && !testLog, true, false, 210);
        h.TooltipText = L.T("Which of the sensitivities you've played you score best with, drill by drill");
        row.AddChild(h);
        var log = Tab(L.N("TEST LOG"), testLog, true, true, 120);
        log.TooltipText = L.T("Every saved Sens Finder test, with candidate metrics and overshoot / undershoot diagnostics");
        row.AddChild(log);
        return row;
    }

    /// <summary>COMPARE BY: SENS | DPI | POLLING | FULL SETUP.</summary>
    Control HistoryByRow()
    {
        float k = K;
        var row = new HFlowContainer();
        row.AddThemeConstantOverride("h_separation", (int)(6 * k));
        row.AddThemeConstantOverride("v_separation", (int)(6 * k));
        var cap = Lbl(L.T("COMPARE BY"), UiTheme.HudWide, 11, UiTheme.Dim);
        cap.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(cap);
        row.AddChild(Spacer(4 * k, 0));
        void Opt(string label, SensHistory.By by, float w, string tip)
        {
            var b = new VButton { Label = label, Kind = VButton.Look.Select, Selected = historyBy == by, K = k, FontPx = 12, CustomMinimumSize = new Vector2(w * k, 28 * k) };
            b.TooltipText = tip;
            b.Pressed += () =>
            {
                if (historyBy == by) return;
                historyBy = by;
                Rebuild();
            };
            row.AddChild(b);
        }
        Opt(L.N("SENS"), SensHistory.By.Sens, 80, L.T("Group your runs by sensitivity (in cm/360, so a DPI change with the same cm/360 is the same sens)"));
        Opt(L.N("DPI"), SensHistory.By.Dpi, 70, L.T("Group your runs by the mouse DPI they were played at"));
        Opt(L.N("POLLING RATE"), SensHistory.By.Polling, 130, L.T("Group your runs by the mouse polling rate set in ValTrainer when they were played"));
        Opt(L.N("FULL SETUP"), SensHistory.By.Setup, 120, L.T("Group your runs by sens + DPI + polling rate together"));
        return row;
    }

    Control SensHistoryPanel(SensHistory h)
    {
        float k = K;
        var panel = new VPanel { Title = "SENSITIVITY", Caption = HistoryCaption(h), K = k };
        var v = VBox(10 * k);
        panel.AddChild(v);
        v.AddChild(SensTabs(true));
        v.AddChild(HistoryByRow());

        var (head, col) = HistoryHeadline(h);
        v.AddChild(Para(head, UiTheme.Display, 24, col));
        if (HistoryText(h) is { Length: > 0 } text) v.AddChild(Para(text, UiTheme.Body, 15, new Color(UiTheme.Text, 0.85f)));

        var rows = HistoryRowsOf(h, StandaloneSensitivity);
        if (rows.Count >= 2)
        {
            v.AddChild(new DrawBox { CustomMinimumSize = new Vector2(0, (24 + 40 * rows.Count) * k), OnDraw = d => DrawHistory(d, h, rows) });
            int hidden = h.Buckets.Count - rows.Count;
            if (hidden > 0)
                v.AddChild(Para(h.Grouping == SensHistory.By.Sens
                    ? L.P(hidden, $"+{hidden} more sens with only a few runs", $"+{hidden} more sens with only a few runs")
                    : L.P(hidden, $"+{hidden} more setup with only a few runs", $"+{hidden} more setups with only a few runs"), UiTheme.Body, 12.5f, UiTheme.Faint));
        }

        var row = HBox(12 * k);
        v.AddChild(row);
        if (h.Grouping == SensHistory.By.Sens && h.Result is SensHistory.Verdict.OneSens or SensHistory.Verdict.NoRuns or SensHistory.Verdict.NotEnough)
        {
            var finder = Btn("RUN SENS FINDER", VButton.Look.Secondary, () => CoachData.StartDrill("sensfinder"), 220, 44, 18);
            finder.TooltipText = L.T("Blind A/B test of sensitivities with flicks + tracking (about 15 minutes)");
            finder.Disabled = !CoachData.HasDrill("sensfinder");
            row.AddChild(finder);
        }
        string noteText = L.F($"Each drill is compared only with your own runs of the same drill, difficulty and gun. A sens needs {SensHistory.MinRuns} runs over {SensHistory.MinDrills} drills before it's judged.");
        if (h.Grouping != SensHistory.By.Sens)
            noteText = L.F($"Each drill is compared only with your own runs of the same drill, difficulty and gun. A setup needs {SensHistory.MinRuns} runs over {SensHistory.MinDrills} drills before it's judged; runs without the value aren't compared.");
        var note = Para(noteText, UiTheme.Body, 12.5f, UiTheme.Faint);
        note.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(note);
        return panel;
    }

    /// <summary>Latest Raw Accel Base Sens recommendation, separate from the game's standard sensitivity advice.</summary>
    Control? RawAccelRecommendationPanel()
    {
        float k = K;
        if (sensFinderReports == null)
        {
            var loading = new VPanel { Title = "RAW ACCEL BASE SENS", Caption = "LOADING SAVED TEST HISTORY", K = k, Pad = 14 };
            loading.AddChild(Lbl("Reading Sens Finder reports in the background…", UiTheme.Body, 12, UiTheme.Dim));
            return loading;
        }
        var latest = sensFinderReports
            .Where(x => x.ModeKey == "rawaccel_sensfinder"
                && x.RawAccelSearchResult is { Aborted: false, RecommendedBaseSens: > 0 })
            .OrderByDescending(x => x.StartedAtUtc)
            .FirstOrDefault();
        if (latest?.RawAccelSearchResult is not { } result) return null;

        var panel = new VPanel
        {
            Title = "RAW ACCEL BASE SENS",
            Caption = L.F($"latest test · {latest.StartedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {result.Confidence} confidence"),
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var body = VBox(8 * k);
        panel.AddChild(body);

        var metrics = new GridContainer
        {
            Columns = GetViewportRect().Size.X < 1100 || !StandaloneSensitivity ? 2 : 4,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        metrics.AddThemeConstantOverride("h_separation", (int)(16 * k));
        metrics.AddThemeConstantOverride("v_separation", (int)(12 * k));
        void Metric(string title, string value, Color tint)
        {
            var block = VBox(2 * k);
            block.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            block.AddChild(Para(L.N(title), UiTheme.HudWide, 10.5f, UiTheme.Dim));
            block.AddChild(Para(value, UiTheme.Display, 25, tint));
            metrics.AddChild(block);
        }

        Metric("RECOMMENDED BASE SENS", result.RecommendedBaseSens.ToString("0.000", Inv), UiTheme.Good);
        Metric("BEST OBSERVED", result.BestObservedBaseSens.ToString("0.000", Inv), UiTheme.Teal);
        Metric("NEAR-BEST TESTED RANGE",
            latest.SensFinderPerformance is { HasCompetitiveRange: true } performance
                ? $"{performance.RangeMinSensitivity:0.000}–{performance.RangeMaxSensitivity:0.000}"
                : "NOT ESTABLISHED", UiTheme.Text);
        Metric("CHANGE FROM START", $"{result.ChangePercent:+0.0;-0.0;0.0}%", UiTheme.Text);
        body.AddChild(metrics);

        var profile = latest.RawAccelProfile;
        string profileLine = L.F($"Profile: {profile?.Name ?? latest.UserSelectedRawAccelProfile ?? "unknown"} · {result.AimingStyle} · {result.MousepadWidthCm} cm pad · {latest.Dpi} DPI");
        body.AddChild(Para(profileLine, UiTheme.Body, 13, UiTheme.Faint));
        var note = Para(L.T("Saving this value changes only ValTrainer's stored Raw Accel Base Sens. It does not edit Raw Accel settings.json or assign a profile to the driver."),
            UiTheme.Body, 12, UiTheme.Warn);
        body.AddChild(note);

        var actions = new HFlowContainer();
        actions.AddThemeConstantOverride("h_separation", (int)(10 * k));
        actions.AddThemeConstantOverride("v_separation", (int)(6 * k));
        VButton? use = null;
        use = Btn("USE AS SAVED BASE SENS", VButton.Look.Secondary, () =>
        {
            Main.I.Settings.RawAccelBaseSens = result.RecommendedBaseSens;
            Main.I.Settings.Save();
            if (use != null)
            {
                use.Label = "BASE SENS SAVED ✓";
                use.QueueRedraw();
            }
        }, 220, 38, 14);
        use.TooltipText = L.T("Store this recommendation in ValTrainer only. Raw Accel's driver configuration is not changed.");
        actions.AddChild(use);
        var openLog = Btn("VIEW TEST IN LOG", VButton.Look.Ghost, OpenSensTestHistory, 165, 38, 13);
        openLog.TooltipText = L.T("Open the detailed test log, including its replay and candidate-level metrics.");
        actions.AddChild(openLog);
        body.AddChild(actions);
        return panel;
    }

    /// <summary>Detailed, per-session Sens Finder history, separate from the aggregate drill-run sensitivity buckets.</summary>
    Control SensFinderTestHistoryPanel()
    {
        float k = K;
        if (sensFinderReports == null)
        {
            var loading = new VPanel { Title = "SENS FINDER TEST LOG", Caption = "LOADING SAVED TEST HISTORY", K = k, SizeFlagsVertical = SizeFlags.ExpandFill };
            loading.AddChild(Lbl("Reading saved Sens Finder reports in the background…", UiTheme.Body, 15, UiTheme.Dim));
            return loading;
        }
        var allReports = sensFinderReports;
        var reports = allReports.Where(r => SensFinderHistoryScopeFilter switch
        {
            ProfileScreen.SensFinderHistoryScope.Standard => r.ModeKey == "sensfinder",
            ProfileScreen.SensFinderHistoryScope.RawAccel => r.ModeKey == "rawaccel_sensfinder",
            _ => sensTestFilter switch
            {
                SensTestFilter.Standard => r.ModeKey == "sensfinder",
                SensTestFilter.RawAccel => r.ModeKey == "rawaccel_sensfinder",
                _ => true,
            },
        }).ToList();
        int candidateRows = reports.Sum(r => Math.Max(1, r.SensFinderPerformance?.Candidates.Count ?? 0));
        int replayCount = reports.Count(r => !string.IsNullOrWhiteSpace(r.ReplayFilePath));
        var replayAvailability = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool HasReplayCached(NativeSessionAnalysisReport report)
        {
            string? path = report.ReplayFilePath;
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (replayAvailability.TryGetValue(path, out bool available)) return available;
            available = File.Exists(path);
            replayAvailability[path] = available;
            return available;
        }
        var panel = new VPanel
        {
            Title = SensFinderHistoryScopeFilter switch
            {
                ProfileScreen.SensFinderHistoryScope.Standard => "STANDARD SENS FINDER HISTORY",
                ProfileScreen.SensFinderHistoryScope.RawAccel => "RAW ACCEL SENS FINDER HISTORY",
                _ => "SENS FINDER TEST LOG",
            },
            Caption = L.F($"{reports.Count} saved test(s) · {candidateRows} candidate row(s) · {replayCount} Replay link(s)"),
            K = k,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        var v = VBox(9 * k);
        panel.AddChild(v);
        if (SensFinderHistoryScopeFilter == null)
        {
            v.AddChild(SensTabs(true, true));
            v.AddChild(TestLogFilterRow());
        }
        if (!sensFinderHistoryComplete)
            v.AddChild(Para("CHECKING LEGACY TEST REPORTS IN THE BACKGROUND · NEWER INDEXED TESTS ARE ALREADY AVAILABLE",
                UiTheme.Body, 11, UiTheme.Dim));
        string testGuidance = SensFinderHistoryScopeFilter switch
        {
            ProfileScreen.SensFinderHistoryScope.Standard =>
                "Standard-only archive: each row is a candidate from the normal game-sensitivity experiment. Flick and Micro replay metrics use the game-observed target-relative aim path; no Raw Accel profile or Base Sens data is included.",
            ProfileScreen.SensFinderHistoryScope.RawAccel =>
                "Raw Accel-only archive: candidates are Base Sens values tested while the external driver remained active. Micro undershoot is a directional target-geometry proxy, not physical hand movement. Profile columns are read-only settings snapshots, not proof of active driver assignment.",
            _ =>
                "One row per tested sensitivity candidate. Flick and Micro replay over/undershoots come from the full-rate target-relative aim path. Raw Accel Micro Undershoot is a separate directional target-geometry proxy; its fraction shows classified samples / eligible samples. Use Replay to open the 3D Rewind at the first recorded trial for that candidate.",
        };
        v.AddChild(Para(L.T(testGuidance), UiTheme.Body, 13, UiTheme.Dim));
        if (SensFinderHistoryScopeFilter is null or ProfileScreen.SensFinderHistoryScope.RawAccel)
        {
            var archiveRow = new HFlowContainer();
            archiveRow.AddThemeConstantOverride("h_separation", (int)(8 * k));
            archiveRow.AddThemeConstantOverride("v_separation", (int)(6 * k));
            var archive = Btn("FULL RAW ACCEL TEST ARCHIVE", VButton.Look.Secondary,
                Main.I.ShowRawAccelHistory, 270, 38, 14);
            archive.TooltipText = L.T("Open every saved Raw Accel Sens Finder session with full profile, search, stage, block, trial, movement and event details.");
            archiveRow.AddChild(archive);
            archiveRow.AddChild(Btn("SYNCHRONOUS HISTORY", VButton.Look.Secondary,
                Main.I.ShowRawAccelSyncSettingsHistory, 220, 38, 14));
            v.AddChild(archiveRow);
        }

        if (reports.Count == 0)
        {
            if (!sensFinderHistoryComplete)
            {
                v.AddChild(Lbl("LOADING OLDER SENS FINDER REPORTS…", UiTheme.Display, 20, UiTheme.Text));
                v.AddChild(Para(L.T("The compact history index is empty. Older reports are being discovered from saved sidecars in the background."),
                    UiTheme.Body, 14, UiTheme.Faint));
            }
            else
            {
                v.AddChild(Lbl(L.N("NO SAVED SENS FINDER TESTS YET"), UiTheme.Display, 20, UiTheme.Text));
                v.AddChild(Para(L.T("Complete a Sens Finder test. Its detailed result will be added here automatically."),
                    UiTheme.Body, 14, UiTheme.Faint));
            }
            return panel;
        }

        // A readable session-first archive replaces the former 5,500px / 55-column grid.
        // Every captured field is retained, but grouped by session and by the task that produced it.
        var historyScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        var historyList = VBox(12 * k);
        historyList.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        historyScroll.AddChild(historyList);
        v.AddChild(historyScroll);

        float viewportWidth = GetViewportRect().Size.X;
        int sessionColumns = viewportWidth < 840f ? 1 : viewportWidth < 1220f ? 2 : 3;
        int summaryColumns = viewportWidth < 840f ? 1 : viewportWidth < 1220f ? 2 : 4;
        int detailColumns = viewportWidth < 840f ? 1 : viewportWidth < 1240f ? 2 : 3;
        int detailMetricColumns = viewportWidth < 680f ? 1 : 2;

        Control MetricTile(string label, string value, Color tint, string? tooltip = null)
        {
            var tile = VBox(2 * k);
            tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            tile.CustomMinimumSize = new Vector2(130 * k, 42 * k);
            var caption = Lbl(label, UiTheme.HudWide, 10.5f, UiTheme.Faint);
            caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (!string.IsNullOrWhiteSpace(tooltip)) caption.TooltipText = tooltip;
            var result = Lbl(value, UiTheme.Body, 13.5f, tint);
            result.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            result.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (!string.IsNullOrWhiteSpace(tooltip)) result.TooltipText = tooltip;
            tile.AddChild(caption);
            tile.AddChild(result);
            return tile;
        }

        GridContainer MetricGrid(int columns)
        {
            var grid = new GridContainer { Columns = columns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", (int)(10 * k));
            grid.AddThemeConstantOverride("v_separation", (int)(8 * k));
            return grid;
        }

        static string Number(double? value, string format = "0.0") =>
            value is { } n && double.IsFinite(n) ? n.ToString(format, Inv) : "—";
        static string HitRate(int hits, int trials, double? percent) =>
            trials > 0 ? $"{hits}/{trials} · {Number(percent, "0")}%" : "—";
        string StartSens(NativeSessionAnalysisReport report)
        {
            float value = report.ModeKey == "rawaccel_sensfinder"
                && report.UserConfiguredRawAccelBaseSensitivity is > 0
                ? report.UserConfiguredRawAccelBaseSensitivity.Value
                : report.StartingSensitivity;
            return value > 0 ? value.ToString("0.000", Inv) : "—";
        }

        int rowIndex = 0;
        foreach (var report in reports.OrderByDescending(x => x.StartedAtUtc))
        {
            if (rowIndex >= sensTestRowsLimit) break;

            var perf = report.SensFinderPerformance;
            var target = report.TargetPerformance;
            var candidates = perf?.Candidates.OrderBy(x => x.Sensitivity).ToList();
            int dpi = report.Dpi > 0 ? report.Dpi : perf?.Dpi ?? 0;
            bool isRaw = report.ModeKey == "rawaccel_sensfinder";
            string mode = isRaw ? "RAW ACCEL" : "STANDARD";
            string date = report.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
            string id = report.SessionId.Length > 8 ? report.SessionId[..8] : report.SessionId;
            string status = string.IsNullOrWhiteSpace(report.Status)
                ? "—" : report.Status.Replace('_', ' ').ToUpperInvariant();
            var rawResult = report.RawAccelSearchResult;
            var rawProfile = report.RawAccelProfile;

            var session = new VPanel
            {
                Title = $"{mode} · {date}",
                Caption = $"{(candidates?.Count ?? 0):N0} CANDIDATE(S) · SESSION {id} · {status}",
                K = k,
                Pad = 12,
                Fill = new Color(0.055f, 0.085f, 0.12f, 0.95f),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            historyList.AddChild(session);

            var sessionBody = VBox(9 * k);
            sessionBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            session.AddChild(sessionBody);

            var sessionMeta = MetricGrid(sessionColumns);
            sessionBody.AddChild(sessionMeta);
            void AddSessionMetric(string label, string value, Color? tint = null, string? tooltip = null)
            {
                AddMetric(sessionMeta, label, value, tint ?? UiTheme.Text, tooltip);
            }
            void AddMetric(GridContainer grid, string label, string value, Color tint, string? tooltip = null) =>
                grid.AddChild(MetricTile(label, value, tint, tooltip));

            AddSessionMetric("START SENS / BASE SENS", StartSens(report), UiTheme.Text);
            AddSessionMetric("MOUSE DPI", dpi > 0 ? dpi.ToString("N0", Inv) : "—", UiTheme.Text);
            AddSessionMetric("CONFIGURED POLLING", report.PollingRateHzConfigured > 0
                ? report.PollingRateHzConfigured.ToString(Inv) + " Hz" : "—", UiTheme.Text);
            AddSessionMetric("SESSION DURATION", report.DurationSeconds > 0
                ? TimeSpan.FromSeconds(report.DurationSeconds).ToString(@"m\:ss", Inv) : "—", UiTheme.Text);
            AddSessionMetric("SESSION ID", report.SessionId, UiTheme.Faint, "Full session identifier. The short ID is also shown in the session heading.");
            AddSessionMetric("SESSION STATUS", status,
                !string.IsNullOrWhiteSpace(report.Status) && report.Status.Contains("complete", StringComparison.OrdinalIgnoreCase) ? UiTheme.Good : UiTheme.Warn,
                report.Status);

            if (isRaw)
            {
                AddSessionMetric("SELECTED PROFILE", report.UserSelectedRawAccelProfile ?? rawProfile?.Name ?? "—", UiTheme.Teal,
                    RawAccelProfileTooltip(rawProfile));
                AddSessionMetric("AIMING STYLE / PHYSICAL PAD", rawResult != null
                    ? $"{rawResult.AimingStyle} · {rawResult.MousepadWidthCm:0.00} × {rawResult.MousepadHeightCm:0.00} cm"
                    : report.RawAccelStyle is { } style && report.RawAccelMousepadWidthCm is { } pad
                        ? $"{style} · {pad:0.00} cm" : "—", UiTheme.Teal);
                AddSessionMetric("USABLE SEARCH WIDTH", rawResult?.BaseSensRangePadCm > 0
                    ? $"{rawResult.BaseSensRangePadCm} cm"
                    : report.RawAccelBaseSensRangePadCm is { } searchPad ? $"{searchPad} cm" : "Not specified", UiTheme.Faint);
                AddSessionMetric("BASE SENS SEARCH RANGE", rawResult != null
                    ? $"{rawResult.MinimumBaseSens:0.000} – {rawResult.MaximumBaseSens:0.000}"
                    : report.RawAccelMinimumBaseSens is { } rMin && report.RawAccelMaximumBaseSens is { } rMax
                        ? $"{rMin:0.000} – {rMax:0.000}" : "—", UiTheme.Text);
                AddSessionMetric("INITIAL SEARCH RANGE", rawResult != null
                    ? $"{rawResult.InitialMinimumBaseSens:0.000} – {rawResult.InitialMaximumBaseSens:0.000}"
                    : report.RawAccelInitialMinimumBaseSens is { } iMin && report.RawAccelInitialMaximumBaseSens is { } iMax
                        ? $"{iMin:0.000} – {iMax:0.000}" : "—", UiTheme.Text);
                AddSessionMetric("RECOMMENDED BASE SENS", rawResult != null
                    ? rawResult.RecommendedBaseSens.ToString("0.000", Inv) : "—", UiTheme.Good);
                AddSessionMetric("SEARCH STATE", rawResult != null
                    ? $"{rawResult.Confidence} · {rawResult.SearchSteps} steps · {(rawResult.ShortProtocol ? "SHORT" : "FULL")} · {(rawResult.MicroEnabled ? "MICRO" : "NO MICRO")}{(rawResult.Aborted ? " · ABORTED" : "")}"
                    : report.RawAccelComparison != null ? "PAIR COMPARE" : "—",
                    rawResult?.Aborted == true ? UiTheme.Warn : UiTheme.Text, RawAccelSearchTooltip(report));
            }

            // A generic Raw Accel settings snapshot can also be attached to a Standard Sens Finder run.
            // Keep those read-only profile details visible rather than hiding them just because the mode is not Raw Accel Sens Finder.
            if (rawProfile != null)
            {
                AddSessionMetric("X AXIS PROFILE", RawAxisText(rawProfile, false), UiTheme.Teal, RawAccelProfileTooltip(rawProfile));
                AddSessionMetric("Y AXIS PROFILE", RawAxisText(rawProfile, true), UiTheme.Warn, RawAccelProfileTooltip(rawProfile));
                AddSessionMetric("INPUT DOMAIN X / Y", $"{rawProfile.DomainX:0.###} / {rawProfile.DomainY:0.###}", UiTheme.Text);
                AddSessionMetric("INPUT RANGE X / Y", $"{rawProfile.RangeX:0.###} / {rawProfile.RangeY:0.###}", UiTheme.Text);
                AddSessionMetric("OUTPUT DPI / RATIOS",
                    $"{rawProfile.OutputDpi:0} · Y/X {rawProfile.YxOutputDpiRatio:0.##} · L/R {rawProfile.LrOutputDpiRatio:0.##} · U/D {rawProfile.UdOutputDpiRatio:0.##}",
                    UiTheme.Text, RawAccelProfileTooltip(rawProfile));
                AddSessionMetric("INPUT / SCALE / OUTPUT FILTERING",
                    $"{rawProfile.InputSmoothHalfLife:0.#} / {rawProfile.ScaleSmoothHalfLife:0.#} / {rawProfile.OutputSmoothHalfLife:0.#} ms · cap {rawProfile.InputSpeedCap:0.##}",
                    UiTheme.Text, RawAccelProfileTooltip(rawProfile));
            }
            var sessionActions = new HFlowContainer();
            sessionActions.AddThemeConstantOverride("h_separation", (int)(8 * k));
            sessionActions.AddThemeConstantOverride("v_separation", (int)(6 * k));
            if (isRaw && !string.IsNullOrWhiteSpace(report.RawAccelTelemetryFilePath)
                && File.Exists(report.RawAccelTelemetryFilePath))
            {
                var rawButton = Btn("OPEN RAW DATA", VButton.Look.Secondary, () => OpenRawAccelTelemetry(report), 150, 34, 12);
                rawButton.TooltipText = L.T("Open the full saved Raw Accel JSON: profile snapshot, input samples, blocks, trials and comparison data.");
                sessionActions.AddChild(rawButton);
            }
            if (sessionActions.GetChildCount() > 0) sessionBody.AddChild(sessionActions);

            IEnumerable<NativeSensFinderCandidateSummary?> candidateCandidates = candidates is { Count: > 0 }
                ? candidates.Cast<NativeSensFinderCandidateSummary?>()
                : new NativeSensFinderCandidateSummary?[] { null };

            foreach (var candidate in candidateCandidates)
            {
                if (rowIndex >= sensTestRowsLimit) break;

                string rank = candidate == null ? "NO CANDIDATE DATA"
                    : Math.Abs(candidate.Sensitivity - (perf?.BestObservedSensitivity ?? float.NaN)) < 0.0005f
                        ? "BEST" : candidate.WithinOneStandardError ? "NEAR BEST" : "TESTED";
                var candidateCard = new VPanel
                {
                    Title = candidate == null ? "CANDIDATE SUMMARY UNAVAILABLE" : $"CANDIDATE {candidate.Sensitivity:0.000}",
                    Caption = rank,
                    K = k,
                    Pad = 10,
                    Fill = new Color(0.075f, 0.105f, 0.145f, 0.92f),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                sessionBody.AddChild(candidateCard);
                var candidateBody = VBox(8 * k);
                candidateBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                candidateCard.AddChild(candidateBody);

                if (candidate == null)
                {
                    candidateBody.AddChild(Paragraph("This report does not contain candidate-level metrics. Session metadata and the original Replay link are still available.", UiTheme.Body, 13, UiTheme.Dim));
                }
                else
                {
                    var summaryGrid = MetricGrid(summaryColumns);
                    candidateBody.AddChild(summaryGrid);
                    AddMetric(summaryGrid, "BASELINE CM/360", candidate.BaselineCm360 is { } baselineCm
                        ? baselineCm.ToString("0.0", Inv) + " cm" : "—", UiTheme.Text);
                    AddMetric(summaryGrid, "BEST OBSERVED", perf?.BestObservedSensitivity.ToString("0.000", Inv) ?? "—", UiTheme.Good);
                    AddMetric(summaryGrid, "NEAR-BEST BAND", perf is { HasCompetitiveRange: true }
                        ? $"{perf.RangeMinSensitivity:0.000} – {perf.RangeMaxSensitivity:0.000}" : "—", UiTheme.Teal);
                    AddMetric(summaryGrid, "BLOCKS / STAGES", $"{candidate.Blocks} / {candidate.Stages}", UiTheme.Text);
                    AddMetric(summaryGrid, "SCORE ± STANDARD ERROR",
                        $"{candidate.MeanBlockScore:+0.000;-0.000;0.000} ± {candidate.BlockScoreStandardError:0.000}", UiTheme.Text);
                    AddMetric(summaryGrid, "FLICK HIT RATE", HitRate(candidate.FlickHits, candidate.FlickTrials, candidate.FlickHitRatePercent), UiTheme.Text);
                    AddMetric(summaryGrid, "MICRO HIT RATE", HitRate(candidate.MicroHits, candidate.MicroTrials, candidate.MicroHitRatePercent), UiTheme.Text);
                    AddMetric(summaryGrid, "TRACKING ON TARGET",
                        Number(candidate.TrackingOnTargetPercent, "0") + (candidate.TrackingOnTargetPercent.HasValue ? "%" : ""), UiTheme.Good);

                    var detailToggle = new VButton
                    {
                        Label = "＋  SHOW DETAILED FLICK / MICRO / TRACKING METRICS",
                        Kind = VButton.Look.Ghost,
                        K = k,
                        FontPx = 12.5f,
                        Align = HorizontalAlignment.Left,
                        CustomMinimumSize = new Vector2(0, 34 * k),
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    };
                    var detailContainer = VBox(6 * k);
                    detailContainer.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    detailContainer.Visible = false;
                    detailToggle.Pressed += () =>
                    {
                        detailContainer.Visible = !detailContainer.Visible;
                        detailToggle.Label = (detailContainer.Visible ? "−  HIDE" : "＋  SHOW") +
                            " DETAILED FLICK / MICRO / TRACKING METRICS";
                    };
                    candidateBody.AddChild(detailToggle);
                    candidateBody.AddChild(detailContainer);

                    var detailGroups = new GridContainer { Columns = detailColumns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    detailGroups.AddThemeConstantOverride("h_separation", (int)(12 * k));
                    detailGroups.AddThemeConstantOverride("v_separation", (int)(10 * k));
                    detailContainer.AddChild(detailGroups);

                    VBoxContainer DetailGroup(string title)
                    {
                        var group = VBox(5 * k);
                        group.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                        group.AddChild(new SectionLabel { Text = title, K = k });
                        detailGroups.AddChild(group);
                        return group;
                    }
                    GridContainer DetailGrid(VBoxContainer parent)
                    {
                        var grid = MetricGrid(detailMetricColumns);
                        parent.AddChild(grid);
                        return grid;
                    }

                    var flickGroup = DetailGrid(DetailGroup("FLICK"));
                    AddMetric(flickGroup, "HIT RATE", HitRate(candidate.FlickHits, candidate.FlickTrials, candidate.FlickHitRatePercent), UiTheme.Text);
                    AddMetric(flickGroup, "MEDIAN MOVEMENT", Number(candidate.MedianFlickMovementMilliseconds, "0") + " ms", UiTheme.Text);
                    AddMetric(flickGroup, "REPLAY OVERSHOOTS", $"{candidate.FlickReplayOvershoots} · {Number(candidate.MedianFlickOvershootDegrees, "0.00")}° median", candidate.FlickReplayOvershoots > 0 ? UiTheme.Warn : UiTheme.Text);
                    AddMetric(flickGroup, "REPLAY UNDERSHOOTS", $"{candidate.FlickReplayUndershoots} · {Number(candidate.MedianFlickUndershootDegrees, "0.00")}° median", candidate.FlickReplayUndershoots > 0 ? UiTheme.Accent : UiTheme.Text);

                    var microGroup = DetailGrid(DetailGroup("MICRO"));
                    AddMetric(microGroup, "HIT RATE", HitRate(candidate.MicroHits, candidate.MicroTrials, candidate.MicroHitRatePercent), UiTheme.Text);
                    AddMetric(microGroup, "MEDIAN MOVEMENT", Number(candidate.MedianMicroMovementMilliseconds, "0") + " ms", UiTheme.Text);
                    AddMetric(microGroup, "MEDIAN SETTLE", Number(candidate.MedianMicroSettleMilliseconds, "0") + " ms", UiTheme.Text);
                    AddMetric(microGroup, "MEAN CLICK ERROR", Number(candidate.MeanMicroClickErrorRadii, "0.00") + " R", UiTheme.Text);
                    AddMetric(microGroup, "TRIAL OVERSHOOTS", candidate.MicroOvershoots.ToString(Inv), candidate.MicroOvershoots > 0 ? UiTheme.Warn : UiTheme.Text);
                    AddMetric(microGroup, "DIRECTIONAL UNDERSHOOT", candidate.MicroUndershootSamples > 0
                        ? $"{candidate.MicroUndershoots} / {candidate.MicroUndershootSamples}" : "—",
                        candidate.MicroUndershoots > 0 ? UiTheme.Accent : UiTheme.Text,
                        "Directional target-geometry undershoot proxy. The fraction shows classified samples / eligible samples, not physical hand movement.");
                    AddMetric(microGroup, "MICRO EXITS", isRaw ? candidate.MicroExits.ToString(Inv) : "—",
                        candidate.MicroExits > 0 ? UiTheme.Warn : UiTheme.Text,
                        "Number of exits from the Micro target before the scored result.");
                    AddMetric(microGroup, "REPLAY OVERSHOOTS", $"{candidate.MicroReplayOvershoots} · {Number(candidate.MedianMicroOvershootDegrees, "0.00")}° median",
                        candidate.MicroReplayOvershoots > 0 ? UiTheme.Warn : UiTheme.Text);
                    AddMetric(microGroup, "REPLAY UNDERSHOOTS", $"{candidate.MicroReplayUndershoots} · {Number(candidate.MedianMicroUndershootDegrees, "0.00")}° median",
                        candidate.MicroReplayUndershoots > 0 ? UiTheme.Accent : UiTheme.Text);

                    var trackingGroup = DetailGrid(DetailGroup("TRACKING & TARGET CONTROL"));
                    AddMetric(trackingGroup, "TRACKING ON TARGET", Number(candidate.TrackingOnTargetPercent, "0") +
                        (candidate.TrackingOnTargetPercent.HasValue ? "%" : ""), UiTheme.Text);
                    AddMetric(trackingGroup, "TRACKING FRAMES", candidate.TrackingFrames.ToString("N0", Inv), UiTheme.Text);
                    AddMetric(trackingGroup, "MEAN TRACKING ERROR", Number(candidate.MeanTrackingAngularErrorDegrees, "0.00") + "°", UiTheme.Text);
                    AddMetric(trackingGroup, "REPLAY FRAMES ANALYSED", candidate.ReplayFramesAnalyzed.ToString("N0", Inv), UiTheme.Text);
                    AddMetric(trackingGroup, "TARGET OVER EPISODES", target.Available ? target.OvershootProxyEpisodes.ToString(Inv) : "—",
                        target.OvershootProxyEpisodes > 0 ? UiTheme.Warn : UiTheme.Text,
                        "Conservative target-relative overshoot proxy episodes; not a physical-hand classification.");
                    AddMetric(trackingGroup, "TARGET UNDER EPISODES", target.Available ? target.UndershootProxyEpisodes.ToString(Inv) : "—",
                        target.UndershootProxyEpisodes > 0 ? UiTheme.Accent : UiTheme.Text,
                        "Conservative target-relative undershoot proxy episodes; not a physical-hand classification.");
                    AddMetric(trackingGroup, "APPROACH REVERSALS", target.Available ? target.ApproachDirectionReversals.ToString(Inv) : "—", UiTheme.Text);
                    AddMetric(trackingGroup, "ON-TARGET TIME", Number(target.OnTargetPercentage, "0") +
                        (target.OnTargetPercentage.HasValue ? "%" : ""), UiTheme.Text);
                    AddMetric(trackingGroup, "MEAN / P95 ERROR", target.Available
                        ? $"{Number(target.MeanAngularErrorDegrees, "0.00")}° / {Number(target.P95AngularErrorDegrees, "0.00")}°"
                        : "—", UiTheme.Text);
                }

                var candidateActions = HBox(8 * k);
                candidateActions.AddChild(Expander());
                if (HasReplayCached(report))
                {
                    var replayButton = Btn("OPEN REPLAY", VButton.Look.Secondary,
                        () => OpenTestReplay(report, candidate), 150, 38, 13);
                    replayButton.TooltipText = candidate?.ReplayStartTimeSeconds is { } replayStart && double.IsFinite(replayStart)
                        ? L.F($"Open this candidate's replay at {replayStart:0.00}s")
                        : L.T("Open this test's saved replay timeline; the 3D world is included when available.");
                    replayButton.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
                    candidateActions.AddChild(replayButton);
                }
                else
                {
                    var unavailable = Lbl("NO REPLAY AVAILABLE", UiTheme.Body, 12, UiTheme.Dim);
                    unavailable.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
                    candidateActions.AddChild(unavailable);
                }
                candidateBody.AddChild(candidateActions);
                rowIndex++;
            }
        }

        if (rowIndex < candidateRows)
        {
            int remaining = candidateRows - rowIndex;
            int next = Math.Min(SensTestRowsPageSize, remaining);
            v.AddChild(Btn($"LOAD NEXT {next} CANDIDATE CARDS · {remaining} REMAINING", VButton.Look.Secondary, () =>
            {
                sensTestRowsLimit += SensTestRowsPageSize;
                Rebuild();
            }, 320, 42, 13));
        }

        v.AddChild(Para(L.F($"{reports.Count} sessions · {rowIndex} candidate cards shown · {replayCount} Replay links · newest first."),
            UiTheme.Body, 12.5f, UiTheme.Faint));
        historyList.AddChild(Para(L.T("Flick and Micro Replay over/undershoots are calculated from the full-rate target-relative aim path. TARGET OVER/UNDER remain session-level proxies. Raw Accel Micro Undershoot is a directional target-geometry proxy, not physical hand movement; unclassifiable misses are excluded from its denominator. MICRO EXITS counts exits from the Micro target before the scored result. Raw Accel profile details are read-only settings snapshots, not independent verification of the active kernel-driver profile. Blank values mean the corresponding metric or snapshot was not captured."),
            UiTheme.Body, 12, UiTheme.Warn));
        return panel;
    }

    Control SensHistoryEmptyPanel()
    {
        float k = K;
        var panel = new VPanel { Title = "SENSITIVITY", Caption = L.N("no regular drill history yet"), K = k };
        var v = VBox(10 * k);
        panel.AddChild(v);
        v.AddChild(SensTabs(true, false));
        v.AddChild(Lbl(L.N("NO STANDARD RUN HISTORY YET"), UiTheme.Display, 22, UiTheme.Text));
        v.AddChild(Para(L.T("The aggregate sensitivity comparison fills in as you play regular drills. Sens Finder test sessions are stored separately in the TEST LOG tab."),
            UiTheme.Body, 14, UiTheme.Faint));
        return panel;
    }

    public static void OpenSensTestHistory()
    {
        showSensHistory = true;
        showSensTestLog = true;
        sensTestFilter = SensTestFilter.All;
        sensTestRowsLimit = SensTestRowsPageSize;
        Main.I.ShowSensFinderHistory();
    }

    public static void OpenStandardSensFinderHistory()
    {
        showSensHistory = true;
        showSensTestLog = true;
        sensTestRowsLimit = SensTestRowsPageSize;
        Main.I.ShowSensFinderHistory(ProfileScreen.SensFinderHistoryScope.Standard);
    }

    Control TestLogFilterRow()
    {
        float k = K;
        var row = new HFlowContainer();
        row.AddThemeConstantOverride("h_separation", (int)(7 * k));
        row.AddThemeConstantOverride("v_separation", (int)(6 * k));
        var caption = Lbl(L.T("TEST TYPE"), UiTheme.HudWide, 11, UiTheme.Dim);
        caption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(caption);
        row.AddChild(Spacer(5 * k, 0));
        void Option(string label, SensTestFilter filter, float width)
        {
            var button = new VButton
            {
                Label = label,
                Kind = VButton.Look.Select,
                Selected = sensTestFilter == filter,
                K = k,
                FontPx = 12,
                CustomMinimumSize = new Vector2(width * k, 30 * k),
            };
            button.Pressed += () =>
            {
                if (sensTestFilter == filter) return;
                sensTestFilter = filter;
                sensTestRowsLimit = SensTestRowsPageSize;
                Rebuild();
            };
            row.AddChild(button);
        }
        Option(L.N("ALL TESTS"), SensTestFilter.All, 108);
        Option(L.N("STANDARD"), SensTestFilter.Standard, 104);
        Option(L.N("RAW ACCEL"), SensTestFilter.RawAccel, 104);
        return row;
    }

    void OpenRawAccelTelemetry(NativeSessionAnalysisReport report)
    {
        if (string.IsNullOrWhiteSpace(report.RawAccelTelemetryFilePath)
            || !File.Exists(report.RawAccelTelemetryFilePath))
        {
            GD.PushWarning("The detailed Raw Accel telemetry file is not available for this test.");
            return;
        }
        OS.ShellOpen(report.RawAccelTelemetryFilePath);
    }

    void OpenTestReplay(NativeSessionAnalysisReport report, NativeSensFinderCandidateSummary? candidate)
    {
        string? file = report.ReplayFilePath;
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            GD.PushWarning("This Sens Finder session has no saved Rewind file.");
            return;
        }

        var run = RunTelemetry.Load(file);
        if (run == null || !RewindData.CanRewind(run))
        {
            GD.PushWarning("The saved replay could not be loaded or has fewer than two timeline frames.");
            return;
        }

        var replay = new RewindScreen(run)
        {
            StartPaused = true,
            StartAt = candidate?.ReplayStartTimeSeconds is { } start && double.IsFinite(start)
                ? (float)start : -1f,
        };
        Main.I.AddChild(replay);
    }

    static string RawAxisText(RawAccelProfileSnapshot? p, bool vertical)
    {
        if (p == null) return "—";
        string mode = vertical ? p.ModeY : p.ModeX;
        bool gain = vertical ? p.GainY : p.GainX;
        double sync = vertical ? p.SyncSpeedY : p.SyncSpeedX;
        double motivity = vertical ? p.MotivityY : p.MotivityX;
        double gamma = vertical ? p.GammaY : p.GammaX;
        double smooth = vertical ? p.SmoothY : p.SmoothX;
        return $"{mode} · {sync:0.###}/{motivity:0.###}/{gamma:0.###}/{smooth:0.###} · {(gain ? "GAIN" : "VELOCITY")}";
    }

    static string RawAccelSearchTooltip(NativeSessionAnalysisReport report)
    {
        var r = report.RawAccelSearchResult;
        var c = report.RawAccelComparison;
        string profile = RawAccelProfileTooltip(report.RawAccelProfile);
        string search = r == null ? "" :
            $"\nSearch: start {r.StartingBaseSens:0.000} · recommendation {r.RecommendedBaseSens:0.000} · best {r.BestObservedBaseSens:0.000}\n" +
            $"Candidate band {(report.SensFinderPerformance?.HasCompetitiveRange == true ? $"{report.SensFinderPerformance.RangeMinSensitivity:0.000}–{report.SensFinderPerformance.RangeMaxSensitivity:0.000}" : "not established")} · change {r.ChangePercent:+0.0;-0.0}% · decisive {r.DecisiveSteps}/{r.SearchSteps} · flips {r.DirectionFlips}\n" +
            $"Confirmed {r.Confirmed} at {r.ConfirmationT:0.000}s · at limit {r.AtSearchLimit} · aborted {r.Aborted} · reason {r.AbortReason}\n" +
            $"Flick best {r.FlickBestBaseSens:0.000} · Micro best {r.MicroBestBaseSens:0.000}";
        string compare = c == null ? "" :
            $"\nPair compare: {c.SensA:0.000} vs {c.SensB:0.000} · suggested {c.SuggestedBaseSens:0.000} · winner {c.Winner} · strength {c.Strength}\n" +
            $"t {c.TStatistic:0.000} · difference {c.Difference:0.000} · SE {c.StandardError:0.000} · Flick/Micro/Track t {c.FlickT:0.000}/{c.MicroT:0.000}/{c.TrackT:0.000} · {c.Confidence} · aborted {c.Aborted}";
        return profile + search + compare;
    }

    static string RawAccelProfileTooltip(RawAccelProfileSnapshot? p)
    {
        if (p == null) return "";
        return
            $"X: {RawAxisText(p, false)}\n" +
            $"Y: {RawAxisText(p, true)}\n" +
            $"Input: {p.InputMode} · domain {p.DomainX:0.###}/{p.DomainY:0.###} · range {p.RangeX:0.###}/{p.RangeY:0.###} · Lp {p.LpNorm:0.###}\n" +
            $"Output: {p.OutputDpi:0.###} DPI · Y/X {p.YxOutputDpiRatio:0.###} · L/R {p.LrOutputDpiRatio:0.###} · U/D {p.UdOutputDpiRatio:0.###}\n" +
            $"Input cap {p.InputSpeedCap:0.###}\n" +
            $"Half-lives: {p.InputSmoothHalfLife:0.###}/{p.ScaleSmoothHalfLife:0.###}/{p.OutputSmoothHalfLife:0.###} ms";
    }

    static string SensText(SensHistory.Bucket b) => b.Sens.ToString("0.000", Inv);

    static string HzText(int hz) => hz.ToString(Inv) + " Hz";

    /// <summary>The bucket's name in sentences: "0.350", "800 DPI", "1000 Hz", "0.350 · 800 DPI · 1000 Hz".</summary>
    static string BucketName(SensHistory h, SensHistory.Bucket b) => h.Grouping switch
    {
        SensHistory.By.Dpi => L.F($"{b.Dpi} DPI"),
        SensHistory.By.Polling => HzText(b.PollingHz),
        SensHistory.By.Setup => SensText(b) + " · " + L.F($"{b.Dpi} DPI") + " · " + HzText(b.PollingHz),
        _ => SensText(b),
    };

    /// <summary>The big label of a table row (a setup shows its sens; DPI and polling rate go in the line under it).</summary>
    static string RowName(SensHistory h, SensHistory.Bucket b) =>
        b.Unknown ? L.T("UNKNOWN") : h.Grouping == SensHistory.By.Setup ? SensText(b) : BucketName(h, b).ToUpperInvariant();

    /// <summary>"0.350" or "0.300–0.400" (a DPI or polling bucket mixes the sens played at it).</summary>
    static string SensRange(SensHistory.Bucket b) =>
        MathF.Abs(b.SensMax - b.SensMin) < 0.0005f ? b.SensMin.ToString("0.000", Inv) : b.SensMin.ToString("0.000", Inv) + "–" + b.SensMax.ToString("0.000", Inv);

    static string DpiRange(SensHistory.Bucket b) =>
        b.DpiMax <= 0 ? "" : b.DpiMin == b.DpiMax ? L.F($"{b.DpiMin} DPI") : L.F($"{b.DpiMin}–{b.DpiMax} DPI");

    /// <summary>The small line under a row's name.</summary>
    static string RowSub(SensHistory h, SensHistory.Bucket b, int dpiNow)
    {
        if (b.Unknown)
            return h.Grouping switch
            {
                SensHistory.By.Dpi => L.P(b.AllRuns, $"{b.AllRuns} run from before DPI was saved", $"{b.AllRuns} runs from before DPI was saved"),
                SensHistory.By.Polling => L.P(b.AllRuns, $"{b.AllRuns} run without a polling rate", $"{b.AllRuns} runs without a polling rate"),
                _ => L.P(b.AllRuns, $"{b.AllRuns} run without a DPI or polling rate", $"{b.AllRuns} runs without a DPI or polling rate"),
            };
        switch (h.Grouping)
        {
            case SensHistory.By.Dpi: return L.F($"sens {SensRange(b)}");
            case SensHistory.By.Polling: return L.F($"sens {SensRange(b)}") + (DpiRange(b) is { Length: > 0 } dr ? " · " + dr : "");
            case SensHistory.By.Setup: return L.F($"{b.Dpi} DPI") + " · " + HzText(b.PollingHz) + " · " + L.F($"{b.Cm360:0.0} cm/360");
            default: return L.F($"{b.Cm360:0.0} cm/360") + (b.Dpi != dpiNow ? " · " + L.F($"{b.Dpi} DPI") : "");
        }
    }

    static string HistoryCaption(SensHistory h)
    {
        int known = h.Buckets.Count(b => !b.Unknown);
        return h.Result switch
        {
            SensHistory.Verdict.NoRuns => L.T("no runs yet"),
            SensHistory.Verdict.NoneKnown => L.T("nothing saved to compare yet"),
            SensHistory.Verdict.OneSens => h.Grouping == SensHistory.By.Sens ? L.T("one sens so far") : L.T("one setup so far"),
            _ => h.Grouping == SensHistory.By.Sens
                ? L.P(h.ComparedRuns, $"{h.Buckets.Count} sens · {h.ComparedRuns} run compared", $"{h.Buckets.Count} sens · {h.ComparedRuns} runs compared")
                : L.P(h.ComparedRuns, $"{known} setups · {h.ComparedRuns} run compared", $"{known} setups · {h.ComparedRuns} runs compared"),
        };
    }

    static (string Text, Color Color) HistoryHeadline(SensHistory h) => h.Result switch
    {
        SensHistory.Verdict.Best => (L.F($"YOU SCORE BEST AT {BucketName(h, h.Top!).ToUpperInvariant()}"), UiTheme.Good),
        SensHistory.Verdict.NoClearDifference => (L.T("NO CLEAR DIFFERENCE YET"), UiTheme.Text),
        SensHistory.Verdict.NotEnough => (L.T("NOT ENOUGH RUNS TO COMPARE YET"), UiTheme.Warn),
        SensHistory.Verdict.OneSens => (h.Grouping switch
        {
            SensHistory.By.Dpi => L.T("ONE DPI SO FAR"),
            SensHistory.By.Polling => L.T("ONE POLLING RATE SO FAR"),
            SensHistory.By.Setup => L.T("ONE SETUP SO FAR"),
            _ => L.T("ONE SENS SO FAR"),
        }, UiTheme.Text),
        SensHistory.Verdict.NoneKnown => (h.Grouping == SensHistory.By.Dpi ? L.T("NO DPI SAVED WITH YOUR RUNS YET") : L.T("NO POLLING RATE SAVED WITH YOUR RUNS YET"), UiTheme.Text),
        _ => (L.T("NO RUNS YET"), UiTheme.Faint),
    };

    /// <summary>The plain-language verdict under the headline (thin data said plainly, like the rest of the coach).</summary>
    static string HistoryText(SensHistory h)
    {
        bool bySens = h.Grouping == SensHistory.By.Sens;
        // a DPI or polling bucket mixes every sens played at it: say so where a difference is shown
        string mixNote = h.Grouping switch
        {
            SensHistory.By.Dpi => " " + L.T("Each DPI includes every sens you played at it (your cm/360 changes with the DPI); FULL SETUP keeps them apart."),
            SensHistory.By.Polling => " " + L.T("Each polling rate includes every sens and DPI you played at it; FULL SETUP keeps them apart."),
            _ => "",
        };
        switch (h.Result)
        {
            case SensHistory.Verdict.NoRuns:
                return L.T("Every run remembers the sens you played it at. Play some drills and this compares your sensitivities.");
            case SensHistory.Verdict.NoneKnown:
                return h.Grouping == SensHistory.By.Dpi
                    ? L.T("Your runs are from before ValTrainer saved the DPI (1.22). Runs you play now remember it, so this fills in as you play.")
                    : L.T("None of your runs has a polling rate yet: ValTrainer can't read it from your mouse. Set yours in the ESC menu or Settings → General (as set in your mouse software) and your next runs remember it.");
            case SensHistory.Verdict.OneSens:
            {
                var b = h.Buckets.First(x => !x.Unknown);
                string n = BucketName(h, b);
                if (bySens)
                    return L.P(b.AllRuns, $"Your {b.AllRuns} run is at {SensText(b)}, so there's nothing to compare yet.",
                               $"All your {b.AllRuns} runs are at {SensText(b)}, so there's nothing to compare yet.")
                           + " " + L.T("Play some runs at another sens and this shows which one you score best with, drill by drill. Not sure what to try? The Sens Finder tests sensitivities blind.");
                string s = L.P(b.AllRuns, $"Your {b.AllRuns} run with this saved is at {n}, so there's nothing to compare yet.",
                    $"All your {b.AllRuns} runs with this saved are at {n}, so there's nothing to compare yet.");
                return s + " " + h.Grouping switch
                {
                    SensHistory.By.Dpi => L.T("Change your DPI for some runs (ESC menu or Settings) and this shows which one you score best with, drill by drill."),
                    SensHistory.By.Polling => L.T("Change your polling rate in your mouse software for some runs, set it in ValTrainer too (ESC menu or Settings), and this shows which one you score best with."),
                    _ => L.T("Play some runs with another sens, DPI or polling rate and this shows which setup you score best with, drill by drill."),
                };
            }
            case SensHistory.Verdict.NotEnough:
            {
                var parts = new List<string>();
                // the sens the player has to play more at; one that has plenty only waits for the others to cover its drills
                var lacking = h.Buckets.Where(b => !b.Unknown && !b.Enough && b.OwnShortfall).ToList();
                if (lacking.Count == 0) lacking = h.Buckets.Where(b => !b.Unknown && !b.Enough).ToList();
                foreach (var b in lacking.OrderByDescending(b => b.Current).ThenByDescending(b => b.AllRuns).Take(2))
                {
                    int need = Math.Max(b.NeedRuns, b.NeedDrills);
                    string line = bySens
                        ? L.P(need, $"Not enough runs at {SensText(b)} yet: play {need} more drill at that sens.",
                            $"Not enough runs at {SensText(b)} yet: play {need} more drills at that sens.")
                        : L.P(need, $"Not enough runs at {BucketName(h, b)} yet: play {need} more drill with it.",
                            $"Not enough runs at {BucketName(h, b)} yet: play {need} more drills with it.");
                    if (b.NeedDrills > 0)
                        line += " " + L.P(b.NeedDrills, $"Make it at least {b.NeedDrills} more different drill.", $"Make it at least {b.NeedDrills} more different drills.");
                    parts.Add(line);
                }
                parts.Add(bySens ? L.T("Only drills you've also played at another sens count, at the same difficulty and with the same gun.")
                    : L.T("Only drills you've also played with another setup count, at the same difficulty and with the same gun."));
                return string.Join(" ", parts);
            }
            case SensHistory.Verdict.NoClearDifference:
            {
                var a = h.Top!; var b = h.RunnerUp!;
                string an = BucketName(h, a), bn = BucketName(h, b);
                float d = (a.Rel - b.Rel) * 100;
                return (d >= 1
                        ? L.F($"{an} scores {d:0}% higher than {bn} on average, but that's within your normal run-to-run variation, so it could be luck.")
                        : L.F($"{an} and {bn} score about the same."))
                       + " " + L.T("Play the one that feels better, or keep mixing them to sharpen the picture.") + mixNote;
            }
            case SensHistory.Verdict.Best:
            {
                var a = h.Top!; var b = h.RunnerUp!;
                string an = BucketName(h, a), bn = BucketName(h, b);
                var s = new List<string>
                {
                    L.F($"At {an} you score {a.Rel * 100:+0;-0;0}% vs your average over {a.Runs} runs in {a.Drills} drills: clearly better than {bn}, not just luck (95% confidence)."),
                };
                if (MetricParts(a) is { Count: > 0 } mp)
                    s.Add(bySens ? L.F($"At that sens: {string.Join(", ", mp)}.") : L.F($"With that setup: {string.Join(", ", mp)}."));
                if (h.TopIsLatest) s.Add(L.F($"You played {an} most recently, so part of the gain may simply be practice."));
                if (a.Current) s.Add(bySens ? L.T("That's your current sens: keep it.") : L.T("That's your current setup: keep it."));
                else
                    s.Add(h.Grouping switch
                    {
                        SensHistory.By.Sens => L.F($"You're not on it now. To switch, set {SensText(a)} in VALORANT (Settings → General → Mouse)."),
                        SensHistory.By.Setup => L.F($"You're not on it now. To switch: sens {SensText(a)} in VALORANT, {a.Dpi} DPI and {HzText(a.PollingHz)} in your mouse software, and the same DPI and polling rate in ValTrainer (ESC menu)."),
                        _ => L.F($"You're not on it now. To switch, set {an} in your mouse software and in ValTrainer (ESC menu or Settings)."),
                    });
                return string.Join(" ", s) + mixNote;
            }
        }
        return "";
    }

    static List<string> MetricParts(SensHistory.Bucket b)
    {
        var m = new List<string>();
        if (!float.IsNaN(b.AccPts) && MathF.Abs(b.AccPts) >= 0.5f) m.Add(L.F($"accuracy {b.AccPts:+0.0;-0.0} points"));
        if (!float.IsNaN(b.KillRel) && MathF.Abs(b.KillRel) >= 0.01f)
            m.Add(b.KillRel < 0 ? L.F($"kills {-b.KillRel * 100:0}% faster") : L.F($"kills {b.KillRel * 100:0}% slower"));
        return m;
    }

    /// <summary>The coach card keeps a short shortlist; the standalone Sens Finder workspace can show every saved bucket.</summary>
    static List<SensHistory.Bucket> HistoryRowsOf(SensHistory h, bool all = false)
    {
        var known = h.Buckets.Where(b => !b.Unknown).ToList();
        if (known.Count < 2) return new();
        var rows = all ? known.ToList() : known.Take(HistoryRows).ToList();
        if (!all)
            foreach (var must in new[] { h.Top, known.FirstOrDefault(b => b.Current) })
                if (must != null && !rows.Contains(must) && rows.Count > 0) rows[^1] = must;
        rows = h.Grouping switch
        {
            SensHistory.By.Dpi => rows.Distinct().OrderBy(b => b.Dpi).ToList(),
            SensHistory.By.Polling => rows.Distinct().OrderBy(b => b.PollingHz).ToList(),
            SensHistory.By.Setup => rows.Distinct().OrderBy(b => b.Cm360).ThenBy(b => b.Dpi).ThenBy(b => b.PollingHz).ToList(),
            _ => rows.Distinct().OrderBy(b => b.Sens * b.Dpi).ToList(), // low → high sens (eDPI)
        };
        if (h.Buckets.FirstOrDefault(b => b.Unknown) is { } unk) rows.Add(unk);
        return rows;
    }

    void DrawHistory(DrawBox d, SensHistory h, List<SensHistory.Bucket> rows)
    {
        float k = K, W = d.Size.X;
        int cap = UiTheme.Fs(11, k), big = UiTheme.Fs(22, k), sm = UiTheme.Fs(12, k), num = UiTheme.Fs(17, k);
        float xRuns = W * 0.36f, xDrills = W * 0.45f, bar0 = W * 0.51f, bar1 = W * 0.65f, xPct = W * 0.67f, xAcc = W * 0.83f, xKill = W * 0.95f;
        string col0 = h.Grouping switch { SensHistory.By.Dpi => L.N("DPI"), SensHistory.By.Polling => L.N("POLLING RATE"), SensHistory.By.Setup => L.N("SETUP"), _ => L.N("SENS") };
        Gfx.Text(d, UiTheme.HudWide, col0, 0, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);
        Gfx.TextC(d, UiTheme.HudWide, "RUNS", xRuns, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);
        Gfx.TextC(d, UiTheme.HudWide, "DRILLS", xDrills, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);
        Gfx.Text(d, UiTheme.HudWide, "VS YOUR AVERAGE", bar0, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);
        Gfx.TextC(d, UiTheme.HudWide, "ACCURACY", xAcc, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);
        Gfx.TextC(d, UiTheme.HudWide, "KILL TIME", xKill, Gfx.Mid(8 * k, cap), cap, UiTheme.Dim);

        float scale = Mathf.Max(0.10f, rows.Where(b => !float.IsNaN(b.Rel)).Select(b => MathF.Abs(b.Rel)).DefaultIfEmpty(0).Max());
        float mid = (bar0 + bar1) / 2, half = (bar1 - bar0) / 2;
        int dpiNow = Main.I.Settings.Dpi;
        for (int i = 0; i < rows.Count; i++)
        {
            var b = rows[i];
            float top = 24 * k + i * 40 * k, cy = top + 20 * k;
            if (i % 2 == 0) d.DrawRect(new Rect2(-6 * k, top, W + 12 * k, 40 * k), new Color(UiTheme.Text, 0.035f));
            bool best = h.Result == SensHistory.Verdict.Best && ReferenceEquals(b, h.Top);
            float a = b.Enough ? 1f : 0.6f;
            Color tc = new(best ? UiTheme.Good : UiTheme.Text, a);
            string name = RowName(h, b);
            int nameSize = Gfx.RawW(UiTheme.Display, name, big) > xRuns - 70 * k ? UiTheme.Fs(17, k) : big;
            Gfx.TextRaw(d, UiTheme.Display, name, 0, Gfx.Mid(cy - 4 * k, nameSize), nameSize, tc);
            Gfx.TextRaw(d, UiTheme.Body, RowSub(h, b, dpiNow), 0, Gfx.Mid(cy + 12 * k, UiTheme.Fs(10.5f, k)), UiTheme.Fs(10.5f, k), new Color(UiTheme.Dim, a));
            float cx = Gfx.RawW(UiTheme.Display, name, nameSize) + 10 * k;
            if (b.Current) cx += CoachDraw.Chip(d, L.C("sens", "NOW"), cx, cy - 4 * k, k, UiTheme.Text) + 5 * k;
            if (best) CoachDraw.Chip(d, L.C("sens", "BEST"), cx, cy - 4 * k, k, UiTheme.Good, filled: true);

            if (b.Unknown)
            {
                Gfx.TextC(d, UiTheme.Display, b.AllRuns.ToString(Inv), xRuns, Gfx.Mid(cy, num), num, UiTheme.Faint);
                Gfx.TextC(d, UiTheme.Display, b.AllDrills.ToString(Inv), xDrills, Gfx.Mid(cy, num), num, UiTheme.Faint);
                Gfx.Text(d, UiTheme.Body, L.T("not compared: these runs don't have it saved"), bar0, Gfx.Mid(cy, sm), sm, UiTheme.Faint);
                continue;
            }
            var rc = new Color(b.Runs >= SensHistory.MinRuns ? UiTheme.Text : UiTheme.Warn, a);
            var dc = new Color(b.Drills >= SensHistory.MinDrills ? UiTheme.Text : UiTheme.Warn, a);
            Gfx.TextC(d, UiTheme.Display, b.Runs.ToString(Inv), xRuns, Gfx.Mid(cy, num), num, rc);
            Gfx.TextC(d, UiTheme.Display, b.Drills.ToString(Inv), xDrills, Gfx.Mid(cy, num), num, dc);

            if (b.Runs == 0)
            {
                Gfx.Text(d, UiTheme.Body, h.Grouping == SensHistory.By.Sens ? L.T("no runs in drills you also played at another sens")
                    : L.T("no runs in drills you also played with another setup"), bar0, Gfx.Mid(cy, sm), sm, UiTheme.Faint);
                continue;
            }
            // score vs your average: a bar from the centre line
            d.DrawRect(new Rect2(bar0, cy - 1 * k, bar1 - bar0, 2 * k), new Color(UiTheme.Text, 0.08f));
            d.DrawRect(new Rect2(mid - 1 * k, cy - 9 * k, 2 * k, 18 * k), new Color(UiTheme.Text, 0.3f));
            float len = Mathf.Clamp(b.Rel / scale, -1, 1) * half;
            var bc = b.Rel >= 0 ? UiTheme.Good : UiTheme.Accent;
            if (!b.Enough) bc = UiTheme.Faint;
            d.DrawRect(new Rect2(Mathf.Min(mid, mid + len), cy - 5 * k, Mathf.Abs(len), 10 * k), new Color(bc, b.Enough ? 0.85f : 0.6f));
            Gfx.TextRaw(d, UiTheme.Display, Pct(b.Rel), xPct, Gfx.Mid(cy, num), num, b.Enough ? (b.Rel >= 0 ? UiTheme.Good : UiTheme.Text) : new Color(UiTheme.Dim, a));
            if (!b.Enough)
            {
                int need = Math.Max(b.NeedRuns, b.NeedDrills);
                string why = b.OwnShortfall ? L.P(need, $"{need} more run needed", $"{need} more runs needed") : L.T("needs more drills in common");
                Gfx.Text(d, UiTheme.Body, why, bar0, Gfx.Mid(cy + 15 * k, UiTheme.Fs(10.5f, k)), UiTheme.Fs(10.5f, k), b.OwnShortfall ? UiTheme.Warn : UiTheme.Dim);
            }

            string acc = float.IsNaN(b.AccPts) ? "—" : L.F($"{b.AccPts:+0.0;-0.0;0.0} pts");
            Gfx.TextC(d, UiTheme.Body, acc, xAcc, Gfx.Mid(cy, UiTheme.Fs(14, k)), UiTheme.Fs(14, k), MetricColor(b.AccPts, b.Enough, 0.5f));
            string kill = float.IsNaN(b.KillRel) ? "—" : Pct(b.KillRel);
            Gfx.TextC(d, UiTheme.Body, kill, xKill, Gfx.Mid(cy, UiTheme.Fs(14, k)), UiTheme.Fs(14, k), MetricColor(-b.KillRel, b.Enough, 0.01f));
        }
    }

    static string Pct(float rel) => string.Create(Inv, $"{rel * 100:+0;-0;0}%");

    /// <summary>Green when better than average by at least <paramref name="min"/>, dim otherwise (no red: one bad metric isn't a verdict).</summary>
    static Color MetricColor(float better, bool enough, float min) =>
        float.IsNaN(better) ? UiTheme.Faint : !enough ? new Color(UiTheme.Dim, 0.6f) : better >= min ? UiTheme.Good : UiTheme.Dim;
}

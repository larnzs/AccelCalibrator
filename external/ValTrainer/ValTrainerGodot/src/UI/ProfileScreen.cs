using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.UI;

/// <summary>
/// Independent Coach workspace: estimated overall rank, 8-skill breakdown, rank comparison, Coach progression
/// history, strengths and sensitivity advice. Issues and their Replay moments live on the separate Issues screen.
/// The profile is built on a background thread (<see cref="CoachData"/>), so the screen opens with a loading state.
/// </summary>
public partial class ProfileScreen : ScreenBase
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static bool showAllCoachHistory;

    SkillProfile? profile;
    public bool StandaloneSensitivity { get; set; }
    public enum SensFinderHistoryScope { Standard, RawAccel }
    public SensFinderHistoryScope? SensFinderHistoryScopeFilter { get; init; }
    DrawBox? spinner;
    float spinT;

    sealed class ProfileArchiveData
    {
        public IReadOnlyList<RunMetricsOverview> RecentMetrics { get; init; } = Array.Empty<RunMetricsOverview>();
        public IReadOnlyList<CoachHistorySnapshot> RecentCoachHistory { get; init; } = Array.Empty<CoachHistorySnapshot>();
        public int CoachHistoryCount { get; init; }
    }

    ProfileArchiveData? archiveData;
    Task<ProfileArchiveData>? archiveDataTask;
    IReadOnlyList<CoachHistorySnapshot>? allCoachHistory;
    Task<IReadOnlyList<CoachHistorySnapshot>>? allCoachHistoryTask;
    IReadOnlyList<NativeSessionAnalysisReport>? sensFinderReports;
    Task<IReadOnlyList<NativeSessionAnalysisReport>>? sensFinderIndexTask;
    Task<IReadOnlyList<NativeSessionAnalysisReport>>? sensFinderReportsTask;
    bool sensFinderHistoryComplete;
    static readonly object ArchiveCacheGate = new();
    static ProfileArchiveData? sharedArchiveData;
    static Task<ProfileArchiveData>? sharedArchiveDataTask;
    static DateTime sharedArchiveDataAtUtc;
    static IReadOnlyList<NativeSessionAnalysisReport>? sharedSensFinderReports;
    static Task<IReadOnlyList<NativeSessionAnalysisReport>>? sharedSensFinderIndexTask;
    static Task<IReadOnlyList<NativeSessionAnalysisReport>>? sharedSensFinderReportsTask;
    static DateTime sharedSensFinderReportsAtUtc;
    static bool sharedSensFinderReportsComplete;

    // sensitivity state before "Try it" (restored by undo; static so it survives leaving and reopening the screen)
    static bool? prevUse;
    static float prevSens;

    /// <summary>Starts Coach archive IO while the user is still on the main menu.</summary>
    public static void PreloadCoachArchives()
    {
        lock (ArchiveCacheGate)
        {
            if (sharedArchiveData != null
                && DateTime.UtcNow - sharedArchiveDataAtUtc < TimeSpan.FromSeconds(8))
                return;

            sharedArchiveDataTask ??= Task.Run(() => new ProfileArchiveData
            {
                RecentMetrics = RunMetricsStore.LoadRecentOverview(100),
                RecentCoachHistory = CoachHistoryStore.LoadRecent(24),
                CoachHistoryCount = CoachHistoryStore.Count,
            });
        }
    }

    /// <summary>Loads the small append-only Sens Finder index early; legacy sidecars remain deferred until opened.</summary>
    public static void PreloadSensFinderHistoryIndex()
    {
        lock (ArchiveCacheGate)
        {
            if (sharedSensFinderReportsComplete || sharedSensFinderReportsTask != null
                || sharedSensFinderIndexTask != null)
                return;

            sharedSensFinderIndexTask ??= Task.Run(
                () => NativeSessionAnalyzer.LoadSensFinderHistory(includeLegacySidecars: false));
        }
    }

    public override void _Ready()
    {
        bool testLogOnly = StandaloneSensitivity && showSensHistory && showSensTestLog;
        if (!testLogOnly) CoachData.Request();
        profile = CoachData.Ready;
        if (!testLogOnly) RequestArchiveData();
        if (StandaloneSensitivity)
            RequestSensFinderHistory();
        base._Ready();
    }

    void RequestArchiveData()
    {
        lock (ArchiveCacheGate)
        {
            if (sharedArchiveData != null
                && DateTime.UtcNow - sharedArchiveDataAtUtc < TimeSpan.FromSeconds(8))
            {
                archiveData = sharedArchiveData;
                return;
            }

            sharedArchiveDataTask ??= Task.Run(() => new ProfileArchiveData
            {
                RecentMetrics = RunMetricsStore.LoadRecentOverview(100),
                RecentCoachHistory = CoachHistoryStore.LoadRecent(24),
                CoachHistoryCount = CoachHistoryStore.Count,
            });
            archiveDataTask = sharedArchiveDataTask;
        }
    }

    void RequestSensFinderHistory()
    {
        if (sensFinderReports != null || sensFinderIndexTask != null || sensFinderReportsTask != null) return;
        lock (ArchiveCacheGate)
        {
            if (sharedSensFinderReports != null
                && DateTime.UtcNow - sharedSensFinderReportsAtUtc < TimeSpan.FromSeconds(8))
            {
                sensFinderReports = sharedSensFinderReports;
                sensFinderHistoryComplete = sharedSensFinderReportsComplete;
                if (sensFinderHistoryComplete) return;

                sharedSensFinderReportsTask ??= Task.Run(
                    () => NativeSessionAnalyzer.LoadSensFinderHistory(includeLegacySidecars: true));
                sensFinderReportsTask = sharedSensFinderReportsTask;
                return;
            }

            if (sharedSensFinderReportsTask != null)
            {
                sensFinderReportsTask = sharedSensFinderReportsTask;
                return;
            }

            sharedSensFinderIndexTask ??= Task.Run(
                () => NativeSessionAnalyzer.LoadSensFinderHistory(includeLegacySidecars: false));
            sensFinderIndexTask = sharedSensFinderIndexTask;
        }
    }

    void ToggleCoachHistory()
    {
        showAllCoachHistory = !showAllCoachHistory;
        if (showAllCoachHistory && allCoachHistory == null && allCoachHistoryTask == null)
            allCoachHistoryTask = Task.Run(() => CoachHistoryStore.LoadAll());
        Rebuild();
    }

    protected override void Tick(float dt)
    {
        bool changed = false;
        if (profile == null)
        {
            spinT += dt;
            spinner?.QueueRedraw();
            if (CoachData.Ready is { } p)
            {
                profile = p;
                changed = true;
            }
        }

        if (archiveDataTask is { IsCompleted: true } archiveLoad)
        {
            try { archiveData = archiveLoad.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                archiveData = new ProfileArchiveData();
                Log.Error($"[coach-history] archive preload failed: {ex.Message}");
            }
            archiveDataTask = null;
            lock (ArchiveCacheGate)
            {
                sharedArchiveData = archiveData;
                sharedArchiveDataAtUtc = DateTime.UtcNow;
                if (ReferenceEquals(sharedArchiveDataTask, archiveLoad)) sharedArchiveDataTask = null;
            }
            changed = true;
        }

        if (sensFinderIndexTask is { IsCompleted: true } indexLoad)
        {
            try { sensFinderReports = indexLoad.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                sensFinderReports = Array.Empty<NativeSessionAnalysisReport>();
                Log.Error($"[native-analysis] Sens Finder history index preload failed: {ex.Message}");
            }
            sensFinderIndexTask = null;
            lock (ArchiveCacheGate)
            {
                sharedSensFinderReports = sensFinderReports;
                sharedSensFinderReportsAtUtc = DateTime.UtcNow;
                sharedSensFinderReportsComplete = false;
                if (ReferenceEquals(sharedSensFinderIndexTask, indexLoad)) sharedSensFinderIndexTask = null;
                sharedSensFinderReportsTask ??= Task.Run(
                    () => NativeSessionAnalyzer.LoadSensFinderHistory(includeLegacySidecars: true));
                sensFinderReportsTask = sharedSensFinderReportsTask;
            }
            changed = true;
        }

        if (sensFinderReportsTask is { IsCompleted: true } sensLoad)
        {
            try { sensFinderReports = sensLoad.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                sensFinderReports ??= Array.Empty<NativeSessionAnalysisReport>();
                Log.Error($"[native-analysis] Sens Finder legacy history scan failed: {ex.Message}");
            }
            sensFinderReportsTask = null;
            sensFinderHistoryComplete = true;
            lock (ArchiveCacheGate)
            {
                sharedSensFinderReports = sensFinderReports;
                sharedSensFinderReportsAtUtc = DateTime.UtcNow;
                sharedSensFinderReportsComplete = true;
                if (ReferenceEquals(sharedSensFinderReportsTask, sensLoad)) sharedSensFinderReportsTask = null;
            }
            changed = true;
        }

        if (allCoachHistoryTask is { IsCompleted: true } fullHistory)
        {
            try { allCoachHistory = fullHistory.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                allCoachHistory = Array.Empty<CoachHistorySnapshot>();
                Log.Error($"[coach-history] full history load failed: {ex.Message}");
            }
            allCoachHistoryTask = null;
            changed = true;
        }

        if (changed) Rebuild();
    }

    protected override void Build()
    {
        float k = K;
        spinner = null;
        var root = Margins(VBox(16 * k), 48 * k, 30 * k, 48 * k, 34 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);
        col.AddChild(StandaloneSensitivity ? SensitivityHeaderRow() : HeaderRow());

        // The explicit test log must not depend on Coach readiness or the last drill's mode.
        if (StandaloneSensitivity && showSensHistory && showSensTestLog)
        {
            col.AddChild(SensFinderTestHistoryPanel());
            return;
        }
        if (profile == null)
        {
            col.AddChild(Loading(StandaloneSensitivity ? "LOADING SENSITIVITY DATA…" : "ANALYSING YOUR RUNS…"));
            return;
        }
        var p = profile;
        var pageScroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        col.AddChild(pageScroll);
        if (StandaloneSensitivity)
        {
            var sensitivity = SensPanel(p, archiveData?.RecentMetrics.FirstOrDefault());
            sensitivity.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            pageScroll.AddChild(sensitivity);
            return;
        }
        // Keep both Coach columns readable. At compact desktop widths, stack the columns instead
        // of squeezing the right-side guidance cards into a narrow strip.
        bool stackedColumns = GetViewportRect().Size.X < 1320f;
        Control body = stackedColumns ? VBox(18 * k) : HBox(24 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        pageScroll.AddChild(body);
        float avail = GetViewportRect().Size.X - 96 * k - 24 * k;
        var left = VBox(16 * k);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.CustomMinimumSize = new Vector2(stackedColumns ? 0 : Mathf.Min(900 * k, avail * 0.5f), 0);
        body.AddChild(left);
        var right = VBox(16 * k);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(right);

        left.AddChild(new DrawBox
        {
            CustomMinimumSize = new Vector2(0, 268 * k), OnDraw = d => DrawRank(d, p), MouseFilter = MouseFilterEnum.Pass,
            TooltipText = L.T("An aim-only estimate: ValTrainer rates your mechanics (aim, movement, flash dodging).\nYour in-game rank also depends on game sense, comms and utility."),
        });
        left.AddChild(SkillsPanel(p));
        right.AddChild(RankGapPanel(p));
        var latestMetrics = archiveData?.RecentMetrics.FirstOrDefault();
        right.AddChild(LatestRunMetricsPanel(latestMetrics, archiveData == null));
        right.AddChild(RawAccelEditor.Create(this, Rebuild));
        right.AddChild(RawAccelHistoryPanel(archiveData?.RecentMetrics));
        if (latestMetrics?.RawAccelProfile != null)
            right.AddChild(RawAccelProfilePanel(latestMetrics));
        right.AddChild(CoachHistoryPanel(p));
        right.AddChild(StrengthsPanel(p));
        right.AddChild(SensPanel(p, latestMetrics));
        right.AddChild(IssuesShortcutPanel(p));
        if (Main.I.Dev && Core.CmdLine.Has("--rank-picker") && !devPickerDone)
        {
            devPickerDone = true; // dev screenshots: --screen profile --rank-picker
            Callable.From(OpenRankPicker).CallDeferred();
        }
    }

    static bool devPickerDone;

    // ---------------- header / loading ----------------

    Control SensitivityHeaderRow()
    {
        float k = K;
        var head = HBox(16 * k);
        var title = SensFinderHistoryScopeFilter switch
        {
            SensFinderHistoryScope.Standard => Heading("STANDARD SENS FINDER HISTORY", "STANDARD SENSITIVITY TESTS ONLY · INDEPENDENT OF RAW ACCEL"),
            SensFinderHistoryScope.RawAccel => Heading("RAW ACCEL SENS FINDER HISTORY", "BASE SENS TESTS ONLY · IMPORTED DRIVER PROFILE · SEPARATE ARCHIVE"),
            _ => Heading("SENSITIVITY", "SENS FINDER · RECOMMENDATION · YOUR SENS HISTORY · COMPLETE TEST LOG"),
        };
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(title);
        var back = Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 150, 52, 20);
        back.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(back);
        return head;
    }

    Control HeaderRow()
    {
        float k = K;
        var head = HBox(16 * k);
        var title = Heading("AIM COACH", "ESTIMATED AIM RANK · 8 SKILLS · COACH HISTORY · SENSITIVITY ADVICE");
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(title);
        if (CoachData.Fake && !Core.CmdLine.Showcase)
        {
            var tag = Lbl(L.Raw($"DEV · FAKE COACH DATA ({CoachData.FakeVariant!.ToUpperInvariant()})"), UiTheme.HudWide, 13, UiTheme.Warn); // dev only
            tag.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            head.AddChild(tag);
        }
        var issues = Btn("ISSUES", VButton.Look.Secondary, Main.I.ShowIssues, 130, 48, 16);
        issues.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        issues.TooltipText = L.T("Open the separate issue history and Replay moments");
        head.AddChild(issues);
        var back = Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 140, 48, 18);
        back.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(back);
        return head;
    }

    Control Loading(string message = "ANALYSING YOUR RUNS…")
    {
        var panel = new VPanel { K = K, SizeFlagsVertical = SizeFlags.ExpandFill };
        spinner = new DrawBox
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            OnDraw = d =>
            {
                var c = d.Size / 2;
                CoachDraw.Spinner(d, c - new Vector2(0, 24 * K), 26 * K, K, spinT);
                Gfx.TextC(d, UiTheme.HudWide, message, c.X, c.Y + 40 * K, UiTheme.Fs(15, K), UiTheme.Dim);
            },
        };
        panel.AddChild(spinner);
        return panel;
    }

    // ---------------- overall rank ----------------

    void DrawRank(DrawBox d, SkillProfile p)
    {
        float k = K;
        var r = new Rect2(Vector2.Zero, d.Size);
        Gfx.Plate(d, r, 16 * k, new Color(0.07f, 0.11f, 0.15f, 0.84f), new Color(UiTheme.Text, 0.1f));
        d.DrawRect(new Rect2(0, 0, 34 * k, 2 * k), UiTheme.Accent);
        bool ranked = CoachData.HasOverall(p);
        float t = p.OverallTier;
        var rc = ranked ? CoachRank.Col(t) : UiTheme.NoTier;

        // emblem with a confidence ring
        var ec = new Vector2(132 * k, r.Size.Y / 2);
        float er = 62 * k, ring = er * 1.45f;
        d.DrawCircle(ec, ring, new Color(rc, ranked ? 0.08f : 0.035f));
        d.DrawArc(ec, ring, 0, Mathf.Tau, 72, new Color(rc, ranked ? 0.25f : 0.16f), Mathf.Max(1, 2 * k), true);
        if (ranked)
        {
            float a0 = -Mathf.Pi / 2;
            d.DrawArc(ec, ring, a0, a0 + Mathf.Tau * Mathf.Clamp(p.OverallConfidence, 0.02f, 1f), 72, rc, Mathf.Max(2, 3.5f * k), true);
        }
        RankEmblem.Draw(d, ec, er, CoachRank.EmblemTier(ranked ? t : -1));

        float x0 = 268 * k, right = r.Size.X - 32 * k, tw = right - x0;
        int cs = UiTheme.Fs(14, k), ms = UiTheme.Fs(12, k);
        string caption = L.T("ESTIMATED RANK · AIM ONLY");
        Gfx.Text(d, UiTheme.HudWide, caption, x0, Gfx.Mid(46 * k, cs), cs, UiTheme.Dim);
        string whenText = When(p.Updated);
        string runs = L.P(p.RunsAnalyzed, $"{p.RunsAnalyzed} RUN · {whenText}", $"{p.RunsAnalyzed} RUNS · {whenText}");
        string meta = p.RunsAnalyzed > 0 ? L.F($"BASED ON {runs}") : L.T("NO COACHED RUNS YET");
        // Narrow (4:3 / 5:4) windows: shorten, or drop, the caption rather than overlap "ESTIMATED RANK".
        float room = tw - Gfx.TextW(UiTheme.HudWide, caption, cs) - 16 * k;
        if (Gfx.TextW(UiTheme.HudWide, meta, ms) > room && p.RunsAnalyzed > 0) meta = runs;
        if (Gfx.TextW(UiTheme.HudWide, meta, ms) <= room)
            Gfx.TextR(d, UiTheme.HudWide, meta, right, Gfx.Mid(46 * k, ms), ms, UiTheme.Faint);

        int fs = UiTheme.Fs(15, k);
        if (ranked)
        {
            var (lo, hi) = CoachRank.RangeTiers(t, p.OverallConfidence);
            RangeTitle(d, lo, hi, x0, 114 * k, tw, k);
            float y = 148 * k;
            float bw = CoachDraw.ConfBars(d, new Vector2(x0, y), k, p.OverallConfidence);
            string conf = CoachRank.DataCaps(p.OverallConfidence); // how much data, not how accurate (was "HIGH CONFIDENCE")
            float cw = Gfx.TextW(UiTheme.HudWide, conf, fs);
            Gfx.Text(d, UiTheme.HudWide, conf, x0 + bw + 10 * k, Gfx.Mid(y, fs), fs, CoachRank.ConfidenceColor(p.OverallConfidence));
            float nx = x0 + bw + 10 * k + cw + 14 * k;
            Gfx.TextFit(d, UiTheme.Body, L.F($"·   most likely {Pretty(t)}"), nx, Gfx.Mid(y, fs), fs, UiTheme.Dim, right - nx);
        }
        else
        {
            Gfx.Text(d, UiTheme.Display, "UNRANKED", x0, 114 * k, UiTheme.Fs(64, k), UiTheme.Dim);
            int rated = p.Skills.Count(CoachRank.Rated);
            int need = CoachData.RunsNeeded(), more = need > 0 ? need : 3;
            string msg = rated == 0
                ? L.P(more, $"Not enough data yet — the coach needs about {more} more run.", $"Not enough data yet — the coach needs about {more} more runs.")
                : L.F($"{rated} of 8 skills rated — 4 with medium confidence unlock your overall rank.");
            Gfx.TextFit(d, UiTheme.Body, msg, x0, Gfx.Mid(148 * k, fs), fs, UiTheme.Dim, tw);
        }
        CoachDraw.Ladder(d, new Rect2(x0, 182 * k, tw, 12 * k), k, ranked ? t : -1, p.OverallConfidence, true,
            actual: ActualRank.IsSet ? ActualRank.Tier(ActualRank.Value) : null);
        if (ranked)
        {
            int ns = UiTheme.Fs(13, k);
            Gfx.TextFit(d, UiTheme.Body, "Aim only: your rank also depends on game sense, utility and teamwork.", x0, Gfx.Mid(242 * k, ns), ns, UiTheme.Faint, tw);
        }
    }

    /// <summary>"GOLD 2  –  PLATINUM 1" from the range's tiers (the names translated, each in its rank colour).</summary>
    static void RangeTitle(CanvasItem d, float loT, float? hiT, float x, float baseline, float maxW, float k)
    {
        const string sep = "  –  ";
        string lo = CoachRank.Name(loT);
        string? hi = hiT is { } h ? CoachRank.Name(h) : null;
        var f = UiTheme.Display;
        int fs = UiTheme.Fs(66, k);
        float W(int s) => Gfx.TextW(f, lo, s) + (hi == null ? 0 : Gfx.TextW(f, sep, s) + Gfx.TextW(f, hi, s));
        while (fs > 20 && W(fs) > maxW) fs -= 2;
        Gfx.Text(d, f, lo, x, baseline, fs, CoachRank.Col(loT));
        if (hi == null) return;
        x += Gfx.TextW(f, lo, fs);
        Gfx.Text(d, f, sep, x, baseline, fs, UiTheme.Faint);
        x += Gfx.TextW(f, sep, fs);
        Gfx.Text(d, f, hi, x, baseline, fs, CoachRank.Col(hiT!.Value));
    }

    /// <summary>"Gold 2" / "Radiant" (translated rank name, not upper case).</summary>
    static string Pretty(float t)
    {
        int i = CoachRank.Index(t);
        string n = L.T(CoachRank.Names[i]);
        return i == 8 ? n : n + " " + CoachRank.Division(t).ToString(Inv);
    }

    static string When(DateTime u)
    {
        var age = DateTime.Now - u;
        if (age.TotalMinutes < 1) return L.T("JUST NOW");
        if (u.Date == DateTime.Today) return L.F($"TODAY {u:HH:mm}");
        return u.ToString("MMM d", Inv).ToUpperInvariant();
    }

    // ---------------- your actual rank (gap view) ----------------

    /// <summary>
    /// "Your VALORANT rank": the rank the player entered next to the estimate, as a gap (aim ahead of / behind the rank →
    /// what to train). It never changes the estimate. Plus the anonymous calibration line to paste on Discord.
    /// </summary>
    Control RankGapPanel(SkillProfile p)
    {
        float k = K;
        var panel = new VPanel { K = k, Pad = 18, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var content = VBox(8 * k);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.AddChild(content);

        int rank = ActualRank.Value;
        bool set = rank >= 0, ranked = CoachData.HasOverall(p);
        var identity = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        identity.AddThemeConstantOverride("h_separation", (int)(9 * k));
        identity.AddThemeConstantOverride("v_separation", (int)(5 * k));
        var cap = Lbl("YOUR VALORANT RANK", UiTheme.HudWide, 13, UiTheme.Dim);
        identity.AddChild(cap);
        if (set)
        {
            float rt = ActualRank.Tier(rank);
            var name = Lbl(CoachRank.Name(rt), UiTheme.Display, 24, CoachRank.Col(rt));
            identity.AddChild(name);
            if (ActualRank.SetOn is { } on)
            {
                bool stale = ActualRank.Stale;
                string date = on.ToString("MMM d", Inv).ToUpperInvariant();
                identity.AddChild(Lbl(stale ? L.F($"SET {date} · STILL RIGHT?") : L.F($"SET {date}"),
                    UiTheme.HudWide, 12, stale ? UiTheme.Warn : UiTheme.Faint));
            }
        }
        content.AddChild(identity);

        if (set && ranked && CoachCalibration.Gap(p, rank) is { } gap)
        {
            var gc = gap.Kind == CoachCalibration.GapKind.Matches ? UiTheme.Good : UiTheme.Warn;
            content.AddChild(Para(CoachCalibration.Headline(gap), UiTheme.HudWide, 15, gc));
            content.AddChild(Para(CoachCalibration.Advice(gap), UiTheme.Body, 15, new Color(UiTheme.Text, 0.85f)));
        }
        else
        {
            string msg = !set
                ? L.T("Enter your rank to see whether your aim is ahead of or behind it, and what to train. It never changes the estimate.")
                : L.T("Your aim isn't rated yet: play a few more runs to compare it with your rank.");
            content.AddChild(Para(msg, UiTheme.Body, 15, UiTheme.Dim));
        }

        var actions = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("h_separation", (int)(8 * k));
        actions.AddThemeConstantOverride("v_separation", (int)(6 * k));
        var setBtn = Btn(set ? "CHANGE RANK" : "SET YOUR RANK",
            set ? VButton.Look.Secondary : VButton.Look.Primary, OpenRankPicker, 230, 44, 17);
        setBtn.TooltipText = L.T("Your rank stays on this PC. The coach only compares it with your aim; it never changes the estimate.");
        actions.AddChild(setBtn);
        if (ranked)
        {
            VButton? copy = null;
            copy = Btn("COPY CALIBRATION LINE", VButton.Look.Ghost, () =>
            {
                DisplayServer.ClipboardSet(CoachCalibration.Line(p, ActualRank.Value, ActualRank.SetOn));
                copy!.Label = "COPIED";
                copy.QueueRedraw();
            }, 230, 34, 14);
            copy.TitleFont = UiTheme.HudWide;
            copy.TooltipText = L.T("Copies one anonymous line (your rank and skill numbers, no names) to paste in #coach-calibration on the ValTrainer Discord. It helps calibrate the rank estimate.");
            actions.AddChild(copy);
        }
        content.AddChild(actions);
        return panel;
    }

    Control? picker;

    /// <summary>Rank picker overlay: Iron 1 … Immortal 3, Radiant, or "don't say" (clears it).</summary>
    void OpenRankPicker()
    {
        if (picker != null && IsInstanceValid(picker)) return;
        float k = K;
        var overlay = new Control { MouseFilter = MouseFilterEnum.Stop };
        overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var dim = new DrawBox { MouseFilter = MouseFilterEnum.Ignore, OnDraw = d => d.DrawRect(new Rect2(Vector2.Zero, d.Size), new Color(0, 0, 0, 0.6f)) };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        overlay.AddChild(dim);
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        overlay.AddChild(center);
        var panel = new VPanel { Title = "YOUR VALORANT RANK", Caption = L.T("stays on this PC"), K = k, Fill = new Color(0.07f, 0.11f, 0.15f, 0.98f) };
        center.AddChild(panel);
        var v = VBox(12 * k);
        panel.AddChild(v);
        v.AddChild(Para(L.T("Pick your current competitive rank. The coach shows how your aim compares with it."), UiTheme.Body, 15, UiTheme.Dim));
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", (int)(8 * k));
        grid.AddThemeConstantOverride("v_separation", (int)(6 * k));
        v.AddChild(grid);
        int cur = ActualRank.Value;
        void Pick(int r)
        {
            ActualRank.Set(r);
            ClosePicker();
            Rebuild();
        }
        for (int g = 0; g < 8; g++)
        {
            var name = Lbl(L.Upper(L.T(CoachRank.Names[g])), UiTheme.Display, 22, CoachRank.Colors[g]);
            name.CustomMinimumSize = new Vector2(190 * k, 0);
            name.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            grid.AddChild(name);
            for (int dv = 1; dv <= 3; dv++)
            {
                int r = ActualRank.Make(g, dv);
                var b = Btn(L.Raw(dv.ToString(Inv)), VButton.Look.Select, () => Pick(r), 84, 40, 19);
                b.Selected = r == cur;
                grid.AddChild(b);
            }
        }
        var bottom = HBox(10 * k);
        v.AddChild(bottom);
        var rad = Btn(L.Upper(L.T(CoachRank.Names[8])), VButton.Look.Select, () => Pick(ActualRank.Radiant), 190, 44, 19);
        rad.Selected = cur == ActualRank.Radiant;
        bottom.AddChild(rad);
        bottom.AddChild(Expander());
        var clear = Btn("DON'T SAY", VButton.Look.Secondary, () => Pick(ActualRank.None), 150, 44, 17);
        clear.TooltipText = L.T("Unranked, or you'd rather not say: removes the rank");
        bottom.AddChild(clear);
        bottom.AddChild(Btn("CANCEL", VButton.Look.Ghost, ClosePicker, 120, 44, 17));
        picker = overlay;
        AddChild(overlay);
    }

    void ClosePicker()
    {
        if (picker != null && IsInstanceValid(picker)) picker.QueueFree();
        picker = null;
    }

    protected override void Back()
    {
        if (picker != null && IsInstanceValid(picker)) { ClosePicker(); return; }
        base.Back();
    }

    // ---------------- skills ----------------

    Control SkillsPanel(SkillProfile p)
    {
        float k = K;
        int rated = p.Skills.Count(CoachRank.Rated);
        var panel = new VPanel { Title = "SKILL BREAKDOWN", Caption = L.F($"{rated} of 8 rated · hover a skill for details"), K = k, SizeFlagsVertical = SizeFlags.ExpandFill };
        var h = HBox(14 * k);
        panel.AddChild(h);
        h.AddChild(new DrawBox { CustomMinimumSize = new Vector2(388 * k, 0), OnDraw = d => DrawRadar(d, p) });
        var rows = VBox(4 * k);
        rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        h.AddChild(rows);
        int i = 0;
        foreach (var s in Enum.GetValues<Skill>())
            rows.AddChild(new SkillRow { Skill = s, Rating = p.Skills.FirstOrDefault(r => r.Skill == s), K = k, Stripe = i++ % 2 == 0 });
        return panel;
    }

    void DrawRadar(DrawBox d, SkillProfile p)
    {
        float k = K;
        // Leave room for the widest side label (the 10 px font floor makes labels relatively wider in small windows,
        // which used to push "TRACKING / DIAMOND 1" under the skill list at 1024×768).
        int nameFs = UiTheme.Fs(15, k), rankFs = UiTheme.Fs(12.5f, k);
        float labelW = 0;
        foreach (var sk in Enum.GetValues<Skill>())
        {
            var rating = p.Skills.FirstOrDefault(x => x.Skill == sk);
            labelW = Mathf.Max(labelW, Gfx.TextW(UiTheme.Display, CoachSkills.Short(sk), nameFs));
            if (CoachRank.Rated(rating)) labelW = Mathf.Max(labelW, Gfx.TextW(UiTheme.Display, CoachRank.Name(rating!.Tier), rankFs));
        }
        float margin = Mathf.Max(74 * k, labelW + 20 * k);
        float R = Mathf.Max(30 * k, Mathf.Min(d.Size.X / 2 - margin, d.Size.Y / 2 - 70 * k));
        var c = new Vector2(d.Size.X / 2, d.Size.Y / 2 - 14 * k);
        CoachDraw.Radar(d, c, R, k, p);
        int ls = UiTheme.Fs(12, k);
        float ly = c.Y + R + 62 * k;
        if (ly > d.Size.Y - 4 * k) return;
        string legend = L.T(CoachData.HasOverall(p) ? "dashed ring = your overall rank" : "centre = Iron · rim = Radiant");
        Gfx.TextC(d, UiTheme.Body, legend, d.Size.X / 2, ly, ls, UiTheme.Faint);
    }

    // ---------------- Coach history / strengths / Issues shortcut ----------------

    Control CoachHistoryPanel(SkillProfile p)
    {
        float k = K;
        var panel = new VPanel { Title = "COACH HISTORY", K = k, Pad = 14, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var panelRows = panel.Stack();
        if (archiveData == null)
        {
            panel.Caption = "LOADING SAVED COACH SNAPSHOTS";
            panelRows.AddChild(Para("Loading Coach history in the background…", UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        int total = archiveData.CoachHistoryCount;
        if (showAllCoachHistory && allCoachHistory == null)
        {
            if (allCoachHistoryTask == null)
                allCoachHistoryTask = Task.Run(() => CoachHistoryStore.LoadAll());
            panel.Caption = "LOADING COMPLETE HISTORY";
            panelRows.AddChild(Para("The full snapshot archive is being read in the background…", UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        IReadOnlyList<CoachHistorySnapshot> history = showAllCoachHistory
            ? allCoachHistory!
            : archiveData.RecentCoachHistory;
        var chartHistory = history.TakeLast(24).ToList();
        panel.Caption = total > 0 ? $"{total} SAVED SNAPSHOTS · FULL HISTORY RETAINED"
            : "SAVED AFTER EACH NEW RUN-HISTORY REVISION";

        if (history.Count == 0)
        {
            panelRows.AddChild(Para("Your rank and skill progression will appear here after the first Coach snapshot.",
                UiTheme.Body, 14, UiTheme.Dim));
            return panel;
        }

        var valid = chartHistory.Where(x => CoachRank.Rated(x.OverallTier)).ToList();
        panelRows.AddChild(new DrawBox
        {
            CustomMinimumSize = new Vector2(0, 94 * k),
            OnDraw = d =>
            {
                var r = new Rect2(8 * k, 8 * k, Math.Max(0, d.Size.X - 16 * k), Math.Max(0, d.Size.Y - 20 * k));
                d.DrawRect(new Rect2(r.Position.X, r.End.Y, r.Size.X, 1), new Color(UiTheme.Text, 0.1f));
                if (valid.Count == 0)
                {
                    Gfx.TextC(d, UiTheme.Body, "NOT RATED YET", r.GetCenter().X, r.GetCenter().Y, UiTheme.Fs(13, k), UiTheme.Faint);
                    return;
                }
                float X(int i) => valid.Count == 1 ? r.GetCenter().X : r.Position.X + i * r.Size.X / (valid.Count - 1);
                float Y(float tier) => r.End.Y - Mathf.Clamp((tier + 0.5f) / 5f, 0, 1) * r.Size.Y;
                for (int band = 0; band < 5; band++)
                {
                    float y = Y(band + 0.5f);
                    d.DrawLine(new Vector2(r.Position.X, y), new Vector2(r.End.X, y), new Color(UiTheme.Text, 0.05f), 1f);
                }
                for (int i = 1; i < valid.Count; i++)
                {
                    var a = new Vector2(X(i - 1), Y(valid[i - 1].OverallTier));
                    var b = new Vector2(X(i), Y(valid[i].OverallTier));
                    d.DrawLine(a, b, new Color(UiTheme.Accent, 0.9f), Math.Max(2, 2.2f * k), true);
                }
                for (int i = 0; i < valid.Count; i++)
                {
                    var point = new Vector2(X(i), Y(valid[i].OverallTier));
                    d.DrawCircle(point, i == valid.Count - 1 ? 4.5f * k : 2.8f * k,
                        i == valid.Count - 1 ? UiTheme.Good : CoachRank.Col(valid[i].OverallTier));
                }
            },
        });

        var latest = history[^1];
        var summary = new HFlowContainer();
        summary.AddThemeConstantOverride("h_separation", (int)(12 * k));
        summary.AddThemeConstantOverride("v_separation", (int)(7 * k));
        summary.AddChild(Lbl($"LATEST · {latest.RunCount} RUNS", UiTheme.HudWide, 11.5f, UiTheme.Dim));
        summary.AddChild(Lbl(CoachRank.Title(latest.OverallTier), UiTheme.Display, 18,
            CoachRank.Rated(latest.OverallTier) ? CoachRank.Col(latest.OverallTier) : UiTheme.Faint));
        summary.AddChild(Lbl($"{latest.ActiveIssueCount} ACTIVE ISSUES", UiTheme.HudWide, 11.5f,
            latest.ActiveIssueCount > 0 ? UiTheme.Warn : UiTheme.Good));
        panelRows.AddChild(summary);
        panelRows.AddChild(Para("Each snapshot stores the run count, setup, overall estimate and all eight skill ratings. Older snapshots are never auto-deleted.",
            UiTheme.Body, 12.5f, UiTheme.Faint));

        if (total > 24)
            panelRows.AddChild(Btn(showAllCoachHistory ? "SHOW RECENT 24" : $"VIEW FULL HISTORY · {total}",
                VButton.Look.Ghost, ToggleCoachHistory, 230, 36, 13));

        if (showAllCoachHistory)
        {
            panelRows.AddChild(new SectionLabel { Text = "EVERY SAVED SNAPSHOT", K = k });
            var list = VBox(9 * k);
            list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            foreach (var item in history.OrderByDescending(x => x.LatestRunWhen).ThenByDescending(x => x.RunCount))
            {
                var snapshot = new VPanel
                {
                    K = k,
                    Pad = 10,
                    Fill = new Color(0.055f, 0.085f, 0.12f, 0.92f),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                var snapshotBody = VBox(7 * k);
                snapshotBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                snapshot.AddChild(snapshotBody);

                var heading = new HFlowContainer();
                heading.AddThemeConstantOverride("h_separation", (int)(10 * k));
                heading.AddThemeConstantOverride("v_separation", (int)(4 * k));
                string date = item.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
                heading.AddChild(Para(date, UiTheme.HudWide, 12.5f, UiTheme.Text));
                heading.AddChild(Lbl(CoachRank.Title(item.OverallTier), UiTheme.Display, 17,
                    CoachRank.Rated(item.OverallTier) ? CoachRank.Col(item.OverallTier) : UiTheme.Faint));
                snapshotBody.AddChild(heading);

                var stats = new GridContainer { Columns = GetViewportRect().Size.X < 800 ? 1 : 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                stats.AddThemeConstantOverride("h_separation", (int)(12 * k));
                stats.AddThemeConstantOverride("v_separation", (int)(6 * k));
                void Stat(string label, string value, Color tint)
                {
                    var tile = VBox(2 * k);
                    tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    var caption = Para(label, UiTheme.HudWide, 10.5f, UiTheme.Dim);
                    caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    var number = Para(value, UiTheme.Body, 13.5f, tint);
                    number.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    tile.AddChild(caption);
                    tile.AddChild(number);
                    stats.AddChild(tile);
                }
                Stat("RUNS ANALYSED", item.RunCount.ToString(Inv), UiTheme.Text);
                Stat("ACTIVE ISSUES", item.ActiveIssueCount.ToString(Inv), item.ActiveIssueCount > 0 ? UiTheme.Warn : UiTheme.Good);
                Stat("MOUSE DPI", item.Dpi > 0 ? item.Dpi.ToString("N0", Inv) : "—", UiTheme.Text);
                snapshotBody.AddChild(stats);

                var skillGrid = new GridContainer { Columns = GetViewportRect().Size.X < 920 ? 2 : 4, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                skillGrid.AddThemeConstantOverride("h_separation", (int)(8 * k));
                skillGrid.AddThemeConstantOverride("v_separation", (int)(6 * k));
                foreach (var skill in item.Skills.OrderBy(x => x.Skill))
                {
                    var skillTile = VBox(2 * k);
                    skillTile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    var skillName = Para(CoachSkills.Short(skill.Skill), UiTheme.HudWide, 10.5f, UiTheme.Dim);
                    var skillRank = Para(CoachRank.Title(skill.Tier), UiTheme.Body, 12,
                        CoachRank.Rated(skill.Tier) ? CoachRank.Col(skill.Tier) : UiTheme.Faint);
                    skillName.SizeFlagsHorizontal = skillRank.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    skillTile.AddChild(skillName);
                    skillTile.AddChild(skillRank);
                    skillGrid.AddChild(skillTile);
                }
                snapshotBody.AddChild(skillGrid);
                list.AddChild(snapshot);
            }
            panelRows.AddChild(list);
        }
        return panel;
    }

        Control LatestRunMetricsPanel(RunMetricsOverview? latest, bool loading)
    {
        float k = K;
        var panel = new VPanel { Title = "LATEST RUN · AIM METRICS", Caption = "REPLAY-LINKED · TOOLTIP DEFINITIONS ON HOVER", K = k, Pad = 14, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var panelRows = panel.Stack();
        if (loading)
        {
            panelRows.AddChild(Para("Loading compact run metrics…", UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }
        if (latest == null)
        {
            panelRows.AddChild(Para("Detailed run metrics will appear after your next recorded drill or Sens Finder session.",
                UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        string mode = L.Upper(RewindData.ModeName(latest.Mode));
        string sensitivityLabel = latest.Mode == "rawaccel_sensfinder" ? "BASE SENS" : "SENS";
        var meta = Para($"{mode} · {latest.When.ToLocalTime():yyyy-MM-dd HH:mm} · {sensitivityLabel} {latest.Sensitivity:0.000} · {latest.Dpi} DPI",
            UiTheme.HudWide, 12.5f, UiTheme.Dim);
        meta.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        meta.TooltipText = "The most recent run with a saved Replay and detailed metrics report. For Raw Accel Sens Finder, the sensitivity shown is Base Sens.";
        panelRows.AddChild(meta);

        string[] keys =
        {
            "flick.n_over", "flick.n_under", "flick.mean_overshoot_deg", "flick.mean_undershoot_deg",
            "track.ontarget", "track.lag_deg", "track.jitter", "react.ms",
            "xhair.below_pct", "move.stop_ms", "spray.v_abs",
        };
        var rows = keys.Where(latest.Metrics.ContainsKey).ToList();
        if (rows.Count == 0)
        {
            panelRows.AddChild(Para("This mode did not emit the standard Flick / Tracking metrics. Open the Replay's METRICS tab for the full mode-specific report.",
                UiTheme.Body, 13, UiTheme.Dim));
        }
        else
        {
            var grid = new GridContainer
            {
                Columns = GetViewportRect().Size.X < 920f ? 1 : 2,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            grid.AddThemeConstantOverride("h_separation", (int)(10 * k));
            grid.AddThemeConstantOverride("v_separation", (int)(8 * k));
            foreach (string key in rows)
            {
                var definition = RunMetricCatalog.Get(key);
                var tile = new VPanel
                {
                    K = k,
                    Pad = 8,
                    Fill = new Color(0.055f, 0.085f, 0.12f, 0.92f),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                var content = VBox(3 * k);
                content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var name = Para(definition.Label, UiTheme.HudWide, 11.5f, UiTheme.Dim);
                name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                RunMetricCatalog.Attach(name, key);
                var value = Para(RunMetricCatalog.Format(key, latest.Metrics[key]), UiTheme.Display, 15, UiTheme.Accent);
                value.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                RunMetricCatalog.Attach(value, key);
                content.AddChild(name);
                content.AddChild(value);
                tile.AddChild(content);
                grid.AddChild(tile);
            }
            panelRows.AddChild(grid);
        }

        panelRows.AddChild(Para("Counts, angles, rates and normalized errors have hover definitions. Full frame-by-frame values remain in the Replay report.",
            UiTheme.Body, 12.5f, UiTheme.Faint));
        var actionRow = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.End };
        var replay = Btn("VIEW ALL METRICS IN REPLAY", VButton.Look.Secondary,
            () => OpenLatestMetricsReplay(latest.ReplayFile), 230, 36, 12);
        replay.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        actionRow.AddChild(replay);
        panelRows.AddChild(actionRow);
        return panel;
    }

        void OpenLatestMetricsReplay(string replayFile)
    {
        if (string.IsNullOrWhiteSpace(replayFile) || !File.Exists(replayFile)) return;
        Task.Run(() => RunTelemetry.Load(replayFile)).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result != null)
                CallDeferred(nameof(OpenLatestMetricsReplayDeferred), replayFile);
        });
    }

    void OpenLatestMetricsReplayDeferred(string replayFile)
    {
        var run = RunTelemetry.Load(replayFile);
        if (run != null)
            RewindScreen.OpenAt(Main.I, run, RunInsights.Build(run), "METRICS", 0);
    }

    Control RawAccelProfilePanel(RunMetricsOverview? latest)
    {
        float k = K;
        var panel = new VPanel
        {
            Title = "RAW ACCEL PROFILE · LAST RUN",
            Caption = "READ-ONLY SETTINGS SNAPSHOT · DRIVER ACTIVATION NOT VERIFIED",
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var panelRows = panel.Stack();
        if (latest?.RawAccelProfile is not { } profile)
        {
            panelRows.AddChild(Para(latest?.RawAccelProfileStatus ?? "No run profile snapshot is available yet.",
                UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        var identity = VBox(3 * k);
        identity.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var profileName = Para(profile.Name, UiTheme.Display, 17, UiTheme.Text);
        profileName.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        profileName.TooltipText = "Exact profile selected from settings.json when the run started. This does not prove that the profile was active in the kernel driver.";
        identity.AddChild(profileName);
        var mode = Lbl(profile.CombinedInput == true ? "WHOLE · COMBINED INPUT" : "BY COMPONENT · INDEPENDENT X / Y CURVES",
            UiTheme.HudWide, 12, UiTheme.Warn);
        mode.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        mode.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        mode.TooltipText = "Whole mode shares the X curve for the input vector; By Component evaluates the X and Y curves independently.";
        identity.AddChild(mode);
        panelRows.AddChild(identity);

        var detailGrid = new GridContainer
        {
            Columns = GetViewportRect().Size.X < 920f ? 1 : 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        detailGrid.AddThemeConstantOverride("h_separation", (int)(12 * k));
        detailGrid.AddThemeConstantOverride("v_separation", (int)(10 * k));
        panelRows.AddChild(detailGrid);
        void Add(string label, string value, string help)
        {
            var tile = VBox(2 * k);
            tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var name = Para(label, UiTheme.HudWide, 10.5f, UiTheme.Dim);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.TooltipText = help;
            var val = Para(value, UiTheme.Body, 13, UiTheme.Text);
            val.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            val.TooltipText = help;
            tile.AddChild(name);
            tile.AddChild(val);
            detailGrid.AddChild(tile);
        }

        string Axis(RawAccelSettingsService.Axis axis) =>
            $"{axis.Mode} · {(axis.GainEnabled == true ? "GAIN" : "LEGACY")}";
        Add("X / horizontal mode", Axis(profile.Horizontal),
            "The exact X-axis curve type and activation mode. In Whole mode X is the shared curve for the entire input vector.");
        Add("Y / vertical mode", Axis(profile.Vertical),
            "The Y curve is independent only in By Component mode. In Whole mode Raw Accel uses the shared X curve.");
        Add("Sync Speed X / Y", $"{profile.Horizontal.SyncSpeed:0.###} / {profile.Vertical.SyncSpeed:0.###}",
            "Reference input speed where the Synchronous curve crosses multiplier 1.0, after Domain weighting.");
        Add("Motivity X / Y", $"{profile.Horizontal.Motivity:0.###} / {profile.Vertical.Motivity:0.###}",
            "Motivity controls low/high curve limits. A higher Motivity creates a wider acceleration/deceleration range.");
        Add("Gamma X / Y", $"{profile.Horizontal.Gamma:0.###} / {profile.Vertical.Gamma:0.###}",
            "Gamma changes the logarithmic Synchronous curve shape and how quickly it transitions around Sync Speed.");
        Add("Curve Smooth X / Y", $"{profile.Horizontal.Smooth:0.###} / {profile.Vertical.Smooth:0.###}",
            "Curve Smooth controls the activation transition shape. It is distinct from Input / Scale / Output half-life time filters.");
        Add("Jump Input / Output X", string.Equals(profile.Horizontal.Mode, "jump", StringComparison.OrdinalIgnoreCase)
                ? $"{profile.Horizontal.JumpInput:0.###} / {profile.Horizontal.JumpOutput:0.###}" : "— (not a Jump curve)",
            "Jump Input is the transition threshold. Jump Output is the high-speed multiplier plateau in LEGACY mode or the asymptotic integrated gain limit in GAIN mode. This only applies when X is a Jump curve.");
        Add("Jump Input / Output Y", string.Equals(profile.Vertical.Mode, "jump", StringComparison.OrdinalIgnoreCase)
                ? $"{profile.Vertical.JumpInput:0.###} / {profile.Vertical.JumpOutput:0.###}" : "— (not a Jump curve)",
            "The same Jump threshold / output pair for the independent Y curve. In Whole mode the X curve is shared for the whole input vector.");
        Add("Lp Norm / input speed cap", $"{profile.LpNorm:0.###} / {profile.InputSpeedCap:0.###}",
            "Lp Norm combines X/Y speed in Whole mode: p=2 is Euclidean magnitude and high p approaches the largest axis component. Input Speed Cap clamps the vector speed before Domain weighting.");
        Add("Rotation / angle snap", $"{profile.RotationDegrees:0.###}° / {profile.AngleSnappingDegrees:0.###}°",
            "Rotation transforms the input vector before curve evaluation. Angle Snap can constrain near-horizontal or near-vertical movement directions.");
        Add("Domain X / Y", $"{profile.DomainX:0.###} / {profile.DomainY:0.###}",
            "Domain weights scale input speed before evaluating the curve. They change where the curve is sampled.");
        Add("Range X / Y", $"{profile.RangeX:0.###} / {profile.RangeY:0.###}",
            "Range weights scale only the acceleration delta: 1 + (curve multiplier − 1) × range.");
        Add("Input / Scale / Output half-life", $"{profile.InputHalfLifeMs:0.###} / {profile.ScaleHalfLifeMs:0.###} / {profile.OutputHalfLifeMs:0.###} ms",
            "Three independent stateful filters: linear EMA with trend for input speed, simple EMA for scale, and linear EMA with trend for output movement.");
        Add("Output DPI / YX ratio", $"{profile.OutputDpi:0.###} / {profile.YxOutputDpiRatio:0.###}",
            "Global output DPI scaling and the vertical-to-horizontal output ratio, applied after acceleration / smoothing.");
        Add("L/R · U/D output ratios", $"{profile.LrOutputDpiRatio:0.###} / {profile.UdOutputDpiRatio:0.###}",
            "Directional output multipliers applied to negative X (left) and negative Y (up), respectively.");

        var status = Para(latest.RawAccelProfileStatus, UiTheme.Body, 11.5f, UiTheme.Warn);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.TooltipText = "A settings.json profile snapshot is read-only. The game does not claim that the active Raw Accel kernel driver assignment is independently verified.";
        panelRows.AddChild(status);
        return panel;
    }

        Control StrengthsPanel(SkillProfile p)
    {
        float k = K;
        var panel = new VPanel
        {
            Title = "WHAT YOU DO WELL",
            Caption = p.Strengths.Count > 0 ? $"{p.Strengths.Count} POSITIVE SIGNAL(S)" : "STRENGTHS APPEAR AS MORE DATA BUILDS",
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var list = VBox(7 * k);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.AddChild(list);
        if (p.Strengths.Count == 0)
            list.AddChild(Para("Keep training consistently. The Coach will surface your strongest mechanics as enough samples accumulate.",
                UiTheme.Body, 14, UiTheme.Dim));
        else
            foreach (string strength in p.Strengths)
                list.AddChild(Para("✓  " + strength, UiTheme.Body, 14, UiTheme.Good));
        return panel;
    }

    Control IssuesShortcutPanel(SkillProfile p)
    {
        float k = K;
        var panel = new VPanel
        {
            Title = "ISSUE TRACKER",
            Caption = "SEPARATE WORKSPACE · FULL REPLAY EVIDENCE",
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var content = VBox(7 * k);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.AddChild(content);
        var row = new HFlowContainer();
        row.AddThemeConstantOverride("h_separation", (int)(10 * k));
        row.AddThemeConstantOverride("v_separation", (int)(6 * k));
        row.AddChild(Lbl(L.P(p.Problems.Count, $"{p.Problems.Count} ACTIVE FINDING", $"{p.Problems.Count} ACTIVE FINDINGS"),
            UiTheme.Display, 20, p.Problems.Count > 0 ? UiTheme.Warn : UiTheme.Good));
        row.AddChild(Btn("OPEN ISSUES", VButton.Look.Secondary, Main.I.ShowIssues, 150, 40, 15));
        content.AddChild(row);
        content.AddChild(Para("Issues keeps every recorded occurrence and opens the exact moment in its original Replay.",
            UiTheme.Body, 13, UiTheme.Faint));
        return panel;
    }

    // ---------------- sensitivity ----------------

    Control SensPanel(SkillProfile p, RunMetricsOverview? latestRun)
    {
        if (showSensHistory && !showSensTestLog)
            return p.SensHistory == null ? SensHistoryEmptyPanel()
                : SensHistoryPanel(p.SensHistoryBy?.GetValueOrDefault(historyBy) ?? p.SensHistory);
        if (!StandaloneSensitivity && latestRun?.Mode == "rawaccel_sensfinder")
            return RawAccelBaseSensPanel(latestRun);

        float k = K;
        var a = p.Sens;
        bool has = a != null && a.RecommendedSens > 0;
        var panel = new VPanel
        {
            Title = "SENSITIVITY",
            Caption = has ? L.F($"recommendation · {CoachRank.ConfidenceLower(a!.Confidence)}") : "not enough data yet",
            K = k,
        };
        var v = VBox(10 * k);
        panel.AddChild(v);
        v.AddChild(SensTabs(false));
        v.AddChild(new DrawBox { CustomMinimumSize = new Vector2(0, 112 * k), OnDraw = d => DrawSens(d, p) });
        string reason = has
            ? a!.Reason
            : L.T("Not enough flick and tracking data for a recommendation yet. Play Head Flicks and Strafe Tracking a few times — or run the Sens Finder for a direct blind A/B test.");
        if (reason.Length > 0) v.AddChild(Para(reason, UiTheme.Body, 15, new Color(UiTheme.Text, 0.85f)));
        if (StandaloneSensitivity && RawAccelRecommendationPanel() is { } rawAccelRecommendation)
            v.AddChild(rawAccelRecommendation);

        var row = new HFlowContainer();
        row.AddThemeConstantOverride("h_separation", (int)(12 * k));
        row.AddThemeConstantOverride("v_separation", (int)(6 * k));
        v.AddChild(row);
        if (has && a!.Direction != "keep")
        {
            var tb = new VButton { Kind = VButton.Look.Primary, K = k, FontPx = 19, SubPx = 11.5f, CustomMinimumSize = new Vector2(280 * k, 48 * k) };
            tb.Pressed += () => ToggleTry(tb, a);
            ConfigureTry(tb, a);
            row.AddChild(tb);
        }
        var finder = Btn("RUN SENS FINDER", VButton.Look.Secondary, () => CoachData.StartDrill("sensfinder"), 220, 48, 19);
        finder.TooltipText = L.T("Blind A/B test of sensitivities with flicks + tracking (about 15 minutes)");
        finder.Disabled = !CoachData.HasDrill("sensfinder");
        row.AddChild(finder);
        var note = Para(L.T("ValTrainer can't change Valorant's settings — set it in Valorant: Settings → General → Mouse → Sensitivity."),
            UiTheme.Body, 12.5f, UiTheme.Faint);
        note.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        v.AddChild(note);
        return panel;
    }

    Control RawAccelBaseSensPanel(RunMetricsOverview latestRun)
    {
        float k = K;
        var panel = new VPanel
        {
            Title = "RAW ACCEL · BASE SENS ANALYSIS",
            Caption = "SYNCHRONOUS PROFILE · RECORDED SEARCH · REPLAY-LINKED",
            K = k,
            Pad = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var panelRows = panel.Stack();
        panelRows.AddChild(SensTabs(false));
        var grid = new GridContainer
        {
            Columns = GetViewportRect().Size.X < 920f ? 1 : 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grid.AddThemeConstantOverride("h_separation", (int)(12 * k));
        grid.AddThemeConstantOverride("v_separation", (int)(10 * k));
        panelRows.AddChild(grid);
        void Add(string label, string value, string help)
        {
            var tile = VBox(2 * k);
            tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var name = Para(label, UiTheme.HudWide, 10.5f, UiTheme.Dim);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.TooltipText = help;
            var result = Para(value, UiTheme.Body, 13.5f, UiTheme.Text);
            result.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            result.TooltipText = help;
            tile.AddChild(name);
            tile.AddChild(result);
            grid.AddChild(tile);
        }
        if (latestRun.RawAccelSearchResult is { } search)
        {
            Add("STARTING / RECOMMENDED BASE SENS", $"{search.StartingBaseSens:0.000} / {search.RecommendedBaseSens:0.000}",
                "Base Sens is the game's starting sensitivity before the Raw Accel velocity-dependent curve. The recommendation is not one fixed effective cm/360.");
            Add("BEST OBSERVED BASE SENS", search.BestObservedBaseSens.ToString("0.000", Inv),
                "Best candidate observed in this experiment. It is not a guaranteed global optimum outside the tested conditions.");
            Add("NEAR-BEST TESTED RANGE", $"{search.NearBestRangeMinBaseSens:0.000}–{search.NearBestRangeMaxBaseSens:0.000}",
                "Range of candidates considered near-best under the search's uncertainty rule. It only describes tested candidates.");
            Add("CANDIDATES TESTED / COMPETITIVE", $"{search.TestedBaseSens.Count} / {search.CompetitiveBaseSens.Count}",
                "Unique Base Sens candidates tested and the subset that remained within the competitive score range.");
            Add("SEARCH / DECISIVE STEPS", $"{search.SearchSteps} / {search.DecisiveSteps}",
                "Search stages completed and comparisons that produced a decisive result.");
            Add("CHANGE / DIRECTION FLIPS", $"{search.ChangePercent:+0.0;-0.0;0.0}% / {search.DirectionFlips}",
                "Percentage change from the starting Base Sens and the number of times the search reversed direction.");
            Add("CONFIDENCE / CONFIRMATION", $"{search.Confidence} · {(search.Confirmed ? "CONFIRMED" : "NOT CONFIRMED")}",
                "Confidence is based on observed comparisons. A recommendation that was not confirmed should be treated as provisional.");
            Add("BOUNDS / STATUS", $"{search.MinimumBaseSens:0.000}–{search.MaximumBaseSens:0.000} · {(search.AtSearchLimit ? "LIMIT REACHED" : search.Aborted ? "ABORTED" : "WITHIN LIMIT")}",
                "The allowed Base Sens search bounds and whether the search stopped at a boundary or was aborted.");
        }
        else panelRows.AddChild(Para("The Replay-linked Raw Accel experiment report is not available for this run.", UiTheme.Body, 13, UiTheme.Dim));

        if (latestRun.RawAccelSensFinderProfile is { } snapshot)
        {
            Add("CURVE / INPUT MODE", $"{snapshot.InputMode} · X {snapshot.ModeX} · Y {snapshot.ModeY}",
                "Exact curve and Whole / By Component mode captured when this Raw Accel Sens Finder run started.");
            Add("GAIN X / Y", $"{(snapshot.GainX ? "ON" : "OFF")} / {(snapshot.GainY ? "ON" : "OFF")}",
                "Gain integrates the lower-speed curve response and divides by current speed. It is distinct from Legacy's instantaneous activation multiplier.");
            Add("SYNC SPEED X / Y", $"{snapshot.SyncSpeedX:0.###} / {snapshot.SyncSpeedY:0.###}",
                "Reference input speeds where the Synchronous Legacy curve crosses multiplier 1.0, after Domain weighting.");
            Add("MOTIVITY X / Y", $"{snapshot.MotivityX:0.###} / {snapshot.MotivityY:0.###}",
                "Motivity sets the lower and upper response range of the Synchronous curve.");
            Add("GAMMA / SMOOTH X", $"{snapshot.GammaX:0.###} / {snapshot.SmoothX:0.###}",
                "Gamma shapes the logarithmic transition around Sync Speed. Curve Smooth controls activation sharpness and is separate from time-based smoothing.");
            Add("DOMAIN X / Y", $"{snapshot.DomainX:0.###} / {snapshot.DomainY:0.###}",
                "Domain scales input speed before evaluating the curve; it changes where a given input speed lands on the curve.");
            Add("RANGE X / Y", $"{snapshot.RangeX:0.###} / {snapshot.RangeY:0.###}",
                "Range scales the acceleration delta: 1 + (curve multiplier − 1) × range weight.");
            Add("INPUT / SCALE / OUTPUT HALF-LIFE", $"{snapshot.InputSmoothHalfLife:0.###} / {snapshot.ScaleSmoothHalfLife:0.###} / {snapshot.OutputSmoothHalfLife:0.###} ms",
                "Three stateful time filters used at different stages. These values do not describe the separate curve Smooth parameter.");
            Add("OUTPUT DPI / YX RATIO", $"{snapshot.OutputDpi:0.###} / {snapshot.YxOutputDpiRatio:0.###}",
                "Output DPI scaling and vertical-to-horizontal output ratio from the imported settings.json profile.");
        }
        if (latestRun.RawAccelComparison is { } comparison)
        {
            Add("FINAL A / B BASE SENS", $"{comparison.SensA:0.000} / {comparison.SensB:0.000}",
                "Two blind Base Sens values compared in the final paired comparison; the Raw Accel profile and DPI remain fixed.");
            Add("FINAL SUGGESTION / WINNER", $"{comparison.SuggestedBaseSens:0.000} · {comparison.Winner}",
                "Suggested Base Sens and the winning blind condition from the final comparison.");
            Add("DIFFERENCE / STANDARD ERROR", $"{comparison.Difference:0.###} / {comparison.StandardError:0.###}",
                "Observed paired score difference and its standard error. Large uncertainty makes a small difference inconclusive.");
            Add("FLICK / MICRO / TRACKING T", $"{comparison.FlickT:0.###} / {comparison.MicroT:0.###} / {comparison.TrackT:0.###}",
                "Task-specific comparison statistics. A candidate can perform differently across Flick, Micro and Tracking.");
        }

        var note = Para("Only the imported settings snapshot and recorded in-game samples are shown. ScreenRelative movement may already be Raw Accel-transformed; this report does not pretend it is pre-driver physical HID input.",
            UiTheme.Body, 11.5f, UiTheme.Faint);
        note.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        note.TooltipText = "The active kernel-driver profile is not programmatically verified. Configured DPI / polling values are not hardware read-back, and game-observed mouse deltas are not guaranteed raw HID counts.";
        panelRows.AddChild(note);
        var footer = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.End };
        var replay = Btn("OPEN THIS RUN IN REPLAY", VButton.Look.Secondary,
            () => OpenLatestMetricsReplay(latestRun.ReplayFile), 190, 36, 12);
        replay.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        footer.AddChild(replay);
        panelRows.AddChild(footer);
        return panel;
    }

        Control RawAccelHistoryPanel(IReadOnlyList<RunMetricsOverview>? recentMetrics)
    {
        float k = K;
        var panel = new VPanel
        {
            Title = "RAW ACCEL · BASE SENS HISTORY",
            Caption = recentMetrics == null ? "LOADING RECORDED TESTS" : "RECORDED SENS FINDER RUNS · OPEN ANY ORIGINAL REPLAY",
            K = k,
            Pad = 14,
        };
        var panelRows = panel.Stack();
        if (recentMetrics == null)
        {
            panelRows.AddChild(Para("Loading recorded Base Sens results in the background…", UiTheme.Body, 12, UiTheme.Dim));
            return panel;
        }

        var runs = recentMetrics
            .Where(x => x.Mode == "rawaccel_sensfinder" && x.RawAccelSearchResult != null)
            .OrderByDescending(x => x.When).ToList();
        panel.Caption = $"{runs.Count} RECORDED SENS FINDER RUNS · OPEN ANY ORIGINAL REPLAY";
        if (runs.Count == 0)
        {
            panelRows.AddChild(Para("Completed Raw Accel Sens Finder runs will appear here with their tested Base Sens and original Replay.",
                UiTheme.Body, 12, UiTheme.Dim));
            return panel;
        }
        var list = VBox(6 * k);
        foreach (var run in runs)
        {
            var search = run.RawAccelSearchResult!;
            var row = HBox(10 * k);
            var info = VBox(2 * k);
            info.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var summary = Para($"{run.When.ToLocalTime():yyyy-MM-dd HH:mm} · BASE {search.StartingBaseSens:0.000} → {search.RecommendedBaseSens:0.000} · {search.Confidence}",
                UiTheme.HudWide, 11, UiTheme.Text);
            summary.TooltipText = "Starting and recommended Base Sens from the saved Raw Accel Sens Finder report. This is the game's base value before the velocity-dependent curve.";
            info.AddChild(summary);
            var detail = Para($"BEST {search.BestObservedBaseSens:0.000} · RANGE {search.NearBestRangeMinBaseSens:0.000}–{search.NearBestRangeMaxBaseSens:0.000} · {search.TestedBaseSens.Count} CANDIDATES · {(search.Confirmed ? "CONFIRMED" : "UNCONFIRMED")}",
                UiTheme.Body, 10.5f, UiTheme.Dim);
            detail.TooltipText = "Best observed candidate, near-best tested interval, number of unique candidates, and whether the final recommendation passed confirmation.";
            info.AddChild(detail);
            row.AddChild(info);
            var replay = Btn("REPLAY", VButton.Look.Secondary, () => OpenLatestMetricsReplay(run.ReplayFile), 92, 34, 11);
            replay.Disabled = string.IsNullOrWhiteSpace(run.ReplayFile) || !File.Exists(run.ReplayFile);
            row.AddChild(replay);
            list.AddChild(row);
        }
        panelRows.AddChild(list);
        return panel;
    }

    static float Rounded(float sens) => MathF.Round(sens * 1000f) / 1000f;

    static bool TryActive(SensAdvice a)
    {
        var st = Main.I.Settings;
        return st.UseSensOverride && MathF.Abs(st.SensOverride - Rounded(a.RecommendedSens)) < 0.0006f;
    }

    void ConfigureTry(VButton b, SensAdvice a)
    {
        bool on = TryActive(a);
        b.Kind = on ? VButton.Look.Select : VButton.Look.Primary;
        b.Selected = on;
        b.Label = on ? "ACTIVE IN VALTRAINER" : "TRY IT IN VALTRAINER";
        b.Sub = on ? "click to switch back" : null;
        b.TooltipText = on
            ? L.T("ValTrainer is using the recommended sens. Click to go back to your previous sens.")
            : L.F($"Use {Rounded(a.RecommendedSens):0.000} in ValTrainer's drills (your Valorant settings stay unchanged)");
        b.QueueRedraw();
    }

    void ToggleTry(VButton b, SensAdvice a)
    {
        var st = Main.I.Settings;
        if (TryActive(a))
        {
            st.UseSensOverride = prevUse ?? false;
            if (prevUse == true) st.SensOverride = prevSens;
        }
        else
        {
            prevUse = st.UseSensOverride;
            prevSens = st.SensOverride;
            st.UseSensOverride = true;
            st.SensOverride = Rounded(a.RecommendedSens);
        }
        CoachData.SaveSettings();
        ConfigureTry(b, a);
    }

    void DrawSens(DrawBox d, SkillProfile p)
    {
        float k = K;
        var app = Main.I;
        var a = p.Sens;
        bool has = a != null && a.RecommendedSens > 0;
        float cur = has && a!.CurrentSens > 0 ? a.CurrentSens : app.Sens;
        int dpi = has && a!.Dpi > 0 ? a.Dpi : app.Settings.Dpi;
        float curCm = has && a!.CurrentCm360 > 0 ? a.CurrentCm360 : PlayerView.Cm360(cur, dpi);
        int cap = UiTheme.Fs(12, k), big = UiTheme.Fs(58, k), sub = UiTheme.Fs(14, k);

        void Block(float x, string caption, float sens, float cm, Color c)
        {
            Gfx.Text(d, UiTheme.HudWide, caption, x, Gfx.Mid(10 * k, cap), cap, UiTheme.Dim);
            Gfx.Text(d, UiTheme.Display, sens.ToString("0.000", Inv), x - 2 * k, 76 * k, big, c);
            Gfx.Text(d, UiTheme.Body, L.F($"{sens * dpi:0} eDPI · {cm:0.0} cm/360"), x, Gfx.Mid(100 * k, sub), sub, UiTheme.Dim);
        }

        Block(0, has ? L.T("CURRENT") : app.Settings.UseSensOverride ? L.T("CURRENT · VALTRAINER") : L.T("CURRENT · FROM VALORANT"), cur, curCm, UiTheme.Text);
        float colW = 190 * k, ax = colW + 46 * k, rx = colW + 104 * k;
        float? recCm = null;
        if (has)
        {
            float rec = a!.RecommendedSens;
            float rcm = a.RecommendedCm360 > 0 ? a.RecommendedCm360 : PlayerView.Cm360(rec, dpi);
            string dir = a.Direction;
            if (dir != "keep") recCm = rcm;
            var dc = dir == "keep" ? UiTheme.Good : UiTheme.Warn;
            float ay = 44 * k;
            if (dir == "lower")
            {
                Gfx.ChevronDown(d, new Vector2(ax, ay - 8 * k), 34 * k, 16 * k, 6 * k, dc);
                Gfx.ChevronDown(d, new Vector2(ax, ay + 6 * k), 34 * k, 16 * k, 6 * k, new Color(dc, 0.55f));
            }
            else if (dir == "higher")
            {
                Gfx.ChevronDown(d, new Vector2(ax, ay + 6 * k), 34 * k, -16 * k, -6 * k, dc);
                Gfx.ChevronDown(d, new Vector2(ax, ay - 8 * k), 34 * k, -16 * k, -6 * k, new Color(dc, 0.55f));
            }
            else
            {
                d.DrawRect(new Rect2(ax - 14 * k, ay - 8 * k, 28 * k, 5 * k), dc);
                d.DrawRect(new Rect2(ax - 14 * k, ay + 4 * k, 28 * k, 5 * k), dc);
            }
            int ps = UiTheme.Fs(20, k), ls = UiTheme.Fs(11, k);
            string pct = dir == "keep" || cur <= 0 ? L.T("KEEP") : string.Create(Inv, $"{(rec / cur - 1f) * 100f:+0;-0}%");
            Gfx.TextC(d, UiTheme.Display, pct, ax, Gfx.Mid(80 * k, ps), ps, dc);
            if (dir != "keep") Gfx.TextC(d, UiTheme.HudWide, dir == "lower" ? "LOWER" : dir == "higher" ? "HIGHER" : L.Raw(dir.ToUpperInvariant()), ax, Gfx.Mid(100 * k, ls), ls, UiTheme.Faint);
            string capText = L.T(dir != "keep" ? "RECOMMENDED" : a.Confidence < 0.5f ? "KEEP FOR NOW" : "KEEP YOUR SENS");
            Block(rx, capText, rec, rcm, dir == "keep" ? UiTheme.Text : UiTheme.Good);
        }
        else
        {
            int ns = UiTheme.Fs(22, k);
            Gfx.Text(d, UiTheme.HudWide, "RECOMMENDED", rx, Gfx.Mid(10 * k, cap), cap, UiTheme.Dim);
            Gfx.Text(d, UiTheme.Display, "NOT YET", rx, Gfx.Mid(50 * k, ns), ns, UiTheme.Faint);
        }

        float px0 = rx + 232 * k, px1 = d.Size.X - 6 * k;
        if (px1 - px0 >= 150 * k) ProBar(d, new Rect2(px0, 0, px1 - px0, d.Size.Y), k, curCm, recCm);
    }

    /// <summary>cm/360 on a log scale with the pro range (≈33–87 cm, median ≈54 cm) and your current / new sens.</summary>
    static void ProBar(CanvasItem d, Rect2 r, float k, float curCm, float? recCm)
    {
        const float lo = 15f, hi = 100f;
        float X(float cm) => r.Position.X + Mathf.Log(Mathf.Clamp(cm, lo, hi) / lo) / Mathf.Log(hi / lo) * r.Size.X;
        int cap = UiTheme.Fs(12, k), ls = UiTheme.Fs(11, k), ts = UiTheme.Fs(12, k);
        Gfx.Text(d, UiTheme.HudWide, "CM / 360 VS PROS", r.Position.X, Gfx.Mid(10 * k, cap), cap, UiTheme.Dim);
        float by = r.Position.Y + 50 * k, bh = 6 * k;
        d.DrawRect(new Rect2(r.Position.X, by, r.Size.X, bh), new Color(UiTheme.Text, 0.08f));
        d.DrawRect(new Rect2(X(33), by, X(87) - X(33), bh), new Color(UiTheme.Teal, 0.45f));
        d.DrawRect(new Rect2(X(54) - 1 * k, by - 4 * k, 2 * k, bh + 8 * k), UiTheme.Teal);
        foreach (int cm in new[] { 20, 30, 50, 80 })
            Gfx.TextC(d, UiTheme.Hud, cm.ToString(Inv), X(cm), Gfx.Mid(by + 20 * k, ts), ts, UiTheme.Faint);
        Gfx.Text(d, UiTheme.Body, "pros 33–87 cm · median 54", r.Position.X, Gfx.Mid(by + 46 * k, ts), ts, UiTheme.Teal);

        void Marker(float cm, string label, Color c, bool leftAlign)
        {
            float x = X(cm);
            Gfx.Diamond(d, new Vector2(x, by - 8 * k), 5.5f * k, 6.5f * k, c);
            if (leftAlign) Gfx.Text(d, UiTheme.HudWide, label, x - 3 * k, Gfx.Mid(by - 24 * k, ls), ls, c);
            else Gfx.TextR(d, UiTheme.HudWide, label, x + 3 * k, Gfx.Mid(by - 24 * k, ls), ls, c);
        }
        bool recRight = recCm is { } rc0 && rc0 >= curCm;
        Marker(curCm, L.T("NOW"), UiTheme.Text, recCm == null || !recRight);
        if (recCm is { } rc) Marker(rc, L.C("sens", "NEW"), UiTheme.Good, recRight); // the new sens ("NEW" alone: a new drill)
    }

    // ---------------- small builders ----------------

    Label Para(string text, Font f, float px, Color c)
    {
        var l = Lbl(text, f, px, c);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        l.CustomMinimumSize = new Vector2(60 * K, 0);
        return l;
    }

}

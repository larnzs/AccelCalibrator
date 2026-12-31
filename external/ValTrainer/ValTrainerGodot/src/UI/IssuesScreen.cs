using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Game.Replay;

namespace ValTrainer.UI;

/// <summary>
/// Independent What to Fix workspace. Current Coach diagnoses are joined with every archived occurrence,
/// and each occurrence opens the exact moment in its source Replay.
/// </summary>
public partial class IssuesScreen : ScreenBase
{
    enum IssueFilter { All, Active, Past }
    enum IssueTab { Overview, Samples }

    sealed class Occurrence
    {
        public IssueRunArchive Run = null!;
        public IssueMomentArchive Moment = null!;
    }

    sealed class ReplayOpen
    {
        public RunTelemetry Run = null!;
        public RunInsights Insights = null!;
        public string Code = "";
        public float StartAt;
    }

    sealed class IssueArchiveSnapshot
    {
        public IReadOnlyList<IssueRunArchive> Archives { get; init; } = Array.Empty<IssueRunArchive>();
        public List<Occurrence> Occurrences { get; init; } = new();
        public Dictionary<string, List<Occurrence>> ByCode { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> SearchTextByCode { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> RunsByCode { get; init; } = new(StringComparer.Ordinal);
        public int RunsWithIssuesCount { get; init; }
    }

    static IssueFilter filter;
    static IssueTab selectedTab;
    static string? selectedIssueCode;
    static string searchText = "";
    const int IssueSamplePageSize = 80;
    static int sampleRowsLimit = IssueSamplePageSize;

    static readonly object ArchiveLoadGate = new();
    static IssueArchiveSnapshot? sharedArchiveCache;
    static DateTime sharedArchiveCacheAtUtc;
    static Task<IssueArchiveSnapshot>? sharedArchiveTask;
    static Task<IssueArchiveSnapshot>? sharedBackfillTask;
    static bool sharedBackfillCompleted;

    SkillProfile? profile;
    IReadOnlyList<IssueRunArchive>? archives;
    Task<IssueArchiveSnapshot>? historyTask;
    Task<IssueArchiveSnapshot>? backfillTask;
    Task<ReplayOpen?>? replayTask;
    VButton? pendingReplayButton;
    List<Occurrence> occurrenceIndex = new();
    Dictionary<string, List<Occurrence>> occurrencesByCode = new(StringComparer.Ordinal);
    int runsWithIssuesCount;
    readonly Dictionary<string, RunMetricsOverview?> runMetricsCache = new(StringComparer.Ordinal);
    Task<Dictionary<string, RunMetricsOverview?>>? sampleMetricsTask;
    bool sampleMetricsRefreshPending;
    Dictionary<string, string> occurrenceSearchTextByCode = new(StringComparer.Ordinal);
    Dictionary<string, int> runsByCode = new(StringComparer.Ordinal);
    static readonly object MetricsCacheGate = new();
    static readonly Dictionary<string, RunMetricsOverview?> SharedRunMetricsCache = new(StringComparer.Ordinal);

    RunMetricsOverview? MetricsFor(string replayFile)
    {
        if (string.IsNullOrWhiteSpace(replayFile)) return null;
        if (runMetricsCache.TryGetValue(replayFile, out var cached)) return cached;
        lock (MetricsCacheGate)
        {
            if (SharedRunMetricsCache.TryGetValue(replayFile, out cached))
            {
                runMetricsCache[replayFile] = cached;
                return cached;
            }
        }
        return null;
    }

    void RequestSampleMetrics()
    {
        if (archives == null || sampleMetricsTask != null) return;
        var files = occurrenceIndex.Select(x => x.Run.ReplayFile)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        sampleMetricsTask = Task.Run(() =>
        {
            var loaded = new Dictionary<string, RunMetricsOverview?>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                if (!File.Exists(file)) continue;
                loaded[file] = RunMetricsStore.LoadOverview(file);
            }
            return loaded;
        });
    }

    /// <summary>Preloads the compact issue index while the main menu is visible; legacy backfill remains deferred.</summary>
    public static void Preload() => _ = RequestArchiveLoad();

    public override void _Ready()
    {
        CoachData.Request();
        profile = CoachData.Ready;
        historyTask = RequestArchiveLoad();
        base._Ready();
    }

    protected override void Tick(float dt)
    {
        bool changed = false;
        if (profile == null && CoachData.Ready is { } ready)
        {
            profile = ready;
            changed = true;
        }

        if (historyTask is { IsCompleted: true } history)
        {
            IssueArchiveSnapshot snapshot;
            try { snapshot = history.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                Log.Error($"[issues] archive index load failed: {ex.Message}");
                snapshot = new IssueArchiveSnapshot();
            }
            ApplyArchiveSnapshot(snapshot);
            lock (ArchiveLoadGate)
            {
                sharedArchiveCache = snapshot;
                sharedArchiveCacheAtUtc = DateTime.UtcNow;
                if (ReferenceEquals(sharedArchiveTask, history)) sharedArchiveTask = null;
            }
            historyTask = null;
            RequestBackfill();
            if (selectedTab == IssueTab.Samples) RequestSampleMetrics();
            changed = true;
        }

        if (backfillTask is { IsCompleted: true } completedBackfill)
        {
            bool backfillSucceeded = false;
            IssueArchiveSnapshot? snapshot = null;
            try
            {
                snapshot = completedBackfill.GetAwaiter().GetResult();
                ApplyArchiveSnapshot(snapshot);
                backfillSucceeded = true;
            }
            catch (Exception ex)
            {
                Log.Error($"[issues] legacy Replay backfill failed: {ex.Message}");
            }
            backfillTask = null;
            lock (ArchiveLoadGate)
            {
                if (ReferenceEquals(sharedBackfillTask, completedBackfill)) sharedBackfillTask = null;
                sharedBackfillCompleted = backfillSucceeded;
                if (backfillSucceeded && snapshot != null)
                {
                    sharedArchiveCache = snapshot;
                    sharedArchiveCacheAtUtc = DateTime.UtcNow;
                }
            }
            if (backfillSucceeded && selectedTab == IssueTab.Samples)
            {
                if (sampleMetricsTask != null) sampleMetricsRefreshPending = true;
                else RequestSampleMetrics();
            }
            changed = true;
        }

        if (sampleMetricsTask is { IsCompleted: true } metricsLoad)
        {
            try
            {
                var loaded = metricsLoad.GetAwaiter().GetResult();
                foreach (var item in loaded) runMetricsCache[item.Key] = item.Value;
                lock (MetricsCacheGate)
                {
                    foreach (var item in loaded) SharedRunMetricsCache[item.Key] = item.Value;
                    if (SharedRunMetricsCache.Count > 1200) SharedRunMetricsCache.Clear();
                }
            }
            catch (Exception ex) { Log.Error($"[issues] sample metrics preload failed: {ex.Message}"); }
            sampleMetricsTask = null;
            if (sampleMetricsRefreshPending)
            {
                sampleMetricsRefreshPending = false;
                RequestSampleMetrics();
            }
            changed = true;
        }

        if (replayTask is { IsCompleted: true } opening)
        {
            ReplayOpen? result = null;
            try { if (opening.IsCompletedSuccessfully) result = opening.Result; }
            catch { }
            replayTask = null;
            if (IsInstanceValid(pendingReplayButton))
            {
                pendingReplayButton!.Disabled = false;
                pendingReplayButton.Label = "OPEN REPLAY";
                pendingReplayButton.QueueRedraw();
            }
            pendingReplayButton = null;
            if (result != null)
                RewindScreen.OpenAt(Main.I, result.Run, result.Insights, result.Code, result.StartAt);
            else
                GD.PushWarning("This issue's Replay could not be loaded. The issue history entry is still preserved.");
        }

        if (changed) Rebuild();
    }

    protected override void Build()
    {
        float k = K;
        var root = Margins(VBox(14 * k), 48 * k, 28 * k, 48 * k, 30 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(14 * k);
        var title = Heading("ISSUES", "WHAT TO FIX · EVERY OCCURRENCE · LINKED TO ITS ORIGINAL REPLAY");
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        header.AddChild(Btn("COACH", VButton.Look.Secondary, Main.I.ShowProfile, 130, 48, 17));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 130, 48, 17));
        col.AddChild(header);

        if (archives == null)
        {
            var loading = new VPanel { Title = "BUILDING ISSUE HISTORY", K = k, SizeFlagsVertical = SizeFlags.ExpandFill };
            loading.AddChild(Lbl("INDEXING SAVED ISSUE MOMENTS…",
                UiTheme.Body, 18, UiTheme.Dim));
            loading.AddChild(Lbl("The issue archive is read in the background. Existing Replays remain untouched.",
                UiTheme.Body, 13, UiTheme.Faint));
            col.AddChild(loading);
            return;
        }

        var all = AllOccurrences();
        int activeCount = profile?.Problems.Count ?? 0;
        int historicalCount = all.Count;
        int runsWithIssues = runsWithIssuesCount;

        var summary = new VPanel
        {
            Title = "ISSUE HISTORY",
            Caption = $"{archives.Count} indexed runs · {historicalCount} issue moments · permanent archive"
                + (profile == null ? " · Coach classification loading" : ""),
            K = k,
            Pad = 12,
            CustomMinimumSize = new Vector2(0, 86 * k),
        };
        var metrics = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        metrics.AddThemeConstantOverride("h_separation", (int)(18 * k));
        metrics.AddThemeConstantOverride("v_separation", (int)(8 * k));
        metrics.AddChild(SummaryMetric("CURRENTLY FLAGGED",
            profile == null ? "—" : activeCount.ToString(CultureInfo.InvariantCulture),
            profile == null ? UiTheme.Dim : activeCount > 0 ? UiTheme.Warn : UiTheme.Good));
        metrics.AddChild(SummaryMetric("RECORDED MOMENTS", historicalCount.ToString(CultureInfo.InvariantCulture), UiTheme.Text));
        metrics.AddChild(SummaryMetric("RUNS WITH ISSUES", runsWithIssues.ToString(CultureInfo.InvariantCulture), UiTheme.Teal));
        summary.AddChild(metrics);
        col.AddChild(summary);

        var listPanel = new VPanel
        {
            Title = "ALL ISSUES",
            Caption = "Active findings and historical findings · newest Replay moment first",
            K = k,
            Pad = 14,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        col.AddChild(listPanel);
        var body = VBox(10 * k);
        listPanel.AddChild(body);
        if (profile == null)
            body.AddChild(Paragraph("CURRENT COACH CLASSIFICATION IS STILL LOADING · SAVED ISSUE HISTORY IS AVAILABLE BELOW",
                UiTheme.Body, 12, UiTheme.Dim));

        var toolbar = HBox(8 * k);
        toolbar.AddChild(TabButton("OVERVIEW", IssueTab.Overview));
        toolbar.AddChild(TabButton("SAMPLES", IssueTab.Samples));
        toolbar.AddChild(FilterButton("ALL", IssueFilter.All));
        toolbar.AddChild(FilterButton("ACTIVE", IssueFilter.Active));
        toolbar.AddChild(FilterButton("PAST", IssueFilter.Past));
        toolbar.AddChild(Spacer(1, 0));
        var refresh = Btn("REFRESH", VButton.Look.Ghost, RefreshHistory, 112, 38, 14);
        refresh.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        toolbar.AddChild(refresh);
        body.AddChild(toolbar);

        var searchRow = HBox(8 * k);
        var input = new LineEdit
        {
            PlaceholderText = L.T("Search issue, drill, mode or evidence…"),
            Text = searchText,
            CustomMinimumSize = new Vector2(0, 40 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClearButtonEnabled = true,
        };
        input.TextChanged += value =>
        {
            searchText = value;
            sampleRowsLimit = IssueSamplePageSize;
            FillIssues(body);
        };
        searchRow.AddChild(input);
        searchRow.AddChild(Btn("CLEAR / SEARCH", VButton.Look.Secondary, () =>
        {
            if (input.Text.Length > 0)
            {
                input.Text = "";
                searchText = "";
                sampleRowsLimit = IssueSamplePageSize;
                FillIssues(body);
            }
        }, 138, 38, 12));
        body.AddChild(searchRow);

        var scroller = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        var content = VBox(10 * k);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroller.AddChild(content);
        body.AddChild(scroller);
        FillIssues(content);
    }

    Control SummaryMetric(string label, string value, Color tint)
    {
        var box = VBox(3 * K);
        box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var caption = Paragraph(label, UiTheme.HudWide, 11, UiTheme.Dim);
        caption.CustomMinimumSize = new Vector2(120 * K, 0);
        box.AddChild(caption);
        box.AddChild(Lbl(value, UiTheme.Display, 25, tint));
        return box;
    }

    VButton TabButton(string label, IssueTab value)
    {
        var button = new VButton
        {
            Label = label,
            Kind = VButton.Look.Select,
            Selected = selectedTab == value,
            K = K,
            FontPx = 12,
            CustomMinimumSize = new Vector2(108 * K, 34 * K),
        };
        button.Pressed += () =>
        {
            selectedTab = value;
            sampleRowsLimit = IssueSamplePageSize;
            if (value == IssueTab.Samples) RequestSampleMetrics();
            Rebuild();
        };
        return button;
    }

    VButton FilterButton(string label, IssueFilter value)
    {
        var button = new VButton
        {
            Label = label,
            Kind = VButton.Look.Select,
            Selected = filter == value,
            K = K,
            FontPx = 12,
            CustomMinimumSize = new Vector2(102 * K, 34 * K),
        };
        button.Pressed += () =>
        {
            filter = value;
            sampleRowsLimit = IssueSamplePageSize;
            Rebuild();
        };
        return button;
    }

    static Task<IssueArchiveSnapshot> RequestArchiveLoad(bool force = false)
    {
        lock (ArchiveLoadGate)
        {
            if (force)
            {
                sharedArchiveCache = null;
                if (sharedArchiveTask?.IsCompleted == true) sharedArchiveTask = null;
            }
            if (sharedArchiveTask != null) return sharedArchiveTask;
            if (sharedArchiveCache != null
                && DateTime.UtcNow - sharedArchiveCacheAtUtc < TimeSpan.FromSeconds(8))
                return Task.FromResult(sharedArchiveCache);

            // Read and index the compact archive on a worker. Legacy Replay parsing is deferred
            // until the initial index and its grouped view are already displayed.
            sharedArchiveTask = Task.Run(LoadArchiveSnapshot);
            return sharedArchiveTask;
        }
    }

    void RequestBackfill()
    {
        lock (ArchiveLoadGate)
        {
            if (sharedBackfillCompleted || backfillTask != null) return;
            sharedBackfillTask ??= Task.Run(() =>
            {
                IssueHistoryStore.BackfillAll();
                return LoadArchiveSnapshot();
            });
            backfillTask = sharedBackfillTask;
        }
    }

    static IssueArchiveSnapshot LoadArchiveSnapshot()
    {
        var loadedArchives = IssueHistoryStore.LoadAll();
        var occurrences = loadedArchives
            .SelectMany(run => run.Moments.Select(moment => new Occurrence { Run = run, Moment = moment }))
            .OrderByDescending(x => x.Run.When)
            .ThenByDescending(x => x.Moment.T0)
            .ToList();
        var byCode = occurrences
            .GroupBy(x => x.Moment.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var searchTextByCode = byCode.ToDictionary(
            pair => pair.Key,
            pair => string.Join(" ", pair.Value.Select(x =>
                $"{x.Run.Mode} {x.Run.Weapon} {x.Run.Map} {x.Moment.Label}")),
            StringComparer.Ordinal);
        var runsByCode = byCode.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Select(x => x.Run.SessionId).Distinct(StringComparer.Ordinal).Count(),
            StringComparer.Ordinal);

        return new IssueArchiveSnapshot
        {
            Archives = loadedArchives,
            Occurrences = occurrences,
            ByCode = byCode,
            SearchTextByCode = searchTextByCode,
            RunsByCode = runsByCode,
            RunsWithIssuesCount = occurrences.Select(x => x.Run.SessionId)
                .Distinct(StringComparer.Ordinal).Count(),
        };
    }

    void ApplyArchiveSnapshot(IssueArchiveSnapshot snapshot)
    {
        archives = snapshot.Archives;
        occurrenceIndex = snapshot.Occurrences;
        occurrencesByCode = snapshot.ByCode;
        occurrenceSearchTextByCode = snapshot.SearchTextByCode;
        runsByCode = snapshot.RunsByCode;
        runsWithIssuesCount = snapshot.RunsWithIssuesCount;
    }

    void RefreshHistory()
    {
        if (historyTask != null) return;
        archives = null;
        occurrenceIndex.Clear();
        occurrencesByCode.Clear();
        occurrenceSearchTextByCode.Clear();
        runsByCode.Clear();
        runMetricsCache.Clear();
        sampleMetricsTask = null;
        sampleMetricsRefreshPending = false;
        historyTask = RequestArchiveLoad(force: true);
        Rebuild();
    }

    List<Occurrence> AllOccurrences() => occurrenceIndex;

    void FillIssues(VBoxContainer destination)
    {
        foreach (var child in destination.GetChildren())
        {
            destination.RemoveChild(child);
            child.QueueFree();
        }

        var current = profile?.Problems ?? new List<Diagnosis>();
        var currentById = current.GroupBy(x => x.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var occurrences = AllOccurrences();
        var codes = current.Select(x => x.Id)
            .Concat(occurrencesByCode.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        string query = searchText.Trim();
        var visible = new List<(string Code, Diagnosis? Diagnosis, List<Occurrence> Items)>();
        foreach (string code in codes)
        {
            currentById.TryGetValue(code, out var diagnosis);
            bool active = diagnosis != null;
            if (filter == IssueFilter.Active && !active) continue;
            if (filter == IssueFilter.Past && active) continue;
            var items = occurrencesByCode.TryGetValue(code, out var grouped)
                ? grouped : new List<Occurrence>();
            string title = diagnosis?.Title ?? RewindData.CodeName(code);
            var guidance = IssueGuidanceCatalog.Get(code);
            if (query.Length > 0)
            {
                string haystack = $"{code} {title} {diagnosis?.Evidence} {diagnosis?.Why} " +
                    string.Join(" ", diagnosis?.Fixes ?? Array.Empty<string>()) + " " +
                    $"{guidance?.Mechanism} {string.Join(" ", guidance?.Steps ?? Array.Empty<string>())} " +
                    (occurrenceSearchTextByCode.TryGetValue(code, out var occurrenceText) ? occurrenceText : "");
                if (!haystack.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            }
            visible.Add((code, diagnosis, items));
        }

        if (selectedTab == IssueTab.Samples)
        {
            FillSamples(destination, visible);
            return;
        }

        if (visible.Count == 0)
        {
            destination.AddChild(Lbl(occurrences.Count == 0 && current.Count == 0 ? "NO ISSUES RECORDED YET" : "NO ISSUES MATCH THIS FILTER",
                UiTheme.Display, 23, UiTheme.Faint));
            destination.AddChild(Lbl("Every saved run is indexed automatically. New findings are summarized here; full evidence remains available in SAMPLES.",
                UiTheme.Body, 14, UiTheme.Dim));
            return;
        }

        int index = 0;
        foreach (var item in visible.OrderByDescending(x => x.Items.Count).ThenBy(x => x.Code, StringComparer.Ordinal))
            destination.AddChild(IssueCard(item.Code, item.Diagnosis, item.Items, ++index));
    }

    void FillSamples(VBoxContainer destination,
        List<(string Code, Diagnosis? Diagnosis, List<Occurrence> Items)> visible)
    {
        var selected = visible.FirstOrDefault(x => x.Code == selectedIssueCode);
        if (selectedIssueCode != null && selected.Code == null) selectedIssueCode = null;

        var header = HBox(8 * K);
        var title = selectedIssueCode == null
            ? "ALL RECORDED ISSUE SAMPLES"
            : $"{RewindData.CodeName(selectedIssueCode)} · RECORDED SAMPLES";
        var heading = Lbl(title, UiTheme.HudWide, 13, UiTheme.Accent);
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("ALL ISSUES", VButton.Look.Ghost, () =>
        {
            selectedIssueCode = null;
            sampleRowsLimit = IssueSamplePageSize;
            Rebuild();
        }, 110, 32, 12));
        destination.AddChild(header);
        destination.AddChild(Paragraph("Each sample is a time-bounded occurrence from an original run. OPEN REPLAY seeks to its exact start time.",
            UiTheme.Body, 13, UiTheme.Dim));

        var sampleGroups = selectedIssueCode == null
            ? visible
            : visible.Where(x => x.Code == selectedIssueCode).ToList();
        int count = sampleGroups.Sum(x => x.Items.Count);
        int visibleLimit = Math.Min(sampleRowsLimit, count);
        destination.AddChild(Lbl($"SHOWING {visibleLimit:N0} OF {count:N0} RECORDED MOMENTS · {sampleGroups.Count:N0} ISSUE TYPES",
            UiTheme.HudWide, 11, UiTheme.Faint));
        if (count == 0)
        {
            destination.AddChild(Lbl("NO SAMPLES FOUND FOR THIS FILTER", UiTheme.Display, 20, UiTheme.Faint));
            return;
        }
        if (sampleMetricsTask != null)
            destination.AddChild(Lbl("LOADING REPLAY METADATA IN THE BACKGROUND…", UiTheme.Body, 11, UiTheme.Dim));

        int rendered = 0;
        foreach (var group in sampleGroups.OrderByDescending(x => x.Items.Count).ThenBy(x => x.Code, StringComparer.Ordinal))
        {
            if (rendered >= sampleRowsLimit) break;
            destination.AddChild(new SectionLabel
            {
                Text = $"{group.Diagnosis?.Title ?? RewindData.CodeName(group.Code)}",
                Note = $"{group.Items.Count:N0} MOMENTS",
                K = K,
            });
            foreach (var occurrence in group.Items)
            {
                if (rendered >= sampleRowsLimit) break;
                destination.AddChild(OccurrenceRow(occurrence));
                rendered++;
            }
        }

        if (rendered < count)
        {
            int remaining = count - rendered;
            int next = Math.Min(IssueSamplePageSize, remaining);
            destination.AddChild(Btn($"LOAD NEXT {next} SAMPLES · {remaining} REMAINING", VButton.Look.Secondary, () =>
            {
                sampleRowsLimit += IssueSamplePageSize;
                Rebuild();
            }, 280, 38, 12));
        }
    }

    Control IssueCard(string code, Diagnosis? diagnosis, List<Occurrence> occurrences, int index)
    {
        float k = K;
        bool active = diagnosis != null;
        var severity = diagnosis?.Severity ?? Severity.Tip;
        var strip = active ? CoachSkills.SeverityColor(severity) : UiTheme.Faint;
        string title = diagnosis?.Title ?? RewindData.CodeName(code);
        string count = L.P(occurrences.Count, $"{occurrences.Count} RECORDED MOMENT", $"{occurrences.Count} RECORDED MOMENTS");
        int runs = runsByCode.TryGetValue(code, out var cachedRuns) ? cachedRuns : 0;
        var guidance = IssueGuidanceCatalog.Get(code);
        int sampleCount = Math.Max(diagnosis?.Samples ?? 0, occurrences.Count);

        var panel = new VPanel
        {
            Title = title,
            Caption = $"{(active ? "ACTIVE" : "HISTORICAL")} · {sampleCount:N0} SAMPLE(S) · {runs:N0} RUN(S) · {code}",
            K = k,
            Pad = 16,
            Fill = new Color(0.065f, 0.095f, 0.13f, 0.92f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        panel.AddChild(new DrawBox
        {
            CustomMinimumSize = new Vector2(0, 2 * k),
            OnDraw = d => d.DrawRect(new Rect2(0, 0, d.Size.X, 2 * k), strip),
        });
        var content = VBox(11 * k);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.AddChild(content);
        // Keep a visual breathing-space after the panel title/divider and the severity marker.
        content.AddChild(Spacer(0, 6 * k));

        if (diagnosis != null)
        {
            var meta = Paragraph($"{CoachSkills.SeverityName(diagnosis.Severity)}  ·  {CoachSkills.Name(diagnosis.Skill)}  ·  {sampleCount:N0} SAMPLE(S)",
                UiTheme.HudWide, 13.5f, CoachSkills.SeverityColor(diagnosis.Severity));
            meta.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            content.AddChild(meta);
            if (!string.IsNullOrWhiteSpace(diagnosis.Evidence))
            {
                var evidence = Paragraph(diagnosis.Evidence, UiTheme.Body, 15.5f, UiTheme.Text);
                evidence.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                content.AddChild(evidence);
            }
        }
        else
        {
            content.AddChild(Paragraph("HISTORICAL · NOT FLAGGED BY THE CURRENT COACH PROFILE",
                UiTheme.HudWide, 12, UiTheme.Faint));
            if (occurrences.Count > 0)
                content.AddChild(Paragraph($"Last recorded: {occurrences[0].Run.When.ToLocalTime():yyyy-MM-dd HH:mm} · {occurrences[0].Moment.Label}",
                    UiTheme.Body, 14, UiTheme.Dim));
        }

        string? why = !string.IsNullOrWhiteSpace(diagnosis?.Why) ? diagnosis!.Why : guidance?.Mechanism;
        if (!string.IsNullOrWhiteSpace(why))
        {
            content.AddChild(new SectionLabel { Text = "TECHNICAL EXPLANATION", K = k });
            content.AddChild(Paragraph(why, UiTheme.Body, 15, UiTheme.Dim));
        }

        var fixes = diagnosis?.Fixes?.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        if (fixes == null || fixes.Length == 0) fixes = guidance?.Steps;
        if (fixes is { Length: > 0 })
        {
            content.AddChild(new SectionLabel { Text = "HOW TO IMPROVE", K = k });
            foreach (string fix in fixes)
                content.AddChild(Paragraph("• " + fix, UiTheme.Body, 15, UiTheme.Text));
        }

        var drills = (diagnosis?.Drills ?? Array.Empty<string>())
            .Where(CoachData.HasDrill).Distinct().Take(3).ToList();
        if (drills.Count > 0)
        {
            var drillRow = HBox(8 * k);
            var practise = Lbl("PRACTISE", UiTheme.HudWide, 12, UiTheme.Dim);
            practise.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            drillRow.AddChild(practise);
            drillRow.AddChild(Spacer(1, 0));
            var drillActions = new HFlowContainer();
            drillActions.AddThemeConstantOverride("h_separation", (int)(8 * k));
            drillActions.AddThemeConstantOverride("v_separation", (int)(6 * k));
            drillActions.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
            foreach (string drill in drills)
                drillActions.AddChild(Btn(L.Upper(CoachData.DrillName(drill)), VButton.Look.Secondary,
                    () => CoachData.StartDrill(drill, CoachData.FocusFrom(diagnosis!)), 148, 38, 13));
            drillRow.AddChild(drillActions);
            content.AddChild(drillRow);
        }

        var footer = HBox(8 * k);
        var footerMeta = Para($"{count} · {runs:N0} RUN(S)", UiTheme.Body, 13, UiTheme.Faint);
        footerMeta.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        footer.AddChild(footerMeta);
        footer.AddChild(Spacer(1, 0));
        footer.AddChild(Btn("VIEW SAMPLES", VButton.Look.Secondary, () =>
        {
            selectedIssueCode = code;
            selectedTab = IssueTab.Samples;
            sampleRowsLimit = IssueSamplePageSize;
            RequestSampleMetrics();
            Rebuild();
        }, 150, 38, 13));
        content.AddChild(footer);
        return panel;
    }

    Control OccurrenceRow(Occurrence occurrence)
    {
        float k = K;
        var runMetrics = MetricsFor(occurrence.Run.ReplayFile);
        bool hasRawAccel = runMetrics?.RawAccelProfile != null || runMetrics?.RawAccelSensFinderProfile != null;
        var row = HBox(12 * k);
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.CustomMinimumSize = new Vector2(0, (hasRawAccel ? 112 : 68) * k);
        row.AddChild(new DrawBox
        {
            CustomMinimumSize = new Vector2(3 * k, 40 * k),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            OnDraw = d => d.DrawRect(new Rect2(0, 0, d.Size.X, d.Size.Y), RewindData.CodeColor(occurrence.Moment.Code)),
        });
        var text = VBox(4 * k);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.CustomMinimumSize = new Vector2(0, 0);
        string when = occurrence.Run.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string mode = RewindData.ModeName(occurrence.Run.Mode);
        string sensLabel = occurrence.Run.Mode == "rawaccel_sensfinder" ? "BASE SENS" : "SENS";
        string sens = occurrence.Run.Sens > 0 ? $" · {sensLabel} {occurrence.Run.Sens:0.000}" : "";
        text.AddChild(Paragraph($"{when}  ·  {L.Upper(mode)}{sens}  ·  {occurrence.Run.Dpi} DPI",
            UiTheme.Body, 13, UiTheme.Text));
        text.AddChild(Paragraph($"{occurrence.Moment.T0:0.00}s – {occurrence.Moment.T1:0.00}s  ·  {occurrence.Moment.Label}",
            UiTheme.Body, 12.5f, UiTheme.Dim));

        if (runMetrics?.RawAccelSensFinderProfile is { } rawSnapshot)
        {
            string xMode = $"{rawSnapshot.ModeX} · {(rawSnapshot.GainX ? "GAIN" : "LEGACY")}";
            string yMode = $"{rawSnapshot.ModeY} · {(rawSnapshot.GainY ? "GAIN" : "LEGACY")}";
            var profileLine = Paragraph($"RAW ACCEL · {rawSnapshot.InputMode} · X {xMode} · Y {yMode}",
                UiTheme.Body, 11.5f, UiTheme.Warn);
            profileLine.TooltipText = "Exact Raw Accel profile snapshot captured when this Sens Finder run started. It does not prove which kernel-driver profile was active.";
            text.AddChild(profileLine);
            var responseLine = Paragraph(
                $"SYNC {rawSnapshot.SyncSpeedX:0.###}/{rawSnapshot.SyncSpeedY:0.###} · MOT {rawSnapshot.MotivityX:0.###}/{rawSnapshot.MotivityY:0.###} · γ {rawSnapshot.GammaX:0.###}/{rawSnapshot.GammaY:0.###} · DOMAIN {rawSnapshot.DomainX:0.###}/{rawSnapshot.DomainY:0.###} · RANGE {rawSnapshot.RangeX:0.###}/{rawSnapshot.RangeY:0.###}",
                UiTheme.Body, 11, UiTheme.Dim);
            responseLine.TooltipText = "Sync Speed is the reference speed of the Synchronous curve; Motivity sets its gain range; Gamma shapes the logarithmic transition; Domain scales speed before curve evaluation; Range scales the acceleration delta.";
            text.AddChild(responseLine);
        }
        else if (runMetrics?.RawAccelProfile is { } rawProfile)
        {
            string xMode = $"{rawProfile.Horizontal.Mode} · {(rawProfile.Horizontal.GainEnabled == true ? "GAIN" : "LEGACY")}";
            string yMode = $"{rawProfile.Vertical.Mode} · {(rawProfile.Vertical.GainEnabled == true ? "GAIN" : "LEGACY")}";
            var profileLine = Paragraph($"RAW ACCEL · {(rawProfile.CombinedInput == true ? "WHOLE" : "BY COMPONENT")} · X {xMode} · Y {yMode}",
                UiTheme.Body, 11.5f, UiTheme.Warn);
            profileLine.TooltipText = "Read-only settings.json profile captured at the start of this run. Driver assignment is not programmatically verified.";
            text.AddChild(profileLine);
            var responseLine = Paragraph(
                $"SYNC {rawProfile.Horizontal.SyncSpeed:0.###}/{rawProfile.Vertical.SyncSpeed:0.###} · MOT {rawProfile.Horizontal.Motivity:0.###}/{rawProfile.Vertical.Motivity:0.###} · γ {rawProfile.Horizontal.Gamma:0.###}/{rawProfile.Vertical.Gamma:0.###} · DOMAIN {rawProfile.DomainX:0.###}/{rawProfile.DomainY:0.###} · RANGE {rawProfile.RangeX:0.###}/{rawProfile.RangeY:0.###}",
                UiTheme.Body, 11, UiTheme.Dim);
            responseLine.TooltipText = "These are the X / Y profile parameters saved with this historical run. Sync Speed is the curve reference; Motivity and Gamma shape the response; Domain changes sampled input speed; Range scales the acceleration delta.";
            text.AddChild(responseLine);
        }
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(text);

        VButton? open = null;
        open = Btn("OPEN REPLAY", VButton.Look.Secondary,
            () => OpenOccurrence(occurrence, open), 136, 36, 12);
        open.Disabled = string.IsNullOrWhiteSpace(occurrence.Run.ReplayFile) || !File.Exists(occurrence.Run.ReplayFile);
        open.TooltipText = L.T(open.Disabled ? "The source Replay is unavailable" : "Open the exact moment in the original Replay");
        row.AddChild(open);
        return row;
    }

    void OpenOccurrence(Occurrence occurrence, VButton? button)
    {
        if (replayTask != null || string.IsNullOrWhiteSpace(occurrence.Run.ReplayFile)) return;
        if (button != null)
        {
            pendingReplayButton = button;
            button.Disabled = true;
            button.Label = "LOADING…";
            button.QueueRedraw();
        }
        string file = occurrence.Run.ReplayFile;
        string code = occurrence.Moment.Code;
        float start = occurrence.Moment.T0;
        replayTask = Task.Run(() =>
        {
            try
            {
                var run = RunTelemetry.Load(file);
                if (run == null || !RewindData.CanRewind(run)) return null;
                run.SourceFile = file;
                run.Replay ??= ReplayFile.For(run); // optional 3D world; the full .vtt timeline always remains usable.
                var insights = RunInsights.Build(run);
                return new ReplayOpen { Run = run, Insights = insights, Code = code, StartAt = start };
            }
            catch (Exception ex)
            {
                Log.Error($"[issues] Replay load failed: {ex.Message}");
                return null;
            }
        });
    }
}

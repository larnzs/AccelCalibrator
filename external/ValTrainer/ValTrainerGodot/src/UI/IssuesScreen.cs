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

    static IssueFilter filter;
    static string searchText = "";

    SkillProfile? profile;
    IReadOnlyList<IssueRunArchive>? archives;
    Task<IReadOnlyList<IssueRunArchive>>? historyTask;
    Task<ReplayOpen?>? replayTask;
    VButton? pendingReplayButton;
    readonly Dictionary<string, RunMetricsOverview?> runMetricsCache = new(StringComparer.Ordinal);

    RunMetricsOverview? MetricsFor(string replayFile)
    {
        if (string.IsNullOrWhiteSpace(replayFile) || !File.Exists(replayFile)) return null;
        if (runMetricsCache.TryGetValue(replayFile, out var cached)) return cached;
        var loaded = RunMetricsStore.LoadOverview(replayFile);
        runMetricsCache[replayFile] = loaded;
        return loaded;
    }

    public override void _Ready()
    {
        CoachData.Request();
        profile = CoachData.Ready;
        archives = IssueHistoryStore.LoadAll(); // show the existing index immediately; legacy backfill continues in the background.
        historyTask = Task.Run(() =>
        {
            IssueHistoryStore.BackfillAll();
            return IssueHistoryStore.LoadAll();
        });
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
            try { archives = history.IsCompletedSuccessfully ? history.Result : Array.Empty<IssueRunArchive>(); }
            catch { archives = Array.Empty<IssueRunArchive>(); }
            historyTask = null;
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

        if (profile == null || archives == null)
        {
            var loading = new VPanel { Title = "BUILDING ISSUE HISTORY", K = k, SizeFlagsVertical = SizeFlags.ExpandFill };
            loading.AddChild(Lbl(profile == null ? "ANALYSING YOUR COACH PROFILE…" : "INDEXING ALL SAVED REPLAYS AND ISSUE MOMENTS…",
                UiTheme.Body, 18, UiTheme.Dim));
            loading.AddChild(Lbl("Existing Replays are scanned once and receive a permanent issue index. No Replay files are deleted or rewritten.",
                UiTheme.Body, 13, UiTheme.Faint));
            col.AddChild(loading);
            return;
        }

        var all = AllOccurrences();
        int activeCount = profile.Problems.Count;
        int historicalCount = all.Count;
        int runsWithIssues = all.Select(x => x.Run.SessionId).Distinct(StringComparer.Ordinal).Count();

        var summary = new VPanel
        {
            Title = "ISSUE HISTORY",
            Caption = $"{archives.Count} indexed runs · {historicalCount} issue moments · permanent archive",
            K = k,
            Pad = 12,
            CustomMinimumSize = new Vector2(0, 86 * k),
        };
        var metrics = HBox(24 * k);
        metrics.AddChild(SummaryMetric("CURRENTLY FLAGGED", activeCount.ToString(CultureInfo.InvariantCulture), activeCount > 0 ? UiTheme.Warn : UiTheme.Good));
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

        var toolbar = HBox(8 * k);
        toolbar.AddChild(FilterButton("ALL", IssueFilter.All));
        toolbar.AddChild(FilterButton("ACTIVE", IssueFilter.Active));
        toolbar.AddChild(FilterButton("PAST", IssueFilter.Past));
        toolbar.AddChild(Spacer(8 * k, 0));
        var input = new LineEdit
        {
            PlaceholderText = L.T("Search issue, drill, mode or evidence…"),
            Text = searchText,
            CustomMinimumSize = new Vector2(300 * k, 34 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClearButtonEnabled = true,
        };
        input.TextChanged += value => { searchText = value; FillIssues(body); };
        toolbar.AddChild(input);
        toolbar.AddChild(Btn("REFRESH", VButton.Look.Ghost, RefreshHistory, 104, 34, 13));
        body.AddChild(toolbar);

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
        var box = VBox(2 * K);
        box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        box.AddChild(Lbl(label, UiTheme.HudWide, 10.5f, UiTheme.Dim));
        box.AddChild(Lbl(value, UiTheme.Display, 25, tint));
        return box;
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
        button.Pressed += () => { filter = value; Rebuild(); };
        return button;
    }

    void RefreshHistory()
    {
        if (historyTask != null) return;
        archives = null;
        historyTask = Task.Run(() =>
        {
            IssueHistoryStore.BackfillAll();
            return IssueHistoryStore.LoadAll();
        });
        Rebuild();
    }

    List<Occurrence> AllOccurrences() =>
        (archives ?? Array.Empty<IssueRunArchive>())
        .SelectMany(run => run.Moments.Select(moment => new Occurrence { Run = run, Moment = moment }))
        .OrderByDescending(x => x.Run.When)
        .ThenByDescending(x => x.Moment.T0)
        .ToList();

    void FillIssues(VBoxContainer destination)
    {
        foreach (var child in destination.GetChildren())
        {
            destination.RemoveChild(child);
            child.QueueFree();
        }

        var current = profile?.Problems ?? new List<Diagnosis>();
        var currentById = current.GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var occurrences = AllOccurrences();
        var codes = current.Select(x => x.Id)
            .Concat(occurrences.Select(x => x.Moment.Code))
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
            var items = occurrences.Where(x => x.Moment.Code == code).ToList();
            string title = diagnosis?.Title ?? RewindData.CodeName(code);
            if (query.Length > 0)
            {
                string haystack = $"{code} {title} {diagnosis?.Evidence} {diagnosis?.Why} " +
                    string.Join(" ", diagnosis?.Fixes ?? Array.Empty<string>()) + " " +
                    string.Join(" ", items.Select(x => $"{x.Run.Mode} {x.Run.Weapon} {x.Run.Map} {x.Moment.Label}"));
                if (!haystack.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            }
            visible.Add((code, diagnosis, items));
        }

        if (visible.Count == 0)
        {
            destination.AddChild(Lbl(occurrences.Count == 0 && current.Count == 0 ? "NO ISSUES RECORDED YET" : "NO ISSUES MATCH THIS FILTER",
                UiTheme.Display, 23, UiTheme.Faint));
            destination.AddChild(Lbl("Every saved run is indexed automatically. New issue moments will appear here with their exact Replay time.",
                UiTheme.Body, 14, UiTheme.Dim));
            return;
        }

        int index = 0;
        foreach (var item in visible.OrderByDescending(x => x.Items.Count).ThenBy(x => x.Code, StringComparer.Ordinal))
            destination.AddChild(IssueCard(item.Code, item.Diagnosis, item.Items, ++index));
    }

    Control IssueCard(string code, Diagnosis? diagnosis, List<Occurrence> occurrences, int index)
    {
        float k = K;
        bool active = diagnosis != null;
        var severity = diagnosis?.Severity ?? Severity.Tip;
        var strip = active ? CoachSkills.SeverityColor(severity) : UiTheme.Faint;
        string title = diagnosis?.Title ?? RewindData.CodeName(code);
        string count = L.P(occurrences.Count, $"{occurrences.Count} MOMENT", $"{occurrences.Count} MOMENTS");
        int runs = occurrences.Select(x => x.Run.SessionId).Distinct(StringComparer.Ordinal).Count();
        var panel = new VPanel
        {
            Title = title,
            Caption = $"{(active ? "ACTIVE" : "HISTORICAL")} · {count} · {runs} RUN(S) · {code}",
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
        var content = VBox(7 * k);
        panel.AddChild(content);

        if (diagnosis != null)
        {
            content.AddChild(Lbl($"{CoachSkills.SeverityName(diagnosis.Severity)}  ·  {CoachSkills.Name(diagnosis.Skill)}  ·  {diagnosis.Samples} SAMPLE(S)",
                UiTheme.HudWide, 12, CoachSkills.SeverityColor(diagnosis.Severity)));
            if (!string.IsNullOrWhiteSpace(diagnosis.Evidence))
                content.AddChild(Lbl(diagnosis.Evidence, UiTheme.Body, 15, UiTheme.Text));
            if (!string.IsNullOrWhiteSpace(diagnosis.Why))
            {
                content.AddChild(new SectionLabel { Text = "WHY IT HAPPENS", K = k });
                content.AddChild(Lbl(diagnosis.Why, UiTheme.Body, 14, UiTheme.Dim));
            }
            if (diagnosis.Fixes is { Length: > 0 })
            {
                content.AddChild(new SectionLabel { Text = "HOW TO FIX", K = k });
                foreach (string fix in diagnosis.Fixes)
                    content.AddChild(Lbl("• " + fix, UiTheme.Body, 14, UiTheme.Text));
            }
            var drills = (diagnosis.Drills ?? Array.Empty<string>()).Where(CoachData.HasDrill).Distinct().Take(3).ToList();
            if (drills.Count > 0)
            {
                var drillRow = HBox(8 * k);
                drillRow.AddChild(Lbl("PRACTISE", UiTheme.HudWide, 11, UiTheme.Dim));
                foreach (string drill in drills)
                    drillRow.AddChild(Btn(L.Upper(CoachData.DrillName(drill)), VButton.Look.Secondary,
                        () => CoachData.StartDrill(drill, CoachData.FocusFrom(diagnosis)), 142, 36, 12));
                content.AddChild(drillRow);
            }
        }
        else
        {
            content.AddChild(Lbl("This issue appeared in older runs but is not flagged by the current Coach profile.",
                UiTheme.Body, 14, UiTheme.Dim));
            if (occurrences.Count > 0)
                content.AddChild(Lbl($"Most recent evidence: {occurrences[0].Moment.Label}",
                    UiTheme.Body, 14, UiTheme.Text));
        }

        content.AddChild(new SectionLabel { Text = "RECORDED MOMENTS", Note = count, K = k });
        if (occurrences.Count == 0)
            content.AddChild(Lbl("No per-run moment has been indexed for this current finding yet.",
                UiTheme.Body, 13, UiTheme.Faint));
        else
        {
            foreach (var occurrence in occurrences)
                content.AddChild(OccurrenceRow(occurrence));
        }
        return panel;
    }

    Control OccurrenceRow(Occurrence occurrence)
    {
        float k = K;
        var runMetrics = MetricsFor(occurrence.Run.ReplayFile);
        bool hasRawAccel = runMetrics?.RawAccelProfile != null || runMetrics?.RawAccelSensFinderProfile != null;
        var row = HBox(12 * k);
        row.CustomMinimumSize = new Vector2(0, (hasRawAccel ? 92 : 52) * k);
        row.AddChild(new DrawBox
        {
            CustomMinimumSize = new Vector2(3 * k, 40 * k),
            OnDraw = d => d.DrawRect(new Rect2(0, 0, d.Size.X, d.Size.Y), RewindData.CodeColor(occurrence.Moment.Code)),
        });
        var text = VBox(2 * k);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        string when = occurrence.Run.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string mode = RewindData.ModeName(occurrence.Run.Mode);
        string sensLabel = occurrence.Run.Mode == "rawaccel_sensfinder" ? "BASE SENS" : "SENS";
        string sens = occurrence.Run.Sens > 0 ? $" · {sensLabel} {occurrence.Run.Sens:0.000}" : "";
        text.AddChild(Lbl($"{when}  ·  {L.Upper(mode)}{sens}  ·  {occurrence.Run.Dpi} DPI",
            UiTheme.Body, 12.5f, UiTheme.Text));
        text.AddChild(Lbl($"{occurrence.Moment.T0:0.00}s – {occurrence.Moment.T1:0.00}s  ·  {occurrence.Moment.Label}",
            UiTheme.Body, 12, UiTheme.Dim));

        if (runMetrics?.RawAccelSensFinderProfile is { } rawSnapshot)
        {
            string xMode = $"{rawSnapshot.ModeX} · {(rawSnapshot.GainX ? "GAIN" : "LEGACY")}";
            string yMode = $"{rawSnapshot.ModeY} · {(rawSnapshot.GainY ? "GAIN" : "LEGACY")}";
            var profileLine = Lbl($"RAW ACCEL · {rawSnapshot.InputMode} · X {xMode} · Y {yMode}",
                UiTheme.Body, 10.5f, UiTheme.Warn);
            profileLine.TooltipText = "Exact Raw Accel profile snapshot captured when this Sens Finder run started. It does not prove which kernel-driver profile was active.";
            text.AddChild(profileLine);
            var responseLine = Lbl(
                $"SYNC {rawSnapshot.SyncSpeedX:0.###}/{rawSnapshot.SyncSpeedY:0.###} · MOT {rawSnapshot.MotivityX:0.###}/{rawSnapshot.MotivityY:0.###} · γ {rawSnapshot.GammaX:0.###}/{rawSnapshot.GammaY:0.###} · DOMAIN {rawSnapshot.DomainX:0.###}/{rawSnapshot.DomainY:0.###} · RANGE {rawSnapshot.RangeX:0.###}/{rawSnapshot.RangeY:0.###}",
                UiTheme.Body, 10, UiTheme.Dim);
            responseLine.TooltipText = "Sync Speed is the reference speed of the Synchronous curve; Motivity sets its gain range; Gamma shapes the logarithmic transition; Domain scales speed before curve evaluation; Range scales the acceleration delta.";
            text.AddChild(responseLine);
        }
        else if (runMetrics?.RawAccelProfile is { } rawProfile)
        {
            string xMode = $"{rawProfile.Horizontal.Mode} · {(rawProfile.Horizontal.GainEnabled == true ? "GAIN" : "LEGACY")}";
            string yMode = $"{rawProfile.Vertical.Mode} · {(rawProfile.Vertical.GainEnabled == true ? "GAIN" : "LEGACY")}";
            var profileLine = Lbl($"RAW ACCEL · {(rawProfile.CombinedInput == true ? "WHOLE" : "BY COMPONENT")} · X {xMode} · Y {yMode}",
                UiTheme.Body, 10.5f, UiTheme.Warn);
            profileLine.TooltipText = "Read-only settings.json profile captured at the start of this run. Driver assignment is not programmatically verified.";
            text.AddChild(profileLine);
            var responseLine = Lbl(
                $"SYNC {rawProfile.Horizontal.SyncSpeed:0.###}/{rawProfile.Vertical.SyncSpeed:0.###} · MOT {rawProfile.Horizontal.Motivity:0.###}/{rawProfile.Vertical.Motivity:0.###} · γ {rawProfile.Horizontal.Gamma:0.###}/{rawProfile.Vertical.Gamma:0.###} · DOMAIN {rawProfile.DomainX:0.###}/{rawProfile.DomainY:0.###} · RANGE {rawProfile.RangeX:0.###}/{rawProfile.RangeY:0.###}",
                UiTheme.Body, 10, UiTheme.Dim);
            responseLine.TooltipText = "These are the X / Y profile parameters saved with this historical run. Sync Speed is the curve reference; Motivity and Gamma shape the response; Domain changes sampled input speed; Range scales the acceleration delta.";
            text.AddChild(responseLine);
        }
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

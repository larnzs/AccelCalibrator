using ValTrainer.Analysis;
using System.Globalization;
using System.IO;
using Godot;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Game.Replay;

namespace ValTrainer.UI;

/// <summary>
/// Permanent replay archive. Every non-demo session is represented by its saved .vtt timeline; 3D-capable sessions
/// additionally have a .vtr sidecar and open the same Rewind screen with the full re-rendered world.
/// </summary>
public partial class ReplaysScreen : ScreenBase
{
    enum Filter { All, ThreeD, Timeline }

    sealed class Entry
    {
        public string File = "";
        public RunTelemetry Run = null!;
        public bool Has3D;
        public long Bytes;
        public AimAccuracyReport? AimAccuracy;
    }

    static Filter selectedFilter;
    static string searchText = "";
    const int ReplayPageSize = 40;
    int visibleEntryLimit = ReplayPageSize;

    readonly List<Entry> entries = new();
    VBoxContainer? rows;
    Label? countLabel;
    LineEdit? search;

    // Replay archive discovery and summary reads are intentionally kept off the UI thread.
    static List<Entry>? sharedEntries;
    static DateTime sharedEntriesAtUtc;
    static Task<List<Entry>>? sharedEntriesTask;
    static bool sharedEntriesMetricsReady;
    static Task<Dictionary<string, AimAccuracyReport?>>? sharedMetricsTask;
    Task<List<Entry>>? entriesTask;
    Task<Dictionary<string, AimAccuracyReport?>>? metricsTask;
    bool entriesReady;
    bool metricsReady;
    string? entriesError;

    /// <summary>Starts the cheap Replay header scan while the main menu is visible.</summary>
    public static void Preload()
    {
        if (sharedEntries != null
            && DateTime.UtcNow - sharedEntriesAtUtc < TimeSpan.FromSeconds(10))
            return;
        sharedEntriesTask ??= Task.Run(LoadEntriesWorker);
    }

    protected override void Build()
    {
        float k = K;
        EnsureEntriesLoaded();

        var root = Margins(VBox(16 * k), 48 * k, 30 * k, 48 * k, 34 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(16 * k);
        var heading = Heading("REPLAYS", "EVERY SAVED RUN · FULL TIMELINE · 3D WORLD WHEN AVAILABLE");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        var back = Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 150, 52, 20);
        back.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(back);
        col.AddChild(header);

        if (!entriesReady || entriesError != null)
        {
            bool failed = entriesError != null;
            var loading = new VPanel
            {
                Title = failed ? "REPLAY ARCHIVE UNAVAILABLE" : "LOADING REPLAY ARCHIVE",
                K = k,
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            var messages = loading.Stack();
            messages.AddChild(Paragraph(entriesError ?? "READING SAVED REPLAY HEADERS…",
                UiTheme.Body, 15, UiTheme.Dim));
            messages.AddChild(Paragraph("Large replay timelines and 3D sidecars are not opened while building this list.",
                UiTheme.Body, 12, UiTheme.Faint));
            if (failed)
                messages.AddChild(Btn("TRY AGAIN", VButton.Look.Secondary, () =>
                {
                    EnsureEntriesLoaded(force: true);
                    Rebuild();
                }, 150, 38, 13));
            col.AddChild(loading);
            return;
        }

        var summary = new VPanel
        {
            Title = "REPLAY ARCHIVE",
            Caption = L.F($"{entries.Count} saved run(s) · {entries.Count(x => x.Has3D)} with 3D world · {entries.Count(x => !x.Has3D)} timeline-only"),
            K = k,
            Pad = 12,
            CustomMinimumSize = new Vector2(0, 82 * k),
        };
        var summaryBody = HBox(28 * k);
        summaryBody.AddChild(SummaryMetric("SAVED RUNS", entries.Count.ToString(CultureInfo.InvariantCulture), UiTheme.Text));
        summaryBody.AddChild(SummaryMetric("3D REPLAYS", entries.Count(x => x.Has3D).ToString(CultureInfo.InvariantCulture), UiTheme.Good));
        summaryBody.AddChild(SummaryMetric("TIMELINE ONLY", entries.Count(x => !x.Has3D).ToString(CultureInfo.InvariantCulture), UiTheme.Teal));
        summary.AddChild(summaryBody);
        col.AddChild(summary);

        var panel = new VPanel
        {
            Title = "ALL RECORDINGS",
            Caption = "NO AUTOMATIC REPLAY RETENTION LIMIT",
            K = k,
            Pad = 14,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        col.AddChild(panel);
        var body = VBox(10 * k);
        panel.AddChild(body);

        var toolbar = new HFlowContainer();
        toolbar.AddThemeConstantOverride("h_separation", (int)(8 * k));
        toolbar.AddThemeConstantOverride("v_separation", (int)(8 * k));
        toolbar.AddChild(FilterButton("ALL", Filter.All));
        toolbar.AddChild(FilterButton("3D WORLD", Filter.ThreeD));
        toolbar.AddChild(FilterButton("TIMELINE", Filter.Timeline));
        search = new LineEdit
        {
            PlaceholderText = L.T("Search mode, map, weapon or session ID…"),
            Text = searchText,
            CustomMinimumSize = new Vector2(Math.Max(210, 300 * k), Math.Max(26, 36 * k)),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClearButtonEnabled = true,
        };
        search.TextChanged += value =>
        {
            searchText = value;
            visibleEntryLimit = ReplayPageSize;
            FillRows();
        };
        toolbar.AddChild(search);
        toolbar.AddChild(Btn("REFRESH", VButton.Look.Ghost, () =>
        {
            EnsureEntriesLoaded(force: true);
            Rebuild();
        }, 104, 34, 13));
        body.AddChild(toolbar);

        countLabel = Paragraph("", UiTheme.Body, 12, UiTheme.Faint);
        body.AddChild(countLabel);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        rows = VBox(5 * k);
        rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(rows);
        body.AddChild(scroll);

        FillRows();
    }

    Control SummaryMetric(string label, string value, Color tint)
    {
        var box = VBox(2 * K);
        box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        box.AddChild(Lbl(label, UiTheme.HudWide, 10.5f, UiTheme.Dim));
        box.AddChild(Lbl(value, UiTheme.Display, 25, tint));
        return box;
    }

    VButton FilterButton(string label, Filter filter)
    {
        var button = new VButton
        {
            Label = label,
            Kind = VButton.Look.Select,
            Selected = selectedFilter == filter,
            K = K,
            FontPx = 12,
            CustomMinimumSize = new Vector2(112 * K, 34 * K),
        };
        button.Pressed += () =>
        {
            selectedFilter = filter;
            visibleEntryLimit = ReplayPageSize;
            Rebuild();
        };
        return button;
    }

    void EnsureEntriesLoaded(bool force = false)
    {
        if (entriesTask != null) return;
        if (!force && entriesReady) return;
        if (force)
        {
            sharedEntries = null;
            sharedEntriesMetricsReady = false;
            if (sharedEntriesTask?.IsCompleted == true) sharedEntriesTask = null;
            if (sharedMetricsTask?.IsCompleted == true) sharedMetricsTask = null;
        }

        if (!force && sharedEntries != null
            && DateTime.UtcNow - sharedEntriesAtUtc < TimeSpan.FromSeconds(10))
        {
            entries.Clear();
            entries.AddRange(sharedEntries);
            entriesError = null;
            entriesReady = true;
            metricsReady = sharedEntriesMetricsReady;
            if (!metricsReady) StartMetricsLoad();
            return;
        }

        entriesReady = false;
        entriesError = null;
        sharedEntriesTask ??= Task.Run(LoadEntriesWorker);
        entriesTask = sharedEntriesTask;
    }

    protected override void Tick(float dt)
    {
        bool changed = false;
        if (entriesTask is { IsCompleted: true } completed)
        {
            entriesTask = null;
            try
            {
                entries.Clear();
                entries.AddRange(completed.GetAwaiter().GetResult());
                sharedEntries = entries.ToList();
                sharedEntriesAtUtc = DateTime.UtcNow;
                entriesError = null;
                if (ReferenceEquals(sharedEntriesTask, completed)) sharedEntriesTask = null;
                entriesReady = true;
                metricsReady = false;
                StartMetricsLoad();
            }
            catch (Exception ex)
            {
                entries.Clear();
                entriesError = "The replay archive could not be read. Use REFRESH to try again.";
                entriesReady = true;
                if (ReferenceEquals(sharedEntriesTask, completed)) sharedEntriesTask = null;
                Log.Error($"[replay-archive] background load failed: {ex.Message}");
            }
            changed = true;
        }

        if (metricsTask is { IsCompleted: true } metricLoad)
        {
            try
            {
                var loaded = metricLoad.GetAwaiter().GetResult();
                bool missingEntries = false;
                foreach (var entry in entries)
                {
                    if (loaded.TryGetValue(entry.File, out var accuracy))
                        entry.AimAccuracy = accuracy;
                    else
                        missingEntries = true;
                }

                if (missingEntries)
                {
                    // A forced refresh may have added Replay files while a previous metadata scan was in flight.
                    if (ReferenceEquals(sharedMetricsTask, metricLoad)) sharedMetricsTask = null;
                    metricsTask = null;
                    metricsReady = false;
                    sharedEntriesMetricsReady = false;
                    StartMetricsLoad();
                }
                else
                {
                    metricsReady = true;
                    sharedEntries = entries.ToList();
                    sharedEntriesAtUtc = DateTime.UtcNow;
                    sharedEntriesMetricsReady = true;
                    if (ReferenceEquals(sharedMetricsTask, metricLoad)) sharedMetricsTask = null;
                    metricsTask = null;
                }
            }
            catch (Exception ex)
            {
                metricsReady = true;
                sharedEntriesMetricsReady = true;
                if (ReferenceEquals(sharedMetricsTask, metricLoad)) sharedMetricsTask = null;
                metricsTask = null;
                Log.Error($"[replay-archive] compact metrics preload failed: {ex.Message}");
            }
            changed = true;
        }

        if (changed) Rebuild();
    }

    void StartMetricsLoad()
    {
        if (metricsReady || metricsTask != null) return;
        if (entries.Count == 0)
        {
            metricsReady = true;
            sharedEntriesMetricsReady = true;
            return;
        }

        var files = entries.Select(x => x.File).ToArray();
        sharedMetricsTask ??= Task.Run(() =>
        {
            var result = new Dictionary<string, AimAccuracyReport?>(StringComparer.Ordinal);
            foreach (string file in files)
                result[file] = RunMetricsStore.LoadOverview(file)?.AimAccuracy;
            return result;
        });
        metricsTask = sharedMetricsTask;
    }

    static List<Entry> LoadEntriesWorker()
    {
        var loaded = new List<Entry>();
        foreach (string file in RunTelemetry.ReplayFiles())
        {
            var header = RunTelemetry.ReadHeader(file);
            if (header == null) continue;
            bool has3D = File.Exists(ReplayFile.SidecarOf(file))
                && ReplayFile.SupportFor(header.Mode) != ReplaySupport.None;
            long bytes = 0;
            try
            {
                bytes = new FileInfo(file).Length;
                string sidecar = ReplayFile.SidecarOf(file);
                if (File.Exists(sidecar)) bytes += new FileInfo(sidecar).Length;
            }
            catch { }
            loaded.Add(new Entry
            {
                File = file, Run = header, Has3D = has3D, Bytes = bytes,
            });
        }
        loaded.Sort((a, b) => b.Run.When.CompareTo(a.Run.When));
        return loaded;
    }

    static string ModeTitle(string mode) => mode switch
    {
        "sensfinder" => L.T("SENS FINDER"),
        "rawaccel_sensfinder" => L.T("RAW ACCEL SENS FINDER"),
        _ => L.Upper(RewindData.ModeName(mode)),
    };

    void FillRows()
    {
        if (rows == null || !IsInstanceValid(rows)) return;
        foreach (var child in rows.GetChildren())
        {
            rows.RemoveChild(child);
            child.QueueFree();
        }

        string q = searchText.Trim();
        var visible = entries.Where(e =>
        {
            if (selectedFilter == Filter.ThreeD && !e.Has3D) return false;
            if (selectedFilter == Filter.Timeline && e.Has3D) return false;
            if (q.Length == 0) return true;
            string haystack = $"{e.Run.Mode} {ModeTitle(e.Run.Mode)} {e.Run.Map} {e.Run.Weapon} {e.Run.SessionId}";
            return haystack.Contains(q, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        int pageCount = Math.Min(visibleEntryLimit, visible.Count);
        if (countLabel != null)
            countLabel.Text = L.F($"SHOWING {pageCount} OF {visible.Count} MATCHING REPLAYS · {entries.Count} SAVED TOTAL");
        if (visible.Count == 0)
        {
            rows.AddChild(Paragraph(entries.Count == 0 ? "NO SAVED REPLAYS YET" : "NO REPLAYS MATCH THIS FILTER",
                UiTheme.Display, 22, UiTheme.Faint));
            rows.AddChild(Paragraph("Complete a drill or a Sens Finder test. New live runs are added automatically.",
                UiTheme.Body, 14, UiTheme.Dim));
            return;
        }

        int index = 0;
        foreach (var entry in visible.Take(visibleEntryLimit))
        {
            var panel = new VPanel
            {
                K = K,
                Pad = 10,
                Fill = new Color(0.055f, 0.085f, 0.12f, index++ % 2 == 0 ? 0.9f : 0.72f),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            bool compact = GetViewportRect().Size.X < 1050;
            BoxContainer row = compact ? VBox(10 * K) : HBox(14 * K);
            row.CustomMinimumSize = new Vector2(0, 50 * K);
            panel.AddChild(row);

            var mode = Paragraph(ModeTitle(entry.Run.Mode), UiTheme.Display, 18, UiTheme.Text);
            mode.VerticalAlignment = VerticalAlignment.Center;
            mode.CustomMinimumSize = new Vector2(180 * K, 0);
            mode.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(mode);

            var details = VBox(3 * K);
            details.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            details.SizeFlagsStretchRatio = 1.7f;
            string when = entry.Run.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string dpi = entry.Run.Dpi > 0 ? $"{entry.Run.Dpi} DPI" : "DPI —";
            string sensLabel = entry.Run.Mode == "rawaccel_sensfinder" ? "BASE SENS" : "SENS";
            string sens = entry.Run.Sens > 0 ? $"{sensLabel} {entry.Run.Sens:0.000}" : $"{sensLabel} —";
            string duration = $"{entry.Run.Duration:0.0}s";
            details.AddChild(Lbl(when, UiTheme.Body, 13, UiTheme.Text));
            details.AddChild(Paragraph($"{sens} · {dpi} · {entry.Run.Weapon} · {entry.Run.Map} · {duration}",
                UiTheme.Body, 11.5f, UiTheme.Faint));
            if (entry.AimAccuracy?.OnTargetTimePercent is { } accuracy)
            {
                var accuracyLabel = Paragraph($"AIM ACCURACY {accuracy:0.0}% · {entry.AimAccuracy.TaskKind.ToUpperInvariant()}",
                    UiTheme.HudWide, 10.5f, accuracy >= 80 ? UiTheme.Good : accuracy >= 60 ? UiTheme.Warn : UiTheme.Text);
                accuracyLabel.TooltipText = L.T("Time-weighted share of valid same-target Replay intervals where the recorded aim-ray centre was inside the target's angular hitbox. It is not pixel overlap of the crosshair artwork.");
                details.AddChild(accuracyLabel);
            }
            else
            {
                var accuracyLabel = Paragraph(metricsReady ? "AIM ACCURACY —" : "AIM ACCURACY LOADING…",
                    UiTheme.HudWide, 10.5f, UiTheme.Faint);
                accuracyLabel.TooltipText = metricsReady
                    ? L.T("No time-weighted target-hitbox accuracy report is available for this Replay, usually because it predates this metric or has no valid target-focused intervals.")
                    : L.T("Compact metric sidecars are being enriched in the background. The Replay list is already available.");
                details.AddChild(accuracyLabel);
            }
            row.AddChild(details);

            var actions = HBox(12 * K);
            row.AddChild(actions);
            var availability = Lbl(entry.Has3D ? "3D REPLAY" : "TIMELINE",
                UiTheme.HudWide, 12, entry.Has3D ? UiTheme.Good : UiTheme.Teal);
            availability.CustomMinimumSize = new Vector2(112 * K, 0);
            availability.VerticalAlignment = VerticalAlignment.Center;
            availability.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            actions.AddChild(availability);

            var sizeMb = Lbl(entry.Bytes > 0 ? $"{entry.Bytes / (1024d * 1024d):0.0} MB" : "—",
                UiTheme.Body, 11, UiTheme.Dim);
            sizeMb.CustomMinimumSize = new Vector2(62 * K, 0);
            sizeMb.VerticalAlignment = VerticalAlignment.Center;
            actions.AddChild(sizeMb);

            var open = Btn("OPEN REPLAY", VButton.Look.Secondary, () => OpenEntry(entry), 142, 38, 13);
            open.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            open.CustomMinimumSize = new Vector2(Math.Max(104, 142 * K), Math.Max(26, 38 * K));
            actions.AddChild(open);
            rows.AddChild(panel);
        }

        if (pageCount < visible.Count)
        {
            int remaining = visible.Count - pageCount;
            int next = Math.Min(ReplayPageSize, remaining);
            rows.AddChild(Btn($"LOAD NEXT {next} REPLAYS · {remaining} REMAINING", VButton.Look.Secondary, () =>
            {
                visibleEntryLimit += ReplayPageSize;
                FillRows();
            }, 270, 40, 13));
        }
    }

    void OpenEntry(Entry entry)
    {
        var run = RunTelemetry.Load(entry.File);
        if (run == null || !RewindData.CanRewind(run))
        {
            GD.PushWarning("This replay file could not be loaded or does not contain enough timeline frames.");
            return;
        }
        RewindScreen.Open(Main.I, run);
    }
}

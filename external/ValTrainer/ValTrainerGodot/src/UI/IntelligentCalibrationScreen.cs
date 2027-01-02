using Godot;
using System.Text;
using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Modes;

namespace ValTrainer.UI;

public partial class SensFinderHubScreen
{
    // These capabilities live only on this screen and the next completed round.
    string? writerPath, automaticFor;
    CalibrationStudy? study, readOnlyStudy;
    MotorReport? pending;
    CalibrationStep? pendingStep;
    string notice = "";
    bool busy;
    int comfort = 4, fatigue = 2;
    bool horizontal = true, vertical = true;
    readonly Dictionary<string,bool> controls = new();
    int rangeWidth = 35, presetIndex;
    readonly double[] customWeights = { 34, 33, 33 };
    readonly HashSet<string> openSections = new();

    VBoxContainer Details(VBoxContainer body, string label)
    {
        var box = VBox(8 * K);
        box.Visible = openSections.Contains(label);
        var toggle = Btn(label, VButton.Look.Secondary, () => {}, 0, 40, 15);
        void Caption() => toggle.Label = (box.Visible ? "−   " : "+   ") + label;
        toggle.Pressed += () =>
        {
            box.Visible = !box.Visible;
            if (box.Visible) openSections.Add(label); else openSections.Remove(label);
            Caption();
        };
        Caption();
        body.AddChild(toggle);
        body.AddChild(box);
        return box;
    }

    internal RawAccelTrial? ConfigurationFixture { get; init; }

    internal static SensFinderHubScreen RatingFixture() => new()
    {
        RawAccel = true,
        ActiveStudy = Study.Intelligent,
        pending = CalibrationChecks.Fixture(),
        study = new CalibrationStudy(),
        pendingStep = new CalibrationStep("Baseline", Array.Empty<double>(), 17)
    };

    internal static SensFinderHubScreen ResultsFixture()
    {
        var active = new CalibrationStudy { Progressive = true, Budget = 2, Fields = new[] { SearchField.Range("Whole · syncSpeed", 4, 35) } };
        foreach (double loss in new[] { .31, .22, .25 })
            active.Record(active.Next()!, CalibrationChecks.Fixture() with { Loss = new[] { loss, loss, loss } }, 5, 2);
        return new() { RawAccel = true, ActiveStudy = Study.Intelligent, study = active, resultsFixture = true };
    }
    bool resultsFixture;

    internal static SensFinderHubScreen DashboardFixture()
    {
        var m = new CalibrationStudy { Fields = new[] { SearchField.Range("Whole · syncSpeed", 4, 10) } };
        var a = RawAccelSyncAxis.Create(false, 1.5, 1, 4, .5);
        var sample = CalibrationChecks.Fixture() with { Curve = new RawAccelSyncProfile { X = a, Y = a, Combined = true } };
        m.Record(m.Next()!, sample, 5, 1);
        m.Record(m.Next()!, sample with { Loss = new[] { .02, .04, .05 } }, 5, 1);
        return new() { RawAccel = true, ActiveStudy = Study.Intelligent, readOnlyStudy = m };
    }

    void RunAction(Action action)
    {
        if (busy) return;
        notice = "";
        try { action(); }
        catch (Exception ex) { notice = ex.Message; Rebuild(); }
    }

    void Ask(string message, Action action)
    {
        var dialog = new ConfirmationDialog
        {
            Title = Jump ? "Jump Sens Finder" : "Synchronous Finder",
            OkButtonText = "Confirm"
        };
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var summary = Paragraph(message, UiTheme.Body, 16, UiTheme.Text);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(summary);
        dialog.AddChild(scroll);
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () => { dialog.QueueFree(); RunAction(action); };
        dialog.PopupCenteredClamped(new Vector2I(620, 460), .9f);
    }

    void ChooseWriter()
    {
        var picker = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "writer.exe ; Raw Accel writer" }
        };
        AddChild(picker);
        picker.FileSelected += path => { writerPath = path; automaticFor = null; Rebuild(); };
        picker.Canceled += picker.QueueFree;
        picker.PopupCenteredRatio(.7f);
    }

    void BuildIntelligent(VBoxContainer body, RawAccelSettingsService.State state)
    {
        void Text(string s, Color? c = null) => body.AddChild(Paragraph(s, UiTheme.Body, 15, c ?? UiTheme.Text));
        void ButtonRow(string label, Action action) => body.AddChild(Btn(label, VButton.Look.Secondary, () => RunAction(action), 0, 44, 15));
        var stamp = typeof(SensFinderHubScreen).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+').Last() ?? "source";
        Text($"FIVE RANGES     /     {(Jump ? "JUMP" : "SYNCHRONOUS")}    ·    {stamp[..Math.Min(8, stamp.Length)]}", UiTheme.Teal);
        if (resultsFixture) { BuildNext(body, study!); Review(body, study!); return; }
        if (ConfigurationFixture != null) { Configure(body, ConfigurationFixture); return; }
        if (readOnlyStudy != null)
        {
            Text("Archived report · " + readOnlyStudy.Profile + " · game values shown in current game units");
            ButtonRow("BACK TO ACTIVE STUDY", () => { readOnlyStudy = null; Rebuild(); });
            Review(body, readOnlyStudy); return;
        }
        if (notice.Length > 0) Text(notice, UiTheme.Warn);
        if (busy) { Text("Waiting for Raw Accel writer…"); return; }
        var app = Main.I;
        var s = app.Settings;
        if (pending != null && study != null && pendingStep != null)
        {
            Text($"Round {study.Blocks.Count + 1} complete. {pending.Samples.Count(x => x.Task != "Tracking" && x.Hit)} hits out of {pending.Samples.Count(x => x.Task != "Tracking")} shots.", UiTheme.Teal);
            if (study.Search().FirstOrDefault() is { } start)
            {
                var score = pending.Loss.Zip(study.Weights).Sum(p => p.First * p.Second);
                Text(Comparison(score, start.Score(study.Weights)));
            }
            Text("How did it feel? Save to include this round.");
            SpinBox Rating(string label, int value, Action<int> change)
            {
                Text(label);
                var spin = new SpinBox { MinValue = 1, MaxValue = 7, Value = value };
                spin.ValueChanged += v => change((int)v);
                body.AddChild(spin);
                return spin;
            }
            Rating("Comfort · 1 uncomfortable — 7 effortless", comfort, v => comfort = v);
            Rating("Fatigue · 1 fresh — 7 exhausted", fatigue, v => fatigue = v);
            ButtonRow(automaticFor == study.Id ? "SAVE RATING + AUTOMATIC NEXT ROUND" : "SAVE RATING + REVIEW", () =>
            {
                var old = CalibrationStudy.Load(Jump);
                if (old == null || !JsonSerializer.SerializeToUtf8Bytes(old).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(study))) throw new IOException("Study changed. Reopen V4.");
                old.Record(pendingStep, pending, comfort, fatigue);
                old.Save(); study = old; pending = null; pendingStep = null;
                if (old.NeedsRest) automaticFor = null;
                if (automaticFor == old.Id && !old.NeedsRest && old.Next() is { } step)
                    RequestTrial(old, step, false);
                else Rebuild();
            });
            ButtonRow("DISCARD ROUND", () => { pending = null; pendingStep = null; automaticFor = null; Rebuild(); });
            if (automaticFor != null) ButtonRow("STOP AUTOMATIC MODE", () => { automaticFor = null; Rebuild(); });
            ShowReport(Details(body, "ROUND DETAILS"), pending);
            return;
        }
        try
        {
            study ??= CalibrationStudy.Load(Jump);
            if (study == null && Directory.EnumerateFiles(CalibrationStudy.Folder(Jump), "*.json").Any())
            {
                var files = Directory.EnumerateFiles(CalibrationStudy.Folder(Jump), "*.json")
                    .Where(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p), "N", out _))
                    .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
                var history = new OptionButton();
                foreach (var path in files) history.AddItem("Archived · " + File.GetLastWriteTime(path).ToString("g"));
                if (files.Length > 0)
                {
                    var archive = Details(body, "PAST TESTS");
                    archive.AddChild(history);
                    archive.AddChild(Btn("REVIEW ARCHIVED REPORT", VButton.Look.Secondary, () => RunAction(() =>
                    {
                        var archived = JsonSerializer.Deserialize<CalibrationStudy>(File.ReadAllBytes(files[history.Selected]));
                        if (archived != null)
                            Main.I.ShowScreen(new SensFinderHubScreen { RawAccel = true, ActiveStudy = archived.Jump?Study.Jump:Study.Intelligent, readOnlyStudy = archived });
                    }), 0, 42, 15));
                }
            }
            var selected = state.ResolveSelectedProfile(s.RawAccelSelectedProfile).Profile;
            Text($"Game · {(s.SourceControls ? "CS2 / SOURCE" : "VALORANT")}   X {Units(app.Sens):0.####}   Y {Units(app.Sens * app.VerticalRatio):0.####}   ·   {s.Dpi} DPI   ·   {selected?.Name ?? "No active profile"}");
            var settings = HBox(8 * K);
            body.AddChild(settings);
            void SettingsButton(string label, SettingsScreen.Page page)
            {
                var button = Btn(label, VButton.Look.Secondary, () => { SettingsScreen.StartPage = page; app.ShowSettings(); }, 0, 38, 14);
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                settings.AddChild(button);
            }
            SettingsButton("AIM AND FOV", SettingsScreen.Page.Aim);
            SettingsButton("RAW ACCEL PROFILE", SettingsScreen.Page.RawAccel);
            if (selected == null || state.Discovery.SettingsPath == null)
            {
                Text($"Choose the live Raw Accel settings.json and a {(Jump?"Jump":"Synchronous")} profile. No edits are made during setup.", UiTheme.Warn);
                if (study != null) Review(body, study);
                return;
            }
            var file = new RawAccelTrial(state.Discovery.SettingsPath, selected.Name);
            writerPath ??= file.NearbyWriter();
            if (writerPath == null)
                ButtonRow("CHOOSE WRITER.EXE FOR DRIVER CHANGES", ChooseWriter);
            else
            {
                var info = Details(body, "PROFILE AND WRITER FILES");
                info.AddChild(Paragraph($"{file.FilePath}\n{writerPath}", UiTheme.Body, 14, UiTheme.Dim));
                info.AddChild(Btn("CHANGE WRITER.EXE", VButton.Look.Secondary, ChooseWriter, 0, 40, 14));
            }
            if (file.Pending)
            {
                Text("Trial settings stay active after exit. Restore to undo them.", UiTheme.Warn);
                ButtonRow("RESTORE ORIGINAL SETTINGS", () => Restore(file));
            }
            if (study != null)
            {
                var model = study;
                if (model.Context != CalibrationStudy.SetupKey(file.FilePath) || file.CurrentHash != model.Current || model.Adopted)
                {
                    Text(model.Adopted ? "Recommendation applied. Archive to start again." : "Study paused. File or controls differ. Restore the matching setup or archive.", UiTheme.Warn);
                    if (model.Progressive && !model.Adopted) Summary(body, model);
                }
                else BuildNext(body, model);
                Review(body, model);
                ButtonRow("ARCHIVE AND START OVER", () => Ask("Save these results in Past Tests? Driver changes stay active until restored.", () =>
                {
                    CalibrationStudy.Archive(Jump); study = null; automaticFor = null; controls.Clear();
                    notice = "Saved in Past Tests."; Rebuild();
                }));
                return;
            }
            if (file.Pending) return;
            var pre = RawAccelSynchronousSettingsFinder.BuildPreflight(s.Dpi, app.Sens, state, selected.Name, s.MouseSensorDpiConfirmed, Jump);
            if (!pre.CanRun) { foreach (string reason in pre.BlockingReasons) Text(reason, UiTheme.Warn); return; }
            Configure(body, file);
            var infoBox = Details(body, "PROFILE DETAILS");
            infoBox.AddChild(Paragraph($"{(selected.CombinedInput == false ? "By Component" : "Whole")} · {pre.Dpi.Unit}", UiTheme.Body, 15, UiTheme.Text));
            foreach (var warning in pre.Warnings) infoBox.AddChild(Paragraph(warning, UiTheme.Body, 14, UiTheme.Warn));
            if (Jump)
            {
                var research = Details(body, "JUMP RESEARCH");
                research.AddChild(Btn("START CONTROLLED TEST", VButton.Look.Secondary, () => app.StartMode(() => new RawAccelSynchronousSettingsFinderMode(jump:true)), 0, 44, 15));
                research.AddChild(Btn("JUMP RESEARCH HISTORY", VButton.Look.Secondary, () => app.ShowScreen(new RawAccelSyncSettingsHistoryScreen { Jump = true }), 0, 44, 15));
                research.AddChild(RawAccelEditor.Create(this, Rebuild));
            }
        }
        catch (Exception ex)
        {
            Text(ex.Message, UiTheme.Warn);
            if (ex is JsonException) ButtonRow("ARCHIVE UNREADABLE STUDY", () => Ask("Move the active file to history and allow a fresh start?", () => { CalibrationStudy.Archive(Jump); study = null; Rebuild(); }));
            if (study != null) Review(body, study);
        }
    }

    static float Units(double value) => PlayerView.DisplaySens((float)value, Main.I.Settings.SourceControls);
    static string Describe(SearchField f, double v) => $"{f.Name} {(f.Game ? Units(v) : v):0.#####}";
    static string Changes(CalibrationStudy model, double[] values) => string.Join("\n", model.Fields.Select((f, i) =>
        Describe(f, f.Start) + " → " + (f.Game ? Units(values[i]) : values[i]).ToString("0.#####", Inv)));

    void Configure(VBoxContainer body, RawAccelTrial file)
    {
        var app = Main.I;
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Text));
        Text("Start with Quick. Each round moves from small, distant targets to fast, close targets.");
        var axes = HBox(12 * K);
        body.AddChild(axes);
        var x = new CheckButton { Name = "Horizontal", Text = "X   Left / right", ButtonPressed = horizontal, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var y = new CheckButton { Name = "Vertical", Text = "Y   Up / down", ButtonPressed = vertical, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        axes.AddChild(x); axes.AddChild(y);
        Text("Select both for diagonal shots and curved tracking. You can extend either test later.");
        var actions = HBox(10 * K);
        body.AddChild(actions);
        Text("Quick takes 3 rounds. Advanced takes 5, with more targets and no six-control limit.");
        var options = Details(body, "ADJUST CONTROLS");
        options.AddChild(Paragraph("Tick what the game can change between rounds. Unchecked values stay fixed. Whole uses one curve for both axes.", UiTheme.Body, 15, UiTheme.Text));
        var columns = HBox(16 * K);
        options.AddChild(columns);
        VBoxContainer Group(string label, Container parent)
        {
            var group = VBox(6 * K);
            group.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var style = new StyleBoxFlat { BgColor = new Color("102330"), ContentMarginLeft = 10*K, ContentMarginRight = 10*K, ContentMarginTop = 10*K, ContentMarginBottom = 10*K };
            panel.AddThemeStyleboxOverride("panel", style);
            parent.AddChild(panel);
            panel.AddChild(group);
            group.AddChild(Paragraph(label, UiTheme.Display, 17, UiTheme.Teal));
            return group;
        }
        var left = Group("X   /   HORIZONTAL", columns);
        var right = Group("Y   /   VERTICAL", columns);
        var shared = Group("SHARED SETTINGS", options);
        var tuning = Details(body, "PRIORITIES AND SEARCH RANGE");
        tuning.AddChild(Paragraph("Choose the skills you care about and how far the search may move from your starting values.", UiTheme.Body, 15, UiTheme.Text));
        var preset = new OptionButton();
        foreach (var name in new[] { "Balanced", "CS2", "VALORANT", "Tracking", "Sniper", "Custom" }) preset.AddItem(name);
        tuning.AddChild(preset);
        var row = HBox(8 * K);
        tuning.AddChild(row);
        var weights = new List<SpinBox>();
        foreach (var label in new[] { "Flick", "Micro", "Tracking" })
        {
            int slot = weights.Count;
            var spin = new SpinBox { MinValue = 1, MaxValue = 100, Prefix = label, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            spin.ValueChanged += v => { if (presetIndex == 5) customWeights[slot] = v; };
            weights.Add(spin); row.AddChild(spin);
        }
        void Preset(int index)
        {
            int[][] table = { new[] { 34, 33, 33 }, new[] { 40, 40, 20 }, new[] { 40, 45, 15 }, new[] { 15, 20, 65 }, new[] { 45, 45, 10 } };
            presetIndex = index;
            for (int i = 0; i < 3; i++)
            {
                weights[i].Editable = index == 5;
                weights[i].Value = index < 5 ? table[index][i] : customWeights[i];
            }
        }
        preset.ItemSelected += i => Preset((int)i);
        preset.Select(presetIndex); Preset(presetIndex);
        var width = new SpinBox { Prefix = "Range ±", Suffix = "%", MinValue = 2, MaxValue = 50, Value = rangeWidth };
        width.ValueChanged += v => rangeWidth = (int)v;
        tuning.AddChild(width);
        tuning.AddChild(Paragraph("Smooth uses percentage points. Check the exact limits before starting.", UiTheme.Body, 14, UiTheme.Dim));
        var choices = new Dictionary<CheckBox, (string Name, double Start, int Axis)>();
        void Choice(string name, double v, bool enabled)
        {
            int axis = name.StartsWith("X ·") || name is SearchField.GameX or "Domain x" or "Range x" or "L/R left sensitivity" ? 1 :
                name.StartsWith("Y ·") || name is SearchField.GameY or "Domain y" or "Range y" or "Y/X vertical sensitivity" or "U/D up sensitivity" ? 2 : 0;
            string label = name.Replace("syncSpeed", "Sync speed").Replace("motivity","Motivity").Replace("Y/X vertical sensitivity", "Y/X ratio");
            var button = new CheckBox { Text = $"{label}   ·   {(name is SearchField.GameX or SearchField.GameY ? Units(v) : v):0.#####}",
                ButtonPressed = controls.GetValueOrDefault(name, enabled), ClipText = true, TooltipText = name };
            button.Toggled += value => controls[name] = value;
            (axis == 1 ? left : axis == 2 ? right : shared).AddChild(button);
            choices[button] = (name, v, axis);
        }
        Choice(SearchField.GameX, app.Sens, false);
        Choice(SearchField.GameY, app.Sens * app.VerticalRatio, false);
        foreach (var f in file.Fields.Where(f => f.Label is not ("Rotation" or "Angle snapping") && (f.Key != "Input Speed Cap" || f.Value > 0)))
            Choice(f.Label, f.Value, Jump ? f.JumpPoint || f.Key=="smooth" : f.Key is "syncSpeed" or "motivity");
        void RefreshAxes()
        {
            horizontal = x.ButtonPressed; vertical = y.ButtonPressed;
            foreach (var (button, option) in choices)
            {
                button.Disabled = option.Axis == 1 && !horizontal || option.Axis == 2 && !vertical;
                controls.TryAdd(option.Name, button.ButtonPressed);
                button.SetPressedNoSignal(!button.Disabled && controls[option.Name]);
            }
        }
        x.Toggled += _ => RefreshAxes(); y.Toggled += _ => RefreshAxes(); RefreshAxes();
        void Create(bool advanced)
        {
            if (!horizontal && !vertical) throw new InvalidOperationException("Choose X, Y or both.");
            var fields = choices.Where(c => !c.Key.Disabled && c.Key.ButtonPressed).Select(c => SearchField.Range(c.Value.Name, c.Value.Start, (int)width.Value)).ToArray();
            if (!advanced && fields.Length > 6) throw new InvalidOperationException("Use Advanced for more than six controls.");
            if (fields.All(f => f.Switch)) throw new InvalidOperationException("Open Adjust Controls and choose a numeric value to tune.");
            bool overlapping = fields.Any(f => f.Game) && fields.Any(f => f.Name.StartsWith("Sensitivity multiplier") || f.Name == JumpCalibration.Minimum || f.Name.StartsWith("Y/X"));
            if (overlapping && !advanced)
                throw new InvalidOperationException("Quick uses either game sensitivity or driver sensitivity. For both, choose Advanced.");
            if (!app.SavesData) throw new IOException("Turn on run history to save results.");
            var model = new CalibrationStudy
            {
                Progressive = true, Horizontal = horizontal, Vertical = vertical, Jump=Jump, Profile = file.ProfileName,
                Original = file.OriginalHash,
                Current = file.CurrentHash,
                Advanced = advanced,
                Budget = advanced ? 4 : 2,
                Fields = fields,
                Context = CalibrationStudy.SetupKey(file.FilePath),
                Weights = weights.Select(w => w.Value / weights.Sum(t => t.Value)).ToArray()
            };
            Ask("Start with your current settings? Changes only happen between rounds.\n" +
                (overlapping ? "Game and driver sensitivity multiply together. This run compares their combined effect.\n" : "") + Bounds(model), () =>
            {
                if (CalibrationStudy.Load(Jump) != null || !file.Unchanged()) throw new IOException("Reload the live profile.");
                study = model; model.Save(); RequestTrial(model, model.Next()!, false);
            });
        }
        foreach (bool advanced in new[] { false, true })
        {
            var button = Btn(advanced ? "SET UP ADVANCED" : "SET UP QUICK", advanced ? VButton.Look.Secondary : VButton.Look.Primary, () => RunAction(() => Create(advanced)), 0, 50, 16);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            actions.AddChild(button);
        }
        if (Jump)
        {
            var guide = Details(body, "HOW JUMP WORKS");
            guide.AddChild(Paragraph("Min sets the base. Input sets the trigger speed. Output multiplies the base. Smooth softens the change when Smooth × Input reaches 1.", UiTheme.Body, 15, UiTheme.Text));
            var curve = RawAccelSyncProfile.ParseCatalog(Encoding.UTF8.GetString(file.Snapshot()).TrimStart((char)0xfeff)).Single(p=>p.Name==file.ProfileName);
            foreach (var line in JumpCalibration.Explain(curve)) guide.AddChild(Paragraph(line, UiTheme.Body, 15, UiTheme.Text));
            double max = 3*Math.Max(curve.X.Enabled?curve.X.ReferenceSpeed/curve.DomainX:0,curve.Y.Enabled?curve.Y.ReferenceSpeed/curve.DomainY:0);
            guide.AddChild(Paragraph($"Static multiplier · right / down · speed 0–{max:0.##} driver units", UiTheme.Body, 14, UiTheme.Dim));
            guide.AddChild(new CalibrationPlot(new[]{0,90}.Select(angle=>Enumerable.Range(1,151).Select(j=>curve.StaticDirectionalResponse(max*j/151,angle)).ToArray()).ToArray()));
        }
    }

    static string Bounds(CalibrationStudy m) => string.Join("\n", m.Fields.Select(f =>
        Describe(f, f.Low) + " – " + (f.Game ? Units(f.High) : f.High).ToString("0.#####", Inv)));

    static string Comparison(double score, double baseline)
    {
        if (Math.Abs(score - baseline) <= .005) return "About the same as your starting settings.";
        if (baseline <= 0) return "Your starting settings scored better.";
        return $"{Math.Abs(score / baseline - 1):P1} {(score < baseline ? "less" : "more")} weighted loss than your start.";
    }

    void Summary(VBoxContainer body, CalibrationStudy m)
    {
        var ranked = m.Standings();
        var pick = m.Pick();
        if (pick == null) return;
        var start = ranked.First(t => t.Trial.Step.Stage == "Baseline");
        string message = ranked.Length == 1 ? "Starting settings recorded." :
            pick.Trial.Step.Stage == "Baseline" ? "Keep your start. No clear gain across the three tasks at similar comfort." :
            $"Best so far · round {m.Blocks.IndexOf(pick.Trial) + 1}   {Comparison(pick.Score, start.Score)}";
        body.AddChild(Paragraph(message, UiTheme.Display, 18, UiTheme.Teal));
        body.AddChild(Paragraph(string.Join("   ·   ", m.Fields.Select((f,i) => Describe(f, pick.Trial.Step.Values[i]))),
            UiTheme.Body, 15, UiTheme.Text));
        if (ranked.Length > 1)
        {
            var scores = new[] { "Flick", "Micro", "Tracking" }.Select((name,i) =>
                $"{name} {start.Loss[i]:0.000} → {pick.Loss[i]:0.000}");
            body.AddChild(Paragraph("Lower is better   ·   " + string.Join("    ", scores), UiTheme.Body, 14, UiTheme.Dim));
        }
    }

    void BuildNext(VBoxContainer body, CalibrationStudy m)
    {
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Teal));
        void ActionRow(string label, Action action) => body.AddChild(Btn(label, VButton.Look.Primary, () => RunAction(action), 0, 46, 16));
        if (!m.Progressive)
        {
            Text("Earlier long-range test. Archive to start a five-range test. Restore any pending trial before starting over.");
            if (m.Confirmed())
            {
                var verified = m.Leader()!;
                ActionRow("APPLY VERIFIED SETTINGS", () => RequestTrial(m, verified.Step, true));
                ActionRow("EXPORT VERIFIED SETTINGS", () => Export(m, verified.Step));
            }
            return;
        }
        else
        {
            string axes = m.Horizontal && m.Vertical ? "X + Y" : m.Horizontal ? "X only" : "Y only";
            Text($"{(m.Advanced ? "Advanced" : "Quick")}   ·   {m.Search().Length} of {m.Budget + 1} rounds saved   ·   {axes}");
        }
        Summary(body, m);
        if (m.NeedsRest)
        {
            Text(m.Note ?? "Rest before retrying.");
            ActionRow("RESTED · RETRY MANUALLY", () => { m.NeedsRest = false; automaticFor = null; m.Save(); Rebuild(); });
            return;
        }
        var next = m.Next();
        if (next == null)
        {
            var pick = m.Pick();
            if (m.Progressive && pick != null)
            {
                Text("This is the best observed fit for these rounds. Extend to try two finer adjustments.");
                if (pick.Trial.Step.Stage != "Baseline")
                {
                    ActionRow("APPLY BEST SETTINGS", () => RequestTrial(m, pick.Trial.Step, true));
                    ActionRow("EXPORT BEST SETTINGS", () => Export(m, pick.Trial.Step));
                }
                else Text("Your starting settings are the best fit. Restore the original settings if a trial is active.");
                ActionRow("EXTEND TESTING  ·  2 MORE ROUNDS", () =>
                {
                    int previous = m.Budget;
                    m.Budget = m.Search().Length + 1;
                    if (m.Next() == null) { m.Budget = previous; notice = "No distinct values remain in these limits."; Rebuild(); return; }
                    automaticFor = null; m.Save(); Rebuild();
                });
            }
            return;
        }
        Text($"Next · {next.Stage}    {Changes(m, next.Values)}");
        Text("Check the profile, then press Enter or P. Hold centre between shots. Follow moving targets without firing.");
        ActionRow("START ROUND", () => RequestTrial(m, next, false));
        if (automaticFor == m.Id) ActionRow("STOP AUTOMATIC MODE", () => { automaticFor = null; Rebuild(); });
        else ActionRow("AUTO-APPLY BETWEEN ROUNDS", () =>
        {
            if (m.Fields.Any(f => !f.Game) && writerPath == null) throw new IOException("Select writer.exe first.");
            var (live, _) = Resolve(m, next);
            Ask($"Allow system-wide changes after each rating until stopped or this session ends? Close the Raw Accel GUI. Changes persist after exit. Use Restore to undo.\n{m.Profile}\n{live.FilePath}\n{writerPath}\n{Bounds(m)}", () =>
            { automaticFor = m.Id; RequestTrial(m, next, false); });
        });
    }
    static (RawAccelTrial File, byte[]? Bytes) Resolve(CalibrationStudy model, CalibrationStep step)
    {
        var s = Main.I.Settings;
        var state = RawAccelSettingsService.Load(s.RawAccelSettingsPath);
        var selected = state.ResolveSelectedProfile(s.RawAccelSelectedProfile).Profile;
        if (selected == null || state.Discovery.SettingsPath is not { } path || CalibrationStudy.SetupKey(path) != model.Context)
            throw new IOException("Restore the same settings, device and game controls.");
        var file = new RawAccelTrial(path, selected.Name);
        var bytes = model.Preview(file, step.Values);
        var candidate = RawAccelSettingsService.ParseProfiles(Encoding.UTF8.GetString(bytes ?? file.Snapshot()).TrimStart('\uFEFF'))
            .Single(p => p.Name == model.Profile);
        var check = RawAccelSynchronousSettingsFinder.BuildPreflight(s.Dpi, Main.I.Sens, state with
        { Profiles = state.Profiles.Select(p => p == selected ? candidate : p).ToArray() }, selected.Name, s.MouseSensorDpiConfirmed, model.Jump);
        if (!check.CanRun) throw new InvalidDataException(string.Join(" ", check.BlockingReasons));
        return (file, bytes);
    }

    void RequestTrial(CalibrationStudy model, CalibrationStep step, bool adopt)
    {
        var (file, bytes) = Resolve(model, step);
        if (bytes != null && writerPath == null) throw new IOException("Choose writer.exe first. Close the Raw Accel GUI.");
        void Start() => Activate(model, step, file, bytes, adopt);
        if (adopt || (automaticFor != model.Id && bytes != null))
            Ask($"{(adopt ? "Save these tested settings?" : "Apply trial system-wide?")}\n{model.Profile} · {file.FilePath}\n{writerPath}\n{Changes(model, step.Values)}\nClose the Raw Accel GUI. Driver settings persist until restored. Verify the applied profile.", Start);
        else Start();
    }

    async void Activate(CalibrationStudy model, CalibrationStep step, RawAccelTrial file, byte[]? bytes, bool adopt)
    {
        if (busy) return;
        busy = true;
        try
        {
            if (bytes != null)
            {
                string exe = writerPath!;
                Rebuild();
                await file.Apply(bytes, path => RawAccelTrial.Activate(exe, path));
                file = new RawAccelTrial(file.FilePath, file.ProfileName);
                model.Current = file.CurrentHash;
                var st = Main.I.Settings;
                st.RawAccelSettingsPath = file.FilePath;
                st.RawAccelSelectedProfile = file.ProfileName;
                st.Save();
                model.Save();
            }
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || IsQueuedForDeletion()) return;
            if (!file.Unchanged() || CalibrationStudy.SetupKey(file.FilePath) != model.Context)
                throw new IOException("Settings changed. Verify driver and restore.");
            if (adopt)
            {
                if (model.Fields.Any(f => f.Game))
                {
                    var (x, y) = model.Controls(step.Values);
                    var settings = Main.I.Settings;
                    settings.UseSensOverride = true; settings.SensOverride = x; settings.VerticalSens = y;
                    settings.Save();
                }
                model.Adopted = true; model.Save(); automaticFor = null;
                notice = "Applied. Verify active driver assignment. Restore only rolls back the driver file.";
                busy = false; Rebuild(); return;
            }
            var game = new GameSession(() => new IntelligentCalibrationMode(model, step, file));
            game.OnFinished = finished =>
            {
                var mode = (IntelligentCalibrationMode)finished.Mode;
                var next = new SensFinderHubScreen
                {
                    RawAccel = true,
                    ActiveStudy = model.Jump?Study.Jump:Study.Intelligent,
                    study = model,
                    pending = mode.Report,
                    pendingStep = step,
                    notice = mode.Error ?? "",
                    automaticFor = mode.Error == null ? automaticFor : null,
                    writerPath = writerPath
                };
                Main.I.ShowScreen(next);
            };
            Main.I.ShowScreen(game);
        }
        catch (Exception ex)
        {
            busy = false; automaticFor = null; notice = ex.Message + " Check driver before continuing.";
            if (GodotObject.IsInstanceValid(this) && IsInsideTree()) Rebuild();
        }
    }

    void Restore(RawAccelTrial file)
    {
        var writer = writerPath ?? throw new IOException("Choose writer.exe to restore.");
        Ask($"Restore original system-wide driver settings? Close the Raw Accel GUI first. Game sensitivity stays unchanged.\n{file.FilePath}\n{writer}", async () =>
        {
            automaticFor = null; busy = true; Rebuild();
            try
            {
                await file.Apply(null, path => RawAccelTrial.Activate(writer, path));
                if (study != null && study.Original == file.OriginalHash) { study.Current = study.Original; study.Save(); }
                notice = "Original driver file restored. Verify the device assignment.";
            }
            catch (Exception e) { notice = e.Message + " Verify the driver."; }
            busy = false;
            if (GodotObject.IsInstanceValid(this) && IsInsideTree()) Rebuild();
        });
    }

    void Export(CalibrationStudy m, CalibrationStep step)
    {
        var (file, bytes) = Resolve(m, step);
        string folder = Path.Combine(CalibrationStudy.Folder(Jump), "export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "settings.json"), bytes ?? file.Snapshot());
        File.WriteAllText(Path.Combine(folder, "report.json"), JsonSerializer.Serialize(m));
        File.WriteAllText(Path.Combine(folder, "controls.txt"), Changes(m, step.Values));
        notice = "Private export saved in " + folder; Rebuild();
    }

    void Review(VBoxContainer body, CalibrationStudy m)
    {
        if (m.Blocks.Count == 0) return;
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Text));
        if (readOnlyStudy != null || m.Adopted || !m.Progressive) Summary(body, m);
        var standings = m.Standings();
        if (standings.Length > 0)
        {
            var table = Details(body, "COMPARE SETTINGS");
            table.AddChild(Paragraph("Each setting appears once. Repeat scores are averaged. Lower loss is better. Large task regressions and drops in comfort are flagged.", UiTheme.Body, 15, UiTheme.Dim));
            foreach (var item in standings)
                table.AddChild(Paragraph($"Round {m.Blocks.IndexOf(item.Trial) + 1}   ·   {item.Count} run(s)   ·   loss {item.Score:0.000}   {(item.Eligible ? "" : "Trade-off")}\n" +
                    string.Join("  ·  ", m.Fields.Select((f,i) => Describe(f, item.Trial.Step.Values[i]))), UiTheme.Body, 15, UiTheme.Text));
        }
        body = Details(body, "FULL HISTORY AND CHARTS");
        Text("HISTORY   /   task loss · lower is better   /   FLICK   MICRO   TRACKING");
        var search = m.Search();
        var leader = m.Leader();
        foreach (var b in m.Blocks)
        {
            string flag = !b.Accepted ? "Excluded" : b == leader ? "Leader" : search.Contains(b) &&
                !search.Any(a => CalibrationSearch.Dominates(a.Report.Loss, b.Report.Loss)) ? "Pareto" : "";
            Text($"{b.Time.LocalDateTime:g}   {b.Step.Stage}   {string.Join("    ", b.Report.Loss.Select(x => x.ToString("0.000", Inv)))}   ·   comfort {b.Comfort} / fatigue {b.Fatigue}   {flag}\n" +
                string.Join("  ·  ", m.Fields.Select((f, i) => Describe(f, b.Step.Values[i]))));
        }
        body.AddChild(new CalibrationPlot(m.Blocks.Select(b => b.Report.Loss[0]).ToArray(),
            m.Blocks.Select(b => b.Report.Loss[1]).ToArray(), m.Blocks.Select(b => b.Report.Loss[2]).ToArray()));
        Text("Every round, including excluded rounds · teal Flick / amber Micro / white Tracking");
        PlotHistory(body, m);
        var choices = new OptionButton();
        foreach (var (block, i) in m.Blocks.Select((b, i) => (b, i))) choices.AddItem($"{i + 1} · {block.Step.Stage}");
        choices.Selected = m.Blocks.Count - 1; body.AddChild(choices);
        var report = VBox(8 * K); body.AddChild(report);
        void Show(int index)
        {
            foreach (var child in report.GetChildren()) { report.RemoveChild(child); child.QueueFree(); }
            ShowReport(report, m.Blocks[index].Report);
        }
        choices.ItemSelected += i => Show((int)i); Show(choices.Selected);
    }

    void ShowReport(VBoxContainer body, MotorReport report)
    {
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Text));
        foreach (var range in report.Samples.Where(s => s.RangeIndex is >= 0 and < 5).GroupBy(s => s.RangeIndex))
        {
            var clicks = range.Where(s => s.Task != "Tracking").ToArray();
            var tracking = range.Where(s => s.Task == "Tracking").ToArray();
            Text($"{IntelligentCalibrationMode.Ranges[range.Key]}   ·   {clicks.Count(s => s.Hit)}/{clicks.Length} hits   ·   tracking error {MotorReport.Rms(tracking, s => Math.Sqrt(s.X * s.X + s.Y * s.Y)):0.00} target radii");
        }
        Text("MOTOR PROFILE   /   hypothesis only · R = target radius");
        if(report.Curve is {IsJump:true} curve)
            foreach(var line in JumpCalibration.Explain(curve)) Text(line);
        foreach (var line in report.Findings()) Text(line);
        Text("Original input · " + report.Source);
        if (report.Original is { } o)
        {
            Text($"Original speed · median {o.P50:0.00} / P95 {o.P95:0.00} / max {o.Maximum:0.00} {o.Unit}");
            foreach (var task in report.Exposure)
            {
                if (task.Motion is { } q)
                    Text($"{task.Task} · {q.Pairs} pairs · original mean X/Y {q.InputMeanX:0.##}/{q.InputMeanY:0.##}, peak {q.InputPeakX:0.##}/{q.InputPeakY:0.##} {task.Speed.Unit} · output {q.OutputCountsPerMsX:0.##}/{q.OutputCountsPerMsY:0.##} counts/ms · travel ratio {q.TravelRatioX?.ToString("0.##") ?? "—"}/{q.TravelRatioY?.ToString("0.##") ?? "—"}");
                var e = task.CurveExposure;
                if (report.Curve?.IsJump == true)
                {
                    if (!e.Available) Text($"{task.Task} · {e.Status}");
                    foreach (var side in new[] { e, e.Horizontal, e.Vertical })
                        if (side?.AtOrAboveJumpInputPercent is double percent)
                            Text($"{task.Task} · {side.Mode} · time ≥ Input {percent:0.#}% · effective low / transition / high {side.LowPlateauPercent:0.#}% / {side.TransitionPercent:0.#}% / {side.HighPlateauPercent:0.#}%");
                    continue;
                }
                Text($"{task.Task} · {task.Speed.P50:0.00} {task.Speed.Unit} median" +
                    (e.Available ? $" · low / transition / high  {e.LowPlateauPercent:0.#}% / {e.TransitionPercent:0.#}% / {e.HighPlateauPercent:0.#}%" : ""));
            }
        }
        else Text("No trusted original speed. All movement below is camera motion.");
        PlotMotor(body, report);
        var groups = report.Samples.GroupBy(s => (s.Task, s.Direction, s.Probe)).OrderBy(g => g.Key.Probe).ThenBy(g => g.Key.Task).ThenBy(g => g.Key.Direction);
        foreach (var group in groups)
            Text($"{(group.Key.Probe ? "Probe · " : "")}{group.Key.Task} {MotorReport.Directions[group.Key.Direction]} · n={group.Count()} · RMS X/Y {MotorReport.Rms(group, s => s.X):0.00} / {MotorReport.Rms(group, s => s.Y):0.00} R · signed {MotorReport.Mean(group, s => s.Along):+0.00;-0.00;0} R · peak {group.Max(s => s.Speed):0.#}°/s");
        var trace = report.Samples.Where(s => s.Task == "Tracking" && !s.Probe).ToArray();
        Text("Tracking · yaw in degrees · aim (teal) vs target (amber)");
        body.AddChild(new CalibrationPlot(trace.Select(s => s.AimX).ToArray(), trace.Select(s => s.TargetX).ToArray()));
        Text("Tracking · pitch in degrees · aim (teal) vs target (amber)");
        body.AddChild(new CalibrationPlot(trace.Select(s => s.AimY).ToArray(), trace.Select(s => s.TargetY).ToArray()));
        Text("Tracking · absolute error in radii · X / Y");
        body.AddChild(new CalibrationPlot(trace.Select(s => Math.Abs(s.X)).ToArray(), trace.Select(s => Math.Abs(s.Y)).ToArray()));
    }
}

internal sealed partial class CalibrationPlot : Control
{
    readonly double[][] series;
    internal CalibrationPlot(params double[][] lines)
    {
        series = lines;
        CustomMinimumSize = new Vector2(0, 155);
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += QueueRedraw;
    }
    public override void _Draw()
    {
        if (series.Length == 0 || series[0].Length == 0 || Size.X < 100) return;
        double lo = Math.Min(0, series.Min(a => a.Min())), hi = Math.Max(.01, series.Max(a => a.Max()));
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("10222f"));
        for (int i = 0; i < 5; i++)
        {
            float y = 12 + i * (Size.Y - 24) / 4;
            DrawLine(new(66, y), new(Size.X - 8, y), new Color("324653"));
            DrawString(ThemeDB.FallbackFont, new(4, y + 4), (hi - (hi - lo) * i / 4).ToString("0.###"), HorizontalAlignment.Left, 60, 12);
        }
        var palette = new[] { UiTheme.Teal, UiTheme.Warn, Colors.White };
        for (int i = 0; i < series.Length; i++)
        {
            var a = series[i];
            var points = a.Select((v, k) => new Vector2(66 + k * (Size.X - 76) / Math.Max(1, a.Length - 1),
                12 + (float)((hi - v) / (hi - lo)) * (Size.Y - 24))).ToArray();
            if (points.Length > 1) DrawPolyline(points, palette[i], 1.6f, true);
            else DrawCircle(points[0], 3, palette[i]);
        }
    }
}

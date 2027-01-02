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

    internal RawAccelTrial? ConfigurationFixture { get; init; }

    internal static SensFinderHubScreen RatingFixture() => new()
    {
        RawAccel = true,
        ActiveStudy = Study.Intelligent,
        pending = CalibrationChecks.Fixture(),
        study = new CalibrationStudy(),
        pendingStep = new CalibrationStep("Baseline", Array.Empty<double>(), 17)
    };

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
            Title = "Intelligent Calibration · V4",
            DialogText = message,
            DialogAutowrap = true,
            OkButtonText = "Confirm"
        };
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () => { dialog.QueueFree(); RunAction(action); };
        dialog.PopupCentered(new Vector2I(620, 460));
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
        Text($"{(Jump?"JUMP V4":"SYNC V4")} · {stamp[..Math.Min(8, stamp.Length)]}    /    INTELLIGENT CALIBRATION    ·    LOCAL SEARCH", UiTheme.Teal);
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
            Text("Round captured. Rate the last round to include it in the search.");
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
            ShowReport(body, pending);
            return;
        }
        try
        {
            if(Jump)
            {
                ButtonRow("JUMP RESEARCH HISTORY",()=>app.ShowScreen(new RawAccelSyncSettingsHistoryScreen{Jump=true}));
            }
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
                    body.AddChild(history);
                    ButtonRow("REVIEW ARCHIVED REPORT", () =>
                    {
                        var archived = JsonSerializer.Deserialize<CalibrationStudy>(File.ReadAllBytes(files[history.Selected]));
                        if (archived != null)
                            Main.I.ShowScreen(new SensFinderHubScreen { RawAccel = true, ActiveStudy = archived.Jump?Study.Jump:Study.Intelligent, readOnlyStudy = archived });
                    });
                }
            }
            var selected = state.ResolveSelectedProfile(s.RawAccelSelectedProfile).Profile;
            Text($"Game · {(s.SourceControls ? "CS2 / SOURCE" : "VALORANT")}   X {Units(app.Sens):0.####}   Y {Units(app.Sens * app.VerticalRatio):0.####}   ·   {s.Dpi} DPI   ·   {selected?.Name ?? "No active profile"}");
            ButtonRow("AIM SETTINGS · X / Y / FOV", () => { SettingsScreen.StartPage = SettingsScreen.Page.Aim; app.ShowSettings(); });
            ButtonRow("RAW ACCEL SETTINGS · SELECT FILE AND PROFILE", () => { SettingsScreen.StartPage = SettingsScreen.Page.RawAccel; app.ShowSettings(); });
            if (selected == null || state.Discovery.SettingsPath == null)
            {
                Text($"Choose the live Raw Accel settings.json and a {(Jump?"Jump":"Synchronous")} profile. No edits are made during setup.", UiTheme.Warn);
                if (study != null) Review(body, study);
                return;
            }
            var file = new RawAccelTrial(state.Discovery.SettingsPath, selected.Name);
            Text($"{(selected.CombinedInput == false ? "By Component" : "Whole")}   ·   {file.FilePath}");
            if(Jump && JumpCalibration.IsJump(selected))
            {
                Text("Research · B selects a new baseline, P confirms the live profile. Keep one variable per comparison. Research uses separate trials and history.");
                ButtonRow("START JUMP RESEARCH · 72 FLICK / 72 MICRO / 54 TRACKING",()=>app.StartMode(()=>new RawAccelSynchronousSettingsFinderMode(jump:true)));
                body.AddChild(RawAccelEditor.Create(this,Rebuild));
            }
            if (file.Pending)
            {
                Text("A system-wide trial is active. It persists on exit. Restore before opening another study.", UiTheme.Warn);
                ButtonRow("RESTORE ORIGINAL SETTINGS", () => Restore(file));
            }
            if (study == null || study.Fields.Any(f => !f.Game) || file.Pending)
                ButtonRow(writerPath == null ? "CHOOSE TRUSTED RAW ACCEL WRITER.EXE" : "CHANGE WRITER.EXE", ChooseWriter);
            if (writerPath != null) Text(writerPath, UiTheme.Dim);
            if (study != null)
            {
                var model = study;
                ButtonRow("ARCHIVE STUDY", () => Ask("Keep the full run in V4 history. Driver changes remain until restored.", () =>
                {
                    CalibrationStudy.Archive(Jump); study = null; automaticFor = null; notice = "Archived in " + CalibrationStudy.Folder(Jump); Rebuild();
                }));
                if (model.Context != CalibrationStudy.SetupKey(file.FilePath) || file.CurrentHash != model.Current || model.Adopted)
                    Text(model.Adopted ? "Recommendation applied. Archive to start again." : "Study paused. File or controls differ. Restore the matching setup or archive.", UiTheme.Warn);
                else BuildNext(body, model);
                Review(body, model);
                return;
            }
            if (file.Pending) return;
            var pre = RawAccelSynchronousSettingsFinder.BuildPreflight(s.Dpi, app.Sens, state, selected.Name, s.MouseSensorDpiConfirmed, Jump);
            if (!pre.CanRun) { foreach (string reason in pre.BlockingReasons) Text(reason, UiTheme.Warn); return; }
            if(Jump)
            {
                Text($"Jump Input units · {pre.Dpi.Unit}");
                foreach(var warning in pre.Warnings) Text(warning,UiTheme.Warn);
            }
            Configure(body, file);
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
        Text("Quick · 4 proposals, reference and paired check. Advanced · 12 proposals, repeated references and ABBA check.");
        if(Jump)
        {
            Text("Min is global Output DPI / 1000. Output multiplies the base. Input sets the trigger speed after Domain. Smooth × Input below 1 gives a sharp step. Gain ON approaches the upper multiplier gradually.");
            var curve=RawAccelSyncProfile.ParseCatalog(Encoding.UTF8.GetString(file.Snapshot()).TrimStart((char)0xfeff)).Single(p=>p.Name==file.ProfileName);
            foreach(var line in JumpCalibration.Explain(curve)) Text(line);
            double max=3*Math.Max(curve.X.Enabled?curve.X.ReferenceSpeed/curve.DomainX:0,curve.Y.Enabled?curve.Y.ReferenceSpeed/curve.DomainY:0);
            Text($"Static output multiplier · right / down · speed 0–{max:0.##} driver units. Excludes timing filters.");
            body.AddChild(new CalibrationPlot(new[]{0,90}.Select(angle=>Enumerable.Range(1,151).Select(j=>curve.StaticDirectionalResponse(max*j/151,angle)).ToArray()).ToArray()));
        }
        var preset = new OptionButton();
        foreach (var name in new[] { "Balanced", "CS2", "VALORANT", "Tracking", "Sniper", "Custom" }) preset.AddItem(name);
        body.AddChild(preset);
        var row = HBox(8 * K);
        body.AddChild(row);
        var weights = new List<SpinBox>();
        foreach (var label in new[] { "Flick", "Micro", "Tracking" })
        {
            var spin = new SpinBox { MinValue = 1, MaxValue = 100, Prefix = label, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            weights.Add(spin); row.AddChild(spin);
        }
        void Preset(int index)
        {
            int[][] table = { new[] { 34, 33, 33 }, new[] { 40, 40, 20 }, new[] { 40, 45, 15 }, new[] { 15, 20, 65 }, new[] { 45, 45, 10 } };
            for (int i = 0; i < 3; i++)
            {
                weights[i].Editable = index == 5;
                if (index < 5) weights[i].Value = table[index][i];
            }
        }
        preset.ItemSelected += i => Preset((int)i); Preset(0);
        Text("Choose 1–6 controls. Unchecked values stay locked. Use either game X/Y or driver scale/ratio. Width is relative, except Smooth, zero ranges and filters. Review exact bounds before starting.");
        var width = new SpinBox { Prefix = "Range ±", Suffix = "%", MinValue = 2, MaxValue = 30, Value = 12 };
        body.AddChild(width);
        var choices = new Dictionary<CheckBox, (string Name, double Start)>();
        void Choice(string name, double v, bool enabled)
        {
            var button = new CheckBox { Text = $"{name}   ·   {(name is SearchField.GameX or SearchField.GameY ? Units(v) : v):0.#####}", ButtonPressed = enabled };
            body.AddChild(button); choices[button] = (name, v);
        }
        Choice(SearchField.GameX, app.Sens, false);
        Choice(SearchField.GameY, app.Sens * app.VerticalRatio, false);
        foreach (var f in file.Fields.Where(f => f.Label is not ("Rotation" or "Angle snapping") && (f.Key != "Input Speed Cap" || f.Value > 0)))
            Choice(f.Label, f.Value, Jump ? f.JumpPoint || f.Key=="smooth" : f.Key is "syncSpeed" or "motivity");
        void Create(bool advanced)
        {
            var fields = choices.Where(c => c.Key.ButtonPressed).Select(c => SearchField.Range(c.Value.Name, c.Value.Start, (int)width.Value)).ToArray();
            if (fields.Length is < 1 or > 6 || fields.All(f => f.Switch) || fields.Any(f => f.Game) && fields.Any(f => f.Name.StartsWith("Sensitivity multiplier") || f.Name==JumpCalibration.Minimum || f.Name.StartsWith("Y/X")))
                throw new InvalidOperationException("Choose 1–6 controls with at least one continuous value and no overlapping sensitivity scales.");
            if (!app.SavesData) throw new IOException("V4 needs writable run history.");
            var model = new CalibrationStudy
            {
                Jump=Jump, Profile = file.ProfileName,
                Original = file.OriginalHash,
                Current = file.CurrentHash,
                Advanced = advanced,
                Budget = advanced ? 12 : 4,
                Fields = fields,
                Context = CalibrationStudy.SetupKey(file.FilePath),
                Weights = weights.Select(w => w.Value / weights.Sum(t => t.Value)).ToArray()
            };
            Ask("Lock this search? No driver edits yet.\n" + Bounds(model), () =>
            {
                if (CalibrationStudy.Load(Jump) != null || !file.Unchanged()) throw new IOException("Reload the live profile.");
                study = model; model.Save(); Rebuild();
            });
        }
        foreach (bool advanced in new[] { false, true })
            body.AddChild(Btn(advanced ? "SET UP ADVANCED" : "SET UP QUICK", VButton.Look.Primary, () => RunAction(() => Create(advanced)), 0, 48, 16));
    }

    static string Bounds(CalibrationStudy m) => string.Join("\n", m.Fields.Select(f =>
        Describe(f, f.Low) + " – " + (f.Game ? Units(f.High) : f.High).ToString("0.#####", Inv)));

    void BuildNext(VBoxContainer body, CalibrationStudy m)
    {
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Teal));
        void ActionRow(string label, Action action) => body.AddChild(Btn(label, VButton.Look.Primary, () => RunAction(action), 0, 46, 16));
        Text($"{(m.Advanced ? "ADVANCED" : "QUICK")}   ·   {m.Search().Count(r => r.Step.Stage == "Search")}/{m.Budget} candidates   ·   focus {m.Focus}   ·   weights {string.Join(" / ", m.Weights.Select(x => x.ToString("P0", Inv)))}");
        if (m.NeedsRest)
        {
            Text(m.Note ?? "Rest before retrying.");
            ActionRow("RESTED · RETRY MANUALLY", () => { m.NeedsRest = false; automaticFor = null; m.Save(); Rebuild(); });
            return;
        }
        var next = m.Next();
        if (next == null)
        {
            if (m.Confirmed())
            {
                var leader = m.Leader()!;
                Text("Fresh check passed · exploratory recommendation\n" + Changes(m, leader.Step.Values));
                ActionRow("APPLY RECOMMENDATION", () => RequestTrial(m, leader.Step, true));
                ActionRow("EXPORT RECOMMENDED SETTINGS.JSON", () => Export(m, leader.Step));
            }
            else Text("No verified improvement. Keep baseline and restore any pending trial.");
            if (m.Budget < 24) ActionRow("CONTINUE SEARCH · 3 MORE", () =>
            {
                m.Budget += 3; m.Cycle++; m.ValidationFrom = m.Blocks.Count; m.Save(); Rebuild();
            });
            return;
        }
        Text($"Next · {next.Stage}    {Changes(m, next.Values)}");
        if (next.Stage == "Search" && next.Sigma == null) Text("First test · isolate a parameter suggested by signed Flick error. A hypothesis, not a diagnosis.");
        if (next.Sigma != null) Text($"Model σ {next.Sigma:0.000}   ·   expected volume gain {next.Gain:0.0000}   ·   estimates only");
        Text("Verify the profile and press P in game. Hold centre between clicks. Follow moving targets in Tracking. F9 toggles optional original input. I discards this block.");
        ActionRow("REVIEW AND START ROUND", () => RequestTrial(m, next, false));
        if (automaticFor == m.Id) ActionRow("STOP AUTOMATIC MODE", () => { automaticFor = null; Rebuild(); });
        else ActionRow("AUTHORIZE AUTOMATIC TRIALS", () =>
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

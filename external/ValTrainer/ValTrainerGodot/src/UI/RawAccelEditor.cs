using Godot;
using System.Globalization;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.UI;

internal static class RawAccelEditor
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal static Control Create(Control owner, Action refresh, RawAccelSyncProfile? target = null)
    {
        var open = new Button { Text = target == null ? "RAW ACCEL  ·  EDIT / TEST / RESTORE" : "LOAD SAVED TRIAL VALUE", CustomMinimumSize = new Vector2(0, 42) };
        open.Pressed += () =>
        {
            try { Show(owner, refresh, target); }
            catch (Exception ex) { Message(owner, ex.Message); }
        };
        return open;
    }

    internal static (RawAccelTrial.Field, double) SavedChange(RawAccelTrial trial,
        RawAccelSettingsService.Profile selected, RawAccelSyncProfile target)
    {
        var live = RawAccelSyncProfile.FromSettingsProfile(selected);
        if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(live, target, out string change))
            throw new InvalidOperationException("Saved profile comparison · " + change);
        // Read only a supported numeric parameter from history. Never use a saved file or executable path.
        double value = change switch
        {
            "X Gain" => target.X.Gain ? 1 : 0,
            "Y Gain" => target.Y.Gain ? 1 : 0,
            "Rotation" => target.RotationDegrees,
            "Output DPI" => target.OutputDpi / 1000.0,
            _ => RawAccelSynchronousSettingsFinder.NumericLevel(target, change)
                ?? throw new InvalidOperationException("Cannot edit " + change + " within a group.")
        };
        foreach (var field in trial.Fields)
        {
            if (field.Value == value) continue;
            byte[] proposed;
            try { proposed = trial.Preview(field, value); }
            catch (ArgumentException) { continue; }
            var profile = RawAccelSettingsService.ParseProfiles(System.Text.Encoding.UTF8.GetString(proposed))
                .Single(p => p.Name == selected.Name);
            var preview = RawAccelSyncProfile.FromSettingsProfile(profile);
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(preview, target, out string remaining);
            if (remaining == "No change") return (field, value);
        }
        throw new InvalidOperationException("Select a compatible live profile differing by one editable field.");
    }

    static void Message(Control owner, string text)
    {
        var d = new AcceptDialog { Title = "Raw Accel", DialogText = text, DialogAutowrap = true };
        owner.AddChild(d);
        d.CloseRequested += d.QueueFree;
        d.Confirmed += d.QueueFree;
        d.PopupCentered(new Vector2I(490, 220));
    }

    static void Show(Control owner, Action refresh, RawAccelSyncProfile? target)
    {
        var settings = Main.I.Settings;
        var state = RawAccelSettingsService.Load(settings.RawAccelSettingsPath);
        var selected = state.ResolveSelectedProfile(settings.RawAccelSelectedProfile).Profile;
        if (selected == null || state.Discovery.SettingsPath == null)
            throw new InvalidOperationException("Select your mouse profile and live settings.json in Settings → Raw Accel.");
        bool jump=JumpCalibration.IsJump(selected);
        var trial = new RawAccelTrial(state.Discovery.SettingsPath, selected.Name);
        (RawAccelTrial.Field, double)? saved = target == null ? null : SavedChange(trial, selected, target);
        var dialog = new AcceptDialog { Title = jump ? "Raw Accel · Jump" : "Raw Accel · Synchronous", OkButtonText = "Close" };
        owner.AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        dialog.AddChild(scroll);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(col);
        Label Info(string text)
        {
            var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            col.AddChild(label);
            return label;
        }
        Button ActionButton(string title, Action action)
        {
            var button = new Button { Text = title };
            button.Pressed += () =>
            {
                try { action(); }
                catch (Exception ex) { Message(owner, ex.Message); }
            };
            col.AddChild(button);
            return button;
        }
        Info($"{selected.Name} · {(selected.CombinedInput == false ? "By Component" : "Whole")}\n{trial.FilePath}");
        Info("Record a baseline first. Change one value per comparison. Driver changes affect Windows and remain active until restored.");
        var pick = new OptionButton { FitToLongestItem = false };
        foreach (var f in trial.Fields) pick.AddItem(f.Label);
        col.AddChild(pick);
        var edit = new LineEdit { PlaceholderText = "Trial value", SelectAllOnFocus = true };
        col.AddChild(edit);
        var hints = Info("");
        var pre = RawAccelSynchronousSettingsFinder.BuildPreflight(settings.Dpi, Main.I.Sens, state,
            selected.Name, settings.MouseSensorDpiConfirmed, jump);
        var candidates = new HBoxContainer();
        col.AddChild(candidates);
        void Select(int index)
        {
            foreach (Node child in candidates.GetChildren()) child.QueueFree();
            var f = trial.Fields[index];
            edit.Text = f.Value.ToString("G", Inv);
            hints.Text = f.Key == "Output DPI" ? $"Current {edit.Text}× · stored as Output DPI = 1000 × multiplier"
                : $"Current {edit.Text} · choose a trial or type a value";
            if (f.Key != "syncSpeed" || pre.Dpi.Bracket is not { } x) return;
            var bracket = f.Label.StartsWith("Y ", StringComparison.Ordinal)
                ? RawAccelSynchronousSettingsFinder.VerticalBracket(x, selected.DomainX ?? 1, selected.DomainY ?? 1) : x;
            if (bracket == null) return;
            foreach (double n in bracket.CoarseCandidates())
            {
                var b = new Button { Text = n.ToString("0.###", Inv), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                b.Pressed += () => edit.Text = n.ToString("G", Inv);
                candidates.AddChild(b);
            }
        }
        pick.ItemSelected += i => Select((int)i);
        if (saved != null)
        {
            int index = trial.Fields.IndexOf(saved.Value.Item1);
            pick.Select(index);
            Select(index);
            edit.Text = saved.Value.Item2.ToString("R", Inv);
            edit.Editable = false;
            pick.Disabled = true;
            candidates.Visible = false;
            hints.Text = $"Current {saved.Value.Item1.Value:G} · saved {edit.Text}";
        }
        else if (trial.Fields.Count > 0) Select(0);
        string? writer = trial.NearbyWriter();
        var status = Info(writer ?? "Choose writer.exe from your trusted Raw Accel installation.");
        ActionButton("Choose Raw Accel writer.exe", () =>
        {
            var file = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "writer.exe ; Raw Accel writer" }, CurrentDir = Path.GetDirectoryName(trial.FilePath)!
            };
            dialog.AddChild(file);
            file.FileSelected += path => { writer = path; status.Text = path; file.QueueFree(); };
            file.Canceled += file.QueueFree;
            file.PopupCenteredRatio(0.8f);
        });
        void Confirm(bool restore, bool launch)
        {
            string exe = writer ?? throw new InvalidOperationException("Choose Raw Accel writer.exe first.");
            byte[]? next = null;
            string summary = "Restore the original settings saved before this series of trials";
            if (!restore)
            {
                var field = trial.Fields[pick.Selected];
                double n = double.Parse(edit.Text.Replace(',', '.'), NumberStyles.Float, Inv);
                next = trial.Preview(field, n);
                var candidate = RawAccelSettingsService.ParseProfiles(System.Text.Encoding.UTF8.GetString(next))
                    .Single(p => p.Name == selected.Name);
                var check = RawAccelSynchronousSettingsFinder.BuildPreflight(settings.Dpi, Main.I.Sens,
                    state with { Profiles = state.Profiles.Select(p => p == selected ? candidate : p).ToArray() },
                    selected.Name, settings.MouseSensorDpiConfirmed, jump);
                if (!check.CanRun) throw new InvalidOperationException(string.Join("\n", check.BlockingReasons));
                if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    RawAccelSyncProfile.FromSettingsProfile(selected), RawAccelSyncProfile.FromSettingsProfile(candidate), out var reason))
                    throw new InvalidOperationException(reason);
                summary = $"{selected.Name} · {field.Label}    {field.Value:G} → {n:G}";
                if (field.Key == "Output DPI")
                    summary += $"\nOutput DPI   {selected.OutputDpi:G} → {candidate.OutputDpi:G}";
            }
            var confirm = new ConfirmationDialog
            {
                Title = "Apply system-wide mouse settings?", DialogAutowrap = true,
                DialogText = $"{summary}\n\n{trial.FilePath}\nRun {exe}\n\nClose the Raw Accel GUI first. Verify the profile before pressing P.",
                OkButtonText = restore ? "Restore" : "Apply"
            };
            dialog.AddChild(confirm);
            confirm.Canceled += confirm.QueueFree;
            confirm.Confirmed += async () =>
            {
                confirm.QueueFree();
                status.Text = "Waiting for writer.exe…";
                try
                {
                    await trial.Apply(next, path => RawAccelTrial.Activate(exe, path));
                    // The Raw Accel UI may have been closed before invoking writer.
                    // Keep using the file that was approved, even if PID discovery now fails.
                    settings.RawAccelSettingsPath = trial.FilePath;
                    settings.RawAccelSelectedProfile = selected.Name;
                    settings.Save();
                    if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree()) return;
                    if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree();
                    if (launch) Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode(jump:jump));
                    else
                    {
                        refresh();
                        Message(owner, "Writer completed. Verify the driver profile before testing.");
                    }
                }
                catch (Exception ex)
                {
                    if (GodotObject.IsInstanceValid(status)) status.Text = "Reload before retrying.";
                    if (GodotObject.IsInstanceValid(owner)) Message(owner, ex.Message + "\nVerify the driver before playing.");
                }
            };
            confirm.PopupCentered(new Vector2I(510, 300));
        }
        if (target == null) ActionButton(jump?"Apply and start Jump research":"Apply and start Synchronous test", () => Confirm(false, true)).Disabled = trial.Fields.Count == 0;
        ActionButton("Apply for a scheduled test in History", () => Confirm(false, false)).Disabled = trial.Fields.Count == 0;
        ActionButton("Restore original settings", () => Confirm(true, false)).Disabled = !trial.Pending;
        dialog.PopupCentered(new Vector2I(550, 480));
    }
}

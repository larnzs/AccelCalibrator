using Godot;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.UI;

/// <summary>Exercise the actual Godot containers in the isolated headless validation process.</summary>
internal static class MenuLayoutCheck
{
    static IEnumerable<Control> VisibleChildren(Control parent)
    {
        foreach (var child in parent.GetChildren().OfType<Control>())
        {
            if (!child.Visible) continue;
            yield return child;
            foreach (var nested in VisibleChildren(child)) yield return nested;
        }
    }

    static IEnumerable<(string, ScreenBase)> Screens()
    {
        yield return ("home", new MenuScreen { LayoutOnly = true });
        yield return ("training", new MenuScreen { LayoutOnly = true, TrainingLobby = true });
        yield return ("standard", new SensFinderHubScreen());
        foreach (var study in Enum.GetValues<SensFinderHubScreen.Study>())
            yield return (study.ToString(), new SensFinderHubScreen { RawAccel = true, ActiveStudy = study });
        yield return ("V4-setup",new SensFinderHubScreen{RawAccel=true,ActiveStudy=SensFinderHubScreen.Study.Intelligent,
            ConfigurationFixture=CalibrationChecks.MenuTrial()});
        yield return ("Jump-setup", new SensFinderHubScreen { RawAccel=true,ActiveStudy=SensFinderHubScreen.Study.Jump, ConfigurationFixture=JumpCalibrationChecks.MenuTrial() });
        yield return ("Jump-history",new RawAccelSyncSettingsHistoryScreen { Jump = true, ReviewRecords = RawAccelSynchronousSettingsFinderCheck.MenuRecords(true) });
        yield return ("five-range-results", SensFinderHubScreen.ResultsFixture());
        yield return ("V4-rating",SensFinderHubScreen.RatingFixture());
        yield return ("V4-dashboard",SensFinderHubScreen.DashboardFixture());
        foreach (var page in Enum.GetValues<SettingsScreen.Page>())
        {
            SettingsScreen.StartPage = page;
            yield return ("settings-" + page, new SettingsScreen());
        }
        yield return ("stats", new StatsScreen());
        yield return ("replays", new ReplaysScreen());
        yield return ("issues", new IssuesScreen());
        yield return ("coach", new ProfileScreen());
        yield return ("sensitivity", new ProfileScreen { StandaloneSensitivity = true });
        yield return ("analysis", new SessionAnalysisScreen());
        yield return ("base-history", new RawAccelSensHistoryScreen());
        yield return ("history", new RawAccelSyncSettingsHistoryScreen
        {
            ReviewRecords = RawAccelSynchronousSettingsFinderCheck.MenuRecords(),
        });
    }

    internal static async void Run(Main app, int failures)
    {
        var tree = app.GetTree();
        try
        {
            AppSettings.ReadOnly = true;
            app.Settings.Tier = 2;
            UiTheme.Init();
            L.Init(app.Settings);
            Progression.Progress.Init();
            async System.Threading.Tasks.Task Settle()
            {
                for (int i = 0; i < 5; i++)
                    await app.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            await Settle();
            bool played=CalibrationChecks.Play(app);
            Console.WriteLine($"[rawaccel-sync-check] {(played?"PASS":"FAIL")} V4 simulated click and tracking session");
            if (!played) failures++;
            bool jumpPlayed = CalibrationChecks.Play(app, true);
            Console.WriteLine($"[rawaccel-sync-check] {(jumpPlayed ? "PASS" : "FAIL")} Jump simulated click and tracking session");
            if (!jumpPlayed) failures++;
            foreach (int axes in new[] { 1, 2, 3 })
            {
                bool ok = CalibrationChecks.Play(app, axes == 2, axes, axes == 3);
                Console.WriteLine($"[rawaccel-sync-check] {(ok ? "PASS" : "FAIL")} five ranges with axes {axes}");
                if (!ok) failures++;
            }
            var viewport = new SubViewport { Disable3D = true };
            app.AddChild(viewport);
            foreach (var size in new[] { new Vector2I(800, 600), new Vector2I(1024, 768), new Vector2I(1280, 720), new Vector2I(1920, 1080), new Vector2I(2560, 1080) })
            {
                viewport.Size = size;
                foreach (var (name, screen) in Screens())
                {
                    int before = failures;
                    void Check(bool ok, string reason)
                    {
                        if (ok) return;
                        if (failures - before < 8)
                            Console.WriteLine($"[menu-layout] FAIL {size} {name} {reason}");
                        failures++;
                    }
                    viewport.AddChild(screen);
                    await Settle();
                    if (name is "V4-setup" or "Jump-setup" or "V4-rating" or "V4-dashboard")
                    {
                        var toggles = VisibleChildren(screen).OfType<VButton>().Where(b => b.Label.StartsWith("+   ")).ToArray();
                        Check(toggles.Length > 0, "missing details");
                        foreach (var button in toggles) { button.Silent = true; button.Click(); }
                        await Settle();
                    }
                    if (name == "five-range-results")
                    {
                        var actions = VisibleChildren(screen).OfType<VButton>().ToArray();
                        Check(actions.Any(b => b.Label.StartsWith("EXTEND TESTING")) &&
                            actions.Any(b => b.Label == "APPLY BEST SETTINGS") &&
                            actions.All(b => b.Label != "START ROUND"), "finished test missing a decision");
                    }
                    if (name == "Jump-setup")
                    {
                        var fields = VisibleChildren(screen).OfType<CheckBox>().ToArray();
                        var selected = fields.Where(f => f.ButtonPressed).ToArray();
                        Check(selected.Length == 6 && new[] { "Jump Input", "Jump Output", "smooth" }.All(
                            key => selected.Count(f => f.Text.Contains(key)) == 2), "missing Jump X/Y fields");
                        Check(fields.Any(f => f.Text.Contains(JumpCalibration.Minimum)) &&
                            !fields.Any(f => f.Text.Contains("Motivity") || f.Text.Contains("gamma")), "wrong Jump options");
                        var vertical = VisibleChildren(screen).OfType<CheckButton>().Single(b => b.Name == "Vertical");
                        vertical.ButtonPressed = false;
                        Check(fields.Count(f => f.ButtonPressed) == 3 && fields.Where(f => f.Text.StartsWith("Y ·")).All(f => f.Disabled), "X test still edits Y");
                        vertical.ButtonPressed = true;
                        Check(fields.Count(f => f.ButtonPressed) == 6, "lost Y fields");
                        Check(selected[0].GlobalPosition.X < selected[3].GlobalPosition.X, "axis panels not separated");
                    }
                    if (name=="V4-setup")
                    {
                        var nodes=VisibleChildren(screen).ToArray();
                        Check(nodes.OfType<CheckBox>().Count(b=>b.ButtonPressed)==2, "wrong initial search fields");
                        Check(nodes.OfType<VButton>().Any(b=>b.Label=="SET UP QUICK") &&
                            nodes.OfType<VButton>().Any(b=>b.Label=="SET UP ADVANCED"), "missing V4 setup controls");
                    }
                    if (name == "settings-Aim")
                    {
                        var aim = VisibleChildren(screen).ToArray();
                        var game = aim.OfType<VButton>().Single(b => b.Label == "CS2 / SOURCE");
                        var slider = aim.OfType<HSlider>().Single(b => b.Name == "GameFov");
                        Check(slider.Size.X >= 50 && slider.Size.Y > 0, "missing FOV slider hit area");
                        game.Silent = true;
                        game.Click();
                        slider.Value = 94;
                        var horizontal = aim.OfType<SettingRow>().Single(r => r.Label == "Horizontal sensitivity");
                        var field = VisibleChildren(horizontal).OfType<LineEdit>().Single();
                        field.Text = "1.65";
                        field.EmitSignal(LineEdit.SignalName.TextSubmitted, field.Text);
                        Check(app.Settings.SourceControls && app.Settings.SourceFov == 94 &&
                            Math.Abs(app.Sens * 0.07 - 1.65 * 0.022) < 1e-6, "CS2 units / slider not applied");
                        var units = aim.OfType<SettingRow>().Single(r => r.Label == "Game");
                        var valorant = VisibleChildren(units).OfType<VButton>().First();
                        valorant.Silent = true;
                        valorant.Click();
                        Check(!app.Settings.SourceControls && slider.Value == 103, "VALORANT FOV not restored");
                        slider.Value = 99;
                        game.Click();
                        Check(slider.Value == 94 && app.Settings.ValorantFov == 99, "FOV profiles are linked");
                        app.Settings.SourceFov = 90;
                        app.Settings.ValorantFov = 103;
                        app.Settings.SourceControls = false;
                        app.Settings.UseSensOverride = false;
                    }
                    if (name == "Synchronous")
                    {
                        Check(VisibleChildren(screen).OfType<Button>().Any(b => b.Text.Contains("EDIT / TEST")),
                            "missing Raw Accel trial editor");
                        Check(VisibleChildren(screen).OfType<VPanel>().Any(p => p.Caption?.Contains("SYNC V4") == true),
                            "wrong Finder build");
                    }
                    if (screen is RawAccelSyncSettingsHistoryScreen)
                    {
                        var toggles = VisibleChildren(screen).OfType<VButton>().Where(b => b.Label.StartsWith("+   ")).ToArray();
                        Check(toggles.Length >= 7, $"missing sections ({toggles.Length})");
                        foreach (var toggle in toggles)
                        {
                            toggle.Silent = true;
                            toggle.Click();
                        }
                        await Settle();
                        var draft = VisibleChildren(screen).OfType<LineEdit>().First(field => field.Editable);
                        draft.Text = "0.03125";
                        var picker = VisibleChildren(screen).OfType<OptionButton>().First();
                        Check(picker.ItemCount == 2, "experiment picker missing");
                        picker.Select(1);
                        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
                        await Settle();
                        Check(!draft.IsVisibleInTree(), "previous experiment still visible");
                        picker.Select(0);
                        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
                        await Settle();
                        Check(draft.IsVisibleInTree() && draft.Text == "0.03125", "lost draft on experiment switch");
                        viewport.Size = new Vector2I(1190, 740);
                        await Settle();
                        viewport.Size = size;
                        await Settle();
                        Check(VisibleChildren(screen).OfType<LineEdit>().Any(field => field.Text == "0.03125"), "lost draft on resize");
                        Check(VisibleChildren(screen).OfType<LineEdit>().Count() >= 6, "margin inputs missing");
                        Check(VisibleChildren(screen).OfType<Button>().Any(b => b.Text == "PREVIEW N"), "margin actions missing");
                    }

                    var controls = VisibleChildren(screen).ToArray();
                    Check(controls.OfType<VButton>().Any(), "no menu actions");
                    foreach (var control in controls)
                    {
                        if (control is VPanel panel)
                            Check(panel.GetChildren().OfType<Control>().Count(c => c.Visible) <= 1, $"overlaid panel {panel.Title}");
                        if (control is ScrollContainer scroll)
                            Check(scroll.Size.Y > 30, $"no viewport for {scroll.GetPath()}");
                        if (control is not (BaseButton or Label or LineEdit or VPanel or ScrollContainer)) continue;
                        var rect = control.GetGlobalRect();
                        string caption = control switch
                        {
                            VButton b => b.Label,
                            Button b => b.Text,
                            Label l => l.Text,
                            VPanel p => p.Title,
                            _ => control.GetType().Name,
                        };
                        Check(rect.Position.X >= -1 && rect.End.X <= size.X + 1,
                            $"outside width {rect} {caption}");
                        if (control is VButton action && action.GetParent() is HFlowContainer)
                            Check(action.Size.X + 1 >= Gfx.TextW(action.TitleFont ?? UiTheme.Display, action.Label,
                                UiTheme.Fs(action.FontPx, action.K)), $"clipped action {caption}");
                        if (control is ScrollContainer || control is BaseButton && !InsideScroll(control))
                            Check(rect.Position.Y >= -1 && rect.End.Y <= size.Y + 1, $"outside height {rect} {caption}");
                    }
                    foreach (var row in controls.Where(c => c is BoxContainer or FlowContainer or GridContainer))
                    {
                        var children = row.GetChildren().OfType<Control>().Where(c => c.Visible && c.Size.X > 0 && c.Size.Y > 0).ToArray();
                        for (int i = 1; i < children.Length; i++)
                            Check(!children[i - 1].GetRect().Intersects(children[i].GetRect()),
                                $"overlap in {row.GetPath()} at {i}");
                    }
                    if (failures == before)
                        Console.WriteLine($"[menu-layout] PASS {size} {name} ({controls.Length} controls)");
                    viewport.RemoveChild(screen);
                    screen.Free();
                }
            }
            viewport.QueueFree();
            await Settle();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[menu-layout] FAIL {ex}");
            failures++;
        }
        tree.Quit(failures == 0 ? 0 : 1);
    }

    static bool InsideScroll(Control control)
    {
        for (Node? node = control.GetParent(); node != null; node = node.GetParent())
            if (node is ScrollContainer) return true;
        return false;
    }
}

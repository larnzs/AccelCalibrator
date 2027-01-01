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

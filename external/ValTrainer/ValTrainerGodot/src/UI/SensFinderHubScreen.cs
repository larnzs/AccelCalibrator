using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.UI;

/// <summary>
/// Independent entry point for Standard Sens Finder and Raw Accel Sens Finder.
/// The test modes, settings, telemetry and archives remain separate; this hub never modifies mouse input.
/// </summary>
public partial class SensFinderHubScreen : ScreenBase
{
    public bool RawAccel { get; init; }
    internal enum Study { BaseSens, Synchronous, Intelligent, Jump }
    bool Jump => ActiveStudy==Study.Jump;
    internal Study ActiveStudy { get; set; }
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    protected override void Build()
    {
        float k = K;
        var root = Margins(VBox(16 * k), 44 * k, 26 * k, 44 * k, 28 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(14 * k);
        var heading = Heading(
            Jump ? "JUMP SENS FINDER" : ActiveStudy == Study.Intelligent ? "SYNCHRONOUS FINDER" : RawAccel ? "SENS FINDER WITH RAW ACCEL" : "STANDARD SENS FINDER",
            RawAccel
                ? "RAW ACCEL   /   MOUSE CALIBRATION"
                : "OPTIMIZE GAME SENSITIVITY · STANDARD INPUT PATH · INDEPENDENT FROM RAW ACCEL");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("SETTINGS", VButton.Look.Secondary, OpenSettings, 140, 46, 16));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 125, 46, 16));
        col.AddChild(header);

        if (RawAccel)
        {
            var tabs = HBox(10 * k);
            foreach (var (study, label) in new[]
            {
                (Study.Intelligent, "SYNCHRONOUS"),
                (Study.Jump, "JUMP SENS FINDER"),
                (Study.BaseSens, "BASE SENS"),
                (Study.Synchronous, "SYNC RESEARCH"),
            })
            {
                var tab = Btn(label, VButton.Look.Select, () =>
                {
                    if (ActiveStudy == study) return;
                    if (busy || pending!=null) return;
                    Main.I.ShowScreen(new SensFinderHubScreen{RawAccel=true,ActiveStudy=study});
                }, 0, 48, 17);
                tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                tab.Selected = ActiveStudy == study;
                tabs.AddChild(tab);
            }
            col.AddChild(tabs);
        }

        var actions = HBox(10 * k);
        col.AddChild(actions);
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        col.AddChild(scroll);
        var body = VBox(14 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        if (RawAccel) BuildRawAccel(body, actions);
        else BuildStandard(body, actions);
    }

    void BuildStandard(VBoxContainer body, HBoxContainer actions)
    {
        float k = K;
        var settings = Main.I.Settings;
        var reports = NativeSessionAnalyzer.LoadSensFinderHistory()
            .Where(x => x.ModeKey == "sensfinder").ToList();
        var overview = new VPanel
        {
            Title = "STANDARD SENS FINDER",
            Caption = "STANDARD SENSITIVITY · FLICK / MICRO / TRACKING",
            K = k,
        };
        var rows = VBox(0);
        overview.AddChild(rows);
        AddDetailRow(rows, settings.SourceControls ? "Source sensitivity" : "VALORANT sensitivity",
            Game.PlayerView.DisplaySens(Main.I.Sens, settings.SourceControls).ToString("0.000###", Inv), UiTheme.Good);
        AddDetailRow(rows, "Mouse DPI", settings.Dpi > 0 ? settings.Dpi.ToString(Inv) : "Not set", UiTheme.Teal);
        AddDetailRow(rows, "Physical mousepad",
            $"{settings.MousepadWidthCm:0.00} × {settings.MousepadHeightCm:0.00} cm", UiTheme.Text);
        AddDetailRow(rows, "Playstyle", MousePlaystyle.Name(settings.MousePlaystyle), UiTheme.Text);
        AddDetailRow(rows, "Usable search width", settings.SensFinderPadCm > 0
            ? $"{settings.SensFinderPadCm} cm" : $"{settings.MousepadWidthCm:0.##} cm (full width)", UiTheme.Text);
        AddDetailRow(rows, "Protocol", settings.SensFinderShort ? "Short" : "Full", UiTheme.Text);
        AddDetailRow(rows, "Micro-adjustment test", settings.SensFinderMicro ? "Enabled" : "Disabled",
            settings.SensFinderMicro ? UiTheme.Good : UiTheme.Dim);
        AddDetailRow(rows, "Saved Standard tests", reports.Count.ToString(Inv), UiTheme.Accent);
        body.AddChild(overview);
        body.AddChild(Paragraph(L.T("This path optimizes the normal in-game sensitivity. Its settings, tested candidates and history are filtered to ModeKey = sensfinder. It does not parse or apply a Raw Accel curve."),
            UiTheme.Body, 14, UiTheme.Dim));
        var start = Btn("START STANDARD SENS FINDER", VButton.Look.Primary,
            () => Main.I.StartMode(() => new SensFinderMode()), 300, 54, 18);
        start.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(start);
        actions.AddChild(Btn("STANDARD-ONLY HISTORY", VButton.Look.Secondary,
            Main.I.ShowStandardSensFinderHistory, 230, 54, 16));
    }

    void BuildRawAccel(VBoxContainer body, HBoxContainer actions)
    {
        float k = K;
        var settings = Main.I.Settings;
        var state = RawAccelSettingsService.Load(settings.RawAccelSettingsPath);
        if (ActiveStudy is Study.Intelligent or Study.Jump) { BuildIntelligent(body,state); return; }
        if (ActiveStudy != Study.BaseSens)
        {
            BuildSynchronous(body, actions, state);
            return;
        }
        var resolution = state.ResolveSelectedProfile(settings.RawAccelSelectedProfile);
        var selected = resolution.Profile;
        var reports = NativeSessionAnalyzer.LoadSensFinderHistory()
            .Where(x => x.ModeKey == "rawaccel_sensfinder").ToList();

        var overview = new VPanel
        {
            Title = "RAW ACCEL BASE SENS FINDER",
            Caption = "READ-ONLY EXTERNAL PROFILE · CURVE ANALYSIS · BASE SENS SEARCH",
            K = k,
        };
        var rows = VBox(0);
        overview.AddChild(rows);
        AddDetailRow(rows, "Profile file", state.Discovery.Found ? state.Discovery.Source : "Not detected",
            state.Discovery.Found ? UiTheme.Good : UiTheme.Warn);
        AddDetailRow(rows, "Selected profile", selected?.Name ?? settings.RawAccelSelectedProfile ?? "Not selected",
            selected == null ? UiTheme.Warn : UiTheme.Teal);
        AddDetailRow(rows, "Profile assignment", resolution.Source,
            selected == null ? UiTheme.Warn : UiTheme.Good);
        AddDetailRow(rows, "Curve mode", selected == null ? "—" : selected.CombinedInput == true
            ? $"Whole / {selected.Horizontal.Mode}" : $"By Component · X {selected.Horizontal.Mode} / Y {selected.Vertical.Mode}", UiTheme.Text);
        AddDetailRow(rows, "Current Base Sens (VAL units)", settings.RawAccelBaseSens > 0
            ? settings.RawAccelBaseSens.ToString("0.000", Inv) : Main.I.Sens.ToString("0.000", Inv), UiTheme.Good);
        AddDetailRow(rows, "Reference DPI", settings.Dpi.ToString(Inv), UiTheme.Teal);
        AddDetailRow(rows, "Physical mousepad",
            $"{settings.MousepadWidthCm:0.00} × {settings.MousepadHeightCm:0.00} cm", UiTheme.Text);
        AddDetailRow(rows, "Playstyle", MousePlaystyle.Name(settings.MousePlaystyle), UiTheme.Text);
        AddDetailRow(rows, "Usable Base Sens range width", settings.RawAccelSensFinderPadCm > 0
            ? $"{settings.RawAccelSensFinderPadCm} cm" : $"{settings.MousepadWidthCm:0.##} cm (full width)", UiTheme.Text);
        AddDetailRow(rows, "Protocol", settings.RawAccelSensFinderShort ? "Short" : "Full", UiTheme.Text);
        AddDetailRow(rows, "Micro-adjustment test", settings.RawAccelSensFinderMicro ? "Enabled" : "Disabled",
            settings.RawAccelSensFinderMicro ? UiTheme.Good : UiTheme.Dim);
        AddDetailRow(rows, "Saved Raw Accel tests", reports.Count.ToString(Inv), UiTheme.Accent);
        body.AddChild(overview);
        body.AddChild(Paragraph(L.T("Raw Accel remains an external kernel-mode driver. ValTrainer reads a settings.json snapshot and uses theoretical curve multipliers only to explain performance. The game-observed mouse event is passed to the camera once; no Raw Accel curve is re-applied. The active kernel-driver profile is not programmatically verified."),
            UiTheme.Body, 14, UiTheme.Warn));
        var start = Btn("START BASE SENS", VButton.Look.Primary,
            () => Main.I.StartMode(() => new RawAccelSensFinderMode()), 320, 54, 18);
        start.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(start);
        actions.AddChild(Btn("BASE SENS HISTORY", VButton.Look.Secondary,
            Main.I.ShowRawAccelHistory, 210, 54, 16));

    }

    void BuildSynchronous(VBoxContainer body, HBoxContainer actions, RawAccelSettingsService.State state)
    {
        float k = K;
        var settings = Main.I.Settings;
        var syncPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            settings.Dpi, Main.I.Sens, state, settings.RawAccelSelectedProfile,
            settings.MouseSensorDpiConfirmed);
        var syncHistory = RawAccelSyncSettingsHistory.LoadForReview().Where(r=>r.Profile?.IsJump!=true).ToList();
        var syncRecommendation = RawAccelSyncSettingsHistory.Recommendation(syncHistory);
        var syncPanel = new VPanel
        {
            Title = "SYNCHRONOUS SETTINGS FINDER",
            Caption = "SYNC V4  ·  HORIZONTAL + VERTICAL  ·  WHOLE / BY COMPONENT",
            K = k,
        };
        var syncRows = VBox(0);
        syncPanel.AddChild(syncRows);
        string? version = typeof(SensFinderHubScreen).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        string revision = version?.Split('+').Last() ?? "source";
        AddDetailRow(syncRows, "Build", $"SYNC V4 · {revision[..Math.Min(8, revision.Length)]}", UiTheme.Teal);
        AddDetailRow(syncRows, "Profile", syncPreflight.Profile is { } p
            ? $"{p.Name} · {(p.CombinedInput != false ? "Whole" : "By Component")}" : "No profile", UiTheme.Text);
        AddDetailRow(syncRows, "Tracking", "27 horizontal + 27 vertical · 4 min 03 s", UiTheme.Teal);
        AddDetailRow(syncRows, "Finder preflight", syncPreflight.CanRun ? "READY" : "BLOCKED",
            syncPreflight.CanRun ? UiTheme.Good : UiTheme.Warn);
        float x = Game.PlayerView.DisplaySens(Main.I.Sens, settings.SourceControls);
        AddDetailRow(syncRows, settings.SourceControls ? "CS2 / Source X / Y" : "VALORANT X / Y",
            $"{x:0.######} / {x * Main.I.VerticalRatio:0.######}", UiTheme.Good);
        AddDetailRow(syncRows, "Mouse Sensor DPI", settings.MouseSensorDpiConfirmed
            ? settings.Dpi.ToString(Inv) + " · confirmed"
            : settings.Dpi.ToString(Inv) + " · NOT CONFIRMED",
            settings.MouseSensorDpiConfirmed ? UiTheme.Teal : UiTheme.Warn);
        AddDetailRow(syncRows, "Raw Accel DPI normalization", syncPreflight.Dpi.Normalization.ToString(),
            syncPreflight.Dpi.IsKnown ? UiTheme.Good : UiTheme.Warn);
        AddDetailRow(syncRows, "Sync Speed bracket", syncPreflight.Dpi.Bracket is { } syncBracket
            ? $"{syncBracket.Minimum:0.###} – {syncBracket.Maximum:0.###} · {syncBracket.Unit} · Domain ×{syncPreflight.Dpi.DomainScale:0.###}"
            : "Unknown · resolve device DPI",
            syncPreflight.Dpi.Bracket != null ? UiTheme.Teal : UiTheme.Warn);
        AddDetailRow(syncRows, "Output DPI / factor", syncPreflight.OutputDpi is { } syncOutput
            ? $"{syncOutput:0.###} / {(syncOutput / RawAccelSynchronousSettingsFinder.StandardOutputDpi):0.###}"
            : "Unknown",
            syncPreflight.OutputDpi is > 0 ? UiTheme.Good : UiTheme.Warn);
        AddDetailRow(syncRows, "Saved Synchronous runs", syncHistory.Count.ToString(Inv), UiTheme.Accent);
        AddDetailRow(syncRows, "Latest experiment status", syncRecommendation.Status, UiTheme.Text);
        body.AddChild(RawAccelEditor.Create(this, Rebuild));
        body.AddChild(Btn("AIM SETTINGS  ·  CS2 / VALORANT  ·  X / Y  ·  FOV", VButton.Look.Secondary, () =>
        {
            SettingsScreen.StartPage = SettingsScreen.Page.Aim;
            Main.I.ShowSettings();
        }, 0, 42, 15));
        body.AddChild(syncPanel);
        if (!settings.MouseSensorDpiConfirmed)
            body.AddChild(Paragraph(L.T("Confirm the actual hardware sensor DPI in Game Settings. ValTrainer's legacy default (800) is not treated as a hardware reading."), 
                UiTheme.Body, 13, UiTheme.Warn));
        foreach (string reason in syncPreflight.BlockingReasons)
            body.AddChild(Paragraph("•  " + reason, UiTheme.Body, 14, UiTheme.Warn));
        foreach (string warning in syncPreflight.Warnings)
            body.AddChild(Paragraph("•  " + warning, UiTheme.Body, 13, UiTheme.Dim));

        var start = Btn("START SYNCHRONOUS", VButton.Look.Primary,
            () => Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode()), 0, 54, 18);
        start.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(start);
        actions.AddChild(Btn("SYNCHRONOUS HISTORY", VButton.Look.Secondary,
            Main.I.ShowRawAccelSyncSettingsHistory, 260, 54, 16));

        body.AddChild(Paragraph("Keep Whole or By Component fixed within a group. Change one active parameter at a time. Verify the applied profile before confirming. The file cannot prove which profile the driver uses.",
            UiTheme.Body, 14, UiTheme.Warn));
        body.AddChild(Paragraph("B   Select baseline      ·      P   Confirm profile      ·      Both axes run automatically",
            UiTheme.Body, 15, UiTheme.Teal));

        var guide = VBox(8 * k);
        guide.Visible = false;
        var help = new VButton
        {
            Label = "SHOW STUDY STEPS", K = k, FontPx = 15,
            CustomMinimumSize = new Vector2(0, 42 * k),
        };
        help.Pressed += () =>
        {
            guide.Visible = !guide.Visible;
            help.Label = guide.Visible ? "HIDE STUDY STEPS" : "SHOW STUDY STEPS";
        };
        body.AddChild(help);
        body.AddChild(guide);
        foreach (string step in new[]
        {
            "1. Run one exploratory session for each one-parameter candidate. Legacy unscheduled groups remain exploratory.",
            "2. In Synchronous History, register the pilot SD and practical MDE for each of six endpoints, family-wise alpha, target power, data source and rationale. Saving locks the candidates, multiplicity, fixed N and no-interim-look rule.",
            "3. Register acquisition criteria and task priority. For powered target interactions, register OA72 and optionally Tracking before creating any order.",
            "4. Create a counterbalanced screening order for each candidate. Register holdout margins and create a separate matched order for the provisional winner.",
            "5. Confirm the active profile manually for every scheduled session. Observe the unscored warm-up and minimum rest interval.",
        })
            guide.AddChild(Paragraph(step, UiTheme.Body, 14, UiTheme.Dim));
    }

    void OpenSettings()
    {
        SettingsScreen.StartPage = RawAccel ? SettingsScreen.Page.RawAccel : SettingsScreen.Page.Aim;
        Main.I.ShowSettings();
    }
}

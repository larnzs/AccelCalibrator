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
            RawAccel ? "SENS FINDER WITH RAW ACCEL" : "STANDARD SENS FINDER",
            RawAccel
                ? "OPTIMIZE BASE SENS · EXTERNAL DRIVER STAYS ACTIVE · SEPARATE PROFILE AND HISTORY"
                : "OPTIMIZE GAME SENSITIVITY · STANDARD INPUT PATH · INDEPENDENT FROM RAW ACCEL");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("SETTINGS", VButton.Look.Secondary, OpenSettings, 140, 46, 16));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 125, 46, 16));
        col.AddChild(header);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        col.AddChild(scroll);
        var body = VBox(14 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        if (RawAccel) BuildRawAccel(body);
        else BuildStandard(body);
    }

    void BuildStandard(VBoxContainer body)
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
        AddRow(rows, "Current game sensitivity", Main.I.Sens.ToString("0.000", Inv), UiTheme.Good);
        AddRow(rows, "Mouse DPI", settings.Dpi > 0 ? settings.Dpi.ToString(Inv) : "Not set", UiTheme.Teal);
        AddRow(rows, "Physical mousepad",
            $"{settings.MousepadWidthCm:0.00} × {settings.MousepadHeightCm:0.00} cm", UiTheme.Text);
        AddRow(rows, "Playstyle", MousePlaystyle.Name(settings.MousePlaystyle), UiTheme.Text);
        AddRow(rows, "Usable search width", settings.SensFinderPadCm > 0
            ? $"{settings.SensFinderPadCm} cm" : $"{settings.MousepadWidthCm:0.##} cm (full width)", UiTheme.Text);
        AddRow(rows, "Protocol", settings.SensFinderShort ? "Short" : "Full", UiTheme.Text);
        AddRow(rows, "Micro-adjustment test", settings.SensFinderMicro ? "Enabled" : "Disabled",
            settings.SensFinderMicro ? UiTheme.Good : UiTheme.Dim);
        AddRow(rows, "Saved Standard tests", reports.Count.ToString(Inv), UiTheme.Accent);
        body.AddChild(overview);
        body.AddChild(Paragraph(L.T("This path optimizes the normal in-game sensitivity. Its settings, tested candidates and history are filtered to ModeKey = sensfinder. It does not parse or apply a Raw Accel curve."),
            UiTheme.Body, 14, UiTheme.Dim));
        var actions = HBox(10 * k);
        var start = Btn("START STANDARD SENS FINDER", VButton.Look.Primary,
            () => Main.I.StartMode(() => new SensFinderMode()), 300, 54, 18);
        start.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(start);
        actions.AddChild(Btn("STANDARD-ONLY HISTORY", VButton.Look.Secondary,
            Main.I.ShowStandardSensFinderHistory, 230, 54, 16));
        body.AddChild(actions);
    }

    void BuildRawAccel(VBoxContainer body)
    {
        float k = K;
        var settings = Main.I.Settings;
        var state = RawAccelSettingsService.Load(settings.RawAccelSettingsPath);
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
        AddRow(rows, "Profile file", state.Discovery.Found ? state.Discovery.Source : "Not detected",
            state.Discovery.Found ? UiTheme.Good : UiTheme.Warn);
        AddRow(rows, "Selected profile", selected?.Name ?? settings.RawAccelSelectedProfile ?? "Not selected",
            selected == null ? UiTheme.Warn : UiTheme.Teal);
        AddRow(rows, "Profile assignment", resolution.Source,
            selected == null ? UiTheme.Warn : UiTheme.Good);
        AddRow(rows, "Curve mode", selected == null ? "—" : selected.CombinedInput == true
            ? $"Whole / {selected.Horizontal.Mode}" : $"By Component · X {selected.Horizontal.Mode} / Y {selected.Vertical.Mode}", UiTheme.Text);
        AddRow(rows, "Current Base Sens", settings.RawAccelBaseSens > 0
            ? settings.RawAccelBaseSens.ToString("0.000", Inv) : Main.I.Sens.ToString("0.000", Inv), UiTheme.Good);
        AddRow(rows, "Reference DPI", settings.Dpi.ToString(Inv), UiTheme.Teal);
        AddRow(rows, "Physical mousepad",
            $"{settings.MousepadWidthCm:0.00} × {settings.MousepadHeightCm:0.00} cm", UiTheme.Text);
        AddRow(rows, "Playstyle", MousePlaystyle.Name(settings.MousePlaystyle), UiTheme.Text);
        AddRow(rows, "Usable Base Sens range width", settings.RawAccelSensFinderPadCm > 0
            ? $"{settings.RawAccelSensFinderPadCm} cm" : $"{settings.MousepadWidthCm:0.##} cm (full width)", UiTheme.Text);
        AddRow(rows, "Protocol", settings.RawAccelSensFinderShort ? "Short" : "Full", UiTheme.Text);
        AddRow(rows, "Micro-adjustment test", settings.RawAccelSensFinderMicro ? "Enabled" : "Disabled",
            settings.RawAccelSensFinderMicro ? UiTheme.Good : UiTheme.Dim);
        AddRow(rows, "Saved Raw Accel tests", reports.Count.ToString(Inv), UiTheme.Accent);
        body.AddChild(overview);
        body.AddChild(Paragraph(L.T("Raw Accel remains an external kernel-mode driver. ValTrainer reads a settings.json snapshot and uses theoretical curve multipliers only to explain performance. The game-observed mouse event is passed to the camera once; no Raw Accel curve is re-applied. The active kernel-driver profile is not programmatically verified."),
            UiTheme.Body, 14, UiTheme.Warn));
        var actions = HBox(10 * k);
        var start = Btn("START RAW ACCEL SENS FINDER", VButton.Look.Primary,
            () => Main.I.StartMode(() => new RawAccelSensFinderMode()), 320, 54, 18);
        start.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(start);
        actions.AddChild(Btn("BASE SENS HISTORY", VButton.Look.Secondary,
            Main.I.ShowRawAccelHistory, 210, 54, 16));
        body.AddChild(actions);

        // Synchronous calibration is deliberately independent from the Base Sens Finder above.
        var syncPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            settings.Dpi, Main.I.Sens, state, settings.RawAccelSelectedProfile,
            settings.MouseSensorDpiConfirmed);
        var syncHistory = RawAccelSyncSettingsHistory.LoadForReview();
        var syncRecommendation = RawAccelSyncSettingsHistory.Recommendation(syncHistory);
        var syncPanel = new VPanel
        {
            Title = "RAW ACCEL · SYNCHRONOUS SETTINGS FINDER",
            Caption = "FIXED GAME SENS 3.1818181818 · EXTERNAL DRIVER · READ-ONLY PROFILE",
            K = k,
        };
        var syncRows = VBox(0);
        syncPanel.AddChild(syncRows);
        AddRow(syncRows, "Finder preflight", syncPreflight.CanRun ? "READY" : "BLOCKED",
            syncPreflight.CanRun ? UiTheme.Good : UiTheme.Warn);
        AddRow(syncRows, "Fixed game sensitivity", RawAccelSynchronousSettingsFinder.FixedGameSensitivity.ToString("0.0000000000", Inv),
            Math.Abs(Main.I.Sens - RawAccelSynchronousSettingsFinder.FixedGameSensitivity) < 1e-6 ? UiTheme.Good : UiTheme.Warn);
        AddRow(syncRows, "Mouse Sensor DPI", settings.MouseSensorDpiConfirmed
            ? settings.Dpi.ToString(Inv) + " · confirmed"
            : settings.Dpi.ToString(Inv) + " · NOT CONFIRMED",
            settings.MouseSensorDpiConfirmed ? UiTheme.Teal : UiTheme.Warn);
        AddRow(syncRows, "Raw Accel DPI normalization", syncPreflight.Dpi.Normalization.ToString(),
            syncPreflight.Dpi.IsKnown ? UiTheme.Good : UiTheme.Warn);
        AddRow(syncRows, "Sync Speed bracket", syncPreflight.Dpi.Bracket is { } syncBracket
            ? $"{syncBracket.Minimum:0.###} – {syncBracket.Maximum:0.###} · {syncBracket.Unit} · Domain ×{syncPreflight.Dpi.DomainScale:0.###}"
            : "Unknown · resolve device DPI",
            syncPreflight.Dpi.Bracket != null ? UiTheme.Teal : UiTheme.Warn);
        AddRow(syncRows, "Output DPI / factor", syncPreflight.OutputDpi is { } syncOutput
            ? $"{syncOutput:0.###} / {(syncOutput / RawAccelSynchronousSettingsFinder.StandardOutputDpi):0.###}"
            : "Unknown",
            syncPreflight.OutputDpiIsStandard ? UiTheme.Good : UiTheme.Warn);
        AddRow(syncRows, "Saved Synchronous runs", syncHistory.Count.ToString(Inv), UiTheme.Accent);
        AddRow(syncRows, "Latest experiment status", syncRecommendation.Status, UiTheme.Text);
        body.AddChild(syncPanel);
        if (!settings.MouseSensorDpiConfirmed)
            body.AddChild(Paragraph(L.T("Confirm the actual hardware sensor DPI in Game Settings. ValTrainer's legacy default (800) is not treated as a hardware reading."), 
                UiTheme.Body, 13, UiTheme.Warn));
        if (syncPreflight.BlockingReasons.Count > 0)
            body.AddChild(Paragraph(L.T("Preflight blockers: " + string.Join(" · ", syncPreflight.BlockingReasons)),
                UiTheme.Body, 13, UiTheme.Warn));
        if (syncPreflight.Warnings.Count > 0)
            body.AddChild(Paragraph(L.T("Warnings: " + string.Join(" · ", syncPreflight.Warnings)),
                UiTheme.Body, 13, UiTheme.Dim));
        body.AddChild(Paragraph(L.T("This experiment changes no driver settings and never applies a Raw Accel curve to game input. You must edit the external profile yourself and manually confirm it; the app compares the imported settings snapshot but does not verify the active kernel driver. Press B to select a baseline, optionally cycle Tracking direction with V, then confirm with P. Run one exploratory session for every one-parameter candidate. In Synchronous History, register the pilot SD, practical MDE for each of six endpoints, family-wise alpha, target power, pilot source and rationale. This locks the candidate family, multiplicity, calculated fixed-N target and no-interim-look stopping rule. Register acquisition criteria and task priority. For powered target interactions register the OA72 plan and optionally include Tracking before creating any order. Then create the fixed-N counterbalanced screening order for each candidate and a separate matched holdout order for the provisional winner. Each scheduled session requires manual profile confirmation, an unscored warm-up and a minimum rest interval. Legacy unscheduled groups remain exploratory and cannot be retrofitted with a confirmatory power plan."),
            UiTheme.Body, 14, UiTheme.Warn));
        var syncActions = HBox(10 * k);
        var syncStart = Btn("START SYNCHRONOUS SETTINGS FINDER", VButton.Look.Primary,
            () => Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode()), 360, 54, 17);
        syncStart.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        syncActions.AddChild(syncStart);
        syncActions.AddChild(Btn("SYNCHRONOUS HISTORY", VButton.Look.Secondary,
            Main.I.ShowRawAccelSyncSettingsHistory, 230, 54, 16));
        body.AddChild(syncActions);
        body.AddChild(Btn("DIRECTIONAL LAB · X / Y STUDY", VButton.Look.Secondary,
            () => Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode(directionalStudy: true)), 360, 48, 16));
        body.AddChild(Paragraph(L.T("Use this separate experiment for By Component or directional settings. Both active axes must use Synchronous. Keep the input mode fixed and vary one parameter on one axis per group. History shows static estimates and stores these studies separately. Rotation and snapping can change movement direction. Verify the external profile manually."),
            UiTheme.Body, 13, UiTheme.Dim));
    }

    void AddRow(VBoxContainer rows, string label, string value, Color tint)
    {
        rows.AddChild(new InfoRow
        {
            K = K,
            H = 34,
            Label = L.N(label),
            Value = () => value,
            ValueColor = () => tint,
            Stripe = rows.GetChildCount() % 2 == 0,
        });
    }

    void OpenSettings()
    {
        SettingsScreen.StartPage = RawAccel ? SettingsScreen.Page.RawAccel : SettingsScreen.Page.Aim;
        Main.I.ShowSettings();
    }
}

using System.Globalization;
using Godot;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.UI;

/// <summary>Raw Accel + local Base Sens dashboard used by the main menu's right column.</summary>
public partial class MenuScreen
{
    static readonly CultureInfo RawDashInv = CultureInfo.InvariantCulture;

    void BuildRawAccelDashboard(VBoxContainer right)
    {
        float k = K;
        var nav = HBox(6 * k);
        nav.AddChild(Btn("SENS HISTORY", VButton.Look.Secondary, Main.I.ShowRawAccelHistory, 0, 40, 13));
        nav.AddChild(Btn("SETTINGS", VButton.Look.Secondary, Main.I.ShowSettings, 0, 40, 13));
        nav.AddChild(Btn("REFRESH", VButton.Look.Secondary, Rebuild, 0, 40, 13));
        right.AddChild(nav);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        right.AddChild(scroll);
        var body = VBox(10 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        BuildSensitivityCard(body, k);
        BuildRawAccelCard(body, k);
    }

    void BuildSensitivityCard(VBoxContainer parent, float k)
    {
        var card = new VPanel { Title = "CURRENT SENSITIVITY", Caption = "LOCAL BASE VALUES", K = k, Pad = 16 };
        parent.AddChild(card);
        var rows = VBox(0);
        card.AddChild(rows);

        var settings = Main.I.Settings;
        float manualSens = Main.I.Sens;
        float rawBaseSens = settings.RawAccelBaseSens >= SensInput.Min && settings.RawAccelBaseSens <= SensInput.Max
            ? settings.RawAccelBaseSens : manualSens;
        var inv = RawDashInv;

        AddDashboardRow(rows, "Raw Accel Base Sens in use", rawBaseSens.ToString("0.000", inv), UiTheme.Teal);
        AddDashboardRow(rows, "Manual trainer Base Sens", manualSens.ToString("0.000", inv), UiTheme.Text);
        AddDashboardRow(rows, "Configured mouse DPI", settings.Dpi.ToString(inv), UiTheme.Text);
        AddDashboardRow(rows, "Configured polling rate", settings.PollingHz > 0 ? settings.PollingHz.ToString(inv) + " Hz" : "Not set", UiTheme.Text);
        AddDashboardRow(rows, "Base eDPI", (rawBaseSens * settings.Dpi).ToString("0", inv), UiTheme.Teal);

        var note = Lbl("Base eDPI is Base Sens × configured DPI. Raw Accel changes the movement response as input speed changes, so one constant effective cm/360° is not shown.",
            UiTheme.Body, 12, UiTheme.Dim);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        parent.AddChild(note);
    }

    void BuildRawAccelCard(VBoxContainer parent, float k)
    {
        var state = RawAccelSettingsService.Load(Main.I.Settings.RawAccelSettingsPath);
        var card = new VPanel
        {
            Title = "RAW ACCEL",
            Caption = state.Discovery.Found ? "READ-ONLY PROFILE SNAPSHOT" : "NOT DETECTED",
            K = k,
            Pad = 16,
        };
        parent.AddChild(card);
        var rows = VBox(0);
        card.AddChild(rows);

        if (!state.Discovery.Found)
        {
            AddDashboardRow(rows, "Settings file", "Not detected", UiTheme.Warn);
            var missing = Lbl(state.Discovery.Detail, UiTheme.Body, 13, UiTheme.Dim);
            missing.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            parent.AddChild(missing);
            AddDashboardNote(parent, "Start the Raw Accel UI or use Settings → Raw Accel → IMPORT FILE. This dashboard never writes settings.json or changes driver assignments.", UiTheme.Warn);
            return;
        }

        string process = state.Discovery.ProcessId is { } pid
            ? L.F($"{state.Discovery.ProcessName} · PID {pid}")
            : L.N("Not detected");
        AddDashboardRow(rows, "Raw Accel version", state.FileVersion ?? "Unknown", state.ParseStatus == "error" ? UiTheme.Warn : UiTheme.Good);
        AddDashboardRow(rows, "Discovery source / UI process", $"{state.Discovery.Source} · {process}", UiTheme.Text);
        AddDashboardRow(rows, "settings.json", state.Discovery.SettingsPath ?? "—", UiTheme.Dim);
        AddDashboardRow(rows, "Profiles in file", state.Profiles.Count.ToString(RawDashInv), UiTheme.Text);

        if (state.ParseStatus == "error")
        {
            AddDashboardNote(parent, $"settings.json could not be parsed: {state.Error}", UiTheme.Warn);
            AddDashboardNote(parent, "The file is still read-only. Use Settings → Raw Accel to refresh or import another file.", UiTheme.Dim);
            return;
        }

        if (state.Profiles.Count == 0)
        {
            AddDashboardNote(parent, "The JSON file is valid but contains no Raw Accel profiles.", UiTheme.Warn);
            return;
        }

        int chosen = !string.IsNullOrWhiteSpace(Main.I.Settings.RawAccelSelectedProfile)
            ? state.Profiles.ToList().FindIndex(x => string.Equals(x.Name, Main.I.Settings.RawAccelSelectedProfile, StringComparison.Ordinal))
            : 0;
        var profile = state.Profiles[Math.Clamp(chosen, 0, state.Profiles.Count - 1)];
        AddDashboardRow(rows, "Displayed profile", profile.Name, UiTheme.Teal);
        AddDashboardRow(rows, "Input processing", profile.CombinedInput == true ? "Whole / combined"
            : profile.CombinedInput == false ? "By component" : "Unknown", UiTheme.Text);

        AddDashboardSection(parent, "OUTPUT / DPI RATIOS", UiTheme.Teal, k);
        var output = DashboardRows(parent, k);
        AddDashboardRow(output, "Output DPI", Num(profile.OutputDpi), UiTheme.Teal);
        AddDashboardRow(output, "Y / X output ratio", Num(profile.YxOutputDpiRatio), UiTheme.Teal);
        AddDashboardRow(output, "Left / right ratio", Num(profile.LrOutputDpiRatio), UiTheme.Teal);
        AddDashboardRow(output, "Up / down ratio", Num(profile.UdOutputDpiRatio), UiTheme.Teal);

        AddDashboardSection(parent, "INPUT DOMAIN", Color.Color8(135, 185, 255), k);
        var domain = DashboardRows(parent, k);
        AddDashboardRow(domain, "Domain X / Y", $"{Num(profile.DomainX)} / {Num(profile.DomainY)}", Color.Color8(135, 185, 255));
        AddDashboardRow(domain, "Range X / Y", $"{Num(profile.RangeX)} / {Num(profile.RangeY)}", Color.Color8(135, 185, 255));
        AddDashboardRow(domain, "Lp norm", Num(profile.LpNorm), Color.Color8(135, 185, 255));
        AddDashboardRow(domain, "Input speed cap", Num(profile.InputSpeedCap), Color.Color8(135, 185, 255));

        AddDashboardAxis(parent, "X AXIS", profile.Horizontal, UiTheme.Teal, k);
        AddDashboardAxis(parent, "Y AXIS", profile.Vertical, UiTheme.Warn, k);

        AddDashboardSection(parent, "FILTERING / DEFAULT DEVICE", UiTheme.Text, k);
        var advanced = DashboardRows(parent, k);
        AddDashboardRow(advanced, "Input / scale / output half-life",
            $"{Num(profile.InputHalfLifeMs)} / {Num(profile.ScaleHalfLifeMs)} / {Num(profile.OutputHalfLifeMs)} ms", UiTheme.Text);
        AddDashboardRow(advanced, "Rotation / angle snapping",
            $"{Num(profile.RotationDegrees)}° / {Num(profile.AngleSnappingDegrees)}°", UiTheme.Text);
        AddDashboardRow(advanced, "Default device disabled",
            Bool(state.DefaultDeviceDisabled, "Yes", "No"), state.DefaultDeviceDisabled == true ? UiTheme.Warn : UiTheme.Text);
        AddDashboardRow(advanced, "Constant time interval",
            Bool(state.DefaultConstantTimeInterval, "On", "Off"), UiTheme.Text);
        AddDashboardRow(advanced, "Default DPI / polling",
            $"{Num(state.DefaultDpi)} / {Num(state.DefaultPollingRateHz)} Hz", UiTheme.Text);

        if (state.Devices.Count > 0)
        {
            AddDashboardSection(parent, "DEVICE MAPPINGS", UiTheme.Text, k);
            var devices = DashboardRows(parent, k);
            for (int i = 0; i < state.Devices.Count; i++)
            {
                var device = state.Devices[i];
                AddDashboardRow(devices, $"Device {i + 1} · {device.Name ?? "Unnamed"}",
                    $"{device.ProfileName ?? "No profile"} · {(device.Disabled == true ? "Disabled" : device.Disabled == false ? "Enabled" : "Default")} · {Num(device.Dpi)} DPI · {Num(device.PollingRateHz)} Hz",
                    device.Disabled == true ? UiTheme.Warn : UiTheme.Text);
            }
        }

        AddDashboardNote(parent,
            "READ-ONLY SNAPSHOT · selecting a profile here does not assign it to a device. ValTrainer cannot verify which profile the Raw Accel kernel driver currently has active.",
            UiTheme.Warn);
    }

    void AddDashboardAxis(VBoxContainer parent, string title,
        RawAccelSettingsService.Axis axis, Color tint, float k)
    {
        AddDashboardSection(parent, title, tint, k);
        var rows = DashboardRows(parent, k);
        string mode = string.IsNullOrWhiteSpace(axis.Mode) ? "Unknown" : axis.Mode!;
        AddDashboardRow(rows, "Mode / processing", $"{mode} · {(axis.GainEnabled == true ? "Gain" : axis.GainEnabled == false ? "Velocity" : "—")}", tint);

        if (mode.Contains("sync", StringComparison.OrdinalIgnoreCase))
        {
            AddDashboardRow(rows, "Sync Speed", Num(axis.SyncSpeed), tint);
            AddDashboardRow(rows, "Motivity", Num(axis.Motivity), tint);
            AddDashboardRow(rows, "Gamma", Num(axis.Gamma), tint);
        }
        else if (mode.Contains("jump", StringComparison.OrdinalIgnoreCase))
        {
            AddDashboardRow(rows, "Jump input / output", $"{Num(axis.JumpInput)} / {Num(axis.JumpOutput)}", tint);
        }

        AddDashboardRow(rows, "Smooth / cap mode", $"{Num(axis.Smooth)} / {axis.CapMode ?? "—"}", tint);
        AddDashboardRow(rows, "Input / output offset", $"{Num(axis.InputOffset)} / {Num(axis.OutputOffset)}", tint);
        AddDashboardRow(rows, "Acceleration / decay", $"{Num(axis.Acceleration)} / {Num(axis.DecayRate)}", tint);
        AddDashboardRow(rows, "Classic exponent / scale", $"{Num(axis.ExponentClassic)} / {Num(axis.Scale)}", tint);
        AddDashboardRow(rows, "Power exponent / limit", $"{Num(axis.ExponentPower)} / {Num(axis.Limit)}", tint);
        AddDashboardRow(rows, "LUT points", axis.LutPointCount?.ToString(RawDashInv) ?? "—", tint);
    }

    VBoxContainer DashboardRows(VBoxContainer parent, float k)
    {
        var rows = VBox(0);
        rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        parent.AddChild(rows);
        return rows;
    }

    static void AddDashboardSection(VBoxContainer parent, string title, Color tint, float k)
    {
        var label = new Label
        {
            Text = L.T(title),
            LabelSettings = UiTheme.Label(UiTheme.HudWide, 13, k, tint),
            CustomMinimumSize = new Vector2(0, 28 * k),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        parent.AddChild(label);
    }

    static void AddDashboardRow(VBoxContainer parent, string label, string value, Color tint)
    {
        parent.AddChild(new InfoRow
        {
            K = 1f,
            H = 31,
            Label = L.N(label),
            Value = () => value,
            ValueColor = () => tint,
            Stripe = parent.GetChildCount() % 2 == 0,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        });
    }

    static void AddDashboardNote(VBoxContainer parent, string note, Color tint)
    {
        var label = new Label
        {
            Text = L.T(note),
            LabelSettings = UiTheme.Label(UiTheme.Body, 12, 1f, tint),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        parent.AddChild(label);
    }

    static string Num(double? value) =>
        value is { } v && double.IsFinite(v) ? v.ToString("0.###", RawDashInv) : "—";

    static string Bool(bool? value, string yes, string no) =>
        value == true ? yes : value == false ? no : "Not set";
}
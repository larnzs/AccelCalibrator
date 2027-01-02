using System.Globalization;
using System.IO;
using Godot;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.UI;

/// <summary>Separate history and recommendation view for Synchronous Settings Finder experiment groups.</summary>
public partial class RawAccelSyncSettingsHistoryScreen : ScreenBase
{
    internal bool Jump { get; init; }
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string FormatInterval(RawAccelSyncConfidenceInterval? value) =>
        value == null ? "Unavailable · fewer than 3 independent sessions or zero variance"
            : $"[{value.LowerBound:0.###}, {value.UpperBound:0.###}] · coverage {(value.ConfidenceLevel):P1} · m={value.SimultaneousComparisons} · n={value.IndependentSessions}";

    static string FormatRateInterval(RawAccelSyncConfidenceInterval? value) =>
        value == null ? "Unavailable · fewer than 3 independent sessions or zero variance"
            : $"[{value.LowerBound:P1}, {value.UpperBound:P1}] · coverage {(value.ConfidenceLevel):P1} · m={value.SimultaneousComparisons} · n={value.IndependentSessions}";

    static string FormatEffect(RawAccelSyncIndependentEffectSize? value) =>
        value == null ? "Unavailable · fewer than 3 sessions in both conditions"
            : $"Cohen's d={value.CohenD:0.###} · baseline n={value.BaselineSessions}, candidate n={value.CandidateSessions}";

    internal IReadOnlyList<RawAccelSyncSettingsRunRecord>? ReviewRecords { get; init; }
    string? selectedGroup;
    readonly HashSet<string> expanded = new(StringComparer.Ordinal);

    readonly Dictionary<string, Control> sections = new(StringComparer.Ordinal);
    readonly HashSet<string> visited = new(StringComparer.Ordinal);
    ScrollContainer? reportScroll;

    protected override void ResizeLayout()
    {
        // ScreenBase defers freeing the old tree until frame end. Copy drafts only
        // between matching editable forms during a resize, never on save or reload.
        var previous = sections.ToArray();
        int scrollTop = reportScroll?.ScrollVertical ?? 0;
        Rebuild();
        foreach (var (key, oldSection) in previous)
            if (sections.TryGetValue(key, out var section)) RestoreDraft(oldSection, section);
        reportScroll?.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, scrollTop);
    }

    static void RestoreDraft(Node before, Node after)
    {
        if (before.GetType() != after.GetType()) return;
        switch (before, after)
        {
            case (LineEdit { Editable: true } a, LineEdit { Editable: true } b) when a.PlaceholderText == b.PlaceholderText:
                b.Text = a.Text;
                return;
            case (TextEdit { Editable: true } a, TextEdit { Editable: true } b):
                b.Text = a.Text;
                return;
            case (OptionButton { Disabled: false } a, OptionButton { Disabled: false } b) when a.ItemCount == b.ItemCount:
                b.Select(a.Selected);
                return;
            case (CheckBox { Disabled: false } a, CheckBox { Disabled: false } b) when a.Text == b.Text:
                b.ButtonPressed = a.ButtonPressed;
                return;
        }
        if (before.GetChildCount() != after.GetChildCount()) return;
        for (int i = 0; i < before.GetChildCount(); i++)
            RestoreDraft(before.GetChild(i), after.GetChild(i));
    }

    Control Disclosure(string key, string title, Control section)
    {
        sections[key] = section;
        var box = VBox(6 * K);
        section.Visible = expanded.Contains(key);
        var toggle = new VButton
        {
            Kind = VButton.Look.Select, Align = HorizontalAlignment.Left,
            FontPx = 16, K = K, CustomMinimumSize = new Vector2(0, Math.Max(32, 44 * K)),
            TooltipText = title,
        };
        void UpdateTitle()
        {
            toggle.Label = (section.Visible ? "−   " : "+   ") + title;
            toggle.SetSelected(section.Visible);
        }
        toggle.Pressed += () =>
        {
            section.Visible = !section.Visible;
            if (section.Visible) expanded.Add(key);
            else expanded.Remove(key);
            UpdateTitle();
        };
        UpdateTitle();
        box.AddChild(toggle);
        box.AddChild(section);
        return box;
    }

    protected override void Build()
    {
        sections.Clear();
        reportScroll = null;
        float k = K;
        var root = Margins(VBox(14 * k), 44 * k, 26 * k, 44 * k, 28 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(14 * k);
        var heading = Heading(Jump?"JUMP RESEARCH HISTORY":"SYNCHRONOUS SETTINGS HISTORY",
            "BASELINE GROUPS · TASK METRICS · PARETO · INDEPENDENT HOLDOUT");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("BACK TO RAW ACCEL", VButton.Look.Secondary,
            Jump?Main.I.ShowJumpFinder:Main.I.ShowRawAccelSensFinder, 210, 46, 15));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 110, 46, 16));
        col.AddChild(header);

        var factorialPlans = RawAccelSyncFactorialInteraction.LoadAll().Where(p=>p.ExperimentContextId.StartsWith("directional-v3-jump-")==Jump).ToList();
        var allRecords = (ReviewRecords ?? RawAccelSyncSettingsHistory.LoadForReview())
            .Where(run=>(run.Profile?.IsJump==true)==Jump)
            .GroupBy(x => x.RunId, StringComparer.Ordinal)
            .Select(x => x.First()).ToList();
        var records = allRecords.Where(x => string.IsNullOrWhiteSpace(x.InteractionStudyId)).ToList();
        if (records.Count == 0 && factorialPlans.Count == 0)
        {
            col.AddChild(Paragraph(L.T("No research experiments have been saved. Start by activating the intended Raw Accel profile externally, then press B in the Finder to create the baseline for a calibration stage."),
                UiTheme.Body, 15, UiTheme.Dim));
            return;
        }

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        reportScroll = scroll;
        var picker = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill, FitToLongestItem = false, ClipText = true,
            CustomMinimumSize = new Vector2(0, Math.Max(32, 44 * k)),
        };
        col.AddChild(picker);
        col.AddChild(scroll);
        var pages = VBox(0);
        pages.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(pages);

        var groups = records.GroupBy(x => x.ExperimentGroupId, StringComparer.Ordinal)
            .OrderByDescending(g => g.Where(x => x.IsBaseline).Select(x => x.CreatedUtc).DefaultIfEmpty(DateTimeOffset.MinValue).Max())
            .ToArray();

        if (groups.Length == 0)
        {
            picker.Visible = false;
            pages.AddChild(Paragraph("No baseline groups are available for the saved interaction plans.",
                UiTheme.Body, 15, UiTheme.Dim));
            return;
        }
        int selectedIndex = Math.Max(0, Array.FindIndex(groups, g => g.Key == selectedGroup));
        selectedGroup = groups[selectedIndex].Key;
        visited.Add(selectedGroup);
        picker.Visible = groups.Length > 1;
        picker.ItemSelected += index =>
        {
            pages.GetChild<Control>(selectedIndex).Visible = false;
            selectedIndex = (int)index;
            selectedGroup = groups[selectedIndex].Key;
            var body = pages.GetChild<VBoxContainer>(selectedIndex);
            if (visited.Add(selectedGroup)) Populate(selectedIndex, body);
            body.Visible = true;
            scroll.ScrollVertical = 0;
        };

        // Only prepare reports for groups opened during this visit. Switching back
        // keeps their current fields, including any unregistered draft values.
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var baseline = group.Where(x => x.IsBaseline).MinBy(x => x.CreatedUtc);
            string date = (baseline ?? group.First()).CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
            picker.AddItem($"{date}   ·   {baseline?.ProfileName ?? "Unknown profile"}   ·   {group.Key[..Math.Min(8, group.Key.Length)]}");
            var page = VBox(10 * k);
            page.Visible = i == selectedIndex;
            pages.AddChild(page);
            if (visited.Contains(group.Key)) Populate(i, page);
        }
        picker.Select(selectedIndex);

        void Populate(int pageIndex, VBoxContainer body)
        {
            var group = groups[pageIndex];
            var groupRecords = group.OrderBy(x => x.CreatedUtc).ToArray();
            var baseline = groupRecords.FirstOrDefault(x => x.IsBaseline);
            var marginPolicy = RawAccelSyncSettingsHistory.LoadNonInferiorityMargins(group.Key);
            var powerPlan = RawAccelSyncSettingsHistory.LoadPowerPlan(group.Key);
            var crossFactorPowerPlan = RawAccelSyncCrossFactorPowerPlanning.Load(group.Key);
            bool isOa72Group = groupRecords.Any(x => x.IsBaseline
                && string.Equals(x.TargetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal));
            bool usesCurrentProtocol = groupRecords.Any(x => x.SchemaVersion >= 4
                || !string.IsNullOrWhiteSpace(x.OrderScheduleId));
            var recommendation = RawAccelSyncSettingsHistory.Recommendation(groupRecords, marginPolicy);
            var uncertaintyByCandidate = RawAccelSyncSettingsHistory.Uncertainty(groupRecords)
                .ToDictionary(x => x.CandidateId, StringComparer.Ordinal);
            var screeningSchedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(group.Key)
                .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
            int effectiveTargetSessions = powerPlan == null ? 0
                : crossFactorPowerPlan == null ? powerPlan.PlannedSessionsPerCondition
                : Math.Max(powerPlan.PlannedSessionsPerCondition, crossFactorPowerPlan.PlannedSessionsPerCondition);
            var screeningRecords = RawAccelSyncSettingsHistory.OrderScreeningRecords(groupRecords, group.Key);
            bool fixedNScreeningComplete = powerPlan != null
                && RawAccelSyncSettingsHistory.CompleteScreeningFamily(screeningSchedules, powerPlan, screeningRecords, effectiveTargetSessions)
                && screeningSchedules.All(x => crossFactorPowerPlan == null
                    ? string.IsNullOrWhiteSpace(x.CrossFactorPowerPlanId)
                    : string.Equals(x.CrossFactorPowerPlanId, crossFactorPowerPlan.PlanId, StringComparison.Ordinal));
            bool withholdScreeningOutcomes = (usesCurrentProtocol || powerPlan != null) && !fixedNScreeningComplete;
            // Preserve the preview cards for setup. Only committed screening slots
            // may supply outcomes once the complete comparison family is unblinded.
            var candidates = RawAccelSyncSettingsHistory.AggregateCandidates(
                fixedNScreeningComplete ? screeningRecords : groupRecords);
            string parameter = recommendation.Reasons.FirstOrDefault(x => x.StartsWith("Controlled parameter:", StringComparison.Ordinal))
                ?? "Parameter not identified yet";

            var stagePanel = new VPanel
            {
                Title = "EXPERIMENT · " + group.Key[..Math.Min(8, group.Key.Length)].ToUpperInvariant(),
                Caption = $"{baseline?.ProfileName ?? "Unknown profile"} · {parameter}",
                K = k,
            };
            var summary = VBox(0);
            stagePanel.AddChild(summary);
            AddRow(summary, "Recommendation status", recommendation.Status,
                recommendation.Status.Contains("non-inferiority established", StringComparison.OrdinalIgnoreCase) ? UiTheme.Good : UiTheme.Warn);
            AddRow(summary, "Baseline candidate", baseline?.CandidateId ?? "Missing",
                baseline == null ? UiTheme.Warn : UiTheme.Teal);
            AddRow(summary, "Preview / screening / holdout attempts",
                $"{groupRecords.Count(x => !x.IsHoldout && string.IsNullOrEmpty(x.OrderScheduleId))} / {groupRecords.Count(x => !x.IsHoldout && !string.IsNullOrEmpty(x.OrderScheduleId))} / {groupRecords.Count(x => x.IsHoldout)}", UiTheme.Text);
            if (screeningSchedules.Length > 0)
                AddRow(summary, "Committed screening · baseline / candidate",
                    $"{screeningRecords.Count(x => x.IsBaseline)} / {screeningRecords.Count(x => !x.IsBaseline)}", UiTheme.Text);
            AddRow(summary, "Uncertainty unit",
                "Independent sessions · not frames or trials within one run", UiTheme.Dim);
            AddRow(summary, "Pareto candidates", recommendation.ParetoCandidateIds.Count.ToString(Inv), UiTheme.Text);
            AddRow(summary, "Selected candidate", recommendation.CandidateId ?? "No unique winner",
                recommendation.CandidateId == null ? UiTheme.Warn : UiTheme.Good);
            AddRow(summary, "Confidence", recommendation.Confidence,
                recommendation.Confidence == "High" ? UiTheme.Good : UiTheme.Warn);
            if (fixedNScreeningComplete && baseline != null && recommendation.CandidateId is { } selectedId
                && recommendation.Status == "Holdout reviewed · non-inferiority established"
                && screeningRecords.FirstOrDefault(x => x.CandidateId == selectedId) is { } chosen
                && RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(baseline.Profile, chosen.Profile, out var testedName))
            {
                var before = RawAccelSynchronousSettingsFinder.NumericLevel(baseline.Profile, testedName);
                var after = RawAccelSynchronousSettingsFinder.NumericLevel(chosen.Profile, testedName);
                AddRow(summary, "Reviewed change", before.HasValue && after.HasValue
                    ? $"{testedName} · {before:G7} → {after:G7}" : $"{testedName} · see profile {selectedId}", UiTheme.Teal);
                var local = RawAccelSynchronousSettingsFinder.LocalAlternatives(
                    chosen.Profile, testedName, screeningRecords.Select(x => x.Profile));
                if (local.Count > 0)
                    summary.AddChild(Paragraph(L.T($"Optional next study for {testedName}. Start a new baseline at {after:G7} and compare with {string.Join(" or ", local.Select(x => x.ToString("G7", Inv)))}. These are untested midpoints inside the observed range. Register a fresh plan before collecting new data."),
                        UiTheme.Body, 13, UiTheme.Text));
            }
            foreach (string reason in recommendation.Reasons)
                summary.AddChild(Paragraph(L.T("· " + reason), UiTheme.Body, 13, UiTheme.Text));
            foreach (string tradeoff in recommendation.Tradeoffs)
                summary.AddChild(Paragraph(L.T("TRADE-OFF · " + tradeoff), UiTheme.Body, 13, UiTheme.Dim));
            body.AddChild(stagePanel);
            void Plan(string name, Control panel) =>
                body.AddChild(Disclosure(group.Key + "/" + name, name, panel));
            Plan("POWER & SAMPLE SIZE", BuildPowerPlanPanel(group.Key, groupRecords, records, k));
            if (isOa72Group)
                Plan("INTERACTION POWER", BuildCrossFactorPowerPlanPanel(group.Key, groupRecords, records, k));
            Plan("TASK PRIORITY", BuildTaskPriorityPolicyPanel(group.Key, groupRecords, k));
            Plan("STABLE ACQUISITION", BuildAcquisitionPolicyPanel(group.Key, groupRecords, k));
            Plan("HOLDOUT MARGINS", BuildNonInferiorityMarginsPanel(group.Key, groupRecords, marginPolicy, k));

            foreach (var candidate in candidates.OrderByDescending(x => x.ValidBlocks))
            {
                var candidateRecords = groupRecords.Where(x => x.CandidateId == candidate.CandidateId)
                    .OrderByDescending(x => x.CreatedUtc).ToArray();
                var validScreeningRecords = screeningRecords.Where(x => x.CandidateId == candidate.CandidateId
                    && x.Metrics.ValidBlocks > 0 && !withholdScreeningOutcomes).ToArray();
                var latest = validScreeningRecords.FirstOrDefault() ?? candidateRecords[0];
                var axis = latest.Profile.X;
                var candidateCaptures = validScreeningRecords
                    .SelectMany(x => x.TrialCaptures ?? Array.Empty<RawAccelSyncTrialCapture>())
                    .ToArray();
                var candidateStrata = RawAccelSyncTrialAnalyzer.SummarizeStrata(candidateCaptures);
                // Fitts endpoint distributions are per independent session; never pool trials across sessions.
                var candidateFittsSequences = validScreeningRecords.SelectMany(run =>
                    (run.FittsThroughput
                        ?? RawAccelSyncTrialAnalyzer.AnalyzeFittsSequences(run.TrialCaptures ?? Array.Empty<RawAccelSyncTrialCapture>()))
                    .Select(sequence => (Run: run, Sequence: sequence))).ToArray();
                bool isBaseline = candidateRecords.Any(x => x.IsBaseline);
                bool hasHoldout = candidateRecords.Any(x => x.IsHoldout);
                var card = new VPanel
                {
                    Title = (isBaseline ? "BASELINE · " : "CANDIDATE · ") + candidate.CandidateId,
                    Caption = $"{latest.ProfileName} · {candidateRecords.Length} run(s) · {(hasHoldout ? "HOLDOUT RECORDED" : "NO HOLDOUT")}",
                    K = k,
                };
                var rows = VBox(0);
                card.AddChild(rows);
                var snapshot = latest.Profile;
                rows.AddChild(RawAccelEditor.Create(this, Rebuild, snapshot));
                if (latest.ExperimentContextId?.StartsWith(RawAccelSynchronousSettingsFinderMode.DirectionalPrefix, StringComparison.Ordinal) == true)
                {
                    AddRow(rows, "Directional calibration", snapshot.Combined ? $"Combined · Lp {snapshot.LpNorm:0.###}" : "By Component", UiTheme.Teal);
                    AddRow(rows, "Domain X/Y · Range X/Y", $"{snapshot.DomainX:0.###}/{snapshot.DomainY:0.###} · {snapshot.RangeX:0.###}/{snapshot.RangeY:0.###}", UiTheme.Text);
                    AddRow(rows, "Cap · Rotation · Snap", $"{snapshot.InputSpeedCap:0.###} · {snapshot.RotationDegrees:0.###}° · {snapshot.SnapDegrees:0.###}°", UiTheme.Text);
                    AddRow(rows, "Output ratios Y/X · L/R · U/D", $"{snapshot.YxOutputDpiRatio:0.###} · {snapshot.LrOutputDpiRatio:0.###} · {snapshot.UdOutputDpiRatio:0.###}", UiTheme.Text);
                    if (!Jump && !snapshot.Combined)
                    {
                        var y = snapshot.Y;
                        AddRow(rows, "Y speed · Motivity · Gamma · Smooth", $"{y.SyncSpeed:0.###} · {y.Motivity:0.###} · {y.Gamma:0.###} · {y.Smooth:0.###} · Gain {(y.Gain ? "ON" : "OFF")}", UiTheme.Text);
                    }
                    if (!Jump && latest.DpiResolution.Bracket is { } xRange && RawAccelSynchronousSettingsFinder.VerticalBracket(
                            xRange, snapshot.DomainX, snapshot.DomainY) is { } yRange)
                        AddRow(rows, "Y reference before cap", $"{yRange.Minimum:0.###} – {yRange.Maximum:0.###}", UiTheme.Teal);
                    double reference = (baseline?.Profile ?? snapshot).ReferenceInputSpeed();
                    AddRow(rows, "Static speed probe · no smoothing", $"{reference:0.###} {latest.DpiResolution.Unit}", UiTheme.Dim);
                    string Probe(int heading) => snapshot.StaticDirectionalResponse(reference, heading).ToString("0.000×", Inv);
                    AddRow(rows, "Right / down / left / up", string.Join(" / ", new[] { 0, 90, 180, 270 }.Select(Probe)), UiTheme.Text);
                    AddRow(rows, "Down-right / down-left / up-left / up-right", string.Join(" / ", new[] { 45, 135, 225, 315 }.Select(Probe)), UiTheme.Text);
                }
                if(Jump)
                {
                    foreach(var description in JumpCalibration.Explain(snapshot))
                        rows.AddChild(Paragraph(description,UiTheme.Body,14,UiTheme.Teal));
                }
                else
                {
                AddRow(rows, snapshot.Combined ? "Gain" : "X Gain", axis.Gain ? "ON" : "OFF", axis.Gain ? UiTheme.Good : UiTheme.Text);
                AddRow(rows, "Motivity / Gamma", $"{axis.Motivity:0.###} / {axis.Gamma:0.###}", UiTheme.Text);
                AddRow(rows, "Sync Speed", axis.SyncSpeed.ToString("0.###", Inv), UiTheme.Teal);
                AddRow(rows, "Smooth", axis.Smooth.ToString("0.###", Inv), UiTheme.Text);
                }
                AddRow(rows, "Mouse Sensor DPI", latest.MouseSensorDpi.ToString(Inv), UiTheme.Text);
                AddRow(rows, "DPI normalization / Device DPI",
                    $"{latest.DpiResolution.Normalization} / {latest.DpiResolution.RawAccelDeviceDpi?.ToString("0.###", Inv) ?? "Unknown"}", UiTheme.Text);
                if(!Jump) AddRow(rows, "X reference bracket before cap", latest.DpiResolution.Bracket is { } bracket
                    ? $"{bracket.Minimum:0.###} – {bracket.Maximum:0.###} · Domain ×{latest.DpiResolution.DomainScale:0.###}" : "Unknown", UiTheme.Text);
                double displayX = Game.PlayerView.DisplaySens((float)latest.GameSensitivity, latest.SourceControls);
                AddRow(rows, latest.SourceControls ? "Source X / Y · HFOV" : "VALORANT X / Y · HFOV",
                    $"{displayX:0.######} / {displayX * latest.VerticalRatio:0.######} · {latest.HorizontalFov:0.##}°", UiTheme.Text);
                AddRow(rows, "Output DPI / factor",
                    $"{latest.Profile.OutputDpi:0.###} / {(latest.Profile.OutputDpi / RawAccelSynchronousSettingsFinder.StandardOutputDpi):0.###}", UiTheme.Text);
                AddRow(rows, "Mousepad / Playstyle",
                    $"{latest.MousepadWidthCm:0.##} × {latest.MousepadHeightCm:0.##} cm · {latest.Playstyle}", UiTheme.Text);
                AddRow(rows, "Game Polling / Raw Accel polling",
                    $"{latest.PollingHzConfigured} / {latest.RawAccelMatchedPollingRateHz?.ToString("0.###", Inv) ?? "—"} Hz", UiTheme.Text);
                AddRow(rows, "Default device time lock / clamp",
                    $"{latest.DefaultPollTimeLock?.ToString() ?? "unknown"} · {latest.DefaultMinimumTimeMs?.ToString("0.###", Inv) ?? "—"}–{latest.DefaultMaximumTimeMs?.ToString("0.###", Inv) ?? "—"} ms", UiTheme.Text);
                AddRow(rows, "Matched device time lock / clamp",
                    $"{latest.MatchedPollTimeLock?.ToString() ?? "unknown"} · {latest.MatchedMinimumTimeMs?.ToString("0.###", Inv) ?? "—"}–{latest.MatchedMaximumTimeMs?.ToString("0.###", Inv) ?? "—"} ms", UiTheme.Text);
                if (candidateRecords[0].Metrics.ValidBlocks == 0)
                {
                    AddRow(rows, "Last attempt", "Invalid · excluded from session counts", UiTheme.Warn);
                    foreach (string reason in new[] { candidateRecords[0].TargetDesignValidationStatus, candidateRecords[0].TrackingCrossFactorValidationStatus })
                        if (!string.IsNullOrWhiteSpace(reason))
                            rows.AddChild(Paragraph(L.T(reason), UiTheme.Body, 12, UiTheme.Dim));
                }
                AddRow(rows, "Tracking direction", latest.TrackingDirection == RawAccelTrackingDirection.BothAxes
                    ? "Horizontal + vertical" : latest.TrackingDirection.ToString(), UiTheme.Teal);
                var axisRun = withholdScreeningOutcomes
                    ? candidateRecords.FirstOrDefault(r => string.IsNullOrEmpty(r.OrderScheduleId) && !r.IsHoldout
                        && string.IsNullOrEmpty(r.InteractionStudyId) && r.Metrics.ValidBlocks > 0)
                    : validScreeningRecords.OrderByDescending(r => r.CreatedUtc).FirstOrDefault();
                if (axisRun?.AxisErrors is { Count: > 0 } errors)
                {
                    AddRow(rows, "X / Y error · target radii", withholdScreeningOutcomes
                        ? "Exploratory preview only" : "Latest valid screening session", UiTheme.Dim);
                    foreach (var error in errors)
                        AddRow(rows, error.Task + " RMS", $"X {error.XRms:0.###} R · Y {error.YRms:0.###} R", UiTheme.Teal);
                }
                AddRow(rows, "Trial sequence seed",
                    latest.TrialSeed.ToString(Inv), UiTheme.Text);
                if (withholdScreeningOutcomes)
                {
                    rows.AddChild(Paragraph(
                        L.T(powerPlan == null
                            ? "Screening outcome summaries are withheld until a valid power/stopping plan is registered for this current-protocol group."
                            : "No interim efficacy look: screening metrics, confidence intervals and effect sizes are withheld until every pre-registered candidate reaches the fixed-N target."),
                        UiTheme.Body, 13, UiTheme.Warn));
                }
                else
                {
                if (validScreeningRecords.Length > 0)
                    foreach (var finding in Jump?JumpCalibration.Diagnose(candidate):RawAccelSynchronousSettingsFinder.Diagnose(candidate))
                    {
                        AddRow(rows, "Screening hypothesis", finding.Pattern, UiTheme.Teal);
                        rows.AddChild(Paragraph(L.T(string.Join(" ", finding.PlausibleCauses)), UiTheme.Body, 12, UiTheme.Dim));
                        rows.AddChild(Paragraph(L.T(finding.DiscriminatingNextTest), UiTheme.Body, 12, UiTheme.Text));
                    }
                AddRow(rows, "Flick hit / overshoot / underreach",
                    $"{candidate.FlickHitRate?.ToString("P1", Inv) ?? "—"} / {candidate.FlickOvershootRate?.ToString("P1", Inv) ?? "—"} / {candidate.FlickUnderreachRate?.ToString("P1", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Flick first entry / movement onset",
                    $"{candidate.FlickFirstEntryTimeMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.FlickMovementOnsetLatencyMs?.ToString("0.0 ms", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Flick onset → first entry / entry → click",
                    $"{candidate.FlickMovementToFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.FlickFirstEntryToClickMs?.ToString("0.0 ms", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Flick on-target dwell / P95 normalized error",
                    $"{candidate.FlickOnTargetDwellBeforeClickMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.FlickP95NormalizedError?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Flick spawn-to-click median",
                    candidate.MedianFlickSpawnToClickMs?.ToString("0.0 ms", Inv) ?? "—", UiTheme.Text);
                AddRow(rows, "Stable flick acquisition · 80 ms dwell",
                    candidate.MedianFlickStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—", UiTheme.Text);
                AddRow(rows, "Stable acquisition rate",
                    candidate.FlickStableAcquisitionRate is { } stableRate ? stableRate.ToString("P1", Inv) : "—", UiTheme.Text);
                AddRow(rows, "Micro hit / endpoint error",
                    $"{candidate.MicroHitRate?.ToString("P1", Inv) ?? "—"} / {candidate.MedianMicroEndpointErrorRadii?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Micro corrections / path efficiency",
                    $"{candidate.MicroCorrectionCount?.ToString("0.00", Inv) ?? "—"} / {candidate.MicroPathEfficiency?.ToString("P1", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Micro first entry / onset → entry",
                    $"{candidate.MicroFirstEntryTimeMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.MicroMovementToFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Micro entry → click / cross-track miss",
                    $"{candidate.MicroFirstEntryToClickMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.MicroCrossTrackMissRadii?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Micro stable acquisition / rate",
                    $"{candidate.MedianMicroStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.MicroStableAcquisitionRate?.ToString("P1", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Micro first entry → stable",
                    candidate.MicroFirstEntryToStableMs?.ToString("0.0 ms", Inv) ?? "—", UiTheme.Text);
                AddRow(rows, "Tracking mean / P95 normalized error",
                    $"{candidate.TrackingMeanNormalizedError?.ToString("0.000 R", Inv) ?? "—"} / {candidate.TrackingP95NormalizedError?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking error / jitter RMS",
                    $"{candidate.TrackingNormalizedErrorRms?.ToString("0.000 R", Inv) ?? "—"} / {candidate.TrackingJitterRms?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking jitter degrees / P95 radii",
                    $"{candidate.TrackingJitterRmsDegrees?.ToString("0.000°", Inv) ?? "—"} / {candidate.TrackingJitterP95Radii?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking dominant jitter frequency",
                    candidate.TrackingDominantJitterFrequencyHz?.ToString("0.00 Hz", Inv) ?? "Unavailable", UiTheme.Text);
                AddRow(rows, "Tracking reversal lag / lead",
                    $"{candidate.TrackingReversalLagMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.TrackingReversalLeadMs?.ToString("0.0 ms", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking first entry / stable acquisition",
                    $"{candidate.TrackingFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.TrackingStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking first entry → stable / stable rate",
                    $"{candidate.TrackingFirstEntryToStableMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.TrackingStableAcquisitionRate?.ToString("P1", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Tracking stable reacquisition / count",
                    $"{candidate.TrackingStableReacquisitionMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.TrackingStableReacquisitionCount.ToString(Inv)}", UiTheme.Text);
                AddRow(rows, "Tracking exits / re-entries / reversals",
                    $"{candidate.TrackingTargetExitCount.ToString(Inv)} / {candidate.TrackingTargetReentryCount.ToString(Inv)} / {candidate.TrackingTargetReversalCount.ToString(Inv)}", UiTheme.Text);
                AddRow(rows, "Tracking first re-entry latency / Fitts throughput",
                    $"{candidate.TrackingReacquisitionMs?.ToString("0.0 ms", Inv) ?? "—"} / {candidate.FittsMeanThroughputBitsPerSecond?.ToString("0.00 bits/s", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Fitts valid sequence count",
                    candidate.FittsSequenceCount.ToString(Inv), UiTheme.Text);
                AddRow(rows, "Saved trajectory payload · latest run",
                    $"{latest.TrialCaptures?.Count ?? 0} discrete trials · {latest.TrialCaptures?.Sum(x => x.ReviewSampleCount) ?? 0} frame samples · {latest.TrackingAnalysis?.Geometry.ValidSampleCount ?? 0} tracking samples", UiTheme.Text);
                AddRow(rows, "Pooled descriptive screening trajectory payload (not independent n)",
                    $"{candidateCaptures.Length} discrete trials · {candidateCaptures.Sum(x => x.ReviewSampleCount)} frame samples across {validScreeningRecords.Length} valid sessions",
                    UiTheme.Text);
                foreach (var stratum in candidateStrata.OrderBy(x => x.Task, StringComparer.Ordinal)
                             .ThenBy(x => x.SummaryDimension, StringComparer.Ordinal)
                             .ThenBy(x => x.SummaryValue, StringComparer.Ordinal))
                {
                    AddRow(rows, $"{stratum.Task} · {stratum.SummaryDimension}: {stratum.SummaryValue}",
                        $"{stratum.Trials} trials · hit {stratum.HitRate?.ToString("P0", Inv) ?? "—"} · median/P95 ρ {stratum.MedianNormalizedError?.ToString("0.00", Inv) ?? "—"}/{stratum.P95NormalizedError?.ToString("0.00", Inv) ?? "—"} · entry {stratum.MedianFirstEntryMs?.ToString("0", Inv) ?? "—"} ms · stable {stratum.MedianStableAcquisitionMs?.ToString("0", Inv) ?? "—"} ms",
                        UiTheme.Dim);
                }
                foreach (var entry in candidateFittsSequences)
                {
                    var sequence = entry.Sequence;
                    string sessionLabel = entry.Run.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv);
                    AddRow(rows, $"Fitts · {sequence.Task} · {sequence.StratumKey} · {sessionLabel}",
                        $"n={sequence.SuccessfulSelections} · Aₑ={sequence.EffectiveAmplitudeDeg:0.00}° · Wₑ={sequence.EffectiveTargetWidthDeg:0.00}° · IDₑ={sequence.EffectiveIndexOfDifficultyBits:0.00} · MT={sequence.MeanMovementTimeMs:0.0} ms · TP={sequence.ThroughputBitsPerSecond:0.00} bits/s · one session",
                        UiTheme.Teal);
                }
                AddRow(rows, "Tracking spectrum quality",
                    latest.TrackingAnalysis?.SpectrumStatus ?? "Unavailable",
                    latest.TrackingAnalysis?.SpectrumValid == true ? UiTheme.Good : UiTheme.Dim);

                var experienceEntries = validScreeningRecords
                    .SelectMany(run => (run.HumanFeedback ?? Array.Empty<RawAccelSyncTaskExperience>())
                        .Select(feedback => (RunId: run.RunId, Feedback: feedback)))
                    .ToArray();
                foreach (string task in RawAccelSyncTaskExperienceValidation.RequiredTasks)
                {
                    var taskEntries = experienceEntries
                        .Where(x => string.Equals(x.Feedback.Task, task, StringComparison.Ordinal))
                        .ToArray();
                    if (taskEntries.Length == 0)
                    {
                        AddRow(rows, $"Player report · {task}",
                            "Not captured in the available historical sessions", UiTheme.Dim);
                        continue;
                    }

                    int independentSessions = taskEntries.Select(x => x.RunId).Distinct(StringComparer.Ordinal).Count();
                    double meanControl = taskEntries.Average(x => (double)x.Feedback.ControlQuality);
                    double meanSmoothness = taskEntries.Average(x => (double)x.Feedback.Smoothness);
                    double meanConfidence = taskEntries.Average(x => (double)x.Feedback.Confidence);
                    double meanEffort = taskEntries.Average(x => (double)x.Feedback.Effort);
                    double meanFatigue = taskEntries.Average(x => (double)x.Feedback.Fatigue);
                    int interruptedSessions = taskEntries.Where(x => x.Feedback.Interrupted)
                        .Select(x => x.RunId).Distinct(StringComparer.Ordinal).Count();
                    double meanRestSeconds = taskEntries.Average(x => x.Feedback.RestDurationSeconds);
                    AddRow(rows, $"Player report · {task} · 1–7",
                        $"n={independentSessions} sessions · control {meanControl:0.0} · smoothness {meanSmoothness:0.0} · confidence {meanConfidence:0.0} · effort {meanEffort:0.0} · fatigue {meanFatigue:0.0} · interrupted {interruptedSessions} · mean rest {meanRestSeconds:0.0}s",
                        UiTheme.Teal);
                }
                rows.AddChild(Paragraph(L.T(
                    "Player ratings are subjective secondary outcomes reported after each task block. Higher control, smoothness and confidence are favorable; lower effort and fatigue are favorable. They are descriptive only and are not inferred from aim telemetry, pooled into objective metrics, or used in power/CI calculations."),
                    UiTheme.Body, 11, UiTheme.Dim));
                }
                AddRow(rows, "Raw input interpretation",
                    "Game-observed target-relative trajectory · separate from consented Raw Accel Original Input", UiTheme.Dim);
                var originalInput = latest.OriginalInput;
                if (originalInput == null)
                {
                    AddRow(rows, "Raw Accel Original Input",
                        "Not captured by this history record · consent is off by default", UiTheme.Dim);
                }
                else
                {
                    AddRow(rows, "Raw Accel Original Input",
                        $"{originalInput.Status} · consent {originalInput.ConsentStatus} · trusted {originalInput.TrustedPackets}/{originalInput.CandidatePackets} candidates · rejected {originalInput.RejectedPackets}",
                        originalInput.TrustedPackets > 0 ? UiTheme.Good : UiTheme.Warn);
                    AddRow(rows, "Original Input timing confidence",
                        $"{originalInput.TimingConfidence} · sources: {(originalInput.TimingSources.Length == 0 ? "none" : string.Join(", ", originalInput.TimingSources))}",
                        originalInput.TimingConfidence.Contains("low", StringComparison.OrdinalIgnoreCase)
                            ? UiTheme.Warn : originalInput.TimingConfidence == "unavailable" ? UiTheme.Dim : UiTheme.Teal);
                    AddRow(rows, "Original Input integrity",
                        $"dropped {originalInput.DroppedRawInputPackets} · callback/read errors {originalInput.CaptureCallbackErrors}/{originalInput.CaptureReadErrors} · non-monotonic {originalInput.NonMonotonicTimestamps} · invalid dt {originalInput.InvalidIntervals} · long gaps {originalInput.LongInterarrivalGaps} · clamped {originalInput.ClampedIntervals}",
                        originalInput.DroppedRawInputPackets + originalInput.CaptureCallbackErrors
                            + originalInput.CaptureReadErrors + originalInput.NonMonotonicTimestamps
                            + originalInput.InvalidIntervals + originalInput.LongInterarrivalGaps > 0
                            ? UiTheme.Warn : UiTheme.Text);
                    foreach (var deviceInput in originalInput.Devices)
                    {
                        string deviceLabel = !string.IsNullOrWhiteSpace(deviceInput.DeviceName)
                            ? deviceInput.DeviceName!
                            : deviceInput.ProfileName ?? deviceInput.DevicePath;
                        var speed = deviceInput.Speed;
                        AddRow(rows, $"Original speed · {deviceLabel}",
                            speed.Available
                                ? $"n={speed.Samples} · P10/P50/P90/P99 {speed.P10:0.###}/{speed.P50:0.###}/{speed.P90:0.###}/{speed.P99:0.###} · {speed.Unit}"
                                : speed.Status,
                            speed.Available ? UiTheme.Teal : UiTheme.Dim);
                        AddRow(rows, $"Curve exposure · {deviceLabel}",
                            deviceInput.CurveExposure.Available
                                ? $"{deviceInput.CurveExposure.Mode} · low {deviceInput.CurveExposure.LowPlateauPercent:0.0}% / transition {deviceInput.CurveExposure.TransitionPercent:0.0}% / high {deviceInput.CurveExposure.HighPlateauPercent:0.0}% · {deviceInput.CurveExposure.ExposureMilliseconds:0.###} ms"
                                : deviceInput.CurveExposure.Status,
                            deviceInput.CurveExposure.Available ? UiTheme.Teal : UiTheme.Dim);
                        foreach (var taskInput in deviceInput.Tasks)
                        {
                            var taskSpeed = taskInput.Speed;
                            AddRow(rows, $"{taskInput.Task} · Original speed P10/P50/P90",
                                taskSpeed.Available
                                    ? $"{taskSpeed.P10:0.###}/{taskSpeed.P50:0.###}/{taskSpeed.P90:0.###} {taskSpeed.Unit} · n={taskSpeed.Samples}"
                                    : taskSpeed.Status,
                                taskSpeed.Available ? UiTheme.Text : UiTheme.Dim);
                            AddRow(rows, $"{taskInput.Task} · Curve exposure",
                                taskInput.CurveExposure.Available
                                    ? $"low {taskInput.CurveExposure.LowPlateauPercent:0.0}% / transition {taskInput.CurveExposure.TransitionPercent:0.0}% / high {taskInput.CurveExposure.HighPlateauPercent:0.0}% · {taskInput.CurveExposure.ExposureMilliseconds:0.###} ms"
                                    : taskInput.CurveExposure.Status,
                                taskInput.CurveExposure.Available ? UiTheme.Text : UiTheme.Dim);
                        }
                    }
                    rows.AddChild(Paragraph(L.T(
                        "Original Input is Raw Accel's setExtraInfo signed count pair, retained only after per-session opt-in and device/config validation. It is not a USB/HID report. Auto timing uses WM_INPUT inter-arrival estimates; settings.json is not proof of the live kernel-driver state."),
                        UiTheme.Body, 11, UiTheme.Dim));
                }
                AddRow(rows, "Independent runs / valid samples",
                    $"{candidate.ValidBlocks} / {candidate.DroppedSamples}", UiTheme.Text);

                if (uncertaintyByCandidate.TryGetValue(candidate.CandidateId, out var uncertainty))
                {
                    if (isBaseline && powerPlan != null)
                    {
                        AddRow(rows, "Shared baseline reference",
                            "Used in every candidate contrast; not counted as an additional candidate hypothesis.", UiTheme.Dim);
                    }
                        else
                    {
                        string intervalLabel = powerPlan != null ? "family-wise interval" : "nominal 95% CI · legacy";
                        AddRow(rows, $"Flick hit rate · {intervalLabel}", FormatRateInterval(uncertainty.FlickHitRate95), UiTheme.Text);
                        AddRow(rows, $"Micro hit rate · {intervalLabel}", FormatRateInterval(uncertainty.MicroHitRate95), UiTheme.Text);
                        AddRow(rows, $"Flick overshoot · {intervalLabel}", FormatRateInterval(uncertainty.FlickOvershootRate95), UiTheme.Text);
                        AddRow(rows, $"Flick underreach · {intervalLabel}", FormatRateInterval(uncertainty.FlickUnderreachRate95), UiTheme.Text);
                        AddRow(rows, $"Micro endpoint error · {intervalLabel}", FormatInterval(uncertainty.MicroEndpointError95), UiTheme.Text);
                        AddRow(rows, $"Tracking error · {intervalLabel}", FormatInterval(uncertainty.TrackingError95), UiTheme.Text);
                        AddRow(rows, "Flick hit effect vs baseline", FormatEffect(uncertainty.FlickHitRateEffectVsBaseline), UiTheme.Text);
                        AddRow(rows, "Micro hit effect vs baseline", FormatEffect(uncertainty.MicroHitRateEffectVsBaseline), UiTheme.Text);
                        AddRow(rows, "Tracking error effect vs baseline", FormatEffect(uncertainty.TrackingErrorEffectVsBaseline), UiTheme.Text);
                    }
                }
                else
                {
                    string uncertaintyStatus = powerPlan != null
                        ? "Withheld until every pre-registered fixed-N screening schedule is complete; no interim efficacy look."
                        : usesCurrentProtocol
                            ? "Withheld until a valid power/stopping plan is registered. Existing previews remain exploratory."
                            : "Unavailable · fewer than 3 independent sessions";
                    AddRow(rows, "Statistical uncertainty", uncertaintyStatus, UiTheme.Dim);
                }

                void ShowCurve(RawAccelSyncAxis active, string label, double range)
                {
                    if (!active.Enabled)
                    {
                        AddRow(rows, label + " curve", "No acceleration", UiTheme.Dim);
                        return;
                    }
                    var curve = RawAccelSynchronousSettingsFinder.SummarizeCurve(active, active.ReferenceSpeed, range);
                    AddRow(rows, label + " static 10–90% transition speed",
                        curve.TransitionStartSpeed is { } lo && curve.TransitionEndSpeed is { } hi
                            ? $"{lo:0.###} – {hi:0.###}" : "Not resolved", UiTheme.Text);
                    AddRow(rows, label + " transition width ratio", curve.TransitionWidthRatio?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                    AddRow(rows, label + " steepest transition speed", curve.SteepestTransitionSpeed?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                    AddRow(rows, label + " maximum response elasticity", curve.MaximumResponseElasticity?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                }
                ShowCurve(axis, "X", snapshot.RangeX);
                ShowCurve(snapshot.Y, "Y", snapshot.RangeY);
                string candidateKey = group.Key + "/" + candidate.CandidateId;
                if (!isBaseline)
                    body.AddChild(Disclosure(candidateKey + "/order", "SESSION ORDER  ·  " + candidate.CandidateId,
                        BuildProfileOrderSchedulePanel(group.Key, groupRecords, candidate.CandidateId, k)));
                body.AddChild(Disclosure(candidateKey + "/metrics", card.Title + "  ·  METRICS", card));
                if (!withholdScreeningOutcomes && string.Equals(latest.TargetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal))
                    body.AddChild(Disclosure(candidateKey + "/targets", "TARGET INTERACTIONS  ·  " + candidate.CandidateId, BuildCrossFactorAnalysisPanel(
                        screeningRecords, candidate.CandidateId, crossFactorPowerPlan, powerPlan?.FamilywiseAlpha, effectiveTargetSessions, k)));
                if (!withholdScreeningOutcomes && string.Equals(latest.TrackingCrossFactorDesignId,
                    RawAccelSyncTrackingCrossFactorDesign.DesignId, StringComparison.Ordinal))
                    body.AddChild(Disclosure(candidateKey + "/tracking", "TRACKING INTERACTIONS  ·  " + candidate.CandidateId,
                        BuildTrackingCrossFactorPanel(validScreeningRecords, crossFactorPowerPlan?.SchemaVersion == 2, k)));
            }

            if (baseline != null && baseline.Metrics.ValidBlocks > 0 && baseline.DriverProfileManuallyConfirmed)
                Plan("LOCAL 2×2 STUDY", BuildFactorialInteractionPanel(baseline, allRecords, k));
        }
    }

    Control BuildCrossFactorAnalysisPanel(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        string candidateId,
        RawAccelSyncCrossFactorPowerPlan? powerPlan,
        double? primaryFamilywiseAlpha,
        int effectiveTargetSessions,
        float k)
    {
        var panel = new VPanel
        {
            Title = "15.7 · CROSS-FACTOR TARGET INTERACTIONS",
            Caption = "OA72 · 72 FLICK + 72 MICRO ROWS · SIX PAIRWISE FACTOR FAMILIES",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);

        var candidateRecords = groupRecords.Where(x => string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal)).ToArray();
        double? familywiseAlpha = powerPlan?.FamilywiseAlpha ?? primaryFamilywiseAlpha;
        var summaries = RawAccelSyncCrossFactorDesign.Analyze(candidateRecords, familywiseAlpha);
        var confirmatoryComparisons = powerPlan == null
            ? Array.Empty<RawAccelSyncCrossFactorPowerComparison>()
            : RawAccelSyncCrossFactorPowerPlanning.Compare(groupRecords, powerPlan, candidateId, effectiveTargetSessions).ToArray();
        int independentSessions = candidateRecords
            .Where(x => !x.IsHoldout && x.Metrics.ValidBlocks > 0
                && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                && string.Equals(x.OrderStage, RawAccelSyncProfileOrder.StageScreening, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(x.InteractionStudyId)
                && string.Equals(x.TargetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal))
            .Select(x => x.RunId).Distinct(StringComparer.Ordinal).Count();
        AddRow(body, "Design validation",
            $"{RawAccelSyncCrossFactorDesign.DesignId} · {RawAccelSyncCrossFactorDesign.RowsPerTask} unique rows per discrete task",
            UiTheme.Teal);
        AddRow(body, "Independent screening sessions",
            independentSessions.ToString(Inv), UiTheme.Text);
        AddRow(body, "Pairwise family",
            $"6 factor pairs · {(familywiseAlpha is { } alpha ? $"registered α={alpha:0.####}" : "no registered alpha")}",
            familywiseAlpha.HasValue ? UiTheme.Text : UiTheme.Warn);
        AddRow(body, "Interaction Power/MDE",
            powerPlan == null ? "NOT REGISTERED · exploratory only"
                : $"LOCKED · {powerPlan.SimultaneousHypotheses} hypotheses · N={powerPlan.PlannedSessionsPerCondition}/condition",
            powerPlan == null ? UiTheme.Warn : UiTheme.Good);

        if (summaries.Count == 0)
        {
            body.AddChild(Paragraph(L.T("No complete, valid OA72 screening sessions are available yet. Each independent run must pass all 72 Flick and 72 Micro row checks before it contributes."),
                UiTheme.Body, 12, UiTheme.Dim));
        }
        else
        {
            foreach (var metricGroup in summaries.GroupBy(x => (x.Task, x.MetricKey)))
            {
                var first = metricGroup.First();
                body.AddChild(Paragraph(L.T($"{first.Task} · {first.MetricLabel} ({first.Unit})"),
                    UiTheme.Body, 13, UiTheme.Teal));
                foreach (var item in metricGroup)
                {
                    string rms = item.MeanInteractionRms?.ToString("0.0000", Inv) ?? "—";
                    string max = item.MeanMaximumAbsoluteInteraction?.ToString("0.0000", Inv) ?? "—";
                    string ci = item.InteractionRmsInterval is { } interval
                        ? $"adjusted CI [{interval.LowerBound:0.0000}, {interval.UpperBound:0.0000}] · n={interval.IndependentSessions}"
                        : "CI unavailable · need ≥3 independent sessions, non-zero variance and registered α";
                    AddRow(body, $"{item.FactorA} × {item.FactorB} · n={item.ValidSessions}",
                        $"interaction RMS {rms} · mean max |effect| {max} · {ci}",
                        item.InteractionRmsInterval != null ? UiTheme.Text : UiTheme.Dim);
                }
            }
        }

        if (powerPlan != null)
        {
            body.AddChild(Paragraph(L.T("POWERED CONTRASTS · candidate minus baseline change in the mean session-level interaction RMS. The adjusted Welch interval is compared with the pre-registered ±MDE band. “Within MDE” requires the entire interval to lie inside that band; overlap is inconclusive. This analysis does not rank or automatically select Raw Accel profiles."),
                UiTheme.Body, 11, UiTheme.Text));
            foreach (var group in confirmatoryComparisons.GroupBy(x => (x.Task, x.Metric)))
            {
                var first = group.First();
                body.AddChild(Paragraph(L.T($"{first.Task} · {first.Metric} · {first.Unit}"),
                    UiTheme.Body, 12, UiTheme.Teal));
                foreach (var item in group)
                {
                    string interval = item.Estimate is { } estimate && item.LowerBound is { } lower && item.UpperBound is { } upper
                        ? $"Δ {estimate:+0.0000;-0.0000;0.0000} [{lower:+0.0000;-0.0000;0.0000}, {upper:+0.0000;-0.0000;0.0000}] · MDE ±{item.Mde:0.0000} · n={item.BaselineSessions}/{item.CandidateSessions}"
                        : $"CI unavailable · n={item.BaselineSessions}/{item.CandidateSessions} · MDE ±{item.Mde:0.0000}";
                    AddRow(body, $"{item.FactorA} × {item.FactorB}", interval + " · " + item.Status,
                        item.Status.StartsWith("PRACTICALLY RESOLVED", StringComparison.Ordinal) ? UiTheme.Good
                            : item.Status.StartsWith("WITHIN MDE", StringComparison.Ordinal) ? UiTheme.Text : UiTheme.Warn);
                }
            }
        }
        else
        {
            body.AddChild(Paragraph(L.T(
                "Each row estimates the RMS of the two-factor interaction residuals after subtracting both marginal main effects, calculated separately within each independent session. The interval is across independent scheduled-screening session-level RMS summaries, with Bonferroni adjustment over the six pairwise factor families for each task/metric. It is not a confidence interval for each model coefficient. Without the separate 30-endpoint Power/MDE plan, these are exploratory diagnostics only; no pass/fail, practical-resolution or profile-selection claim is allowed. Preview runs, holdout runs, trials and frames are not counted as independent n. Three- and four-factor interactions are not estimated; Tracking remains a separate continuous task."),
                UiTheme.Body, 11, UiTheme.Dim));
        }
        return panel;
    }

    Control BuildTrackingCrossFactorPanel(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> candidateRecords,
        bool trackingRegistered,
        float k)
    {
        var panel = new VPanel
        {
            Title = "15.8 · CONTINUOUS TRACKING CROSS-FACTOR DESIGN",
            Caption = "27 CONDITIONS · WORLD DISTANCE × ANGULAR SPEED × REVERSAL INTERVAL",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);
        var summaries = RawAccelSyncTrackingCrossFactorDesign.Analyze(candidateRecords);
        int independentSessions = candidateRecords
            .Where(x => !x.IsHoldout && x.Metrics.ValidBlocks > 0
                && !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                && x.OrderStage == RawAccelSyncProfileOrder.StageScreening
                && RawAccelSyncTrackingCrossFactorDesign.HasValidCells(x))
            .Select(x => x.RunId).Distinct(StringComparer.Ordinal).Count();

        AddRow(body, "Design / independent screening sessions",
            $"{RawAccelSyncTrackingCrossFactorDesign.DesignId} · {independentSessions}",
            UiTheme.Teal);
        AddRow(body, "Condition matrix",
            "27 rows per axis · 19-column model · 8 residual df per axis",
            UiTheme.Text);
        AddRow(body, "Scored duration",
            $"{RawAccelSyncTrackingCrossFactorDesign.ScoredSecondsPerRow:0.#} s/row + {RawAccelSyncTrackingCrossFactorDesign.TransitionSecondsPerRow:0.#} s transition · {RawAccelSyncTrackingCrossFactorDesign.SessionDurationSeconds:0.#} s per axis",
            UiTheme.Text);
        AddRow(body, "Primary endpoint preservation",
            "Tracking error and sample-count-weighted jitter RMS are preserved across valid scored segments; per-cell P95/reversal/reacquisition summaries are rolled up at session level; spectra remain unavailable for this segmented trace.",
            UiTheme.Text);
        AddRow(body, "Interpretation",
            trackingRegistered
                ? "Tracking is registered. See adjusted candidate contrasts in the interaction panel. Missing outcomes stay inconclusive."
                : "Exploratory per-session interaction RMS. Tracking interactions were not pre-registered.",
            trackingRegistered ? UiTheme.Text : UiTheme.Warn);

        if (summaries.Count == 0)
        {
            body.AddChild(Paragraph(L.T("No complete valid Tracking cross-factor sessions are available. Every session must retain all 27 unique conditions, at least 120 scored samples per condition and at least two observed reversals per condition."),
                UiTheme.Body, 12, UiTheme.Dim));
        }
        else
        {
            foreach (var metricGroup in summaries.GroupBy(x => (x.MetricKey, x.MetricLabel, x.Unit)))
            {
                var first = metricGroup.First();
                body.AddChild(Paragraph(L.T($"{first.MetricLabel} · {first.Unit}"),
                    UiTheme.Body, 12, UiTheme.Teal));
                foreach (var item in metricGroup)
                    AddRow(body, $"{item.FactorA} × {item.FactorB} · n={item.ValidSessions}",
                        $"interaction RMS {item.MeanInteractionRms?.ToString("0.0000", Inv) ?? "—"} · mean max |effect| {item.MeanMaximumAbsoluteInteraction?.ToString("0.0000", Inv) ?? "—"}",
                        UiTheme.Text);
            }
        }

        body.AddChild(Paragraph(L.T("New groups test each condition horizontally and vertically. World distance changes while angular target radius remains fixed. Each session contributes one estimate across both axes. Tracking interactions are exploratory unless included in the 45-endpoint plan. Segment transitions are intentionally unscored, so whole-session spectral measures must not be interpreted as if this were one uninterrupted sinusoidal trace."),
            UiTheme.Body, 11, UiTheme.Dim));
        return panel;
    }

    Control BuildFactorialInteractionPanel(
        RawAccelSyncSettingsRunRecord sourceBaseline,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> allRecords,
        float k)
    {
        var panel = new VPanel
        {
            Title = "15.6 · LOCAL 2×2 FACTORIAL INTERACTION",
            Caption = Jump?"INPUT × OUTPUT × SMOOTH · FIXED-N · 18 ADJUSTED CONTRASTS":"SYNC SPEED × MOTIVITY OR GAMMA × SMOOTH · FIXED-N · 18 ADJUSTED CONTRASTS",
            K = k,
        };
        var body = VBox(7 * k);
        panel.AddChild(body);
        var plan = RawAccelSyncFactorialInteraction.LoadByBaseline(sourceBaseline.RunId);
        if (plan != null)
        {
            int completed = plan.CompletedRunIds.Count;
            int total = RawAccelSyncFactorialInteraction.TotalSessions(plan);
            AddRow(body, "Interaction pair", RawAccelSyncFactorialInteraction.PairLabel(plan.FactorPair), UiTheme.Teal);
            AddRow(body, "Registered levels",
                $"A: {plan.FactorALevel0:0.####} → {plan.FactorALevel1:0.####} · B: {plan.FactorBLevel0:0.####} → {plan.FactorBLevel1:0.####}",
                UiTheme.Text);
            AddRow(body, "Fixed N",
                $"{plan.TargetSessionsPerCell} independent sessions per cell · {total} total",
                UiTheme.Text);
            AddRow(body, "Progress", $"{completed}/{total} valid independent sessions",
                completed == total ? UiTheme.Good : UiTheme.Warn);
            AddRow(body, "Order", "Eight-session mirrored blocks · every cell twice per block · position-balanced",
                UiTheme.Text);
            AddRow(body, "Multiplicity", "6 endpoints × 3 contrasts = 18 family-wise hypotheses", UiTheme.Text);
            if (completed < total)
            {
                int slot = completed;
                int cellIndex = RawAccelSyncFactorialInteraction.ConditionAt(plan, slot);
                var cell = plan.Cells[cellIndex];
                var cellAxis = plan.Axis == RawAccelSyncTuningAxis.X ? cell.Profile.X : cell.Profile.Y;
                AddRow(body, "Next cell", $"{cell.Code} · {slot + 1}/{total}", UiTheme.Teal);
                AddRow(body, "Load this profile",
                    Jump?JumpCalibration.Describe(cellAxis):$"Sync Speed {cellAxis.SyncSpeed:0.####} · Motivity {cellAxis.Motivity:0.####} · Gamma {cellAxis.Gamma:0.####} · Smooth {cellAxis.Smooth:0.####}",
                    UiTheme.Text);
                AddRow(body, "Warm-up / rest", $"{plan.WarmupSeconds:0.##} s / {plan.MinimumRestSeconds:0.##} s", UiTheme.Text);
                var start = new Button
                {
                    Text = "START NEXT FACTORIAL SESSION",
                    CustomMinimumSize = new Vector2(310 * k, 46 * k),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                start.Pressed += () =>
                    Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode(interactionStudyId: plan.StudyId,jump:Jump));
                body.AddChild(start);
            }
            else
            {
                var factorialRunIds = new[] { plan.SourceBaselineRunId }.Concat(plan.CompletedRunIds).ToHashSet(StringComparer.Ordinal);
                var factorialRecords = allRecords.Where(x => factorialRunIds.Contains(x.RunId)).ToArray();
                var analysis = RawAccelSyncFactorialInteraction.Analyze(plan, factorialRecords);
                if (analysis == null)
                {
                    body.AddChild(Paragraph(L.T("The fixed-N schedule is complete, but its committed session records could not be reconstructed. Do not infer a winner from partial data."),
                        UiTheme.Body, 13, UiTheme.Warn));
                }
                else
                {
                    AddRow(body, "Interaction result", analysis.Status, UiTheme.Teal);
                    AddRow(body, "Pareto cells", string.Join(", ", analysis.ParetoCells), UiTheme.Text);
                    AddRow(body, "Unique Pareto cell", analysis.UniqueParetoCell ?? "No unique cell · preserve the trade-off", UiTheme.Text);
                    if (analysis.SuggestedRefinementBaselineCell is { } refinementCell
                        && analysis.SuggestedFactorAAlternative is { } nextA
                        && analysis.SuggestedFactorBAlternative is { } nextB)
                    {
                        AddRow(body, "Coarse-to-fine starting point",
                            $"New independent baseline: cell {refinementCell} · next A level: {nextA:0.####} · next B level: {nextB:0.####}",
                            UiTheme.Teal);
                        AddRow(body, "Refinement guard",
                            "This is a proposal, not an automatic change. Load the selected Pareto profile manually, capture a new confirmed baseline in a new group, then register a fresh fixed-N 2×2 study with these narrower alternatives.",
                            UiTheme.Dim);
                    }
                    foreach (var endpoint in analysis.Endpoints)
                    {
                        string F(RawAccelSyncFactorialContrast? x) => x == null
                            ? "unavailable"
                            : $"{x.Estimate:+0.###;-0.###;0} [{x.LowerBound:+0.###;-0.###;0}, {x.UpperBound:+0.###;-0.###;0}] · MDE {x.Mde:0.###}{(x.Meaningful ? " · resolved" : "")}";
                        AddRow(body, $"{endpoint.DisplayName} · {endpoint.Unit}",
                            $"A {F(endpoint.FactorA)} · B {F(endpoint.FactorB)} · A×B {F(endpoint.Interaction)}",
                            UiTheme.Text);
                    }
                    body.AddChild(Paragraph(L.T(analysis.RefinementGuidance), UiTheme.Body, 13, UiTheme.Dim));
                }
            }
            body.AddChild(Paragraph(L.T("Apply a trial with the editor or Raw Accel before launching the expected cell. Verify the active driver profile manually."),
                UiTheme.Body, 12, UiTheme.Dim));
            return panel;
        }

        body.AddChild(Paragraph(L.T("Register a separate 2×2 study from this confirmed baseline. Cell 00 is the unchanged profile; 10 changes only factor A; 01 changes only factor B; 11 changes both. All values, pilot SDs, MDEs, timing and order are locked before the first session."),
            UiTheme.Body, 13, UiTheme.Dim));

        var pair = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var option in Enum.GetValues<RawAccelSyncFactorPair>().Where(p=>RawAccelSyncFactorialInteraction.ForJump(p)==Jump))
            pair.AddItem(RawAccelSyncFactorialInteraction.PairLabel(option), (int)option);
        pair.Selected = 0;
        body.AddChild(Paragraph(L.T("Factor pair"), UiTheme.Body, 12, UiTheme.Dim));
        body.AddChild(pair);

        var axis = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        axis.AddItem("X curve");
        axis.AddItem("Y curve");
        axis.Selected = 0;
        if (sourceBaseline.Profile.Combined)
        {
            axis.Selected = 0;
            axis.Disabled = true;
        }
        body.AddChild(Paragraph(L.T(sourceBaseline.Profile.Combined
            ? "Combined profile uses one shared curve; X is the only valid factor axis."
            : "Test one By Component axis at a time."), UiTheme.Body, 12, UiTheme.Dim));
        body.AddChild(axis);

        LineEdit Field(string placeholder, string label)
        {
            var row = HBox(6 * k);
            var caption = new Label { Text = label, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(215 * k, 0), VerticalAlignment = VerticalAlignment.Center };
            var input = new LineEdit
            {
                PlaceholderText = placeholder,
                CustomMinimumSize = new Vector2(150 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            row.AddChild(caption);
            row.AddChild(input);
            body.AddChild(row);
            return input;
        }

        var levelA = Field("Required · alternative value", "Factor A level 1");
        var levelB = Field("Required · alternative value", "Factor B level 1");
        var alpha = Field("Required · e.g. 0.05", "Family-wise alpha");
        var power = Field("Required · e.g. 0.8", "Target power");
        var warmup = Field("Required · seconds", "Unscored warm-up");
        var rest = Field("Required · seconds", "Minimum rest between sessions");
        var pilot = Field("Required · source / session IDs", "Pilot SD source");
        var rationale = new TextEdit
        {
            PlaceholderText = "Required: explain the six practical MDEs and why the pilot SDs are applicable.",
            CustomMinimumSize = new Vector2(0, 68 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        body.AddChild(Paragraph(L.T("MDE rationale"), UiTheme.Body, 12, UiTheme.Dim));
        body.AddChild(rationale);

        var endpointGrid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        endpointGrid.AddChild(new Label { Text = "Primary endpoint" });
        endpointGrid.AddChild(new Label { Text = "Pilot SD" });
        endpointGrid.AddChild(new Label { Text = "MDE" });
        var endpointFields = new Dictionary<string, (LineEdit Sd, LineEdit Mde)>(StringComparer.Ordinal);
        foreach (var endpoint in RawAccelSyncFactorialInteraction.Endpoints)
        {
            endpointGrid.AddChild(new Label
            {
                Text = $"{endpoint.DisplayName} ({endpoint.Unit})",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            });
            var sd = new LineEdit { PlaceholderText = "Required", CustomMinimumSize = new Vector2(95 * k, 34 * k) };
            var mde = new LineEdit { PlaceholderText = "Required", CustomMinimumSize = new Vector2(95 * k, 34 * k) };
            endpointGrid.AddChild(sd);
            endpointGrid.AddChild(mde);
            endpointFields[endpoint.MetricKey] = (sd, mde);
        }
        body.AddChild(Paragraph(L.T("Pilot variability and smallest meaningful difference · no defaults"), UiTheme.Body, 12, UiTheme.Dim));
        body.AddChild(endpointGrid);

        var create = new Button
        {
            Text = "REGISTER IMMUTABLE 2×2 STUDY",
            CustomMinimumSize = new Vector2(290 * k, 46 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var status = new Label
        {
            Text = "All six SD/MDE pairs, both factor levels, alpha, power and durations are required.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        create.Pressed += () =>
        {
            bool Parse(LineEdit input, out double value) =>
                double.TryParse(input.Text, NumberStyles.Float, Inv, out value) && double.IsFinite(value);
            if (!Parse(levelA, out double a1) || !Parse(levelB, out double b1)
                || !Parse(alpha, out double familyAlpha) || !Parse(power, out double targetPower)
                || !Parse(warmup, out double warmupSeconds) || !Parse(rest, out double restSeconds)
                || string.IsNullOrWhiteSpace(pilot.Text) || string.IsNullOrWhiteSpace(rationale.Text))
            {
                status.Text = "Enter finite numeric values and provide the pilot source and MDE rationale.";
                return;
            }
            var endpointInputs = new List<RawAccelSyncPowerEndpointInput>();
            foreach (var definition in RawAccelSyncFactorialInteraction.Endpoints)
            {
                var fields = endpointFields[definition.MetricKey];
                if (!Parse(fields.Sd, out double sd) || !Parse(fields.Mde, out double mde))
                {
                    status.Text = $"Enter a finite positive pilot SD and MDE for {definition.DisplayName}.";
                    return;
                }
                endpointInputs.Add(new(definition.MetricKey, sd, mde));
            }

            var selectedPair = (RawAccelSyncFactorPair)pair.GetSelectedId();
            var selectedAxis = axis.Selected == 1 ? RawAccelSyncTuningAxis.Y : RawAccelSyncTuningAxis.X;
            if (!RawAccelSyncFactorialInteraction.TryCreate(
                    sourceBaseline, selectedPair, selectedAxis, a1, b1,
                    familyAlpha, targetPower, endpointInputs, pilot.Text, rationale.Text,
                    warmupSeconds, restSeconds, out var newPlan, out string reason))
            {
                status.Text = reason;
                return;
            }
            if (!RawAccelSyncFactorialInteraction.TrySave(newPlan!, out reason))
            {
                status.Text = reason;
                return;
            }
            Rebuild();
        };
        body.AddChild(create);
        body.AddChild(status);
        return panel;
    }

    void AddPilotHelper(VBoxContainer body, IReadOnlyList<RawAccelSyncSettingsRunRecord> history,
        RawAccelSyncSettingsRunRecord reference, Dictionary<string, (LineEdit Sd, LineEdit Mde)> inputs,
        LineEdit source, CheckBox? includeTracking = null)
    {
        var sessions = RawAccelSyncCrossFactorPowerPlanning.PilotBaselines(history, reference);
        AddRow(body, "Matching baseline pilots", sessions.Length.ToString(Inv), UiTheme.Teal);
        if (sessions.Length < 2)
        {
            body.AddChild(Paragraph(L.T("Between-session SD needs at least two separate baseline runs. For a pilot, start new groups with B using the same profile, task direction and hardware. Record candidate previews in the final group. External pilot data can also be entered manually."),
                UiTheme.Body, 12, UiTheme.Dim));
            return;
        }
        body.AddChild(Paragraph(L.T("Review pilot suitability and independence before registering. Small samples can give unstable SDs. Only blank SD fields with complete, varying observations will be filled. MDE, alpha, power and rationale remain your decisions."),
            UiTheme.Body, 12, UiTheme.Dim));
        var button = new Button { Text = "ESTIMATE BLANK SDs FROM MATCHING BASELINE PILOTS" };
        var report = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        button.Pressed += () =>
        {
            var estimates = RawAccelSyncCrossFactorPowerPlanning.PilotDeviations(sessions, includeTracking != null);
            var keys = includeTracking == null ? inputs.Keys.ToArray() :
                RawAccelSyncCrossFactorPowerPlanning.DefinitionsFor(includeTracking.ButtonPressed)
                    .Select(d => d.MetricKey).ToArray();
            int filled = 0;
            foreach (string key in keys)
            {
                if (!string.IsNullOrWhiteSpace(inputs[key].Sd.Text) || !estimates.TryGetValue(key, out double sd)) continue;
                inputs[key].Sd.Text = sd.ToString("G15", Inv);
                filled++;
            }
            if (filled > 0 && string.IsNullOrWhiteSpace(source.Text))
                source.Text = "Baseline pilots " + string.Join(", ", sessions.Select(x => x.RunId));
            report.Text = $"Filled {filled} of {keys.Length} fields from {sessions.Length} pilots. Check the source and add references for any manually entered SDs. Missing or constant endpoints need separate pilot evidence.";
        };
        body.AddChild(button);
        body.AddChild(report);
    }

    Control BuildPowerPlanPanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> history,
        float k)
    {
        var panel = new VPanel
        {
            Title = "PRE-REGISTER POWER ANALYSIS & FIXED-N STOPPING",
            Caption = "MDE · PILOT VARIABILITY · MULTIPLICITY · TARGET POWER · IMMUTABLE SESSION TARGET",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);

        var plan = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        bool planFileExists = File.Exists(RawAccelSyncSettingsHistory.PowerPlanFilePath(groupId));
        var schedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId);
        bool collectionStarted = schedules.Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId));
        var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        var candidates = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .GroupBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(x => x.OrderBy(r => r.CreatedUtc).First())
            .OrderBy(x => x.CandidateId, StringComparer.Ordinal).ToArray();
        string CandidateProfileName(string candidateId)
        {
            string name = groupRecords.Where(x => string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal))
                .OrderBy(x => x.CreatedUtc).Select(x => x.ProfileName).FirstOrDefault() ?? "Unknown profile";
            return $"{name} [{candidateId[..Math.Min(8, candidateId.Length)]}]";
        }

        if (plan != null)
        {
            AddRow(body, "Study plan", "REGISTERED · LOCKED", UiTheme.Good);
            AddRow(body, "Baseline reference", baseline == null ? plan.BaselineCandidateId : CandidateProfileName(plan.BaselineCandidateId), UiTheme.Text);
            AddRow(body, "Locked candidate family",
                string.Join(", ", plan.CandidateIds.Select(CandidateProfileName)), UiTheme.Teal);
            AddRow(body, "Candidate comparisons / simultaneous hypotheses",
                $"{plan.CandidateIds.Count} / {plan.SimultaneousHypotheses}", UiTheme.Text);
            AddRow(body, "Family-wise alpha / target power",
                $"{plan.FamilywiseAlpha:P3} / {plan.TargetPower:P1}", UiTheme.Text);
            AddRow(body, "Maximum endpoint requirement",
                $"{plan.MaximumRequiredSessionsPerCondition} sessions per condition", UiTheme.Text);
            AddRow(body, "Fixed-N target",
                $"{plan.PlannedSessionsPerCondition} per condition · {plan.PlannedSessionsPerCondition * 2} total per comparison",
                UiTheme.Teal);
            AddRow(body, "Pilot data source", plan.PilotDataSource, UiTheme.Text);
            AddRow(body, "MDE rationale", plan.MdeRationale, UiTheme.Text);
            foreach (var endpoint in plan.Endpoints)
            {
                AddRow(body, endpoint.DisplayName,
                    $"pilot SD {endpoint.PilotStandardDeviation:0.#####} {endpoint.Unit} · MDE {endpoint.SmallestMeaningfulDifference:0.#####} {endpoint.Unit} · required n={endpoint.RequiredSessionsPerCondition}/condition",
                    UiTheme.Text);
            }
            AddRow(body, "Sample-size method", plan.SampleSizeMethod, UiTheme.Dim);
            AddRow(body, "Stopping rule", plan.StoppingRule, UiTheme.Dim);
            AddRow(body, "Registration time",
                plan.RegisteredUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv), UiTheme.Dim);
            body.AddChild(Paragraph(L.T(
                "The planned N is a per-condition target. Each scheduled comparison collects N baseline sessions and N candidate sessions, using complete 8-session ABBA/BAAB blocks. Invalid sessions do not count. No interim efficacy stopping or retrospective sample extension is permitted. An inconclusive result remains inconclusive. This N is planned for MDE detection with a normal approximation; it does not guarantee adequate power for every separate holdout non-inferiority margin, which is still judged by its adjusted confidence intervals."),
                UiTheme.Body, 12, UiTheme.Warn));
            return panel;
        }

        if (planFileExists)
        {
            body.AddChild(Paragraph(L.T(
                "A power-plan file already exists but is invalid or unreadable. It cannot be overwritten. Preserve the group history and investigate the file before continuing; do not start confirmatory scheduling from this state."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }

        bool editable = !collectionStarted && baseline != null && candidates.Length > 0
            && !groupRecords.Any(x => x.SchemaVersion >= 4 && x.IsHoldout);
        if (!editable)
        {
            string explanation = collectionStarted
                ? "A counterbalanced schedule or holdout session already exists. Power plans cannot be registered retrospectively; this group remains exploratory. Start a new baseline group to design a confirmatory study."
                : baseline == null
                    ? "Complete one valid exploratory baseline first."
                    : "Complete one valid exploratory preview for every candidate that belongs in this comparison family.";
            body.AddChild(Paragraph(L.T(explanation), UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        AddRow(body, "Baseline reference", CandidateProfileName(baseline!.CandidateId), UiTheme.Text);
        AddRow(body, "Candidate family preview",
            string.Join(", ", candidates.Select(x => x.ProfileName)), UiTheme.Teal);
        AddRow(body, "Candidate comparisons / simultaneous hypotheses",
            $"{candidates.Length} / {candidates.Length * RawAccelSyncPowerPlanning.EndpointDefinitions.Count}", UiTheme.Text);
        body.AddChild(Paragraph(L.T(
            "Register this plan only after all candidate previews are present and before creating any profile-order schedule. Review the baseline and exact candidate family above: the candidate list and multiplicity are frozen at save time. Pilot SD and MDE are entered separately for each endpoint; no scientific defaults are supplied."),
            UiTheme.Body, 13, UiTheme.Text));

        var overview = new VBoxContainer();
        body.AddChild(overview);
        LineEdit AddSingleField(string label, string placeholder)
        {
            var row = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 42 * k),
            };
            row.AddChild(new Label
            {
                Text = label,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(260 * k, 0),
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var input = new LineEdit
            {
                PlaceholderText = placeholder,
                CustomMinimumSize = new Vector2(240 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            };
            row.AddChild(input);
            overview.AddChild(row);
            return input;
        }

        var alphaInput = AddSingleField("Family-wise alpha", "Required · from study design");
        var powerInput = AddSingleField("Target statistical power", "Required · from study design");
        var sourceInput = AddSingleField("Pilot SD source / reference", "Required · session IDs, pilot or study");
        var rationaleInput = AddSingleField("Practical MDE rationale", "Required · why each change matters");

        var endpointInputs = new Dictionary<string, (LineEdit Sd, LineEdit Mde)>(StringComparer.Ordinal);
        var endpointPanel = new VPanel
        {
            Title = "SIX PRE-DECLARED PRIMARY ENDPOINTS",
            Caption = $"{candidates.Length} candidate comparison(s) × 6 endpoints = {candidates.Length * RawAccelSyncPowerPlanning.EndpointDefinitions.Count} simultaneous hypotheses",
            K = k,
        };
        var endpointRows = VBox(4 * k);
        endpointPanel.AddChild(endpointRows);
        foreach (var definition in RawAccelSyncPowerPlanning.EndpointDefinitions)
        {
            var row = new VBoxContainer();
            endpointRows.AddChild(row);
            row.AddChild(new Label
            {
                Text = $"{definition.DisplayName} · {(definition.HigherIsBetter ? "higher is better" : "lower is better")} · {definition.Unit}",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var inputs = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var sd = new LineEdit
            {
                PlaceholderText = $"Pilot SD · {definition.Unit}",
                CustomMinimumSize = new Vector2(180 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var mde = new LineEdit
            {
                PlaceholderText = $"MDE · {definition.Unit}",
                CustomMinimumSize = new Vector2(180 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            inputs.AddChild(sd);
            inputs.AddChild(mde);
            row.AddChild(inputs);
            endpointInputs[definition.MetricKey] = (sd, mde);
        }
        AddPilotHelper(body, history, baseline!, endpointInputs, sourceInput);
        body.AddChild(endpointPanel);

        var summary = new Label
        {
            Text = "The calculator uses a balanced two-sample normal approximation with Bonferroni correction over candidate × endpoint hypotheses. Final N is rounded up to complete 8-session blocks. This plans detection of the entered MDE; it is not a separate power guarantee for the holdout non-inferiority margins.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        body.AddChild(summary);
        var save = new Button
        {
            Text = "CALCULATE · SAVE & LOCK FIXED-N PLAN",
            CustomMinimumSize = new Vector2(360 * k, 46 * k),
        };
        var status = new Label
        {
            Text = "All values and rationale are required. Saving freezes candidates, multiplicity, N and the stopping rule before screening starts.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        save.Pressed += () =>
        {
            bool Parse(LineEdit input, out double value) =>
                double.TryParse(input.Text, NumberStyles.Float, Inv, out value) && double.IsFinite(value);
            if (!Parse(alphaInput, out double alpha) || alpha <= 0 || alpha >= 0.5)
            {
                status.Text = "Family-wise alpha must be a finite value greater than 0 and less than 0.5.";
                return;
            }
            if (!Parse(powerInput, out double power) || power <= 0.5 || power >= 1)
            {
                status.Text = "Target power must be a finite value greater than 0.5 and less than 1.";
                return;
            }
            if (string.IsNullOrWhiteSpace(sourceInput.Text) || string.IsNullOrWhiteSpace(rationaleInput.Text))
            {
                status.Text = "Enter the pilot data source and practical MDE rationale.";
                return;
            }

            var inputs = new List<RawAccelSyncPowerEndpointInput>();
            foreach (var definition in RawAccelSyncPowerPlanning.EndpointDefinitions)
            {
                var fields = endpointInputs[definition.MetricKey];
                if (!Parse(fields.Sd, out double sd) || sd <= 0
                    || !Parse(fields.Mde, out double mde) || mde <= 0)
                {
                    status.Text = $"{definition.DisplayName}: enter a finite positive pilot SD and MDE in {definition.Unit}.";
                    return;
                }
                inputs.Add(new RawAccelSyncPowerEndpointInput(definition.MetricKey, sd, mde));
            }

            if (RawAccelSyncSettingsHistory.TrySavePowerPlan(
                    groupRecords, alpha, power, sourceInput.Text, rationaleInput.Text,
                    inputs, out _, out string reason))
                Rebuild();
            else
                status.Text = reason;
        };
        body.AddChild(save);
        body.AddChild(status);
        return panel;
    }

    Control BuildCrossFactorPowerPlanPanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> history,
        float k)
    {
        var panel = new VPanel
        {
            Title = "15.7 · INTERACTION POWER / MDE PRE-REGISTRATION",
            Caption = "OA72 AND OPTIONAL TRACKING · SESSION-LEVEL INTERACTION OUTCOMES",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);

        var plan = RawAccelSyncCrossFactorPowerPlanning.Load(groupId);
        bool planFileExists = File.Exists(RawAccelSyncCrossFactorPowerPlanning.PlanFilePath(groupId));
        if (plan != null)
        {
            AddRow(body, "Registration", "LOCKED · IMMUTABLE", UiTheme.Good);
            AddRow(body, "Target design",
                $"{plan.TargetDesignId} · version {plan.TargetDesignVersion}", UiTheme.Teal);
            AddRow(body, "Candidate comparisons / simultaneous hypotheses",
                $"{plan.CandidateIds.Count} / {plan.SimultaneousHypotheses}", UiTheme.Text);
            AddRow(body, "Family-wise alpha / target power",
                $"{plan.FamilywiseAlpha:P3} / {plan.TargetPower:P1}", UiTheme.Text);
            AddRow(body, "Maximum endpoint requirement",
                $"{plan.MaximumRequiredSessionsPerCondition} independent sessions per condition", UiTheme.Text);
            AddRow(body, "Interaction fixed-N",
                $"{plan.PlannedSessionsPerCondition} per condition · {plan.PlannedSessionsPerCondition * 2} total per candidate comparison",
                UiTheme.Teal);
            AddRow(body, "Pilot data source", plan.PilotDataSource, UiTheme.Text);
            AddRow(body, "MDE estimand", RawAccelSyncCrossFactorPowerPlanning.MdeEstimand, UiTheme.Dim);
            AddRow(body, "MDE rationale", plan.MdeRationale, UiTheme.Text);
            foreach (var endpoint in plan.Endpoints)
                AddRow(body, $"{endpoint.Task} · {endpoint.Metric} · {endpoint.FactorA} × {endpoint.FactorB}",
                    $"pilot session SD {endpoint.PilotStandardDeviation:0.#####} {endpoint.Unit} · MDE ±{endpoint.SmallestMeaningfulDifference:0.#####} {endpoint.Unit} · required n={endpoint.RequiredSessionsPerCondition}/condition",
                    UiTheme.Text);
            AddRow(body, "Sample-size method", plan.SampleSizeMethod, UiTheme.Dim);
            AddRow(body, "Stopping rule", plan.StoppingRule, UiTheme.Dim);
            AddRow(body, "Registration time", plan.RegisteredUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv), UiTheme.Dim);
            body.AddChild(Paragraph(L.T("This plan estimates independent-session variability of the per-session interaction RMS. It plans the two-sample difference between candidate and baseline, not whether a single profile's interaction RMS is different from zero. It uses an independent-groups normal approximation and does not model within-pair covariance; this is not guaranteed to be conservative when repeated-session covariance is unknown. The primary six-endpoint plan remains separate; the actual schedule N is the larger of the two plans."),
                UiTheme.Body, 11, UiTheme.Warn));
            return panel;
        }

        if (planFileExists)
        {
            body.AddChild(Paragraph(L.T("An interaction Power/MDE file exists but is invalid or unreadable. It cannot be overwritten; investigate the persisted plan and do not schedule confirmatory runs."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }

        var primaryPlan = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        var baseline = groupRecords.FirstOrDefault(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0);
        bool collectionStarted = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId).Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId));
        if (collectionStarted || primaryPlan == null || baseline == null)
        {
            string reason = collectionStarted
                ? "A scheduled session already exists. Interaction Power/MDE cannot be added retrospectively; existing OA72 results remain exploratory."
                : primaryPlan == null
                    ? "Register the independent six-primary-endpoint Power plan first."
                    : "A valid OA72 exploratory baseline is required.";
            body.AddChild(Paragraph(L.T(reason), UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        body.AddChild(Paragraph(L.T("For rate outcomes, the unit is a proportion: 0.01 means one percentage point. For Micro endpoint error, the unit is target radii. MDE is an absolute candidate-minus-baseline difference in the mean session-level interaction RMS."),
            UiTheme.Body, 11, UiTheme.Text));
        var definitions = RawAccelSyncCrossFactorPowerPlanning.EndpointDefinitions;
        var combinedDefinitions = RawAccelSyncCrossFactorPowerPlanning.DefinitionsFor(true);
        var includeTracking = new CheckBox { Text = "Pre-register all 15 Tracking interactions with OA72" };
        body.AddChild(includeTracking);
        AddRow(body, "Target design",
            $"{RawAccelSyncCrossFactorDesign.DesignId} · {definitions.Count} interaction outcomes",
            UiTheme.Teal);
        AddRow(body, "Hypotheses · OA72 / with Tracking",
            $"{primaryPlan.CandidateIds.Count * definitions.Count} / {primaryPlan.CandidateIds.Count * combinedDefinitions.Count}",
            UiTheme.Text);
        body.AddChild(Paragraph(L.T("For every outcome, enter the standard deviation across independent pilot sessions and the smallest practically meaningful absolute candidate-minus-baseline change in the mean session-level interaction RMS. Do not use the within-session model residual as the pilot SD. Use pilot sessions that match the current target design, task and analysis pipeline; do not substitute trial/frame counts."),
            UiTheme.Body, 12, UiTheme.Text));

        LineEdit AddField(string label, string placeholder)
        {
            var row = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 42 * k),
            };
            row.AddChild(new Label
            {
                Text = label,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(260 * k, 0),
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var input = new LineEdit
            {
                PlaceholderText = placeholder,
                CustomMinimumSize = new Vector2(240 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            };
            row.AddChild(input);
            body.AddChild(row);
            return input;
        }

        var alphaInput = AddField("Interaction family-wise alpha", "Required · study design");
        var powerInput = AddField("Interaction target power", "Required · study design");
        var sourceInput = AddField("Interaction pilot SD source", "Session IDs / study reference");
        var rationaleInput = AddField("Interaction MDE rationale", "Why these changes matter");

        var endpointPanel = new VPanel
        {
            Title = "INTERACTION ENDPOINTS",
            Caption = "Pilot SD and absolute MDE in the native unit of each interaction RMS",
            K = k,
        };
        var rows = VBox(4 * k);
        endpointPanel.AddChild(rows);
        var fields = new Dictionary<string, (LineEdit Sd, LineEdit Mde)>(StringComparer.Ordinal);
        foreach (var definition in combinedDefinitions)
        {
            var row = new VBoxContainer();
            if (definition.Task == "Tracking")
            {
                row.Visible = false;
                includeTracking.Toggled += visible => row.Visible = visible;
            }
            row.AddChild(new Label
            {
                Text = $"{definition.Task} · {definition.Metric} · {definition.FactorA} × {definition.FactorB} · {definition.Unit}",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var inputRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var sd = new LineEdit
            {
                PlaceholderText = $"Pilot SD · {definition.Unit}",
                CustomMinimumSize = new Vector2(180 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var mde = new LineEdit
            {
                PlaceholderText = $"Absolute MDE · {definition.Unit}",
                CustomMinimumSize = new Vector2(180 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            inputRow.AddChild(sd);
            inputRow.AddChild(mde);
            row.AddChild(inputRow);
            rows.AddChild(row);
            fields[definition.MetricKey] = (sd, mde);
        }
        AddPilotHelper(body, history, baseline, fields, sourceInput, includeTracking);
        body.AddChild(endpointPanel);

        body.AddChild(Paragraph(L.T("Planning uses a balanced independent two-sample normal approximation with Bonferroni correction over candidate × 30 outcomes, or candidate × 45 when Tracking is included. Matched-session covariance is not used. N is rounded to complete four-per-condition ABBA/BAAB blocks; the six-primary-endpoint Power plan remains independent."),
            UiTheme.Body, 11, UiTheme.Dim));
        var save = new Button
        {
            Text = "CALCULATE · SAVE & LOCK INTERACTION FIXED-N",
            CustomMinimumSize = new Vector2(420 * k, 46 * k),
        };
        var status = new Label
        {
            Text = "Enter a pilot SD and MDE for each visible outcome, alpha, power, pilot source and rationale. Tracking registration locks with OA72.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        save.Pressed += () =>
        {
            bool Parse(LineEdit input, out double value) =>
                double.TryParse(input.Text, NumberStyles.Float, Inv, out value) && double.IsFinite(value);
            if (!Parse(alphaInput, out double alpha) || alpha <= 0 || alpha >= 0.5)
            {
                status.Text = "Interaction family-wise alpha must be finite and between 0 and 0.5.";
                return;
            }
            if (!Parse(powerInput, out double power) || power <= 0.5 || power >= 1)
            {
                status.Text = "Interaction target power must be finite and between 0.5 and 1.";
                return;
            }
            if (string.IsNullOrWhiteSpace(sourceInput.Text) || string.IsNullOrWhiteSpace(rationaleInput.Text))
            {
                status.Text = "Enter the independent-session pilot source and practical MDE rationale.";
                return;
            }
            var selectedDefinitions = includeTracking.ButtonPressed ? combinedDefinitions : definitions;
            var endpointInputs = new List<RawAccelSyncCrossFactorPowerEndpointInput>(selectedDefinitions.Count);
            foreach (var definition in selectedDefinitions)
            {
                var pair = fields[definition.MetricKey];
                if (!Parse(pair.Sd, out double sd) || sd <= 0
                    || !Parse(pair.Mde, out double mde) || mde <= 0)
                {
                    status.Text = $"{definition.Task} · {definition.Metric} · {definition.FactorA} × {definition.FactorB}: enter positive finite SD and absolute MDE in {definition.Unit}.";
                    return;
                }
                endpointInputs.Add(new RawAccelSyncCrossFactorPowerEndpointInput(definition.MetricKey, sd, mde));
            }

            if (RawAccelSyncCrossFactorPowerPlanning.TrySave(
                groupRecords, alpha, power, sourceInput.Text, rationaleInput.Text,
                endpointInputs, out _, out string reason, includeTracking.ButtonPressed))
                Rebuild();
            else status.Text = reason;
        };
        body.AddChild(save);
        body.AddChild(status);
        return panel;
    }

    Control BuildProfileOrderSchedulePanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        string candidateId,
        float k)
    {
        var powerPlan = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        var crossFactorPowerPlan = RawAccelSyncCrossFactorPowerPlanning.Load(groupId);
        bool usesOa72 = groupRecords.Any(x => x.IsBaseline
            && x.TargetDesignId == RawAccelSyncCrossFactorDesign.DesignId);
        int effectiveTargetSessions = powerPlan == null ? 0
            : crossFactorPowerPlan == null ? powerPlan.PlannedSessionsPerCondition
            : Math.Max(powerPlan.PlannedSessionsPerCondition, crossFactorPowerPlan.PlannedSessionsPerCondition);
        var panel = new VPanel
        {
            Title = "COUNTERBALANCED PROFILE ORDER",
            Caption = powerPlan == null
                ? "IMMUTABLE ABBA/BAAB ORDER · POWER PLAN REQUIRED FOR NEW COMPARISONS"
                : $"FIXED-N · {effectiveTargetSessions} BASELINE + {effectiveTargetSessions} CANDIDATE SESSIONS PER COMPARISON",
            K = k,
        };
        var body = VBox(8 * k);
        panel.AddChild(body);

        void AddStage(string stage)
        {
            var stagePanel = new VPanel
            {
                Title = stage == RawAccelSyncProfileOrder.StageScreening
                    ? "SCREENING ORDER"
                    : "MATCHED HOLDOUT ORDER",
                Caption = stage == RawAccelSyncProfileOrder.StageScreening
                    ? "BALANCED A/B COMPARISON BEFORE CANDIDATE SELECTION"
                    : "SEPARATE COUNTERBALANCED CONFIRMATION AFTER SCREENING AND MARGIN REGISTRATION",
                K = k,
            };
            var rows = VBox(4 * k);
            stagePanel.AddChild(rows);
            var schedule = RawAccelSyncSettingsHistory.LoadProfileOrderSchedule(groupId, candidateId, stage);
            if (schedule != null)
            {
                int completed = schedule.CompletedRunIds.Count;
                int totalSessions = RawAccelSyncProfileOrder.TotalSessionCount(schedule);
                string nextCondition = completed < totalSessions
                    ? RawAccelSyncProfileOrder.ConditionAt(schedule.OrderPattern, completed)
                    : "COMPLETE";
                AddRow(rows, "Persisted order", schedule.OrderPattern, UiTheme.Teal);
                AddRow(rows, "Fixed-N progress", $"{completed}/{totalSessions} valid independent sessions",
                    completed == totalSessions ? UiTheme.Good : UiTheme.Warn);
                AddRow(rows, "Primary power plan",
                    schedule.SchemaVersion >= 2
                        ? schedule.PowerPlanId[..Math.Min(8, schedule.PowerPlanId.Length)] + " · fixed-N"
                        : "Legacy schedule · not power planned",
                    schedule.SchemaVersion >= 2 ? UiTheme.Teal : UiTheme.Warn);
                AddRow(rows, "OA72 interaction plan",
                    schedule.SchemaVersion >= 4
                        ? schedule.CrossFactorPowerPlanId[..Math.Min(8, schedule.CrossFactorPowerPlanId.Length)] + $" · {crossFactorPowerPlan?.Endpoints.Count} endpoints"
                        : "Not registered for this schedule · interaction report stays exploratory",
                    schedule.SchemaVersion >= 4 ? UiTheme.Good : UiTheme.Warn);
                AddRow(rows, "Planned N per condition",
                    $"{schedule.TargetSessionsPerCondition} baseline + {schedule.TargetSessionsPerCondition} candidate",
                    UiTheme.Text);
                AddRow(rows, "Next profile", nextCondition == "A" ? "BASELINE A" : nextCondition == "B" ? "CANDIDATE B" : "COMPLETE",
                    nextCondition == "COMPLETE" ? UiTheme.Good : UiTheme.Text);
                AddRow(rows, "Warm-up / minimum rest",
                    $"{schedule.WarmupSeconds:0.##} s / {schedule.MinimumRestSeconds:0.##} s", UiTheme.Text);
                AddRow(rows, "Last valid session",
                    schedule.LastCompletedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv) ?? "Not started", UiTheme.Dim);

                if (completed < totalSessions)
                {
                    var start = new Button
                    {
                        Text = "START NEXT ORDERED SESSION",
                        CustomMinimumSize = new Vector2(300 * k, 46 * k),
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    };
                    start.Pressed += () =>
                        Main.I.StartMode(() => new RawAccelSynchronousSettingsFinderMode(schedule.ScheduleId,jump:Jump));
                    rows.AddChild(start);
                }
            }
            else
            {
                bool eligible = false;
                string explanation;
                if (stage == RawAccelSyncProfileOrder.StageScreening)
                {
                    bool hasBaseline = groupRecords.Any(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0);
                    bool hasPreview = groupRecords.Any(x => !x.IsBaseline && !x.IsHoldout
                        && x.Metrics.ValidBlocks > 0
                        && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal));
                    bool planIncludesCandidate = powerPlan != null
                        && powerPlan.CandidateIds.Contains(candidateId, StringComparer.Ordinal);
                    bool crossFactorPlanReady = !usesOa72 || crossFactorPowerPlan != null
                        && RawAccelSyncCrossFactorPowerPlanning.Validate(crossFactorPowerPlan, groupId, out _)
                        && crossFactorPowerPlan.CandidateIds.Contains(candidateId, StringComparer.Ordinal);
                    eligible = hasBaseline && hasPreview && !groupRecords.Any(x => x.IsHoldout)
                        && planIncludesCandidate && crossFactorPlanReady;
                    explanation = eligible
                        ? $"Primary and interaction Power/MDE plans are locked. Effective fixed N={effectiveTargetSessions} per condition; exploratory previews are not included in the analysis."
                        : !hasBaseline || !hasPreview
                            ? "A valid exploratory baseline and one valid run for this candidate are required first. These previews are not included in the analysis."
                            : powerPlan == null
                                ? "Register and lock the six-primary-endpoint Power plan first."
                                : usesOa72 && !crossFactorPlanReady
                                    ? "Register the separate 30-endpoint OA72 interaction Power/MDE plan before starting any scheduled run."
                                    : !planIncludesCandidate
                                        ? "This candidate is not part of the immutable primary comparison family. Start a new baseline group to add it."
                                        : "This candidate cannot be scheduled under the current immutable plans.";
                }
                else
                {
                    var screeningSchedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId)
                        .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
                    var margins = RawAccelSyncSettingsHistory.LoadNonInferiorityMargins(groupId);
                    var screeningRecords = RawAccelSyncSettingsHistory.OrderScreeningRecords(groupRecords, groupId)
                        .Where(x => x.Metrics.ValidBlocks > 0).ToArray();
                    var provisional = screeningRecords.Length > 0
                        ? RawAccelSyncSettingsHistory.SelectForHoldout(
                            RawAccelSyncSettingsHistory.AggregateCandidates(screeningRecords),
                            powerPlan, RawAccelSyncSettingsHistory.LoadTaskPriorityPolicy(groupId))
                        : null;
                    bool isWinner = powerPlan != null
                        && RawAccelSyncSettingsHistory.CompleteScreeningFamily(screeningSchedules, powerPlan, screeningRecords, effectiveTargetSessions)
                        && string.Equals(provisional?.CandidateId, candidateId, StringComparison.Ordinal);
                    bool screeningFixedNComplete = crossFactorPowerPlan == null
                        ? screeningSchedules.All(x => string.IsNullOrWhiteSpace(x.CrossFactorPowerPlanId)
                            && x.TargetSessionsPerCondition == powerPlan?.PlannedSessionsPerCondition)
                        : screeningSchedules.All(x => x.TargetSessionsPerCondition == effectiveTargetSessions
                            && string.Equals(x.CrossFactorPowerPlanId, crossFactorPowerPlan.PlanId, StringComparison.Ordinal));
                    eligible = powerPlan != null
                        && screeningSchedules.Length == powerPlan.CandidateIds.Count
                        && screeningSchedules.All(RawAccelSyncSettingsHistory.IsProfileOrderScheduleComplete)
                        && screeningSchedules.All(x => string.Equals(x.PowerPlanId, powerPlan.PlanId, StringComparison.Ordinal))
                        && screeningFixedNComplete
                        && margins != null
                        && isWinner;
                    explanation = eligible
                        ? $"This candidate is the current provisional screening winner. The six holdout margins are registered; create its separate fixed-N holdout order (N={Math.Max(effectiveTargetSessions, margins?.NiSessionsPerCondition ?? 0)} per condition)."
                        : powerPlan == null
                            ? "Register the power analysis and fixed-N stopping plan before order collection."
                            : margins == null
                                ? "Register all six non-inferiority margins first."
                                : screeningSchedules.Length != powerPlan.CandidateIds.Count
                                    || screeningSchedules.Any(x => !RawAccelSyncSettingsHistory.IsProfileOrderScheduleComplete(x))
                                    ? "Complete every pre-registered fixed-N screening order before creating a holdout order."
                                    : isWinner
                                        ? "Holdout order is not available yet."
                                        : "Only the current provisional screening winner can receive a holdout schedule.";
                }

                rows.AddChild(Paragraph(L.T(explanation), UiTheme.Body, 13, eligible ? UiTheme.Text : UiTheme.Dim));
                if (eligible)
                {
                    var fields = new GridContainer
                    {
                        Columns = GetViewportRect().Size.X < 1050 ? 1 : 2,
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    };
                    rows.AddChild(fields);

                    LineEdit AddDurationField(string label)
                    {
                        var row = new HBoxContainer
                        {
                            SizeFlagsHorizontal = SizeFlags.ExpandFill,
                            CustomMinimumSize = new Vector2(0, 42 * k),
                        };
                        row.AddChild(new Label
                        {
                            Text = label,
                            AutowrapMode = TextServer.AutowrapMode.WordSmart,
                            CustomMinimumSize = new Vector2(210 * k, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            SizeFlagsHorizontal = SizeFlags.ExpandFill,
                        });
                        var input = new LineEdit
                        {
                            PlaceholderText = "Required · seconds",
                            CustomMinimumSize = new Vector2(130 * k, 36 * k),
                            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
                        };
                        row.AddChild(input);
                        fields.AddChild(row);
                        return input;
                    }

                    var warmup = AddDurationField("Unscored warm-up");
                    var rest = AddDurationField("Minimum rest between sessions");
                    var create = new Button
                    {
                        Text = stage == RawAccelSyncProfileOrder.StageScreening
                            ? "CREATE SCREENING ORDER"
                            : "CREATE HOLDOUT ORDER",
                        CustomMinimumSize = new Vector2(250 * k, 44 * k),
                    };
                    var status = new Label
                    {
                        Text = "Enter both durations. Values are required and become immutable after schedule creation.",
                        AutowrapMode = TextServer.AutowrapMode.WordSmart,
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    };
                    create.Pressed += () =>
                    {
                        bool validWarmup = double.TryParse(warmup.Text, NumberStyles.Float, Inv, out double warmupSeconds)
                            && double.IsFinite(warmupSeconds) && warmupSeconds > 0;
                        bool validRest = double.TryParse(rest.Text, NumberStyles.Float, Inv, out double restSeconds)
                            && double.IsFinite(restSeconds) && restSeconds > 0;
                        if (!validWarmup || !validRest)
                        {
                            status.Text = "Enter finite positive values for both durations. No defaults are assumed.";
                            return;
                        }

                        if (RawAccelSyncSettingsHistory.TryCreateProfileOrderSchedule(
                                groupRecords, candidateId, stage, warmupSeconds, restSeconds,
                                out _, out string reason))
                            Rebuild();
                        else
                            status.Text = reason;
                    };
                    rows.AddChild(create);
                    rows.AddChild(status);
                }
            }

            body.AddChild(stagePanel);
        }

        AddStage(RawAccelSyncProfileOrder.StageScreening);
        AddStage(RawAccelSyncProfileOrder.StageHoldout);
        body.AddChild(Paragraph(L.T(
            "Sequence order alternates between ABBA-BAAB and BAAB-ABBA as schedules are created. A is the unchanged baseline; B is this one-parameter candidate. The same target-layout seed is used across profiles within the stage. Each session requires manual profile confirmation, rest and an unscored warm-up. The active kernel driver is not verified by the app."),
            UiTheme.Body, 12, UiTheme.Dim));
        return panel;
    }

    Control BuildTaskPriorityPolicyPanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        float k)
    {
        var panel = new VPanel
        {
            Title = "PRE-REGISTER PLAYER TASK PRIORITY",
            Caption = "BALANCED · FLICK PRIORITY · TRACKING PRIORITY · IMMUTABLE BEFORE SCREENING",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);

        var plan = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        var policy = RawAccelSyncSettingsHistory.LoadTaskPriorityPolicy(groupId);
        bool fileExists = RawAccelSyncSettingsHistory.TaskPriorityPolicyFileExists(groupId);
        var schedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId);
        bool collectionStarted = schedules.Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId));

        if (policy != null)
        {
            AddRow(body, "Task-priority policy", policy.PriorityMode + " · REGISTERED / LOCKED", UiTheme.Good);
            AddRow(body, "Registered weights",
                $"Flick {policy.FlickWeightPercent:0.###}% · Micro {policy.MicroWeightPercent:0.###}% · Tracking {policy.TrackingWeightPercent:0.###}%",
                UiTheme.Teal);
            AddRow(body, "Player rationale", policy.Rationale, UiTheme.Text);
            AddRow(body, "Registered",
                policy.RegisteredUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv), UiTheme.Dim);
            body.AddChild(Paragraph(L.T(RawAccelSyncTaskPriority.WeightingMethod),
                UiTheme.Body, 12, UiTheme.Text));
            body.AddChild(Paragraph(L.T(RawAccelSyncTaskPriority.GuardrailPolicy),
                UiTheme.Body, 12, UiTheme.Warn));
            body.AddChild(Paragraph(L.T(
                "The utility score is shown only for candidates on the objective Pareto frontier. Each task score is expressed in registered MDE units; it does not alter the primary endpoints, fixed-N sample target, confidence intervals or holdout non-inferiority analysis."),
                UiTheme.Body, 12, UiTheme.Dim));
            return panel;
        }

        if (fileExists)
        {
            body.AddChild(Paragraph(L.T(
                "A task-priority policy file exists but is invalid or was registered too late. It cannot be overwritten. Preserve the experiment history and investigate the stored policy; do not make another policy for this group."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }

        if (collectionStarted)
        {
            body.AddChild(Paragraph(L.T(
                "This experiment already contains a counterbalanced order or holdout data but has no pre-registered task-priority policy. It remains Pareto-only; task priorities cannot be added retrospectively. Start a new baseline group to use this feature."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }

        if (plan == null)
        {
            body.AddChild(Paragraph(L.T(
                "Register the six-endpoint power analysis and fixed-N stopping plan first. Then choose task priorities before creating the first screening order."),
                UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        bool hasBaseline = groupRecords.Any(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0);
        var candidateIds = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .Select(x => x.CandidateId).Distinct(StringComparer.Ordinal).ToArray();
        bool hasCompletePreviewFamily = hasBaseline
            && candidateIds.OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(plan.CandidateIds.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal);
        if (!hasCompletePreviewFamily)
        {
            body.AddChild(Paragraph(L.T(
                "Complete the valid exploratory baseline and one valid preview for every candidate in the locked power plan before registering task priorities."),
                UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        body.AddChild(Paragraph(L.T(
            "Choose the player's task preference before any screening result is collected. Balanced uses exactly one third per task. Flick-priority and Tracking-priority require three positive user-entered weights totalling 100%, with the selected task strictly heavier than the other two. There is no automatic default."),
            UiTheme.Body, 13, UiTheme.Text));

        var choice = new OptionButton
        {
            CustomMinimumSize = new Vector2(360 * k, 38 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Selected = -1,
        };
        choice.AddItem("Select priority policy…", 0);
        choice.AddItem("Balanced · equal task weights", 1);
        choice.AddItem("Flick priority · custom weights", 2);
        choice.AddItem("Tracking priority · custom weights", 3);
        body.AddChild(choice);

        LineEdit AddWeightField(string label, string placeholder)
        {
            var row = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 42 * k),
            };
            row.AddChild(new Label
            {
                Text = label + " · %",
                CustomMinimumSize = new Vector2(220 * k, 0),
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var input = new LineEdit
            {
                PlaceholderText = placeholder,
                CustomMinimumSize = new Vector2(150 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            };
            row.AddChild(input);
            body.AddChild(row);
            return input;
        }

        var flickWeight = AddWeightField("Flick weight", "Required for priority modes");
        var microWeight = AddWeightField("Micro weight", "Required for priority modes");
        var trackingWeight = AddWeightField("Tracking weight", "Required for priority modes");
        var rationale = new LineEdit
        {
            PlaceholderText = "Required · why this task priority reflects your playstyle",
            CustomMinimumSize = new Vector2(420 * k, 38 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        body.AddChild(rationale);

        var save = new Button
        {
            Text = "SAVE AND LOCK TASK PRIORITIES",
            CustomMinimumSize = new Vector2(320 * k, 44 * k),
        };
        var status = new Label
        {
            Text = "Select a policy, enter its required weights and provide a rationale.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        save.Pressed += () =>
        {
            string mode = choice.GetSelectedId() switch
            {
                1 => RawAccelSyncTaskPriority.Balanced,
                2 => RawAccelSyncTaskPriority.FlickPriority,
                3 => RawAccelSyncTaskPriority.TrackingPriority,
                _ => "",
            };
            if (mode.Length == 0)
            {
                status.Text = "Select Balanced, Flick-priority or Tracking-priority. No default is assumed.";
                return;
            }
            if (string.IsNullOrWhiteSpace(rationale.Text))
            {
                status.Text = "Enter the reason for this task-priority choice.";
                return;
            }

            double flick = 100.0 / 3.0;
            double micro = 100.0 / 3.0;
            double tracking = 100.0 / 3.0;
            if (mode != RawAccelSyncTaskPriority.Balanced
                && (!double.TryParse(flickWeight.Text, NumberStyles.Float, Inv, out flick) || !double.IsFinite(flick)
                    || !double.TryParse(microWeight.Text, NumberStyles.Float, Inv, out micro) || !double.IsFinite(micro)
                    || !double.TryParse(trackingWeight.Text, NumberStyles.Float, Inv, out tracking) || !double.IsFinite(tracking)))
            {
                status.Text = "Enter all three task weights as finite numbers.";
                return;
            }

            var registered = new RawAccelSyncTaskPriorityPolicy(
                1, groupId, DateTimeOffset.UtcNow, mode, flick, micro, tracking, rationale.Text.Trim());
            if (!RawAccelSyncTaskPriority.Validate(registered, groupId, out string validationReason))
            {
                status.Text = validationReason;
                return;
            }
            if (RawAccelSyncSettingsHistory.TrySaveTaskPriorityPolicy(groupRecords, registered, out string saveReason))
                Rebuild();
            else
                status.Text = saveReason;
        };
        body.AddChild(save);
        body.AddChild(status);
        body.AddChild(Paragraph(L.T(RawAccelSyncTaskPriority.WeightingMethod),
            UiTheme.Body, 12, UiTheme.Dim));
        body.AddChild(Paragraph(L.T(RawAccelSyncTaskPriority.GuardrailPolicy),
            UiTheme.Body, 12, UiTheme.Warn));
        return panel;
    }

    Control BuildAcquisitionPolicyPanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        float k)
    {
        var panel = new VPanel
        {
            Title = "15.5 · PRE-REGISTER TASK-SPECIFIC STABLE ACQUISITION",
            Caption = "FLICK 80 ms · MICRO / TRACKING PLAYER-DEFINED · IMMUTABLE BEFORE SCHEDULED SESSIONS",
            K = k,
        };
        var body = VBox(6 * k);
        panel.AddChild(body);

        var policy = RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(groupId);
        bool fileExists = RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(groupId);
        var schedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(groupId);
        bool collectionStarted = schedules.Count > 0
            || RawAccelSyncFactorialInteraction.HasStudyForSourceGroup(groupId)
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                || !string.IsNullOrWhiteSpace(x.InteractionStudyId));

        body.AddChild(Paragraph(L.T(
            "Stable acquisition is the first target entry followed by uninterrupted in-target dwell. First entry, first centre crossing, click, and post-reversal re-acquisition remain separate events. Flick keeps the prototype's existing 80 ms rule; choose Micro dwell, Tracking dwell, and post-exit Tracking re-acquisition dwell explicitly. There is no universal duration or silent default."),
            UiTheme.Body, 12, UiTheme.Text));

        if (policy != null)
        {
            AddRow(body, "Acquisition criteria", "REGISTERED / LOCKED", UiTheme.Good);
            AddRow(body, "Flick stable dwell", $"{policy.FlickStableDwellMs:0.###} ms · existing rule", UiTheme.Text);
            AddRow(body, "Micro stable dwell", $"{policy.MicroStableDwellMs:0.###} ms", UiTheme.Text);
            AddRow(body, "Tracking stable dwell", $"{policy.TrackingStableDwellMs:0.###} ms", UiTheme.Text);
            AddRow(body, "Tracking stable re-acquisition dwell", $"{policy.TrackingReacquisitionDwellMs:0.###} ms after a real exit", UiTheme.Text);
            AddRow(body, "Player rationale", policy.Rationale, UiTheme.Text);
            AddRow(body, "Registered", policy.RegisteredUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv), UiTheme.Dim);
            body.AddChild(Paragraph(L.T(
                "These values are embedded in every new run record and reused by scheduled screening, holdout, and factorial sessions. They do not alter the six pre-registered primary power endpoints."),
                UiTheme.Body, 12, UiTheme.Dim));
            return panel;
        }

        if (fileExists)
        {
            body.AddChild(Paragraph(L.T(
                "An acquisition-policy file exists but failed validation or was registered after a schedule. It cannot be overwritten. Preserve the history and investigate the file, or start a new baseline group."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }
        if (collectionStarted)
        {
            body.AddChild(Paragraph(L.T(
                "This group already contains scheduled / holdout / factorial sessions without a valid acquisition policy. Those legacy sessions may be completed under their original protocol, but Micro / Tracking stable-acquisition fields will remain unavailable. Criteria cannot be assigned retrospectively; start a new baseline group for 15.5-controlled comparisons."),
                UiTheme.Body, 13, UiTheme.Warn));
            return panel;
        }
        var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout
                && x.Metrics.ValidBlocks > 0 && x.DriverProfileManuallyConfirmed)
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        if (baseline == null)
        {
            body.AddChild(Paragraph(L.T(
                "Complete a valid, manually confirmed baseline session first. Register the acquisition policy after exploratory baseline / preview sessions and before creating any counterbalanced order or factorial study."),
                UiTheme.Body, 13, UiTheme.Dim));
            return panel;
        }

        LineEdit AddDwellField(string label, string helper)
        {
            var row = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 42 * k),
            };
            row.AddChild(new Label
            {
                Text = label + " · ms",
                CustomMinimumSize = new Vector2(280 * k, 0),
                VerticalAlignment = VerticalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            });
            var input = new LineEdit
            {
                PlaceholderText = helper,
                CustomMinimumSize = new Vector2(150 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            };
            row.AddChild(input);
            body.AddChild(row);
            return input;
        }

        var microDwell = AddDwellField("Micro stable dwell", "Required · no default");
        var trackingDwell = AddDwellField("Tracking stable dwell", "Required · no default");
        var reacquisitionDwell = AddDwellField("Tracking re-acquisition dwell", "Required · no default");
        var rationale = new LineEdit
        {
            PlaceholderText = "Required · rationale for these task-specific dwell criteria",
            CustomMinimumSize = new Vector2(460 * k, 38 * k),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        body.AddChild(rationale);
        body.AddChild(Paragraph(L.T(
            "Enter finite values greater than 0 and no greater than the 20,000 ms Tracking task window. A timestamp gap greater than three local sample intervals breaks a continuous dwell; missing time is never counted as stable."),
            UiTheme.Body, 12, UiTheme.Dim));

        var save = new Button
        {
            Text = "SAVE AND LOCK ACQUISITION CRITERIA",
            CustomMinimumSize = new Vector2(340 * k, 44 * k),
        };
        var status = new Label
        {
            Text = "Enter all three task-specific durations and the rationale. Flick remains fixed at 80 ms.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        save.Pressed += () =>
        {
            if (!double.TryParse(microDwell.Text, NumberStyles.Float, Inv, out double microMs)
                || !double.TryParse(trackingDwell.Text, NumberStyles.Float, Inv, out double trackingMs)
                || !double.TryParse(reacquisitionDwell.Text, NumberStyles.Float, Inv, out double reacquisitionMs))
            {
                status.Text = "Enter all three dwell durations as finite numbers in milliseconds. No defaults are assumed.";
                return;
            }
            if (string.IsNullOrWhiteSpace(rationale.Text))
            {
                status.Text = "Enter the reason these thresholds represent stable control for each task.";
                return;
            }
            var registered = new RawAccelSyncAcquisitionPolicy(
                1, groupId, DateTimeOffset.UtcNow,
                RawAccelSyncAcquisitionPolicyValidation.ExistingFlickStableDwellMs,
                microMs, trackingMs, reacquisitionMs, rationale.Text.Trim());
            if (!RawAccelSyncAcquisitionPolicyValidation.Validate(registered, groupId, out string validationReason))
            {
                status.Text = validationReason;
                return;
            }
            if (RawAccelSyncSettingsHistory.TrySaveAcquisitionPolicy(groupRecords, registered, out string saveReason))
                Rebuild();
            else
                status.Text = saveReason;
        };
        body.AddChild(save);
        body.AddChild(status);
        return panel;
    }

    Control BuildNonInferiorityMarginsPanel(
        string groupId,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        RawAccelSyncNonInferiorityMargins? registered,
        float k)
    {
        bool hasHoldout = groupRecords.Any(x => x.IsHoldout);
        bool editable = registered == null && !hasHoldout;
        var panel = new VPanel
        {
            Title = "PRE-REGISTER HOLDOUT NON-INFERIORITY MARGINS",
            Caption = registered != null
                ? "LOCKED · registered before holdout"
                : hasHoldout
                    ? "LOCKED · this group already contains holdout data"
                    : "REQUIRED BEFORE THE FIRST H RUN · values are immutable once saved",
            K = k,
        };
        var stack = panel.Stack(12);
        var fields = new GridContainer
        {
            Columns = GetViewportRect().Size.X < 1050 ? 1 : 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        stack.AddChild(fields);

        LineEdit AddField(string label, double? value, string unit)
        {
            var row = new HBoxContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 42 * k),
            };
            var caption = new Label
            {
                Text = label + " · " + unit,
                CustomMinimumSize = new Vector2(280 * k, 0),
                VerticalAlignment = VerticalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var input = new LineEdit
            {
                Text = value?.ToString("0.###", Inv) ?? "",
                PlaceholderText = "Required",
                Editable = editable,
                CustomMinimumSize = new Vector2(130 * k, 36 * k),
                SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            };
            row.AddChild(caption);
            row.AddChild(input);
            fields.AddChild(row);
            return input;
        }

        var flickHit = AddField("Flick hit-rate allowed drop", registered?.FlickHitRateDropPercentagePoints, "pp");
        var microHit = AddField("Micro hit-rate allowed drop", registered?.MicroHitRateDropPercentagePoints, "pp");
        var flickOver = AddField("Flick overshoot allowed increase", registered?.FlickOvershootIncreasePercentagePoints, "pp");
        var flickUnder = AddField("Flick underreach allowed increase", registered?.FlickUnderreachIncreasePercentagePoints, "pp");
        var microEndpoint = AddField("Micro endpoint-error allowed increase", registered?.MicroEndpointErrorIncreaseRadii, "R");
        var trackingError = AddField("Tracking normalized-error allowed increase", registered?.TrackingNormalizedErrorIncreaseRadii, "R");

        var laterDay = new CheckBox
        {
            Text = "New layout + uninterrupted holdout ≥24 h after screening",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            ButtonPressed = registered?.RequireLaterDay ?? false,
            Disabled = !editable,
        };
        stack.AddChild(laterDay);
        var primary = RawAccelSyncSettingsHistory.LoadPowerPlan(groupId);
        var planNi = new CheckBox
        {
            Text = "Plan holdout N for all six non-inferiority margins",
            ButtonPressed = registered?.NiSessionsPerCondition != null,
            Disabled = !editable || primary == null,
        };
        stack.AddChild(planNi);
        stack.AddChild(Paragraph(L.T(registered?.NiSessionsPerCondition is { } n
            ? $"NI planning target {n} per condition. Holdout uses the larger of this and screening N."
            : "Optional after primary registration. Assumes equal true means and the registered session SDs. Uses the six adjusted intervals, splitting the allowed power shortfall across all six. Requires positive margins. Preview the resulting N before locking."),
            UiTheme.Body, 12, UiTheme.Dim));
        if (registered?.RequireLaterDay == true
            && RawAccelSyncSettingsHistory.EarliestHoldout(groupRecords, groupId) is { } earliest)
            stack.AddChild(Paragraph(L.T($"Earliest start based on completed screening sessions: {earliest.ToLocalTime():yyyy-MM-dd HH:mm} local time."),
                UiTheme.Body, 13, UiTheme.Text));
        var note = new Label
        {
            Text = registered != null
                ? $"Registered {registered.RegisteredUtc.ToLocalTime():yyyy-MM-dd HH:mm}. The policy cannot be edited after registration."
                : hasHoldout
                    ? "Margins cannot be added retrospectively after holdout results exist. Create a new baseline group and register margins before H."
                    : "pp = absolute percentage points (for example, 2 means 2 pp). R = target radii. Choose practical tolerances before seeing holdout results; these are not confidence intervals or power targets.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        stack.AddChild(note);

        if (editable)
        {
            var actions = new HFlowContainer();
            var save = new Button
            {
                Text = "SAVE AND LOCK SIX MARGINS",
                CustomMinimumSize = new Vector2(260 * k, 44 * k),
            };
            var status = new Label
            {
                Text = "All six values are required. Rates use percentage points; error margins use R.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var preview = new Button { Text = "PREVIEW N" };
            void ReadPolicy(bool persist)
            {
                bool ReadMargin(LineEdit input, out double value) =>
                    double.TryParse(input.Text, NumberStyles.Float, Inv, out value) && double.IsFinite(value);

                if (!ReadMargin(flickHit, out double flickHitValue)
                    || !ReadMargin(microHit, out double microHitValue)
                    || !ReadMargin(flickOver, out double flickOverValue)
                    || !ReadMargin(flickUnder, out double flickUnderValue)
                    || !ReadMargin(microEndpoint, out double microEndpointValue)
                    || !ReadMargin(trackingError, out double trackingErrorValue))
                {
                    status.Text = "Enter all six margins as finite numbers. No default is assumed.";
                    return;
                }

                var policy = new RawAccelSyncNonInferiorityMargins(
                    laterDay.ButtonPressed ? 2 : 1, groupId, DateTimeOffset.UtcNow,
                    flickHitValue, microHitValue, flickOverValue, flickUnderValue,
                    microEndpointValue, trackingErrorValue, laterDay.ButtonPressed);
                if (!RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(policy, groupId, out string validation))
                {
                    status.Text = validation;
                    return;
                }
                if (planNi.ButtonPressed)
                {
                    int? required = primary == null ? null : RawAccelSyncNonInferiority.PlanSessions(primary, policy);
                    if (required == null)
                    {
                        status.Text = "Cannot estimate NI power. Check the registered pilot SDs and use positive margins supported by your study.";
                        return;
                    }
                    policy = policy with { SchemaVersion = 3, NiSessionsPerCondition = required };
                }
                if (!persist)
                {
                    int primaryN = primary?.PlannedSessionsPerCondition ?? 0;
                    int interactionN = RawAccelSyncCrossFactorPowerPlanning.Load(groupId)?.PlannedSessionsPerCondition ?? 0;
                    int target = Math.Max(Math.Max(primaryN, interactionN), policy.NiSessionsPerCondition ?? 0);
                    status.Text = primaryN == 0 ? "Register the primary power plan first."
                        : $"Holdout N per profile with current plans = {target}. A later interaction registration may raise this target.";
                    return;
                }
                if (RawAccelSyncSettingsHistory.TrySaveNonInferiorityMargins(groupRecords, policy, out string reason))
                    Rebuild();
                else
                    status.Text = reason;
            }
            preview.Pressed += () => ReadPolicy(false);
            save.Pressed += () => ReadPolicy(true);
            actions.AddChild(preview);
            actions.AddChild(save);
            stack.AddChild(actions);
            stack.AddChild(status);
        }

        return panel;
    }

    void AddRow(VBoxContainer rows, string label, string value, Color tint) =>
        AddDetailRow(rows, label, value, tint);
}

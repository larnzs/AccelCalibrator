using System.Globalization;
using Godot;
using ValTrainer.Core;
using ValTrainer.Modes;

namespace ValTrainer.UI;

/// <summary>Separate history and recommendation view for Synchronous Settings Finder experiment groups.</summary>
public partial class RawAccelSyncSettingsHistoryScreen : ScreenBase
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    protected override void Build()
    {
        float k = K;
        var root = Margins(VBox(14 * k), 44 * k, 26 * k, 44 * k, 28 * k);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        var col = (VBoxContainer)root.GetChild(0);

        var header = HBox(14 * k);
        var heading = Heading("SYNCHRONOUS SETTINGS HISTORY",
            "BASELINE GROUPS · TASK METRICS · PARETO · INDEPENDENT HOLDOUT");
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(heading);
        header.AddChild(Btn("BACK TO RAW ACCEL", VButton.Look.Secondary,
            Main.I.ShowRawAccelSensFinder, 210, 46, 15));
        header.AddChild(Btn("BACK", VButton.Look.Primary, Main.I.ShowMenu, 110, 46, 16));
        col.AddChild(header);

        var records = RawAccelSyncSettingsHistory.Load();
        if (records.Count == 0)
        {
            col.AddChild(Paragraph(L.T("No Synchronous experiments have been saved. Start by activating the intended Raw Accel profile externally, then press B in the Finder to create the baseline for a calibration stage."),
                UiTheme.Body, 15, UiTheme.Dim));
            return;
        }

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        col.AddChild(scroll);
        var body = VBox(12 * k);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);

        var groups = records.GroupBy(x => x.ExperimentGroupId, StringComparer.Ordinal)
            .OrderByDescending(g => g.Where(x => x.IsBaseline).Select(x => x.CreatedUtc).DefaultIfEmpty(DateTimeOffset.MinValue).Max())
            .ToArray();

        foreach (var group in groups)
        {
            var groupRecords = group.OrderBy(x => x.CreatedUtc).ToArray();
            var baseline = groupRecords.FirstOrDefault(x => x.IsBaseline);
            var recommendation = RawAccelSyncSettingsHistory.Recommendation(groupRecords);
            var candidates = RawAccelSyncSettingsHistory.AggregateCandidates(groupRecords);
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
                recommendation.Status.Contains("confirmed", StringComparison.OrdinalIgnoreCase) ? UiTheme.Good : UiTheme.Warn);
            AddRow(summary, "Baseline candidate", baseline?.CandidateId ?? "Missing",
                baseline == null ? UiTheme.Warn : UiTheme.Teal);
            AddRow(summary, "Screening / holdout runs",
                $"{groupRecords.Count(x => !x.IsHoldout)} / {groupRecords.Count(x => x.IsHoldout)}", UiTheme.Text);
            AddRow(summary, "Pareto candidates", recommendation.ParetoCandidateIds.Count.ToString(Inv), UiTheme.Text);
            AddRow(summary, "Selected candidate", recommendation.CandidateId ?? "No unique winner",
                recommendation.CandidateId == null ? UiTheme.Warn : UiTheme.Good);
            AddRow(summary, "Confidence", recommendation.Confidence,
                recommendation.Confidence == "High" ? UiTheme.Good : UiTheme.Warn);
            foreach (string reason in recommendation.Reasons)
                summary.AddChild(Paragraph(L.T("· " + reason), UiTheme.Body, 13, UiTheme.Text));
            foreach (string tradeoff in recommendation.Tradeoffs)
                summary.AddChild(Paragraph(L.T("TRADE-OFF · " + tradeoff), UiTheme.Body, 13, UiTheme.Dim));
            body.AddChild(stagePanel);

            foreach (var candidate in candidates.OrderByDescending(x => x.ValidBlocks))
            {
                var candidateRecords = groupRecords.Where(x => x.CandidateId == candidate.CandidateId)
                    .OrderByDescending(x => x.CreatedUtc).ToArray();
                var latest = candidateRecords[0];
                var axis = latest.Profile.X;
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
                AddRow(rows, "Gain", axis.Gain ? "ON" : "OFF", axis.Gain ? UiTheme.Good : UiTheme.Text);
                AddRow(rows, "Motivity / Gamma", $"{axis.Motivity:0.###} / {axis.Gamma:0.###}", UiTheme.Text);
                AddRow(rows, "Sync Speed", axis.SyncSpeed.ToString("0.###", Inv), UiTheme.Teal);
                AddRow(rows, "Smooth", axis.Smooth.ToString("0.###", Inv), UiTheme.Text);
                AddRow(rows, "Mouse Sensor DPI", latest.MouseSensorDpi.ToString(Inv), UiTheme.Text);
                AddRow(rows, "DPI normalization / Device DPI",
                    $"{latest.DpiResolution.Normalization} / {latest.DpiResolution.RawAccelDeviceDpi?.ToString("0.###", Inv) ?? "Unknown"}", UiTheme.Text);
                AddRow(rows, "Sync Speed reference bracket", latest.DpiResolution.Bracket is { } bracket
                    ? $"{bracket.Minimum:0.###} – {bracket.Maximum:0.###} · Domain ×{latest.DpiResolution.DomainScale:0.###}" : "Unknown", UiTheme.Text);
                AddRow(rows, "Game Sensitivity", latest.GameSensitivity.ToString("0.0000000000", Inv), UiTheme.Text);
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
                AddRow(rows, "Trial sequence seed",
                    latest.TrialSeed.ToString(Inv), UiTheme.Text);
                AddRow(rows, "Flick hit / overshoot / underreach",
                    $"{candidate.FlickHitRate?.ToString("P1", Inv) ?? "—"} / {candidate.FlickOvershootRate?.ToString("P1", Inv) ?? "—"} / {candidate.FlickUnderreachRate?.ToString("P1", Inv) ?? "—"}", UiTheme.Text);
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
                AddRow(rows, "Tracking error / jitter RMS",
                    $"{candidate.TrackingNormalizedErrorRms?.ToString("0.000 R", Inv) ?? "—"} / {candidate.TrackingJitterRms?.ToString("0.000 R", Inv) ?? "—"}", UiTheme.Text);
                AddRow(rows, "Independent runs / valid samples",
                    $"{candidate.ValidBlocks} / {candidate.DroppedSamples}", UiTheme.Text);

                var curveAxis = RawAccelSyncAxis.Create(axis.Gain, axis.Motivity, axis.Gamma, axis.SyncSpeed, axis.Smooth);
                var curve = RawAccelSynchronousSettingsFinder.SummarizeCurve(curveAxis, axis.SyncSpeed, latest.Profile.RangeX);
                AddRow(rows, "10–90% transition speed",
                    curve.TransitionStartSpeed is { } lo && curve.TransitionEndSpeed is { } hi
                        ? $"{lo:0.###} – {hi:0.###}" : "Not resolved", UiTheme.Text);
                AddRow(rows, "Transition width ratio", curve.TransitionWidthRatio?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                AddRow(rows, "Steepest transition speed", curve.SteepestTransitionSpeed?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                AddRow(rows, "Maximum response elasticity", curve.MaximumResponseElasticity?.ToString("0.###", Inv) ?? "—", UiTheme.Text);
                body.AddChild(card);
            }
        }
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
}

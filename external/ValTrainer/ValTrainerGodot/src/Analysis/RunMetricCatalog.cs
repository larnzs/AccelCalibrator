using System.Globalization;
using Godot;
using ValTrainer.UI;

namespace ValTrainer.Analysis;

/// <summary>Human-readable definitions for every metric emitted by RunAnalysis (and derived aggregation fields).</summary>
public sealed record RunMetricDefinition(string Key, string Family, string Label, string Unit, string Description);

/// <summary>
/// One shared glossary for Rewind, Coach, Issues, Sensitivity History and Stats.
/// Attach() uses Godot's styled native hover tooltip; the custom Rewind canvas uses the same descriptions in its popup.
/// </summary>
public static class RunMetricCatalog
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static readonly Dictionary<string, (string Label, string Unit, string Description)> Exact =
        new(StringComparer.Ordinal)
    {
        ["run.secs"] = ("Run duration", "s", "Elapsed recording time for the analysed run. This is the valid session span, not a reaction-time metric."),
        ["sensfinder.sens"] = ("Tested sensitivity", "sens", "The sensitivity attached to the completed Sens Finder result. Sens changes during the test, so this value is not aggregated into ordinary skill ratings."),
        ["sensfinder.conf"] = ("Sensitivity confidence", "score", "Confidence returned by the Sens Finder comparison for the selected sensitivity. It describes the comparison evidence, not the player's overall aim rank."),

        ["flick.n"] = ("Analysed flicks", "trials", "Number of engagements that produced a usable flick analysis. Always interpret the rate metrics with this sample count."),
        ["flick.n5"] = ("Flicks ≥ 5°", "trials", "Number of analysed flicks whose angular target amplitude was at least five degrees."),
        ["flick.amp_deg"] = ("Mean flick amplitude", "°", "Mean angular distance from the initial crosshair direction to the target centre at engagement start."),
        ["flick.r_deg"] = ("Mean target radius", "°", "Mean angular radius of the targets used in the analysed flick engagements."),
        ["flick.n_prim"] = ("Primary flick samples", "trials", "Number of engagements with a measurable primary movement onset and endpoint."),
        ["flick.mt_ms"] = ("Primary flick time", "ms", "Median time from the first purposeful movement toward a target until the primary flick reaches its endpoint. Does not include the later correction / settle stage."),
        ["flick.peak_dps"] = ("Peak angular speed", "°/s", "Median peak camera angular speed during the primary flick. It measures the fastest part of the observed aim movement."),
        ["flick.peak_cms"] = ("Peak hand-speed estimate", "cm/s", "Median estimated hand speed at the peak of a flick, inferred from the game's observable movement model. It is not a USB-measured physical mouse speed."),
        ["flick.end_err_pct"] = ("Flick endpoint error", "%", "Median endpoint error expressed as a percentage of the required target distance. Sign is retained internally; positive values generally indicate overshoot and negative values undershoot."),
        ["flick.n_still"] = ("Stationary-target samples", "trials", "Number of primary flicks against stationary targets. Over / undershoot and gain are restricted to these samples so leading a moving target is not mislabelled as overshoot."),
        ["flick.gain"] = ("Flick movement gain", "ratio", "Primary movement distance divided by the distance required to reach the target. 1.00 is exact; above 1.00 means the hand moved farther than required; below 1.00 means it stopped short. Only stationary targets are included."),
        ["flick.perp_deg"] = ("Perpendicular path error", "°", "Median sideways deviation of the flick path from the ideal straight line to the target. Larger values indicate a less direct path even when the endpoint is accurate."),
        ["flick.curv"] = ("Path curvature", "ratio", "Curvature of the observed primary flick trajectory. Higher values indicate a more bent / winding path relative to the direct route."),
        ["flick.eta_p"] = ("Primary path efficiency", "ratio", "Straight-line distance to the primary endpoint divided by the actual path length. 1.00 is perfectly straight; lower values mean more of the movement path was spent travelling sideways or curving."),
        ["flick.end_y_deg"] = ("Vertical endpoint error", "°", "Mean vertical error at the end of the primary flick. Negative values mean the crosshair ended below the target centre."),
        ["flick.n_low"] = ("Flicks ending low", "trials", "Number of primary flick endpoints that finished more than one target radius below the target centre."),
        ["flick.n_over"] = ("Overshoot count", "trials", "Number of stationary-target primary flicks that crossed beyond the target edge in the direction of travel. This is a count, not a percentage; compare it with flick.n_still."),
        ["flick.n_under"] = ("Undershoot count", "trials", "Number of stationary-target primary flicks that stopped short of the near target edge. Compare it with flick.n_still."),
        ["flick.n_off"] = ("Off-target flick endpoints", "trials", "Number of stationary-target primary flicks ending outside the target, combining overshoots and undershoots."),
        ["flick.mean_overshoot_deg"] = ("Mean overshoot depth", "°", "Average angular distance past the far edge of the target for flicks classified as overshoots. This is edge penetration, not error from target centre."),
        ["flick.mean_overshoot_pct"] = ("Mean overshoot depth", "%", "Average overshoot depth as a percentage of the original required flick distance. Useful for comparing different target amplitudes."),
        ["flick.mean_undershoot_deg"] = ("Mean undershoot depth", "°", "Average angular distance remaining between the primary endpoint and the near edge of the target for flicks classified as undershoots."),
        ["flick.n_small"] = ("Small flick samples", "trials", "Number of stationary-target flicks below the 25° amplitude split used for the small-flick gain breakdown."),
        ["flick.gain_small"] = ("Small-flick gain", "ratio", "Mean movement gain for stationary-target flicks below 25°. Compare with flick.gain_large to see whether control changes with target amplitude."),
        ["flick.n_large"] = ("Large flick samples", "trials", "Number of stationary-target flicks at or above the 25° amplitude split."),
        ["flick.gain_large"] = ("Large-flick gain", "ratio", "Mean movement gain for stationary-target flicks at or above 25°. Compare with flick.gain_small."),
        ["flick.anticip"] = ("Anticipatory starts", "trials", "Number of primary flicks that began less than 100 ms after an unpredictable target appeared. This may indicate anticipation rather than a genuine visual reaction."),
        ["flick.onset_n"] = ("Reaction-onset samples", "trials", "Number of unpredictable target appearances with a valid movement-onset time between 100 and 1000 ms."),
        ["flick.onset_ms"] = ("Flick onset time", "ms", "Median time from an unpredictable target appearance to the first purposeful aim movement. It is a movement-onset measure, not the complete time to hit."),
        ["flick.n_hit"] = ("Static-target hits", "trials", "Number of static-target primary flick engagements that ended in a hit. Used for correction, settle, dwell and efficiency metrics."),
        ["flick.nc"] = ("Mean correction count", "corrections", "Average number of corrective submovements after the primary flick and before the successful hit."),
        ["flick.tc_ms"] = ("Settle time", "ms", "Median time from the end of the primary flick until the crosshair settles on the target for the successful hit. It excludes the primary flick itself."),
        ["flick.dwell_ms"] = ("On-target dwell", "ms", "Median time the crosshair remained on the target before the click / hit. A high dwell can indicate hesitation after aim has already arrived."),
        ["flick.eta"] = ("Total path efficiency", "ratio", "Straight-line distance to the target divided by the total path length through the primary flick and its corrections. 1.00 is the ideal direct path."),
        ["flick.ttk_ms"] = ("Time to hit", "ms", "Median elapsed time from the engagement's start to the successful hit for static targets."),
        ["flick.n_corr"] = ("Correction samples", "corrections", "Total corrective submovements observed across successful static-target engagements."),
        ["flick.corr_amp_deg"] = ("Correction amplitude", "°", "Median angular size of an individual corrective movement after the primary flick."),
        ["flick.corr_amp_r"] = ("Correction amplitude", "target radii", "Median corrective movement size divided by the target radius, allowing comparison across different target sizes."),
        ["flick.mt_ref_ms"] = ("Fitts reference time", "ms", "Estimated movement time at a Fitts index of difficulty of 4.7 bits. It normalizes movement time for target distance and width; it is a model reference, not a measured trial."),
        ["flick.fitts_b"] = ("Fitts slope", "ms/bit", "Slope of the movement-time versus Fitts index-of-difficulty fit. Larger values mean movement time rises more for each additional bit of difficulty."),
        ["flick.misses"] = ("Misses", "shots", "Number of misses observed during analysed flick engagements."),
        ["flick.premature"] = ("Premature shots", "shots", "Number of shots fired while the crosshair was still moving toward / across the target."),
        ["flick.premature_dps"] = ("Aim speed at premature shot", "°/s", "Median angular speed when a premature shot was fired. Higher values indicate a shot taken before the aim movement had settled."),
        ["flick.snap"] = ("No-micro shots", "shots", "Number of shots fired directly after the primary flick without a detectable micro-correction."),
        ["flick.snap_err_deg"] = ("No-micro shot error", "°", "Median angular distance from the target centre when the player fired immediately after the primary flick without a correction."),
        ["flick.n_first"] = ("First-shot samples", "shots", "Number of engagements for which a first shot and its target-relative error could be measured."),
        ["flick.first_hits"] = ("First-shot hits", "shots", "Number of engagements where the first shot hit the intended target."),
        ["flick.shot_err_deg"] = ("First-shot error", "°", "Median angular distance from the target centre to the first bullet's aim point. Includes both horizontal and vertical error."),
        ["flick.shot_err_r"] = ("First-shot error", "target radii", "Median first-shot error divided by target radius. 1.0 means the bullet aim point is one target radius from the centre."),
        ["flick.precision_deg"] = ("First-shot precision", "° SD", "Standard deviation of first-shot angular error. Lower spread means more consistent first-shot placement; it is distinct from average accuracy."),
        ["flick.ttk_hit_ms"] = ("Time to hit", "ms", "Median engagement time from first appearance / sighting to the first successful hit."),
        ["flick.fsh_pct"] = ("First-shot hit rate", "%", "Percentage of engagements where the first shot hit. Always read with first-shot sample count."),
        ["flick.overshoot_share"] = ("Overshoot share", "%", "Share of off-target stationary-target flick endpoints classified as overshoots. Denominator is off-target endpoints, not all shots."),
        ["flick.under_share"] = ("Undershoot share", "%", "Share of off-target stationary-target flick endpoints classified as undershoots."),
        ["flick.snap_share"] = ("No-micro share", "%", "Share of misses attributed to shots fired immediately after the primary flick without a correction."),
        ["flick.premature_share"] = ("Premature-shot share", "%", "Share of misses attributed to firing while the crosshair was still moving."),
        ["flick.low_share"] = ("Low-endpoint share", "%", "Share of primary flicks that ended below the target-height tolerance."),
        
        ["head.n_first"] = ("Head first-shot samples", "shots", "Number of first-shot observations on head-sized targets (angular radius ≤ 1.2°)."),
        ["head.first_hits"] = ("Head first-shot hits", "shots", "Number of first shots that hit the head-sized target subset."),
        ["head.fsh_pct"] = ("Head first-shot hit rate", "%", "Percentage of first shots that hit in the head-sized target subset."),
        ["head.n_hit"] = ("Head-sized target hits", "trials", "Number of successful static-target engagements against head-sized targets."),
        ["head.tc_ms"] = ("Head-target settle time", "ms", "Median settle time for successful head-sized target engagements."),
        ["head.nc"] = ("Head-target corrections", "count", "Mean corrective submovements for successful head-sized target engagements."),

        ["track.secs"] = ("Tracking duration", "s", "Total valid time spent in the tracking segment."),
        ["track.ontarget"] = ("Tracking on-target time", "%", "Percentage of valid tracking frames where the crosshair remained inside the moving target's angular radius."),
        ["track.ontarget_tier"] = ("Tracking tier", "tier", "Benchmark-normalized tracking rating for the selected difficulty. The raw on-target percentage remains the underlying measurement."),
        ["track.vdrift_deg"] = ("Vertical tracking drift", "°", "Mean vertical drift of the crosshair relative to the moving target. Positive and negative direction follow the target-relative pitch convention."),
        ["track.r_deg"] = ("Tracking target radius", "°", "Mean angular radius of the moving target during the tracking segment."),
        ["track.tau_ms"] = ("Tracking response time", "ms", "Estimated temporal lag between target motion and the crosshair response."),
        ["track.tau_corr"] = ("Tracking lag correlation", "correlation", "Correlation used to estimate the time offset between target movement and player correction. Higher correlation makes the lag estimate more reliable."),
        ["track.jitter"] = ("Tracking jitter", "°", "High-frequency residual movement of the crosshair around its smooth tracking path. High jitter can indicate unstable micro-corrections."),
        ["track.lag_deg"] = ("Mean tracking lag", "°", "Mean angular distance the crosshair trails behind the moving target during steady movement."),
        ["track.lag_r"] = ("Tracking lag", "target radii", "Tracking lag normalized by target radius. 1.0 means the crosshair trails by one full target radius."),
        ["track.lag_all_deg"] = ("Overall tracking lag", "°", "Lag estimate including all valid tracking frames, not only the steady-motion stretches."),
        ["track.reversals"] = ("Target direction changes", "count", "Number of target direction reversals detected during the tracking segment."),
        ["track.reacq_ms"] = ("Reacquisition time", "ms", "Median time required for the crosshair to return to the target after a direction reversal."),
        ["track.overrun_deg"] = ("Tracking overrun", "°", "Angular distance the crosshair carries past the target when the target reverses direction."),
        ["track.overrun_r"] = ("Tracking overrun", "target radii", "Tracking overrun normalized by target radius."),
        ["track.overrun_excess_deg"] = ("Excess tracking overrun", "°", "Overrun distance beyond the target radius tolerance after a direction reversal."),

        ["xhair.n"] = ("Crosshair sightings", "sightings", "Number of valid enemy / target sightings used for crosshair placement analysis. Sightings far beyond the 60° view cone are excluded."),
        ["xhair.pitch_deg"] = ("Vertical placement error", "°", "Mean signed vertical crosshair error at enemy appearance. Negative values indicate the crosshair is below the target / head reference."),
        ["xhair.pitch_abs_deg"] = ("Absolute vertical placement error", "°", "Median magnitude of vertical crosshair placement error, avoiding cancellation between too-high and too-low sightings."),
        ["xhair.below"] = ("Crosshair below target", "sightings", "Number of sightings where the crosshair was vertically below the configured target / head reference."),
        ["xhair.below_pct"] = ("Low crosshair share", "%", "Percentage of valid sightings where crosshair placement was below the target / head reference."),
        ["xhair.gated"] = ("View-cone gate applied", "flag", "1 indicates that only sightings inside the 60° view-cone gate were used for this placement statistic."),
        ["xhair.nh"] = ("Horizontal placement samples", "sightings", "Number of sightings eligible for horizontal crosshair placement analysis in this drill."),
        ["xhair.err_deg"] = ("Horizontal placement error", "°", "Median left/right angular distance between crosshair and enemy at appearance."),
        ["xhair.err_ref_deg"] = ("Normalized horizontal placement error", "°", "Horizontal error normalized by the drill's benchmark factor to make placement difficulty more comparable across modes."),
        ["xhair.h_deg"] = ("Horizontal target angle", "°", "Median horizontal angular size / distance term used to interpret the target's position relative to the crosshair."),
        ["xhair.on_head"] = ("On-head placements", "sightings", "Number of eligible sightings where the crosshair was already within the head-sized target radius."),
        ["xhair.on_head_pct"] = ("On-head placement rate", "%", "Percentage of eligible sightings where crosshair placement was already within the head-sized target radius."),

        ["move.stops"] = ("Movement stops", "events", "Number of recorded movement-stop events used for counter-strafe / release timing analysis."),
        ["move.counter"] = ("Counter-strafe stops", "events", "Number of stop events classified as counter-strafes rather than simple movement release."),
        ["move.counter_pct"] = ("Counter-strafe share", "%", "Percentage of recorded stops classified as counter-strafes."),
        ["move.stop_ms"] = ("Time to accurate stop", "ms", "Average time from movement stopping input to reaching the game's accurate-movement threshold."),
        ["move.shots"] = ("Movement shot samples", "shots", "Number of shots in modes where movement accuracy is analysed."),
        ["move.moving"] = ("Shots while moving", "shots", "Number of shots fired while player ground speed exceeded the movement threshold."),
        ["move.moving_shot_pct"] = ("Moving-shot share", "%", "Percentage of shots fired while the player was still moving."),
        ["move.early"] = ("Early shots after stop", "shots", "Shots fired shortly after a movement-stop event, inside the configured early-shot window."),
        ["move.early_shot_pct"] = ("Early-shot share", "%", "Percentage of shots fired within the early window after a stop event."),
        ["move.moving_speed"] = ("Speed during moving shots", "m/s", "Mean player ground speed for shots that were fired while moving."),

        ["spray.n"] = ("Spray samples", "sprays", "Number of sprays with enough recorded bullets to analyse the control segment."),
        ["spray.v"] = ("Vertical spray residual", "°", "Mean vertical deviation of the later spray bullets from the intended target line. Positive means above; negative means below."),
        ["spray.v_abs"] = ("Absolute vertical spray residual", "°", "Mean absolute vertical spray deviation; unlike signed residual it does not cancel upward and downward errors."),
        ["spray.h"] = ("Horizontal spray residual", "° RMS", "Root-mean-square sideways deviation beyond the gun's expected random spread."),
        ["spray.delay_n"] = ("Spray correction timing samples", "sprays", "Number of sprays with a measurable start time for the pull-down correction."),
        ["spray.delay_ms"] = ("Spray correction delay", "ms", "Median delay from the start of the spray until the player began the compensating pull-down movement."),

        ["react.n"] = ("Reaction samples", "events", "Number of valid reaction trials with a measured response between 80 and 1500 ms."),
        ["react.ms"] = ("Reaction time", "ms", "Median elapsed time from the reaction cue to the recorded response. It measures reaction latency, not flick travel time."),
        ["react.early"] = ("Early clicks", "events", "Number of clicks recorded before the valid reaction response window."),

        ["flash.n"] = ("Flash events", "events", "Number of incoming flash events included in the Flash Dodge analysis."),
        ["flash.dodge_pct"] = ("Flash dodge score", "%", "Weighted dodge outcome: fully dodged events contribute 100%, partial outcomes 50%, and fully flashed outcomes 0%."),
        ["flash.flashed_pct"] = ("Fully flashed share", "%", "Percentage of flash events where the player was fully affected by the flash."),
        ["flash.turn_n"] = ("Flash turn samples", "events", "Number of flash events with a measurable turn-away response time."),
        ["flash.turn_ms"] = ("Flash turn-away time", "ms", "Mean time from the flash cue to the recorded turn-away response."),
        ["flash.dodge_tier"] = ("Flash dodge tier", "tier", "Benchmark-normalized flash-dodge rating for the selected difficulty."),

        ["speed.n"] = ("Speed score samples", "events", "Number of valid speed-score observations."),
        ["speed.score_min"] = ("Minimum speed score", "score", "Lowest recorded speed-drill score in the current run's analysed segment."),
        ["speed.tier"] = ("Speed tier", "tier", "Benchmark-normalized speed-drill rating for the selected difficulty."),

        ["clutch.n"] = ("Clutch engagements", "engagements", "Number of clutch engagements used in the clutch movement / tracking breakdown."),
        ["clutch.glides"] = ("Slow glides", "engagements", "Number of large target turns handled as slow glides rather than decisive flicks."),
        ["clutch.overflicks"] = ("Clutch overflicks", "engagements", "Number of clutch engagements where the primary flick carried beyond a stationary / predictable target."),
        ["clutch.glide_pct"] = ("Glide share", "%", "Percentage of measured clutch engagements classified as slow glides."),
        ["clutch.mt90_ms"] = ("90th-percentile movement time", "ms", "90th-percentile movement time for clutch flicks, highlighting slower tail cases rather than only the median."),
        ["clutch.track_secs"] = ("Clutch tracking time", "s", "Total time spent in the clutch tracking portion."),
        ["clutch.track_on"] = ("Clutch tracking on-target", "%", "Percentage of clutch tracking frames where the crosshair stayed within the target radius."),
    };

    static readonly Dictionary<string, string> FamilyDescriptions = new(StringComparer.Ordinal)
    {
        ["run"] = "Run-level context and timing. It describes this recorded session, not a skill rating by itself.",
        ["sensfinder"] = "Sensitivity Finder output. Sensitivity can change inside the run, so treat this as an experiment result rather than an ordinary fixed-sensitivity performance run.",
        ["flick"] = "Flick and micro-control metrics. They describe target acquisition, primary movement path, overshoot / undershoot, corrections, click timing and first-shot precision.",
        ["head"] = "Head-sized target subset. These metrics only use targets whose angular radius is small enough for head-precision benchmarks.",
        ["track"] = "Continuous tracking metrics. Tracking uses lag, on-target time, jitter, direction reversals and reacquisition; it must not be reduced to the stationary-target Flick overshoot rule.",
        ["xhair"] = "Crosshair placement metrics. They measure where the crosshair was when an opponent or target first appeared, before the engagement flick.",
        ["move"] = "Movement and counter-strafe metrics. They relate player movement state, stop timing and shot timing; they are not mouse acceleration measurements.",
        ["spray"] = "Spray-control metrics. They measure vertical and horizontal recoil compensation over a multi-bullet spray.",
        ["react"] = "Reaction timing metrics. These measure the delay between a cue and the first recorded response.",
        ["flash"] = "Flash-response metrics. They measure whether and how quickly the player turned away from an incoming flash.",
        ["speed"] = "Speed-drill results and their benchmark tier.",
        ["clutch"] = "Clutch-specific movement, glide and tracking results.",
    };

    static readonly string[] Families = { "run", "sensfinder", "flick", "head", "track", "xhair", "move", "spray", "react", "flash", "speed", "clutch" };

    public static IEnumerable<RunMetricDefinition> For(IReadOnlyDictionary<string, float> values) =>
        values.Keys.Select(Get).OrderBy(x => Array.IndexOf(Families, x.Family)).ThenBy(x => x.Label, StringComparer.Ordinal);

    public static RunMetricDefinition Get(string key)
    {
        string family = key.Contains('.') ? key[..key.IndexOf('.')] : "run";
        if (Exact.TryGetValue(key, out var item))
            return new RunMetricDefinition(key, family, item.Label, item.Unit, item.Description);
        string label = string.Join(" ", key.Split('.').Last().Split('_').Select(x => x.Length == 0 ? x : char.ToUpperInvariant(x[0]) + x[1..]));
        string unit = key.EndsWith("_ms", StringComparison.Ordinal) ? "ms"
            : key.EndsWith("_deg", StringComparison.Ordinal) ? "°"
            : key.EndsWith("_pct", StringComparison.Ordinal) ? "%"
            : key.EndsWith("_dps", StringComparison.Ordinal) ? "°/s"
            : key.EndsWith("_cms", StringComparison.Ordinal) ? "cm/s"
            : key.EndsWith("_r", StringComparison.Ordinal) ? "target radii"
            : "value";
        string description = FamilyDescriptions.TryGetValue(family, out var familyText)
            ? $"{label}. {familyText}"
            : $"{label}. A metric emitted by the run-analysis pipeline.";
        return new RunMetricDefinition(key, family, label, unit, description);
    }

    public static string FamilyLabel(string family) => family.ToUpperInvariant() switch
    {
        "RUN" => "RUN CONTEXT",
        "SENSFINDER" => "SENS FINDER",
        "FLICK" => "FLICK & MICRO",
        "HEAD" => "HEAD PRECISION",
        "TRACK" => "TRACKING",
        "XHAIR" => "CROSSHAIR PLACEMENT",
        "MOVE" => "MOVEMENT",
        "SPRAY" => "SPRAY CONTROL",
        "REACT" => "REACTION",
        "FLASH" => "FLASH RESPONSE",
        "SPEED" => "SPEED DRILLS",
        "CLUTCH" => "CLUTCH",
        _ => family.ToUpperInvariant(),
    };

    public static string Format(string key, float value)
    {
        if (!float.IsFinite(value)) return "—";
        string number = value.ToString("0.##", Inv);
        string unit = Get(key).Unit;
        return unit switch
        {
            "%" => $"{number}%",
            "ms" => $"{number} ms",
            "°" => $"{number}°",
            "°/s" => $"{number}°/s",
            "° SD" => $"{number}°",
            "° RMS" => $"{number}°",
            "m/s" => $"{number} m/s",
            "s" => $"{number} s",
            "target radii" => $"{number}× R",
            "trials" or "shots" or "events" or "count" or "sprays" or "corrections" or "engagements" or "sightings" => value.ToString("0", Inv),
            _ => number + (unit == "value" ? "" : $" {unit}"),
        };
    }

    public static string Tooltip(string key)
    {
        var d = Get(key);
        return $"{d.Label}  ·  {d.Unit}\\n{d.Description}\\nMetric key: {d.Key}";
    }

    public static void Attach(Control control, string key)
    {
        control.TooltipText = Tooltip(key);
    }
    /// <summary>Maps visible technical labels to a short learner-facing tooltip for every game screen.</summary>
    public static string? TooltipForVisibleText(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        string value = label.Trim().ToUpperInvariant();
        if (value.Contains("AIM ACCURACY") || value.Contains("TARGET-HITBOX"))
            return "Time-weighted share of valid same-target Replay intervals where the recorded aim-ray centre is inside the target's angular hitbox. Each interval is weighted by its elapsed time; frame count alone is not used. The crosshair artwork itself is not rasterized, so this measures centre-ray inclusion rather than visual line / dot overlap.";
        if (value.Contains("CENTERING QUALITY"))
            return "Time-weighted mean of max(0, 1 − target-normalized error) × 100. A target-normalized error of 0 is at target centre and 1.0 is the hitbox edge. Unlike hit rate, this rewards how centrally the aim ray is placed.";
        if (value.Contains("LONGEST CONTINUOUS LOCK"))
            return "Longest uninterrupted time the aim-ray centre remained inside one target hitbox. Target changes, invalid timestamps and frame gaps above 250 ms break the streak.";
        if (value.Contains("REACQUISITION"))
            return "Counts re-entries into the same target hitbox after leaving it. For tracking this describes regained lock; for other drills it is presented alongside first acquisition delay.";
        if ((value.Contains("MICRO") && (value.Contains("UNDER") || value.Contains("OVER"))) || value.Contains("RAW ACCEL MICRO UNDER"))
            return "Raw Accel Micro undershoot is a directional target-geometry proxy from the game-space aim path. It is not physical hand movement or Raw Accel pre-driver input. The rate uses scored trials whose direction could be classified; a hit is classified as not undershot, while ambiguous / overshot misses are excluded.";
        if (value.Contains("EXTRA INFORMATION") || value.Contains("ULRAWMOUSE"))
            return "WM_INPUT ulExtraInformation is retained as a raw, unverified device-specific candidate. Raw Accel may encode original signed X/Y here when enabled for the matching device, but other devices / filters may use this field differently. Do not treat it as physical HID until device, profile and real-hardware correlation are validated.";
        if (value.Contains("APPLIED MOVEMENT") || value.Contains("OBSERVED ΔX") || value.Contains("SCREENRELATIVE") || value.Contains("POST-DRIVER"))
            return "Game-observed ScreenRelative / applied movement may already include Windows mouse-filter or Raw Accel driver transformation. It is not pre-driver physical hand movement or raw HID counts.";
        if (value.Contains("ACTIVE DRIVER PROFILE"))
            return "The application reads a settings.json snapshot but cannot independently verify which profile is currently active in the external kernel-mode Raw Accel driver.";
        if (value.Contains("DROPPED") && value.Contains("SAMPLE"))
            return "Dropped sample count. A non-zero value means the stored movement / event trace is incomplete; rates and timing should be interpreted with that loss.";
        if (value.Contains("POLLING") && (value.Contains("CONFIGURED") || value.Contains("HZ")))
            return "Configured polling-rate metadata supplied to ValTrainer. It is not a live measurement or hardware read-back of the USB polling rate.";
        if (value.Contains("DPI") && (value.Contains("CONFIGURED") || value.Contains("READ-BACK")))
            return "Configured DPI metadata. ValTrainer does not read the mouse sensor's hardware DPI directly, so this is not independently verified device state.";
        if (value.Contains("DEVICE PATH"))
            return "Windows Raw Input device path observed with this packet. It helps correlate a device within this system, but does not by itself prove that its ExtraInformation field contains original pre-driver counts.";
        if (value.Contains("UNDERSHOOT") || value.Contains("UNDERFLICK"))
            return "Undershoot: the primary aim movement stopped before crossing the near edge of a stationary target. Count and angular depth are reported separately; a miss alone is not automatically an undershoot.";
        if (value.Contains("OVERSHOOT") || value.Contains("OVERFLICK"))
            return "Overshoot: the primary aim path crossed the far edge of a stationary target. The report separates occurrence count, share of off-target endpoints and angular depth beyond the edge.";
        if (value.Contains("JITTER"))
            return "Jitter: small, rapid direction changes in the aim path. It is calculated from the recorded camera / target-relative trajectory and should be interpreted with sample count and frame timing.";
        if (value.Contains("LAG") || value.Contains("TRACK BEHIND"))
            return "Tracking lag: aim remains behind the moving target. Angular lag, normalized lag, response time and reacquisition are separate measurements.";
        if (value.Contains("OVERRUN") || value.Contains("TRACK OVER"))
            return "Tracking overrun: aim carries past the target after a direction change. It is distinct from stationary-target Flick / Micro overshoot.";
        if (value.Contains("REACQ"))
            return "Reacquisition time: elapsed time to regain the target after its direction changes. It should be considered alongside lag and reversal count.";
        if (value.Contains("SETTLE"))
            return "Settle time: time from the primary movement ending until aim becomes stable inside the target area. Longer settle can indicate extra corrections or overshoot.";
        if (value.Contains("DWELL"))
            return "Dwell time: time spent on target before the shot. A high value can reflect hesitation, but it is not automatically a sensitivity problem.";
        if (value.Contains("BASE SENS"))
            return "Base Sens: the game's base sensitivity before Raw Accel's velocity-dependent curve. With acceleration, effective sensitivity changes with movement speed, so a fixed cm/360 does not describe the whole profile.";
        if (value.Contains("CM/360"))
            return "cm/360: physical mouse travel needed for a 360-degree camera turn under a fixed sensitivity. It is meaningful for standard constant sensitivity, not as one fixed value for a velocity-dependent Raw Accel profile.";
        if (value.Contains("MOTIVITY"))
            return "Motivity: sets the low-speed / high-speed multiplier range of the Synchronous curve. It is not the final sensitivity and should be read with Sync Speed, Gamma and the selected mode.";
        if (value.Contains("GAMMA"))
            return "Gamma: shapes the logarithmic Synchronous transition around Sync Speed. It changes how quickly the curve moves between its low-speed and high-speed response.";
        if (value.Contains("SYNC SPEED"))
            return "Sync Speed: the reference input speed where the Synchronous LEGACY curve crosses multiplier 1.0, after Domain weighting.";
        if (value.Contains("JUMP INPUT"))
            return "Jump Input: the input-speed threshold where the Jump curve begins transitioning away from its base multiplier. Smooth controls how sharply the transition occurs.";
        if (value.Contains("JUMP OUTPUT"))
            return "Jump Output: the high-speed multiplier plateau in LEGACY mode. In GAIN mode the displayed gain is integrated over speed and approaches the configured output progressively.";
        if (value.Contains("DOMAIN"))
            return "Domain: scales input speed before evaluating the acceleration curve. It shifts where a given physical input speed lands on the curve.";
        if (value.Contains("RANGE"))
            return "Range: scales only the acceleration delta: 1 + (curve multiplier − 1) × Range. Zero disables the curve delta; one applies it unchanged.";
        if (value.Contains("HALF-LIFE"))
            return "Half-life: time required for a smoothing state to reduce the previous contribution by half. Input, Scale and Output half-lives affect different stages and are not interchangeable.";
        if (value.Contains("NORMALIZED") && value.Contains("RADIUS"))
            return "Normalized target error: angular distance from crosshair to target centre divided by target angular radius. 1.0× is one full target radius from centre.";
        if (value.Contains("ANGULAR ACCELERATION"))
            return "Camera angular acceleration: change in camera angular speed per second. It describes the in-game camera response, not physical acceleration of the user's hand.";
        if (value.Contains("ANGULAR JERK"))
            return "Camera angular jerk: change in angular acceleration per second. It can reveal abrupt starts, braking and oscillation in the recorded camera path.";
        if (value.Contains("P95"))
            return "P95: the 95th percentile. 95% of valid samples are at or below this value; it describes the upper tail without relying on a single maximum outlier.";
        if (value.Contains("CONFIDENCE") || value.Contains("STANDARD ERROR"))
            return "Uncertainty measure: it describes how precisely the observed result is estimated. A small performance difference with a large standard error is not a decisive winner.";
        if (value.Contains("LP NORM"))
            return "Lp Norm: controls how the Domain-weighted X/Y vector speeds are combined in Whole / Combined mode. p=2 is Euclidean magnitude; high p approaches the maximum axis component.";
        if (value.Contains("INPUT SPEED CAP"))
            return "Input Speed Cap: clamps the input-vector speed before Domain weighting. Zero means no configured cap. It is not a cap on camera speed or on the final multiplier.";
        if (value.Contains("OUTPUT DPI"))
            return "Output DPI: Raw Accel's output-DPI scaling relative to the configured input-device DPI. This is separate from the game's Base Sens.";
        if (value.Contains("ANGLE SNAP") || value.Contains("ROTATION"))
            return "Rotation / Angle Snap: transforms the input reference vector before curve evaluation. Non-zero values are currently reported as unsupported by the validated theoretical processor rather than approximated.";
        if (value.Contains("GAIN MODE") || value == "GAIN")
            return "Gain mode integrates the acceleration curve over all lower input speeds and divides by current speed. It therefore approaches its configured high-speed gain progressively instead of switching directly to the LEGACY multiplier.";
        if (value.Contains("SMOOTH") && !value.Contains("HALF-LIFE"))
            return "Curve Smooth controls the activation transition shape. It is distinct from Input Smooth Half-life, Scale Smooth Half-life and Output Smooth Half-life, which are stateful time filters.";
        if (value.Contains("FRAME RATE") || value == "FPS")
            return "Observed frame rate: number of rendered / captured game frames per second. It affects sample timing and should be considered when interpreting movement derivatives.";
        return null;
    }


}

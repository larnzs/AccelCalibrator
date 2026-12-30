namespace ValTrainer.Analysis;

/// <summary>Technical fallback guidance for historical issues whose current Coach diagnosis is no longer active.</summary>
public sealed record IssueGuidance(string Mechanism, string[] Steps);

public static class IssueGuidanceCatalog
{
    static readonly IReadOnlyDictionary<string, IssueGuidance> Items =
        new Dictionary<string, IssueGuidance>(StringComparer.Ordinal)
        {
            ["OVERSHOOT"] = new(
                "The primary aim path crossed beyond the far edge of a stationary target. This usually reflects excess approach speed, braking that starts too late, or an acceleration curve that produces more output than the movement phase can settle.",
                new[]
                {
                    "Separate the initial flick from the braking phase: begin decelerating before the crosshair reaches the target centre.",
                    "Run a short static-target drill at the same distance and reduce the initial movement amplitude until endpoint error stabilizes.",
                    "Compare the overshoot rate across Base Sens candidates while holding DPI, crosshair and the external Raw Accel profile constant.",
                    "Do not lower sensitivity solely from one miss; confirm the pattern across several target sizes and directions.",
                }),
            ["UNDERSHOOT"] = new(
                "The primary movement stopped before the near edge of the target. A miss alone is not enough to classify an undershoot; the target-relative path must remain short of the hitbox in the original approach direction.",
                new[]
                {
                    "Avoid adding an immediate second flick. Finish the first movement with a controlled, short correction.",
                    "Compare target-normalized endpoint error for small and large amplitudes; a consistent deficit suggests insufficient movement range or braking too early.",
                    "Test a nearby Base Sens candidate with identical acceleration and device settings, then confirm with a paired run.",
                    "Keep arm / wrist involvement and available pad travel consistent during the comparison.",
                }),
            ["JITTER"] = new(
                "Rapid small changes in aim direction occurred after the main movement. Jitter can come from repeated over-correction, unstable tracking cadence, excessive mouse grip tension, or noisy / uneven input sampling.",
                new[]
                {
                    "Use a smoother grip and reduce unnecessary finger pressure; keep the forearm supported without pinning the wrist.",
                    "Track a slow, predictable target without firing and aim for one continuous correction rather than repeated reversals.",
                    "Review sample timing and dropped-event counts before treating high-frequency oscillation as a motor-control issue.",
                    "Compare jitter only across sessions with the same frame-rate, mouse polling and surface conditions.",
                }),
            ["TRACK_BEHIND"] = new(
                "The crosshair remained behind a moving target during a sustained movement interval. This is pursuit lag: the aim response did not match target angular velocity or acceleration.",
                new[]
                {
                    "Start with a smooth, continuous tracking drill at a predictable target speed; prioritize matching target velocity over snapping to its centre.",
                    "Increase the correction gradually before the target changes direction; avoid waiting until the error becomes large.",
                    "Compare lag by target direction and speed. A directional bias may indicate an uneven movement range or inconsistent arm / wrist contribution.",
                    "Change Base Sens or Raw Accel parameters only after checking the measured target speed and frame timing.",
                }),
            ["TRACK_OVERRUN"] = new(
                "The crosshair passed the target after a direction change or during pursuit. This is tracking overrun, distinct from a static-target flick overshoot.",
                new[]
                {
                    "Reduce pursuit gain before direction reversals and let the target cross the reticle rather than chasing every pixel.",
                    "Practice steady tracking through predictable left / right reversals; keep the movement continuous and avoid abrupt wrist snaps.",
                    "Compare overrun and reacquisition time together. Lower overrun with very long reacquisition can indicate excessive braking.",
                    "Verify target speed and timing validity before changing sensitivity.",
                }),
            ["PREMATURE"] = new(
                "The shot occurred before the recorded target-relative path entered the hitbox. This can reflect anticipatory clicking, delayed visual confirmation, or a flick that has not settled.",
                new[]
                {
                    "Separate acquisition and firing: confirm that the reticle has entered the target before clicking.",
                    "Repeat the drill with a deliberate short dwell, then reduce that dwell only when first-shot accuracy remains stable.",
                    "Check first-shot error in target radii, not just total hit rate.",
                }),
            ["HESITATE"] = new(
                "The aim path contained a pause or delayed continuation during target acquisition. Hesitation can appear when the initial movement and final correction are not planned as one action.",
                new[]
                {
                    "Choose the target before beginning the movement and use one primary movement followed by one small correction.",
                    "Practice controlled target transitions at a pace where movement remains continuous.",
                    "Compare onset, movement time and correction count separately; do not treat all delay as slow motor speed.",
                }),
            ["SLOW_MICRO"] = new(
                "The final target-relative correction took longer than the reference band. This often reflects repeated micro-adjustments, a target that is difficult to acquire at the current angular scale, or unstable fine-motor control.",
                new[]
                {
                    "Reduce correction amplitude and use a single small movement into the hitbox.",
                    "Practice slow, small targets without firing; aim to enter the hitbox directly rather than oscillating around it.",
                    "Compare settle / first-entry time and click error alongside hit rate.",
                }),
            ["NO_MICRO"] = new(
                "The shot was taken without a recorded final correction after the primary movement. This is not automatically bad; it becomes an issue when first-shot error or miss rate remains high.",
                new[]
                {
                    "Use the first-shot error metric to decide whether an extra correction is actually needed.",
                    "When the primary movement already lands inside the hitbox, avoid adding unnecessary micro movement.",
                    "When it misses, train a small controlled correction before clicking.",
                }),
            ["CURVED"] = new(
                "The path deviated substantially from the direct target direction. A curved path may be appropriate for a moving target, but on static targets it can indicate an unnecessary correction or an inconsistent movement arc.",
                new[]
                {
                    "Use a direct movement toward static targets and keep the wrist relaxed during the transition.",
                    "Separate static flicks from tracking analysis; curved pursuit is not scored as a static flick error.",
                    "Compare curvature only across similar target amplitudes and starting offsets.",
                }),
            ["XHAIR_LOW"] = new(
                "The initial crosshair placement was below the target's expected engagement point. This is a placement issue rather than an in-fight tracking metric.",
                new[]
                {
                    "Set a consistent pre-aim height on the map's reference geometry before entering an angle.",
                    "Use the placement drill to compare target-centre error at first sighting, before the main correction begins.",
                    "Keep map, angle and target height consistent across repetitions.",
                }),
            ["XHAIR_WIDE"] = new(
                "The crosshair was too far from the expected target line when the target became visible. This increases the distance and time needed for the first correction.",
                new[]
                {
                    "Pre-aim the likely target lane rather than the centre of the empty screen.",
                    "Reduce the gap between the reticle and the expected exposure edge before moving into the angle.",
                    "Compare first-sighting distance separately from the speed of the subsequent flick.",
                }),
            ["RUN_GUN"] = new(
                "Shots were fired while the in-game movement state indicated the player was still moving. This can reduce first-shot precision in games with movement inaccuracy.",
                new[]
                {
                    "Separate the counter-strafe input from the firing input and confirm movement has settled before the shot.",
                    "Practice short stop-and-fire repetitions, then increase transition speed while monitoring shot error.",
                    "Check game movement flags and timestamps to ensure the finding is not caused by a replay timing gap.",
                }),
            ["CLUMSY_MOVE"] = new(
                "The movement stop or direction reversal was slower or less controlled than the reference. This can disturb the timing of the next aim action.",
                new[]
                {
                    "Practice short movement bursts followed by a deliberate stop before firing.",
                    "Keep the movement and aim phases separate until the stop is consistent, then combine them gradually.",
                    "Compare stop timing and crosshair error together.",
                }),
            ["SPRAY_VERT"] = new(
                "The vertical residual of the recorded spray deviated from the expected weapon pattern. It may reflect incomplete compensation or a different firing cadence.",
                new[]
                {
                    "Use a fixed wall and reproduce the same number of shots at the same cadence.",
                    "Compare early-burst and late-burst vertical residual separately.",
                    "Do not use a Raw Accel sensitivity change to solve a weapon recoil-control pattern.",
                }),
            ["SPRAY_HORIZ"] = new(
                "The horizontal residual of the spray exceeded the weapon's expected random spread band. It may reflect inconsistent compensation or an unsteady mouse path.",
                new[]
                {
                    "Repeat the same fixed-length spray and inspect the horizontal residual independently from vertical recoil.",
                    "Use a relaxed, consistent pull rather than correcting each bullet individually.",
                    "Separate weapon spread from camera / mouse movement before drawing a sensitivity conclusion.",
                }),
        };

    public static IssueGuidance? Get(string code) =>
        Items.TryGetValue((code ?? "").Trim().ToUpperInvariant(), out var guidance) ? guidance : null;
}

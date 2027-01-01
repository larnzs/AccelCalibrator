using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Modes;

/// <summary>
/// Dedicated, read-only Synchronous Settings Finder experiment. The user edits Raw Accel externally, manually confirms
/// the active profile, and runs a matched Flick / Micro / Tracking protocol. This mode never writes settings.json,
/// never changes G.TrialSens, and never transforms mouse input.
/// </summary>
public sealed class RawAccelSynchronousSettingsFinderMode : TrainingMode
{
    enum Phase { AwaitConfirmation, Warmup, ReadyToStart, Flick, Micro, Tracking, HumanFeedback, HumanRest, Complete, Blocked, Aborted }

    sealed record TrialCondition(
        string DistanceStratum, float DistanceMinimum, float DistanceMaximum,
        string SizeStratum, double TargetAngularRadiusDeg,
        string AmplitudeStratum, float AmplitudeMinimum, float AmplitudeMaximum,
        string DirectionStratum,
        int DesignRowIndex = -1,
        int DistanceLevel = -1,
        int SizeLevel = -1,
        int AmplitudeLevel = -1,
        int DirectionLevel = -1);

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int LegacyFlickTargetCount = 18;
    const int LegacyMicroTargetCount = 24;
    const float LegacyTrackingDuration = 20f;
    float trackingDuration = LegacyTrackingDuration;
    int flickTargetCount = LegacyFlickTargetCount;
    int microTargetCount = LegacyMicroTargetCount;
    string targetDesignId = "";
    string targetDesignValidationStatus = "";

    Phase phase;
    bool previousConfirm;
    bool previousHoldout;
    bool previousBaseline;
    bool previousDirectionKey;
    RawAccelTrackingDirection trackingDirection;
    bool previousRepeatBaseline;
    bool holdoutRun;
    bool baselineRun;
    bool repeatBaselineRun;
    string experimentGroupId = "";
    string experimentContextId = "";
    int trialSeed;
    Random trialRandom = new(1);
    int droppedSamples;
    bool manuallyConfirmed;
    bool profileChanged;
    float phaseStarted;
    float lastProfileCheck;
    string message = "";
    string profileSignature = "";
    readonly string requestedOrderScheduleId;
    bool directionalStudy;
    internal const string DirectionalPrefix = "directional-";
    readonly string requestedInteractionStudyId;
    RawAccelSyncFactorialInteractionPlan? interactionPlan;
    RawAccelSyncProfileOrderSchedule? orderSchedule;
    int orderSlotIndex = -1;
    string orderCondition = "";
    float warmupStarted;
    double orderRestElapsedSeconds;
    bool orderRestAcknowledged;
    readonly List<RawAccelSyncTaskExperience> humanFeedback = new();
    static readonly string[] HumanFeedbackLabels = { "Control quality", "Smoothness", "Confidence", "Effort", "Fatigue" };
    readonly int[] humanFeedbackRatings = new int[5];
    readonly bool[] previousHumanRatingKeys = new bool[8];
    string humanFeedbackTask = "";
    int humanFeedbackRatingIndex;
    bool humanFeedbackKeysArmed;
    bool previousHumanContinue;
    bool previousHumanRest;
    bool previousHumanInterruption;
    bool taskInterruptionKeyDown;
    bool currentTaskInterrupted;
    bool humanFeedbackInterrupted;
    DateTimeOffset humanFeedbackCapturedUtc;
    DateTimeOffset humanRestStartedUtc;
    int sensorDpi;
    float mousepadWidthCm;
    float mousepadHeightCm;
    string playstyle = "Hybrid";
    int gamePollingHz;
    double? rawAccelDefaultPollingHz;
    double? rawAccelMatchedPollingHz;
    bool? defaultConstantTimeInterval;
    bool? defaultPollTimeLock;
    double? defaultMinimumTimeMs;
    double? defaultMaximumTimeMs;
    bool? matchedPollTimeLock;
    double? matchedMinimumTimeMs;
    double? matchedMaximumTimeMs;
    RawAccelSettingsService.State? settingsState;
    RawAccelSettingsService.Device? matchedDevice;
    RawAccelSettingsService.Profile? rawProfile;
    RawAccelSyncProfile? profile;
    RawAccelSynchronousPreflight? preflight;
    Target target = null!;
    int targetId;
    float spawnTime;
    float timeout;
    float angularRadius;
    Vector2 initialError;
    Vector2 flickDirection;
    Vector2 previousError;
    Vector2 previousMovement;
    bool hasPreviousError;
    bool overshot;
    double maximumPastEdge;
    double pathLength;
    double directDistance;
    int corrections;
    int attempts;
    int successfulShots;

    int flickTrials;
    int flickHits;
    int flickOvershootCount;
    int flickUnderreachCount;
    int microTrials;
    int microHits;
    readonly List<double> flickTimes = new();
    readonly List<double> flickStableAcquisitionTimes = new();
    readonly List<double> flickOvershootDepth = new();
    readonly List<double> flickUnderreachDepth = new();
    readonly List<double> microEndpointError = new();
    readonly List<double> microCorrections = new();
    readonly List<double> microPathEfficiency = new();
    readonly List<double> trackingErrorSquared = new();
    readonly List<double> trackingJitterSquared = new();
    readonly List<double> trackingReversalErrors = new();

    TrialCondition[] flickConditions = Array.Empty<TrialCondition>();
    TrialCondition[] microConditions = Array.Empty<TrialCondition>();
    TrialCondition? activeTrialCondition;
    List<RawAccelSyncAimSample> currentTrialSamples = new();
    readonly List<RawAccelSyncTrialCapture> trialCaptures = new();
    readonly List<RawAccelSyncAimSample> trackingAimSamples = new();
    RawAccelSyncTrackingAnalysis? trackingAnalysis;
    IReadOnlyList<RawAccelSyncFittsThroughput> fittsThroughput = Array.Empty<RawAccelSyncFittsThroughput>();
    IReadOnlyList<RawAccelSyncStratumSummary> stratumSummaries = Array.Empty<RawAccelSyncStratumSummary>();
    int droppedCaptureSamples;
    float currentTargetWorldDistance;
    float currentTargetAmplitude;
    string currentDistanceStratum = "unknown";
    string currentSizeStratum = "unknown";
    string currentAmplitudeStratum = "unknown";
    string currentDirectionStratum = "unknown";

    float trackingCentreYaw;
    float trackingStartPitch;
    float trackingStartTime;
    float previousTargetVelocity;
    float trackingTargetDistance = 18f;
    float trackingTargetRadius = 0.14f;
    float trackingPreviousError;
    bool trackingHasPrevious;
    int trackingSampleIndex;
    IReadOnlyList<RawAccelSyncTrackingCrossFactorDesign.Condition> trackingCrossFactorSequence =
        Array.Empty<RawAccelSyncTrackingCrossFactorDesign.Condition>();
    IReadOnlyList<RawAccelSyncTrackingCrossFactorDesign.CellSummary> trackingCrossFactorCells =
        Array.Empty<RawAccelSyncTrackingCrossFactorDesign.CellSummary>();
    string trackingCrossFactorValidationStatus = "not-applicable";
    int trackingCurrentSequenceIndex = -1;
    float trackingPreviousYawOffset;
    float trackingRowTransitionStartOffset;

    RawAccelSyncTaskMetrics? metrics;
    RawAccelSyncAcquisitionPolicy? acquisitionPolicy;
    string candidateId = "";
    string? savedRecordPath;
    string abortReason = "";

    public RawAccelSynchronousSettingsFinderMode(
        string? orderScheduleId = null, string? interactionStudyId = null, bool directionalStudy = false)
    {
        this.directionalStudy = directionalStudy;
        requestedOrderScheduleId = orderScheduleId?.Trim() ?? "";
        requestedInteractionStudyId = interactionStudyId?.Trim() ?? "";
        if (requestedOrderScheduleId.Length > 0 && requestedInteractionStudyId.Length > 0)
            throw new ArgumentException("Select one persisted experiment schedule type.");
    }

    public override string Key => "rawaccel_sync_settings_finder";
    public override string Name => L.N("Synchronous Settings Finder");
    public override string Description => L.N("A separate, read-only Raw Accel Synchronous calibration protocol. Keep the external profile fixed for each run and compare candidate snapshots between runs.");
    public override string Category => L.N("Raw Accel");
    // This is a finite, multi-stage measurement protocol; task phases and registered fixed-N
    // schedules determine completion. The generic 120 s drill timer must never truncate a run.
    public override float Duration => 120f;
    public override bool Timed => false;
    public override bool ShowScore => false;
    public override bool UsesStandardRunHistory => false;
    public override Game.Skins.KillDrill KillDrill => Game.Skins.KillDrill.Measuring;
    public override bool SkinFxAllowed => false;
    public override AimFocus? Focus => target != null && GodotObject.IsInstanceValid(target)
        ? new AimFocus(targetId, target.GlobalPosition, target.Radius)
        : null;
    public override bool Done => phase is Phase.Complete or Phase.Blocked or Phase.Aborted;

    /// <summary>Best-effort task label at WM_INPUT receipt; it is not a packet-batch or target-trial timestamp.</summary>
    public string CurrentInputTaskLabel => phase switch
    {
        Phase.Flick => "Flick",
        Phase.Micro => "Micro",
        Phase.Tracking => "Tracking",
        _ => "Setup",
    };

    public override IEnumerable<string> HudLines()
    {
        if (preflight != null)
        {
            yield return L.F($"MOUSE SENSOR DPI  {sensorDpi}");
            yield return L.F($"GAME SENS  {RawAccelSynchronousSettingsFinder.FixedGameSensitivity:0.0000000000}");
            if (preflight.Dpi.Bracket is { } bracket)
            {
                if (directionalStudy && profile != null && RawAccelSynchronousSettingsFinder.VerticalBracket(
                        bracket, profile.DomainX, profile.DomainY) is { } vertical)
                    yield return L.F($"DIRECTIONAL LAB · REFERENCE X {bracket.Minimum:0.###}–{bracket.Maximum:0.###} · Y {vertical.Minimum:0.###}–{vertical.Maximum:0.###}");
                else yield return L.F($"SYNC SPEED RANGE  {bracket.Minimum:0.###} – {bracket.Maximum:0.###}");
            }
            yield return L.F($"OUTPUT DPI  {preflight.OutputDpi:0.###} / 1000");
            if (profile != null)
                yield return L.F($"PROFILE  {rawProfile?.Name} · {(profile.X.Gain ? "GAIN ON" : "GAIN OFF")}");
            if (profile != null)
                yield return L.F($"SYNCHRONOUS  Speed {profile.X.SyncSpeed:0.###} · Motivity {profile.X.Motivity:0.###} · Gamma {profile.X.Gamma:0.###} · Smooth {profile.X.Smooth:0.###}");
            if (directionalStudy && profile is { Combined: false })
                yield return L.F($"Y · Speed {profile.Y.SyncSpeed:0.###} · Motivity {profile.Y.Motivity:0.###} · Gamma {profile.Y.Gamma:0.###} · Smooth {profile.Y.Smooth:0.###}");
        }
        if (phase == Phase.AwaitConfirmation && baselineRun && orderSchedule == null)
            yield return L.F($"V · TRACKING DIRECTION  {trackingDirection} · locks for this group");
        if (phase == Phase.Flick) yield return L.F($"FLICK  {Math.Min(attempts, flickTargetCount)} / {flickTargetCount}");
        if (phase == Phase.Micro) yield return L.F($"MICRO  {Math.Min(attempts, microTargetCount)} / {microTargetCount}");
        if (targetDesignId == RawAccelSyncCrossFactorDesign.DesignId)
            yield return L.N("TARGET DESIGN · OA72 PAIRWISE BALANCED");
        if (phase == Phase.Tracking)
            yield return trackingCrossFactorSequence.Count > 0
                ? L.F($"TRACKING CROSS-FACTOR · {Math.Max(0, trackingCurrentSequenceIndex + 1)} / {trackingCrossFactorSequence.Count}")
                : L.N("TRACKING · FOLLOW THE MOVING TARGET");
        if (phase == Phase.HumanFeedback)
            yield return L.F($"PLAYER FEEDBACK · {humanFeedbackTask.ToUpperInvariant()} · {Math.Min(humanFeedbackRatingIndex, HumanFeedbackLabels.Length)}/{HumanFeedbackLabels.Length}");
        if (phase == Phase.HumanRest)
            yield return L.F($"REST BREAK · {Math.Max(0, (DateTimeOffset.UtcNow - humanRestStartedUtc).TotalSeconds):0} s");
        if (phase == Phase.AwaitConfirmation)
            yield return L.F($"TRIAL TYPE  {(interactionPlan != null ? $"FACTORIAL 2×2 · CELL {orderCondition}" : orderSchedule != null ? $"{orderSchedule.Stage} · {(orderCondition == "A" ? "BASELINE A" : "CANDIDATE B")}" : repeatBaselineRun ? "BASELINE REPEAT" : baselineRun ? "BASELINE" : holdoutRun ? "HOLDOUT" : "CANDIDATE SCREENING")}");
        if (orderSchedule != null)
        {
            int orderTotal = interactionPlan != null
                ? RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan)
                : RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule);
            string orderLabel = interactionPlan != null ? $"2×2 FACTORIAL · CELL {orderCondition}" : orderSchedule.OrderPattern;
            yield return L.F($"ORDER  {orderLabel} · SESSION {Math.Min(orderSlotIndex + 1, orderTotal)}/{orderTotal}");
            if (phase == Phase.Warmup)
                yield return L.F($"UNSCORED FAMILIARIZATION  {Math.Max(0, orderSchedule.WarmupSeconds - (Now - warmupStarted)):0} s");
            if (phase == Phase.ReadyToStart)
                yield return L.N("FAMILIARIZATION COMPLETE · PRESS P TO START SCORED TRIALS");
            if (phase == Phase.AwaitConfirmation && orderSchedule.LastCompletedUtc is { } previous)
            {
                double remaining = Math.Max(0, orderSchedule.MinimumRestSeconds - (DateTimeOffset.UtcNow - previous).TotalSeconds);
                if (remaining > 0)
                    yield return L.F($"REST REQUIRED  {remaining:0} s");
            }
        }
        if (phase == Phase.Aborted) yield return L.N("RUN ABORTED · PROFILE CHANGED");
        if (phase == Phase.Complete) yield return L.N("TEST COMPLETE");
        if (message.Length > 0) yield return message;
    }

    public override string? Prompt => phase switch
    {
        Phase.AwaitConfirmation when interactionPlan != null && orderSchedule != null =>
            L.F($"Factorial interaction session {orderSlotIndex + 1}/{RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan)} expects cell {orderCondition} ({RawAccelSyncFactorialInteraction.PairLabel(interactionPlan.FactorPair)}). Load that exact profile in Raw Accel, verify it yourself, then press P. The driver is not programmatically verified."),
        Phase.AwaitConfirmation when requestedInteractionStudyId.Length > 0 =>
            L.N("The saved factorial interaction study could not be loaded or is already complete. Return to Synchronous History."),
        Phase.AwaitConfirmation when orderSchedule != null =>
            L.F($"Scheduled {orderSchedule.Stage} session {orderSlotIndex + 1}/{RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule)}: condition {orderCondition} expects {(orderCondition == "A" ? "the exact baseline profile" : "the exact candidate profile")}. Load it in Raw Accel, verify it yourself, then press P. The driver is not programmatically verified."),
        Phase.AwaitConfirmation when requestedOrderScheduleId.Length > 0 =>
            L.N("The saved profile-order schedule could not be loaded. Return to Synchronous History."),
        Phase.AwaitConfirmation =>
            L.N("Check the profile in Raw Accel. Press B for a new baseline group, run one exploratory baseline, then run each candidate once. Create its persisted counterbalanced schedule in Synchronous History before collecting comparison sessions. R/H remain available for unscheduled legacy groups only."),
        Phase.Warmup => L.F($"Unscored familiarization. Practice freely with the scheduled profile for {orderSchedule?.WarmupSeconds:0.##} seconds; the timer must finish before scoring."),
        Phase.ReadyToStart => L.N("Familiarization is complete. Press P to begin the scored Flick / Micro / Tracking run."),
        Phase.Flick => L.N("Flick to the head and click once. Prioritize controlled stops, not speed alone."),
        Phase.Micro => L.N("Make small corrections, settle on the head, then click."),
        Phase.Tracking => L.N("Follow the moving target smoothly. Avoid chasing every small movement."),
        Phase.HumanFeedback => HumanFeedbackPrompt(),
        Phase.HumanRest => L.N("Rest as long as needed. Press P when you are ready; press I once to mark an interruption."),
        Phase.Blocked => L.N("Preflight or profile-order validation failed. Return to Synchronous History and resolve the listed requirements."),
        Phase.Aborted => L.N("The Raw Accel settings changed during the run. This result is discarded."),
        Phase.Complete when savedRecordPath == null => L.N("History could not be written. The run does not count."),
        Phase.Complete when metrics?.ValidBlocks == 0 => L.N("Capture invalid. Review the validation details before repeating the session."),
        Phase.Complete => message,
        _ => null,
    };

    protected override void Setup()
    {
        sensorDpi = Main.I.Settings.Dpi;
        mousepadWidthCm = Main.I.Settings.MousepadWidthCm;
        mousepadHeightCm = Main.I.Settings.MousepadHeightCm;
        playstyle = MousePlaystyle.Name(Main.I.Settings.MousePlaystyle);
        settingsState = RawAccelProfileStore.LoadState(Main.I.Settings.RawAccelSettingsPath);
        interactionPlan = requestedInteractionStudyId.Length > 0
            ? RawAccelSyncFactorialInteraction.Load(requestedInteractionStudyId) : null;
        orderSchedule = requestedOrderScheduleId.Length > 0
            ? RawAccelSyncSettingsHistory.LoadProfileOrderScheduleById(requestedOrderScheduleId) : null;
        if (requestedInteractionStudyId.Length > 0 || requestedOrderScheduleId.Length > 0)
            directionalStudy = (interactionPlan?.ExperimentContextId ?? orderSchedule?.ExperimentContextId)
                ?.StartsWith(DirectionalPrefix, StringComparison.Ordinal) == true;
        preflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            sensorDpi, Main.I.Sens, settingsState, Main.I.Settings.RawAccelSelectedProfile,
            Main.I.Settings.MouseSensorDpiConfirmed, directionalStudy);

        rawProfile = preflight.Profile;
        matchedDevice = preflight.MatchedDevice;
        gamePollingHz = Main.I.Settings.PollingHz;
        rawAccelDefaultPollingHz = settingsState?.DefaultPollingRateHz;
        rawAccelMatchedPollingHz = matchedDevice?.PollingRateHz;
        defaultConstantTimeInterval = settingsState?.DefaultConstantTimeInterval;
        defaultPollTimeLock = settingsState?.DefaultPollTimeLock;
        defaultMinimumTimeMs = settingsState?.DefaultMinimumTimeMs;
        defaultMaximumTimeMs = settingsState?.DefaultMaximumTimeMs;
        matchedPollTimeLock = matchedDevice?.PollTimeLock;
        matchedMinimumTimeMs = matchedDevice?.MinimumTimeMs;
        matchedMaximumTimeMs = matchedDevice?.MaximumTimeMs;
        if (!preflight.CanRun || rawProfile == null)
        {
            phase = Phase.Blocked;
            message = string.Join(" · ", preflight.BlockingReasons);
            Event("rawaccel_sync_preflight_blocked", preflight.BlockingReasons.Count, sensorDpi);
            return;
        }

        profile = RawAccelSyncProfile.FromSettingsProfile(rawProfile);
        profileSignature = Signature(profile, sensorDpi, preflight.Dpi, gamePollingHz,
            rawAccelDefaultPollingHz, rawAccelMatchedPollingHz, defaultConstantTimeInterval,
            defaultPollTimeLock, defaultMinimumTimeMs, defaultMaximumTimeMs,
            matchedPollTimeLock, matchedMinimumTimeMs, matchedMaximumTimeMs,
            mousepadWidthCm, mousepadHeightCm, playstyle);
        candidateId = CandidateId(profileSignature);
        // Only the opt-in study allows these fields to vary. Full signatures still
        // enforce the exact profile per slot and the one-parameter comparison guard.
        var contextProfile = directionalStudy ? profile with
        {
            LpNorm = profile.Combined ? 2 : profile.LpNorm,
            YxOutputDpiRatio = 1, LrOutputDpiRatio = 1, UdOutputDpiRatio = 1,
            RotationDegrees = 0, SnapDegrees = 0, InputSpeedCap = 0
        } : profile;
        experimentContextId = (directionalStudy ? DirectionalPrefix : "") + ContextId(contextProfile, sensorDpi, preflight.Dpi, gamePollingHz,
            rawAccelDefaultPollingHz, rawAccelMatchedPollingHz, defaultConstantTimeInterval,
            defaultPollTimeLock, defaultMinimumTimeMs, defaultMaximumTimeMs,
            matchedPollTimeLock, matchedMinimumTimeMs, matchedMaximumTimeMs,
            mousepadWidthCm, mousepadHeightCm, playstyle);
        target = G.SpawnTarget(0.14f);
        target.Visible = false;
        if (interactionPlan != null && interactionPlan.CompletedRunIds.Count < RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan))
        {
            orderSlotIndex = interactionPlan.CompletedRunIds.Count;
            orderCondition = RawAccelSyncFactorialInteraction.ConditionCode(interactionPlan, orderSlotIndex);
            orderSchedule = RawAccelSyncFactorialInteraction.CreateSessionProxy(interactionPlan, orderSlotIndex);
        }
        phase = Phase.AwaitConfirmation;
        message = requestedInteractionStudyId.Length > 0 && interactionPlan == null
            ? L.N("The requested factorial interaction study is missing or invalid. Return to Synchronous History.")
            : interactionPlan != null && interactionPlan.CompletedRunIds.Count >= RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan)
                ? L.N("The fixed-N factorial interaction study is complete. Review its contrasts in Synchronous History.")
                : orderSchedule == null && requestedOrderScheduleId.Length > 0
                    ? L.N("The requested profile-order schedule is missing or invalid. Open Synchronous History.")
                    : L.N("Read-only profile loaded. No driver settings have been changed.");
        Event("rawaccel_sync_preflight_ready", sensorDpi, (float)(preflight.Dpi.SyncSpeedMinimum ?? 0));
    }

    public override void Update(float dt)
    {
        if (phase is Phase.Blocked or Phase.Aborted or Phase.Complete) return;
        if ((phase is Phase.Flick or Phase.Micro or Phase.Tracking) && dt > 0.05f)
            droppedSamples++;

        if (phase != Phase.AwaitConfirmation && Now - lastProfileCheck >= 1f)
        {
            lastProfileCheck = Now;
            CheckProfileUnchanged();
            if (profileChanged) return;
        }

        bool confirm = Input.IsKeyPressed(Godot.Key.P);
        bool holdout = Input.IsKeyPressed(Godot.Key.H);
        bool baseline = Input.IsKeyPressed(Godot.Key.B);
        bool repeatBaseline = Input.IsKeyPressed(Godot.Key.R);

        if (phase is Phase.HumanFeedback or Phase.HumanRest)
        {
            UpdateHumanFeedback();
            return;
        }

        if (phase == Phase.Warmup)
        {
            if (orderSchedule == null)
            {
                phase = Phase.Blocked;
                message = L.N("The persisted order schedule disappeared during familiarization.");
                return;
            }
            if (Now - warmupStarted >= orderSchedule.WarmupSeconds)
            {
                phase = Phase.ReadyToStart;
                message = L.N("Familiarization timer completed. Press P to start the scored run.");
            }
            previousConfirm = confirm;
            return;
        }

        if (phase == Phase.ReadyToStart)
        {
            if (confirm && !previousConfirm)
            {
                previousConfirm = confirm;
                CheckProfileUnchanged();
                if (profileChanged) return;
                StartScoredTrials();
                return;
            }
            previousConfirm = confirm;
            return;
        }

        if (phase == Phase.AwaitConfirmation)
        {
            if (requestedOrderScheduleId.Length == 0 && requestedInteractionStudyId.Length == 0)
            {
                bool directionKey = Input.IsKeyPressed(Godot.Key.V);
                if (baselineRun && directionKey && !previousDirectionKey)
                    trackingDirection = (RawAccelTrackingDirection)(((int)trackingDirection + 1)
                        % Enum.GetValues<RawAccelTrackingDirection>().Length);
                previousDirectionKey = directionKey;
                if (baseline && !previousBaseline)
                {
                    baselineRun = !baselineRun;
                    repeatBaselineRun = false;
                    if (baselineRun) holdoutRun = false;
                    message = baselineRun ? L.N("New baseline group selected. Press P to begin.")
                        : L.N("Baseline selection cleared. Run each candidate once, then create its order schedule in Synchronous History.");
                    Event("rawaccel_sync_baseline_toggled", baselineRun ? 1 : 0);
                }
                if (repeatBaseline && !previousRepeatBaseline)
                {
                    repeatBaselineRun = !repeatBaselineRun;
                    if (repeatBaselineRun) { baselineRun = false; holdoutRun = false; }
                    message = repeatBaselineRun
                        ? L.N("Repeat the exact saved baseline only for an unscheduled legacy group. Press P to begin.")
                        : L.N("Baseline repeat cleared. Press B to create a new group.");
                    Event("rawaccel_sync_baseline_repeat_toggled", repeatBaselineRun ? 1 : 0);
                }
                if (holdout && !previousHoldout)
                {
                    holdoutRun = !holdoutRun;
                    if (holdoutRun) { baselineRun = false; repeatBaselineRun = false; }
                    message = holdoutRun
                        ? L.N("For a counterbalanced group, create and launch the holdout order schedule from Synchronous History. Press P only for a legacy unscheduled group.")
                        : L.N("Holdout selection cleared. Press P for candidate screening.");
                    Event("rawaccel_sync_holdout_toggled", holdoutRun ? 1 : 0);
                }
            }

            previousBaseline = baseline;
            previousHoldout = holdout;
            previousRepeatBaseline = repeatBaseline;
            if (confirm && !previousConfirm)
            {
                previousConfirm = confirm;
                CheckProfileUnchanged();
                if (profileChanged) return;
                if (!PrepareExperimentGroup()) return;
                if (orderSchedule != null)
                {
                    StartScheduledWarmup();
                    return;
                }
                StartScoredTrials();
                return;
            }
            previousConfirm = confirm;
            return;
        }

        previousConfirm = confirm;
        previousHoldout = holdout;
        previousBaseline = baseline;
        previousRepeatBaseline = repeatBaseline;

        bool interruptionDown = Input.IsKeyPressed(Godot.Key.I);
        if (interruptionDown && !taskInterruptionKeyDown && (phase is Phase.Flick or Phase.Micro or Phase.Tracking))
        {
            currentTaskInterrupted = true;
            Event(phase == Phase.Flick ? "rawaccel_sync_flick_interrupted"
                : phase == Phase.Micro ? "rawaccel_sync_micro_interrupted"
                : "rawaccel_sync_tracking_interrupted");
        }
        taskInterruptionKeyDown = interruptionDown;

        if (phase is Phase.Flick or Phase.Micro)
        {
            SampleStaticTarget();
            if (Now - spawnTime >= timeout)
                FinishTrial(hit: false, reason: "timeout");
            return;
        }

        if (phase == Phase.Tracking)
        {
            UpdateTracking(dt);
            if (Now - trackingStartTime >= trackingDuration)
                BeginHumanFeedback("Tracking");
        }
    }

    string HumanFeedbackPrompt()
    {
        if (humanFeedbackRatingIndex >= HumanFeedbackLabels.Length)
            return L.N("Ratings complete. Press P to continue, or R to take a rest break first. Press I once to mark an interruption.");
        string label = HumanFeedbackLabels[humanFeedbackRatingIndex];
        string scale = humanFeedbackRatingIndex <= 2
            ? "1 = very poor / low, 7 = excellent / high"
            : "1 = very low, 7 = very high";
        return L.F($"Rate {label} for the {humanFeedbackTask} block: press 1–7 ({scale}). Press I once if this block was interrupted.");
    }

    static bool HumanRatingKeyDown(int rating) => rating switch
    {
        1 => Input.IsKeyPressed(Godot.Key.Key1),
        2 => Input.IsKeyPressed(Godot.Key.Key2),
        3 => Input.IsKeyPressed(Godot.Key.Key3),
        4 => Input.IsKeyPressed(Godot.Key.Key4),
        5 => Input.IsKeyPressed(Godot.Key.Key5),
        6 => Input.IsKeyPressed(Godot.Key.Key6),
        7 => Input.IsKeyPressed(Godot.Key.Key7),
        _ => false,
    };

    void BeginHumanFeedback(string task)
    {
        target.Visible = false;
        humanFeedbackTask = task;
        humanFeedbackRatingIndex = 0;
        Array.Clear(humanFeedbackRatings);
        Array.Clear(previousHumanRatingKeys);
        humanFeedbackKeysArmed = false;
        previousHumanContinue = false;
        previousHumanRest = false;
        previousHumanInterruption = false;
        humanFeedbackInterrupted = currentTaskInterrupted;
        humanFeedbackCapturedUtc = default;
        humanRestStartedUtc = default;
        phase = Phase.HumanFeedback;
        message = L.F($"The {task} scored block is complete. Enter five brief 1–7 player ratings.");
        Event($"rawaccel_sync_{task.ToLowerInvariant()}_human_feedback_started");
    }

    void UpdateHumanFeedback()
    {
        bool continueDown = Input.IsKeyPressed(Godot.Key.P);
        bool restDown = Input.IsKeyPressed(Godot.Key.R);
        bool interruptionDown = Input.IsKeyPressed(Godot.Key.I);
        bool[] ratingDown = new bool[8];
        bool allReleased = !continueDown && !restDown && !interruptionDown;
        for (int rating = 1; rating <= 7; rating++)
        {
            ratingDown[rating] = HumanRatingKeyDown(rating);
            allReleased &= !ratingDown[rating];
        }

        if (!humanFeedbackKeysArmed)
        {
            if (allReleased) humanFeedbackKeysArmed = true;
            Array.Copy(ratingDown, previousHumanRatingKeys, ratingDown.Length);
            previousHumanContinue = continueDown;
            previousHumanRest = restDown;
            previousHumanInterruption = interruptionDown;
            return;
        }

        bool continuePressed = continueDown && !previousHumanContinue;
        bool restPressed = restDown && !previousHumanRest;
        bool interruptionPressed = interruptionDown && !previousHumanInterruption;
        if (interruptionPressed)
        {
            humanFeedbackInterrupted = true;
            currentTaskInterrupted = true;
            message = L.N("Interruption marked for this task block.");
        }

        if (phase == Phase.HumanRest)
        {
            if (continuePressed)
            {
                double restSeconds = Math.Max(0, (DateTimeOffset.UtcNow - humanRestStartedUtc).TotalSeconds);
                CompleteHumanFeedback(restSeconds);
                return;
            }
        }
        else if (humanFeedbackRatingIndex < HumanFeedbackLabels.Length)
        {
            for (int rating = 1; rating <= 7; rating++)
            {
                if (ratingDown[rating] && !previousHumanRatingKeys[rating])
                {
                    humanFeedbackRatings[humanFeedbackRatingIndex] = rating;
                    humanFeedbackRatingIndex++;
                    if (humanFeedbackRatingIndex == HumanFeedbackLabels.Length)
                        humanFeedbackCapturedUtc = DateTimeOffset.UtcNow;
                    message = humanFeedbackRatingIndex < HumanFeedbackLabels.Length
                        ? L.F($"Recorded rating {humanFeedbackRatingIndex}/5. Next: {HumanFeedbackLabels[humanFeedbackRatingIndex]}.")
                        : L.N("All five player ratings are recorded. Press P to continue, or R to take a rest break.");
                    break;
                }
            }
        }
        else if (restPressed)
        {
            humanRestStartedUtc = DateTimeOffset.UtcNow;
            phase = Phase.HumanRest;
            message = L.N("Rest break started. Press P when ready to continue; the elapsed time will be saved.");
        }
        else if (continuePressed)
        {
            CompleteHumanFeedback(0);
            return;
        }

        Array.Copy(ratingDown, previousHumanRatingKeys, ratingDown.Length);
        previousHumanContinue = continueDown;
        previousHumanRest = restDown;
        previousHumanInterruption = interruptionDown;
    }

    void CompleteHumanFeedback(double restDurationSeconds)
    {
        if (humanFeedbackRatingIndex != HumanFeedbackLabels.Length
            || humanFeedbackCapturedUtc == default
            || !double.IsFinite(restDurationSeconds) || restDurationSeconds < 0)
        {
            phase = Phase.Blocked;
            message = L.N("Player feedback is incomplete or invalid. This run cannot be saved as a completed session.");
            return;
        }

        humanFeedback.Add(new RawAccelSyncTaskExperience(
            humanFeedbackTask,
            humanFeedbackCapturedUtc,
            humanFeedbackRatings[0],
            humanFeedbackRatings[1],
            humanFeedbackRatings[2],
            humanFeedbackRatings[3],
            humanFeedbackRatings[4],
            humanFeedbackInterrupted,
            restDurationSeconds));
        // Detailed ratings, interruption status and rest seconds are persisted in the session record.
        // Event telemetry records only stage markers; do not duplicate user-reported values into frame telemetry.
        Event($"rawaccel_sync_{humanFeedbackTask.ToLowerInvariant()}_human_feedback_completed");

        taskInterruptionKeyDown = Input.IsKeyPressed(Godot.Key.I);
        string completedTask = humanFeedbackTask;
        humanFeedbackTask = "";
        if (completedTask == "Flick")
        {
            phase = Phase.Micro;
            attempts = 0;
            phaseStarted = Now;
            currentTaskInterrupted = false;
            Event("rawaccel_sync_stage_start", 1);
            SpawnTrial();
        }
        else if (completedTask == "Micro")
        {
            currentTaskInterrupted = false;
            StartTracking();
        }
        else if (completedTask == "Tracking")
        {
            CompleteRun();
        }
        else
        {
            phase = Phase.Blocked;
            message = L.N("Unknown human-feedback task. This run cannot continue.");
        }
    }
    void StartScheduledWarmup()
    {
        if (orderSchedule == null)
        {
            phase = Phase.Blocked;
            message = L.N("No persisted profile-order schedule is attached.");
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        orderRestElapsedSeconds = 0;
        // A completed-but-invalid attempt does not advance the slot, but it still consumes a real session
        // and must be followed by the same rest interval before retrying that slot.
        var lastAttempt = RawAccelSyncSettingsHistory.LoadForReview()
            .Where(x => string.Equals(x.OrderScheduleId, orderSchedule.ScheduleId, StringComparison.Ordinal)
                && x.OrderSlotIndex == orderSlotIndex)
            .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
        DateTimeOffset? restAnchor = lastAttempt?.CreatedUtc ?? orderSchedule.LastCompletedUtc;
        if (restAnchor is { } previous)
        {
            orderRestElapsedSeconds = Math.Max(0, (now - previous).TotalSeconds);
            double remaining = orderSchedule.MinimumRestSeconds - orderRestElapsedSeconds;
            if (remaining > 0)
            {
                message = L.F($"Rest break not complete. Wait at least {remaining:0.0} more seconds, then press P again.");
                return;
            }
        }

        // Pressing P after the minimum interval is an explicit user acknowledgement that the rest break is complete.
        orderRestAcknowledged = true;
        manuallyConfirmed = true;
        warmupStarted = Now;
        phase = Phase.Warmup;
        target.Visible = false;
        message = L.F($"Profile manually confirmed. Complete {orderSchedule.WarmupSeconds:0.##} seconds of unscored familiarization before pressing P to start.");
        Event("rawaccel_sync_order_warmup_started", orderSlotIndex + 1, (float)orderRestElapsedSeconds);
    }

    void StartScoredTrials()
    {
        manuallyConfirmed = true;
        currentTaskInterrupted = false;
        taskInterruptionKeyDown = false;
        humanFeedback.Clear();
        phase = Phase.Flick;
        phaseStarted = Now;
        attempts = 0;
        SpawnTrial();
        Event("rawaccel_sync_profile_manually_confirmed", sensorDpi, (float)(preflight!.OutputDpi ?? 0));
    }

    void CheckProfileUnchanged()
    {
        var latest = RawAccelProfileStore.LoadState(Main.I.Settings.RawAccelSettingsPath);
        var resolved = latest.ResolveSelectedProfile(Main.I.Settings.RawAccelSelectedProfile);
        if (resolved.Profile == null)
        {
            AbortRun("Raw Accel profile assignment became ambiguous or disappeared.");
            return;
        }

        var latestProfile = RawAccelSyncProfile.FromSettingsProfile(resolved.Profile);
        var latestPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            Main.I.Settings.Dpi, Main.I.Sens, latest, Main.I.Settings.RawAccelSelectedProfile,
            Main.I.Settings.MouseSensorDpiConfirmed, directionalStudy);
        if (!latestPreflight.CanRun)
        {
            AbortRun("Raw Accel profile no longer passes preflight.");
            return;
        }

        string latestSignature = Signature(latestProfile, Main.I.Settings.Dpi, latestPreflight.Dpi,
            Main.I.Settings.PollingHz, latest.DefaultPollingRateHz,
            resolved.Device?.PollingRateHz, latest.DefaultConstantTimeInterval,
            latest.DefaultPollTimeLock, latest.DefaultMinimumTimeMs, latest.DefaultMaximumTimeMs,
            resolved.Device?.PollTimeLock, resolved.Device?.MinimumTimeMs, resolved.Device?.MaximumTimeMs,
            Main.I.Settings.MousepadWidthCm, Main.I.Settings.MousepadHeightCm,
            MousePlaystyle.Name(Main.I.Settings.MousePlaystyle));
        if (!string.Equals(profileSignature, latestSignature, StringComparison.Ordinal))
            AbortRun("Raw Accel settings.json changed during the candidate run. The active driver state cannot be verified programmatically.");
    }

    void AbortRun(string reason)
    {
        profileChanged = true;
        abortReason = reason;
        message = reason;
        phase = Phase.Aborted;
        target.Visible = false;
        Event("rawaccel_sync_run_aborted_profile_changed");
    }

    // Keep the requested displacement intact. Clamping the endpoint alone can turn
    // a down-flick into a stationary trial when the previous target was near the floor.
    internal static float FeasibleStartPitch(float currentPitch, float offset, float floorPitch) =>
        Mathf.Clamp(currentPitch, floorPitch - Math.Min(0f, offset), 16f - Math.Max(0f, offset));

    void SpawnTrial()
    {
        if (phase == Phase.Flick && attempts >= flickTargetCount)
        {
            BeginHumanFeedback("Flick");
            return;
        }
        if (phase == Phase.Micro && attempts >= microTargetCount)
        {
            BeginHumanFeedback("Micro");
            return;
        }

        bool flick = phase == Phase.Flick;
        int conditionIndex = Math.Clamp(attempts, 0, (flick ? flickConditions.Length : microConditions.Length) - 1);
        activeTrialCondition = flick ? flickConditions[conditionIndex] : microConditions[conditionIndex];
        var condition = activeTrialCondition!;
        float distance = TrialRange(condition.DistanceMinimum, condition.DistanceMaximum);
        float amplitude = TrialRange(condition.AmplitudeMinimum, condition.AmplitudeMaximum);
        // Hold angular target radius constant within the declared size stratum while world distance varies.
        float targetWorldRadius = Mathf.Tan(Mathf.DegToRad((float)condition.TargetAngularRadiusDeg)) * distance;
        target.SetRadius(targetWorldRadius);
        float yawOffset = 0, pitchOffset = 0;
        switch (condition.DirectionStratum)
        {
            case "Horizontal Left": yawOffset = -amplitude; break;
            case "Horizontal Right": yawOffset = amplitude; break;
            case "Vertical Up": pitchOffset = Math.Min(amplitude, 15f); break;
            case "Vertical Down": pitchOffset = -Math.Min(amplitude, 15f); break;
            case "Diagonal Up-Left": yawOffset = -amplitude * 0.70710678f; pitchOffset = amplitude * 0.70710678f; break;
            case "Diagonal Up-Right": yawOffset = amplitude * 0.70710678f; pitchOffset = amplitude * 0.70710678f; break;
            case "Diagonal Down-Left": yawOffset = -amplitude * 0.70710678f; pitchOffset = -amplitude * 0.70710678f; break;
            case "Diagonal Down-Right": yawOffset = amplitude * 0.70710678f; pitchOffset = -amplitude * 0.70710678f; break;
        }
        timeout = flick ? 2.5f : 2.0f;

        float yaw = G.View.ViewYaw + yawOffset;
        float floorPitch = MinPitch(G.View.Eye.Y, distance, target.Radius);
        if (targetDesignId == RawAccelSyncCrossFactorDesign.DesignId)
        {
            float startPitch = FeasibleStartPitch(G.View.ViewPitch, pitchOffset, floorPitch);
            float adjustment = startPitch - G.View.ViewPitch;
            if (Math.Abs(adjustment) > 1e-5f)
            {
                // Between trials only, before any samples or timing for the new target.
                G.View.Pitch = startPitch - G.View.RecoilPitch;
                Event("rawaccel_sync_view_recenter", targetId + 1, adjustment);
            }
        }
        float pitch = Mathf.Clamp(G.View.ViewPitch + pitchOffset, floorPitch, 16f);
        target.Position = G.View.Eye + PlayerView.Dir(yaw, pitch) * distance;
        target.SpawnTime = Now;
        target.Visible = true;
        targetId++;
        spawnTime = Now;
        angularRadius = AimPlusMath.RadiusDeg(target.Radius, distance);
        initialError = AimPlusMath.CrossMinus(G.View, target.Position);
        flickDirection = initialError.Length() > 1e-4f ? -initialError.Normalized() : Vector2.Zero;
        currentTargetWorldDistance = distance;
        currentTargetAmplitude = initialError.Length();
        currentDistanceStratum = condition.DistanceStratum;
        currentSizeStratum = condition.SizeStratum;
        currentAmplitudeStratum = targetDesignId == RawAccelSyncCrossFactorDesign.DesignId
            ? currentTargetAmplitude >= condition.AmplitudeMinimum - 0.25
                && currentTargetAmplitude <= condition.AmplitudeMaximum + 0.25
                    ? condition.AmplitudeStratum
                    : currentTargetAmplitude < condition.AmplitudeMinimum ? "below-range" : "above-range"
            : ClassifyAmplitudeStratum(currentTargetAmplitude, phase == Phase.Flick);
        currentDirectionStratum = ClassifyDirectionStratum(-initialError);
        currentTrialSamples = new List<RawAccelSyncAimSample>(256);
        CaptureStaticAimSample();
        previousError = initialError;
        previousMovement = Vector2.Zero;
        hasPreviousError = true;
        overshot = false;
        maximumPastEdge = double.NegativeInfinity;
        pathLength = 0;
        directDistance = initialError.Length();
        corrections = 0;
        Event("rawaccel_sync_target_spawn", targetId, angularRadius);
        Event(phase == Phase.Flick ? "rawaccel_sync_flick_start" : "rawaccel_sync_micro_start",
            targetId, initialError.Length() / Math.Max(angularRadius, 1e-6f));
    }

    void SampleStaticTarget()
    {
        if (target == null || !GodotObject.IsInstanceValid(target)) return;
        Vector2 error = AimPlusMath.CrossMinus(G.View, target.Position);
        Vector2 movement = error - previousError;
        if (hasPreviousError)
        {
            pathLength += movement.Length();
            if (movement.LengthSquared() > 1e-5f && previousMovement.LengthSquared() > 1e-5f
                && movement.Dot(previousMovement) < -1e-5f)
                corrections++;
            if (flickDirection != Vector2.Zero)
            {
                double pastEdge = error.Dot(flickDirection) - angularRadius;
                maximumPastEdge = Math.Max(maximumPastEdge, pastEdge);
                if (pastEdge > 0.1) overshot = true;
            }
        }
        previousMovement = movement;
        previousError = error;
        hasPreviousError = true;
        CaptureStaticAimSample();
    }

    void CaptureStaticAimSample(bool clicked = false, bool? colliderHit = null)
    {
        if (currentTrialSamples.Count >= 4096)
        {
            droppedCaptureSamples++;
            return;
        }
        Vector2 error = AimPlusMath.CrossMinus(G.View, target.Position);
        currentTrialSamples.Add(new RawAccelSyncAimSample(
            targetId, phase == Phase.Flick ? "Flick" : "Micro",
            Math.Max(0, Now - spawnTime), error.X, error.Y, angularRadius,
            currentTargetWorldDistance, currentTargetAmplitude,
            currentDistanceStratum, currentSizeStratum, currentAmplitudeStratum,
            currentDirectionStratum, 0, 0, G.View.ViewYaw, G.View.ViewPitch,
            clicked, colliderHit));
    }

    public override float OnBullet(Vector3 origin, Vector3 direction, bool accurate)
    {
        if (phase is not (Phase.Flick or Phase.Micro) || target == null)
            return float.PositiveInfinity;

        Shots++;
        float hitDistance = target.Ray(origin, direction);
        bool hit = !float.IsPositiveInfinity(hitDistance) && hitDistance < G.BulletWallDist;
        FinishTrial(hit, hit ? "hit" : "shot_miss");
        return hit ? hitDistance : float.PositiveInfinity;
    }

    void FinishTrial(bool hit, string reason)
    {
        if (phase is not (Phase.Flick or Phase.Micro)) return;

        bool clicked = !string.Equals(reason, "timeout", StringComparison.Ordinal);
        CaptureStaticAimSample(clicked, clicked ? hit : null);
        double? stableDwellSeconds = phase == Phase.Flick
            ? RawAccelSyncAcquisitionPolicyValidation.ExistingFlickStableDwellMs / 1000.0
            : acquisitionPolicy?.MicroStableDwellMs / 1000.0;
        var analysis = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(currentTrialSamples, stableDwellSeconds);
        string taskName = phase == Phase.Flick ? "Flick" : "Micro";
        var completedCondition = activeTrialCondition;
        trialCaptures.Add(new RawAccelSyncTrialCapture(
            taskName, targetId, hit, reason, currentTargetWorldDistance, angularRadius,
            currentTargetAmplitude, currentDistanceStratum, currentSizeStratum,
            currentAmplitudeStratum, currentDirectionStratum, analysis, currentTrialSamples.ToArray())
        {
            TargetDesignId = targetDesignId,
            TargetDesignRowIndex = completedCondition?.DesignRowIndex ?? -1,
            PlannedDistanceLevel = completedCondition?.DistanceLevel ?? -1,
            PlannedSizeLevel = completedCondition?.SizeLevel ?? -1,
            PlannedAmplitudeLevel = completedCondition?.AmplitudeLevel ?? -1,
            PlannedDirectionLevel = completedCondition?.DirectionLevel ?? -1,
            PlannedDistanceStratum = completedCondition?.DistanceStratum ?? "",
            PlannedSizeStratum = completedCondition?.SizeStratum ?? "",
            PlannedAmplitudeStratum = completedCondition?.AmplitudeStratum ?? "",
            PlannedDirectionStratum = completedCondition?.DirectionStratum ?? "",
            PlannedAmplitudeMinimumDeg = completedCondition?.AmplitudeMinimum,
            PlannedAmplitudeMaximumDeg = completedCondition?.AmplitudeMaximum,
        });
        Vector2 endpointError = AimPlusMath.CrossMinus(G.View, target.Position);
        double normalizedEndpoint = analysis.ClickNormalizedError ?? analysis.EndpointNormalizedError ?? double.NaN;
        double efficiency = analysis.PathEfficiency ?? 0;
        double overshootDepth = analysis.AlongAxisOvershootDepthRadii ?? 0;
        double underreachDepth = analysis.UndershootDepthRadii ?? 0;

        if (phase == Phase.Flick)
        {
            attempts++;
            flickTrials++;
            if (overshootDepth > 0)
            {
                flickOvershootCount++;
                flickOvershootDepth.Add(overshootDepth);
            }
            if (!hit && underreachDepth > 0)
            {
                flickUnderreachCount++;
                flickUnderreachDepth.Add(underreachDepth);
            }
            if (hit)
            {
                flickHits++;
                Hits++;
                Kills++;
                successfulShots++;
                flickTimes.Add((Now - spawnTime) * 1000.0);
                MarkHit();
                target.Hit();
                G.Sound("head", 0.6f);
            }
            Event("rawaccel_sync_flick_result", targetId, hit ? 1 : 0);
            Event("rawaccel_sync_flick_overshoot", targetId, (float)overshootDepth);
        }
        else
        {
            attempts++;
            microTrials++;
            if (hit)
            {
                microHits++;
                Hits++;
                Kills++;
                successfulShots++;
                MarkHit();
                target.Hit();
                G.Sound("head", 0.6f);
            }
            microEndpointError.Add(double.IsFinite(normalizedEndpoint) ? normalizedEndpoint : 0);
            microCorrections.Add(analysis.CorrectionCount);
            microPathEfficiency.Add(efficiency);
            Event("rawaccel_sync_micro_result", targetId, hit ? 1 : 0);
            Event("rawaccel_sync_micro_endpoint_error_radii", targetId, (float)normalizedEndpoint);
            Event("rawaccel_sync_micro_corrections", targetId, (float)corrections);
            Event("rawaccel_sync_micro_path_efficiency", targetId, (float)efficiency);
        }

        Event("rawaccel_sync_trial_end", targetId, hit ? 1 : 0);
        target.Visible = false;
        SpawnTrial();
    }

    void StartTracking()
    {
        phase = Phase.Tracking;
        trackingStartTime = Now;
        trackingCentreYaw = G.View.ViewYaw;
        // The largest vertical half-sweep is six degrees. Keep the entire path
        // above the floor and inside the same pitch limits as the discrete trials.
        float pitchMargin = 6f * (float)Math.Abs(RawAccelSyncTrackingCrossFactorDesign.DirectionVector(trackingDirection).Pitch);
        trackingStartPitch = targetDesignId == RawAccelSyncCrossFactorDesign.DesignId
            ? Mathf.Clamp(G.View.ViewPitch, pitchMargin, 16f - pitchMargin) : G.View.ViewPitch;
        phaseStarted = Now;
        target.SetRadius(trackingTargetRadius);
        target.Visible = true;
        target.SpawnTime = Now;
        targetId++;
        previousTargetVelocity = 0;
        trackingHasPrevious = false;
        trackingSampleIndex = 0;
        trackingAimSamples.Clear();
        trackingAnalysis = null;
        trackingCrossFactorCells = Array.Empty<RawAccelSyncTrackingCrossFactorDesign.CellSummary>();
        trackingCrossFactorValidationStatus = "not-applicable";
        trackingCurrentSequenceIndex = -1;
        trackingPreviousYawOffset = 0;
        trackingRowTransitionStartOffset = 0;
        previousTrackingError = Vector2.Zero;
        previousTrackingPreviousError = Vector2.Zero;
        currentTaskInterrupted = false;

        if (string.Equals(targetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal))
        {
            double referenceRadius = AimPlusMath.RadiusDeg(0.14f, 18f);
            trackingCrossFactorSequence = RawAccelSyncTrackingCrossFactorDesign.BuildSequence(
                referenceRadius, new Random(trialSeed ^ 0x4f1bbcdc));
            trackingDuration = (float)(trackingCrossFactorSequence.Count
                * RawAccelSyncTrackingCrossFactorDesign.SegmentSeconds);
            trackingCrossFactorValidationStatus = "pending";
            Event("rawaccel_sync_tracking_cross_factor_start",
                RawAccelSyncTrackingCrossFactorDesign.Version,
                RawAccelSyncTrackingCrossFactorDesign.RowsPerSession);
        }
        else
        {
            trackingCrossFactorSequence = Array.Empty<RawAccelSyncTrackingCrossFactorDesign.Condition>();
            trackingDuration = LegacyTrackingDuration;
        }

        Event("rawaccel_sync_stage_start", 2);
        Event("rawaccel_sync_tracking_start", targetId,
            trackingCrossFactorSequence.Count > 0
                ? (float)trackingCrossFactorSequence[0].WorldDistance
                : trackingTargetDistance);
    }

    void UpdateTracking(float dt)
    {
        float elapsed = Now - trackingStartTime;
        if (trackingCrossFactorSequence.Count > 0)
        {
            UpdateTrackingCrossFactor(elapsed);
            return;
        }
        UpdateLegacyTracking(elapsed);
    }

    void UpdateLegacyTracking(float elapsed)
    {
        const float frequency = 0.55f;
        float phaseAngle = elapsed * Mathf.Tau * frequency;
        float yawOffset = 12f * Mathf.Sin(phaseAngle);
        float yawVelocity = 12f * Mathf.Tau * frequency * Mathf.Cos(phaseAngle);
        float pitchVelocity = 2.2f * Mathf.Tau * frequency * 0.63f * Mathf.Cos(phaseAngle * 0.63f);
        float yaw = trackingCentreYaw + yawOffset;
        float pitch = trackingStartPitch + 2.2f * Mathf.Sin(phaseAngle * 0.63f);
        target.Position = G.View.Eye + PlayerView.Dir(yaw, pitch) * trackingTargetDistance;

        Vector2 error = AimPlusMath.CrossMinus(G.View, target.Position);
        double normalized = error.Length() / Math.Max(AimPlusMath.RadiusDeg(target.Radius, trackingTargetDistance), 1e-6f);
        trackingErrorSquared.Add(normalized * normalized);
        if (trackingAimSamples.Count < 50_000)
        {
            float pitchOffset = 2.2f * Mathf.Sin(phaseAngle * 0.63f);
            trackingAimSamples.Add(new RawAccelSyncAimSample(
                targetId, "Tracking", elapsed, error.X, error.Y,
                AimPlusMath.RadiusDeg(target.Radius, trackingTargetDistance),
                trackingTargetDistance, Math.Sqrt(yawOffset * yawOffset + pitchOffset * pitchOffset),
                "medium · fixed 18 m", "single size", "sinusoidal amplitude", "sinusoidal yaw/pitch",
                yawVelocity, pitchVelocity, G.View.ViewYaw, G.View.ViewPitch));
        }
        else droppedCaptureSamples++;
        AccumulateTrackingJitterAndReversal(error, normalized, yawVelocity);
    }

    void UpdateTrackingCrossFactor(float elapsed)
    {
        double segment = RawAccelSyncTrackingCrossFactorDesign.SegmentSeconds;
        int sequenceIndex = (int)Math.Floor(elapsed / segment);
        if (sequenceIndex < 0 || sequenceIndex >= trackingCrossFactorSequence.Count) return;
        var condition = trackingCrossFactorSequence[sequenceIndex];
        double withinSegment = elapsed - sequenceIndex * segment;

        if (sequenceIndex != trackingCurrentSequenceIndex)
        {
            trackingCurrentSequenceIndex = sequenceIndex;
            trackingRowTransitionStartOffset = trackingPreviousYawOffset;
            if (sequenceIndex == 0) trackingRowTransitionStartOffset = 0;
            targetId++;
            trackingTargetDistance = (float)condition.WorldDistance;
            trackingTargetRadius = (float)condition.TargetRadiusWorld;
            target.SetRadius(trackingTargetRadius);
            target.SpawnTime = Now;
            trackingSampleIndex = 0;
            trackingHasPrevious = false;
            previousTargetVelocity = 0;
            previousTrackingError = Vector2.Zero;
            previousTrackingPreviousError = Vector2.Zero;
        }

        var (yawUnit, pitchUnit) = RawAccelSyncTrackingCrossFactorDesign.DirectionVector(trackingDirection);
        double halfSweep = condition.SweepAmplitudeDeg / 2.0;
        double yawOffset;
        double yawVelocity = 0;
        bool scored = withinSegment >= RawAccelSyncTrackingCrossFactorDesign.TransitionSecondsPerRow;
        if (!scored)
        {
            double progress = withinSegment / RawAccelSyncTrackingCrossFactorDesign.TransitionSecondsPerRow;
            yawOffset = trackingRowTransitionStartOffset
                + (-halfSweep - trackingRowTransitionStartOffset) * progress;
        }
        else
        {
            double scoredTime = withinSegment - RawAccelSyncTrackingCrossFactorDesign.TransitionSecondsPerRow;
            double legPosition = scoredTime % (2.0 * condition.ReversalIntervalSeconds);
            if (legPosition < condition.ReversalIntervalSeconds)
            {
                yawOffset = -halfSweep + condition.AngularSpeedDegPerSecond * legPosition;
                yawVelocity = condition.AngularSpeedDegPerSecond;
            }
            else
            {
                yawOffset = halfSweep - condition.AngularSpeedDegPerSecond
                    * (legPosition - condition.ReversalIntervalSeconds);
                yawVelocity = -condition.AngularSpeedDegPerSecond;
            }
        }

        trackingPreviousYawOffset = (float)yawOffset;
        float yaw = trackingCentreYaw + (float)(yawOffset * yawUnit);
        float pitch = trackingStartPitch + (float)(yawOffset * pitchUnit);
        target.Position = G.View.Eye + PlayerView.Dir(yaw, pitch) * trackingTargetDistance;
        if (!scored) return;

        Vector2 error = AimPlusMath.CrossMinus(G.View, target.Position);
        double angularRadius = Math.Max(AimPlusMath.RadiusDeg(target.Radius, trackingTargetDistance), 1e-6f);
        double normalized = error.Length() / angularRadius;
        trackingErrorSquared.Add(normalized * normalized);

        // 108 scored seconds can exceed 50,000 frames on a 480 Hz display.
        if (trackingAimSamples.Count < 216_000)
        {
            var sample = new RawAccelSyncAimSample(
                targetId, "Tracking", elapsed, error.X, error.Y,
                angularRadius, trackingTargetDistance, condition.SweepAmplitudeDeg,
                $"distance {condition.DistanceLevel + 1}", "constant angular radius",
                $"sweep {condition.SweepAmplitudeDeg:0.###} deg", $"{trackingDirection} triangular sweep",
                yawVelocity * yawUnit, yawVelocity * pitchUnit, G.View.ViewYaw, G.View.ViewPitch)
            {
                TrackingDesignId = RawAccelSyncTrackingCrossFactorDesign.DesignId,
                TrackingDesignRowIndex = condition.RowIndex,
                TrackingPlannedDistanceLevel = condition.DistanceLevel,
                TrackingPlannedSpeedLevel = condition.SpeedLevel,
                TrackingPlannedReversalLevel = condition.ReversalLevel,
                TrackingPlannedWorldDistance = condition.WorldDistance,
                TrackingPlannedAngularSpeed = condition.AngularSpeedDegPerSecond,
                TrackingPlannedReversalInterval = condition.ReversalIntervalSeconds,
                TrackingObservedTargetYawDeg = yaw,
                TrackingObservedTargetPitchDeg = pitch,
            };
            trackingAimSamples.Add(sample);
        }
        else droppedCaptureSamples++;
        AccumulateTrackingJitterAndReversal(error, normalized, yawVelocity);
    }

    void AccumulateTrackingJitterAndReversal(Vector2 error, double normalized, double yawVelocity)
    {
        if (trackingHasPrevious)
        {
            // Second difference removes much of the low-frequency pursuit trend. This remains a
            // game-observed target-relative jitter proxy, not pre-driver physical hand jitter.
            if (trackingSampleIndex >= 2)
            {
                Vector2 highFrequencyResidual = error - previousTrackingError * 2f + previousTrackingPreviousError;
                double radius = Math.Max(AimPlusMath.RadiusDeg(target.Radius, trackingTargetDistance), 1e-6f);
                double jitter = highFrequencyResidual.Length() / radius;
                trackingJitterSquared.Add(jitter * jitter);
            }
            if (Math.Sign(yawVelocity) != Math.Sign(previousTargetVelocity)
                && Math.Abs(previousTargetVelocity) > 0.1f)
                trackingReversalErrors.Add(normalized);
        }
        previousTrackingPreviousError = previousTrackingError;
        previousTrackingError = error;
        previousTargetVelocity = (float)yawVelocity;
        trackingHasPrevious = true;
        trackingSampleIndex++;
    }

    static double? WeightedRms(IEnumerable<(double? Value, int Weight)> values)
    {
        var valid = values.Where(x => x.Value is { } value && double.IsFinite(value) && x.Weight > 0)
            .Select(x => (Value: x.Value!.Value, x.Weight)).ToArray();
        int totalWeight = valid.Sum(x => x.Weight);
        return totalWeight > 0
            ? Math.Sqrt(valid.Sum(x => x.Value * x.Value * x.Weight) / totalWeight)
            : null;
    }

    Vector2 previousTrackingError;
    Vector2 previousTrackingPreviousError;

    void CompleteRun()
    {
        CheckProfileUnchanged();
        if (profileChanged) return;
        if (!RawAccelSyncTaskExperienceValidation.Validate(humanFeedback, out string feedbackError))
        {
            phase = Phase.Blocked;
            message = L.F($"The required human-feedback captures are incomplete: {feedbackError}");
            target.Visible = false;
            return;
        }
        phase = Phase.Complete;
        target.Visible = false;
        trackingAnalysis = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
            trackingAimSamples,
            acquisitionPolicy?.TrackingStableDwellMs / 1000.0,
            acquisitionPolicy?.TrackingReacquisitionDwellMs / 1000.0);
        if (trackingCrossFactorSequence.Count > 0)
        {
            var trackingValidation = RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
                trackingAimSamples, trackingCrossFactorSequence,
                acquisitionPolicy?.TrackingStableDwellMs / 1000.0,
                acquisitionPolicy?.TrackingReacquisitionDwellMs / 1000.0, trackingDirection);
            trackingCrossFactorCells = trackingValidation.Cells;
            trackingCrossFactorValidationStatus = trackingValidation.Status;
            if (trackingValidation.IsValid)
            {
                // The whole segmented trace intentionally contains unscored transition gaps.
                // Derive reversal and response-lag metrics from the independently analyzed cells,
                // never from synthetic reversals across those gaps.
                trackingAnalysis = trackingAnalysis! with
                {
                    TargetReversalCount = trackingCrossFactorCells.Sum(x => x.ReversalCount),
                    JitterResidualRmsRadii = WeightedRms(trackingCrossFactorCells
                        .Select(x => (x.JitterResidualRmsRadii, x.SampleCount))),
                    JitterResidualRmsDeg = WeightedRms(trackingCrossFactorCells
                        .Select(x => (x.JitterResidualRmsDeg, x.SampleCount))),
                    JitterResidualP95Radii = Median(trackingCrossFactorCells
                        .Select(x => x.JitterResidualP95Radii ?? double.NaN).ToArray()),
                    JitterResidualP95Deg = Median(trackingCrossFactorCells
                        .Select(x => x.JitterResidualP95Deg ?? double.NaN).ToArray()),
                    MedianReversalErrorBeforeRadii = Median(trackingCrossFactorCells
                        .Select(x => x.ReversalErrorBeforeRadii ?? double.NaN).ToArray()),
                    MedianReversalErrorAfterRadii = Median(trackingCrossFactorCells
                        .Select(x => x.ReversalErrorAfterRadii ?? double.NaN).ToArray()),
                    MedianCrosshairResponseLeadMs = Median(trackingCrossFactorCells
                        .Select(x => x.ResponseLeadMs ?? double.NaN).ToArray()),
                    MedianReacquisitionAfterReversalMs = Median(trackingCrossFactorCells
                        .Select(x => x.ReacquisitionMs ?? double.NaN).ToArray()),
                    MedianStableReacquisitionAfterReversalMs = Median(trackingCrossFactorCells
                        .Select(x => x.StableReacquisitionMs ?? double.NaN).ToArray()),
                    StableReacquisitionCount = trackingCrossFactorCells.Sum(x => x.StableReacquisitionCount),
                    MedianReversalOverrunRadii = Median(trackingCrossFactorCells
                        .Select(x => x.ReversalOverrunRadii ?? double.NaN).ToArray()),
                    MedianCrosshairResponseLagMs = Median(trackingCrossFactorCells
                        .Select(x => x.ResponseLagMs ?? double.NaN).ToArray()),
                };
            }
        }
        stratumSummaries = RawAccelSyncTrialAnalyzer.SummarizeStrata(trialCaptures);
        fittsThroughput = RawAccelSyncTrialAnalyzer.AnalyzeFittsSequences(trialCaptures);
        metrics = BuildMetrics();

        string runId = Guid.NewGuid().ToString("N");
        DateTimeOffset createdUtc = DateTimeOffset.UtcNow;
        if (manuallyConfirmed && !profileChanged)
        {
            var record = new RawAccelSyncSettingsRunRecord(
                targetDesignId == RawAccelSyncCrossFactorDesign.DesignId
                    ? 9 : acquisitionPolicy != null ? 7 : interactionPlan != null ? 6 : 5,
                runId,
                createdUtc,
                candidateId,
                profileSignature,
                rawProfile!.Name,
                sensorDpi,
                Main.I.Sens,
                mousepadWidthCm,
                mousepadHeightCm,
                playstyle,
                gamePollingHz,
                rawAccelDefaultPollingHz,
                rawAccelMatchedPollingHz,
                defaultConstantTimeInterval,
                preflight!.Dpi,
                profile!,
                metrics,
                manuallyConfirmed,
                holdoutRun,
                trackingAimSamples.Count,
                trackingAnalysis?.Geometry.ValidSampleCount ?? 0,
                experimentGroupId,
                baselineRun,
                experimentContextId,
                trialSeed,
                defaultPollTimeLock,
                defaultMinimumTimeMs,
                defaultMaximumTimeMs,
                matchedPollTimeLock,
                matchedMinimumTimeMs,
                matchedMaximumTimeMs,
                trialCaptures.ToArray(),
                trackingAnalysis,
                fittsThroughput,
                stratumSummaries,
                droppedCaptureSamples,
                orderSchedule?.ScheduleId ?? "",
                orderSchedule?.CandidateId ?? "",
                orderSchedule?.Stage ?? "",
                orderSlotIndex,
                orderCondition,
                orderSchedule?.WarmupSeconds ?? 0,
                orderSchedule?.MinimumRestSeconds ?? 0,
                orderSchedule == null ? null : orderRestElapsedSeconds,
                orderSchedule != null && orderRestAcknowledged,
                humanFeedback.ToArray(),
                G.RawAccelOriginalInputSummary,
                interactionPlan?.StudyId ?? "",
                interactionPlan == null ? -1 : orderSchedule == null ? -1 : orderSchedule.CandidateId == candidateId
                    ? RawAccelSyncFactorialInteraction.ConditionAt(interactionPlan, orderSlotIndex) : -1,
                interactionPlan == null ? -1 : orderSlotIndex,
                acquisitionPolicy,
                targetDesignId,
                targetDesignId == RawAccelSyncCrossFactorDesign.DesignId ? RawAccelSyncCrossFactorDesign.Version : 0,
                targetDesignId == RawAccelSyncCrossFactorDesign.DesignId ? RawAccelSyncCrossFactorDesign.RowsPerTask : 0,
                targetDesignValidationStatus,
                trackingCrossFactorSequence.Count > 0 ? RawAccelSyncTrackingCrossFactorDesign.DesignId : "",
                trackingCrossFactorSequence.Count > 0 ? RawAccelSyncTrackingCrossFactorDesign.Version : 0,
                trackingCrossFactorValidationStatus,
                trackingCrossFactorCells, trackingDirection);
            savedRecordPath = RawAccelSyncSettingsHistory.Save(record);

            if (savedRecordPath != null && interactionPlan != null && orderSchedule != null)
            {
                if (metrics.ValidBlocks <= 0)
                {
                    message = L.F($"Factorial slot {orderSlotIndex + 1}/{RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan)} was invalid. Cell {orderCondition} remains due; retry the same cell after rest and familiarization.");
                }
                else if (RawAccelSyncFactorialInteraction.TryComplete(
                             interactionPlan.StudyId, record, createdUtc,
                             out var updatedStudy, out string completionError))
                {
                    interactionPlan = updatedStudy;
                    int completed = interactionPlan!.CompletedRunIds.Count;
                    int total = RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan);
                    orderSchedule = RawAccelSyncFactorialInteraction.CreateSessionProxy(
                        interactionPlan, Math.Min(orderSlotIndex, total - 1));
                    message = completed >= total
                        ? L.F($"Factorial 2×2 fixed-N complete · {completed}/{total} valid independent sessions. Review all 18 adjusted contrasts in Synchronous History.")
                        : L.F($"Factorial cell {orderCondition} saved · {completed}/{total}. Next cell: {RawAccelSyncFactorialInteraction.ConditionCode(interactionPlan, completed)}.");
                }
                else
                {
                    message = L.F($"Run saved, but the factorial slot was not committed: {completionError}. The same cell remains due.");
                }
            }
            else if (savedRecordPath != null && orderSchedule != null)
            {
                if (metrics.ValidBlocks <= 0)
                {
                    message = L.F($"Scheduled slot {orderSlotIndex + 1}/{RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule)} was invalid. It remains due; repeat the same profile and slot after the required rest and familiarization.");
                }
                else if (RawAccelSyncSettingsHistory.TryCompleteProfileOrderSession(
                             orderSchedule.ScheduleId, record, createdUtc,
                             out var updatedSchedule, out string completionError))
                {
                    orderSchedule = updatedSchedule;
                    int completed = orderSchedule!.CompletedRunIds.Count;
                    message = completed >= RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule)
                        ? L.F($"{orderSchedule.Stage} fixed-N schedule complete · {completed}/{RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule)} valid independent sessions.")
                        : L.F($"Scheduled slot saved · {completed}/{RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule)}. Next condition: {RawAccelSyncProfileOrder.ConditionAt(orderSchedule.OrderPattern, completed)}.");
                }
                else
                {
                    message = L.F($"Run saved, but its order slot was not committed: {completionError}. The slot remains due and this saved record is excluded from the schedule analysis.");
                }
            }
        }

        if (savedRecordPath == null)
        {
            string runRole = repeatBaselineRun ? "Baseline repeat" : baselineRun ? "Baseline" : holdoutRun ? "Holdout" : "Candidate";
            message = L.F($"{runRole} run complete. History could not be saved in this session.");
        }
        else if (orderSchedule == null)
        {
            string runRole = repeatBaselineRun ? "Baseline repeat" : baselineRun ? "Baseline" : holdoutRun ? "Holdout" : "Candidate";
            message = metrics.ValidBlocks == 0
                ? L.F($"{runRole} capture saved for diagnostics only. Resolve the validation issue and repeat.")
                : L.F($"{runRole} run saved. Review your previews and study settings in Synchronous History.");
        }

        Event("rawaccel_sync_run_complete", metrics.FlickTrials, metrics.MicroTrials);
    }

    RawAccelSyncTaskMetrics BuildMetrics()
    {
        if (targetDesignId == RawAccelSyncCrossFactorDesign.DesignId)
            targetDesignValidationStatus = RawAccelSyncCrossFactorDesign.ValidateRun(trialCaptures, targetDesignId).Status;
        else
            targetDesignValidationStatus = "Legacy marginal target protocol";
        double? medianFlick = flickTimes.Count > 0 ? Median(flickTimes) : null;
        double[] stableTimes = trialCaptures.Where(x => x.Task == "Flick")
            .Select(x => x.Analysis.StableAcquisitionTimeMs)
            .Where(x => x.HasValue && double.IsFinite(x.Value))
            .Select(x => x!.Value).ToArray();
        double? medianStableAcquisition = stableTimes.Length > 0 ? Median(stableTimes) : null;
        var microStable = trialCaptures.Where(x => x.Task == "Micro")
            .Select(x => x.Analysis).ToArray();
        double[] microStableTimes = microStable.Select(x => x.StableAcquisitionTimeMs)
            .Where(x => x.HasValue && double.IsFinite(x.Value)).Select(x => x!.Value).ToArray();
        double[] microFirstEntryToStable = microStable.Select(x => x.FirstEntryToStableMs)
            .Where(x => x.HasValue && double.IsFinite(x.Value)).Select(x => x!.Value).ToArray();
        var trackingGeometry = trackingAnalysis?.Geometry;
        int stableTrackingReacquisitions = trackingAnalysis?.StableReacquisitionCount ?? 0;
        flickStableAcquisitionTimes.Clear();
        flickStableAcquisitionTimes.AddRange(stableTimes);
        var flickResults = trialCaptures.Where(x => x.Task == "Flick").Select(x => x.Analysis).ToArray();
        var microResults = trialCaptures.Where(x => x.Task == "Micro").Select(x => x.Analysis).ToArray();
        double? overshootRate = flickResults.Length > 0
            ? (double)flickResults.Count(x => (x.AlongAxisOvershootDepthRadii ?? 0) > 0) / flickResults.Length : null;
        double? overshootDepth = Median(flickResults.Select(x => x.AlongAxisOvershootDepthRadii ?? double.NaN).ToArray());
        double? underreachRate = flickResults.Length > 0
            ? (double)flickResults.Count(x => (x.UndershootDepthRadii ?? 0) > 0) / flickResults.Length : null;
        double? underreachDepth = Median(flickResults.Select(x => x.UndershootDepthRadii ?? double.NaN).ToArray());
        double? endpoint = Median(microResults.Select(x => x.ClickNormalizedError ?? x.EndpointNormalizedError ?? double.NaN).ToArray());
        double? correction = Median(microResults.Select(x => (double)x.CorrectionCount).ToArray());
        double? efficiency = Median(microResults.Select(x => x.PathEfficiency ?? double.NaN).ToArray());
        double? trackRms = trackingAnalysis?.Geometry.NormalizedErrorRms;
        double? jitterRms = trackingAnalysis?.JitterResidualRmsRadii;
        double? reversal = trackingAnalysis?.MedianReversalErrorAfterRadii;

        return new RawAccelSyncTaskMetrics(
            candidateId,
            FlickTrials: flickTrials,
            FlickHits: flickHits,
            MedianFlickSpawnToClickMs: medianFlick,
            FlickOvershootRate: overshootRate,
            MedianFlickOvershootRadii: overshootDepth,
            FlickUnderreachRate: underreachRate,
            MedianFlickUnderreachRadii: underreachDepth,
            MicroTrials: microTrials,
            MicroHits: microHits,
            MedianMicroEndpointErrorRadii: endpoint,
            MicroCorrectionCount: correction,
            MicroPathEfficiency: efficiency,
            TrackingNormalizedErrorRms: trackRms,
            TrackingJitterRms: jitterRms,
            TrackingLagMs: trackingAnalysis?.MedianCrosshairResponseLagMs,
            TrackingReversalError: reversal,
            ValidBlocks: flickTrials == flickTargetCount
                && microTrials == microTargetCount
                && trialCaptures.Count == flickTargetCount + microTargetCount
                && trialCaptures.All(x => x.Analysis.ValidSampleCount >= 3 && x.Analysis.TimestampGapCount <= 3)
                && (targetDesignId != RawAccelSyncCrossFactorDesign.DesignId
                    || RawAccelSyncCrossFactorDesign.ValidateRun(trialCaptures, targetDesignId).IsValid)
                && trackingAimSamples.Count >= 120
                && (trackingCrossFactorSequence.Count > 0
                    ? trackingCrossFactorCells.Count == RawAccelSyncTrackingCrossFactorDesign.RowsPerSession
                        && trackingCrossFactorValidationStatus.StartsWith("PASS", StringComparison.Ordinal)
                    : trackingAnalysis is { Geometry.TimestampGapCount: <= 3 })
                && droppedSamples <= 3
                && droppedCaptureSamples == 0 ? 1 : 0,
            DroppedSamples: droppedSamples + droppedCaptureSamples,
            MedianFlickStableAcquisitionMs: medianStableAcquisition,
            FlickStableAcquisitionCount: flickStableAcquisitionTimes.Count,
            FlickFirstEntryTimeMs: Median(flickResults.Select(x => x.FirstEntryTimeMs ?? double.NaN).ToArray()),
            FlickMovementOnsetLatencyMs: Median(flickResults.Select(x => x.MovementOnsetLatencyMs ?? double.NaN).ToArray()),
            FlickMovementToFirstEntryMs: Median(flickResults.Select(x => x.MovementTimeToFirstEntryMs ?? double.NaN).ToArray()),
            FlickFirstEntryToClickMs: Median(flickResults.Select(x => x.FirstEntryToClickMs ?? double.NaN).ToArray()),
            FlickOnTargetDwellBeforeClickMs: Median(flickResults.Select(x => x.OnTargetDwellBeforeClickMs ?? double.NaN).ToArray()),
            FlickMeanNormalizedError: Median(flickResults.Select(x => x.NormalizedErrorMean ?? double.NaN).ToArray()),
            FlickP95NormalizedError: Median(flickResults.Select(x => x.NormalizedErrorP95 ?? double.NaN).ToArray()),
            FlickMeanCrossTrackErrorDeg: Median(flickResults.Select(x => x.MovementErrorDeg ?? double.NaN).ToArray()),
            MicroFirstEntryTimeMs: Median(microResults.Select(x => x.FirstEntryTimeMs ?? double.NaN).ToArray()),
            MicroMovementOnsetLatencyMs: Median(microResults.Select(x => x.MovementOnsetLatencyMs ?? double.NaN).ToArray()),
            MicroMovementToFirstEntryMs: Median(microResults.Select(x => x.MovementTimeToFirstEntryMs ?? double.NaN).ToArray()),
            MicroFirstEntryToClickMs: Median(microResults.Select(x => x.FirstEntryToClickMs ?? double.NaN).ToArray()),
            MicroOnTargetDwellBeforeClickMs: Median(microResults.Select(x => x.OnTargetDwellBeforeClickMs ?? double.NaN).ToArray()),
            MicroMeanNormalizedError: Median(microResults.Select(x => x.NormalizedErrorMean ?? double.NaN).ToArray()),
            MicroP95NormalizedError: Median(microResults.Select(x => x.NormalizedErrorP95 ?? double.NaN).ToArray()),
            MicroCrossTrackMissRadii: Median(microResults.Select(x => x.CrossTrackMissRadii ?? double.NaN).ToArray()),
            TrackingMeanNormalizedError: trackingAnalysis?.Geometry.NormalizedErrorMean,
            TrackingP95NormalizedError: trackingAnalysis?.Geometry.NormalizedErrorP95,
            TrackingJitterRmsDegrees: trackingAnalysis?.JitterResidualRmsDeg,
            TrackingJitterP95Radii: trackingAnalysis?.JitterResidualP95Radii,
            TrackingDominantJitterFrequencyHz: trackingAnalysis?.DominantJitterFrequencyHz,
            TrackingReversalLagMs: trackingAnalysis?.MedianCrosshairResponseLagMs,
            TrackingReversalLeadMs: trackingAnalysis?.MedianCrosshairResponseLeadMs,
            TrackingReacquisitionMs: trackingAnalysis?.MedianReacquisitionAfterReversalMs,
            FittsMeanThroughputBitsPerSecond: fittsThroughput.Count > 0
                ? Median(fittsThroughput.Select(x => x.ThroughputBitsPerSecond).ToArray()) : null,
            FittsSequenceCount: fittsThroughput.Count,
            MedianMicroStableAcquisitionMs: microStableTimes.Length > 0 ? Median(microStableTimes) : null,
            MicroStableAcquisitionCount: microStableTimes.Length,
            MicroFirstEntryToStableMs: microFirstEntryToStable.Length > 0 ? Median(microFirstEntryToStable) : null,
            TrackingFirstEntryMs: trackingGeometry?.FirstEntryTimeMs,
            TrackingStableAcquisitionMs: trackingGeometry?.StableAcquisitionTimeMs,
            TrackingFirstEntryToStableMs: trackingGeometry?.FirstEntryToStableMs,
            TrackingStableReacquisitionMs: trackingAnalysis?.MedianStableReacquisitionAfterReversalMs,
            TrackingStableReacquisitionCount: stableTrackingReacquisitions,
            TrackingTargetExitCount: trackingGeometry?.TargetExitCount ?? 0,
            TrackingTargetReentryCount: trackingGeometry?.TargetReentryCount ?? 0,
            TrackingStableAcquisitionCount: trackingGeometry?.StableAcquisitionTimeMs is not null ? 1 : 0,
            TrackingTargetReversalCount: trackingAnalysis?.TargetReversalCount ?? 0,
            MicroAcquisitionCriteriaTrials: acquisitionPolicy != null ? microResults.Length : 0,
            TrackingAcquisitionCriteriaSessions: acquisitionPolicy != null ? 1 : 0);
    }

    static double? Median(IEnumerable<double> values) => RawAccelSyncTrialAnalyzer.Median(values);

    public override IEnumerable<(string Label, string Value)> ResultLines()
    {
        yield return (L.N("Experiment"), L.N("Raw Accel Synchronous Settings Finder"));
        yield return (L.N("Game sensitivity"), RawAccelSynchronousSettingsFinder.FixedGameSensitivity.ToString("0.0000000000", Inv));
        yield return (L.N("Mouse Sensor DPI"), sensorDpi.ToString(Inv));
        yield return (L.N("Output DPI"), preflight?.OutputDpi?.ToString("0.###", Inv) ?? "—");
        yield return (L.N("Output DPI factor"), preflight?.OutputDpi is { } outputDpi
            ? (outputDpi / RawAccelSynchronousSettingsFinder.StandardOutputDpi).ToString("0.###", Inv)
            : "—");
        yield return (L.N("DPI normalization"), preflight?.Dpi.Normalization.ToString() ?? "unknown");
        yield return (L.N("Profile"), rawProfile?.Name ?? "—");
        yield return (L.N("Manual driver confirmation"), manuallyConfirmed ? L.N("Confirmed by player; not programmatically verified") : L.N("Not confirmed"));
        yield return (L.N("Trial type"), repeatBaselineRun ? L.N("Baseline repeat · same experiment group")
            : baselineRun ? L.N("Baseline")
            : holdoutRun ? L.N("Matched holdout · baseline or candidate") : L.N("Candidate screening"));
        if (preflight?.Dpi.Bracket is { } bracket)
            yield return (L.N(directionalStudy ? "X reference bracket (before cap)" : "Sync Speed search bracket"), $"{bracket.Minimum:0.###} – {bracket.Maximum:0.###} · {bracket.Unit}");
        yield return (L.N("Stable acquisition criteria"),
            acquisitionPolicy == null
                ? L.N("Flick 80 ms · Micro / Tracking criteria not registered")
                : $"Flick {acquisitionPolicy.FlickStableDwellMs:0.###} ms · Micro {acquisitionPolicy.MicroStableDwellMs:0.###} ms · Tracking {acquisitionPolicy.TrackingStableDwellMs:0.###} ms · Tracking re-acquisition {acquisitionPolicy.TrackingReacquisitionDwellMs:0.###} ms");
        if (targetDesignId.Length > 0)
        {
            yield return (L.N("Target design"), $"{targetDesignId} · {flickTargetCount} Flick + {microTargetCount} Micro rows");
            yield return (L.N("Target design validation"), targetDesignValidationStatus.Length > 0
                ? targetDesignValidationStatus : L.N("Validation pending"));
        }
        if (trackingCrossFactorSequence.Count > 0)
            yield return (L.N("Tracking validation"), trackingCrossFactorValidationStatus);
        if (metrics != null && orderSchedule != null)
            yield return (L.N("Session quality"), metrics.ValidBlocks > 0
                ? L.N("Valid capture · review results in History after fixed N")
                : L.F($"Invalid capture · frame gaps {droppedSamples}, capture drops {droppedCaptureSamples}. Repeat this slot."));
        if (metrics != null && orderSchedule == null)
        {
            yield return (L.N("Flick hit rate"), $"{metrics.FlickHitRate?.ToString("P1", Inv) ?? "—"} · {metrics.FlickTrials} trials");
            yield return (L.N("Flick spawn-to-click median"), metrics.MedianFlickSpawnToClickMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Flick stable acquisition median · 80 ms dwell"), metrics.MedianFlickStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Flick stable acquisition rate"), metrics.FlickStableAcquisitionRate?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Flick first entry / onset → entry"), $"{metrics.FlickFirstEntryTimeMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.FlickMovementToFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Flick entry → click / on-target dwell"), $"{metrics.FlickFirstEntryToClickMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.FlickOnTargetDwellBeforeClickMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Flick normalized error mean / P95"), $"{metrics.FlickMeanNormalizedError?.ToString("0.000 R", Inv) ?? "—"} / {metrics.FlickP95NormalizedError?.ToString("0.000 R", Inv) ?? "—"}");
            yield return (L.N("Session quality gate"), metrics.ValidBlocks > 0 ? L.N("PASS · 1 independent session") : L.N("FAIL · excluded from recommendation"));
            yield return (L.N("Dropped frame gaps / capture drops"), $"{droppedSamples} / {droppedCaptureSamples}");
            yield return (L.N("Flick overshoot rate"), metrics.FlickOvershootRate?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Flick underreach rate"), metrics.FlickUnderreachRate?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Median underreach depth"), metrics.MedianFlickUnderreachRadii?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Micro hit rate"), $"{metrics.MicroHitRate?.ToString("P1", Inv) ?? "—"} · {metrics.MicroTrials} trials");
            yield return (L.N("Micro normalized endpoint error"), metrics.MedianMicroEndpointErrorRadii?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Micro first entry / onset → entry"), $"{metrics.MicroFirstEntryTimeMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.MicroMovementToFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Micro entry → click / on-target dwell"), $"{metrics.MicroFirstEntryToClickMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.MicroOnTargetDwellBeforeClickMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Micro stable acquisition median / rate"), $"{metrics.MedianMicroStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.MicroStableAcquisitionRate?.ToString("P1", Inv) ?? "—"}");
            yield return (L.N("Micro first entry → stable"), metrics.MicroFirstEntryToStableMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Micro corrections / path efficiency"), $"{metrics.MicroCorrectionCount?.ToString("0.00", Inv) ?? "—"} / {metrics.MicroPathEfficiency?.ToString("P1", Inv) ?? "—"}");
            yield return (L.N("Tracking normalized error mean / P95"), $"{metrics.TrackingMeanNormalizedError?.ToString("0.000 R", Inv) ?? "—"} / {metrics.TrackingP95NormalizedError?.ToString("0.000 R", Inv) ?? "—"}");
            yield return (L.N("Tracking jitter RMS · game-observed target-relative"), $"{metrics.TrackingJitterRms?.ToString("0.000 R", Inv) ?? "—"} / {metrics.TrackingJitterRmsDegrees?.ToString("0.000°", Inv) ?? "—"}");
            yield return (L.N("Tracking jitter P95 / dominant frequency"), $"{metrics.TrackingJitterP95Radii?.ToString("0.000 R", Inv) ?? "—"} / {metrics.TrackingDominantJitterFrequencyHz?.ToString("0.00 Hz", Inv) ?? "—"}");
            yield return (L.N("Tracking first entry / stable acquisition"), $"{metrics.TrackingFirstEntryMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.TrackingStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Tracking first entry → stable / rate"), $"{metrics.TrackingFirstEntryToStableMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.TrackingStableAcquisitionRate?.ToString("P1", Inv) ?? "—"}");
            yield return (L.N("Tracking stable re-acquisition median / count"), $"{metrics.TrackingStableReacquisitionMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.TrackingStableReacquisitionCount.ToString(Inv)}");
            yield return (L.N("Tracking exits / re-entries / reversals"), $"{metrics.TrackingTargetExitCount.ToString(Inv)} / {metrics.TrackingTargetReentryCount.ToString(Inv)} / {metrics.TrackingTargetReversalCount.ToString(Inv)}");
            yield return (L.N("Tracking reversal lag / lead"), $"{metrics.TrackingReversalLagMs?.ToString("0.0 ms", Inv) ?? "—"} / {metrics.TrackingReversalLeadMs?.ToString("0.0 ms", Inv) ?? "—"}");
            yield return (L.N("Tracking first re-entry latency after reversal"), metrics.TrackingReacquisitionMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Fitts sequence throughput"), metrics.FittsMeanThroughputBitsPerSecond?.ToString("0.00 bits/s", Inv) ?? "—");
            yield return (L.N("Fitts valid sequences"), metrics.FittsSequenceCount.ToString(Inv));
            RawAccelSyncCurveSummary? activeCurveSummary = profile is { } activeProfile
                ? RawAccelSynchronousSettingsFinder.SummarizeCurve(
                    RawAccelSyncAxis.Create(activeProfile.X.Gain, activeProfile.X.Motivity,
                        activeProfile.X.Gamma, activeProfile.X.SyncSpeed, activeProfile.X.Smooth),
                    activeProfile.X.SyncSpeed, activeProfile.RangeX)
                : null;
            foreach (var diagnosis in RawAccelSynchronousSettingsFinder.Diagnose(
                         metrics, profile, preflight, activeCurveSummary))
            {
                yield return (L.N("Diagnostic pattern"), diagnosis.Pattern);
                yield return (L.N("Confidence"), diagnosis.Confidence);
                yield return (L.N("Theoretical curve evidence"), diagnosis.TheoreticalEvidence);
                yield return (L.N("Measured gameplay evidence"), diagnosis.GameplayEvidence);
                yield return (L.N("Experiment context / limits"), diagnosis.ContextEvidence);
                yield return (L.N("Next discriminating test"), diagnosis.DiscriminatingNextTest);
            }
        }
        if (experimentGroupId.Length > 0) yield return (L.N("Experiment group"), experimentGroupId);
        if (orderSchedule != null)
        {
            int orderTotal = interactionPlan != null
                ? RawAccelSyncFactorialInteraction.TotalSessions(interactionPlan)
                : RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule);
            yield return (L.N("Counterbalanced schedule"),
                interactionPlan != null
                    ? $"2×2 factorial · {RawAccelSyncFactorialInteraction.PairLabel(interactionPlan.FactorPair)} · session {orderSlotIndex + 1}/{orderTotal} · cell {orderCondition}"
                    : $"{orderSchedule.Stage} · {orderSchedule.OrderPattern} · session {orderSlotIndex + 1}/{orderTotal} · condition {orderCondition}");
            yield return (L.N("Scheduled warm-up / minimum rest"),
                $"{orderSchedule.WarmupSeconds:0.##} s / {orderSchedule.MinimumRestSeconds:0.##} s");
            if (orderRestAcknowledged)
                yield return (L.N("Rest acknowledgement"),
                    $"{orderRestElapsedSeconds:0.##} s elapsed before unscored familiarization");
        }
        if (baselineRun) yield return (L.N("Group role"), repeatBaselineRun ? L.N("Baseline repeat") : L.N("Baseline"));
        if (savedRecordPath != null) yield return (L.N("Saved candidate"), savedRecordPath);
        if (abortReason.Length > 0) yield return (L.N("Discard reason"), abortReason);
    }

    static string Signature(RawAccelSyncProfile p, int dpi, RawAccelSyncDpiResolution resolved,
        int gamePolling, double? rawDefaultPolling, double? rawMatchedPolling, bool? constantTimeInterval,
        bool? defaultPollTimeLock, double? defaultMinimumTimeMs, double? defaultMaximumTimeMs,
        bool? matchedPollTimeLock, double? matchedMinimumTimeMs, double? matchedMaximumTimeMs,
        float padWidth, float padHeight, string style) =>
        string.Join("|",
            p.Name, dpi, resolved.Normalization, resolved.RawAccelDeviceDpi,
            resolved.Source, resolved.DeviceIdentity, gamePolling, rawDefaultPolling, rawMatchedPolling,
            constantTimeInterval, defaultPollTimeLock, defaultMinimumTimeMs, defaultMaximumTimeMs,
            matchedPollTimeLock, matchedMinimumTimeMs, matchedMaximumTimeMs, padWidth, padHeight, style,
            p.Combined, p.LpNorm, p.DomainX, p.DomainY, p.RangeX, p.RangeY, p.OutputDpi,
            p.YxOutputDpiRatio, p.LrOutputDpiRatio, p.UdOutputDpiRatio,
            p.RotationDegrees, p.SnapDegrees, p.InputSpeedCap,
            p.InputSmoothHalfLife, p.ScaleSmoothHalfLife, p.OutputSmoothHalfLife,
            AxisSignature(p.X), AxisSignature(p.Y));

    static string AxisSignature(RawAccelSyncAxis axis) =>
        string.Join(";", axis.Mode, axis.Gain, axis.Motivity, axis.Gamma, axis.SyncSpeed, axis.Smooth);

    static string ContextId(RawAccelSyncProfile p, int dpi, RawAccelSyncDpiResolution resolved,
        int gamePolling, double? rawDefaultPolling, double? rawMatchedPolling, bool? constantTimeInterval,
        bool? defaultPollTimeLock, double? defaultMinimumTimeMs, double? defaultMaximumTimeMs,
        bool? matchedPollTimeLock, double? matchedMinimumTimeMs, double? matchedMaximumTimeMs,
        float padWidth, float padHeight, string style)
    {
        string context = string.Join("|",
            p.Name, dpi, resolved.Normalization, resolved.RawAccelDeviceDpi, resolved.Source,
            resolved.DeviceIdentity, gamePolling, rawDefaultPolling, rawMatchedPolling, constantTimeInterval,
            defaultPollTimeLock, defaultMinimumTimeMs, defaultMaximumTimeMs,
            matchedPollTimeLock, matchedMinimumTimeMs, matchedMaximumTimeMs,
            // Domain and Range are allowed one-at-a-time experiment variables; their candidate values
            // must not change the identity of the hardware / session context.
            padWidth, padHeight, style, p.Combined, p.LpNorm,
            p.OutputDpi, p.YxOutputDpiRatio, p.LrOutputDpiRatio,
            p.UdOutputDpiRatio, p.RotationDegrees, p.SnapDegrees, p.InputSpeedCap,
            p.InputSmoothHalfLife, p.ScaleSmoothHalfLife, p.OutputSmoothHalfLife);
        return CandidateId(context);
    }

    bool PrepareExperimentGroup()
    {
        var history = RawAccelSyncSettingsHistory.LoadForReview();

        acquisitionPolicy = null;
        targetDesignId = "";
        targetDesignValidationStatus = "";
        if (requestedInteractionStudyId.Length > 0)
        {
            var study = RawAccelSyncFactorialInteraction.Load(requestedInteractionStudyId);
            string studyError = study == null ? "Study ID was not found." : "";
            if (study == null || !RawAccelSyncFactorialInteraction.Validate(study, out studyError))
            {
                phase = Phase.Blocked;
                message = L.F($"The factorial interaction study is unavailable or invalid: {studyError}");
                return false;
            }
            int slot = study.CompletedRunIds.Count;
            if (slot >= RawAccelSyncFactorialInteraction.TotalSessions(study))
            {
                phase = Phase.Blocked;
                message = L.N("The factorial interaction fixed-N schedule is complete. Review it in Synchronous History.");
                return false;
            }

            int condition = RawAccelSyncFactorialInteraction.ConditionAt(study, slot);
            var cell = study.Cells[condition];
            var source = RawAccelSyncSettingsHistory.LoadByRunIds(new[] { study.SourceBaselineRunId })
                .FirstOrDefault(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0
                    && x.DriverProfileManuallyConfirmed
                    && x.ExperimentGroupId == study.SourceExperimentGroupId
                    && x.ExperimentContextId == study.ExperimentContextId
                    && x.ProfileSignature == study.BaselineProfileSignature);
            if (source == null)
            {
                phase = Phase.Blocked;
                message = L.N("The original confirmed baseline record is missing or no longer matches this factorial plan.");
                return false;
            }
            targetDesignId = source.TargetDesignId ?? "";
            trackingDirection = source.TrackingDirection;
            var persistedAcquisitionPolicy = RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(study.SourceExperimentGroupId);
            if (study.SchemaVersion >= 2)
            {
                if (study.AcquisitionPolicy == null
                    || !RawAccelSyncAcquisitionPolicyValidation.Validate(
                        study.AcquisitionPolicy, study.SourceExperimentGroupId, out _)
                    || study.AcquisitionPolicy.RegisteredUtc > study.RegisteredUtc
                    || (RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(study.SourceExperimentGroupId)
                        && persistedAcquisitionPolicy != study.AcquisitionPolicy)
                    || (persistedAcquisitionPolicy != null && persistedAcquisitionPolicy != study.AcquisitionPolicy))
                {
                    phase = Phase.Blocked;
                    message = L.N("This factorial study has a missing, invalid or mismatched immutable 15.5 acquisition-policy snapshot. No session was scored.");
                    return false;
                }
                acquisitionPolicy = study.AcquisitionPolicy;
            }
            else
            {
                // Legacy factorial plans may finish without retroactively applying 15.5 thresholds.
                if (study.AcquisitionPolicy != null
                    || RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(study.SourceExperimentGroupId))
                {
                    phase = Phase.Blocked;
                    message = L.N("This legacy factorial study cannot receive 15.5 criteria retroactively. Complete it without Micro/Tracking stable-acquisition fields, or create a new baseline group for a 15.5-controlled study.");
                    return false;
                }
                acquisitionPolicy = null;
            }
            if (!RawAccelSyncFactorialInteraction.ValidateAgainstSource(study, source, out string sourceValidationError))
            {
                phase = Phase.Blocked;
                message = L.F($"The source baseline or one of the persisted factorial cells failed identity validation: {sourceValidationError}. No session was scored.");
                return false;
            }
            if (!string.Equals(experimentContextId, study.ExperimentContextId, StringComparison.Ordinal))
            {
                phase = Phase.Blocked;
                message = L.N("The active mouse / DPI / polling / mousepad context differs from the pre-registered factorial study.");
                return false;
            }
            if (!string.Equals(candidateId, cell.CandidateId, StringComparison.Ordinal)
                || !string.Equals(profileSignature, cell.ProfileSignature, StringComparison.Ordinal))
            {
                phase = Phase.Blocked;
                message = L.F($"ORDER SLOT {slot + 1}/{RawAccelSyncFactorialInteraction.TotalSessions(study)} EXPECTS CELL {cell.Code}. Load the exact pre-registered profile in Raw Accel; no trial was scored.");
                return false;
            }

            interactionPlan = study;
            experimentGroupId = study.StudyId;
            baselineRun = condition == 0;
            repeatBaselineRun = false;
            holdoutRun = false;
            orderSchedule = RawAccelSyncFactorialInteraction.CreateSessionProxy(study, slot);
            orderSlotIndex = slot;
            orderCondition = cell.Code;
            orderRestElapsedSeconds = 0;
            orderRestAcknowledged = false;
            acquisitionPolicy ??= RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(experimentGroupId);
            return PrepareTrialConditionsForCurrentGroup();
        }

        if (requestedOrderScheduleId.Length > 0)
        {
            var schedule = RawAccelSyncSettingsHistory.LoadProfileOrderScheduleById(requestedOrderScheduleId);
            string scheduleError = schedule == null ? "The schedule ID was not found." : "";
            bool scheduleValid = schedule != null
                && RawAccelSyncSettingsHistory.ValidateProfileOrderSchedule(schedule, out scheduleError);
            if (!scheduleValid || schedule == null)
            {
                phase = Phase.Blocked;
                message = L.F($"The requested profile-order schedule is unavailable or invalid: {scheduleError}");
                return false;
            }

            experimentGroupId = schedule.ExperimentGroupId;
            var persistedAcquisitionPolicy = RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(experimentGroupId);
            if (schedule.SchemaVersion >= 3)
            {
                if (schedule.AcquisitionPolicy == null
                    || !RawAccelSyncAcquisitionPolicyValidation.Validate(
                        schedule.AcquisitionPolicy, experimentGroupId, out _)
                    || schedule.AcquisitionPolicy.RegisteredUtc >= schedule.CreatedUtc
                    || (RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(experimentGroupId)
                        && persistedAcquisitionPolicy != schedule.AcquisitionPolicy)
                    || (persistedAcquisitionPolicy != null
                        && persistedAcquisitionPolicy != schedule.AcquisitionPolicy))
                {
                    phase = Phase.Blocked;
                    message = L.N("This 15.5 order schedule has a missing, invalid or mismatched immutable acquisition-policy snapshot. No session was scored.");
                    return false;
                }
                acquisitionPolicy = schedule.AcquisitionPolicy;
            }
            else
            {
                // Schema-1/2 schedules predate 15.5. They may be completed as legacy comparisons,
                // but must not acquire a threshold retrospectively. Their Micro/Tracking stable fields stay unavailable.
                if (schedule.AcquisitionPolicy != null
                    || RawAccelSyncSettingsHistory.AcquisitionPolicyFileExists(experimentGroupId))
                {
                    phase = Phase.Blocked;
                    message = L.N("This legacy order schedule cannot be assigned 15.5 criteria retroactively. Complete it without Micro/Tracking stable-acquisition fields, or start a new baseline group for a 15.5-controlled comparison.");
                    return false;
                }
                acquisitionPolicy = null;
            }
            var groupRecords = history.Where(x => string.Equals(x.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)).ToArray();
            var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout
                    && string.Equals(x.CandidateId, schedule.BaselineCandidateId, StringComparison.Ordinal)
                    && string.Equals(x.ProfileSignature, schedule.BaselineProfileSignature, StringComparison.Ordinal)
                    && x.Metrics.ValidBlocks > 0)
                .OrderBy(x => x.CreatedUtc).FirstOrDefault();
            var candidate = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout
                    && string.Equals(x.CandidateId, schedule.CandidateId, StringComparison.Ordinal)
                    && string.Equals(x.ProfileSignature, schedule.CandidateProfileSignature, StringComparison.Ordinal)
                    && x.Metrics.ValidBlocks > 0)
                .OrderBy(x => x.CreatedUtc).FirstOrDefault();

            string contextReason = "";
            bool contextMatches = baseline != null && candidate != null
                && RawAccelSyncSettingsHistory.SameExperimentContext(baseline, candidate, out contextReason);
            if (baseline == null || candidate == null
                || !contextMatches
                || !string.Equals(schedule.ExperimentContextId, experimentContextId, StringComparison.Ordinal)
                || !string.Equals(schedule.ExperimentContextId, baseline.ExperimentContextId, StringComparison.Ordinal))
            {
                phase = Phase.Blocked;
                message = L.F($"The saved order schedule no longer matches the saved baseline/candidate context. {contextReason}");
                return false;
            }
            if (!string.Equals(baseline.TargetDesignId ?? "", candidate.TargetDesignId ?? "", StringComparison.Ordinal))
            {
                phase = Phase.Blocked;
                message = L.N("The baseline and candidate use different target-design protocols. Start a new baseline group; target designs cannot be mixed within one comparison.");
                return false;
            }
            targetDesignId = baseline.TargetDesignId ?? "";
            trackingDirection = baseline.TrackingDirection;

            if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    baseline.Profile, candidate.Profile, out string changedParameter))
            {
                phase = Phase.Blocked;
                message = L.F($"The scheduled profiles are not an isolated one-parameter comparison: {changedParameter}");
                return false;
            }

            if (schedule.Stage == RawAccelSyncProfileOrder.StageHoldout)
            {
                var margins = RawAccelSyncSettingsHistory.LoadNonInferiorityMargins(experimentGroupId);
                if (margins?.RequireLaterDay == true)
                {
                    var earliest = RawAccelSyncSettingsHistory.EarliestHoldout(groupRecords, experimentGroupId);
                    if (!earliest.HasValue || DateTimeOffset.UtcNow < earliest.Value)
                    {
                        phase = Phase.Blocked;
                        message = earliest.HasValue
                            ? L.F($"Later-day holdout starts after {earliest.Value.ToLocalTime():yyyy-MM-dd HH:mm} local time. The slot remains due.")
                            : L.N("No committed screening sessions found for the later-day holdout.");
                        return false;
                    }
                }
                if (margins == null)
                {
                    phase = Phase.Blocked;
                    message = L.N("The holdout order schedule requires all six non-inferiority margins to be registered first.");
                    return false;
                }
                var screeningSchedule = RawAccelSyncSettingsHistory.LoadProfileOrderSchedule(
                    experimentGroupId, schedule.CandidateId, RawAccelSyncProfileOrder.StageScreening);
                if (screeningSchedule == null || !RawAccelSyncSettingsHistory.IsProfileOrderScheduleComplete(screeningSchedule))
                {
                    phase = Phase.Blocked;
                    message = L.N("Complete the candidate's counterbalanced screening schedule before running its holdout schedule.");
                    return false;
                }
            }

            orderSlotIndex = schedule.CompletedRunIds.Count;
            if (orderSlotIndex >= RawAccelSyncProfileOrder.TotalSessionCount(schedule))
            {
                phase = Phase.Blocked;
                message = L.N("This profile-order schedule is complete. Create a new experiment group for another comparison.");
                return false;
            }
            orderCondition = RawAccelSyncProfileOrder.ConditionAt(schedule.OrderPattern, orderSlotIndex);
            string expectedCandidateId = orderCondition == "A" ? schedule.BaselineCandidateId : schedule.CandidateId;
            string expectedSignature = orderCondition == "A" ? schedule.BaselineProfileSignature : schedule.CandidateProfileSignature;
            if (!string.Equals(candidateId, expectedCandidateId, StringComparison.Ordinal)
                || !string.Equals(profileSignature, expectedSignature, StringComparison.Ordinal))
            {
                string expectedLabel = orderCondition == "A" ? "BASELINE (A)" : "CANDIDATE (B)";
                phase = Phase.Blocked;
                message = L.F($"ORDER SLOT {orderSlotIndex + 1}/{RawAccelSyncProfileOrder.TotalSessionCount(schedule)} EXPECTS {expectedLabel}. Current settings.json profile does not match. Change the profile externally, then launch this same next slot from Synchronous History. No trial was scored.");
                return false;
            }

            orderSchedule = schedule;
            baselineRun = orderCondition == "A";
            repeatBaselineRun = false;
            holdoutRun = schedule.Stage == RawAccelSyncProfileOrder.StageHoldout;
            orderRestElapsedSeconds = 0;
            orderRestAcknowledged = false;
        }
        else if (repeatBaselineRun)
        {
            var baselineRepeat = history.Where(x => x.IsBaseline && !x.IsHoldout
                    && x.Metrics.ValidBlocks > 0
                    && string.Equals(x.ExperimentContextId, experimentContextId, StringComparison.Ordinal)
                    && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal))
                .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
            if (baselineRepeat == null)
            {
                phase = Phase.Blocked;
                message = L.N("No valid baseline with this exact profile/context exists to repeat. Press B to create a new baseline group.");
                return false;
            }
            experimentGroupId = baselineRepeat.ExperimentGroupId;
            targetDesignId = baselineRepeat.TargetDesignId ?? "";
            trackingDirection = baselineRepeat.TrackingDirection;
            var baselineGroupRecords = history.Where(x =>
                string.Equals(x.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)).ToArray();
            if (RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(experimentGroupId).Count > 0
                || baselineGroupRecords.Any(x => x.SchemaVersion >= 4))
            {
                phase = Phase.Blocked;
                message = L.N("R is reserved for legacy unscheduled groups. New experiments use the persisted counterbalanced schedule from Synchronous History; do not add manual baseline repeats.");
                return false;
            }
            baselineRun = true;
        }
        else if (baselineRun)
        {
            experimentGroupId = Guid.NewGuid().ToString("N");
            targetDesignId = RawAccelSyncCrossFactorDesign.DesignId;
            orderSchedule = null;
            orderSlotIndex = -1;
            orderCondition = "";
        }
        else
        {
            var baseline = history.Where(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0
                    && string.IsNullOrWhiteSpace(x.InteractionStudyId)
                    && string.Equals(x.ExperimentContextId, experimentContextId, StringComparison.Ordinal))
                .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
            if (baseline == null)
            {
                phase = Phase.Blocked;
                message = L.N("No matching baseline exists. Press B and run a baseline before screening a candidate.");
                return false;
            }
            experimentGroupId = baseline.ExperimentGroupId;
            targetDesignId = baseline.TargetDesignId ?? "";
            trackingDirection = baseline.TrackingDirection;
            var groupRecords = history.Where(x => string.Equals(x.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)).ToArray();
            var schedules = RawAccelSyncSettingsHistory.LoadProfileOrderSchedules(experimentGroupId);
            var registeredPowerPlan = RawAccelSyncSettingsHistory.LoadPowerPlan(experimentGroupId);

            if (registeredPowerPlan != null && !holdoutRun)
            {
                phase = Phase.Blocked;
                message = L.N("This group has an immutable fixed-N power plan. Start the exact next profile-order slot from Synchronous History; manual candidate sessions cannot bypass the registered sequence. Use B to start a separate experiment group for another study.");
                return false;
            }

            if (holdoutRun)
            {
                if (schedules.Any(x => x.Stage == RawAccelSyncProfileOrder.StageScreening)
                    || groupRecords.Any(x => x.SchemaVersion >= 4))
                {
                    phase = Phase.Blocked;
                    message = L.N("This experiment group uses the counterbalanced protocol. Register margins and create/launch the winner's HOLDOUT order schedule from Synchronous History; manual H is reserved for legacy groups without schema-4 sessions.");
                    return false;
                }

                bool screened = groupRecords.Any(x => !x.IsHoldout
                    && x.Metrics.ValidBlocks > 0
                    && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal));
                if (!screened)
                {
                    phase = Phase.Blocked;
                    message = L.N("This profile has no valid screening run in the selected baseline group. Run it once as an exploratory candidate, then register the comparison schedule in Synchronous History.");
                    return false;
                }
                if (RawAccelSyncSettingsHistory.LoadNonInferiorityMargins(experimentGroupId) == null)
                {
                    phase = Phase.Blocked;
                    message = L.N("Holdout is blocked until all six non-inferiority margins are pre-registered in Synchronous History.");
                    return false;
                }
            }
            else
            {
                if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                        baseline.Profile, profile!, out string changed))
                {
                    phase = Phase.Blocked;
                    message = L.F($"Candidate must differ from the baseline by exactly one parameter. Current diff: {changed}.");
                    return false;
                }

                foreach (var prior in groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0))
                {
                    if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                            baseline.Profile, prior.Profile, out string priorChange)
                        || !string.Equals(priorChange, changed, StringComparison.Ordinal))
                    {
                        phase = Phase.Blocked;
                        message = L.N("This baseline group already contains a different parameter experiment. Press B to start a separate group.");
                        return false;
                    }
                }

                if (schedules.Any(x => string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal)
                    || string.Equals(x.BaselineCandidateId, candidateId, StringComparison.Ordinal)))
                {
                    phase = Phase.Blocked;
                    message = L.N("This profile is already part of a persisted order schedule. Open Synchronous History and use START NEXT ORDERED SESSION.");
                    return false;
                }

                bool hasPreview = groupRecords.Any(x => !x.IsBaseline && !x.IsHoldout
                    && x.Metrics.ValidBlocks > 0
                    && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal));
                if (hasPreview)
                {
                    phase = Phase.Blocked;
                    message = L.N("This candidate already has its one exploratory preview run. Open Synchronous History, enter the warm-up and rest durations, and create its counterbalanced schedule.");
                    return false;
                }
            }
        }

        acquisitionPolicy ??= RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(experimentGroupId);
        return PrepareTrialConditionsForCurrentGroup();
    }

    bool PrepareTrialConditionsForCurrentGroup()
    {
        bool useCrossFactorDesign = string.Equals(
            targetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal);
        if (!Enum.IsDefined(trackingDirection) || (targetDesignId.Length > 0 && !useCrossFactorDesign))
        {
            phase = Phase.Blocked;
            message = L.F($"Unknown target-design version '{targetDesignId}'. No trials were scored.");
            return false;
        }
        if (useCrossFactorDesign && !RawAccelSyncCrossFactorDesign.ValidateOrthogonality(out string designError))
        {
            phase = Phase.Blocked;
            message = L.F($"The registered OA72 target design failed validation: {designError}");
            return false;
        }

        flickTargetCount = useCrossFactorDesign ? RawAccelSyncCrossFactorDesign.RowsPerTask : LegacyFlickTargetCount;
        microTargetCount = useCrossFactorDesign ? RawAccelSyncCrossFactorDesign.RowsPerTask : LegacyMicroTargetCount;
        string seedMaterial = experimentGroupId + (holdoutRun ? "|holdout" : "|screening");
        if (useCrossFactorDesign) seedMaterial += "|" + targetDesignId;
        trialSeed = SeedFor(seedMaterial);
        trialRandom = new Random(trialSeed);
        flickConditions = useCrossFactorDesign
            ? BuildCrossFactorTrialConditions(flick: true)
            : BuildTrialConditions(flickTargetCount, flick: true);
        microConditions = useCrossFactorDesign
            ? BuildCrossFactorTrialConditions(flick: false)
            : BuildTrialConditions(microTargetCount, flick: false);
        return true;
    }

    static int SeedFor(string value)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToInt32(digest, 0) & int.MaxValue;
    }

    float TrialRange(float minimum, float maximum) =>
        minimum + (float)trialRandom.NextDouble() * (maximum - minimum);

    static string ClassifyAmplitudeStratum(double actualAmplitude, bool flick)
    {
        double minimum = flick ? 8.0 : 1.2;
        double maximum = flick ? 34.0 : 5.5;
        if (!double.IsFinite(actualAmplitude) || actualAmplitude < minimum) return "below-range";
        if (actualAmplitude > maximum) return "above-range";
        double third = (maximum - minimum) / 3.0;
        return actualAmplitude < minimum + third ? "short"
            : actualAmplitude < minimum + 2 * third ? "medium" : "long";
    }

    static string ClassifyDirectionStratum(Vector2 approach)
    {
        double x = approach.X, y = approach.Y;
        double ax = Math.Abs(x), ay = Math.Abs(y);
        if (ax < 1e-6 && ay < 1e-6) return "stationary";
        if (ax >= 2 * ay) return x < 0 ? "Horizontal Left" : "Horizontal Right";
        if (ay >= 2 * ax) return y > 0 ? "Vertical Up" : "Vertical Down";
        string horizontal = x < 0 ? "Left" : "Right";
        string vertical = y > 0 ? "Up" : "Down";
        return $"Diagonal {vertical}-{horizontal}";
    }

    TrialCondition[] BuildCrossFactorTrialConditions(bool flick)
    {
        double referenceRadius = AimPlusMath.RadiusDeg(0.14f, 18f);
        var plan = RawAccelSyncCrossFactorDesign.BuildBalancedSequence(flick, referenceRadius, trialRandom);
        return plan.Select(x => new TrialCondition(
            x.DistanceStratum, x.DistanceMinimum, x.DistanceMaximum,
            x.SizeStratum, x.TargetAngularRadiusDeg,
            x.AmplitudeStratum, x.AmplitudeMinimumDeg, x.AmplitudeMaximumDeg,
            x.DirectionStratum,
            x.RowIndex, x.DistanceLevel, x.SizeLevel, x.AmplitudeLevel, x.DirectionLevel)).ToArray();
    }

    TrialCondition[] BuildTrialConditions(int count, bool flick)
    {
        var distances = flick
            ? new[]
            {
                new TrialCondition("near", 18f, 22.6667f, "", 0, "", 0, 0, ""),
                new TrialCondition("medium", 22.6667f, 27.3333f, "", 0, "", 0, 0, ""),
                new TrialCondition("far", 27.3333f, 32f, "", 0, "", 0, 0, ""),
            }
            : new[]
            {
                new TrialCondition("near", 10f, 12.6667f, "", 0, "", 0, 0, ""),
                new TrialCondition("medium", 12.6667f, 15.3333f, "", 0, "", 0, 0, ""),
                new TrialCondition("far", 15.3333f, 18f, "", 0, "", 0, 0, ""),
            };
        double referenceRadius = AimPlusMath.RadiusDeg(0.14f, 18f);
        var sizes = new[]
        {
            new TrialCondition("", 0, 0, "small", referenceRadius * 0.75, "", 0, 0, ""),
            new TrialCondition("", 0, 0, "medium", referenceRadius, "", 0, 0, ""),
            new TrialCondition("", 0, 0, "large", referenceRadius * 1.25, "", 0, 0, ""),
        };
        float amplitudeMin = flick ? 8f : 1.2f;
        float amplitudeMax = flick ? 34f : 5.5f;
        float oneThird = (amplitudeMax - amplitudeMin) / 3f;
        var amplitudes = new[]
        {
            new TrialCondition("", 0, 0, "", 0, "short", amplitudeMin, amplitudeMin + oneThird, ""),
            new TrialCondition("", 0, 0, "", 0, "medium", amplitudeMin + oneThird, amplitudeMin + 2 * oneThird, ""),
            new TrialCondition("", 0, 0, "", 0, "long", amplitudeMin + 2 * oneThird, amplitudeMax, ""),
        };
        var directions = new[] { "Horizontal Left", "Horizontal Right", "Vertical Up", "Vertical Down",
            "Diagonal Up-Left", "Diagonal Up-Right", "Diagonal Down-Left", "Diagonal Down-Right" };
        var d = Balanced(distances, count);
        var z = Balanced(sizes, count);
        var a = Balanced(amplitudes, count);
        var dir = Balanced(directions, count);
        var conditions = new TrialCondition[count];
        for (int i = 0; i < count; i++)
            conditions[i] = new TrialCondition(
                d[i].DistanceStratum, d[i].DistanceMinimum, d[i].DistanceMaximum,
                z[i].SizeStratum, z[i].TargetAngularRadiusDeg,
                a[i].AmplitudeStratum, a[i].AmplitudeMinimum, a[i].AmplitudeMaximum,
                dir[i]);
        Shuffle(conditions);
        return conditions;
    }

    T[] Balanced<T>(IReadOnlyList<T> categories, int count)
    {
        var result = Enumerable.Range(0, count).Select(i => categories[i % categories.Count]).ToArray();
        Shuffle(result);
        return result;
    }

    void Shuffle<T>(T[] values)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int j = trialRandom.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }

    internal static string BuildProfileSignature(RawAccelSyncSettingsRunRecord context, RawAccelSyncProfile candidate) =>
        Signature(candidate, context.MouseSensorDpi, context.DpiResolution, context.PollingHzConfigured,
            context.RawAccelDefaultPollingRateHz, context.RawAccelMatchedPollingRateHz,
            context.DefaultConstantTimeInterval, context.DefaultPollTimeLock,
            context.DefaultMinimumTimeMs, context.DefaultMaximumTimeMs,
            context.MatchedPollTimeLock, context.MatchedMinimumTimeMs, context.MatchedMaximumTimeMs,
            context.MousepadWidthCm, context.MousepadHeightCm, context.Playstyle);

    internal static string BuildCandidateId(string signature) => CandidateId(signature);

    static string CandidateId(string signature)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(signature));
        return Convert.ToHexString(hash)[..16];
    }
}

public sealed record RawAccelSyncCandidateUncertainty(
    string CandidateId,
    int IndependentSessions,
    RawAccelSyncConfidenceInterval? FlickHitRate95,
    RawAccelSyncConfidenceInterval? MicroHitRate95,
    RawAccelSyncConfidenceInterval? FlickOvershootRate95,
    RawAccelSyncConfidenceInterval? FlickUnderreachRate95,
    RawAccelSyncConfidenceInterval? MicroEndpointError95,
    RawAccelSyncConfidenceInterval? TrackingError95,
    RawAccelSyncIndependentEffectSize? FlickHitRateEffectVsBaseline,
    RawAccelSyncIndependentEffectSize? MicroHitRateEffectVsBaseline,
    RawAccelSyncIndependentEffectSize? TrackingErrorEffectVsBaseline);

public sealed record RawAccelSyncSettingsRunRecord(
    int SchemaVersion,
    string RunId,
    DateTimeOffset CreatedUtc,
    string CandidateId,
    string ProfileSignature,
    string ProfileName,
    int MouseSensorDpi,
    double GameSensitivity,
    float MousepadWidthCm,
    float MousepadHeightCm,
    string Playstyle,
    int PollingHzConfigured,
    double? RawAccelDefaultPollingRateHz,
    double? RawAccelMatchedPollingRateHz,
    bool? DefaultConstantTimeInterval,
    RawAccelSyncDpiResolution DpiResolution,
    RawAccelSyncProfile Profile,
    RawAccelSyncTaskMetrics Metrics,
    bool DriverProfileManuallyConfirmed,
    bool IsHoldout,
    int TrackingSamples,
    int TrackingJitterSamples,
    string ExperimentGroupId = "",
    bool IsBaseline = false,
    string ExperimentContextId = "",
    int TrialSeed = 0,
    bool? DefaultPollTimeLock = null,
    double? DefaultMinimumTimeMs = null,
    double? DefaultMaximumTimeMs = null,
    bool? MatchedPollTimeLock = null,
    double? MatchedMinimumTimeMs = null,
    double? MatchedMaximumTimeMs = null,
    IReadOnlyList<RawAccelSyncTrialCapture>? TrialCaptures = null,
    RawAccelSyncTrackingAnalysis? TrackingAnalysis = null,
    IReadOnlyList<RawAccelSyncFittsThroughput>? FittsThroughput = null,
    IReadOnlyList<RawAccelSyncStratumSummary>? StratumSummaries = null,
    int DroppedCaptureSamples = 0,
    string OrderScheduleId = "",
    string OrderPairCandidateId = "",
    string OrderStage = "",
    int OrderSlotIndex = -1,
    string OrderCondition = "",
    double OrderWarmupSeconds = 0,
    double OrderMinimumRestSeconds = 0,
    double? OrderRestElapsedSeconds = null,
    bool OrderRestAcknowledged = false,
    IReadOnlyList<RawAccelSyncTaskExperience>? HumanFeedback = null,
    RawAccelOriginalInputSummary? OriginalInput = null,
    string InteractionStudyId = "",
    int InteractionConditionIndex = -1,
    int InteractionSlotIndex = -1,
    RawAccelSyncAcquisitionPolicy? AcquisitionPolicy = null,
    string TargetDesignId = "",
    int TargetDesignVersion = 0,
    int TargetDesignRowsPerTask = 0,
    string TargetDesignValidationStatus = "",
    string TrackingCrossFactorDesignId = "",
    int TrackingCrossFactorDesignVersion = 0,
    string TrackingCrossFactorValidationStatus = "",
    IReadOnlyList<RawAccelSyncTrackingCrossFactorDesign.CellSummary>? TrackingCrossFactorCells = null,
    RawAccelTrackingDirection TrackingDirection = RawAccelTrackingDirection.Horizontal);

public sealed record RawAccelSyncNonInferiorityMargins(
    int SchemaVersion,
    string ExperimentGroupId,
    DateTimeOffset RegisteredUtc,
    double FlickHitRateDropPercentagePoints,
    double MicroHitRateDropPercentagePoints,
    double FlickOvershootIncreasePercentagePoints,
    double FlickUnderreachIncreasePercentagePoints,
    double MicroEndpointErrorIncreaseRadii,
    double TrackingNormalizedErrorIncreaseRadii,
    bool RequireLaterDay = false,
    int? NiSessionsPerCondition = null);

public enum RawAccelSyncNonInferiorityDecision
{
    NonInferior,
    Inferior,
    Inconclusive,
    Invalid
}

public static class RawAccelSyncNonInferiority
{
    // Planning scenario for the actual two-sided Bonferroni intervals used below.
    // At equal true means the distance to the harmful boundary is the NI margin.
    // Split beta across six guardrails because success requires all six to pass.
    public static int? PlanSessions(RawAccelSyncPowerPlan primary, RawAccelSyncNonInferiorityMargins margins)
    {
        if (primary.ExperimentGroupId != margins.ExperimentGroupId || primary.Endpoints.Count != 6) return null;
        int largest = 0;
        foreach (var endpoint in primary.Endpoints)
        {
            double margin = endpoint.MetricKey switch
            {
                "FlickHitRate" => margins.FlickHitRateDropPercentagePoints,
                "MicroHitRate" => margins.MicroHitRateDropPercentagePoints,
                "FlickOvershootRate" => margins.FlickOvershootIncreasePercentagePoints,
                "FlickUnderreachRate" => margins.FlickUnderreachIncreasePercentagePoints,
                "MicroEndpointError" => margins.MicroEndpointErrorIncreaseRadii,
                "TrackingNormalizedErrorRms" => margins.TrackingNormalizedErrorIncreaseRadii,
                _ => double.NaN
            };
            int? n = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                endpoint.PilotStandardDeviation, margin, primary.FamilywiseAlpha,
                1.0 - (1.0 - primary.TargetPower) / 6.0, 6);
            if (n == null) return null;
            largest = Math.Max(largest, n.Value);
        }
        return RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(largest);
    }

    /// <summary>Evaluates an adjusted CI against a pre-registered one-sided NI boundary.</summary>
    public static RawAccelSyncNonInferiorityDecision Evaluate(
        double lower95, double upper95, bool higherIsBetter, double margin)
    {
        if (!double.IsFinite(lower95) || !double.IsFinite(upper95)
            || lower95 > upper95 || !double.IsFinite(margin) || margin < 0)
            return RawAccelSyncNonInferiorityDecision.Invalid;

        double harmfulBoundary = higherIsBetter ? -margin : margin;
        if (higherIsBetter)
        {
            if (upper95 < harmfulBoundary) return RawAccelSyncNonInferiorityDecision.Inferior;
            if (lower95 > harmfulBoundary) return RawAccelSyncNonInferiorityDecision.NonInferior;
        }
        else
        {
            if (lower95 > harmfulBoundary) return RawAccelSyncNonInferiorityDecision.Inferior;
            if (upper95 < harmfulBoundary) return RawAccelSyncNonInferiorityDecision.NonInferior;
        }
        // Equality with, or overlap of, the boundary is not enough to establish NI.
        return RawAccelSyncNonInferiorityDecision.Inconclusive;
    }
}

public sealed record RawAccelSyncPowerEndpointInput(
    string MetricKey,
    double PilotStandardDeviation,
    double SmallestMeaningfulDifference);

public sealed record RawAccelSyncPowerEndpointPlan(
    string MetricKey,
    string DisplayName,
    string Unit,
    bool HigherIsBetter,
    double PilotStandardDeviation,
    double SmallestMeaningfulDifference,
    int RequiredSessionsPerCondition);

public sealed record RawAccelSyncPowerPlan(
    int SchemaVersion,
    string PlanId,
    string ExperimentGroupId,
    string ExperimentContextId,
    string BaselineCandidateId,
    string BaselineProfileSignature,
    IReadOnlyList<string> CandidateIds,
    IReadOnlyList<string> CandidateProfileSignatures,
    DateTimeOffset RegisteredUtc,
    double FamilywiseAlpha,
    double TargetPower,
    int SimultaneousHypotheses,
    IReadOnlyList<RawAccelSyncPowerEndpointPlan> Endpoints,
    int MaximumRequiredSessionsPerCondition,
    int PlannedSessionsPerCondition,
    string PilotDataSource,
    string MdeRationale,
    string SampleSizeMethod,
    string StoppingRule);

public static class RawAccelSyncPowerPlanning
{
    public const string SampleSizeMethod =
        "Balanced two-sample normal approximation with Bonferroni family-wise alpha across candidate × endpoint hypotheses.";
    public const string FixedNStoppingRule =
        "Fixed N: no interim efficacy looks and no early stopping. Stop only after the planned number of valid independent sessions per condition; invalid attempts do not count. If the completed data remain inconclusive, report inconclusive rather than extending the sample retrospectively.";

    public static IReadOnlyList<(string MetricKey, string DisplayName, string Unit, bool HigherIsBetter)> EndpointDefinitions =>
        new[]
        {
            ("FlickHitRate", "Flick hit rate", "pp", true),
            ("MicroHitRate", "Micro hit rate", "pp", true),
            ("FlickOvershootRate", "Flick overshoot rate", "pp", false),
            ("FlickUnderreachRate", "Flick underreach rate", "pp", false),
            ("MicroEndpointError", "Micro endpoint error", "R", false),
            ("TrackingNormalizedErrorRms", "Tracking normalized-error RMS", "R", false),
        };

    public static int? RoundToBalancedSessionsPerCondition(int requiredSessions)
    {
        if (requiredSessions < 3 || requiredSessions > int.MaxValue - (RawAccelSyncProfileOrder.SessionsPerConditionPerBlock - 1))
            return null;
        int block = RawAccelSyncProfileOrder.SessionsPerConditionPerBlock;
        return ((requiredSessions + block - 1) / block) * block;
    }

    public static bool Validate(RawAccelSyncPowerPlan? plan, string expectedGroupId, out string reason)
    {
        reason = "";
        var definitions = EndpointDefinitions;
        if (plan == null
            || plan.SchemaVersion != 1
            || string.IsNullOrWhiteSpace(expectedGroupId)
            || !string.Equals(plan.ExperimentGroupId, expectedGroupId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(plan.PlanId)
            || string.IsNullOrWhiteSpace(plan.ExperimentContextId)
            || string.IsNullOrWhiteSpace(plan.BaselineCandidateId)
            || string.IsNullOrWhiteSpace(plan.BaselineProfileSignature)
            || plan.CandidateIds == null || plan.CandidateIds.Count == 0
            || plan.CandidateIds.Any(string.IsNullOrWhiteSpace)
            || plan.CandidateIds.Distinct(StringComparer.Ordinal).Count() != plan.CandidateIds.Count
            || plan.CandidateProfileSignatures == null
            || plan.CandidateProfileSignatures.Count != plan.CandidateIds.Count
            || plan.CandidateProfileSignatures.Any(string.IsNullOrWhiteSpace)
            || plan.CandidateProfileSignatures.Distinct(StringComparer.Ordinal).Count() != plan.CandidateProfileSignatures.Count
            || plan.CandidateProfileSignatures.Contains(plan.BaselineProfileSignature, StringComparer.Ordinal)
            || plan.CandidateIds.Contains(plan.BaselineCandidateId, StringComparer.Ordinal)
            || plan.RegisteredUtc == default
            || !double.IsFinite(plan.FamilywiseAlpha) || plan.FamilywiseAlpha <= 0 || plan.FamilywiseAlpha >= 0.5
            || !double.IsFinite(plan.TargetPower) || plan.TargetPower <= 0.5 || plan.TargetPower >= 1
            || plan.CandidateIds.Count > int.MaxValue / definitions.Count
            || plan.SimultaneousHypotheses != plan.CandidateIds.Count * definitions.Count
            || plan.Endpoints == null || plan.Endpoints.Count != definitions.Count
            || plan.Endpoints.Any(x => x == null)
            || plan.Endpoints.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != definitions.Count
            || string.IsNullOrWhiteSpace(plan.PilotDataSource)
            || string.IsNullOrWhiteSpace(plan.MdeRationale)
            || !string.Equals(plan.SampleSizeMethod, SampleSizeMethod, StringComparison.Ordinal)
            || !string.Equals(plan.StoppingRule, FixedNStoppingRule, StringComparison.Ordinal))
        {
            reason = "The power plan failed schema, group identity, multiplicity, fixed-N, or required-input validation.";
            return false;
        }

        int maximumRequired = 0;
        foreach (var definition in definitions)
        {
            var endpoint = plan.Endpoints.FirstOrDefault(x =>
                string.Equals(x.MetricKey, definition.MetricKey, StringComparison.Ordinal));
            if (endpoint == null
                || !string.Equals(endpoint.DisplayName, definition.DisplayName, StringComparison.Ordinal)
                || !string.Equals(endpoint.Unit, definition.Unit, StringComparison.Ordinal)
                || endpoint.HigherIsBetter != definition.HigherIsBetter
                || !double.IsFinite(endpoint.PilotStandardDeviation) || endpoint.PilotStandardDeviation <= 0
                || !double.IsFinite(endpoint.SmallestMeaningfulDifference) || endpoint.SmallestMeaningfulDifference <= 0)
            {
                reason = $"Power endpoint '{definition.MetricKey}' is missing, uses the wrong unit/direction, or has an invalid pilot SD / MDE.";
                return false;
            }

            int? expected = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                endpoint.PilotStandardDeviation,
                endpoint.SmallestMeaningfulDifference,
                plan.FamilywiseAlpha,
                plan.TargetPower,
                plan.SimultaneousHypotheses);
            if (expected == null || endpoint.RequiredSessionsPerCondition != expected.Value)
            {
                reason = $"Power endpoint '{definition.MetricKey}' has an invalid or inconsistent sample-size result.";
                return false;
            }
            maximumRequired = Math.Max(maximumRequired, expected.Value);
        }

        int? planned = RoundToBalancedSessionsPerCondition(maximumRequired);
        if (planned == null
            || plan.MaximumRequiredSessionsPerCondition != maximumRequired
            || plan.PlannedSessionsPerCondition != planned.Value)
        {
            reason = "The fixed-N sample target does not match the maximum endpoint requirement rounded to complete balanced blocks.";
            return false;
        }
        return true;
    }
}

public static class RawAccelSyncProfileOrder
{
    public const string StageScreening = "Screening";
    public const string StageHoldout = "Holdout";
    public const int SessionCount = 8; // One complete balanced A/B order block.
    public const int SessionsPerConditionPerBlock = 4;

    public static int TotalSessionCount(RawAccelSyncProfileOrderSchedule? schedule) =>
        schedule == null ? SessionCount
            : schedule.SchemaVersion >= 2
                ? checked(schedule.TargetSessionsPerCondition * 2)
                : SessionCount;

    // Four A (baseline) and four B (candidate) sessions; both conditions have equal summed period positions.
    public static string PatternForOrdinal(int ordinal) =>
        (ordinal & 1) == 0 ? "ABBA-BAAB" : "BAAB-ABBA";

    public static string Sequence(string pattern) => (pattern ?? "").Replace("-", "", StringComparison.Ordinal);

    public static string ConditionAt(string pattern, int zeroBasedIndex)
    {
        if (!IsValidPattern(pattern) || zeroBasedIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(zeroBasedIndex));
        return Sequence(pattern)[zeroBasedIndex % SessionCount].ToString();
    }

    public static bool IsValidPattern(string pattern)
    {
        if (pattern is not ("ABBA-BAAB" or "BAAB-ABBA")) return false;
        string sequence = Sequence(pattern);
        if (sequence.Length != SessionCount || sequence.Count(x => x == 'A') != 4
            || sequence.Count(x => x == 'B') != 4)
            return false;
        int aPositions = sequence.Select((value, index) => (value, index))
            .Where(x => x.value == 'A').Sum(x => x.index + 1);
        int bPositions = sequence.Select((value, index) => (value, index))
            .Where(x => x.value == 'B').Sum(x => x.index + 1);
        return aPositions == bPositions;
    }

    public static bool IsValidTiming(double warmupSeconds, double minimumRestSeconds) =>
        double.IsFinite(warmupSeconds) && warmupSeconds > 0
        && double.IsFinite(minimumRestSeconds) && minimumRestSeconds > 0;
}

public sealed record RawAccelSyncProfileOrderSchedule(
    int SchemaVersion,
    string ScheduleId,
    string ExperimentGroupId,
    string ExperimentContextId,
    string BaselineCandidateId,
    string BaselineProfileSignature,
    string CandidateId,
    string CandidateProfileSignature,
    string Stage,
    string OrderPattern,
    double WarmupSeconds,
    double MinimumRestSeconds,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<string> CompletedRunIds,
    DateTimeOffset? LastCompletedUtc = null,
    int TargetSessionsPerCondition = 4,
    string PowerPlanId = "",
    RawAccelSyncAcquisitionPolicy? AcquisitionPolicy = null,
    string CrossFactorPowerPlanId = "");

public static class RawAccelSyncSettingsHistory
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string DirectoryPath => Paths.DataSubDir("rawaccel/sync-settings-finder");

    static string ProfileOrderSchedulePath(string groupId, string candidateId, string stage)
    {
        byte[] identity = Encoding.UTF8.GetBytes(string.Join("|", groupId, candidateId, stage));
        string key = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(DirectoryPath, "profile-order-" + key + ".json");
    }

    public static IReadOnlyList<RawAccelSyncProfileOrderSchedule> LoadProfileOrderSchedules(string? experimentGroupId = null)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<RawAccelSyncProfileOrderSchedule>();
            var result = new List<RawAccelSyncProfileOrderSchedule>();
            foreach (string path in Directory.GetFiles(DirectoryPath, "profile-order-*.json")
                         .OrderBy(File.GetLastWriteTimeUtc))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var schedule = JsonSerializer.Deserialize<RawAccelSyncProfileOrderSchedule>(stream, JsonOptions);
                    if (ValidateProfileOrderSchedule(schedule, out _)
                        && (string.IsNullOrWhiteSpace(experimentGroupId)
                            || string.Equals(schedule!.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)))
                        result.Add(schedule!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[rawaccel-sync-finder] profile order load failed: {ex.Message}");
            return Array.Empty<RawAccelSyncProfileOrderSchedule>();
        }
    }

    public static RawAccelSyncProfileOrderSchedule? LoadProfileOrderSchedule(
        string experimentGroupId, string candidateId, string stage) =>
        LoadProfileOrderSchedules(experimentGroupId).FirstOrDefault(x =>
            string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal)
            && string.Equals(x.Stage, stage, StringComparison.Ordinal));

    public static RawAccelSyncProfileOrderSchedule? LoadProfileOrderScheduleById(string scheduleId) =>
        string.IsNullOrWhiteSpace(scheduleId) ? null
            : LoadProfileOrderSchedules().FirstOrDefault(x =>
                string.Equals(x.ScheduleId, scheduleId, StringComparison.Ordinal));

    public static string PowerPlanFilePath(string experimentGroupId)
    {
        byte[] identity = Encoding.UTF8.GetBytes(experimentGroupId ?? "");
        string key = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(DirectoryPath, "power-plan-" + key + ".json");
    }

    public static RawAccelSyncPowerPlan? LoadPowerPlan(string experimentGroupId)
    {
        if (string.IsNullOrWhiteSpace(experimentGroupId)) return null;
        string path = PowerPlanFilePath(experimentGroupId);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var plan = JsonSerializer.Deserialize<RawAccelSyncPowerPlan>(stream, JsonOptions);
            return RawAccelSyncPowerPlanning.Validate(plan, experimentGroupId, out _) ? plan : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static string AcquisitionPolicyFilePath(string experimentGroupId)
    {
        byte[] identity = Encoding.UTF8.GetBytes(experimentGroupId ?? "");
        string key = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(DirectoryPath, "acquisition-policy-" + key + ".json");
    }

    public static bool AcquisitionPolicyFileExists(string experimentGroupId) =>
        !string.IsNullOrWhiteSpace(experimentGroupId)
        && File.Exists(AcquisitionPolicyFilePath(experimentGroupId));

    public static RawAccelSyncAcquisitionPolicy? LoadAcquisitionPolicy(string experimentGroupId)
    {
        if (string.IsNullOrWhiteSpace(experimentGroupId)) return null;
        string path = AcquisitionPolicyFilePath(experimentGroupId);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var policy = JsonSerializer.Deserialize<RawAccelSyncAcquisitionPolicy>(stream, JsonOptions);
            if (!RawAccelSyncAcquisitionPolicyValidation.Validate(policy, experimentGroupId, out _)) return null;
            var schedules = LoadProfileOrderSchedules(experimentGroupId);
            if (schedules.Any(x => policy!.RegisteredUtc >= x.CreatedUtc)) return null;
            return policy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Registers immutable task-specific dwell criteria after exploratory sessions and before any scheduled comparison.</summary>
    public static bool TrySaveAcquisitionPolicy(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        RawAccelSyncAcquisitionPolicy policy,
        out string reason)
    {
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupRecords[0].ExperimentGroupId, StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(groupRecords[0].ExperimentGroupId))
        {
            reason = "A single non-empty experiment group is required.";
            return false;
        }

        string groupId = groupRecords[0].ExperimentGroupId;
        string path = AcquisitionPolicyFilePath(groupId);
        if (File.Exists(path))
        {
            reason = "An acquisition policy file already exists for this group. Its task dwell criteria are immutable.";
            return false;
        }
        if (LoadProfileOrderSchedules(groupId).Count > 0
            || RawAccelSyncFactorialInteraction.HasStudyForSourceGroup(groupId)
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId)
                || !string.IsNullOrWhiteSpace(x.InteractionStudyId)))
        {
            reason = "Acquisition criteria must be registered before any counterbalanced or factorial session. Existing studies cannot be assigned thresholds retrospectively; start a fresh baseline group.";
            return false;
        }
        var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout
                && x.Metrics.ValidBlocks > 0 && x.DriverProfileManuallyConfirmed)
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        if (baseline == null)
        {
            reason = "A valid, manually confirmed baseline session is required before acquisition criteria can be registered.";
            return false;
        }
        if (!RawAccelSyncAcquisitionPolicyValidation.Validate(policy, groupId, out reason)) return false;
        DateTimeOffset latestSession = groupRecords.Max(x => x.CreatedUtc);
        if (policy.RegisteredUtc < latestSession)
        {
            reason = "The acquisition policy must be registered after the exploratory sessions used to establish the baseline context.";
            return false;
        }

        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, policy, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the immutable acquisition policy: " + ex.Message;
            return false;
        }
    }

    public static string TaskPriorityPolicyFilePath(string experimentGroupId)
    {
        byte[] identity = Encoding.UTF8.GetBytes(experimentGroupId ?? "");
        string key = Convert.ToHexString(SHA256.HashData(identity));
        return Path.Combine(DirectoryPath, "task-priority-" + key + ".json");
    }

    public static bool TaskPriorityPolicyFileExists(string experimentGroupId) =>
        !string.IsNullOrWhiteSpace(experimentGroupId)
        && File.Exists(TaskPriorityPolicyFilePath(experimentGroupId));

    public static RawAccelSyncTaskPriorityPolicy? LoadTaskPriorityPolicy(string experimentGroupId)
    {
        if (string.IsNullOrWhiteSpace(experimentGroupId)) return null;
        string path = TaskPriorityPolicyFilePath(experimentGroupId);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var policy = JsonSerializer.Deserialize<RawAccelSyncTaskPriorityPolicy>(stream, JsonOptions);
            var plan = LoadPowerPlan(experimentGroupId);
            var schedules = LoadProfileOrderSchedules(experimentGroupId);
            return RawAccelSyncTaskPriority.Validate(policy, experimentGroupId, out _)
                && plan != null
                && policy!.RegisteredUtc >= plan.RegisteredUtc
                && (schedules.Count == 0 || policy.RegisteredUtc < schedules.Min(x => x.CreatedUtc))
                ? policy : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Registers immutable player task priorities after power planning and before any order schedule.</summary>
    public static bool TrySaveTaskPriorityPolicy(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        RawAccelSyncTaskPriorityPolicy policy,
        out string reason)
    {
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupRecords[0].ExperimentGroupId, StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(groupRecords[0].ExperimentGroupId))
        {
            reason = "A single non-empty experiment group is required.";
            return false;
        }

        string groupId = groupRecords[0].ExperimentGroupId;
        string path = TaskPriorityPolicyFilePath(groupId);
        if (File.Exists(path))
        {
            reason = "A task-priority policy file already exists for this group. It is immutable and cannot be replaced.";
            return false;
        }

        var plan = LoadPowerPlan(groupId);
        if (plan == null || !RawAccelSyncPowerPlanning.Validate(plan, groupId, out _))
        {
            reason = "Register a valid six-endpoint power and fixed-N stopping plan before task priorities.";
            return false;
        }
        if (LoadProfileOrderSchedules(groupId).Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId)))
        {
            reason = "Task priorities must be registered before the first counterbalanced order or holdout session. They cannot be added retrospectively.";
            return false;
        }
        if (!RawAccelSyncTaskPriority.Validate(policy, groupId, out reason))
            return false;
        if (policy.RegisteredUtc < plan.RegisteredUtc)
        {
            reason = "The task-priority policy timestamp must follow the registered power plan.";
            return false;
        }

        var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        var previews = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .GroupBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(x => x.OrderBy(r => r.CreatedUtc).First()).ToArray();
        var previewIds = previews.Select(x => x.CandidateId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var plannedIds = plan.CandidateIds.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        bool familyMatches = baseline != null
            && string.Equals(baseline.CandidateId, plan.BaselineCandidateId, StringComparison.Ordinal)
            && string.Equals(baseline.ProfileSignature, plan.BaselineProfileSignature, StringComparison.Ordinal)
            && string.Equals(baseline.ExperimentContextId, plan.ExperimentContextId, StringComparison.Ordinal)
            && previewIds.SequenceEqual(plannedIds, StringComparer.Ordinal);
        foreach (var preview in previews)
        {
            int index = Array.FindIndex(plan.CandidateIds.ToArray(), id =>
                string.Equals(id, preview.CandidateId, StringComparison.Ordinal));
            if (index < 0 || !string.Equals(plan.CandidateProfileSignatures[index], preview.ProfileSignature, StringComparison.Ordinal))
                familyMatches = false;
        }
        if (!familyMatches)
        {
            reason = "The baseline and complete candidate preview family must still match the immutable power plan before task priorities can be saved.";
            return false;
        }

        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, policy, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the immutable task-priority policy: " + ex.Message;
            return false;
        }
    }

    public static bool TrySavePowerPlan(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        double familywiseAlpha,
        double targetPower,
        string pilotDataSource,
        string mdeRationale,
        IReadOnlyList<RawAccelSyncPowerEndpointInput> endpointInputs,
        out RawAccelSyncPowerPlan? savedPlan,
        out string reason)
    {
        savedPlan = null;
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupRecords[0].ExperimentGroupId, StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(groupRecords[0].ExperimentGroupId))
        {
            reason = "A single non-empty experiment group is required.";
            return false;
        }

        string groupId = groupRecords[0].ExperimentGroupId;
        if (LoadPowerPlan(groupId) != null || File.Exists(PowerPlanFilePath(groupId)))
        {
            reason = "A power/stopping plan is already registered for this group and is immutable.";
            return false;
        }
        if (LoadProfileOrderSchedules(groupId).Count > 0
            || groupRecords.Any(x => x.IsHoldout || !string.IsNullOrWhiteSpace(x.OrderScheduleId)))
        {
            reason = "A power plan cannot be registered after a counterbalanced order or holdout session has started. Start a fresh baseline group; previous sessions remain exploratory.";
            return false;
        }
        if (!double.IsFinite(familywiseAlpha) || familywiseAlpha <= 0 || familywiseAlpha >= 0.5
            || !double.IsFinite(targetPower) || targetPower <= 0.5 || targetPower >= 1)
        {
            reason = "Family-wise alpha must be between 0 and 0.5, and target power must be between 0.5 and 1. No default is assumed.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(pilotDataSource) || string.IsNullOrWhiteSpace(mdeRationale))
        {
            reason = "Record the source of the pilot standard deviations and the practical rationale for the six MDE values.";
            return false;
        }

        var baselineRecords = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .OrderBy(x => x.CreatedUtc).ToArray();
        var baseline = baselineRecords.FirstOrDefault();
        if (baseline == null || !baseline.DriverProfileManuallyConfirmed)
        {
            reason = "A valid manually confirmed exploratory baseline is required before a power plan can be registered.";
            return false;
        }
        if (baselineRecords.Any(x => !x.DriverProfileManuallyConfirmed
                || !string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)
                || !string.Equals(x.ProfileSignature, baseline.ProfileSignature, StringComparison.Ordinal)))
        {
            reason = "The exploratory baseline records do not all refer to one manually confirmed, unchanged profile snapshot. Start a fresh baseline group.";
            return false;
        }
        foreach (var baselineRecord in baselineRecords.Skip(1))
        {
            if (!SameExperimentContext(baseline, baselineRecord, out string baselineContextReason))
            {
                reason = "A repeated exploratory baseline changed the fixed experiment context: " + baselineContextReason;
                return false;
            }
        }

        var candidateRecordGroups = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .GroupBy(x => x.CandidateId, StringComparer.Ordinal).ToArray();
        foreach (var candidateGroup in candidateRecordGroups)
        {
            var firstCandidate = candidateGroup.First();
            foreach (var preview in candidateGroup)
            {
                if (!preview.DriverProfileManuallyConfirmed
                    || !string.Equals(preview.ProfileSignature, firstCandidate.ProfileSignature, StringComparison.Ordinal))
                {
                    reason = $"Candidate {candidateGroup.Key} has preview runs with different profile signatures or missing manual confirmation. Start a fresh preview for that profile.";
                    return false;
                }
                if (!SameExperimentContext(baseline, preview, out string previewContextReason))
                {
                    reason = $"Candidate {candidateGroup.Key} has a preview with a changed fixed experiment context: {previewContextReason}";
                    return false;
                }
            }
        }
        var candidates = candidateRecordGroups
            .Select(x => x.OrderBy(r => r.CreatedUtc).First())
            .OrderBy(x => x.CandidateId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            reason = "Run one valid exploratory preview for every candidate being compared before registering the plan.";
            return false;
        }

        if (candidates.Any(x => !x.DriverProfileManuallyConfirmed))
        {
            reason = "Every candidate preview must be a complete, manually confirmed session before the power plan can be registered.";
            return false;
        }

        string changedParameter = "";
        foreach (var candidate in candidates)
        {
            if (!SameExperimentContext(baseline, candidate, out string contextReason))
            {
                reason = contextReason;
                return false;
            }
            if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    baseline.Profile, candidate.Profile, out string changed))
            {
                reason = $"Candidate {candidate.CandidateId} is not a one-parameter comparison: {changed}.";
                return false;
            }
            if (changedParameter.Length == 0) changedParameter = changed;
            else if (!string.Equals(changedParameter, changed, StringComparison.Ordinal))
            {
                reason = "All candidates in this experiment group must change the same controlled parameter.";
                return false;
            }
        }

        var definitions = RawAccelSyncPowerPlanning.EndpointDefinitions;
        if (endpointInputs == null || endpointInputs.Count != definitions.Count
            || endpointInputs.Any(x => x == null)
            || endpointInputs.Select(x => x.MetricKey).Distinct(StringComparer.Ordinal).Count() != definitions.Count
            || definitions.Any(x => !endpointInputs.Any(input => string.Equals(input.MetricKey, x.MetricKey, StringComparison.Ordinal))))
        {
            reason = "Enter exactly one pilot standard deviation and one smallest meaningful difference for each of the six predefined task guardrails.";
            return false;
        }

        int simultaneousHypotheses;
        try { simultaneousHypotheses = checked(candidates.Length * definitions.Count); }
        catch (OverflowException)
        {
            reason = "The candidate × endpoint comparison count is too large to plan.";
            return false;
        }

        var endpoints = new List<RawAccelSyncPowerEndpointPlan>(definitions.Count);
        int maximumRequired = 0;
        foreach (var definition in definitions)
        {
            var input = endpointInputs.First(x => string.Equals(x.MetricKey, definition.MetricKey, StringComparison.Ordinal));
            if (!double.IsFinite(input.PilotStandardDeviation) || input.PilotStandardDeviation <= 0
                || !double.IsFinite(input.SmallestMeaningfulDifference) || input.SmallestMeaningfulDifference <= 0)
            {
                reason = $"{definition.DisplayName}: pilot SD and MDE must both be finite, positive values in {definition.Unit}.";
                return false;
            }

            int? required = RawAccelSyncStatistics.RequiredSessionsPerCondition(
                input.PilotStandardDeviation,
                input.SmallestMeaningfulDifference,
                familywiseAlpha,
                targetPower,
                simultaneousHypotheses);
            if (required == null)
            {
                reason = $"{definition.DisplayName}: the normal-approximation planner could not produce a finite sample size. Check the entered SD, MDE, alpha, and power.";
                return false;
            }
            maximumRequired = Math.Max(maximumRequired, required.Value);
            endpoints.Add(new RawAccelSyncPowerEndpointPlan(
                definition.MetricKey,
                definition.DisplayName,
                definition.Unit,
                definition.HigherIsBetter,
                input.PilotStandardDeviation,
                input.SmallestMeaningfulDifference,
                required.Value));
        }

        int? plannedSessions = RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(maximumRequired);
        if (plannedSessions == null)
        {
            reason = "The calculated per-condition sample size cannot be represented as a balanced 8-session order schedule.";
            return false;
        }

        var plan = new RawAccelSyncPowerPlan(
            1,
            Guid.NewGuid().ToString("N"),
            groupId,
            baseline.ExperimentContextId,
            baseline.CandidateId,
            baseline.ProfileSignature,
            candidates.Select(x => x.CandidateId).ToArray(),
            candidates.Select(x => x.ProfileSignature).ToArray(),
            DateTimeOffset.UtcNow,
            familywiseAlpha,
            targetPower,
            simultaneousHypotheses,
            endpoints,
            maximumRequired,
            plannedSessions.Value,
            pilotDataSource.Trim(),
            mdeRationale.Trim(),
            RawAccelSyncPowerPlanning.SampleSizeMethod,
            RawAccelSyncPowerPlanning.FixedNStoppingRule);

        if (!RawAccelSyncPowerPlanning.Validate(plan, groupId, out reason)) return false;
        string path = PowerPlanFilePath(groupId);
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (File.Exists(path))
            {
                reason = "A power plan already exists for this group.";
                return false;
            }
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, plan, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            savedPlan = plan;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the immutable power/stopping plan: " + ex.Message;
            return false;
        }
    }

    public static bool ValidateProfileOrderSchedule(
        RawAccelSyncProfileOrderSchedule? schedule, out string reason)
    {
        reason = "";
        bool scheduleSchemaValid = schedule != null
            && (schedule.SchemaVersion == 1
                ? schedule.TargetSessionsPerCondition == RawAccelSyncProfileOrder.SessionsPerConditionPerBlock
                    && string.IsNullOrWhiteSpace(schedule.PowerPlanId)
                    && string.IsNullOrWhiteSpace(schedule.CrossFactorPowerPlanId)
                : schedule.SchemaVersion is 2 or 3 or 4
                    && schedule.TargetSessionsPerCondition >= RawAccelSyncProfileOrder.SessionsPerConditionPerBlock
                    && schedule.TargetSessionsPerCondition <= int.MaxValue / 2
                    && schedule.TargetSessionsPerCondition % RawAccelSyncProfileOrder.SessionsPerConditionPerBlock == 0
                    && !string.IsNullOrWhiteSpace(schedule.PowerPlanId)
                    && (schedule.SchemaVersion == 2
                        ? schedule.AcquisitionPolicy == null
                        : RawAccelSyncAcquisitionPolicyValidation.Validate(
                            schedule.AcquisitionPolicy, schedule.ExperimentGroupId, out _)
                            && schedule.AcquisitionPolicy!.RegisteredUtc < schedule.CreatedUtc)
                    && (schedule.SchemaVersion == 4
                        ? !string.IsNullOrWhiteSpace(schedule.CrossFactorPowerPlanId)
                        : string.IsNullOrWhiteSpace(schedule.CrossFactorPowerPlanId)));
        if (schedule == null
            || !scheduleSchemaValid
            || string.IsNullOrWhiteSpace(schedule.ScheduleId)
            || string.IsNullOrWhiteSpace(schedule.ExperimentGroupId)
            || string.IsNullOrWhiteSpace(schedule.ExperimentContextId)
            || string.IsNullOrWhiteSpace(schedule.BaselineCandidateId)
            || string.IsNullOrWhiteSpace(schedule.BaselineProfileSignature)
            || string.IsNullOrWhiteSpace(schedule.CandidateId)
            || string.IsNullOrWhiteSpace(schedule.CandidateProfileSignature)
            || string.Equals(schedule.BaselineCandidateId, schedule.CandidateId, StringComparison.Ordinal)
            || schedule.Stage is not (RawAccelSyncProfileOrder.StageScreening or RawAccelSyncProfileOrder.StageHoldout)
            || !RawAccelSyncProfileOrder.IsValidPattern(schedule.OrderPattern)
            || !RawAccelSyncProfileOrder.IsValidTiming(schedule.WarmupSeconds, schedule.MinimumRestSeconds)
            || schedule.CreatedUtc == default
            || schedule.CompletedRunIds == null
            || schedule.CompletedRunIds.Count > RawAccelSyncProfileOrder.TotalSessionCount(schedule)
            || schedule.CompletedRunIds.Any(string.IsNullOrWhiteSpace)
            || schedule.CompletedRunIds.Distinct(StringComparer.Ordinal).Count() != schedule.CompletedRunIds.Count
            || (schedule.CompletedRunIds.Count == 0) != (schedule.LastCompletedUtc == null)
            || (schedule.LastCompletedUtc is { } completed && completed < schedule.CreatedUtc))
        {
            reason = "The persisted profile-order schedule failed schema, identity, pattern, timing, or progress validation.";
            return false;
        }

        if (schedule!.SchemaVersion is 2 or 3 or 4)
        {
            var plan = LoadPowerPlan(schedule.ExperimentGroupId);
            int candidateIndex = plan == null
                ? -1
                : Array.FindIndex(plan.CandidateIds.ToArray(), id =>
                    string.Equals(id, schedule.CandidateId, StringComparison.Ordinal));
            bool planMatches = plan != null
                && string.Equals(plan.PlanId, schedule.PowerPlanId, StringComparison.Ordinal)
                && candidateIndex >= 0
                && string.Equals(plan.ExperimentContextId, schedule.ExperimentContextId, StringComparison.Ordinal)
                && string.Equals(plan.BaselineCandidateId, schedule.BaselineCandidateId, StringComparison.Ordinal)
                && string.Equals(plan.BaselineProfileSignature, schedule.BaselineProfileSignature, StringComparison.Ordinal)
                && string.Equals(plan.CandidateProfileSignatures[candidateIndex], schedule.CandidateProfileSignature, StringComparison.Ordinal)
                && schedule.TargetSessionsPerCondition >= plan.PlannedSessionsPerCondition
                && schedule.CreatedUtc >= plan.RegisteredUtc;
            int holdoutMinimum = schedule.Stage == RawAccelSyncProfileOrder.StageHoldout
                ? LoadNonInferiorityMargins(schedule.ExperimentGroupId)?.NiSessionsPerCondition ?? 0 : 0;
            if (planMatches && schedule.SchemaVersion == 4)
            {
                var crossFactorPlan = RawAccelSyncCrossFactorPowerPlanning.Load(schedule.ExperimentGroupId);
                int effectiveTarget = crossFactorPlan == null
                    ? plan.PlannedSessionsPerCondition
                    : Math.Max(plan.PlannedSessionsPerCondition, crossFactorPlan.PlannedSessionsPerCondition);
                int crossFactorCandidateIndex = crossFactorPlan == null ? -1
                    : Array.FindIndex(crossFactorPlan.CandidateIds.ToArray(), id => id == schedule.CandidateId);
                planMatches = crossFactorPlan != null
                    && RawAccelSyncCrossFactorPowerPlanning.Validate(crossFactorPlan, schedule.ExperimentGroupId, out _)
                    && string.Equals(crossFactorPlan.PlanId, schedule.CrossFactorPowerPlanId, StringComparison.Ordinal)
                    && string.Equals(crossFactorPlan.ExperimentContextId, schedule.ExperimentContextId, StringComparison.Ordinal)
                    && string.Equals(crossFactorPlan.BaselineCandidateId, schedule.BaselineCandidateId, StringComparison.Ordinal)
                    && string.Equals(crossFactorPlan.BaselineProfileSignature, schedule.BaselineProfileSignature, StringComparison.Ordinal)
                    && crossFactorCandidateIndex >= 0
                    && string.Equals(crossFactorPlan.CandidateProfileSignatures[crossFactorCandidateIndex], schedule.CandidateProfileSignature, StringComparison.Ordinal)
                    && schedule.TargetSessionsPerCondition == Math.Max(effectiveTarget, holdoutMinimum)
                    && schedule.CreatedUtc >= crossFactorPlan.RegisteredUtc;
            }
            else if (planMatches && schedule.SchemaVersion is 2 or 3)
            {
                planMatches = schedule.TargetSessionsPerCondition == Math.Max(plan.PlannedSessionsPerCondition, holdoutMinimum)
                    && RawAccelSyncCrossFactorPowerPlanning.Load(schedule.ExperimentGroupId) == null;
            }
            if (!planMatches)
            {
                reason = "The schedule does not match its immutable, pre-registered power plan.";
                return false;
            }
        }
        return true;
    }

    public static bool IsProfileOrderScheduleComplete(RawAccelSyncProfileOrderSchedule? schedule) =>
        ValidateProfileOrderSchedule(schedule, out _)
        && schedule!.CompletedRunIds.Count == RawAccelSyncProfileOrder.TotalSessionCount(schedule);

    public static bool TryCreateProfileOrderSchedule(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        string candidateId,
        string stage,
        double warmupSeconds,
        double minimumRestSeconds,
        out RawAccelSyncProfileOrderSchedule? createdSchedule,
        out string reason)
    {
        createdSchedule = null;
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupRecords[0].ExperimentGroupId, StringComparison.Ordinal))
            || string.IsNullOrWhiteSpace(groupRecords[0].ExperimentGroupId))
        {
            reason = "A single non-empty experiment group is required.";
            return false;
        }
        if (stage is not (RawAccelSyncProfileOrder.StageScreening or RawAccelSyncProfileOrder.StageHoldout))
        {
            reason = "Unknown profile-order schedule stage.";
            return false;
        }
        if (!RawAccelSyncProfileOrder.IsValidTiming(warmupSeconds, minimumRestSeconds))
        {
            reason = "Enter finite, positive Warm-up and minimum Rest durations. No defaults are supplied.";
            return false;
        }

        string groupId = groupRecords[0].ExperimentGroupId;
        var powerPlan = LoadPowerPlan(groupId);
        if (powerPlan == null || !RawAccelSyncPowerPlanning.Validate(powerPlan, groupId, out _))
        {
            reason = "Register the six-endpoint power analysis and fixed-N stopping plan before creating a counterbalanced order. The plan cannot be added after scheduled data collection.";
            return false;
        }
        bool usesOa72 = groupRecords.Any(x => x.IsBaseline && !x.IsHoldout
            && string.Equals(x.TargetDesignId, RawAccelSyncCrossFactorDesign.DesignId, StringComparison.Ordinal));
        var crossFactorPowerPlan = RawAccelSyncCrossFactorPowerPlanning.Load(groupId);
        if (usesOa72 && (crossFactorPowerPlan == null
            || crossFactorPowerPlan != null
                && !RawAccelSyncCrossFactorPowerPlanning.Validate(crossFactorPowerPlan, groupId, out _)))
        {
            reason = crossFactorPowerPlan == null
                ? "OA72 screening requires its separate 30-endpoint interaction Power/MDE plan before the first scheduled session."
                : "The OA72 interaction Power/MDE plan is invalid.";
            return false;
        }
        if (!usesOa72 && crossFactorPowerPlan != null)
        {
            reason = "An OA72 interaction Power/MDE plan cannot be applied to a legacy target design.";
            return false;
        }
        if (crossFactorPowerPlan != null
            && (crossFactorPowerPlan.CandidateIds.Count != powerPlan.CandidateIds.Count
                || !crossFactorPowerPlan.CandidateIds.SequenceEqual(powerPlan.CandidateIds)
                || !crossFactorPowerPlan.CandidateProfileSignatures.SequenceEqual(powerPlan.CandidateProfileSignatures)))
        {
            reason = "The OA72 interaction plan candidate family does not match the primary six-endpoint Power plan.";
            return false;
        }
        int effectiveTargetSessions = crossFactorPowerPlan == null
            ? powerPlan.PlannedSessionsPerCondition
            : Math.Max(powerPlan.PlannedSessionsPerCondition, crossFactorPowerPlan.PlannedSessionsPerCondition);

        var acquisitionPolicy = LoadAcquisitionPolicy(groupId);
        if (acquisitionPolicy == null)
        {
            reason = AcquisitionPolicyFileExists(groupId)
                ? "The stored acquisition policy is invalid or was registered after a schedule. Do not overwrite it; investigate the history or start a new baseline group."
                : "Register the immutable 15.5 task-specific acquisition policy before creating any screening or holdout order schedule.";
            return false;
        }
        var existingScreeningSchedules = LoadProfileOrderSchedules(groupId)
            .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
        var taskPriorityPolicy = LoadTaskPriorityPolicy(groupId);
        if ((TaskPriorityPolicyFileExists(groupId) && taskPriorityPolicy == null)
            || (taskPriorityPolicy == null && existingScreeningSchedules.Length == 0))
        {
            reason = taskPriorityPolicy == null && existingScreeningSchedules.Length == 0
                ? "Register a balanced, Flick-priority or Tracking-priority policy before creating the first screening order. Existing studies cannot add priorities retrospectively."
                : "The persisted task-priority policy is invalid or was registered after an order schedule; investigate it or start a fresh baseline group.";
            return false;
        }
        if (taskPriorityPolicy != null
            && (!RawAccelSyncTaskPriority.Validate(taskPriorityPolicy, groupId, out reason)
                || taskPriorityPolicy.RegisteredUtc < powerPlan.RegisteredUtc
                || LoadProfileOrderSchedules(groupId).Any(x => taskPriorityPolicy.RegisteredUtc >= x.CreatedUtc)))
        {
            reason = string.IsNullOrWhiteSpace(reason)
                ? "The task-priority policy must be registered after the power plan and before every profile-order schedule."
                : reason;
            return false;
        }
        if (!powerPlan.CandidateIds.Contains(candidateId, StringComparer.Ordinal))
        {
            reason = "This candidate was not included in the immutable pre-registered comparison family. Start a new baseline group to add another candidate.";
            return false;
        }

        var baseline = groupRecords.Where(x => x.IsBaseline && !x.IsHoldout && x.Metrics.ValidBlocks > 0)
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        var candidate = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal))
            .OrderBy(x => x.CreatedUtc).FirstOrDefault();
        if (baseline == null || candidate == null)
        {
            reason = "Complete a valid exploratory baseline and one valid exploratory run for this candidate before creating its schedule.";
            return false;
        }
        int candidateIndex = Array.FindIndex(powerPlan.CandidateIds.ToArray(),
            id => string.Equals(id, candidateId, StringComparison.Ordinal));
        if (candidateIndex < 0
            || !string.Equals(powerPlan.BaselineCandidateId, baseline.CandidateId, StringComparison.Ordinal)
            || !string.Equals(powerPlan.BaselineProfileSignature, baseline.ProfileSignature, StringComparison.Ordinal)
            || !string.Equals(powerPlan.CandidateProfileSignatures[candidateIndex], candidate.ProfileSignature, StringComparison.Ordinal)
            || !string.Equals(powerPlan.ExperimentContextId, baseline.ExperimentContextId, StringComparison.Ordinal))
        {
            reason = "The selected baseline/candidate profile signatures no longer match the pre-registered power plan.";
            return false;
        }
        if (!SameExperimentContext(baseline, candidate, out string contextReason))
        {
            reason = contextReason;
            return false;
        }
        if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline.Profile, candidate.Profile, out string changedParameter))
        {
            reason = "The comparison must differ by exactly one controlled parameter: " + changedParameter;
            return false;
        }
        foreach (var priorCandidate in groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout
                     && x.Metrics.ValidBlocks > 0))
        {
            if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    baseline.Profile, priorCandidate.Profile, out string priorParameter)
                || !string.Equals(priorParameter, changedParameter, StringComparison.Ordinal))
            {
                reason = "Every candidate in one baseline group must change the same single parameter. "
                    + $"Found '{changedParameter}' for the selected candidate and '{priorParameter}' for {priorCandidate.CandidateId}.";
                return false;
            }
        }
        if (LoadProfileOrderSchedule(groupId, candidateId, stage) != null)
        {
            reason = "A profile-order schedule for this candidate and stage already exists and is immutable.";
            return false;
        }

        if (stage == RawAccelSyncProfileOrder.StageScreening)
        {
            if (groupRecords.Any(x => x.IsHoldout))
            {
                reason = "A screening schedule cannot be introduced after holdout data has been collected.";
                return false;
            }
        }
        else
        {
            if (LoadNonInferiorityMargins(groupId) == null)
            {
                reason = "Register the six holdout non-inferiority margins before creating a holdout order schedule.";
                return false;
            }
            var screeningSchedules = LoadProfileOrderSchedules(groupId)
                .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
            if (screeningSchedules.Length != powerPlan.CandidateIds.Count
                || screeningSchedules.Any(x => !IsProfileOrderScheduleComplete(x)
                    || x.TargetSessionsPerCondition != effectiveTargetSessions
                    || !string.Equals(x.PowerPlanId, powerPlan.PlanId, StringComparison.Ordinal)
                    || (crossFactorPowerPlan != null
                        ? !string.Equals(x.CrossFactorPowerPlanId, crossFactorPowerPlan.PlanId, StringComparison.Ordinal)
                        : !string.IsNullOrWhiteSpace(x.CrossFactorPowerPlanId))))
            {
                reason = "All screening schedules in this group must be complete before creating the holdout schedule.";
                return false;
            }
            var scheduledCandidateIds = screeningSchedules.Select(x => x.CandidateId).ToHashSet(StringComparer.Ordinal);
            var unscheduledCandidates = groupRecords.Where(x => !x.IsBaseline && !x.IsHoldout
                    && x.Metrics.ValidBlocks > 0)
                .Select(x => x.CandidateId).Distinct(StringComparer.Ordinal)
                .Where(x => !scheduledCandidateIds.Contains(x)).ToArray();
            if (unscheduledCandidates.Length > 0)
            {
                reason = "Create a screening order for every exploratory candidate before creating any holdout: "
                    + string.Join(", ", unscheduledCandidates);
                return false;
            }
            var orderedScreening = OrderScreeningRecords(groupRecords, groupId)
                .Where(x => x.Metrics.ValidBlocks > 0).ToArray();
            if (!CompleteScreeningFamily(screeningSchedules, powerPlan, orderedScreening, effectiveTargetSessions))
            {
                reason = "One or more committed screening records are missing or invalid. Restore the saved records before creating a holdout.";
                return false;
            }
            var selectionMetrics = AggregateCandidates(orderedScreening);
            var provisional = SelectForHoldout(selectionMetrics, powerPlan, taskPriorityPolicy);
            if (!string.Equals(provisional.CandidateId, candidateId, StringComparison.Ordinal))
            {
                reason = "A holdout schedule can only be created for the current provisional screening winner.";
                return false;
            }
        }

        if (stage == RawAccelSyncProfileOrder.StageHoldout)
            effectiveTargetSessions = Math.Max(effectiveTargetSessions, LoadNonInferiorityMargins(groupId)?.NiSessionsPerCondition ?? 0);
        int scheduleOrdinal = LoadProfileOrderSchedules().Count;
        var schedule = new RawAccelSyncProfileOrderSchedule(
            crossFactorPowerPlan == null ? 3 : 4,
            Guid.NewGuid().ToString("N"),
            groupId,
            baseline.ExperimentContextId,
            baseline.CandidateId,
            baseline.ProfileSignature,
            candidate.CandidateId,
            candidate.ProfileSignature,
            stage,
            RawAccelSyncProfileOrder.PatternForOrdinal(scheduleOrdinal),
            warmupSeconds,
            minimumRestSeconds,
            DateTimeOffset.UtcNow,
            Array.Empty<string>(),
            null,
            effectiveTargetSessions,
            powerPlan.PlanId,
            acquisitionPolicy,
            crossFactorPowerPlan?.PlanId ?? "");
        if (!ValidateProfileOrderSchedule(schedule, out reason)) return false;

        string path = ProfileOrderSchedulePath(groupId, candidateId, stage);
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (File.Exists(path))
            {
                reason = "A profile-order schedule already exists for this candidate and stage.";
                return false;
            }
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, schedule, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            createdSchedule = schedule;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the profile-order schedule: " + ex.Message;
            return false;
        }
    }

    public static bool TryCompleteProfileOrderSession(
        string scheduleId,
        RawAccelSyncSettingsRunRecord run,
        DateTimeOffset completedUtc,
        out RawAccelSyncProfileOrderSchedule? updatedSchedule,
        out string reason)
    {
        updatedSchedule = null;
        reason = "";
        var schedule = LoadProfileOrderScheduleById(scheduleId);
        if (!ValidateProfileOrderSchedule(schedule, out reason) || schedule == null) return false;

        int slot = schedule.CompletedRunIds.Count;
        if (slot >= RawAccelSyncProfileOrder.TotalSessionCount(schedule))
        {
            reason = $"All {RawAccelSyncProfileOrder.TotalSessionCount(schedule)} fixed-N profile-order slots are already committed.";
            return false;
        }
        string condition = RawAccelSyncProfileOrder.ConditionAt(schedule.OrderPattern, slot);
        bool isBaselineCondition = condition == "A";
        string expectedCandidateId = isBaselineCondition ? schedule.BaselineCandidateId : schedule.CandidateId;
        string expectedSignature = isBaselineCondition ? schedule.BaselineProfileSignature : schedule.CandidateProfileSignature;
        bool acquisitionPolicyMatches = run != null && (schedule.SchemaVersion >= 3
            ? schedule.AcquisitionPolicy != null && run.SchemaVersion >= 7
                && run.AcquisitionPolicy == schedule.AcquisitionPolicy
            : schedule.AcquisitionPolicy == null && run.AcquisitionPolicy == null
                && run.SchemaVersion <= 6);
        if (schedule.Stage == RawAccelSyncProfileOrder.StageHoldout
            && LoadNonInferiorityMargins(schedule.ExperimentGroupId)?.RequireLaterDay == true
            && (run?.HumanFeedback == null || run.HumanFeedback.Any(x => x.Interrupted)))
        {
            reason = "The later-day policy requires an uninterrupted holdout. Rest before retrying this slot.";
            return false;
        }
        bool valid = acquisitionPolicyMatches
            && run != null
            && run.DriverProfileManuallyConfirmed
            && run.Metrics.ValidBlocks > 0
            && (run.SchemaVersion < 5 || RawAccelSyncTaskExperienceValidation.Validate(run.HumanFeedback, out _))
            && string.Equals(run.ExperimentGroupId, schedule.ExperimentGroupId, StringComparison.Ordinal)
            && string.Equals(run.ExperimentContextId, schedule.ExperimentContextId, StringComparison.Ordinal)
            && string.Equals(run.OrderScheduleId, schedule.ScheduleId, StringComparison.Ordinal)
            && string.Equals(run.OrderPairCandidateId, schedule.CandidateId, StringComparison.Ordinal)
            && string.Equals(run.OrderStage, schedule.Stage, StringComparison.Ordinal)
            && run.OrderSlotIndex == slot
            && string.Equals(run.OrderCondition, condition, StringComparison.Ordinal)
            && string.Equals(run.CandidateId, expectedCandidateId, StringComparison.Ordinal)
            && string.Equals(run.ProfileSignature, expectedSignature, StringComparison.Ordinal)
            && run.IsBaseline == isBaselineCondition
            && run.IsHoldout == (schedule.Stage == RawAccelSyncProfileOrder.StageHoldout)
            && Math.Abs(run.OrderWarmupSeconds - schedule.WarmupSeconds) < 1e-9
            && Math.Abs(run.OrderMinimumRestSeconds - schedule.MinimumRestSeconds) < 1e-9
            && run.CreatedUtc == completedUtc
            && completedUtc >= schedule.CreatedUtc
            && !string.IsNullOrWhiteSpace(run.RunId)
            && !schedule.CompletedRunIds.Contains(run.RunId, StringComparer.Ordinal)
            && run.OrderRestAcknowledged
            && (slot == 0 || (run.OrderRestElapsedSeconds is { } elapsed
                && double.IsFinite(elapsed) && elapsed >= schedule.MinimumRestSeconds
                && schedule.LastCompletedUtc is { } previousCompleted
                && (completedUtc - previousCompleted).TotalSeconds >= schedule.MinimumRestSeconds));
        if (!valid)
        {
            reason = "The run does not match the next scheduled profile/condition, manual confirmation, rest acknowledgement, or valid-session gate. The slot remains due.";
            return false;
        }

        var current = LoadProfileOrderScheduleById(scheduleId);
        if (current == null || current.CompletedRunIds.Count != slot)
        {
            reason = "The profile-order schedule changed concurrently. Refresh History and retry only the still-due slot.";
            return false;
        }
        var updated = current with
        {
            CompletedRunIds = current.CompletedRunIds.Concat(new[] { run.RunId }).ToArray(),
            LastCompletedUtc = completedUtc,
        };
        if (!ValidateProfileOrderSchedule(updated, out reason)) return false;

        string path = ProfileOrderSchedulePath(schedule.ExperimentGroupId, schedule.CandidateId, schedule.Stage);
        string? temporary = null;
        try
        {
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, updated, JsonOptions);
            File.Move(temporary, path, overwrite: true);
            updatedSchedule = updated;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not commit the completed profile-order slot: " + ex.Message;
            return false;
        }
    }

    public static DateTimeOffset? EarliestHoldout(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records, string groupId) =>
        OrderScreeningRecords(records, groupId).Where(x => x.Metrics.ValidBlocks > 0)
            .Max(x => (DateTimeOffset?)x.CreatedUtc)?.AddDays(1);

    internal static RawAccelSyncRecommendation SelectForHoldout(
        IReadOnlyList<RawAccelSyncTaskMetrics> metrics, RawAccelSyncPowerPlan? plan,
        RawAccelSyncTaskPriorityPolicy? priority)
    {
        var result = RawAccelSynchronousSettingsFinder.Recommend(metrics, holdoutConfirmed: false);
        if (plan == null || priority == null) return result;
        var baseline = metrics.FirstOrDefault(x => x.CandidateId == plan.BaselineCandidateId);
        return RawAccelSyncTaskPriority.Apply(result, metrics, baseline, plan, priority);
    }

    public static IReadOnlyList<RawAccelSyncSettingsRunRecord> OrderScreeningRecords(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        string experimentGroupId)
    {
        if (groupRecords == null || groupRecords.Count == 0) return Array.Empty<RawAccelSyncSettingsRunRecord>();
        var schedules = LoadProfileOrderSchedules(experimentGroupId)
            .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
        if (schedules.Length == 0)
            return groupRecords.Where(x => !x.IsHoldout).ToArray();

        var byId = schedules.ToLookup(s => s.ScheduleId, StringComparer.Ordinal);
        return groupRecords.Where(x => !x.IsHoldout && x.ExperimentGroupId == experimentGroupId
                && byId[x.OrderScheduleId].Any(s => MatchesCommittedSlot(s, x)))
            .GroupBy(x => x.RunId, StringComparer.Ordinal)
            .Select(x => x.First()).ToArray();
    }

    static bool MatchesCommittedSlot(RawAccelSyncProfileOrderSchedule schedule, RawAccelSyncSettingsRunRecord run)
    {
        int slot = run.OrderSlotIndex;
        if (slot < 0 || slot >= schedule.CompletedRunIds.Count || schedule.CompletedRunIds[slot] != run.RunId)
            return false;
        string condition = RawAccelSyncProfileOrder.ConditionAt(schedule.OrderPattern, slot);
        bool baseline = condition == "A";
        return run.ExperimentGroupId == schedule.ExperimentGroupId
            && run.ExperimentContextId == schedule.ExperimentContextId
            && run.OrderScheduleId == schedule.ScheduleId && run.OrderStage == schedule.Stage
            && run.OrderPairCandidateId == schedule.CandidateId
            && run.OrderCondition == condition && run.IsBaseline == baseline
            && run.IsHoldout == (schedule.Stage == RawAccelSyncProfileOrder.StageHoldout)
            && run.CandidateId == (baseline ? schedule.BaselineCandidateId : schedule.CandidateId)
            && run.ProfileSignature == (baseline ? schedule.BaselineProfileSignature : schedule.CandidateProfileSignature)
            && run.Metrics.CandidateId == run.CandidateId && run.Metrics.ValidBlocks > 0;
    }

    internal static bool CompleteScreeningFamily(
        IReadOnlyList<RawAccelSyncProfileOrderSchedule> schedules, RawAccelSyncPowerPlan plan,
        IReadOnlyList<RawAccelSyncSettingsRunRecord> committed, int target) =>
        schedules.Count == plan.CandidateIds.Count
        && schedules.Select(s => s.CandidateId).ToHashSet(StringComparer.Ordinal).SetEquals(plan.CandidateIds)
        && schedules.All(s => IsProfileOrderScheduleComplete(s)
            && s.PowerPlanId == plan.PlanId && s.TargetSessionsPerCondition == target
            && committed.Count(x => x.OrderScheduleId == s.ScheduleId && x.IsBaseline) == target
            && committed.Count(x => x.OrderScheduleId == s.ScheduleId && !x.IsBaseline) == target);

    static string NonInferiorityPolicyPath(string experimentGroupId)
    {
        byte[] identity = System.Text.Encoding.UTF8.GetBytes(experimentGroupId);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity));
        return Path.Combine(DirectoryPath, "holdout-noninferiority-" + key + ".json");
    }

    public static bool ValidateNonInferiorityMargins(
        RawAccelSyncNonInferiorityMargins? margins, string expectedExperimentGroupId, out string reason)
    {
        reason = "";
        if (margins == null)
        {
            reason = "No pre-registered non-inferiority margins were supplied.";
            return false;
        }
        if (margins.SchemaVersion != (margins.NiSessionsPerCondition != null ? 3 : margins.RequireLaterDay ? 2 : 1)
            || string.IsNullOrWhiteSpace(expectedExperimentGroupId)
            || !string.Equals(margins.ExperimentGroupId, expectedExperimentGroupId, StringComparison.Ordinal))
        {
            reason = "The non-inferiority policy schema or experiment-group identity is invalid.";
            return false;
        }
        if (margins.RegisteredUtc == default
            || !double.IsFinite(margins.FlickHitRateDropPercentagePoints)
            || !double.IsFinite(margins.MicroHitRateDropPercentagePoints)
            || !double.IsFinite(margins.FlickOvershootIncreasePercentagePoints)
            || !double.IsFinite(margins.FlickUnderreachIncreasePercentagePoints)
            || !double.IsFinite(margins.MicroEndpointErrorIncreaseRadii)
            || !double.IsFinite(margins.TrackingNormalizedErrorIncreaseRadii)
            || margins.FlickHitRateDropPercentagePoints < 0 || margins.FlickHitRateDropPercentagePoints > 100
            || margins.MicroHitRateDropPercentagePoints < 0 || margins.MicroHitRateDropPercentagePoints > 100
            || margins.FlickOvershootIncreasePercentagePoints < 0 || margins.FlickOvershootIncreasePercentagePoints > 100
            || margins.FlickUnderreachIncreasePercentagePoints < 0 || margins.FlickUnderreachIncreasePercentagePoints > 100
            || margins.MicroEndpointErrorIncreaseRadii < 0
            || margins.TrackingNormalizedErrorIncreaseRadii < 0)
        {
            reason = "All six margins must be finite and non-negative; rate margins must be within 0–100 percentage points.";
            return false;
        }
        if (margins.NiSessionsPerCondition is { } planned)
        {
            var primary = LoadPowerPlan(expectedExperimentGroupId);
            if (primary == null || margins.RegisteredUtc < primary.RegisteredUtc
                || RawAccelSyncNonInferiority.PlanSessions(primary, margins) != planned)
            {
                reason = "The holdout sample size does not match the locked primary pilot SDs and margins.";
                return false;
            }
        }
        return true;
    }

    public static RawAccelSyncNonInferiorityMargins? LoadNonInferiorityMargins(string experimentGroupId)
    {
        if (string.IsNullOrWhiteSpace(experimentGroupId)) return null;
        string path = NonInferiorityPolicyPath(experimentGroupId);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var margins = JsonSerializer.Deserialize<RawAccelSyncNonInferiorityMargins>(stream, JsonOptions);
            return ValidateNonInferiorityMargins(margins, experimentGroupId, out _) ? margins : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves one immutable group policy before any holdout record exists.</summary>
    public static bool TrySaveNonInferiorityMargins(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> groupRecords,
        RawAccelSyncNonInferiorityMargins margins,
        out string reason)
    {
        reason = "";
        if (groupRecords == null || groupRecords.Count == 0)
        {
            reason = "No experiment group was supplied.";
            return false;
        }
        string groupId = groupRecords[0].ExperimentGroupId;
        if (string.IsNullOrWhiteSpace(groupId)
            || groupRecords.Any(x => !string.Equals(x.ExperimentGroupId, groupId, StringComparison.Ordinal)))
        {
            reason = "The supplied records do not belong to one valid experiment group.";
            return false;
        }
        if (groupRecords.Any(x => x.IsHoldout))
        {
            reason = "Margins cannot be registered or changed after a holdout session exists. Start a new baseline group.";
            return false;
        }
        if (!ValidateNonInferiorityMargins(margins, groupId, out reason))
            return false;

        string path = NonInferiorityPolicyPath(groupId);
        if (File.Exists(path))
        {
            reason = "This experiment group's margins are already registered and immutable.";
            return false;
        }

        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, margins, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            reason = "Could not save the immutable non-inferiority policy: " + ex.Message;
            return false;
        }
    }

    public static string? Save(RawAccelSyncSettingsRunRecord record)
    {
        string? temporary = null;
        try
        {
            if (record.TrialCaptures?.Any(t => t.ReviewErrors != null) == true)
                throw new ArgumentException("A compact review record cannot replace a full session.");
            Directory.CreateDirectory(DirectoryPath);
            string path = Path.Combine(DirectoryPath,
                $"{record.CreatedUtc.UtcDateTime:yyyyMMdd_HHmmss_fff}_{record.RunId}.json");
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, record, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            Log.Error($"[rawaccel-sync-finder] history save failed: {ex.Message}");
            return null;
        }
    }

    // Some balanced plans exceed 500 sessions. Keep every valid record available
    // to the scheduler, without holding every trajectory frame in the menu.
    static readonly Dictionary<string, (long Length, DateTime Written, RawAccelSyncSettingsRunRecord Run)> ReviewCache =
        new(StringComparer.Ordinal);

    public static IReadOnlyList<RawAccelSyncSettingsRunRecord> Load(int maximumRuns = int.MaxValue) =>
        ReadHistory(maximumRuns, false);

    internal static IReadOnlyList<RawAccelSyncSettingsRunRecord> LoadForReview()
    {
        lock (ReviewCache) return ReadHistory(int.MaxValue, true);
    }

    static IReadOnlyList<RawAccelSyncSettingsRunRecord> ReadHistory(int maximumRuns, bool compact)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<RawAccelSyncSettingsRunRecord>();
            var result = new List<RawAccelSyncSettingsRunRecord>();
            var paths = Directory.GetFiles(DirectoryPath, "*.json");
            if (compact)
            {
                var present = paths.ToHashSet(StringComparer.Ordinal);
                foreach (string gone in ReviewCache.Keys.Where(x => !present.Contains(x)).ToArray())
                    ReviewCache.Remove(gone);
            }
            foreach (string path in paths
                         .Where(path =>
                         {
                             string name = Path.GetFileName(path);
                             return !name.StartsWith("profile-order-", StringComparison.Ordinal)
                                 && !name.StartsWith("holdout-noninferiority-", StringComparison.Ordinal)
                                  && !name.StartsWith("power-plan-", StringComparison.Ordinal)
                                  && !name.StartsWith("task-priority-", StringComparison.Ordinal)
                                  && !name.StartsWith("acquisition-policy-", StringComparison.Ordinal)
                                  && !name.StartsWith("cross-factor-power-plan-", StringComparison.Ordinal);
                         })
                         .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try
                {
                    if (result.Count >= Math.Max(1, maximumRuns)) break;
                    var file = new FileInfo(path);
                    if (compact && ReviewCache.TryGetValue(path, out var cached)
                        && cached.Length == file.Length && cached.Written == file.LastWriteTimeUtc)
                    {
                        result.Add(cached.Run);
                        continue;
                    }
                    using var stream = File.OpenRead(path);
                    var record = JsonSerializer.Deserialize<RawAccelSyncSettingsRunRecord>(stream);
                    if (record is not { SchemaVersion: >= 1 and <= 9, DriverProfileManuallyConfirmed: true,
                            Profile: { X: not null, Y: not null }, DpiResolution: not null, Metrics: not null }
                        || string.IsNullOrWhiteSpace(record.RunId) || string.IsNullOrWhiteSpace(record.CandidateId)
                        || record.TrialCaptures?.Any(t => t?.Analysis == null || t.Samples == null || t.Samples.Any(s => s == null)) == true)
                        continue;
                    if (compact)
                    {
                        record = record with { TrialCaptures = record.TrialCaptures?.Select(t => t.ForReview()).ToArray() };
                        ReviewCache[path] = (file.Length, file.LastWriteTimeUtc, record);
                    }
                    result.Add(record);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[rawaccel-sync-finder] history load failed: {ex.Message}");
            return Array.Empty<RawAccelSyncSettingsRunRecord>();
        }
    }

    public static IReadOnlyList<RawAccelSyncSettingsRunRecord> LoadByRunIds(IEnumerable<string> runIds)
    {
        if (runIds == null) return Array.Empty<RawAccelSyncSettingsRunRecord>();
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<RawAccelSyncSettingsRunRecord>();
            var requested = runIds.Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal).ToArray();
            var result = new Dictionary<string, RawAccelSyncSettingsRunRecord>(StringComparer.Ordinal);
            foreach (string runId in requested)
            {
                // Saved run IDs are GUIDs in N format; constrain the filename glob to avoid arbitrary paths.
                if (!Guid.TryParseExact(runId, "N", out _)) continue;
                foreach (string path in Directory.GetFiles(DirectoryPath, "*_" + runId + ".json"))
                {
                    try
                    {
                        using var stream = File.OpenRead(path);
                        var record = JsonSerializer.Deserialize<RawAccelSyncSettingsRunRecord>(stream, JsonOptions);
                        if (record is { SchemaVersion: 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9, DriverProfileManuallyConfirmed: true }
                            && string.Equals(record.RunId, runId, StringComparison.Ordinal))
                            result[runId] = record;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                }
            }
            return result.Values.OrderBy(x => x.CreatedUtc).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"[rawaccel-sync-finder] exact history lookup failed: {ex.Message}");
            return Array.Empty<RawAccelSyncSettingsRunRecord>();
        }
    }

    public static IReadOnlyList<RawAccelSyncTaskMetrics> AggregateCandidates(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records,
        bool includeHoldout = false)
    {
        var selectedRuns = (includeHoldout ? records : records.Where(x => !x.IsHoldout))
            .Where(x => x.Metrics.ValidBlocks > 0);
        return selectedRuns.GroupBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(group =>
            {
                var runs = group.Select(x => x.Metrics).ToArray();
                double? MedianOf(Func<RawAccelSyncTaskMetrics, double?> selector)
                {
                    var values = runs.Select(selector).Where(x => x.HasValue && double.IsFinite(x.Value))
                        .Select(x => x!.Value).ToArray();
                    if (values.Length == 0) return null;
                    Array.Sort(values);
                    int mid = values.Length / 2;
                    return values.Length % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
                }
                int flickTrials = runs.Sum(x => x.FlickTrials);
                int flickHits = runs.Sum(x => x.FlickHits);
                int microTrials = runs.Sum(x => x.MicroTrials);
                int microHits = runs.Sum(x => x.MicroHits);
                return new RawAccelSyncTaskMetrics(
                    group.Key,
                    flickTrials,
                    flickHits,
                    MedianOf(x => x.MedianFlickSpawnToClickMs),
                    MedianOf(x => x.FlickOvershootRate),
                    MedianOf(x => x.MedianFlickOvershootRadii),
                    MedianOf(x => x.FlickUnderreachRate),
                    MedianOf(x => x.MedianFlickUnderreachRadii),
                    microTrials,
                    microHits,
                    MedianOf(x => x.MedianMicroEndpointErrorRadii),
                    MedianOf(x => x.MicroCorrectionCount),
                    MedianOf(x => x.MicroPathEfficiency),
                    MedianOf(x => x.TrackingNormalizedErrorRms),
                    MedianOf(x => x.TrackingJitterRms),
                    MedianOf(x => x.TrackingLagMs),
                    MedianOf(x => x.TrackingReversalError),
                    MedianOf(x => x.ComfortScore),
                    runs.Sum(x => x.ValidBlocks),
                    runs.Sum(x => x.DroppedSamples),
                    MedianOf(x => x.MedianFlickStableAcquisitionMs),
                    runs.Sum(x => x.FlickStableAcquisitionCount),
                    MedianOf(x => x.FlickFirstEntryTimeMs),
                    MedianOf(x => x.FlickMovementOnsetLatencyMs),
                    MedianOf(x => x.FlickMovementToFirstEntryMs),
                    MedianOf(x => x.FlickFirstEntryToClickMs),
                    MedianOf(x => x.FlickOnTargetDwellBeforeClickMs),
                    MedianOf(x => x.FlickMeanNormalizedError),
                    MedianOf(x => x.FlickP95NormalizedError),
                    MedianOf(x => x.FlickMeanCrossTrackErrorDeg),
                    MedianOf(x => x.MicroFirstEntryTimeMs),
                    MedianOf(x => x.MicroMovementOnsetLatencyMs),
                    MedianOf(x => x.MicroMovementToFirstEntryMs),
                    MedianOf(x => x.MicroFirstEntryToClickMs),
                    MedianOf(x => x.MicroOnTargetDwellBeforeClickMs),
                    MedianOf(x => x.MicroMeanNormalizedError),
                    MedianOf(x => x.MicroP95NormalizedError),
                    MedianOf(x => x.MicroCrossTrackMissRadii),
                    MedianOf(x => x.TrackingMeanNormalizedError),
                    MedianOf(x => x.TrackingP95NormalizedError),
                    MedianOf(x => x.TrackingJitterRmsDegrees),
                    MedianOf(x => x.TrackingJitterP95Radii),
                    MedianOf(x => x.TrackingDominantJitterFrequencyHz),
                    MedianOf(x => x.TrackingReversalLagMs),
                    MedianOf(x => x.TrackingReversalLeadMs),
                    MedianOf(x => x.TrackingReacquisitionMs),
                    MedianOf(x => x.FittsMeanThroughputBitsPerSecond),
                    runs.Sum(x => x.FittsSequenceCount),
                    MedianOf(x => x.MedianMicroStableAcquisitionMs),
                    runs.Sum(x => x.MicroStableAcquisitionCount),
                    MedianOf(x => x.MicroFirstEntryToStableMs),
                    MedianOf(x => x.TrackingFirstEntryMs),
                    MedianOf(x => x.TrackingStableAcquisitionMs),
                    MedianOf(x => x.TrackingFirstEntryToStableMs),
                    MedianOf(x => x.TrackingStableReacquisitionMs),
                    runs.Sum(x => x.TrackingStableReacquisitionCount),
                    runs.Sum(x => x.TrackingTargetExitCount),
                    runs.Sum(x => x.TrackingTargetReentryCount),
                    runs.Sum(x => x.TrackingStableAcquisitionCount),
                    runs.Sum(x => x.TrackingTargetReversalCount),
                    runs.Sum(x => x.MicroAcquisitionCriteriaTrials),
                    runs.Sum(x => x.TrackingAcquisitionCriteriaSessions));
            })
            .ToArray();
    }

    public static IReadOnlyList<RawAccelSyncCandidateUncertainty> Uncertainty(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records)
    {
        records = records?.Where(x => string.IsNullOrWhiteSpace(x.InteractionStudyId)).ToArray()
            ?? Array.Empty<RawAccelSyncSettingsRunRecord>();
        if (records.Count == 0) return Array.Empty<RawAccelSyncCandidateUncertainty>();
        var latest = records.Where(x => !string.IsNullOrWhiteSpace(x.ExperimentGroupId))
            .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
        if (latest == null) return Array.Empty<RawAccelSyncCandidateUncertainty>();
        var groupRecords = records.Where(x => x.ExperimentGroupId == latest.ExperimentGroupId).ToArray();
        var powerPlan = LoadPowerPlan(latest.ExperimentGroupId);
        bool usesCurrentProtocol = groupRecords.Any(x => x.SchemaVersion >= 4
            || !string.IsNullOrWhiteSpace(x.OrderScheduleId));
        if (usesCurrentProtocol && powerPlan == null)
            return Array.Empty<RawAccelSyncCandidateUncertainty>();

        var screening = OrderScreeningRecords(groupRecords, latest.ExperimentGroupId)
            .Where(x => x.Metrics.ValidBlocks > 0).ToArray();
        if (powerPlan != null)
        {
            var crossFactorPowerPlan = RawAccelSyncCrossFactorPowerPlanning.Load(latest.ExperimentGroupId);
            int effectiveTarget = crossFactorPowerPlan == null
                ? powerPlan.PlannedSessionsPerCondition
                : Math.Max(powerPlan.PlannedSessionsPerCondition, crossFactorPowerPlan.PlannedSessionsPerCondition);
            var schedules = LoadProfileOrderSchedules(latest.ExperimentGroupId)
                .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
            if (!CompleteScreeningFamily(schedules, powerPlan, screening, effectiveTarget)
                || schedules.Any(x => !IsProfileOrderScheduleComplete(x)
                    || x.TargetSessionsPerCondition != effectiveTarget
                    || !string.Equals(x.PowerPlanId, powerPlan.PlanId, StringComparison.Ordinal)
                    || (crossFactorPowerPlan == null
                        ? !string.IsNullOrWhiteSpace(x.CrossFactorPowerPlanId)
                        : !string.Equals(x.CrossFactorPowerPlanId, crossFactorPowerPlan.PlanId, StringComparison.Ordinal))))
                return Array.Empty<RawAccelSyncCandidateUncertainty>();
        }

        var baseline = screening.Where(x => x.IsBaseline).ToArray();
        double intervalFamilywiseAlpha = powerPlan?.FamilywiseAlpha ?? 0.05;
        int intervalComparisons = powerPlan?.SimultaneousHypotheses ?? 1;
        string? sharedBaselineCandidateId = baseline.FirstOrDefault()?.CandidateId;
        return screening.GroupBy(x => x.CandidateId, StringComparer.Ordinal).Select(group =>
        {
            var runs = group.ToArray();
            // The shared baseline is a control reference, not an additional candidate × endpoint hypothesis.
            // Candidate mean intervals therefore use m = candidate count × six endpoints, as preregistered.
            var metrics = runs.Select(x => x.Metrics).ToArray();
            double[] Flick(Func<RawAccelSyncTaskMetrics, double?> selector) =>
                metrics.Select(x => selector(x) ?? double.NaN).ToArray();
            var pairedSchedules = LoadProfileOrderSchedules(latest.ExperimentGroupId)
                .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening
                    && string.Equals(x.CandidateId, group.Key, StringComparison.Ordinal))
                .ToArray();
            var pairedBaselineIds = pairedSchedules.SelectMany(x => x.CompletedRunIds).ToHashSet(StringComparer.Ordinal);
            var pairedBaseline = pairedSchedules.Length == 0 ? baseline
                : screening.Where(x => x.IsBaseline && pairedBaselineIds.Contains(x.RunId)).ToArray();
            double[] pairedBaselineFlick = pairedBaseline.Select(x => x.Metrics.FlickHitRate ?? double.NaN).ToArray();
            double[] pairedBaselineMicro = pairedBaseline.Select(x => x.Metrics.MicroHitRate ?? double.NaN).ToArray();
            double[] pairedBaselineTracking = pairedBaseline.Select(x => x.Metrics.TrackingNormalizedErrorRms ?? double.NaN).ToArray();

            bool isSharedBaselineReference = powerPlan != null
                && string.Equals(group.Key, sharedBaselineCandidateId, StringComparison.Ordinal);
            return new RawAccelSyncCandidateUncertainty(
                group.Key,
                runs.Length,
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.FlickHitRate), intervalFamilywiseAlpha, intervalComparisons),
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.MicroHitRate), intervalFamilywiseAlpha, intervalComparisons),
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.FlickOvershootRate), intervalFamilywiseAlpha, intervalComparisons),
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.FlickUnderreachRate), intervalFamilywiseAlpha, intervalComparisons),
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.MedianMicroEndpointErrorRadii), intervalFamilywiseAlpha, intervalComparisons),
                isSharedBaselineReference ? null : RawAccelSyncStatistics.MeanConfidenceInterval(Flick(x => x.TrackingNormalizedErrorRms), intervalFamilywiseAlpha, intervalComparisons),
                string.Equals(group.Key, sharedBaselineCandidateId, StringComparison.Ordinal) ? null
                    : RawAccelSyncStatistics.IndependentCohenD(pairedBaselineFlick, Flick(x => x.FlickHitRate)),
                string.Equals(group.Key, sharedBaselineCandidateId, StringComparison.Ordinal) ? null
                    : RawAccelSyncStatistics.IndependentCohenD(pairedBaselineMicro, Flick(x => x.MicroHitRate)),
                string.Equals(group.Key, sharedBaselineCandidateId, StringComparison.Ordinal) ? null
                    : RawAccelSyncStatistics.IndependentCohenD(pairedBaselineTracking, Flick(x => x.TrackingNormalizedErrorRms)));
        }).ToArray();
    }

    public static RawAccelSyncRecommendation Recommendation(
        IReadOnlyList<RawAccelSyncSettingsRunRecord> records,
        RawAccelSyncNonInferiorityMargins? suppliedMargins = null)
    {
        records = records?.Where(x => string.IsNullOrWhiteSpace(x.InteractionStudyId)).ToArray()
            ?? Array.Empty<RawAccelSyncSettingsRunRecord>();
        if (records.Count == 0)
            return new("Insufficient data", null, Array.Empty<string>(),
                new[] { "No saved Synchronous experiment sessions are available." }, Array.Empty<string>(), "None");

        var latestRecord = records.Where(x => !string.IsNullOrWhiteSpace(x.ExperimentGroupId))
            .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
        if (latestRecord == null)
            return new("Baseline required", null, Array.Empty<string>(),
                new[] { "Legacy history has no experiment-group markers. Start a new baseline group with B before comparing candidates." },
                Array.Empty<string>(), "None");

        var groupRecords = records.Where(x => string.Equals(
                x.ExperimentGroupId, latestRecord.ExperimentGroupId, StringComparison.Ordinal))
            .OrderBy(x => x.CreatedUtc).ToArray();
        var screening = groupRecords.Where(x => !x.IsHoldout).ToArray();
        var baseline = screening.Where(x => x.IsBaseline).OrderBy(x => x.CreatedUtc).FirstOrDefault();

        if (baseline == null)
            return new("Baseline required", null, Array.Empty<string>(),
                new[] { "The latest experiment group has no explicitly marked baseline. Press B and complete a baseline run first." },
                Array.Empty<string>(), "None");

        string[] previousPareto = records
            .Where(x => !string.IsNullOrWhiteSpace(x.ExperimentGroupId)
                && !string.Equals(x.ExperimentGroupId, latestRecord.ExperimentGroupId, StringComparison.Ordinal)
                && x.CreatedUtc < baseline.CreatedUtc)
            .GroupBy(x => x.ExperimentGroupId, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(x => x.CreatedUtc))
            .Select(g => RawAccelSynchronousSettingsFinder.ParetoFrontier(
                AggregateCandidates(g.ToArray())).Select(x => x.CandidateId).ToArray())
            .FirstOrDefault() ?? Array.Empty<string>();

        var screeningSchedules = LoadProfileOrderSchedules(latestRecord.ExperimentGroupId)
            .Where(x => x.Stage == RawAccelSyncProfileOrder.StageScreening).ToArray();
        var powerPlan = LoadPowerPlan(latestRecord.ExperimentGroupId);
        var taskPriorityPolicy = LoadTaskPriorityPolicy(latestRecord.ExperimentGroupId);
        if (TaskPriorityPolicyFileExists(latestRecord.ExperimentGroupId) && taskPriorityPolicy == null)
            return new("Task priority policy invalid", null, previousPareto,
                new[] { "The persisted task-priority policy is invalid or was registered after screening began. Do not replace it or apply weights retrospectively; investigate the file or start a new baseline group." },
                Array.Empty<string>(), "None");
        if (taskPriorityPolicy != null && powerPlan == null)
            return new("Task priority policy invalid", null, previousPareto,
                new[] { "A task-priority policy exists without its valid registered power plan. The policy cannot be applied." },
                Array.Empty<string>(), "None");
        var candidatePreviewRecords = screening.Where(x => !x.IsBaseline && x.Metrics.ValidBlocks > 0)
            .GroupBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(x => x.OrderBy(r => r.CreatedUtc).First()).ToArray();
        bool hasCurrentOrderData = screeningSchedules.Any(x => x.SchemaVersion >= 2)
            || groupRecords.Any(x => !string.IsNullOrWhiteSpace(x.OrderScheduleId));
        bool usesCurrentSessionSchema = groupRecords.Any(x => x.SchemaVersion >= 4);
        bool requiresPowerPlan = usesCurrentSessionSchema || hasCurrentOrderData;
        if (powerPlan == null && requiresPowerPlan
            && (candidatePreviewRecords.Length > 0 || hasCurrentOrderData))
            return new("Power analysis required", null, previousPareto,
                new[]
                {
                    "This experiment group has current-protocol candidate previews or scheduled data but no pre-registered power/stopping plan. Candidate order cannot be made confirmatory retrospectively. Register the plan before scheduling, or start a new baseline group; existing sessions remain exploratory."
                }, Array.Empty<string>(), "Low");

        if (powerPlan != null)
        {
            if (!RawAccelSyncPowerPlanning.Validate(powerPlan, latestRecord.ExperimentGroupId, out string powerPlanError))
                return new("Power plan invalid", null, previousPareto,
                    new[] { powerPlanError }, Array.Empty<string>(), "None");

            var previewIds = candidatePreviewRecords.Select(x => x.CandidateId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var plannedIds = powerPlan.CandidateIds.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            bool profilePlanMatches = string.Equals(powerPlan.ExperimentContextId, baseline.ExperimentContextId, StringComparison.Ordinal)
                && string.Equals(powerPlan.BaselineCandidateId, baseline.CandidateId, StringComparison.Ordinal)
                && string.Equals(powerPlan.BaselineProfileSignature, baseline.ProfileSignature, StringComparison.Ordinal)
                && previewIds.SequenceEqual(plannedIds, StringComparer.Ordinal);
            foreach (var candidateId in plannedIds)
            {
                int index = Array.FindIndex(powerPlan.CandidateIds.ToArray(),
                    id => string.Equals(id, candidateId, StringComparison.Ordinal));
                var preview = candidatePreviewRecords.FirstOrDefault(x => string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal));
                if (index < 0 || preview == null
                    || !string.Equals(powerPlan.CandidateProfileSignatures[index], preview.ProfileSignature, StringComparison.Ordinal))
                    profilePlanMatches = false;
            }
            if (!profilePlanMatches)
                return new("Power plan profile family mismatch", null, previousPareto,
                    new[] { "The marked baseline or candidate preview profiles no longer match the immutable pre-registered power plan. Do not pool these sessions; start a new baseline group for a different comparison family." },
                    Array.Empty<string>(), "None");

            if (taskPriorityPolicy == null && screeningSchedules.Length == 0 && candidatePreviewRecords.Length > 0)
                return new("Task priority policy required", null, previousPareto,
                    new[] { "Before creating the first screening order, open Synchronous History and register Balanced, Flick-priority or Tracking-priority weights plus a rationale. Priorities cannot be added after outcomes begin." },
                    Array.Empty<string>(), "Low");

            if (screeningSchedules.Length != powerPlan.CandidateIds.Count)
                return new("Power plan schedules required", null, previousPareto,
                    new[] { $"The plan contains {powerPlan.CandidateIds.Count} candidate comparisons, but {screeningSchedules.Length} screening order(s) exist. Create one fixed-N order per pre-registered candidate." },
                    Array.Empty<string>(), "Low");
        }

        if (screeningSchedules.Length > 0)
        {
            var incomplete = screeningSchedules.Where(x => !IsProfileOrderScheduleComplete(x)).ToArray();
            if (incomplete.Length > 0)
                return new("Profile order schedule incomplete", null, previousPareto,
                    incomplete.Select(x => $"{x.CandidateId}: {x.CompletedRunIds.Count}/{RawAccelSyncProfileOrder.TotalSessionCount(x)} sessions · {x.OrderPattern}")
                        .Prepend("Candidate comparisons are withheld until every created counterbalanced screening schedule is complete.")
                        .ToArray(), Array.Empty<string>(), "Low");

            var scheduledCandidates = screeningSchedules.Select(x => x.CandidateId).ToHashSet(StringComparer.Ordinal);
            var unscheduledCandidates = screening.Where(x => !x.IsBaseline && x.Metrics.ValidBlocks > 0)
                .Select(x => x.CandidateId).Distinct(StringComparer.Ordinal)
                .Where(x => !scheduledCandidates.Contains(x)).ToArray();
            if (unscheduledCandidates.Length > 0)
                return new("Profile order schedule required", null, previousPareto,
                    unscheduledCandidates.Select(x => $"Candidate {x} has only an exploratory run; create its persisted counterbalanced schedule in Synchronous History.")
                        .ToArray(), Array.Empty<string>(), "Low");
        }

        var validScreening = (screeningSchedules.Length > 0
                ? OrderScreeningRecords(groupRecords, latestRecord.ExperimentGroupId)
                : screening)
            .Where(x => !x.IsHoldout && x.Metrics.ValidBlocks > 0).ToArray();
        var baselineSessions = validScreening.Where(x => x.IsBaseline
            && string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)).ToArray();
        var crossFactorPowerPlan = powerPlan == null ? null
            : RawAccelSyncCrossFactorPowerPlanning.Load(baseline.ExperimentGroupId);
        int requiredScreeningSessions = powerPlan == null ? 3
            : crossFactorPowerPlan == null ? powerPlan.PlannedSessionsPerCondition
            : Math.Max(powerPlan.PlannedSessionsPerCondition, crossFactorPowerPlan.PlannedSessionsPerCondition);
        if (powerPlan != null && screeningSchedules.Length > 0
            && !CompleteScreeningFamily(screeningSchedules, powerPlan, validScreening, requiredScreeningSessions))
            return new("Fixed-N screening sessions required", null, previousPareto,
                new[] { "Every scheduled pair must contain all committed baseline and candidate records." },
                Array.Empty<string>(), "Low");
        if (baselineSessions.Length < requiredScreeningSessions)
            return new("More baseline sessions required", null, previousPareto,
                new[] { $"Only {baselineSessions.Length} valid baseline sessions are available; the pre-registered plan requires at least {requiredScreeningSessions} per condition for every candidate comparison. Frames and trials inside one session do not increase this count." },
                Array.Empty<string>(), "Low");

        foreach (var run in validScreening)
        {
            if (!SameExperimentContext(baseline, run, out string contextReason))
                return new("Confounded experiment context", null,
                    validScreening.Select(x => x.CandidateId).Distinct(StringComparer.Ordinal).ToArray(),
                    new[] { contextReason, $"Run {run.RunId} differs from the marked baseline's fixed DPI / device / polling-time / mousepad / playstyle context. This session cannot be pooled into the same experiment group." },
                    Array.Empty<string>(), "None");
        }

        var candidateGroups = validScreening.GroupBy(x => x.CandidateId, StringComparer.Ordinal).ToArray();
        if (candidateGroups.Length < 2)
            return new("Baseline required", null, previousPareto,
                new[] { "Run at least one valid candidate after the baseline, changing exactly one Synchronous parameter." },
                Array.Empty<string>(), "None");

        var underSampled = candidateGroups.Where(g => g.Count() < requiredScreeningSessions)
            .Select(g => $"{g.Key}: {g.Count()}/{requiredScreeningSessions} sessions").ToArray();
        if (underSampled.Length > 0)
            return new("Fixed-N screening sessions required", null,
                candidateGroups.Select(x => x.Key).ToArray(),
                new[] { "The pre-registered fixed-N target has not been met: " + string.Join("; ", underSampled) + ". Invalid attempts do not count. No interim efficacy recommendation is made." },
                Array.Empty<string>(), "Low");

        string? testedParameter = null;
        foreach (var candidate in candidateGroups.Select(g => g.OrderBy(x => x.CreatedUtc).First())
                     .Where(x => !string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)))
        {
            if (!SameExperimentContext(baseline, candidate, out string contextReason))
                return new("Confounded experiment context", null,
                    candidateGroups.Select(x => x.Key).ToArray(),
                    new[] { contextReason, "Mouse sensor DPI, normalization, device identity, polling/time configuration, game sensitivity, mousepad and playstyle must remain fixed." },
                    Array.Empty<string>(), "None");

            if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    baseline.Profile, candidate.Profile, out string changed))
                return new("Confounded parameter changes", null,
                    candidateGroups.Select(x => x.Key).ToArray(),
                    new[] { $"Candidate {candidate.CandidateId} is not a one-parameter change from the marked baseline: {changed}." },
                    Array.Empty<string>(), "None");

            if (testedParameter == null) testedParameter = changed;
            else if (!string.Equals(testedParameter, changed, StringComparison.Ordinal))
                return new("Separate experiments required", null,
                    candidateGroups.Select(x => x.Key).ToArray(),
                    new[] { $"This baseline group mixes '{testedParameter}' with '{changed}'. Start a new baseline for a different parameter." },
                    Array.Empty<string>(), "None");
        }

        var screeningMetrics = AggregateCandidates(validScreening);
        var provisional = SelectForHoldout(screeningMetrics, powerPlan, taskPriorityPolicy);
        if (taskPriorityPolicy == null && powerPlan != null && screeningSchedules.Length > 0)
        {
            provisional = provisional with
            {
                Reasons = provisional.Reasons.Concat(new[]
                {
                    "This fixed-N group began before task-priority policies were available. Its original Pareto-only decision is preserved; priorities cannot be registered retrospectively."
                }).ToArray()
            };
        }
        if (provisional.CandidateId == null)
            return provisional with
            {
                Reasons = provisional.Reasons.Concat(new[] { $"Controlled parameter: {testedParameter ?? "not yet established"}." }).ToArray()
            };

        string winner = provisional.CandidateId;
        if (string.Equals(winner, baseline.CandidateId, StringComparison.Ordinal))
            return new("Retain baseline", null, new[] { winner },
                new[] { "The baseline remains on the Pareto frontier as the preferred non-regressing profile. No parameter change is recommended." },
                Array.Empty<string>(), "Uncertainty intervals available");

        var margins = suppliedMargins ?? LoadNonInferiorityMargins(latestRecord.ExperimentGroupId);
        if (!ValidateNonInferiorityMargins(margins, latestRecord.ExperimentGroupId, out string marginError))
        {
            bool holdoutAlreadyExists = groupRecords.Any(x => x.IsHoldout);
            return provisional with
            {
                Status = "Holdout margins required",
                CandidateId = null,
                Confidence = "Low",
                Reasons = provisional.Reasons.Concat(new[]
                {
                    holdoutAlreadyExists
                        ? marginError + " This group already has holdout data, so margins cannot be registered retroactively; start a fresh baseline group."
                        : marginError + " Open Synchronous History and pre-register all six margins before pressing H."
                }).ToArray()
            };
        }
        var firstHoldoutUtc = groupRecords.Where(x => x.IsHoldout)
            .Select(x => x.CreatedUtc).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        var registeredMargins = margins!;
        if (firstHoldoutUtc != DateTimeOffset.MaxValue && registeredMargins.RegisteredUtc >= firstHoldoutUtc)
            return new("Holdout policy registered too late", null, new[] { winner },
                new[] { "The non-inferiority margins were registered after the first holdout session. They cannot be applied retrospectively; start a fresh baseline group and register margins before H." },
                Array.Empty<string>(), "Low");

        RawAccelSyncProfileOrderSchedule? holdoutSchedule = null;
        RawAccelSyncSettingsRunRecord[] holdoutBase;
        RawAccelSyncSettingsRunRecord[] holdoutCandidate;
        if (screeningSchedules.Length > 0)
        {
            holdoutSchedule = LoadProfileOrderSchedule(
                latestRecord.ExperimentGroupId, winner, RawAccelSyncProfileOrder.StageHoldout);
            if (holdoutSchedule == null)
                return new("Holdout order schedule required", null, new[] { winner },
                    new[] { "Create a persisted counterbalanced HOLDOUT schedule for the provisional winner in Synchronous History. H is not used to bypass the order schedule." },
                    Array.Empty<string>(), "Low");
            if (!IsProfileOrderScheduleComplete(holdoutSchedule))
                return new("Holdout order schedule incomplete", null, new[] { winner },
                    new[] { $"Matched holdout order is {holdoutSchedule.CompletedRunIds.Count}/{RawAccelSyncProfileOrder.TotalSessionCount(holdoutSchedule)} sessions ({holdoutSchedule.OrderPattern}). Complete all slots before review." },
                    Array.Empty<string>(), "Low");

            var committedHoldouts = groupRecords.Where(x => x.IsHoldout && MatchesCommittedSlot(holdoutSchedule, x)
                && SameExperimentContext(baseline, x, out _)).DistinctBy(x => x.RunId).ToArray();
            holdoutBase = committedHoldouts.Where(x => x.IsBaseline
                && string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)).ToArray();
            holdoutCandidate = committedHoldouts.Where(x => !x.IsBaseline
                && string.Equals(x.CandidateId, winner, StringComparison.Ordinal)).ToArray();
        }
        else
        {
            holdoutBase = groupRecords.Where(x => x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)
                && SameExperimentContext(baseline, x, out _)).ToArray();
            holdoutCandidate = groupRecords.Where(x => x.IsHoldout
                && x.Metrics.ValidBlocks > 0
                && string.Equals(x.CandidateId, winner, StringComparison.Ordinal)
                && SameExperimentContext(baseline, x, out _)).ToArray();
        }

        var holdoutSeedSet = holdoutBase.Concat(holdoutCandidate)
            .Select(x => x.TrialSeed).Distinct().ToArray();
        if (registeredMargins.RequireLaterDay && holdoutSeedSet.Length > 0
            && (holdoutBase.Concat(holdoutCandidate).Any(x => x.CreatedUtc < validScreening.Max(r => r.CreatedUtc).AddDays(1)
                || x.HumanFeedback == null || x.HumanFeedback.Any(f => f.Interrupted))
                || validScreening.Any(x => x.TrialSeed == holdoutSeedSet[0])))
            return new("Later-day confirmation incomplete", null, new[] { winner },
                new[] { "A fresh layout and uninterrupted holdouts at least 24 hours after the last screening session are required." },
                Array.Empty<string>(), "Low");
        if (holdoutSeedSet.Length > 1)
            return new("Holdout layout mismatch", null, new[] { winner },
                new[] { "Baseline and winner holdout sessions do not share a single target-layout seed. Re-run matched holdouts using the same saved holdout layout." },
                Array.Empty<string>(), "Low");

        var holdoutCrossFactorPowerPlan = powerPlan == null ? null
            : RawAccelSyncCrossFactorPowerPlanning.Load(baseline.ExperimentGroupId);
        int requiredHoldoutSessions = powerPlan == null ? 3
            : holdoutCrossFactorPowerPlan == null ? powerPlan.PlannedSessionsPerCondition
            : Math.Max(powerPlan.PlannedSessionsPerCondition, holdoutCrossFactorPowerPlan.PlannedSessionsPerCondition);
        requiredHoldoutSessions = Math.Max(requiredHoldoutSessions, registeredMargins.NiSessionsPerCondition ?? 0);
        if (holdoutBase.Length < requiredHoldoutSessions || holdoutCandidate.Length < requiredHoldoutSessions)
            return provisional with
            {
                Status = "More matched holdout sessions required",
                Confidence = "Low",
                Reasons = provisional.Reasons.Concat(new[]
                {
                    $"The registered fixed-N holdout target requires {requiredHoldoutSessions} independent sessions for both baseline and winner. Current counts: baseline {holdoutBase.Length}/{requiredHoldoutSessions}, winner {holdoutCandidate.Length}/{requiredHoldoutSessions}. Invalid attempts do not count."
                }).ToArray()
            };

        var holdoutBaselineMetrics = AggregateCandidates(holdoutBase, includeHoldout: true)
            .FirstOrDefault(x => string.Equals(x.CandidateId, baseline.CandidateId, StringComparison.Ordinal));
        var holdoutWinnerMetrics = AggregateCandidates(holdoutCandidate, includeHoldout: true)
            .FirstOrDefault(x => string.Equals(x.CandidateId, winner, StringComparison.Ordinal));
        if (holdoutBaselineMetrics == null || holdoutWinnerMetrics == null)
            return new("Holdout incomplete", null, new[] { winner },
                new[] { "The matched holdout sessions could not be aggregated." },
                Array.Empty<string>(), "Low");

        var comparisons = new (string Name, double[] Baseline, double[] Candidate,
            bool HigherIsBetter, double Margin)[]
        {
            ("Flick hit rate", holdoutBase.Select(x => x.Metrics.FlickHitRate ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.FlickHitRate ?? double.NaN).ToArray(),
                true, registeredMargins.FlickHitRateDropPercentagePoints / 100.0),
            ("Micro hit rate", holdoutBase.Select(x => x.Metrics.MicroHitRate ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.MicroHitRate ?? double.NaN).ToArray(),
                true, registeredMargins.MicroHitRateDropPercentagePoints / 100.0),
            ("Flick overshoot rate", holdoutBase.Select(x => x.Metrics.FlickOvershootRate ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.FlickOvershootRate ?? double.NaN).ToArray(),
                false, registeredMargins.FlickOvershootIncreasePercentagePoints / 100.0),
            ("Flick underreach rate", holdoutBase.Select(x => x.Metrics.FlickUnderreachRate ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.FlickUnderreachRate ?? double.NaN).ToArray(),
                false, registeredMargins.FlickUnderreachIncreasePercentagePoints / 100.0),
            ("Micro endpoint error", holdoutBase.Select(x => x.Metrics.MedianMicroEndpointErrorRadii ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.MedianMicroEndpointErrorRadii ?? double.NaN).ToArray(),
                false, registeredMargins.MicroEndpointErrorIncreaseRadii),
            ("Tracking normalized error", holdoutBase.Select(x => x.Metrics.TrackingNormalizedErrorRms ?? double.NaN).ToArray(),
                holdoutCandidate.Select(x => x.Metrics.TrackingNormalizedErrorRms ?? double.NaN).ToArray(),
                false, registeredMargins.TrackingNormalizedErrorIncreaseRadii),
        };

        var missing = comparisons.Where(x => x.Baseline.Count(double.IsFinite) < requiredHoldoutSessions
                || x.Candidate.Count(double.IsFinite) < requiredHoldoutSessions)
            .Select(x => x.Name).ToArray();
        if (missing.Length > 0)
            return new("Holdout incomplete", null, new[] { winner },
                new[] { $"The fixed-N target requires {requiredHoldoutSessions} finite independent session-level values on both holdout profiles for: " + string.Join(", ", missing) },
                Array.Empty<string>(), "Low");

        var resolvedRegressions = new List<string>();
        var unresolved = new List<string>();
        var nonInferiorGuardrails = new List<string>();
        foreach (var item in comparisons)
        {
            // Bonferroni-adjusted intervals use the pre-registered family-wise alpha across all six guardrails.
            var ci = RawAccelSyncStatistics.IndependentMeanDifferenceConfidenceInterval(
                item.Baseline, item.Candidate,
                familywiseAlpha: powerPlan?.FamilywiseAlpha ?? 0.05,
                simultaneousComparisons: comparisons.Length);
            if (ci == null)
            {
                unresolved.Add(item.Name + ": simultaneous session-level CI unavailable (insufficient sessions or zero observed variance)");
                continue;
            }

            var effect = RawAccelSyncStatistics.IndependentCohenD(item.Baseline, item.Candidate);
            var decision = RawAccelSyncNonInferiority.Evaluate(
                ci.Lower95, ci.Upper95, item.HigherIsBetter, item.Margin);
            string effectText = effect == null ? "Cohen's d unavailable" : $"Cohen's d={effect.CohenD:0.###}";
            if (decision == RawAccelSyncNonInferiorityDecision.Inferior)
            {
                double boundary = item.HigherIsBetter ? -item.Margin : item.Margin;
                resolvedRegressions.Add(
                    $"{item.Name}: adjusted family-wise interval [{ci.LowerBound:0.###}, {ci.UpperBound:0.###}] lies wholly beyond the harmful NI boundary {boundary:0.###} ({effectText}).");
            }
            else if (decision == RawAccelSyncNonInferiorityDecision.NonInferior)
            {
                bool pointEstimateWorse = item.HigherIsBetter
                    ? ci.CandidateMinusBaselineMean < 0
                    : ci.CandidateMinusBaselineMean > 0;
                nonInferiorGuardrails.Add(
                    $"{item.Name}: non-inferiority established against margin {item.Margin:0.###}; "
                    + (pointEstimateWorse
                        ? $"the point estimate is on the worse side but remains within the pre-registered margin (CI [{ci.Lower95:0.###}, {ci.Upper95:0.###}]; {effectText})."
                        : $"the adjusted CI clears the NI boundary (CI [{ci.Lower95:0.###}, {ci.Upper95:0.###}]; {effectText})."));
            }
            else
            {
                double boundary = item.HigherIsBetter ? -item.Margin : item.Margin;
                unresolved.Add(
                    $"{item.Name}: adjusted family-wise interval [{ci.LowerBound:0.###}, {ci.UpperBound:0.###}] overlaps the harmful NI boundary {boundary:0.###}; non-inferiority is not established.");
            }
        }

        if (resolvedRegressions.Count > 0)
            return new("Holdout regression detected", null, new[] { winner },
                resolvedRegressions.Concat(new[] { "The candidate is not recommended. Revisit the cause or repeat a balanced, matched experiment; do not average away a task-family regression." }).ToArray(),
                Array.Empty<string>(), "Low");

        if (unresolved.Count > 0)
            return new("Holdout inconclusive", null, new[] { winner },
                new[]
                {
                    "No candidate is recommended: the matched holdout did not establish non-inferiority for every predeclared guardrail.",
                    string.Join("; ", unresolved),
                    "Review the measurement design before starting a new independent study. The completed fixed-N sample is locked."
                },
                Array.Empty<string>(), "Low");

        var uncertainty = Uncertainty(validScreening)
            .FirstOrDefault(x => x.CandidateId == winner);
        string intervalFamilyLabel = powerPlan != null
            ? "Bonferroni family-wise screening intervals"
            : "Nominal legacy 95% screening intervals";
        string uncertaintyText = uncertainty == null
            ? "Screening uncertainty summaries are unavailable."
            : $"Independent screening sessions: {uncertainty.IndependentSessions}; {intervalFamilyLabel}: Flick hit rate {Format(uncertainty.FlickHitRate95)}, Micro hit rate {Format(uncertainty.MicroHitRate95)}, Flick overshoot {Format(uncertainty.FlickOvershootRate95)}, Flick underreach {Format(uncertainty.FlickUnderreachRate95)}, Micro endpoint error {Format(uncertainty.MicroEndpointError95)}, Tracking error {Format(uncertainty.TrackingError95)}.";
        string holdoutText = unresolved.Count == 0
            ? "All six adjusted intervals established non-inferiority against the margins registered before the first holdout. Non-inferiority is not equivalence and is not proof of population-level improvement."
            : "Some guardrail comparisons remain unresolved: " + string.Join("; ", unresolved);
        // The holdout confirms the exact winner chosen with the registered priority.
        // Re-running an unweighted Pareto search here would drop a weighted winner.
        return provisional with
        {
            Status = "Holdout reviewed · non-inferiority established",
            Confidence = "Exploratory · non-inferiority on registered guardrails",
            Reasons = new[]
            {
                $"Controlled parameter: {testedParameter}.",
                registeredMargins.NiSessionsPerCondition is { } niTarget
                    ? $"Holdout NI planning target {niTarget} per profile under equal true means. The larger locked target governs collection."
                    : "Holdout size followed the screening plan without a separate NI power calculation.",
                $"Validated profile {winner} against baseline {baseline.CandidateId} in {holdoutBase.Length} + {holdoutCandidate.Length} independent holdout sessions.",
                registeredMargins.RequireLaterDay
                    ? "Later-day check passed on a new target layout at least 24 hours after screening."
                    : "A separate later-day confirmation was not required by this policy.",
                uncertaintyText,
                holdoutText,
                "Pre-registered non-inferiority margins:"
            }.Concat(nonInferiorGuardrails).Concat(new[]
            {
                powerPlan != null
                    ? "The registered fixed-N plan sets the pilot-SD/MDE assumptions, family-wise alpha and no-interim-look rule. Screening intervals and matched holdout contrasts are based on independent session-level observations; the two-sample normal approximation is a planning aid, not proof of achieved power or a repeated-measures model. ABBA/BAAB balances a linear position trend but cannot remove all carryover, adaptation, fatigue or day effects."
                    : "This legacy group has no pre-registered power/stopping plan. Its holdout intervals use nominal family-wise 95% control across six outcomes; treat the result as exploratory. ABBA/BAAB balances a linear position trend but cannot remove all carryover, adaptation, fatigue or day effects."
            }).ToArray()
        };
    }

    static string Format(RawAccelSyncConfidenceInterval? ci) =>
        ci is null ? "unavailable (<3 independent sessions or zero variance)" :
        $"[{ci.LowerBound:0.###}, {ci.UpperBound:0.###}] (family-wise {(ci.ConfidenceLevel):P1}, m={ci.SimultaneousComparisons}, n={ci.IndependentSessions})";

    public static bool SameExperimentContext(
        RawAccelSyncSettingsRunRecord baseline,
        RawAccelSyncSettingsRunRecord candidate,
        out string reason)
    {
        bool same =
            baseline.TrackingDirection == candidate.TrackingDirection
            && baseline.MouseSensorDpi == candidate.MouseSensorDpi
            && Math.Abs(baseline.GameSensitivity - candidate.GameSensitivity) <= 1e-6
            && Math.Abs(baseline.MousepadWidthCm - candidate.MousepadWidthCm) < 0.01f
            && Math.Abs(baseline.MousepadHeightCm - candidate.MousepadHeightCm) < 0.01f
            && string.Equals(baseline.Playstyle, candidate.Playstyle, StringComparison.Ordinal)
            && baseline.PollingHzConfigured == candidate.PollingHzConfigured
            && baseline.RawAccelDefaultPollingRateHz == candidate.RawAccelDefaultPollingRateHz
            && baseline.RawAccelMatchedPollingRateHz == candidate.RawAccelMatchedPollingRateHz
            && baseline.DefaultConstantTimeInterval == candidate.DefaultConstantTimeInterval
            && baseline.ExperimentContextId == candidate.ExperimentContextId
            && baseline.DefaultPollTimeLock == candidate.DefaultPollTimeLock
            && baseline.DefaultMinimumTimeMs == candidate.DefaultMinimumTimeMs
            && baseline.DefaultMaximumTimeMs == candidate.DefaultMaximumTimeMs
            && baseline.MatchedPollTimeLock == candidate.MatchedPollTimeLock
            && baseline.MatchedMinimumTimeMs == candidate.MatchedMinimumTimeMs
            && baseline.MatchedMaximumTimeMs == candidate.MatchedMaximumTimeMs
            && baseline.DpiResolution.Normalization == candidate.DpiResolution.Normalization
            && baseline.DpiResolution.RawAccelDeviceDpi == candidate.DpiResolution.RawAccelDeviceDpi
            && baseline.DpiResolution.DeviceIdentity == candidate.DpiResolution.DeviceIdentity
            && baseline.ProfileName == candidate.ProfileName;
        reason = same ? "" :
            "The candidate's mouse DPI, game sensitivity, Raw Accel device normalization/identity, polling/time settings, mousepad context, playstyle or profile identity differs from baseline.";
        return same;
    }

    static void CheckHoldoutHigherIsBetter(
        string name, double? screening, double? holdout, double allowedAbsoluteDrop, List<string> failures)
    {
        if (screening is { } s && holdout is { } h && double.IsFinite(s) && double.IsFinite(h)
            && h < s - allowedAbsoluteDrop)
            failures.Add($"{name} regressed from {s:P1} to {h:P1} in the holdout.");
    }

    static void CheckHoldoutLowerIsBetter(
        string name, double? screening, double? holdout, double allowedRelativeRegression, List<string> failures)
    {
        if (screening is { } s && holdout is { } h && double.IsFinite(s) && double.IsFinite(h)
            && h > s * (1 + allowedRelativeRegression) + 0.02)
            failures.Add($"{name} regressed from {s:0.###} to {h:0.###} in the holdout.");
    }
}

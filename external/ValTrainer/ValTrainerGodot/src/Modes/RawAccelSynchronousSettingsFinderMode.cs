using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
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
    enum Phase { AwaitConfirmation, Flick, Micro, Tracking, Complete, Blocked, Aborted }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int FlickTargetCount = 18;
    const int MicroTargetCount = 24;
    const float TrackingDuration = 20f;

    Phase phase;
    bool previousConfirm;
    bool previousHoldout;
    bool previousBaseline;
    bool holdoutRun;
    bool baselineRun;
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
    float flickInsideSince = -1f;
    bool flickStableAcquired;
    readonly List<double> flickOvershootDepth = new();
    readonly List<double> flickUnderreachDepth = new();
    readonly List<double> microEndpointError = new();
    readonly List<double> microCorrections = new();
    readonly List<double> microPathEfficiency = new();
    readonly List<double> trackingErrorSquared = new();
    readonly List<double> trackingJitterSquared = new();
    readonly List<double> trackingReversalErrors = new();

    float trackingCentreYaw;
    float trackingStartPitch;
    float trackingStartTime;
    float previousTargetVelocity;
    float trackingTargetDistance = 18f;
    float trackingTargetRadius = 0.14f;
    float trackingPreviousError;
    bool trackingHasPrevious;
    int trackingSampleIndex;

    RawAccelSyncTaskMetrics? metrics;
    string candidateId = "";
    string? savedRecordPath;
    string abortReason = "";

    public override string Key => "rawaccel_sync_settings_finder";
    public override string Name => L.N("Synchronous Settings Finder");
    public override string Description => L.N("A separate, read-only Raw Accel Synchronous calibration protocol. Keep the external profile fixed for each run and compare candidate snapshots between runs.");
    public override string Category => L.N("Raw Accel");
    public override float Duration => 120f;
    public override bool ShowScore => false;
    public override bool UsesStandardRunHistory => false;
    public override Game.Skins.KillDrill KillDrill => Game.Skins.KillDrill.Measuring;
    public override bool SkinFxAllowed => false;
    public override AimFocus? Focus => target != null && GodotObject.IsInstanceValid(target)
        ? new AimFocus(targetId, target.GlobalPosition, target.Radius)
        : null;
    public override bool Done => phase is Phase.Complete or Phase.Blocked or Phase.Aborted;

    public override IEnumerable<string> HudLines()
    {
        if (preflight != null)
        {
            yield return L.F($"MOUSE SENSOR DPI  {sensorDpi}");
            yield return L.F($"GAME SENS  {RawAccelSynchronousSettingsFinder.FixedGameSensitivity:0.0000000000}");
            if (preflight.Dpi.Bracket is { } bracket)
                yield return L.F($"SYNC SPEED RANGE  {bracket.Minimum:0.###} – {bracket.Maximum:0.###}");
            yield return L.F($"OUTPUT DPI  {preflight.OutputDpi:0.###} / 1000");
            if (profile != null)
                yield return L.F($"PROFILE  {rawProfile?.Name} · {(profile.X.Gain ? "GAIN ON" : "GAIN OFF")}");
            if (profile != null)
                yield return L.F($"SYNCHRONOUS  Speed {profile.X.SyncSpeed:0.###} · Motivity {profile.X.Motivity:0.###} · Gamma {profile.X.Gamma:0.###} · Smooth {profile.X.Smooth:0.###}");
        }
        if (phase == Phase.Flick) yield return L.F($"FLICK  {Math.Min(attempts, FlickTargetCount)} / {FlickTargetCount}");
        if (phase == Phase.Micro) yield return L.F($"MICRO  {Math.Min(attempts, MicroTargetCount)} / {MicroTargetCount}");
        if (phase == Phase.Tracking) yield return L.N("TRACKING · FOLLOW THE MOVING TARGET");
        if (phase == Phase.AwaitConfirmation)
            yield return L.F($"TRIAL TYPE  {(baselineRun ? "BASELINE" : holdoutRun ? "HOLDOUT" : "CANDIDATE SCREENING")}");
        if (phase == Phase.Aborted) yield return L.N("RUN ABORTED · PROFILE CHANGED");
        if (phase == Phase.Complete) yield return L.N("TEST COMPLETE");
        if (message.Length > 0) yield return message;
    }

    public override string? Prompt => phase switch
    {
        Phase.AwaitConfirmation => L.N("Check the active profile externally. Press B for a new baseline, H for a holdout of a screened candidate, or neither for a candidate; then press P."),
        Phase.Flick => L.N("Flick to the head and click once. Prioritize controlled stops, not speed alone."),
        Phase.Micro => L.N("Make small corrections, settle on the head, then click."),
        Phase.Tracking => L.N("Follow the moving target smoothly. Avoid chasing every small movement."),
        Phase.Blocked => L.N("Preflight failed. Return to the Settings Finder hub and resolve the listed requirements."),
        Phase.Aborted => L.N("The Raw Accel settings changed during the run. This result is discarded."),
        Phase.Complete => L.N("The candidate run is saved. Change one Raw Accel parameter externally before the next comparison."),
        _ => null,
    };

    protected override void Setup()
    {
        sensorDpi = Main.I.Settings.Dpi;
        mousepadWidthCm = Main.I.Settings.MousepadWidthCm;
        mousepadHeightCm = Main.I.Settings.MousepadHeightCm;
        playstyle = MousePlaystyle.Name(Main.I.Settings.MousePlaystyle);
        settingsState = RawAccelProfileStore.LoadState(Main.I.Settings.RawAccelSettingsPath);
        preflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            sensorDpi, Main.I.Sens, settingsState, Main.I.Settings.RawAccelSelectedProfile,
            Main.I.Settings.MouseSensorDpiConfirmed);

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
        experimentContextId = ContextId(profile, sensorDpi, preflight.Dpi, gamePollingHz,
            rawAccelDefaultPollingHz, rawAccelMatchedPollingHz, defaultConstantTimeInterval,
            defaultPollTimeLock, defaultMinimumTimeMs, defaultMaximumTimeMs,
            matchedPollTimeLock, matchedMinimumTimeMs, matchedMaximumTimeMs,
            mousepadWidthCm, mousepadHeightCm, playstyle);
        target = G.SpawnTarget(0.14f);
        target.Visible = false;
        phase = Phase.AwaitConfirmation;
        message = L.N("Read-only profile loaded. No driver settings have been changed.");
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
        if (phase == Phase.AwaitConfirmation)
        {
            if (baseline && !previousBaseline)
            {
                baselineRun = !baselineRun;
                if (baselineRun) holdoutRun = false;
                message = baselineRun ? L.N("New baseline group selected. Press P to begin.")
                    : L.N("Baseline selection cleared. Press H for holdout or P for candidate screening.");
                Event("rawaccel_sync_baseline_toggled", baselineRun ? 1 : 0);
            }
            if (holdout && !previousHoldout)
            {
                holdoutRun = !holdoutRun;
                if (holdoutRun) baselineRun = false;
                message = holdoutRun ? L.N("Independent holdout selected. It must match an existing screened candidate. Press P to begin.")
                    : L.N("Holdout selection cleared. Press P for candidate screening.");
                Event("rawaccel_sync_holdout_toggled", holdoutRun ? 1 : 0);
            }
            previousBaseline = baseline;
            previousHoldout = holdout;
            if (confirm && !previousConfirm)
            {
                if (!PrepareExperimentGroup()) return;
                manuallyConfirmed = true;
                phase = Phase.Flick;
                phaseStarted = Now;
                attempts = 0;
                SpawnTrial();
                Event("rawaccel_sync_profile_manually_confirmed", sensorDpi, (float)(preflight!.OutputDpi ?? 0));
            }
            previousConfirm = confirm;
            return;
        }
        previousConfirm = confirm;
        previousHoldout = holdout;
        previousBaseline = baseline;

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
            if (Now - trackingStartTime >= TrackingDuration)
                CompleteRun();
        }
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
            Main.I.Settings.MouseSensorDpiConfirmed);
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

    void SpawnTrial()
    {
        if (phase == Phase.Flick && attempts >= FlickTargetCount)
        {
            phase = Phase.Micro;
            attempts = 0;
            phaseStarted = Now;
            Event("rawaccel_sync_stage_start", 1);
        }
        if (phase == Phase.Micro && attempts >= MicroTargetCount)
        {
            StartTracking();
            return;
        }

        float distance;
        float amplitude;
        float yawOffset;
        float pitchOffset;
        if (phase == Phase.Flick)
        {
            distance = TrialRange(18f, 32f);
            amplitude = TrialRange(8f, 34f);
            yawOffset = TrialRange(-amplitude, amplitude);
            pitchOffset = TrialRange(-Mathf.Min(10f, amplitude * 0.45f), Mathf.Min(10f, amplitude * 0.45f));
            timeout = 2.5f;
        }
        else
        {
            distance = TrialRange(10f, 18f);
            amplitude = TrialRange(1.2f, 5.5f);
            float angle = TrialRange(0f, Mathf.Tau);
            yawOffset = Mathf.Cos(angle) * amplitude;
            pitchOffset = Mathf.Sin(angle) * amplitude;
            timeout = 2.0f;
        }

        float yaw = G.View.ViewYaw + yawOffset;
        float pitch = Mathf.Clamp(G.View.ViewPitch + pitchOffset,
            MinPitch(G.View.Eye.Y, distance, target.Radius), 16f);
        target.Position = G.View.Eye + PlayerView.Dir(yaw, pitch) * distance;
        target.SpawnTime = Now;
        target.Visible = true;
        targetId++;
        spawnTime = Now;
        angularRadius = AimPlusMath.RadiusDeg(target.Radius, distance);
        initialError = AimPlusMath.CrossMinus(G.View, target.Position);
        flickDirection = initialError.Length() > 1e-4f ? -initialError.Normalized() : Vector2.Zero;
        flickInsideSince = -1f;
        flickStableAcquired = false;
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
        if (phase == Phase.Flick && !flickStableAcquired)
        {
            if (error.Length() <= angularRadius)
            {
                if (flickInsideSince < 0) flickInsideSince = Now;
                else if (Now - flickInsideSince >= 0.08f)
                {
                    flickStableAcquired = true;
                    flickStableAcquisitionTimes.Add((flickInsideSince + 0.08f - spawnTime) * 1000.0);
                }
            }
            else flickInsideSince = -1f;
        }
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

        Vector2 endpointError = AimPlusMath.CrossMinus(G.View, target.Position);
        double normalizedEndpoint = endpointError.Length() / Math.Max(angularRadius, 1e-6f);
        double efficiency = pathLength > 1e-6 ? Math.Clamp(directDistance / pathLength, 0, 1) : 1;
        double overshootDepth = Math.Max(0, maximumPastEdge / Math.Max(angularRadius, 1e-6f));
        double underreachDepth = flickDirection != Vector2.Zero
            ? Math.Max(0, (-endpointError.Dot(flickDirection) - angularRadius) / Math.Max(angularRadius, 1e-6f))
            : 0;

        if (phase == Phase.Flick)
        {
            attempts++;
            flickTrials++;
            if (overshot)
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
            microEndpointError.Add(normalizedEndpoint);
            microCorrections.Add(corrections);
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
        trackingStartPitch = G.View.ViewPitch;
        phaseStarted = Now;
        target.SetRadius(trackingTargetRadius);
        target.Visible = true;
        target.SpawnTime = Now;
        targetId++;
        previousTargetVelocity = 0;
        trackingHasPrevious = false;
        trackingSampleIndex = 0;
        previousTrackingError = Vector2.Zero;
        previousTrackingPreviousError = Vector2.Zero;
        Event("rawaccel_sync_stage_start", 2);
        Event("rawaccel_sync_tracking_start", targetId, trackingTargetDistance);
    }

    void UpdateTracking(float dt)
    {
        float elapsed = Now - trackingStartTime;
        const float frequency = 0.55f;
        float phaseAngle = elapsed * Mathf.Tau * frequency;
        float yawOffset = 12f * Mathf.Sin(phaseAngle);
        float yawVelocity = 12f * Mathf.Tau * frequency * Mathf.Cos(phaseAngle);
        float yaw = trackingCentreYaw + yawOffset;
        float pitch = trackingStartPitch + 2.2f * Mathf.Sin(phaseAngle * 0.63f);
        target.Position = G.View.Eye + PlayerView.Dir(yaw, pitch) * trackingTargetDistance;

        Vector2 error = AimPlusMath.CrossMinus(G.View, target.Position);
        double normalized = error.Length() / Math.Max(AimPlusMath.RadiusDeg(target.Radius, trackingTargetDistance), 1e-6f);
        trackingErrorSquared.Add(normalized * normalized);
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
        previousTargetVelocity = yawVelocity;
        trackingHasPrevious = true;
        trackingSampleIndex++;
    }

    Vector2 previousTrackingError;
    Vector2 previousTrackingPreviousError;

    void CompleteRun()
    {
        phase = Phase.Complete;
        target.Visible = false;
        metrics = BuildMetrics();
        if (manuallyConfirmed && !profileChanged)
            savedRecordPath = RawAccelSyncSettingsHistory.Save(new RawAccelSyncSettingsRunRecord(
                2,
                Guid.NewGuid().ToString("N"),
                DateTimeOffset.UtcNow,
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
                trackingErrorSquared.Count,
                trackingJitterSquared.Count,
                experimentGroupId,
                baselineRun,
                experimentContextId,
                trialSeed,
                defaultPollTimeLock,
                defaultMinimumTimeMs,
                defaultMaximumTimeMs,
                matchedPollTimeLock,
                matchedMinimumTimeMs,
                matchedMaximumTimeMs));
        string runRole = baselineRun ? "Baseline" : holdoutRun ? "Holdout" : "Candidate";
        message = savedRecordPath != null
            ? L.F($"{runRole} run saved to the dedicated Synchronous Settings Finder history.")
            : L.F($"{runRole} run complete. History could not be saved in this session.");
        Event("rawaccel_sync_run_complete", metrics.FlickTrials, metrics.MicroTrials);
    }

    RawAccelSyncTaskMetrics BuildMetrics()
    {
        double? medianFlick = flickTimes.Count > 0 ? Median(flickTimes) : null;
        double? medianStableAcquisition = flickStableAcquisitionTimes.Count > 0
            ? Median(flickStableAcquisitionTimes) : null;
        double? overshootRate = flickTrials > 0 ? (double)flickOvershootCount / flickTrials : null;
        double? overshootDepth = flickOvershootDepth.Count > 0 ? Median(flickOvershootDepth) : null;
        double? underreachRate = flickTrials > 0 ? (double)flickUnderreachCount / flickTrials : null;
        double? underreachDepth = flickUnderreachDepth.Count > 0 ? Median(flickUnderreachDepth) : null;
        double? endpoint = microEndpointError.Count > 0 ? Median(microEndpointError) : null;
        double? correction = microCorrections.Count > 0 ? microCorrections.Average() : null;
        double? efficiency = microPathEfficiency.Count > 0 ? microPathEfficiency.Average() : null;
        double? trackRms = trackingErrorSquared.Count > 0 ? Math.Sqrt(trackingErrorSquared.Average()) : null;
        double? jitterRms = trackingJitterSquared.Count > 0 ? Math.Sqrt(trackingJitterSquared.Average()) : null;
        double? reversal = trackingReversalErrors.Count > 0 ? Median(trackingReversalErrors) : null;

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
            TrackingLagMs: null,
            TrackingReversalError: reversal,
            ValidBlocks: flickTrials == FlickTargetCount
                && microTrials == MicroTargetCount
                && trackingErrorSquared.Count >= 120
                && trackingJitterSquared.Count >= 118
                && droppedSamples <= 3 ? 1 : 0,
            DroppedSamples: droppedSamples,
            MedianFlickStableAcquisitionMs: medianStableAcquisition,
            FlickStableAcquisitionCount: flickStableAcquisitionTimes.Count);
    }

    static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return double.NaN;
        var sorted = values.OrderBy(x => x).ToArray();
        int m = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[m - 1] + sorted[m]) / 2 : sorted[m];
    }

    void SaveAbortedStatus() { }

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
        yield return (L.N("Trial type"), baselineRun ? L.N("Baseline")
            : holdoutRun ? L.N("Independent holdout") : L.N("Candidate screening"));
        if (preflight?.Dpi.Bracket is { } bracket)
            yield return (L.N("Sync Speed search bracket"), $"{bracket.Minimum:0.###} – {bracket.Maximum:0.###} · {bracket.Unit}");
        if (metrics != null)
        {
            yield return (L.N("Flick hit rate"), $"{metrics.FlickHitRate?.ToString("P1", Inv) ?? "—"} · {metrics.FlickTrials} trials");
            yield return (L.N("Flick spawn-to-click median"), metrics.MedianFlickSpawnToClickMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Stable flick acquisition median · 80 ms dwell"), metrics.MedianFlickStableAcquisitionMs?.ToString("0.0 ms", Inv) ?? "—");
            yield return (L.N("Session quality gate"), metrics.ValidBlocks > 0 ? L.N("PASS · 1 independent session") : L.N("FAIL · excluded from recommendation"));
            yield return (L.N("Dropped frame gaps >50 ms"), metrics.DroppedSamples.ToString(Inv));
            yield return (L.N("Flick overshoot rate"), metrics.FlickOvershootRate?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Flick underreach rate"), metrics.FlickUnderreachRate?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Median underreach depth"), metrics.MedianFlickUnderreachRadii?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Micro hit rate"), $"{metrics.MicroHitRate?.ToString("P1", Inv) ?? "—"} · {metrics.MicroTrials} trials");
            yield return (L.N("Micro normalized endpoint error"), metrics.MedianMicroEndpointErrorRadii?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Micro correction count"), metrics.MicroCorrectionCount?.ToString("0.00", Inv) ?? "—");
            yield return (L.N("Micro path efficiency"), metrics.MicroPathEfficiency?.ToString("P1", Inv) ?? "—");
            yield return (L.N("Tracking normalized error RMS"), metrics.TrackingNormalizedErrorRms?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Tracking jitter RMS"), metrics.TrackingJitterRms?.ToString("0.000 R", Inv) ?? "—");
            yield return (L.N("Tracking reversal error"), metrics.TrackingReversalError?.ToString("0.000 R", Inv) ?? "—");
            foreach (var diagnosis in RawAccelSynchronousSettingsFinder.Diagnose(metrics))
            {
                yield return (L.N("Diagnostic pattern"), diagnosis.Pattern);
                yield return (L.N("Confidence"), diagnosis.Confidence);
                yield return (L.N("Next discriminating test"), diagnosis.DiscriminatingNextTest);
            }
        }
        if (experimentGroupId.Length > 0) yield return (L.N("Experiment group"), experimentGroupId);
        if (baselineRun) yield return (L.N("Group role"), L.N("Baseline"));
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
        var history = RawAccelSyncSettingsHistory.Load();
        if (baselineRun)
        {
            experimentGroupId = Guid.NewGuid().ToString("N");
        }
        else
        {
            var baseline = history.Where(x => x.IsBaseline && !x.IsHoldout
                    && string.Equals(x.ExperimentContextId, experimentContextId, StringComparison.Ordinal))
                .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
            if (baseline == null)
            {
                phase = Phase.Blocked;
                message = L.N("No matching baseline exists. Press B and run a baseline before screening or holdout.");
                return false;
            }
            experimentGroupId = baseline.ExperimentGroupId;
            if (holdoutRun)
            {
                bool screened = history.Any(x => !x.IsHoldout
                    && x.Metrics.ValidBlocks > 0
                    && string.Equals(x.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)
                    && string.Equals(x.CandidateId, candidateId, StringComparison.Ordinal));
                if (!screened)
                {
                    phase = Phase.Blocked;
                    message = L.N("This profile has no valid screening run in the selected baseline group. Run it as a candidate before a holdout.");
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

                var priorCandidates = history.Where(x => !x.IsBaseline && !x.IsHoldout
                        && string.Equals(x.ExperimentGroupId, experimentGroupId, StringComparison.Ordinal)
                        && x.Metrics.ValidBlocks > 0)
                    .ToArray();
                foreach (var prior in priorCandidates)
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
            }
        }

        trialSeed = SeedFor(experimentGroupId + (holdoutRun ? "|holdout" : "|screening"));
        trialRandom = new Random(trialSeed);
        return true;
    }

    static int SeedFor(string value)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToInt32(digest, 0) & int.MaxValue;
    }

    float TrialRange(float minimum, float maximum) =>
        minimum + (float)trialRandom.NextDouble() * (maximum - minimum);

    static string CandidateId(string signature)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(signature));
        return Convert.ToHexString(hash)[..16];
    }
}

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
    double? MatchedMaximumTimeMs = null);

public static class RawAccelSyncSettingsHistory
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string DirectoryPath => Paths.DataSubDir("rawaccel/sync-settings-finder");

    public static string? Save(RawAccelSyncSettingsRunRecord record)
    {
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            string path = Path.Combine(DirectoryPath,
                $"{record.CreatedUtc.UtcDateTime:yyyyMMdd_HHmmss_fff}_{record.RunId}.json");
            temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, record, JsonOptions);
            File.Move(temporary, path, overwrite: false);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
            Log.Error($"[rawaccel-sync-finder] history save failed: {ex.Message}");
            return null;
        }
    }

    public static IReadOnlyList<RawAccelSyncSettingsRunRecord> Load(int maximumRuns = 500)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return Array.Empty<RawAccelSyncSettingsRunRecord>();
            var result = new List<RawAccelSyncSettingsRunRecord>();
            foreach (string path in Directory.GetFiles(DirectoryPath, "*.json")
                         .OrderByDescending(File.GetLastWriteTimeUtc).Take(Math.Clamp(maximumRuns, 1, 5000)))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var record = JsonSerializer.Deserialize<RawAccelSyncSettingsRunRecord>(stream);
                    if (record is { SchemaVersion: 1 or 2, DriverProfileManuallyConfirmed: true })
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
                    runs.Sum(x => x.FlickStableAcquisitionCount));
            })
            .ToArray();
    }

    public static RawAccelSyncRecommendation Recommendation(IReadOnlyList<RawAccelSyncSettingsRunRecord> records)
    {
        if (records == null || records.Count == 0)
            return new("Insufficient data", null, Array.Empty<string>(),
                new[] { "No saved Synchronous candidate runs are available." }, Array.Empty<string>(), "None");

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

        if (baseline.Metrics.ValidBlocks <= 0)
            return new("Baseline invalid", null, previousPareto,
                new[] { "The baseline did not pass the session quality gate. Repeat the baseline before screening candidates." },
                Array.Empty<string>(), "None");

        var candidateRecords = screening.Where(x => x.Metrics.ValidBlocks > 0)
            .GroupBy(x => x.CandidateId, StringComparer.Ordinal)
            .Select(g => g.OrderBy(r => r.CreatedUtc).First()).ToArray();
        if (candidateRecords.Length < 2)
            return new("Baseline required", null, previousPareto,
                new[] { "Run at least one valid candidate after the baseline, changing exactly one Synchronous parameter." },
                Array.Empty<string>(), "None");

        string? testedParameter = null;
        foreach (var candidate in candidateRecords.Where(x => !string.Equals(
                     x.CandidateId, baseline.CandidateId, StringComparison.Ordinal)))
        {
            if (!SameExperimentContext(baseline, candidate, out string contextReason))
                return new("Confounded experiment context", null,
                    candidateRecords.Select(x => x.CandidateId).ToArray(),
                    new[] { contextReason, "Mouse sensor DPI, normalization, device identity, polling/time configuration, game sensitivity, mousepad and playstyle must remain fixed." },
                    Array.Empty<string>(), "None");

            if (!RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                    baseline.Profile, candidate.Profile, out string changed))
                return new("Confounded parameter changes", null,
                    candidateRecords.Select(x => x.CandidateId).ToArray(),
                    new[] { $"Candidate {candidate.CandidateId} is not a one-parameter change from the marked baseline: {changed}." },
                    Array.Empty<string>(), "None");

            if (testedParameter == null) testedParameter = changed;
            else if (!string.Equals(testedParameter, changed, StringComparison.Ordinal))
                return new("Separate experiments required", null,
                    candidateRecords.Select(x => x.CandidateId).ToArray(),
                    new[] { $"This baseline group mixes '{testedParameter}' with '{changed}'. Start a new baseline for a different parameter." },
                    Array.Empty<string>(), "None");
        }

        var screeningMetrics = AggregateCandidates(screening);
        var provisional = RawAccelSynchronousSettingsFinder.Recommend(screeningMetrics, holdoutConfirmed: false);
        if (provisional.CandidateId == null)
            return provisional with
            {
                Reasons = provisional.Reasons.Concat(new[] { $"Controlled parameter: {testedParameter ?? "not yet established"}." }).ToArray()
            };

        string winner = provisional.CandidateId;
        var holdoutRecords = groupRecords.Where(x => x.IsHoldout
            && string.Equals(x.CandidateId, winner, StringComparison.Ordinal)
            && SameExperimentContext(baseline, x, out _)).ToArray();
        if (holdoutRecords.Length == 0)
            return provisional with
            {
                Reasons = provisional.Reasons.Concat(new[]
                {
                    $"Controlled parameter: {testedParameter}. Run the winning profile again with H selected for an independently seeded holdout."
                }).ToArray()
            };

        var holdoutMetrics = AggregateCandidates(holdoutRecords, includeHoldout: true)
            .FirstOrDefault(x => string.Equals(x.CandidateId, winner, StringComparison.Ordinal));
        var screeningWinner = screeningMetrics.FirstOrDefault(x => string.Equals(x.CandidateId, winner, StringComparison.Ordinal));
        if (holdoutMetrics == null || screeningWinner == null || holdoutMetrics.ValidBlocks <= 0)
            return new("Holdout incomplete", null, new[] { winner },
                new[] { "The holdout session did not pass the session quality gate or does not contain the required metrics." },
                Array.Empty<string>(), "Low");

        var requiredMetrics = new (string Name, double? Screening, double? Holdout)[]
        {
            ("Flick hit rate", screeningWinner.FlickHitRate, holdoutMetrics.FlickHitRate),
            ("Micro hit rate", screeningWinner.MicroHitRate, holdoutMetrics.MicroHitRate),
            ("Flick overshoot rate", screeningWinner.FlickOvershootRate, holdoutMetrics.FlickOvershootRate),
            ("Flick underreach rate", screeningWinner.FlickUnderreachRate, holdoutMetrics.FlickUnderreachRate),
            ("Micro endpoint error", screeningWinner.MedianMicroEndpointErrorRadii, holdoutMetrics.MedianMicroEndpointErrorRadii),
            ("Tracking normalized error", screeningWinner.TrackingNormalizedErrorRms, holdoutMetrics.TrackingNormalizedErrorRms),
        };
        var missing = requiredMetrics.Where(x => x.Screening == null || x.Holdout == null
            || !double.IsFinite(x.Screening.Value) || !double.IsFinite(x.Holdout.Value))
            .Select(x => x.Name).ToArray();
        if (missing.Length > 0)
            return new("Holdout incomplete", null, new[] { winner },
                new[] { "Required screening/holdout metrics are missing: " + string.Join(", ", missing) },
                Array.Empty<string>(), "Low");

        var holdoutFailures = new List<string>();
        CheckHoldoutHigherIsBetter("Flick hit rate", screeningWinner.FlickHitRate, holdoutMetrics.FlickHitRate, 0.10, holdoutFailures);
        CheckHoldoutHigherIsBetter("Micro hit rate", screeningWinner.MicroHitRate, holdoutMetrics.MicroHitRate, 0.10, holdoutFailures);
        CheckHoldoutLowerIsBetter("Flick overshoot rate", screeningWinner.FlickOvershootRate, holdoutMetrics.FlickOvershootRate, 0.10, holdoutFailures);
        CheckHoldoutLowerIsBetter("Flick underreach rate", screeningWinner.FlickUnderreachRate, holdoutMetrics.FlickUnderreachRate, 0.10, holdoutFailures);
        CheckHoldoutLowerIsBetter("Micro endpoint error", screeningWinner.MedianMicroEndpointErrorRadii, holdoutMetrics.MedianMicroEndpointErrorRadii, 0.15, holdoutFailures);
        CheckHoldoutLowerIsBetter("Tracking normalized error", screeningWinner.TrackingNormalizedErrorRms, holdoutMetrics.TrackingNormalizedErrorRms, 0.15, holdoutFailures);

        if (holdoutFailures.Count > 0)
            return new("Holdout failed", null, new[] { winner },
                holdoutFailures.Concat(new[] { "Do not adopt the candidate from screening data alone; investigate the regression or repeat a controlled holdout." }).ToArray(),
                Array.Empty<string>(), "Low");

        var confirmed = RawAccelSynchronousSettingsFinder.Recommend(screeningMetrics, holdoutConfirmed: true);
        return confirmed with
        {
            Reasons = confirmed.Reasons.Concat(new[]
            {
                $"Controlled parameter: {testedParameter}.",
                "The independent holdout passed the declared task-regression guardrails within this baseline group."
            }).ToArray()
        };
    }

    static bool SameExperimentContext(
        RawAccelSyncSettingsRunRecord baseline,
        RawAccelSyncSettingsRunRecord candidate,
        out string reason)
    {
        bool same =
            baseline.MouseSensorDpi == candidate.MouseSensorDpi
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

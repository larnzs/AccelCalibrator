using System.Globalization;
using Godot;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.UI;
using ValTrainer.Analysis;

namespace ValTrainer.Modes;

/// <summary>
/// Independent Raw Accel Sens Finder. It imports an official Synchronous profile and runs the complete multi-stage
/// Sens Finder protocol (flick, optional micro-adjustment, tracking, logarithmic search and final confirmation)
/// against Base Sens only. The normal Sens Finder and its settings remain untouched.
/// Applied game input is recorded separately from hardware HID input, which is not yet captured.
/// </summary>
public sealed partial class RawAccelSensFinderMode : TrainingMode
{
    enum Phase { Intro, CompareSetup, Rest, Flick, Micro, TrackReady, Track, Summary }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    Phase phase;
    float phaseT;
    bool done, prevHeld;
    bool prevImportKey, prevProfileKey, prevConfirmKey, prevStartKey, prevCompareKey;
    bool prevMicroKey, prevShortKey, prevStyleKey, prevPadLeftKey, prevPadRightKey;
    bool profileConfirmedManually;
    ulong lastRealUsec;
    float lastRealFrameDelta = 1f / 60f;
    int blockTelemetryStart, blockTrialTelemetryStart, blockEventTelemetryStart;
    float trackErrorSum, trackRadiusSum, trackMetricTime;
    string notice = "";
    float noticeUntil;

    IReadOnlyList<RawAccelSyncProfile> profiles = Array.Empty<RawAccelSyncProfile>();
    int profileIndex;
    RawAccelSyncProfile? profile;
    FileDialog? profileDialog;

    RawAccelSensFinderConfig cfg = null!;
    RawAccelSfBaseSensRange range;
    RawAccelSfStyle style;
    Random rng = null!;
    int seed, dpi;
    float currentBaseSens, centre;
    int ties, flips, lastDir, doneBlocks;
    bool aborted, atLimit, confirmed, adoptCentre = true;
    string abortWhy = "", confidence = "", confidenceWhy = "";
    float confirmT = float.NaN, recommendedBaseSens;
    (RawAccelSfStage Stage, int Cond, double T)? flickBest, microBest;
    SensitivityPerformanceProfile? performanceProfile;

    readonly List<RawAccelSfStage> stages = new();
    RawAccelSfStage? stage;
    int blockIdx;
    RawAccelSfBlock? block;
    int focusId = 1;

    Target flickT = null!, microT = null!, trackTarget = null!;
    readonly List<(RawAccelSfFlick F, bool Scored)> seq = new();
    readonly List<(RawAccelSfMicro M, bool Scored)> mseq = new();
    int flickIdx, microIdx, misses, mMisses, mExits;
    bool trialLive, onsetFound, microLive, mOnsetFound, mWasOn, mOver;
    float spawnAt, onsetAt, amp, rAng;
    float mSpawnAt, mOnsetAt, mEnterAt, mAmp, mRAng;
    Vector3 d0, prevFwd;
    Vector2 mDir;
    readonly List<(float T, float W)> motion = new();

    float winOn, winTot, tickAcc;
    float recChangePct;
    RawAccelSessionTelemetry? capture;
    string? telemetryFile;

    public RawAccelProfileSnapshot? ProfileSnapshot => capture?.Profile;
    public RawAccelSensFinderResult? SearchResult => capture?.SearchResult;
    public RawAccelComparisonResult? ComparisonResult => capture?.Comparison;
    public string? TelemetryFile => telemetryFile;
    public RawAccelRunTelemetryInfo? TelemetryInfo => capture?.ToInfo();
    public bool HasTelemetryCapture => capture != null;

    /// <summary>
    /// Finalizes the dedicated experiment trace with the same Session ID and completion status used by
    /// the universal Replay / Session Analysis archive. Save() overwrites an earlier results-screen snapshot.
    /// </summary>
    public string? FinalizeTelemetry(
        string sessionId, string runStatus, bool isPractice, bool isRealRun, bool freePlay,
        float durationSeconds, string? exitReason)
    {
        if (capture == null) return telemetryFile;
        capture.SessionId = sessionId;
        capture.ModeName = Name;
        capture.ModeCategory = Category;
        capture.SessionKind = "rawaccel_sensfinder";
        capture.RunStatus = runStatus;
        capture.ExitReason = exitReason;
        capture.IsPractice = isPractice;
        capture.IsRealRun = isRealRun;
        capture.FreePlay = freePlay;
        capture.DurationSeconds = Math.Max(0, durationSeconds);
        capture.EndedUtc = DateTimeOffset.UtcNow;
        capture.RawAccelProfileStatus = capture.ProfileSelectionStatus;
        telemetryFile = capture.Save();
        return telemetryFile;
    }

    public override string Key => "rawaccel_sensfinder";
    public override string Name => L.N("Sens Finder with Raw Accel");
    public override string Description => L.N("Full multi-stage Sens Finder protocol for an imported external Raw Accel Synchronous profile. Optimizes Raw Accel Base Sens independently.");
    public override string Category => L.N("Raw Accel");
    public override WeaponKind Weapon => WeaponKind.None;
    public override bool Timed => false;
    public override bool ShowScore => false;
    public override bool UsesStandardRunHistory => false;
    public override bool PreviewDemo => false;
    public override bool Done => done;
    public override string? Subtitle => L.N("Raw Accel · Synchronous");
    public override Game.Skins.KillDrill KillDrill => Game.Skins.KillDrill.Measuring;
    public override bool SkinFxAllowed => false;

    public override AimFocus? Focus => phase switch
    {
        Phase.Flick when trialLive => new AimFocus(focusId, flickT.GlobalPosition, flickT.Radius),
        Phase.Micro when microLive => new AimFocus(focusId, microT.GlobalPosition, microT.Radius),
        Phase.TrackReady or Phase.Track => new AimFocus(focusId, trackTarget.GlobalPosition, trackTarget.Radius),
        _ => null,
    };

    protected override void Setup()
    {
        profiles = RawAccelProfileStore.Load();
        SelectSavedProfile();
        profileConfirmedManually = false;

        bool dev = Main.I.Dev;
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        cfg = dev && args.Contains("--sfquick") ? RawAccelSensFinderConfig.Quick()
            : Main.I.Settings.RawAccelSensFinderShort ? RawAccelSensFinderConfig.Short()
            : RawAccelSensFinderConfig.Full();
        cfg.Micro = Main.I.Settings.RawAccelSensFinderMicro && !(dev && args.Contains("--sfnomicro"));

        style = (RawAccelSfStyle)MousePlaystyle.ToSensFinderStyle(Main.I.Settings.MousePlaystyle);
        int configuredRangePad = Main.I.Settings.RawAccelSensFinderPadCm > 0
            ? Main.I.Settings.RawAccelSensFinderPadCm
            : (int)MathF.Round(Main.I.Settings.MousepadWidthCm);
        int padCm = Math.Clamp(configuredRangePad, 0, RawAccelSfBaseSensRange.PadMax);
        dpi = Main.I.Settings.Dpi > 0 ? Main.I.Settings.Dpi : 800;

        rng = new Random(System.Environment.TickCount);
        seed = rng.Next();
        currentBaseSens = Main.I.Settings.RawAccelBaseSens;
        if (!(currentBaseSens >= SensInput.Min && currentBaseSens <= SensInput.Max))
            currentBaseSens = Main.I.Sens;
        if (!(currentBaseSens >= SensInput.Min && currentBaseSens <= SensInput.Max))
            currentBaseSens = 0.4f;

        SetupCompare(dev);
        SetRange(style, padCm);
        BuildCapture();

        flickT = G.SpawnTarget(RawAccelSensFinderConfig.FlickRadius);
        flickT.Position = new Vector3(0.6f, PlayerView.EyeHeight, -RawAccelSensFinderConfig.FlickDist);
        flickT.Visible = false;
        microT = G.SpawnTarget(RawAccelSensFinderConfig.MicroRadius);
        microT.Position = new Vector3(0, PlayerView.EyeHeight + 0.4f, -RawAccelSensFinderConfig.MicroDist);
        microT.Visible = false;
        trackTarget = G.SpawnTarget(Difficulty.TrackRadius(RawAccelSensFinderConfig.TrackTier));
        trackTarget.Position = new Vector3(-0.6f, PlayerView.EyeHeight, -RawAccelSensFinderConfig.TrackDist);
        trackTarget.Visible = true;
        trackTarget.SetHot(false);

        phase = Phase.Intro;
        phaseT = 0;
        lastRealUsec = Time.GetTicksUsec();
        G.TrialSens = currentBaseSens;
        RawEvent("rawaccel_profile_state", profiles.Count, profile == null ? 0 : 1);
        RawEvent("rawaccel_sensfinder_config", cfg.Steps, cfg.Micro ? 1 : 0);
        RawEvent("rawaccel_sensfinder_seed", seed, dpi);
        RawEvent("rawaccel_sensfinder_range", (float)style, range.PadCm);
        RawEvent("rawaccel_sensfinder_base_range", range.MinBaseSens, range.MaxBaseSens);
        RawEvent("rawaccel_sensfinder_initial_base_range", range.StartMinBaseSens, range.StartMaxBaseSens);
        GD.Print($"[rawaccel-sf] ready base={currentBaseSens:0.000} dpi={dpi} style={style} pad={range.PadCm} base-range={range.MinBaseSens:0.000}-{range.MaxBaseSens:0.000} profiles={profiles.Count} selected={profile?.Name ?? "none"} micro={cfg.Micro} short={cfg.IsShort}");
    }

    void SetRange(RawAccelSfStyle selectedStyle, int padCm)
    {
        style = selectedStyle;
        range = RawAccelSfBaseSensRange.For(style, padCm, dpi);
        centre = range.StartCentre(currentBaseSens);
        GD.Print($"[rawaccel-sf] range style={style} pad={range.PadCm} dpi={dpi} base-sens={range.MinBaseSens:0.000}-{range.MaxBaseSens:0.000} start={range.StartMinBaseSens:0.000}-{range.StartMaxBaseSens:0.000} strict={range.Strict}");
    }

    void ChangeRange(RawAccelSfStyle selectedStyle, int padCm)
    {
        if (selectedStyle == range.Style && padCm == range.PadCm) return;
        Main.I.Settings.MousePlaystyle = MousePlaystyle.FromSensFinderStyle((int)selectedStyle);
        Main.I.Settings.SensFinderStyle = (int)selectedStyle;
        Main.I.Settings.RawAccelSensFinderStyle = (int)selectedStyle;
        Main.I.Settings.RawAccelSensFinderPadCm = padCm;
        Main.I.Settings.Save();
        SetRange(selectedStyle, padCm);
        G.Sound("tick", 0.3f, 1.2f);
    }

    float Rf(float a, float b) => a + (float)rng.NextDouble() * (b - a);

    void SelectSavedProfile()
    {
        if (profiles.Count == 0) { profile = null; profileIndex = 0; return; }
        string? saved = Main.I.Settings.RawAccelSelectedProfile;
        int found = saved == null ? -1 : profiles.ToList().FindIndex(p => p.Name.Equals(saved, StringComparison.OrdinalIgnoreCase));
        profileIndex = found >= 0 ? found : 0;
        profile = profiles[profileIndex];
    }

    void ImportProfile()
    {
        if (profileDialog != null && GodotObject.IsInstanceValid(profileDialog)) return;

        var dialog = new FileDialog
        {
            Title = L.T("Import Raw Accel settings.json"),
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
        };
        dialog.AddFilter("*.json", "Raw Accel settings");
        profileDialog = dialog;
        if (!Main.I.Dev) Input.MouseMode = Input.MouseModeEnum.Visible;
        Main.I.AddChild(dialog);

        dialog.FileSelected += path =>
        {
            bool ok = RawAccelProfileStore.TryImport(path, out string message);
            CloseProfileDialog(dialog);
            profiles = RawAccelProfileStore.Load();
            SelectSavedProfile();
            profileConfirmedManually = false;
            if (ok)
            {
                BuildCapture();
                Notice(L.F($"{message} Selected: {profile?.Name ?? "none"}"));
                RawEvent("rawaccel_profile_imported", profiles.Count, profileIndex);
            }
            else Notice(L.F($"Import failed: {message}"));
        };
        dialog.Canceled += () => CloseProfileDialog(dialog);
        dialog.PopupCenteredRatio(0.72f);
    }

    void CloseProfileDialog(FileDialog dialog)
    {
        if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree();
        profileDialog = null;
        if (!Main.I.Dev) Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    void ConfirmProfile()
    {
        if (profile == null) { Notice(L.N("Import a Synchronous profile first.")); return; }
        profileConfirmedManually = true;
        BuildCapture();
        Notice(L.N("Profile manually confirmed. The driver state is still not programmatically verified."));
        G.Sound("tick", 0.3f, 1.2f);
    }

    void CycleProfile()
    {
        if (profiles.Count < 2) { Notice(L.N("Import a settings file with multiple Synchronous profiles to switch profiles.")); return; }
        profileIndex = (profileIndex + 1) % profiles.Count;
        profile = profiles[profileIndex];
        profileConfirmedManually = false;
        Main.I.Settings.RawAccelSelectedProfile = profile.Name;
        Main.I.Settings.Save();
        BuildCapture();
        Notice(L.F($"Selected profile: {profile.Name}"));
        G.Sound("tick", 0.3f, 1.2f);
    }

    void BuildCapture()
    {
        capture = profile == null ? null : RawAccelSessionTelemetry.Create(profile, currentBaseSens,
            Math.Max(1, Main.I.Settings.Dpi), Main.I.Settings.PollingHz);
        if (capture != null)
        {
            capture.MousepadWidthCm = Math.Max(0, Main.I.Settings.MousepadWidthCm);
            capture.MousepadHeightCm = Math.Max(0, Main.I.Settings.MousepadHeightCm);
            capture.Playstyle = MousePlaystyle.Name(Main.I.Settings.MousePlaystyle);
            capture.ModeName = Name;
            capture.ModeCategory = Category;
            capture.SessionKind = "rawaccel_sensfinder";
            capture.ProfileManuallyConfirmed = profileConfirmedManually;
            capture.ProfileSelectionStatus = profileConfirmedManually
                ? "The user manually confirmed the selected profile in the Raw Accel application; the active kernel-driver state is not programmatically verified."
                : "Not manually confirmed. The active kernel-driver profile is not programmatically verified.";
            capture.RawAccelProfileStatus = capture.ProfileSelectionStatus;
        }
    }

    void RawEvent(string kind, float a = 0, float b = 0)
    {
        capture?.Events.Add(new RawAccelEvent { T = Now, Kind = kind, A = a, B = b });
        Event(kind, a, b); // retain the shared GameSession event/watch contract too
    }

    public override void Update(float dt)
    {
        bool held = G.TriggerHeld;
        bool pressed = G.FirePressed || (held && !prevHeld);
        prevHeld = held;

        bool importDown = Input.IsKeyPressed(Godot.Key.I);
        bool profileDown = Input.IsKeyPressed(Godot.Key.P);
        bool confirmDown = Input.IsKeyPressed(Godot.Key.C);
        bool startDown = Input.IsKeyPressed(Godot.Key.Enter) || Input.IsKeyPressed(Godot.Key.KpEnter) || Input.IsKeyPressed(Godot.Key.Space);
        bool compareDown = Input.IsKeyPressed(Godot.Key.V);
        bool microDown = Input.IsKeyPressed(Godot.Key.M);
        bool shortDown = Input.IsKeyPressed(Godot.Key.Q);
        bool styleDown = Input.IsKeyPressed(Godot.Key.T);
        bool padLeftDown = Input.IsKeyPressed(Godot.Key.Bracketleft);
        bool padRightDown = Input.IsKeyPressed(Godot.Key.Bracketright);

        bool importEdge = importDown && !prevImportKey;
        bool profileEdge = profileDown && !prevProfileKey;
        bool confirmEdge = confirmDown && !prevConfirmKey;
        bool startEdge = startDown && !prevStartKey;
        bool compareEdge = compareDown && !prevCompareKey;
        bool microEdge = microDown && !prevMicroKey;
        bool shortEdge = shortDown && !prevShortKey;
        bool styleEdge = styleDown && !prevStyleKey;
        bool padLeftEdge = padLeftDown && !prevPadLeftKey;
        bool padRightEdge = padRightDown && !prevPadRightKey;

        prevImportKey = importDown;
        prevProfileKey = profileDown;
        prevConfirmKey = confirmDown;
        prevStartKey = startDown;
        prevCompareKey = compareDown;
        prevMicroKey = microDown;
        prevShortKey = shortDown;
        prevStyleKey = styleDown;
        prevPadLeftKey = padLeftDown;
        prevPadRightKey = padRightDown;

        ulong nowUsec = Time.GetTicksUsec();
        float realGap = (nowUsec - lastRealUsec) / 1e6f;
        lastRealUsec = nowUsec;
        lastRealFrameDelta = Math.Max(0.0001f, realGap);
        if (phase is Phase.Flick or Phase.Micro or Phase.TrackReady or Phase.Track && realGap > dt + 0.75f)
        {
            Notice(L.N("Round restarted after the pause"));
            RestartInterruptedBlock();
            return;
        }

        phaseT += dt;
        switch (phase)
        {
            case Phase.Intro:
                if (importEdge) ImportProfile();
                else if (profileEdge) CycleProfile();
                else if (confirmEdge) ConfirmProfile();
                else if (compareEdge) OpenCompare();
                else if (microEdge)
                {
                    cfg.Micro = !cfg.Micro;
                    Main.I.Settings.RawAccelSensFinderMicro = cfg.Micro;
                    Main.I.Settings.Save();
                    G.Sound("tick", 0.3f, 1.2f);
                }
                else if (shortEdge)
                {
                    cfg = cfg.IsShort ? RawAccelSensFinderConfig.Full() : RawAccelSensFinderConfig.Short();
                    cfg.Micro = Main.I.Settings.RawAccelSensFinderMicro;
                    Main.I.Settings.RawAccelSensFinderShort = cfg.IsShort;
                    Main.I.Settings.Save();
                    G.Sound("tick", 0.3f, 1.2f);
                }
                else if (styleEdge)
                {
                    ChangeRange((RawAccelSfStyle)(((int)style + 1) % 3), range.PadCm);
                }
                else if (padLeftEdge || padRightEdge)
                {
                    ChangeRange(style, RawAccelSfBaseSensRange.NudgePad(range.PadCm, padRightEdge ? +1 : -1));
                }
                else if ((startEdge || pressed) && phaseT > 0.25f) BeginStage(0);
                break;

            case Phase.CompareSetup:
                UpdateCompareSetup(pressed);
                break;

            case Phase.Rest:
                if (phaseT >= cfg.RestSec) StartBlock();
                break;

            case Phase.Flick:
                UpdateFlick(dt, pressed);
                break;

            case Phase.Micro:
                UpdateMicro(dt, pressed);
                break;

            case Phase.TrackReady:
                PlaceTrack(0f);
                CaptureAimFrame(trackTarget, "tracking-ready", false, false, dt);
                if (phaseT >= cfg.TrackReady)
                {
                    phase = Phase.Track;
                    phaseT = 0;
                    winOn = winTot = 0;
                }
                break;

            case Phase.Track:
                UpdateTrack(dt);
                break;

            case Phase.Summary:
                if (phaseT > 3f && (startEdge || pressed))
                {
                    done = true;
                    G.TrialSens = null;
                }
                break;
        }
    }

    void BeginStage(int step)
    {
        if (!ProfileReady()) return;
        float hw = cfg.HalfWidths[step];
        centre = range.StepCentre(centre, hw);
        var st = new RawAccelSfStage { Step = step, Centre = centre, HalfWidth = hw };
        st.Sens[0] = range.Tested(centre / hw);
        st.Sens[1] = range.Tested(centre * hw);
        SetupStage(st);
    }

    void BeginConfirm()
    {
        var st = new RawAccelSfStage { Confirm = true, Step = -1, Centre = centre, HalfWidth = 1f };
        st.Sens[0] = centre;
        st.Sens[1] = currentBaseSens;
        SetupStage(st);
    }

    bool ProfileReady()
    {
        if (profile == null)
        {
            Notice(L.N("Import a Raw Accel Synchronous profile first. Press I to choose settings.json."));
            G.Sound("fail", 0.4f);
            return false;
        }
        if (!profileConfirmedManually)
        {
            Notice(L.N("Verify the selected profile in the Raw Accel app, then press C to confirm it."));
            G.Sound("fail", 0.4f);
            return false;
        }
        return true;
    }

    void SetupStage(RawAccelSfStage st)
    {
        bool aIs0 = rng.Next(2) == 0;
        st.Label[0] = aIs0 ? 'A' : 'B';
        st.Label[1] = aIs0 ? 'B' : 'A';
        int condA = aIs0 ? 0 : 1, condB = 1 - condA;
        bool abba = rng.Next(2) == 0;
        st.Order = abba ? new[] { condA, condB, condB, condA } : new[] { condB, condA, condA, condB };
        if (st.Compare)
        {
            int[] half = st.Order;
            int[] mirror = half.Select(c => 1 - c).ToArray();
            st.Order = Enumerable.Range(0, Math.Max(1, cfg.CompareBlocks / 4))
                .SelectMany(i => i % 2 == 0 ? half : mirror).ToArray();
        }

        if (!st.Compare && !st.Confirm)
            RawEvent("rawaccel_sens_stage_start", st.Step + 1, st.HalfWidth);
        st.Flicks = RawAccelSfFlick.MakeSet(cfg, rng);
        st.Script = new RawAccelSfStrafeScript(RawAccelSensFinderConfig.TrackTier, cfg.TrackSec + 0.5f, rng.Next());
        st.Micros = cfg.Micro ? RawAccelSfMicro.MakeSet(cfg, rng) : new List<RawAccelSfMicro>();
        stages.Add(st);
        stage = st;
        string order = string.Concat(st.Order.Select(c => st.Label[c]));
        GD.Print(st.Compare
            ? $"[rawaccel-sf] compare: baseA={st.Sens[0]:0.000} baseB={st.Sens[1]:0.000} order={order}"
            : st.Confirm
                ? $"[rawaccel-sf] confirm: new C={st.Sens[0]:0.000} vs current={st.Sens[1]:0.000} order={order}"
                : $"[rawaccel-sf] step {st.Step + 1}/{cfg.Steps}: C={st.Centre:0.000} ±{(st.HalfWidth - 1) * 100:0}% L={st.Sens[0]:0.000} H={st.Sens[1]:0.000} order={order}");
        StartRest(0);
    }

    int Condition => stage!.Order[Math.Clamp(blockIdx, 0, stage.Order.Length - 1)];
    float ActiveSens => stage!.Sens[Condition];
    bool Mirrored => block != null && block.Mirror;

    void StartRest(int bi)
    {
        blockIdx = bi;
        int cond = Condition;
        block = new RawAccelSfBlock
        {
            Cond = cond,
            Sens = stage!.Sens[cond],
            Label = stage.Label[cond],
            Mirror = bi % 2 == 1,
        };
        G.TrialSens = block.Sens;
        G.Respawn(Vector3.Zero, 0f);
        flickT.Visible = false;
        microT.Visible = false;
        trackTarget.Visible = false;
        trackTarget.SetHot(false);
        trialLive = microLive = false;
        winOn = winTot = tickAcc = 0;
        blockTelemetryStart = capture?.AppliedMovement.Count ?? 0;
        blockTrialTelemetryStart = capture?.Trials.Count ?? 0;
        blockEventTelemetryStart = capture?.Events.Count ?? 0;
        trackErrorSum = trackRadiusSum = trackMetricTime = 0;
        phase = Phase.Rest;
        phaseT = 0;
        RawEvent("rawaccel_sens_set", block.Sens, cond);
        RawEvent("rawaccel_block_start", blockIdx + 1, cond);
    }

    void RestartInterruptedBlock()
    {
        if (capture != null)
        {
            if (capture.AppliedMovement.Count > blockTelemetryStart)
                capture.AppliedMovement.RemoveRange(blockTelemetryStart, capture.AppliedMovement.Count - blockTelemetryStart);
            if (capture.Trials.Count > blockTrialTelemetryStart)
                capture.Trials.RemoveRange(blockTrialTelemetryStart, capture.Trials.Count - blockTrialTelemetryStart);
            if (capture.Events.Count > blockEventTelemetryStart)
                capture.Events.RemoveRange(blockEventTelemetryStart, capture.Events.Count - blockEventTelemetryStart);
        }
        StartRest(blockIdx);
    }

    void StartBlock()
    {
        G.Respawn(Vector3.Zero, 0f);
        seq.Clear();
        for (int i = 0; i < cfg.WarmupFlicks; i++)
            seq.Add((new RawAccelSfFlick(Rf(8f, 18f), Rf(0f, 25f)), false));
        foreach (var f in stage!.Flicks.OrderBy(_ => rng.Next())) seq.Add((f, true));
        flickIdx = 0;
        trialLive = false;
        flickT.Visible = false;
        microT.Visible = false;
        trackTarget.Visible = false;
        phase = Phase.Flick;
        phaseT = 0;
    }

    void UpdateFlick(float dt, bool pressed)
    {
        if (!trialLive)
        {
            if (phaseT > 0.08f) flickT.Visible = false;
            if (phaseT >= cfg.Foreperiod) SpawnFlick();
            return;
        }

        var fwd = G.View.Forward;
        float w = Mathf.RadToDeg(prevFwd.AngleTo(fwd)) / Math.Max(dt, 1e-4f);
        prevFwd = fwd;
        motion.Add((Now, w));
        if (!onsetFound && Mathf.RadToDeg(d0.AngleTo(fwd)) >= Math.Max(0.5f, 0.15f * amp))
        {
            onsetFound = true;
            int i = motion.Count - 1;
            while (i > 0 && motion[i - 1].W >= 8f) i--;
            onsetAt = i > 0 ? motion[i - 1].T : spawnAt;
        }

        bool on = !float.IsPositiveInfinity(flickT.Ray(G.View.Eye, fwd));
        CaptureAimFrame(flickT, "flick", on, pressed, dt);
        if (pressed)
        {
            if (on) { EndTrial(true); return; }
            misses++;
            Shots++;
            block!.Attempts++;
        }
        if (Now - spawnAt >= cfg.FlickTimeout) EndTrial(false);
    }

    void SpawnFlick()
    {
        var (f, _) = seq[flickIdx];
        var fwd = G.View.Forward;
        var dir = RawAccelSfPlace.Flick(fwd, G.View.Eye, f, rng);
        flickT.Position = G.View.Eye + dir * RawAccelSensFinderConfig.FlickDist;
        flickT.SpawnTime = Now;
        flickT.Visible = true;
        focusId++;
        amp = Mathf.RadToDeg(fwd.AngleTo(dir));
        rAng = Mathf.RadToDeg(Mathf.Atan2(flickT.Radius, RawAccelSensFinderConfig.FlickDist));
        spawnAt = Now;
        d0 = prevFwd = G.View.Forward;
        motion.Clear();
        onsetFound = false;
        misses = 0;
        RawEvent("rawaccel_flick_spawn", amp, rAng);
        RawEvent("rawaccel_flick_identity", focusId, seq[flickIdx].Scored ? 1 : 0);
        trialLive = true;
    }

    void EndTrial(bool hit)
    {
        var (_, scored) = seq[flickIdx];
        var b = block!;
        if (hit)
        {
            Hits++; Shots++; Score++;
            b.Hits++; b.Attempts++;
            G.Sound("head", 0.8f);
            flickT.Hit();
        }
        else
        {
            b.Timeouts++;
            if (misses == 0) { Shots++; b.Attempts++; }
            G.Sound("fail", 0.4f);
        }
        float mt = hit ? Now - (onsetFound ? onsetAt : spawnAt) : cfg.FlickTimeout;
        mt = Math.Max(0.08f, mt + 0.15f * misses);
        if (scored)
        {
            b.FlickZ.Add(Math.Log(RawAccelSfStats.Id(amp, rAng) / mt));
            b.FlickMt.Add(mt);
        }
        RawEvent("rawaccel_flick", amp, hit ? mt * 1000f : -1f);
        if (capture != null) capture.Trials.Add(new RawAccelTrialResult
        {
            Task = "flick", TargetId = focusId, StageIndex = stage!.Step, BlockIndex = blockIdx,
            Condition = block.Cond, BaseSens = block.Sens, TargetAmplitudeDeg = amp,
            TargetRadiusDeg = rAng, MovementTimeSeconds = mt, Hit = hit, Scored = scored,
            MissesBeforeHit = misses,
        });
        RawEvent("rawaccel_flick_detail", focusId, misses);
        RawEvent("rawaccel_flick_scored", focusId, scored ? 1 : 0);
        trialLive = false;
        if (!hit) flickT.Visible = false;
        flickIdx++;
        phaseT = 0;
        if (flickIdx >= seq.Count)
        {
            if (cfg.Micro && stage!.Micros.Count > 0) StartMicro();
            else BeginTrackReady();
        }
    }

    void BeginTrackReady()
    {
        phase = Phase.TrackReady;
        phaseT = 0;
        focusId++;
        RawEvent("rawaccel_tracking_start", cfg.TrackSec, cfg.TrackWarmup);
        flickT.Visible = false;
        microT.Visible = false;
        PlaceTrack(0f);
        trackTarget.Visible = true;
    }

    void StartMicro()
    {
        mseq.Clear();
        for (int i = 0; i < cfg.MicroAdjWarmup; i++)
            mseq.Add((new RawAccelSfMicro(Rf(1.2f, 2.4f), Rf(0f, 90f)), false));
        foreach (var m in stage!.Micros.OrderBy(_ => rng.Next())) mseq.Add((m, true));
        microIdx = 0;
        microLive = false;
        flickT.Visible = false;
        trackTarget.Visible = false;
        phase = Phase.Micro;
        phaseT = 0;
    }

    void SpawnMicro()
    {
        var (m, _) = mseq[microIdx];
        var fwd = G.View.Forward;
        var dir = RawAccelSfPlace.Micro(fwd, G.View.Eye, m, rng);
        microT.Position = G.View.Eye + dir * RawAccelSensFinderConfig.MicroDist;
        microT.SpawnTime = Now;
        microT.Visible = true;
        focusId++;
        mAmp = Mathf.RadToDeg(fwd.AngleTo(dir));
        mRAng = Mathf.RadToDeg(Mathf.Atan2(microT.Radius, RawAccelSensFinderConfig.MicroDist));
        mSpawnAt = Now;
        d0 = prevFwd = fwd;
        motion.Clear();
        mOnsetFound = mWasOn = mOver = false;
        mMisses = mExits = 0;
        mEnterAt = -1;
        var e = AimPlusMath.CrossMinus(G.View, microT.Position);
        mDir = e.LengthSquared() > 1e-8f ? -e.Normalized() : Vector2.Zero;
        RawEvent("rawaccel_micro_spawn", mAmp, mRAng);
        RawEvent("rawaccel_micro_identity", focusId, mseq[microIdx].Scored ? 1 : 0);
        microLive = true;
    }

    void UpdateMicro(float dt, bool pressed)
    {
        if (!microLive)
        {
            if (phaseT > 0.08f) microT.Visible = false;
            if (phaseT >= cfg.MicroAdjForeperiod) SpawnMicro();
            return;
        }

        var fwd = G.View.Forward;
        float w = Mathf.RadToDeg(prevFwd.AngleTo(fwd)) / Math.Max(dt, 1e-4f);
        prevFwd = fwd;
        motion.Add((Now, w));
        if (!mOnsetFound && Mathf.RadToDeg(d0.AngleTo(fwd)) >= Math.Max(0.15f, 0.25f * mAmp))
        {
            mOnsetFound = true;
            int i = motion.Count - 1;
            while (i > 0 && motion[i - 1].W >= 3f) i--;
            mOnsetAt = i > 0 ? motion[i - 1].T : mSpawnAt;
        }

        bool on = !float.IsPositiveInfinity(microT.Ray(G.View.Eye, fwd));
        if (on && !mWasOn) mEnterAt = Now;
        if (!on && mWasOn) mExits++;
        mWasOn = on;
        if (!mOver && mDir != Vector2.Zero && AimPlusMath.CrossMinus(G.View, microT.Position).Dot(mDir) > mRAng + 0.05f)
            mOver = true;

        CaptureAimFrame(microT, "micro", on, pressed, dt);
        if (pressed)
        {
            if (on) { EndMicro(true); return; }
            mMisses++;
            Shots++;
            if (mseq[microIdx].Scored) block!.MicroAttempts++;
        }
        if (Now - mSpawnAt >= cfg.MicroAdjTimeout) EndMicro(false);
    }

    void EndMicro(bool hit)
    {
        var (_, scored) = mseq[microIdx];
        var b = block!;
        float errDeg = Mathf.RadToDeg(G.View.Forward.AngleTo((microT.GlobalPosition - G.View.Eye).Normalized()));
        if (hit)
        {
            Hits++; Shots++;
            G.Sound("head", 0.6f, 1.15f);
            microT.Hit();
        }
        else
        {
            if (mMisses == 0) Shots++;
            G.Sound("fail", 0.4f);
        }
        float start = mOnsetFound ? mOnsetAt : mSpawnAt;
        float mt = hit ? Now - start : cfg.MicroAdjTimeout;
        mt = Math.Max(0.06f, mt + 0.15f * mMisses);
        float errR = hit ? Math.Min(1f, errDeg / Math.Max(1e-3f, mRAng)) : 1f;
        // Directional target-space proxy: a miss that has not crossed the far side is an undershoot
        // only when the current aim point remains beyond the near edge in the original approach direction.
        // This is not a measurement of physical hand movement or pre-driver Raw Accel input.
        float signedProgress = mDir != Vector2.Zero
            ? AimPlusMath.CrossMinus(G.View, microT.Position).Dot(mDir)
            : float.NaN;
        bool? undershot = hit ? false
            : mDir == Vector2.Zero || mOver ? null
            : signedProgress < -mRAng - 0.05f;
        if (scored)
        {
            if (hit) { b.MicroHits++; b.MicroAttempts++; }
            else { b.MicroTimeouts++; if (mMisses == 0) b.MicroAttempts++; }
            if (hit)
            {
                b.MicroSettle.Add(Math.Max(0f, (mEnterAt >= 0 ? mEnterAt : Now) - start));
                b.MicroErr.Add(errR);
            }
            if (mDir != Vector2.Zero) { b.MicroJudged++; if (mOver) b.MicroOvers++; }
            b.MicroExits += mExits;
            b.MicroZ.Add(RawAccelSfStats.MicroScore(mAmp, mRAng, mt, errR));
        }
        RawEvent("rawaccel_micro", mAmp, hit ? mt * 1000f : -1f);
        if (capture != null) capture.Trials.Add(new RawAccelTrialResult
        {
            Task = "micro", TargetId = focusId, StageIndex = stage!.Step, BlockIndex = blockIdx,
            Condition = block.Cond, BaseSens = block.Sens, TargetAmplitudeDeg = mAmp,
            TargetRadiusDeg = mRAng, MovementTimeSeconds = mt,
            SettleMilliseconds = Math.Max(0f, ((mEnterAt >= 0 ? mEnterAt : Now) - start) * 1000f),
            ErrorInTargetRadii = errR, Hit = hit, Scored = scored, MissesBeforeHit = mMisses,
            Overshot = mOver, Undershot = undershot, Exits = mExits,
        });
        RawEvent("rawaccel_micro_detail", focusId, errR);
        RawEvent("rawaccel_micro_corrections", mMisses, mExits);
        RawEvent("rawaccel_micro_overshoot", focusId, mOver ? 1 : 0);
        RawEvent("rawaccel_micro_undershoot", focusId, undershot.HasValue ? (undershot.Value ? 1 : 0) : -1);
        RawEvent("rawaccel_micro_exits", focusId, mExits);
        RawEvent("rawaccel_micro_settle_ms", focusId,
            Math.Max(0f, ((mEnterAt >= 0 ? mEnterAt : Now) - start) * 1000f));
        microLive = false;
        if (!hit) microT.Visible = false;
        microIdx++;
        phaseT = 0;
        if (microIdx >= mseq.Count) BeginTrackReady();
    }

    void PlaceTrack(float t)
    {
        var (x, crouch) = stage!.Script.At(t);
        if (block!.Mirror) x = -x;
        trackTarget.Position = new Vector3(x,
            PlayerView.EyeHeight - (crouch ? 0.5f : 0f),
            -RawAccelSensFinderConfig.TrackDist);
    }

    void UpdateTrack(float dt)
    {
        PlaceTrack(phaseT);
        bool on = !float.IsPositiveInfinity(trackTarget.Ray(G.View.Eye, G.View.Forward));
        trackTarget.SetHot(on);
        CaptureAimFrame(trackTarget, "tracking", on, false, dt);

        if (on)
        {
            tickAcc += dt;
            if (tickAcc >= 0.1f) { tickAcc = 0; G.Sound("tick", 0.12f, 1.6f); }
        }
        if (phaseT >= cfg.TrackWarmup)
        {
            if (on) { winOn += dt; block!.TrackOn += dt; }
            winTot += dt;
            block!.TrackTotal += dt;
            float error = G.View.AngleTo(trackTarget.GlobalPosition);
            float distance = Math.Max(0.1f, trackTarget.GlobalPosition.DistanceTo(G.View.Eye));
            float radiusDeg = Mathf.RadToDeg(Mathf.Atan2(trackTarget.Radius, distance));
            trackErrorSum += error * dt;
            trackRadiusSum += radiusDeg * dt;
            trackMetricTime += dt;
            if (winTot >= cfg.TrackWindow)
            {
                block!.TrackLogit.Add(RawAccelSfStats.Logit(winOn / winTot));
                winOn = winTot = 0;
            }
        }
        if (phaseT >= cfg.TrackSec)
        {
            if (winTot >= cfg.TrackWindow * 0.5f)
                block!.TrackLogit.Add(RawAccelSfStats.Logit(winOn / winTot));
            winOn = winTot = 0;
            EndBlock();
        }
    }

    void CaptureAimFrame(Target target, string task, bool on, bool clicked, float dt)
    {
        if (capture == null) return;
        Vector2 applied = G.AppliedMouseDelta;
        float appliedMagnitude = applied.Length();
        float realFrame = Math.Max(0.0001f, lastRealFrameDelta);
        Vector3 toTarget = target.GlobalPosition - G.View.Eye;
        float distance = Math.Max(0.1f, toTarget.Length());
        float yaw = Mathf.RadToDeg(Mathf.Atan2(toTarget.X, -toTarget.Z));
        float pitch = Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(toTarget.Y / distance, -1f, 1f)));
        float radiusDeg = Mathf.RadToDeg(Mathf.Atan2(target.Radius, distance));
        capture.AppliedMovement.Add(new RawAccelAppliedSample
        {
            T = Now,
            Task = task,
            StageIndex = stage?.Step ?? -1,
            BlockIndex = blockIdx,
            BaseSens = G.TrialSens ?? currentBaseSens,
            TargetId = focusId,
            AppliedDx = applied.X,
            AppliedDy = applied.Y,
            SimulationDeltaSeconds = dt,
            RealFrameDeltaSeconds = realFrame,
            AppliedDeltaMagnitude = appliedMagnitude,
            AppliedDeltaMagnitudePerSecond = appliedMagnitude / realFrame,
            ObservedFrameRateHz = 1f / realFrame,
            PlayerMovementSpeed = G.Mover.Speed,
            ViewYaw = G.View.ViewYaw,
            ViewPitch = G.View.ViewPitch,
            FocusYaw = Mathf.Wrap(yaw - G.View.ViewYaw, -180f, 180f),
            FocusPitch = pitch - G.View.ViewPitch,
            FocusRadiusDeg = radiusDeg,
            TargetErrorDeg = G.View.AngleTo(target.GlobalPosition),
            OnTarget = on,
            Clicked = clicked,
        });
    }

    void EndBlock()
    {
        flickT.Visible = microT.Visible = trackTarget.Visible = false;
        trackTarget.SetHot(false);
        var b = block!;
        stage!.Blocks.Add(b);
        doneBlocks++;

        float onPct = b.TrackTotal > 0 ? 100f * b.TrackOn / b.TrackTotal : 0;
        float meanMt = b.FlickMt.Count > 0 ? b.FlickMt.Average() : 0;
        float meanMicroSettle = b.MicroSettle.Count > 0 ? b.MicroSettle.Average() * 1000f : 0;
        if (capture != null)
        {
            capture.Blocks.Add(new RawAccelBlockResult
            {
                BlockIndex = blockIdx + 1,
                StageIndex = stage.Step,
                BlindLabel = b.Label.ToString(),
                BaseSens = b.Sens,
                TrackingOnPercent = onPct,
                MeanErrorDeg = trackMetricTime > 0 ? trackErrorSum / trackMetricTime : 0,
                MeanTargetRadiusDeg = trackMetricTime > 0 ? trackRadiusSum / trackMetricTime : 0,
                MeanFlickMovementTimeMs = meanMt * 1000f,
                FlickSamples = b.FlickZ.Count,
                MicroSamples = b.MicroZ.Count,
                MicroSettleMs = meanMicroSettle,
                MicroOvershoots = b.MicroOvers,
                MicroExits = b.MicroExits,
                Score = b.Score,
                Mirrored = b.Mirror,
            });
        }
        RawEvent("rawaccel_block_result", onPct, meanMt * 1000f);
        GD.Print($"[rawaccel-sf] step={(stage.Confirm ? "confirm" : (stage.Step + 1).ToString())} block={blockIdx + 1}/{stage.Order.Length} label={b.Label} base={b.Sens:0.000} flick={b.FlickZ.Count} micro={b.MicroZ.Count} track={onPct:0.0}%");
        if (blockIdx + 1 < stage.Order.Length) StartRest(blockIdx + 1);
        else EndStage();
    }

    void EndStage()
    {
        var st = stage!;
        var cmp = RawAccelSfStats.Compare(st.Blocks);
        st.Result = cmp;
        RawEvent("rawaccel_stage_result", st.Step, (float)cmp.T);
        if (!st.Confirm && !st.Compare)
        {
            foreach (var scoredBlock in st.Blocks)
                RawEvent("rawaccel_block_performance", scoredBlock.Sens, (float)scoredBlock.Score);
        }
        if (capture != null)
        {
            foreach (var savedBlock in capture.Blocks.Where(x => x.StageIndex == st.Step))
            {
                int index = savedBlock.BlockIndex - 1;
                if (index >= 0 && index < st.Blocks.Count)
                    savedBlock.Score = st.Blocks[index].Score;
            }
        }
        float accuracy = st.Accuracy;
        GD.Print($"[rawaccel-sf] stage={(st.Confirm ? "confirm" : st.Step + 1)} d={cmp.D:+0.000;-0.000} se={cmp.Se:0.000} t={cmp.T:+0.00;-0.00} flick={cmp.TFlick:+0.00;-0.00} micro={cmp.TMicro:+0.00;-0.00} track={cmp.TTrack:+0.00;-0.00} accuracy={accuracy:P0}");


        if (st.Compare)
        {
            st.Winner = cmp.T > 1 ? 0 : cmp.T < -1 ? 1 : -1;
        }
        else if (!st.Confirm)
        {
            int win = cmp.T > 1 ? 0 : cmp.T < -1 ? 1 : -1;
            float h = Mathf.Log(st.HalfWidth);
            if (win == 0) centre *= Mathf.Exp(-h / 2f);
            else if (win == 1) centre *= Mathf.Exp(h / 2f);
            centre = range.Run(centre);
            st.Winner = win;
            st.NewCentre = centre;
            ties = win < 0 ? ties + 1 : 0;
            int dir = win == 0 ? -1 : win == 1 ? 1 : 0;
            if (dir != 0)
            {
                if (lastDir != 0 && dir != lastDir) flips++;
                lastDir = dir;
            }
            RawEvent("rawaccel_sens_step", st.Step + 1, (float)cmp.T);
        }
        else
        {
            confirmT = (float)cmp.T;
            RawEvent("rawaccel_sens_confirm", centre, confirmT);
        }

        if (capture != null)
        {
            capture.Stages.Add(new RawAccelStageResult
            {
                Step = st.Step,
                Confirm = st.Confirm,
                Compare = st.Compare,
                Centre = st.Centre,
                HalfWidth = st.HalfWidth,
                Sens0 = st.Sens[0],
                Sens1 = st.Sens[1],
                Winner = st.Winner,
                Difference = cmp.D,
                StandardError = cmp.Se,
                TStatistic = cmp.T,
                FlickT = cmp.TFlick,
                MicroT = cmp.TMicro,
                TrackT = cmp.TTrack,
                Accuracy = accuracy,
                FlickN0 = cmp.NFlick0,
                FlickN1 = cmp.NFlick1,
                MicroN0 = cmp.NMicro0,
                MicroN1 = cmp.NMicro1,
                TrackN0 = cmp.NTrack0,
                TrackN1 = cmp.NTrack1,
            });
        }

        if (st.Compare)
        {
            if (accuracy < cfg.MinAccuracy)
            {
                aborted = true;
                abortWhy = L.F($"Accuracy fell to {accuracy * 100:0}% (below {cfg.MinAccuracy * 100:0}%). Take a break and run it again later.");
            }
            FinishCompare(st);
            return;
        }

        if (accuracy < cfg.MinAccuracy)
        {
            aborted = true;
            abortWhy = L.F($"Accuracy fell to {accuracy * 100:0}% (below {cfg.MinAccuracy * 100:0}%). Take a break and run it again later.");
            GD.Print($"[rawaccel-sf] ABORT fatigue accuracy={accuracy:P0}");
            FinishSearch();
            return;
        }

        if (!st.Confirm)
        {
            int next = st.Step + 1;
            if (next < cfg.Steps && ties < cfg.MaxTies) BeginStage(next);
            else if (Mathf.Abs(Mathf.Log(centre / currentBaseSens)) >= Mathf.Log(1.02f)) BeginConfirm();
            else FinishSearch();
        }
        else FinishSearch();
    }

    void FinishSearch()
    {
        G.TrialSens = null;
        flickT.Visible = microT.Visible = trackTarget.Visible = false;
        flickBest = RawAccelSfStats.ComponentBest(stages, micro: false);
        microBest = cfg.Micro ? RawAccelSfStats.ComponentBest(stages, micro: true) : null;
        performanceProfile = SensitivityPerformanceProfileBuilder.Build(
            stages.Where(s => !s.Confirm && !s.Compare && s.Result != null)
                .SelectMany(s => s.Blocks.Select(b => new SensitivityBlockScore(b.Sens, b.Score, s.Step))));

        var confirmation = stages.FirstOrDefault(s => s.Confirm);
        confirmed = confirmation?.Result != null;
        adoptCentre = !confirmed || confirmT >= -0.5f;
        float result = adoptCentre ? centre : RawAccelSfStats.Midpoint(centre, currentBaseSens);
        result = range.Run(result);
        recommendedBaseSens = range.Run(MathF.Round(result * 1000f) / 1000f);
        if (Mathf.Abs(recommendedBaseSens / currentBaseSens - 1f) < 0.02f)
            recommendedBaseSens = currentBaseSens;
        recChangePct = currentBaseSens > 0 ? (recommendedBaseSens / currentBaseSens - 1f) * 100f : 0;

        int decisive = stages.Count(s => !s.Confirm && s.Winner >= 0);
        int searchSteps = stages.Count(s => !s.Confirm);
        atLimit = !aborted && flips == 0 && decisive >= 3 && decisive >= searchSteps - 1;
        bool bigReject = confirmed && !adoptCentre && Math.Abs(Math.Log(centre / currentBaseSens)) > Math.Log(1.15);
        if (aborted || flips >= 3 || bigReject) confidence = "Low";
        else if (flips <= 1 && decisive >= 2 && adoptCentre && (!confirmed || confirmT >= 0f)) confidence = "High";
        else confidence = "Medium";

        var why = new List<string>();
        if (aborted) why.Add("aborted");
        why.Add($"{decisive}/{searchSteps} decisive");
        why.Add(flips == 1 ? "1 flip" : $"{flips} flips");
        if (confirmed) why.Add($"confirm {confirmT:+0.0;-0.0}σ");
        if (atLimit) why.Add("at search limit");
        confidenceWhy = string.Join(" · ", why);

        if (capture != null)
        {
            capture.SearchResult = new RawAccelSensFinderResult
            {
                StartingBaseSens = currentBaseSens,
                AimingStyle = MousePlaystyle.Name(Main.I.Settings.MousePlaystyle),
                MousepadWidthCm = Math.Max(0, Main.I.Settings.MousepadWidthCm),
                MousepadHeightCm = Math.Max(0, Main.I.Settings.MousepadHeightCm),
                BaseSensRangePadCm = range.PadCm,
                MinimumBaseSens = range.MinBaseSens,
                MaximumBaseSens = range.MaxBaseSens,
                InitialMinimumBaseSens = range.StartMinBaseSens,
                InitialMaximumBaseSens = range.StartMaxBaseSens,
                RecommendedBaseSens = recommendedBaseSens,
                BestObservedBaseSens = BestObservedBaseSens,
                NearBestRangeMinBaseSens = performanceProfile is { HasCompetitiveRange: true } p ? p.RangeMinSensitivity : BestObservedBaseSens,
                NearBestRangeMaxBaseSens = performanceProfile is { HasCompetitiveRange: true } q ? q.RangeMaxSensitivity : BestObservedBaseSens,
                TestedBaseSens = performanceProfile?.Candidates.Select(x => x.Sensitivity).OrderBy(x => x).ToList() ?? new List<float>(),
                CompetitiveBaseSens = performanceProfile?.CompetitiveCandidates.Select(x => x.Sensitivity).OrderBy(x => x).ToList() ?? new List<float>(),
                ChangePercent = recChangePct,
                Confidence = confidence,
                Aborted = aborted,
                AbortReason = abortWhy,
                Confirmed = confirmed,
                ConfirmationT = confirmT,
                SearchSteps = searchSteps,
                DecisiveSteps = decisive,
                DirectionFlips = flips,
                AtSearchLimit = atLimit,
                MicroEnabled = cfg.Micro,
                ShortProtocol = cfg.IsShort,
                FlickBestBaseSens = flickBest is { } fb ? fb.Stage.Sens[fb.Cond] : null,
                MicroBestBaseSens = microBest is { } mb ? mb.Stage.Sens[mb.Cond] : null,
            };
        }
        telemetryFile = capture?.Save();
        phase = Phase.Summary;
        phaseT = 0;
        G.Sound(confidence == "High" ? "win" : "tick", 0.55f);
        GD.Print($"[rawaccel-sf] RESULT base={recommendedBaseSens:0.000} ({recChangePct:+0.0;-0.0}%) confidence={confidence} reason={confidenceWhy} telemetry={telemetryFile ?? "save-failed"}");
    }

    void Notice(string text)
    {
        notice = text;
        noticeUntil = Now + 5f;
    }

    public override IEnumerable<string> HudLines()
    {
        if (phase is Phase.Intro or Phase.Summary || stage == null) yield break;
        if (stage.Compare)
            yield return L.F($"Base Sens comparison · round {blockIdx + 1}/{stage.Order.Length}");
        else
            yield return stage.Confirm
                ? L.F($"Final confirmation · round {blockIdx + 1}/{stage.Order.Length}")
                : L.F($"Search step {stage.Step + 1}/{cfg.Steps} · round {blockIdx + 1}/{stage.Order.Length}");
        yield return L.F($"Setting {block?.Label}");
        if (phase == Phase.Flick) yield return L.F($"Flick {Math.Min(flickIdx + 1, seq.Count)}/{seq.Count}");
        else if (phase == Phase.Micro) yield return L.F($"Micro-adjustment {Math.Min(microIdx + 1, mseq.Count)}/{mseq.Count}");
        else if (phase == Phase.Rest) yield return L.N("Next block");
        else if (phase == Phase.TrackReady) yield return L.N("Tracking next");
        else if (phase == Phase.Track) yield return L.F($"Tracking · {Mathf.Max(0, cfg.TrackSec - phaseT):0} s");
        if (Now < noticeUntil) yield return notice;
    }

    public override string? Prompt => phase switch
    {
        Phase.Intro when profile == null => L.N("Import a Raw Accel Synchronous settings.json · press I"),
        Phase.Intro when !profileConfirmedManually => L.N("Check the active profile in Raw Accel and press C to confirm it"),
        Phase.Intro => L.N("Flick, micro-adjust and track; press Enter to begin the full Base Sens search"),
        Phase.CompareSetup => L.N("Compare two Base Sens values: enter both values and start the blind test"),
        Phase.Flick => L.N("Flick to the head and click it"),
        Phase.Micro => L.N("Settle on the tiny head, then click"),
        Phase.TrackReady => L.N("Tracking next: keep your crosshair on the target"),
        Phase.Track => L.N("Keep your crosshair on the target"),
        _ => null,
    };

    public override void Draw2D(CanvasItem c, Vector2 size)
    {
        float k = UiTheme.S(size);
        if (phase == Phase.Intro) DrawIntro(c, size, k);
        else if (phase == Phase.CompareSetup) DrawCompareSetup(c, size, k);
        else if (phase == Phase.Rest) DrawRest(c, size, k);
        else if (phase == Phase.Summary)
        {
            if (compareMode) DrawCompareSummary(c, size, k);
            else DrawSummary(c, size, k);
        }
        if (phase is Phase.Rest or Phase.Flick or Phase.Micro or Phase.TrackReady or Phase.Track)
            DrawProgress(c, size, k);
    }

    void DrawIntro(CanvasItem c, Vector2 size, float k)
    {
        c.DrawRect(new Rect2(Vector2.Zero, size), new Color(0.02f, 0.04f, 0.07f, 0.72f));
        float pw = Mathf.Min(size.X - 40 * k, 1320 * k), ph = Mathf.Min(size.Y - 40 * k, 690 * k);
        var r = new Rect2((size.X - pw) / 2, (size.Y - ph) / 2, pw, ph);
        Gfx.Plate(c, r, 22 * k, new Color(0.055f, 0.085f, 0.12f, 0.98f), new Color(UiTheme.Text, 0.16f));
        c.DrawRect(new Rect2(r.Position, new Vector2(70 * k, 3 * k)), UiTheme.Accent);

        float x = r.Position.X + 34 * k, right = r.End.X - 34 * k, y = r.Position.Y + 54 * k;
        Gfx.Text(c, UiTheme.Display, "SENS FINDER WITH RAW ACCEL", x, y, UiTheme.Fs(34, k), UiTheme.Text);
        y += 38 * k;
        Gfx.Text(c, UiTheme.HudWide, "EXTERNAL DRIVER · SYNCHRONOUS PROFILE · BASE SENS TEST", x, y, UiTheme.Fs(13, k), UiTheme.Teal);
        y += 36 * k;

        if (profile == null)
        {
            Gfx.TextFit(c, UiTheme.Body,
                L.N("No supported Synchronous profile is imported. Press I to select the Raw Accel settings.json file. ValTrainer will read a copy and will never activate or modify the driver."),
                x, y, UiTheme.Fs(19, k), UiTheme.Warn, right - x);
            y += 66 * k;
            Gfx.Text(c, UiTheme.HudWide, "I  IMPORT PROFILE", x, y, UiTheme.Fs(17, k), UiTheme.Accent);
            y += 34 * k;
            Gfx.TextFit(c, UiTheme.Body,
                L.N("Only Synchronous profiles are listed in this first build. Other acceleration modes are left untouched and will be added independently later."),
                x, y, UiTheme.Fs(16, k), UiTheme.Dim, right - x);
        }
        else
        {
            Gfx.TextFit(c, UiTheme.Body, L.F($"PROFILE · {profile.Name}  ·  {(profile.Combined ? "COMBINED" : "BY COMPONENT")}"),
                x, y, UiTheme.Fs(19, k), UiTheme.Good, right - x);
            if (profiles.Count > 1)
            {
                Gfx.TextR(c, UiTheme.HudWide, L.F($"P · PROFILE {profileIndex + 1}/{profiles.Count}"), right, y, UiTheme.Fs(13, k), UiTheme.Teal);
            }
            y += 30 * k;

            string xInfo = profile.X.Enabled
                ? L.F($"X · M {profile.X.Motivity:0.###} · Gamma {profile.X.Gamma:0.###} · Sync {profile.X.SyncSpeed:0.###} · Smooth {profile.X.Smooth:0.###} · {(profile.X.Gain ? "Gain" : "Legacy")}")
                : L.N("X · No Accel");
            string yInfo = profile.Y.Enabled
                ? L.F($"Y · M {profile.Y.Motivity:0.###} · Gamma {profile.Y.Gamma:0.###} · Sync {profile.Y.SyncSpeed:0.###} · Smooth {profile.Y.Smooth:0.###} · {(profile.Y.Gain ? "Gain" : "Legacy")}")
                : L.N("Y · No Accel / unused in Combined mode");
            Gfx.TextFit(c, UiTheme.Body, xInfo, x, y, UiTheme.Fs(16, k), UiTheme.Text, right - x);
            y += 25 * k;
            Gfx.TextFit(c, UiTheme.Body, yInfo, x, y, UiTheme.Fs(16, k), UiTheme.Text, right - x);
            y += 25 * k;
            Gfx.TextFit(c, UiTheme.Body,
                L.F($"Domain X/Y {profile.DomainX:0.###}/{profile.DomainY:0.###} · Range X/Y {profile.RangeX:0.###}/{profile.RangeY:0.###} · Lp {profile.LpNorm:0.###} · Output DPI {profile.OutputDpi:0.###} · Y/X {profile.YxOutputDpiRatio:0.###}"),
                x, y, UiTheme.Fs(15, k), UiTheme.Dim, right - x);
            y += 25 * k;
            Gfx.TextFit(c, UiTheme.Body,
                L.F($"Starting Base Sens {currentBaseSens:0.000} · allowed Base Sens {range.MinBaseSens:0.000}–{range.MaxBaseSens:0.000} · initial window {range.StartMinBaseSens:0.000}–{range.StartMaxBaseSens:0.000} · {MousePlaystyle.Name(Main.I.Settings.MousePlaystyle)} · pad {Main.I.Settings.MousepadWidthCm:0.00} × {Main.I.Settings.MousepadHeightCm:0.00} cm · search width {(range.PadCm > 0 ? range.PadCm + " cm" : "automatic")} · DPI {dpi}"),
                x, y, UiTheme.Fs(16, k), UiTheme.Good, right - x);
            y += 32 * k;

            Gfx.TextFit(c, UiTheme.Body,
                L.N("Curve X-axis is a multiple of the active mode's reference speed (Sync Speed for Synchronous, Jump Input for Jump), not absolute IPS. Unsupported curve modes are marked rather than guessed; Raw Accel remains the external driver."),
                x, y, UiTheme.Fs(14, k), UiTheme.Warn, right - x);
            y += 24 * k;
            var chart = new Rect2(x, y, right - x, Math.Min(210 * k, r.End.Y - y - 100 * k));
            DrawCurve(c, chart, k, profile);
            y = chart.End.Y + 20 * k;
            if (profile.HasStatefulSmoothing)
            {
                Gfx.TextFit(c, UiTheme.Body,
                    L.N("This graph shows the instantaneous mathematical curve. Your profile has speed/scale/output smoothing, so the driver's live output is history-dependent."),
                    x, y, UiTheme.Fs(14, k), UiTheme.Warn, right - x);
                y += 24 * k;
            }
            Gfx.TextFit(c, UiTheme.Body,
                profileConfirmedManually
                    ? L.N("Manual confirmation recorded. The active kernel-driver profile still cannot be verified programmatically.")
                    : L.N("Check that this profile is selected in the Raw Accel application, then press C to confirm. ValTrainer cannot verify the active kernel-driver profile yet."),
                x, y, UiTheme.Fs(14, k), profileConfirmedManually ? UiTheme.Good : UiTheme.Warn, right - x);
            y += 25 * k;
            Gfx.TextFit(c, UiTheme.Body,
                L.F($"Full Sens Finder protocol: {cfg.Steps} log-spaced search steps + optional final confirmation. Each setting uses {cfg.FlicksPerBlock} flicks, {(cfg.Micro ? cfg.MicroPerBlock + " micro-adjustments" : "no micro test")} and {cfg.TrackSec:0.#} s tracking in balanced blind ABBA/BAAB blocks. Only Raw Accel Base Sens changes; the external driver remains active."),
                x, y, UiTheme.Fs(15, k), UiTheme.Dim, right - x);
            y += 28 * k;
            Gfx.Text(c, UiTheme.HudWide, "I IMPORT · P PROFILE · C CONFIRM · V COMPARE 2 BASE SENS · M MICRO · Q SHORT/FULL · T STYLE · [ ] PAD WIDTH · ENTER START", x, y, UiTheme.Fs(14, k), UiTheme.Accent);
        }

        if (Now < noticeUntil)
            Gfx.TextFit(c, UiTheme.Body, notice, x, r.End.Y - 24 * k, UiTheme.Fs(14, k), UiTheme.Warn, right - x);
    }

    void DrawCurve(CanvasItem c, Rect2 r, float k, RawAccelSyncProfile p)
    {
        Gfx.Plate(c, r, 12 * k, new Color(0.025f, 0.045f, 0.065f, 0.9f), new Color(UiTheme.Text, 0.08f));
        float left = r.Position.X + 54 * k, right = r.End.X - 20 * k;
        float top = r.Position.Y + 18 * k, bottom = r.End.Y - 28 * k;
        double min = 1, max = 1;
        var syncRatios = new double[49];
        var gx = new double[49];
        var gy = new double[49];
        for (int i = 0; i < syncRatios.Length; i++)
        {
            double ratio = 0.125 * Math.Pow(2, i / 4.0);
            syncRatios[i] = ratio;
            gx[i] = p.EvaluateAxisMultiplierAtSyncRatio(ratio, vertical: false);
            gy[i] = p.EvaluateAxisMultiplierAtSyncRatio(ratio, vertical: true);
            min = Math.Min(min, Math.Min(gx[i], gy[i]));
            max = Math.Max(max, Math.Max(gx[i], gy[i]));
        }
        double padding = Math.Max(0.05, (max - min) * 0.12);
        min = Math.Max(0, min - padding);
        max += padding;
        if (max - min < 0.1) { min = Math.Max(0, min - 0.1); max += 0.1; }
        float Y(double value) => bottom - (float)((value - min) / (max - min)) * (bottom - top);
        for (int i = 0; i < 4; i++)
        {
            float yy = Mathf.Lerp(top, bottom, i / 3f);
            c.DrawLine(new Vector2(left, yy), new Vector2(right, yy), new Color(UiTheme.Text, 0.10f), 1);
        }
        var xPoints = new Vector2[syncRatios.Length];
        var yPoints = new Vector2[syncRatios.Length];
        for (int i = 0; i < syncRatios.Length; i++)
        {
            float xx = Mathf.Lerp(left, right, i / (float)(syncRatios.Length - 1));
            xPoints[i] = new Vector2(xx, Y(gx[i]));
            yPoints[i] = new Vector2(xx, Y(gy[i]));
        }
        for (int i = 1; i < xPoints.Length; i++)
        {
            c.DrawLine(xPoints[i - 1], xPoints[i], UiTheme.Accent, 2.2f * k, true);
            c.DrawLine(yPoints[i - 1], yPoints[i], UiTheme.Teal, 2.2f * k, true);
        }
        float oneY = Y(1);
        c.DrawLine(new Vector2(left, oneY), new Vector2(right, oneY), new Color(UiTheme.Text, 0.34f), Mathf.Max(1, k));
        Gfx.Text(c, UiTheme.HudWide, "SYNCHRONOUS CURVE MULTIPLIER", left, top - 4 * k, UiTheme.Fs(10, k), UiTheme.Dim);
        Gfx.TextR(c, UiTheme.Body, L.F($"{min:0.##}× – {max:0.##}×"), right, top - 4 * k, UiTheme.Fs(11, k), UiTheme.Dim);
        Gfx.Text(c, UiTheme.Body, "0.125× Sync", left, bottom + 19 * k, UiTheme.Fs(10, k), UiTheme.Faint);
        Gfx.TextR(c, UiTheme.Body, "512× Sync · log", right, bottom + 19 * k, UiTheme.Fs(10, k), UiTheme.Faint);
        Gfx.Text(c, UiTheme.HudWide, "X", right - 54 * k, top + 8 * k, UiTheme.Fs(11, k), UiTheme.Accent);
        Gfx.Text(c, UiTheme.HudWide, "Y", right - 28 * k, top + 8 * k, UiTheme.Fs(11, k), UiTheme.Teal);
    }

    void DrawSummary(CanvasItem c, Vector2 size, float k)
    {
        c.DrawRect(new Rect2(Vector2.Zero, size), new Color(0.02f, 0.04f, 0.07f, 0.84f));
        float pw = Mathf.Min(size.X - 40 * k, 1160 * k), ph = Mathf.Min(size.Y - 40 * k, 650 * k);
        var r = new Rect2((size.X - pw) / 2, (size.Y - ph) / 2, pw, ph);
        Gfx.Plate(c, r, 22 * k, new Color(0.055f, 0.085f, 0.12f, 0.98f), new Color(UiTheme.Text, 0.16f));
        c.DrawRect(new Rect2(r.Position, new Vector2(70 * k, 3 * k)), UiTheme.Teal);
        float x = r.Position.X + 40 * k, right = r.End.X - 40 * k, y = r.Position.Y + 48 * k;
        Gfx.Text(c, UiTheme.Display, aborted ? "RAW ACCEL · PROVISIONAL BAND" : "RAW ACCEL · PERFORMANCE BAND",
            x, y, UiTheme.Fs(29, k), UiTheme.Text);
        y += 40 * k;
        Gfx.TextFit(c, UiTheme.Body,
            L.F($"PROFILE · {profile?.Name ?? "—"} · DPI {dpi} · {RawAccelSfBaseSensRange.StyleName(style)} · PAD {(range.PadCm > 0 ? range.PadCm + " cm" : "not set")} · {(cfg.Micro ? "MICRO ON" : "MICRO OFF")} · {(cfg.IsShort ? "SHORT" : "FULL")}"),
            x, y, UiTheme.Fs(14, k), UiTheme.Teal, right - x);
        y += 36 * k;

        Gfx.Text(c, UiTheme.HudWide, "TOP OBSERVED BASE SENS CANDIDATE", x, y, UiTheme.Fs(13, k), UiTheme.Teal);
        y += 54 * k;
        Gfx.Text(c, UiTheme.Display, S3(BestObservedBaseSens), x, y, UiTheme.Fs(58, k), UiTheme.Text);
        y += 52 * k;

        Gfx.TextFit(c, UiTheme.Body, PerformanceBandDetailText(), x, y,
            UiTheme.Fs(17, k), UiTheme.Good, right - x);
        y += 32 * k;
        Gfx.TextFit(c, UiTheme.Body, L.F($"ALL TESTED BASE SENS: {TestedValuesText()}"),
            x, y, UiTheme.Fs(13, k), UiTheme.Dim, right - x);
        y += 24 * k;
        Gfx.TextFit(c, UiTheme.Body, L.F($"NEAR-BEST CANDIDATES: {CompetitiveValuesText()}"),
            x, y, UiTheme.Fs(13, k), UiTheme.Good, right - x);
        y += 26 * k;
        Gfx.TextFit(c, UiTheme.Body,
            L.F($"Search centre {S3(recommendedBaseSens)} · starting Base Sens {S3(currentBaseSens)} · centre change {recChangePct:+0.0;-0.0}% · confidence {confidence}"),
            x, y, UiTheme.Fs(15, k), confidence == "High" ? UiTheme.Good : UiTheme.Warn, right - x);
        y += 28 * k;
        if (flickBest is { } fb)
        {
            Gfx.TextFit(c, UiTheme.Body, L.F($"Flicks preferred Base Sens {S3(fb.Stage.Sens[fb.Cond])}"),
                x, y, UiTheme.Fs(14, k), UiTheme.Text, right - x);
            y += 22 * k;
        }
        if (microBest is { } mb)
        {
            Gfx.TextFit(c, UiTheme.Body, L.F($"Micro-adjustments preferred Base Sens {S3(mb.Stage.Sens[mb.Cond])}"),
                x, y, UiTheme.Fs(14, k), UiTheme.Text, right - x);
            y += 22 * k;
        }
        Gfx.TextFit(c, UiTheme.Body, L.F($"{confidenceWhy}{(aborted ? " · " + abortWhy : "")}"),
            x, y, UiTheme.Fs(12, k), UiTheme.Dim, right - x);
        y += 24 * k;
        string file = telemetryFile == null ? L.N("Telemetry save failed") : L.F($"Telemetry · {Path.GetFileName(telemetryFile)}");
        Gfx.TextFit(c, UiTheme.Body, file, x, y, UiTheme.Fs(12, k), telemetryFile == null ? UiTheme.Warn : UiTheme.Faint, right - x);
        if (phaseT > 3f)
            Gfx.TextC(c, UiTheme.HudWide, "ENTER / CLICK TO CONTINUE", r.GetCenter().X, r.End.Y - 22 * k,
                UiTheme.Fs(14, k), UiTheme.Accent);
    }

    string PerformanceBandDetailText()
    {
        if (performanceProfile is not { Available: true } p)
            return L.N("Block-level Base Sens data is unavailable; the search centre is shown for reference.");
        if (!p.HasCompetitiveRange)
            return L.F($"Only {BestObservedBaseSens:0.000} was within one standard error. This is not a precision mandate.");
        return L.F($"NEAR-BEST BAND · Base Sens {p.RangeMinSensitivity:0.000}–{p.RangeMaxSensitivity:0.000}");
    }

    float BestObservedBaseSens => performanceProfile is { Available: true } p
        ? p.BestSensitivity
        : recommendedBaseSens;

    string PerformanceRangeText()
    {
        if (performanceProfile is not { Available: true } p)
            return L.N("not enough block data");
        return p.HasCompetitiveRange
            ? L.F($"{p.RangeMinSensitivity:0.000}–{p.RangeMaxSensitivity:0.000} Base Sens")
            : L.F($"only {p.BestSensitivity:0.000} was within one standard error");
    }

    string CompetitiveValuesText() => performanceProfile is { Available: true } p
        ? string.Join(", ", p.CompetitiveCandidates.Select(x => x.Sensitivity.ToString("0.000", Inv)))
        : L.N("no near-best candidates");

    string TestedValuesText() => performanceProfile is { Available: true } p
        ? string.Join(", ", p.Candidates.Select(x => x.Sensitivity.ToString("0.000", Inv)))
        : L.N("no tested values");

    static string S3(float v) => v.ToString("0.000", Inv);

    public override IEnumerable<(string Label, string Value)> ResultLines()
    {
        if (phase != Phase.Summary) yield break;
        if (compareMode)
        {
            foreach (var line in CompareResultLines()) yield return line;
            yield break;
        }
        yield return (L.N("Raw Accel profile"), profile?.Name ?? "—");
        yield return (L.N("DPI"), dpi.ToString(Inv));
        yield return (L.N("Profile mode"), profile?.Combined == true ? "Combined" : "By Component");
        yield return (L.N("Aiming style"), RawAccelSfBaseSensRange.StyleName(style));
        yield return (L.N("Usable mousepad width"), range.PadCm > 0 ? $"{range.PadCm} cm" : L.N("not set"));
        yield return (L.N("Allowed Base Sens range"), $"{range.MinBaseSens:0.000}–{range.MaxBaseSens:0.000}");
        yield return (L.N("Best observed Base Sens"), S3(BestObservedBaseSens));
        yield return (L.N("Near-best tested range"), PerformanceRangeText());
        yield return (L.N("All tested Base Sens values"), TestedValuesText());
        yield return (L.N("Near-best candidates"), CompetitiveValuesText());
        yield return (L.N("Search centre"), S3(recommendedBaseSens));
        yield return (L.N("Starting Base Sens"), S3(currentBaseSens));
        yield return (L.N("Change from starting Base Sens"), $"{recChangePct:+0.0;-0.0}%");
        yield return (L.N("Confidence"), confidence);
        yield return (L.N("Flicks"), flickBest is { } fb ? S3(fb.Stage.Sens[fb.Cond]) : L.N("no clear winner"));
        if (cfg.Micro)
            yield return (L.N("Micro-adjustments"), microBest is { } mb ? S3(mb.Stage.Sens[mb.Cond]) : L.N("no clear winner"));
        yield return (L.N("Search steps"), stages.Count(s => !s.Confirm).ToString(Inv));
        yield return (L.N("Final confirmation"), confirmed ? L.F($"t={confirmT:+0.00;-0.00}σ") : L.N("not required"));
        yield return (L.N("Raw Accel telemetry"), telemetryFile == null ? L.N("save failed") : Path.GetFileName(telemetryFile));
    }

    public override IEnumerable<(string Label, Action Act)> ResultButtons()
    {
        if (phase != Phase.Summary || aborted) yield break;
        if (compareMode)
        {
            foreach (var button in CompareUseButtons()) yield return button;
            yield break;
        }
        float recommendation = BestObservedBaseSens;
        yield return (L.F($"Try {S3(recommendation)} as Raw Accel Base Sens"), () =>
        {
            Main.I.Settings.RawAccelBaseSens = recommendation;
            Main.I.Settings.Save();
        });
    }
}

using System.Globalization;
using Godot;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.UI;

namespace ValTrainer.Modes;

/// <summary>
/// First independent Raw Accel Sens Finder experiment. It imports an official Synchronous profile and blind-compares
/// two Raw-Accel-specific Base Sens values using a repeatable tracking task. Normal Sens Finder is not reused or changed.
/// The current build records applied game input; hardware HID movement will be added when the capture bridge is verified.
/// </summary>
public sealed partial class RawAccelSensFinderMode : TrainingMode
{
    enum Phase { Intro, Rest, TrackReady, Track, Summary }

    const float TrackSeconds = 8f;
    const float RestSeconds = 1.25f;
    const float ReadySeconds = 0.75f;
    const int Blocks = 8;
    const float CandidateRatio = 1.20f;
    const float TrackDistance = SensFinderConfig.TrackDist;
    const int WindowSeconds = 1;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly int[] BlockOrder = { 0, 1, 1, 0, 1, 0, 0, 1 };

    Phase phase;
    float phaseT;
    bool done;
    bool prevHeld, prevImportKey, prevProfileKey, prevConfirmKey, prevStartKey;
    bool profileConfirmedManually;
    ulong lastRealUsec;
    int blockTelemetryStart;
    string notice = "";
    float noticeUntil;

    IReadOnlyList<RawAccelSyncProfile> profiles = Array.Empty<RawAccelSyncProfile>();
    int profileIndex;
    RawAccelSyncProfile? profile;
    FileDialog? profileDialog;

    Random rng = null!;
    int seed;
    SfStrafeScript trackScript = null!;
    Target trackTarget = null!;
    int blockIndex;
    int[] conditionToCandidate = { 0, 1 };
    float[] candidateSens = new float[2];
    List<double>[] windowScores = { new(), new() };
    float blockTime, blockOn, blockErrorSum, blockRadiusSum;
    readonly List<double> blockWindowScores = new();
    float windowTime, windowOn, windowErrorSum, windowRadiusSum;
    RawAccelSessionTelemetry? capture;
    RawAccelComparisonResult? comparison;
    float suggestedBaseSens;
    float currentBaseSens;
    float sensA, sensB;
    string? telemetryFile;

    public override string Key => "rawaccel_sensfinder";
    public override string Name => L.N("Sens Finder with Raw Accel");
    public override string Description => L.N("A separate sensitivity comparison for an imported external Raw Accel Synchronous profile. Tests Base Sens without changing the normal Sens Finder.");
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

    public override AimFocus? Focus => phase == Phase.Track && trackTarget != null
        ? new AimFocus(IdOf(trackTarget), trackTarget.GlobalPosition, trackTarget.Radius)
        : null;

    protected override void Setup()
    {
        profiles = RawAccelProfileStore.Load();
        SelectSavedProfile();
        profileConfirmedManually = false;
        rng = new Random(System.Environment.TickCount);
        seed = rng.Next();
        trackScript = new SfStrafeScript(Tier, TrackSeconds, seed);

        float configured = Main.I.Settings.RawAccelBaseSens;
        currentBaseSens = configured >= SensInput.Min && configured <= SensInput.Max
            ? configured
            : Main.I.Sens;
        if (!(currentBaseSens >= SensInput.Min && currentBaseSens <= SensInput.Max))
            currentBaseSens = 0.4f;

        BuildCapture();
        trackTarget = G.SpawnTarget(Difficulty.TrackRadius(Tier));
        trackTarget.Position = new Vector3(0, PlayerView.EyeHeight, -TrackDistance);
        trackTarget.Visible = true;
        trackTarget.SetHot(false);

        phase = Phase.Intro;
        phaseT = 0;
        lastRealUsec = Time.GetTicksUsec();
        G.TrialSens = currentBaseSens;
        Event("rawaccel_profile_state", profiles.Count, profile == null ? 0 : 1);
        GD.Print($"[rawaccel-sf] ready base={currentBaseSens:0.000} profiles={profiles.Count} selected={profile?.Name ?? "none"}");
    }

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
        if (profileDialog != null && IsInstanceValid(profileDialog)) return;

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
                Event("rawaccel_profile_imported", profiles.Count, profileIndex);
            }
            else Notice(L.F($"Import failed: {message}"));
        };
        dialog.Canceled += () => CloseProfileDialog(dialog);
        dialog.PopupCenteredRatio(0.72f);
    }

    void CloseProfileDialog(FileDialog dialog)
    {
        if (IsInstanceValid(dialog)) dialog.QueueFree();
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
            Math.Max(1, Main.I.Settings.Dpi));
        if (capture != null)
        {
            capture.ProfileManuallyConfirmed = profileConfirmedManually;
            capture.ProfileSelectionStatus = profileConfirmedManually
                ? "The user manually confirmed the selected profile in the Raw Accel application; the active kernel-driver state is not programmatically verified."
                : "Not manually confirmed. The active kernel-driver profile is not programmatically verified.";
        }
    }

    public override void Update(float dt)
    {
        bool held = G.TriggerHeld;
        bool pressed = G.FirePressed || (held && !prevHeld);
        prevHeld = held;

        bool importDown = Input.IsKeyPressed(Key.I);
        bool profileDown = Input.IsKeyPressed(Key.P);
        bool confirmDown = Input.IsKeyPressed(Key.C);
        bool startDown = Input.IsKeyPressed(Key.Enter) || Input.IsKeyPressed(Key.KpEnter) || Input.IsKeyPressed(Key.Space);
        bool importEdge = importDown && !prevImportKey;
        bool profileEdge = profileDown && !prevProfileKey;
        bool confirmEdge = confirmDown && !prevConfirmKey;
        bool startEdge = startDown && !prevStartKey;
        prevImportKey = importDown;
        prevProfileKey = profileDown;
        prevConfirmKey = confirmDown;
        prevStartKey = startDown;

        ulong nowUsec = Time.GetTicksUsec();
        float realGap = (nowUsec - lastRealUsec) / 1e6f;
        lastRealUsec = nowUsec;
        if (phase is Phase.TrackReady or Phase.Track && realGap > dt + 0.75f)
        {
            Notice(L.N("Tracking block restarted after the pause"));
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
                else if ((startEdge || pressed) && phaseT > 0.25f) BeginComparison();
                break;

            case Phase.Rest:
                if (phaseT >= RestSeconds)
                {
                    phase = Phase.TrackReady;
                    phaseT = 0;
                    G.Sound("tick", 0.2f, 1f);
                }
                break;

            case Phase.TrackReady:
                if (phaseT >= ReadySeconds)
                {
                    phase = Phase.Track;
                    phaseT = 0;
                }
                break;

            case Phase.Track:
                TrackFrame(dt);
                if (phaseT >= TrackSeconds) EndBlock();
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

    void BeginComparison()
    {
        if (profile == null)
        {
            Notice(L.N("Import a Raw Accel Synchronous profile first. Press I to choose settings.json."));
            G.Sound("fail", 0.4f);
            return;
        }
        if (!profileConfirmedManually)
        {
            Notice(L.N("Verify the selected profile in the Raw Accel app, then press C to confirm it."));
            G.Sound("fail", 0.4f);
            return;
        }

        float halfStep = MathF.Sqrt(CandidateRatio);
        float lower = MathF.Round(Math.Clamp(currentBaseSens / halfStep, SensInput.Min, SensInput.Max) * 1000f) / 1000f;
        float upper = MathF.Round(Math.Clamp(currentBaseSens * halfStep, SensInput.Min, SensInput.Max) * 1000f) / 1000f;
        if (upper - lower < 0.0005f)
        {
            Notice(L.N("Your Base Sens is at the allowed limit; there is no useful comparison range."));
            return;
        }

        // Equal multiplicative steps around the starting Base Sens: geometric midpoint(lower, upper) ~= current.
        candidateSens[0] = lower;
        candidateSens[1] = upper;
        if (rng.Next(2) == 1) conditionToCandidate = new[] { 1, 0 };
        else conditionToCandidate = new[] { 0, 1 };

        sensA = candidateSens[conditionToCandidate[0]];
        sensB = candidateSens[conditionToCandidate[1]];
        windowScores[0].Clear();
        windowScores[1].Clear();
        blockIndex = 0;
        BuildCapture();
        G.Sound("head", 0.65f);
        GD.Print($"[rawaccel-sf] begin profile={profile.Name} sensA={sensA:0.000} sensB={sensB:0.000} order={string.Join(",", BlockOrder)}");
        StartRest(0);
    }

    int Condition => BlockOrder[Math.Clamp(blockIndex, 0, Blocks - 1)];
    float ActiveSens => candidateSens[conditionToCandidate[Condition]];
    bool Mirrored => blockIndex % 2 == 1;

    void StartRest(int index)
    {
        blockIndex = index;
        G.TrialSens = ActiveSens;
        G.Respawn(Vector3.Zero, 0f);
        PlaceTrack(0f);
        trackTarget.SetHot(false);
        blockTime = blockOn = blockErrorSum = blockRadiusSum = 0;
        blockWindowScores.Clear();
        blockTelemetryStart = capture?.AppliedMovement.Count ?? 0;
        windowTime = windowOn = windowErrorSum = windowRadiusSum = 0;
        phase = Phase.Rest;
        phaseT = 0;
        Event("rawaccel_sens_block", ActiveSens, Condition);
    }

    void RestartInterruptedBlock()
    {
        if (capture != null && capture.AppliedMovement.Count > blockTelemetryStart)
            capture.AppliedMovement.RemoveRange(blockTelemetryStart, capture.AppliedMovement.Count - blockTelemetryStart);
        StartRest(blockIndex);
    }

    void PlaceTrack(float t)
    {
        var (x, crouch) = trackScript.At(t);
        if (Mirrored) x = -x;
        trackTarget.Position = new Vector3(x,
            PlayerView.EyeHeight - (crouch ? 0.5f : 0f),
            -TrackDistance);
    }

    void TrackFrame(float dt)
    {
        PlaceTrack(phaseT);
        Vector3 toTarget = trackTarget.GlobalPosition - G.View.Eye;
        float distance = Math.Max(0.1f, toTarget.Length());
        float radiusDeg = Mathf.RadToDeg(Mathf.Atan2(trackTarget.Radius, distance));
        float error = G.View.AngleTo(trackTarget.GlobalPosition);
        bool on = float.IsFinite(trackTarget.Ray(G.View.Eye, G.View.Forward));
        trackTarget.SetHot(on);

        blockTime += dt;
        if (on) blockOn += dt;
        blockErrorSum += error * dt;
        blockRadiusSum += radiusDeg * dt;

        windowTime += dt;
        if (on) windowOn += dt;
        windowErrorSum += error * dt;
        windowRadiusSum += radiusDeg * dt;
        if (windowTime >= WindowSeconds) FinishWindow();

        if (capture != null)
        {
            float yaw = Mathf.RadToDeg(Mathf.Atan2(toTarget.X, -toTarget.Z));
            float pitch = Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(toTarget.Y / distance, -1f, 1f)));
            capture.AppliedMovement.Add(new RawAccelAppliedSample
            {
                T = Now,
                AppliedDx = G.AppliedMouseDelta.X,
                AppliedDy = G.AppliedMouseDelta.Y,
                ViewYaw = G.View.ViewYaw,
                ViewPitch = G.View.ViewPitch,
                FocusYaw = Mathf.Wrap(yaw - G.View.ViewYaw, -180f, 180f),
                FocusPitch = pitch - G.View.ViewPitch,
                FocusRadiusDeg = radiusDeg,
                TargetErrorDeg = error,
                OnTarget = on,
            });
        }
    }

    void FinishWindow()
    {
        if (windowTime < 0.25f) return;
        double onRatio = Math.Clamp(windowOn / windowTime, 0.02f, 0.98f);
        double meanError = windowErrorSum / windowTime;
        double meanRadius = Math.Max(0.05, windowRadiusSum / windowTime);
        double score = SfStats.Logit(onRatio) - 0.15 * (meanError / meanRadius);
        blockWindowScores.Add(score);
        windowTime = windowOn = windowErrorSum = windowRadiusSum = 0;
    }

    void EndBlock()
    {
        FinishWindow();
        trackTarget.SetHot(false);
        float onPct = blockTime > 0 ? 100f * blockOn / blockTime : 0;
        float meanError = blockTime > 0 ? blockErrorSum / blockTime : 0;
        int condition = Condition;
        float testedSens = ActiveSens;
        double blockScore = blockWindowScores.Count > 0 ? blockWindowScores.Average() : 0;
        // Treat each 8-second block as one observation. Adjacent 1-second windows are temporally correlated
        // and must not inflate the apparent sample count or confidence.
        windowScores[condition].Add(blockScore);
        if (capture != null)
        {
            capture.Blocks.Add(new RawAccelBlockResult
            {
                BlockIndex = blockIndex + 1,
                BlindLabel = condition == 0 ? "A" : "B",
                BaseSens = testedSens,
                TrackingOnPercent = onPct,
                MeanErrorDeg = meanError,
                Score = blockScore,
                Mirrored = Mirrored,
            });
        }
        GD.Print($"[rawaccel-sf] block={blockIndex + 1}/{Blocks} label={(condition == 0 ? "A" : "B")} sens={testedSens:0.000} on={onPct:0.0}% err={meanError:0.00}°");
        if (blockIndex + 1 < Blocks) StartRest(blockIndex + 1);
        else CompleteComparison();
    }

    void CompleteComparison()
    {
        G.TrialSens = null;
        var (difference, standardError) = SfStats.Welch(windowScores[0], windowScores[1]);
        double t = standardError > 1e-9 ? difference / standardError : 0;
        if (!double.IsFinite(t)) t = 0;
        var (winner, strength) = SfStats.CompareVerdict(t);

        // A clear win recommends the tested condition. Otherwise the geometric midpoint is a conservative next Base Sens.
        float suggested = strength == 2
            ? (winner == 0 ? sensA : sensB)
            : SfStats.Midpoint(sensA, sensB);
        suggestedBaseSens = Math.Clamp(suggested, SensInput.Min, SensInput.Max);

        comparison = new RawAccelComparisonResult
        {
            SensA = sensA,
            SensB = sensB,
            SuggestedBaseSens = suggestedBaseSens,
            Winner = winner,
            Strength = strength,
            TStatistic = t,
            Difference = difference,
            StandardError = standardError,
        };
        if (capture != null) capture.Comparison = comparison;
        telemetryFile = capture?.Save();

        phase = Phase.Summary;
        phaseT = 0;
        G.Sound(strength == 2 ? "win" : "tick", 0.55f);
        GD.Print($"[rawaccel-sf] result t={t:+0.00;-0.00} winner={winner} strength={strength} suggested={suggestedBaseSens:0.000} telemetry={telemetryFile ?? "save-failed"}");
    }

    void Notice(string text)
    {
        notice = text;
        noticeUntil = Now + 5f;
    }

    public override IEnumerable<string> HudLines()
    {
        if (phase is Phase.Intro or Phase.Summary) yield break;
        yield return L.F($"Synchronous · block {blockIndex + 1} / {Blocks}");
        yield return L.F($"Setting {(Condition == 0 ? "A" : "B")}");
        if (phase == Phase.Rest) yield return L.N("Next tracking block");
        else if (phase == Phase.TrackReady) yield return L.N("Prepare to track");
        else yield return L.F($"Tracking · {Mathf.Max(0, TrackSeconds - phaseT):0} s");
    }

    public override string? Prompt => phase switch
    {
        Phase.Intro when profile == null => L.N("Import a Raw Accel Synchronous settings.json · press I"),
        Phase.Intro when !profileConfirmedManually => L.N("Check the active profile in Raw Accel and press C to confirm it"),
        Phase.Intro => L.N("Press Enter or click to compare two Base Sens values"),
        Phase.TrackReady => L.N("Track the moving target as smoothly as possible"),
        Phase.Track => L.N("Keep your crosshair on the target"),
        _ => null,
    };

    public override void Draw2D(CanvasItem c, Vector2 size)
    {
        float k = UiTheme.S(size);
        if (phase == Phase.Intro) DrawIntro(c, size, k);
        else if (phase == Phase.Summary) DrawSummary(c, size, k);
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
                L.F($"Starting Base Sens {currentBaseSens:0.000} · test range {Math.Clamp(currentBaseSens / MathF.Sqrt(CandidateRatio), SensInput.Min, SensInput.Max):0.000}–{Math.Clamp(currentBaseSens * MathF.Sqrt(CandidateRatio), SensInput.Min, SensInput.Max):0.000} · ValTrainer DPI {Main.I.Settings.Dpi}"),
                x, y, UiTheme.Fs(16, k), UiTheme.Good, right - x);
            y += 32 * k;

            Gfx.TextFit(c, UiTheme.Body,
                L.N("Curve X-axis is a multiple of Sync Speed, not absolute IPS. The official JSON omits the hidden minimum-speed floor; this analysis assumes the default floor is zero."),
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
                L.N("First experiment: 8 blind tracking blocks compare two Base Sens values. The normal Sens Finder and its settings remain independent."),
                x, y, UiTheme.Fs(15, k), UiTheme.Dim, right - x);
            y += 28 * k;
            Gfx.Text(c, UiTheme.HudWide, "I · IMPORT   P · CHANGE PROFILE   C · CONFIRM   ENTER / CLICK · START", x, y, UiTheme.Fs(14, k), UiTheme.Accent);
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
        float pw = Mathf.Min(size.X - 40 * k, 1160 * k), ph = Mathf.Min(size.Y - 40 * k, 560 * k);
        var r = new Rect2((size.X - pw) / 2, (size.Y - ph) / 2, pw, ph);
        Gfx.Plate(c, r, 22 * k, new Color(0.055f, 0.085f, 0.12f, 0.98f), new Color(UiTheme.Text, 0.16f));
        c.DrawRect(new Rect2(r.Position, new Vector2(70 * k, 3 * k)), UiTheme.Teal);
        float x = r.Position.X + 40 * k, right = r.End.X - 40 * k, y = r.Position.Y + 62 * k;
        Gfx.Text(c, UiTheme.Display, "RAW ACCEL · TRACKING RESULT", x, y, UiTheme.Fs(32, k), UiTheme.Text);
        y += 54 * k;
        if (comparison == null) return;
        string verdict = comparison.Strength == 2
            ? L.F($"CLEAR WIN · {S3(comparison.Winner == 0 ? sensA : sensB)}")
            : comparison.Strength == 1
                ? L.F($"SLIGHT EDGE · {S3(comparison.Winner == 0 ? sensA : sensB)}")
                : L.N("NO CLEAR DIFFERENCE");
        Color vc = comparison.Strength == 2 ? UiTheme.Good : comparison.Strength == 1 ? UiTheme.Warn : UiTheme.Text;
        Gfx.TextFit(c, UiTheme.Display, verdict, x, y, UiTheme.Fs(34, k), vc, right - x);
        y += 52 * k;
        string confidence = SfStats.CompareConfidence(comparison.TStatistic);
        if (confidence.Length == 0) confidence = "none";
        Gfx.TextFit(c, UiTheme.Body,
            L.F($"A {S3(sensA)} · B {S3(sensB)} · t = {comparison.TStatistic:+0.00;-0.00}σ · confidence {confidence}"),
            x, y, UiTheme.Fs(18, k), UiTheme.Dim, right - x);
        y += 48 * k;
        Gfx.Text(c, UiTheme.HudWide, "SUGGESTED NEXT RAW ACCEL BASE SENS", x, y, UiTheme.Fs(14, k), UiTheme.Teal);
        y += 58 * k;
        Gfx.Text(c, UiTheme.Display, S3(suggestedBaseSens), x, y, UiTheme.Fs(64, k), UiTheme.Text);
        y += 70 * k;
        Gfx.TextFit(c, UiTheme.Body,
            L.N("This is the next Raw Accel Base Sens to try. It does not change VALORANT sens or the normal Sens Finder."),
            x, y, UiTheme.Fs(17, k), UiTheme.Dim, right - x);
        y += 40 * k;
        string file = telemetryFile == null ? L.N("Telemetry save failed") : L.F($"Telemetry · {Path.GetFileName(telemetryFile)}");
        Gfx.TextFit(c, UiTheme.Body, file, x, y, UiTheme.Fs(13, k), telemetryFile == null ? UiTheme.Warn : UiTheme.Faint, right - x);
        if (phaseT > 3f)
            Gfx.TextC(c, UiTheme.HudWide, "ENTER / CLICK TO CONTINUE", r.GetCenter().X, r.End.Y - 25 * k,
                UiTheme.Fs(15, k), UiTheme.Accent);
    }

    static string S3(float v) => v.ToString("0.000", Inv);

    public override IEnumerable<(string Label, string Value)> ResultLines()
    {
        if (phase != Phase.Summary || comparison == null) yield break;
        yield return (L.N("Raw Accel profile"), profile?.Name ?? "—");
        yield return (L.N("Sens A"), S3(sensA));
        yield return (L.N("Sens B"), S3(sensB));
        yield return (L.N("Comparison"), comparison.Strength == 2
            ? L.F($"clear winner: {(comparison.Winner == 0 ? "A" : "B")}")
            : comparison.Strength == 1
                ? L.F($"slight edge: {(comparison.Winner == 0 ? "A" : "B")}")
                : L.N("no clear difference"));
        yield return (L.N("Confidence"), SfStats.CompareConfidence(comparison.TStatistic) is { Length: > 0 } conf ? conf : L.N("none"));
        yield return (L.N("Next Base Sens to try"), S3(suggestedBaseSens));
        yield return (L.N("Raw Accel telemetry"), telemetryFile == null ? L.N("save failed") : Path.GetFileName(telemetryFile));
    }

    public override IEnumerable<(string Label, Action Act)> ResultButtons()
    {
        if (phase != Phase.Summary || comparison == null) yield break;
        float recommendation = suggestedBaseSens;
        yield return (L.F($"Use {S3(recommendation)} as Raw Accel Base Sens"), () =>
        {
            Main.I.Settings.RawAccelBaseSens = recommendation;
            Main.I.Settings.Save();
        });
    }
}

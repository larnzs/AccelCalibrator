using System.Globalization;
using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.UI;

/// <summary>Rewind drawing: the player's view (clipped child control) and the side panel with its three charts.</summary>
public partial class RewindScreen
{
    const float TrailSec = 0.5f, ShotFadeSec = 1.2f;

    // =====================================================================================
    // frames
    // =====================================================================================

    /// <summary>Index of the last frame at or before <paramref name="time"/> (0 if none).</summary>
    int FrameIndex(float time)
    {
        var f = run.Frames;
        int lo = 0, hi = f.Count - 1, best = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (f[mid].T <= time) { best = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return best;
    }

    /// <summary>The target relative to the crosshair at <paramref name="time"/>, interpolated between frames.</summary>
    (int Id, float Yaw, float Pitch, float R) FocusAt(float time)
    {
        var f = run.Frames;
        if (f.Count == 0) return (0, 0, 0, 0);
        int i = FrameIndex(time);
        var a = f[i];
        if (a.FocusId != 0 && i + 1 < f.Count && f[i + 1].FocusId == a.FocusId && f[i + 1].T > a.T)
        {
            var b = f[i + 1];
            float u = Mathf.Clamp((time - a.T) / (b.T - a.T), 0, 1);
            return (a.FocusId, Mathf.Lerp(a.FocusYaw, b.FocusYaw, u), Mathf.Lerp(a.FocusPitch, b.FocusPitch, u), Mathf.Lerp(a.FocusRadius, b.FocusRadius, u));
        }
        return (a.FocusId, a.FocusYaw, a.FocusPitch, a.FocusRadius);
    }

    // =====================================================================================
    // the player's view
    // =====================================================================================

    float focal;
    Vector2 centre;

    /// <summary>Screen position of a direction (deg from the crosshair, + = right / up); null when behind the player.</summary>
    Vector2? P(float yawDeg, float pitchDeg)
    {
        float y = Mathf.DegToRad(yawDeg), p = Mathf.DegToRad(pitchDeg);
        float dx = Mathf.Sin(y) * Mathf.Cos(p), dy = Mathf.Sin(p), dz = Mathf.Cos(y) * Mathf.Cos(p);
        if (dz < 0.03f) return null;
        return centre + new Vector2(focal * dx / dz, -focal * dy / dz);
    }

    float Px(float deg) => focal * Mathf.Tan(Mathf.DegToRad(Mathf.Clamp(deg, 0, 80)));

    void PaintEye()
    {
        var sz = eye.Size;
        if (sz.X < 4 || sz.Y < 4) return;
        centre = sz / 2;
        float hfov = run.HFov > 1 && run.HFov < 170 ? run.HFov : PlayerView.HipHFov;
        focal = sz.X / 2 / Mathf.Tan(Mathf.DegToRad(hfov / 2)) * zoom;
        var bounds = new Rect2(Vector2.Zero, sz);
        Gfx.VGradient(eye, bounds, new Color(0.06f, 0.09f, 0.12f), new Color(0.035f, 0.055f, 0.075f));
        float gridDeg = Grid(sz);

        var f = run.Frames;
        int fs = UiTheme.Fs(14, k), cs = UiTheme.Fs(12, k);
        if (f.Count == 0)
        {
            Gfx.TextC(eye, UiTheme.HudWide, "NO FRAMES RECORDED", centre.X, centre.Y - 40 * k, cs, UiTheme.Dim);
            Crosshair(sz);
            return;
        }
        var cur = FocusAt(t);
        var enemy = Main.I?.EnemyColor ?? UiTheme.EnemyColors[0];

        // a target that just left: shown faded for up to 2 s
        float fade = 1f;
        var shown = cur;
        if (cur.Id == 0)
        {
            shown = (0, 0, 0, 0);
            for (int j = FrameIndex(t); j >= 0 && f[j].T > t - 2f; j--)
                if (f[j].FocusId != 0) { shown = (f[j].FocusId, f[j].FocusYaw, f[j].FocusPitch, f[j].FocusRadius); fade = 0.28f; break; }
        }

        // trail: the target's path relative to the crosshair over the last half second (flicks, overshoots, corrections)
        if (shown.Id != 0)
        {
            float tEnd = cur.Id != 0 ? t : FrameTimeOfLast(shown.Id, t);
            int j0 = FrameIndex(tEnd - TrailSec), j1 = FrameIndex(tEnd);
            int stepN = Math.Max(1, (j1 - j0) / 160);
            Vector2? prev = null;
            for (int j = j0; j <= j1; j += stepN)
            {
                var fr = f[j];
                if (fr.FocusId != shown.Id) { prev = null; continue; }
                var p = P(fr.FocusYaw, fr.FocusPitch);
                if (p is { } pp && prev is { } pv)
                {
                    float age = Mathf.Clamp((tEnd - fr.T) / TrailSec, 0, 1);
                    float a = (1 - age) * 0.85f * fade;
                    eye.DrawLine(pv, pp, new Color(enemy.Lightened(0.35f), a), Mathf.Max(1.5f, (1.2f + 2.2f * (1 - age)) * k), true);
                }
                prev = p;
            }
            if (cur.Id != 0 && P(cur.Yaw, cur.Pitch) is { } cp && prev is { } last) eye.DrawLine(last, cp, new Color(enemy.Lightened(0.35f), 0.85f), Mathf.Max(1.5f, 3.4f * k), true);
        }

        // the target
        bool onScreen = false;
        if (shown.Id != 0 && P(shown.Yaw, shown.Pitch) is { } tp && bounds.Grow(-4).HasPoint(tp))
        {
            onScreen = true;
            float r = Mathf.Max(2.5f, Px(shown.R));
            bool on = cur.Id != 0 && Mathf.Sqrt(cur.Yaw * cur.Yaw + cur.Pitch * cur.Pitch) <= cur.R;
            eye.DrawCircle(tp, r, new Color(enemy, 0.85f * fade));
            eye.DrawArc(tp, r, 0, Mathf.Tau, 48, new Color(on ? UiTheme.Good : Colors.White, (on ? 0.95f : 0.55f) * fade), Mathf.Max(1, (on ? 2.2f : 1.2f) * k), true);
            if (r < 9 * k) eye.DrawArc(tp, r + 7 * k, 0, Mathf.Tau, 32, new Color(enemy, 0.45f * fade), Mathf.Max(1, 1 * k), true); // tiny targets: a halo to find them
        }
        else if (shown.Id != 0 && fade >= 1f) EdgeArrow(bounds, shown.Yaw, shown.Pitch, enemy);

        // bullets: appear at their time, stuck to the target they were fired at, fading out
        int si = FirstShotAfter(t - ShotFadeSec);
        for (int i = si; i < run.Shots.Count && run.Shots[i].T <= t; i++)
        {
            var s = run.Shots[i];
            float age = t - s.T;
            Vector2? pos;
            if (s.FocusId != 0 && s.FocusId == cur.Id) pos = P(cur.Yaw + s.ErrYaw, cur.Pitch + s.ErrPitch);
            else if (s.FocusId != 0)
            {
                var at = FocusAt(s.T);
                pos = at.Id == s.FocusId ? P(at.Yaw + s.ErrYaw, at.Pitch + s.ErrPitch) : centre;
            }
            else pos = centre;
            if (pos is not { } bp || !bounds.HasPoint(bp)) continue;
            ShotDot(eye, bp, s, age);
        }

        Crosshair(sz);

        // captions
        CaptionPlate(new Vector2(12 * k, 12 * k), L.T(zoom == 1 ? "PLAYER'S VIEW · 1×" : "CLOSE-UP · 4×"), UiTheme.Text, cs);
        Gfx.TextR(eye, UiTheme.HudWide, L.F($"{hfov:0}° FOV"), sz.X - 14 * k, 12 * k + cs + 6 * k, cs, UiTheme.Faint);
        Gfx.TextR(eye, UiTheme.HudWide, gridDeg < 1 ? L.F($"GRID {gridDeg:0.0}°") : L.F($"GRID {gridDeg:0}°"), sz.X - 14 * k, sz.Y - 14 * k, cs, UiTheme.Faint);

        var fr0 = f[FrameIndex(t)];
        string status;
        Color sc = UiTheme.Text;
        if (cur.Id != 0)
        {
            float err = Mathf.Sqrt(cur.Yaw * cur.Yaw + cur.Pitch * cur.Pitch);
            if (err <= cur.R) { status = L.T("On the target"); sc = UiTheme.Good; }
            else status = L.F($"Target {err:0.0}° away");
            if (!onScreen) status += " " + L.T("(off screen)");
        }
        else status = L.T(shown.Id != 0 ? "No target — last one shown faded" : "No target");
        float x = 14 * k, y = sz.Y - 14 * k;
        x += Gfx.TextW(UiTheme.Body, status, fs) + 0;
        Gfx.Text(eye, UiTheme.Body, status, 14 * k, y, fs, sc);
        if (fr0.Has(FrameFlags.Firing)) { Gfx.Text(eye, UiTheme.HudWide, "  ·  FIRING", x, y, cs, UiTheme.Accent); x += Gfx.TextW(UiTheme.HudWide, "  ·  FIRING", cs); }
        if (fr0.Speed > 1f) Gfx.Text(eye, UiTheme.HudWide, L.F($"  ·  MOVING {fr0.Speed:0.0} M/S"), x, y, cs, UiTheme.Warn);
        if (cur.Id == 0)
            Gfx.TextC(eye, UiTheme.HudWide, "NO TARGET", centre.X, centre.Y - Mathf.Max(60 * k, sz.Y * 0.18f), UiTheme.Fs(16, k), new Color(UiTheme.Text, 0.55f));
    }

    /// <summary>A bullet: green hit / red miss dot (white ring = headshot), popping in and fading out over <see cref="ShotFadeSec"/>.</summary>
    void ShotDot(CanvasItem ci, Vector2 bp, ShotSample s, float age)
    {
        float a = 1 - age / ShotFadeSec;
        var c = s.Hit ? RewindData.HitColor : RewindData.MissColor;
        float r = (zoom > 1 ? 5.5f : 4.5f) * k;
        ci.DrawCircle(bp, r + 1.5f * k, new Color(0, 0, 0, 0.6f * a));
        ci.DrawCircle(bp, r, new Color(c, a));
        if (s.Zone == 0) ci.DrawArc(bp, r + 3 * k, 0, Mathf.Tau, 20, new Color(Colors.White, a), Mathf.Max(1, 1.4f * k), true); // headshot
        if (age < 0.15f) ci.DrawArc(bp, r + age * 120 * k, 0, Mathf.Tau, 24, new Color(c, (0.15f - age) / 0.15f), Mathf.Max(1, 2 * k), true);
    }

    float FrameTimeOfLast(int id, float before)
    {
        var f = run.Frames;
        for (int j = FrameIndex(before); j >= 0; j--) if (f[j].FocusId == id) return f[j].T;
        return before;
    }

    int FirstShotAfter(float time)
    {
        var s = run.Shots;
        int lo = 0, hi = s.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (s[mid].T < time) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>Degree grid (spacing picked to stay readable at this zoom); returns the spacing.</summary>
    float Grid(Vector2 sz)
    {
        float step = 20f;
        foreach (var s in new[] { 0.5f, 1f, 2f, 5f, 10f, 20f })
            if (Px(s) >= 46 * k) { step = s; break; }
        var minor = new Color(1, 1, 1, 0.04f);
        var axis = new Color(1, 1, 1, 0.1f);
        for (int n = 0; n * step < 80; n++)
        {
            float d = Px(n * step);
            if (d > sz.X / 2 && d > sz.Y / 2) break;
            var c = n == 0 ? axis : minor;
            if (d <= sz.X / 2)
            {
                eye.DrawLine(new Vector2(centre.X + d, 0), new Vector2(centre.X + d, sz.Y), c, 1f);
                if (n > 0) eye.DrawLine(new Vector2(centre.X - d, 0), new Vector2(centre.X - d, sz.Y), c, 1f);
            }
            if (d <= sz.Y / 2)
            {
                eye.DrawLine(new Vector2(0, centre.Y - d), new Vector2(sz.X, centre.Y - d), c, 1f);
                if (n > 0) eye.DrawLine(new Vector2(0, centre.Y + d), new Vector2(sz.X, centre.Y + d), c, 1f);
            }
        }
        return step;
    }

    void Crosshair(Vector2 sz) => Crosshair(eye, sz, CrosshairView.Mode.Primary);

    /// <summary>The player's crosshair (their profile, magnified with the view's zoom) at the centre of a <paramref name="sz"/> canvas.</summary>
    void Crosshair(CanvasItem ci, Vector2 sz, CrosshairView.Mode mode)
    {
        var c0 = (sz / 2).Floor();
        float ck = Mathf.Max(1f, sz.Y / 1080f * zoom);
        try
        {
            var style = Valorant.CrosshairCode.Effective.StyleFor(mode);
            if (!style.Hide) CrosshairView.DrawStyle(ci, style, c0, ck);
            return;
        }
        catch { /* no profile: fall back to a plain cross */ }
        float l = 6 * ck, g = 3 * ck, w = Mathf.Max(1, 2 * ck / 2) * 1;
        var c = new Color(0.4f, 1f, 0.6f);
        ci.DrawRect(new Rect2(c0.X + g, c0.Y - w / 2, l, w), c);
        ci.DrawRect(new Rect2(c0.X - g - l, c0.Y - w / 2, l, w), c);
        ci.DrawRect(new Rect2(c0.X - w / 2, c0.Y + g, w, l), c);
        ci.DrawRect(new Rect2(c0.X - w / 2, c0.Y - g - l, w, l), c);
    }

    void EdgeArrow(Rect2 bounds, float yaw, float pitch, Color c) => EdgeArrow(eye, bounds, yaw, pitch, c);

    /// <summary>Off-screen target: an arrow on the edge pointing at it, with its distance.</summary>
    void EdgeArrow(CanvasItem ci, Rect2 bounds, float yaw, float pitch, Color c)
    {
        var dir = new Vector2(yaw, -pitch);
        if (dir.LengthSquared() < 1e-6f) return;
        dir = dir.Normalized();
        var inner = bounds.Grow(-30 * k);
        float sx = dir.X != 0 ? (inner.Size.X / 2) / Mathf.Abs(dir.X) : float.MaxValue;
        float sy = dir.Y != 0 ? (inner.Size.Y / 2) / Mathf.Abs(dir.Y) : float.MaxValue;
        var p = centre + dir * Mathf.Min(sx, sy);
        var n = new Vector2(-dir.Y, dir.X);
        float s = 12 * k;
        Span<Vector2> tri = stackalloc Vector2[3];
        tri[0] = p + dir * s; tri[1] = p - dir * s * 0.6f + n * s * 0.8f; tri[2] = p - dir * s * 0.6f - n * s * 0.8f;
        ci.FillPoly(tri, c);
        int fs = UiTheme.Fs(13, k);
        string d = $"{Mathf.Sqrt(yaw * yaw + pitch * pitch):0}°";
        var lp = p - dir * 26 * k;
        Gfx.TextC(ci, UiTheme.HudWide, d, lp.X, Gfx.Mid(lp.Y, fs), fs, UiTheme.Text);
    }

    void CaptionPlate(Vector2 pos, string text, Color c, int fs) => CaptionPlate(eye, pos, text, c, fs);

    /// <summary>A small dark plate with a coloured bar and one line of text (shortened to <paramref name="maxW"/>); returns its rect.</summary>
    Rect2 CaptionPlate(CanvasItem ci, Vector2 pos, string text, Color c, int fs, Color? bar = null, float maxW = float.MaxValue)
    {
        float w = Mathf.Min(Gfx.TextW(UiTheme.HudWide, text, fs) + 18 * k, maxW);
        var r = new Rect2(pos, new Vector2(w, fs + 12 * k));
        ci.DrawRect(r, new Color(0.02f, 0.035f, 0.05f, 0.8f));
        ci.DrawRect(new Rect2(r.Position, new Vector2(3 * k, r.Size.Y)), bar ?? UiTheme.Accent);
        Gfx.TextFit(ci, UiTheme.HudWide, text, r.Position.X + 10 * k, Gfx.Mid(r.GetCenter().Y, fs), fs, c, r.Size.X - 14 * k);
        return r;
    }

    // =====================================================================================
    // side panel
    // =====================================================================================

    /// <summary>The engagement at the playhead (or the focused moment's), with its index in the insights' trials.</summary>
    (TrialInfo? T, int I) CurrentTrial()
    {
        if (ins == null || ins.Trials.Count == 0) return (null, -1);
        if (mi >= 0 && mi < moments.Count && moments[mi].Trial is int ti && ti >= 0 && ti < ins.Trials.Count)
        {
            var tr = ins.Trials[ti];
            if (tr.T0 <= moments[mi].T1 + 0.5f && tr.TEnd >= moments[mi].T0 - 0.5f) return (tr, ti);
        }
        int best = -1;
        for (int i = 0; i < ins.Trials.Count; i++)
        {
            var tr = ins.Trials[i];
            if (tr.T0 <= t && t <= tr.TEnd + 0.15f && (best < 0 || tr.T0 >= ins.Trials[best].T0)) best = i;
        }
        if (best < 0)
            for (int i = 0; i < ins.Trials.Count; i++)
            {
                var tr = ins.Trials[i];
                if (tr.TEnd < t && t - tr.TEnd < 1f && (best < 0 || tr.TEnd > ins.Trials[best].TEnd)) best = i;
            }
        return best < 0 ? (null, -1) : (ins.Trials[best], best);
    }

    void PaintSide()
    {
        hoverHelpTitle = hoverHelpText = null;
        hoverHelpRect = null;
        var sp = side;
        Gfx.Plate(view, sp, 18 * k, new Color(0.04f, 0.07f, 0.1f, 0.95f), new Color(UiTheme.Text, 0.12f));
        view.DrawRect(new Rect2(sp.Position, new Vector2(48 * k, 3 * k)), UiTheme.Accent);
        var inner = sp.Grow(-22 * k);
        float x = inner.Position.X, w = inner.Size.X, y = inner.Position.Y + 4 * k;
        int cs = UiTheme.Fs(12, k), bs = UiTheme.Fs(15, k);

        var (tr, ti) = CurrentTrial();
        string count = tr == null || ins == null ? "" : tr.Bot ? L.F($"BOT {ti + 1} OF {ins.Trials.Count}") : L.F($"TARGET {ti + 1} OF {ins.Trials.Count}");
        y = Section(L.N("THIS ENGAGEMENT"), count, x, y, w);

        // the moment at the playhead
        if (mi >= 0 && mi < moments.Count)
        {
            var m = moments[mi];
            var mc = RewindData.CodeColor(m.Code);
            string chip = L.Upper(L.T(RewindData.CodeName(m.Code)));
            float cw = Gfx.TextW(UiTheme.HudWide, chip, cs) + 14 * k;
            var cr = new Rect2(x, y, Mathf.Min(cw, w * 0.5f), 22 * k);
            view.DrawRect(cr, new Color(mc, 0.16f));
            view.DrawRect(cr, mc, false, 1f);
            Gfx.TextFit(view, UiTheme.HudWide, chip, cr.Position.X + 7 * k, Gfx.Mid(cr.GetCenter().Y, cs), cs, mc, cr.Size.X - 12 * k);
            int ls = UiTheme.Fs(22, k), lsMin = UiTheme.Fs(16, k);
            float lw = w - cr.Size.X - 10 * k;
            while (ls > lsMin && Gfx.TextW(UiTheme.Display, m.Label, ls) > lw) ls--; // shrink a little before truncating
            Gfx.TextFit(view, UiTheme.Display, m.Label, cr.End.X + 10 * k, Gfx.Mid(cr.GetCenter().Y, ls), ls, UiTheme.Text, lw);
            y += 34 * k;
        }

        if (tr == null)
        {
            Gfx.Text(view, UiTheme.Body, ins == null ? "Analysing…" : "No target at this point of the run.", x, y + bs, bs, UiTheme.Dim);
            y += 40 * k;
        }
        else
        {
            // 3 × 2 tiles
            float gap = 8 * k, tw = (w - 2 * gap) / 3, th = 64 * k;
            string Ms(float a, float b) => float.IsNaN(a) || float.IsNaN(b) || b < a ? "—" : $"{(b - a) * 1000f:0} ms";
            // captions and values reach the Text helpers through Tile (translated there)
            Tile(new Rect2(x, y, tw, th), L.N("REACT"), Ms(tr.T0, tr.TOnset), null, UiTheme.Text,
                "Reaction interval: target appearance to first purposeful movement. It is not the complete time to hit.");
            Tile(new Rect2(x + tw + gap, y, tw, th), L.N("FLICK"), Ms(tr.TOnset, tr.TPrimEnd), null, UiTheme.Text,
                "Primary flick interval: first purposeful movement to the end of the main movement, before later corrections.");
            Tile(new Rect2(x + 2 * (tw + gap), y, tw, th), L.N("SETTLE"), Ms(tr.TPrimEnd, tr.TOnTarget), null, UiTheme.Text,
                "Settle interval: time after the primary flick until aim stabilizes on the target.");
            float y2 = y + th + gap;
            Tile(new Rect2(x, y2, tw, th), L.N("CLICK"), Ms(tr.TOnTarget, tr.THit), null, UiTheme.Text,
                "Click interval: time from stable on-target aim to the recorded hit. A missing hit is not treated as zero.");
            string over = "—";
            var oc = UiTheme.Text;
            if (!float.IsNaN(tr.Gain))
            {
                float pct = (tr.Gain - 1f) * 100f;
                over = pct >= 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"+{pct:0}%") : L.F($"{-pct:0}% short");
                oc = Mathf.Abs(pct) <= 10 ? UiTheme.Good : pct > 0 ? UiTheme.Warn : UiTheme.Teal;
            }
            Tile(new Rect2(x + tw + gap, y2, tw, th), L.N("OVERSHOOT"), over, null, oc,
                "Flick gain = actual primary movement distance / required distance. Above 1.00 means the primary movement travelled too far; below 1.00 means it stopped short. Only stationary targets are classified this way.");
            string first = L.N("no shot");
            string? firstSub = null;
            var fc = UiTheme.Dim;
            if (tr.HasFirstShot)
            {
                if (tr.FirstHit) { first = tr.Head ? L.N("HEAD") : L.N("HIT"); fc = UiTheme.Good; }
                else
                {
                    first = L.N("MISS"); fc = RewindData.MissColor;
                    if (!float.IsNaN(tr.FirstShotErrR)) firstSub = L.F($"{tr.FirstShotErrR:0.0}× radius off");
                }
            }
            Tile(new Rect2(x + 2 * (tw + gap), y2, tw, th), L.N("FIRST SHOT"), first, firstSub, fc,
                "First-shot outcome and distance from target centre. Error in target radii normalizes the angle by target size; 1.0× radius is one target radius from centre.");
            y = y2 + th + 12 * k;

            // one line describing the engagement
            var parts = new List<string>();
            // independent pieces joined with " · ", each translated
            if (tr.AmpDeg > 0) parts.Add(float.IsNaN(tr.DirDeg) ? L.F($"{tr.AmpDeg:0.0}° flick") : L.F($"{tr.AmpDeg:0.0}° flick {RewindData.SectorName((int)MathF.Round(tr.DirDeg / 45f))}"));
            parts.Add(L.T(tr.Bot ? "bot" : tr.Static ? "still target" : "moving target"));
            if (tr.Corrections > 0) parts.Add(L.P(tr.Corrections, $"{tr.Corrections} correction", $"{tr.Corrections} corrections"));
            parts.Add(tr.Hit ? L.F($"hit after {(tr.THit - tr.T0) * 1000f:0} ms") : L.T("no hit"));
            int ds = UiTheme.Fs(14, k);
            Gfx.TextFit(view, UiTheme.Body, string.Join(" · ", parts), x, y + ds, ds, UiTheme.Dim, w);
            y += ds + 18 * k;
        }

        // tabs
        y += 6 * k;
        var tabs = Enumerable.Range(0, 4).Where(HasTab).ToList();
        if (ins == null) return;
        if (tabs.Count == 0)
        {
            y = Section(L.N("THIS RUN"), "", x, y, w);
            Gfx.Text(view, UiTheme.Body, "No shots or flicks were recorded in this run.", x, y + bs, bs, UiTheme.Dim);
            return;
        }
        if (!tabs.Contains(tab)) tab = tabs[0];
        float tabH = 38 * k, tabW = w / tabs.Count;
        int tfs = UiTheme.Fs(13, k);
        view.DrawRect(new Rect2(x, y + tabH - 1, w, 1), new Color(UiTheme.Text, 0.15f));
        for (int i = 0; i < tabs.Count; i++)
        {
            int id = tabs[i];
            var r = new Rect2(x + i * tabW, y, tabW, tabH);
            bool sel = id == tab, hov = r.HasPoint(mouse);
            if (sel) view.DrawRect(new Rect2(r.Position.X, r.End.Y - 3 * k, r.Size.X, 3 * k), UiTheme.Accent);
            else if (hov) view.DrawRect(r, new Color(1, 1, 1, 0.05f));
            Gfx.TextFit(view, UiTheme.HudWide, TabNames[id], r.Position.X + 4 * k, Gfx.Mid(r.GetCenter().Y, tfs), tfs, sel ? UiTheme.Text : hov ? UiTheme.Text : UiTheme.Dim, r.Size.X - 8 * k, HorizontalAlignment.Center);
            buttons.Add((r, () => tab = id));
        }
        y += tabH + 16 * k;
        var content = new Rect2(x, y, w, inner.End.Y - y);
        if (content.Size.Y < 60 * k) return;
        switch (tab)
        {
            case 0: ShotsTab(content, tr); break;
            case 1: TtkTab(content, tr); break;
            case 2: DirsTab(content, tr); break;
            case 3: MetricsTab(content); break;
        }
        DrawMetricHoverTooltip();
    }

    // ---------------- full per-run metrics / Raw Accel reference ----------------

    void MetricsTab(Rect2 c)
    {
        if (metrics == null)
        {
            metricsViewportHeight = c.Size.Y;
            metricsContentHeight = c.Size.Y;
            Gfx.Text(view, UiTheme.Body, "Building the detailed report…", c.Position.X, c.Position.Y + UiTheme.Fs(16, k), UiTheme.Fs(16, k), UiTheme.Dim);
            Gfx.TextFit(view, UiTheme.Body, "The .vtt timeline remains complete. This report stores all available run metrics, per-frame camera / target kinematics and the read-only Raw Accel curve snapshot.",
                c.Position.X, c.Position.Y + 44 * k, UiTheme.Fs(12, k), UiTheme.Faint, c.Size.X);
            return;
        }

        float y = c.Position.Y - metricsScroll;
        float x = c.Position.X;
        float w = c.Size.X;
        float rowH = 29 * k;
        float groupH = 28 * k;
        var grouped = cachedMetricGroups
            ?? RunMetricCatalog.For(metrics.Metrics).GroupBy(definition => definition.Family).ToList();
        float contentHeight = 12 * k;

        contentHeight += groupH;
        contentHeight += 9 * rowH;
        contentHeight += groupH + 6 * rowH;
        contentHeight += groupH + 10 * rowH;
        foreach (var group in grouped)
            contentHeight += groupH + group.Count() * rowH;
        if (metrics.RawAccelProfile != null)
            contentHeight += groupH + 14 * rowH + 96 * 4 * k;
        metricsViewportHeight = c.Size.Y;
        metricsContentHeight = contentHeight;
        metricsScroll = Mathf.Clamp(metricsScroll, 0, Mathf.Max(0, contentHeight - c.Size.Y));
        y = c.Position.Y - metricsScroll;

        void HeadingRow(string title, string? note = null)
        {
            var r = new Rect2(x, y, w, groupH);
            bool visible = r.End.Y >= c.Position.Y && r.Position.Y <= c.End.Y;
            if (visible)
            {
                view.DrawRect(new Rect2(x, y + groupH - 1, w, 1), new Color(UiTheme.Text, 0.12f));
                int titleSize = UiTheme.Fs(12, k), noteSize = UiTheme.Fs(10, k);
                float noteWidth = string.IsNullOrEmpty(note) ? 0f
                    : Math.Min(w * 0.44f, Gfx.TextW(UiTheme.Body, note!, noteSize));
                float titleWidth = Math.Max(20 * k, w - noteWidth - 22 * k);
                Gfx.TextFit(view, UiTheme.HudWide, title, x + 3 * k, y + 18 * k,
                    titleSize, UiTheme.Accent, titleWidth);
                if (noteWidth > 0)
                    Gfx.TextFit(view, UiTheme.Body, note!, x + w - noteWidth - 3 * k,
                        y + 18 * k, noteSize, UiTheme.Faint, noteWidth, HorizontalAlignment.Right);
            }
            if (visible && r.HasPoint(mouse))
            {
                hoverHelpTitle = title;
                hoverHelpText = note ?? "Metric family. Values are calculated from the original full-rate Replay timeline.";
                hoverHelpRect = r;
            }
            y += groupH;
        }

        void Row(string label, string value, string help, Rect2 r)
        {
            bool visible = r.End.Y >= c.Position.Y && r.Position.Y <= c.End.Y;
            bool hovered = visible && r.HasPoint(mouse);
            if (visible)
            {
                if (hovered) view.DrawRect(r, new Color(UiTheme.Text, 0.055f));
                view.DrawRect(new Rect2(r.Position, new Vector2(2 * k, r.Size.Y)), new Color(UiTheme.Text, hovered ? 0.65f : 0.13f));
                float valueWidth = Math.Min(r.Size.X * 0.56f, Math.Max(34 * k, r.Size.X * 0.43f));
                float labelWidth = Math.Max(20 * k, r.Size.X - valueWidth - 24 * k);
                Gfx.TextFit(view, UiTheme.Body, label, r.Position.X + 9 * k, r.Position.Y + 18 * k,
                    UiTheme.Fs(11.5f, k), hovered ? UiTheme.Text : UiTheme.Dim, labelWidth);
                Gfx.TextFit(view, UiTheme.HudWide, value, r.End.X - 5 * k - valueWidth,
                    r.Position.Y + 18 * k, UiTheme.Fs(12, k), UiTheme.Text, valueWidth, HorizontalAlignment.Right);
            }
            if (hovered)
            {
                hoverHelpTitle = label;
                hoverHelpText = help;
                hoverHelpRect = r;
            }
        }

        HeadingRow("RUN SUMMARY", $"{metrics.Summary.FrameCount:N0} frames · {metrics.Summary.ShotCount} shots · {metrics.Moments.Count} moments");
        var sm = metrics.Summary;
        var summaryItems = new (string Label, string Value, string Help)[]
        {
            ("Observed mouse path", $"{sm.ObservedMousePathCounts:0.0} counts",
                "Sum of magnitudes of per-frame Godot ScreenRelative movement. It may already include Raw Accel driver transformation; it is not physical hand travel."),
            ("Input speed P95", sm.P95ObservedInputSpeedCountsPerSecond is { } iv ? $"{iv:0.0} counts/s" : "—",
                "95th percentile of game-observed pointer delta / frame interval. It is not the mouse's pre-driver physical speed."),
            ("Camera speed P95", sm.P95CameraAngularSpeedDegPerSecond is { } av ? $"{av:0.0}°/s" : "—",
                "95th percentile of angular camera movement speed derived from adjacent yaw / pitch samples."),
            ("Camera acceleration P95", sm.P95CameraAngularAccelerationDegPerSecond2 is { } aa ? $"{aa:0.0}°/s²" : "—",
                "95th percentile of change in angular camera speed over time. It describes camera response, not direct hand acceleration."),
            ("Camera jerk P95", sm.P95CameraAngularJerkDegPerSecond3 is { } aj ? $"{aj:0.0}°/s³" : "—",
                "95th percentile of the rate of change of camera angular acceleration. High jerk can indicate abrupt changes in aim motion."),
            ("On-target time", sm.OnTargetPercent is { } on ? $"{on:0.0}%" : "—",
                "Share of frames with a valid target focus where angular crosshair error is inside the target radius."),
            ("Target error P95", sm.P95TargetErrorDeg is { } te ? $"{te:0.000}°" : "—",
                "95th percentile of crosshair-to-target-centre angular error, in degrees. This is measured in the game camera."),
            ("X / Y reversals", $"{sm.ObservedXDirectionReversals} / {sm.ObservedYDirectionReversals}",
                "Number of sign changes in non-zero game-observed mouse deltas by axis. It can expose oscillation, but is not a physical wrist-direction count."),
            ("Static flick over / under", $"{sm.StaticTargetOvershoots} / {sm.StaticTargetUndershoots}",
                "Counts from engagement analysis against stationary targets only. Moving-target tracking is analysed with lag, jitter and overrun metrics instead."),
        };
        foreach (var it in summaryItems)
        {
            var r = new Rect2(x, y, w, rowH);
            Row(it.Label, it.Value, it.Help, r);
            y += rowH;
        }

        var accuracy = metrics.AimAccuracy;
        HeadingRow($"AIM ACCURACY · {accuracy.TaskKind.ToUpperInvariant()}",
            accuracy.TargetObservedSeconds > 0 ? $"{accuracy.FocusIntervals:N0} VALID INTERVALS · {accuracy.TargetObservedSeconds:0.00}s" : "NO VALID TARGET INTERVALS");
        var accuracyRows = new (string Label, string Value, string Help)[]
        {
            ("Target-hitbox on-target time", accuracy.OnTargetTimePercent is { } hitbox ? $"{hitbox:0.0}% · {accuracy.OnTargetSeconds:0.00}s" : "—",
                "Time-weighted share of valid same-target intervals where the recorded aim-ray centre was inside that target's angular hitbox (error ≤ target radius). This is based on recorded target geometry; it does not rasterize the visible crosshair arms or dot."),
            ("Central half-radius time", accuracy.CenterHalfRadiusTimePercent is { } centre ? $"{centre:0.0}% · {accuracy.CenterHalfRadiusSeconds:0.00}s" : "—",
                "Time-weighted share of valid target intervals where the aim-ray centre was within half the target radius. It measures centering quality more strictly than hitbox inclusion."),
            ("Mean target-normalized error", accuracy.MeanNormalizedTargetError is { } error ? $"{error:0.000}× radius" : "—",
                "Time-weighted mean angular distance from target centre divided by the target's angular radius. Lower is more centred; 1.0× is the hitbox edge."),
            ("Centering quality", accuracy.CenteringQualityPercent is { } centeringPercent ? $"{centeringPercent:0.0}%" : "—",
                "Time-weighted mean of max(0, 1 − normalized error) × 100. It rewards staying near the target centre, not just barely inside its hitbox."),
            ("Longest continuous lock", $"{accuracy.LongestOnTargetStreakSeconds:0.000}s",
                "Longest contiguous interval during which the aim-ray centre remained inside the same target hitbox. Frame gaps over 250 ms and target changes break the streak."),
            ("Acquisition / reacquisition", accuracy.MeanAcquisitionDelayMilliseconds is { } delay
                ? $"{accuracy.AcquiredTargets:N0} targets · {delay:0.0} ms first acquire · {accuracy.Reacquisitions:N0} reacquisitions"
                : $"{accuracy.AcquiredTargets:N0} targets · {accuracy.Reacquisitions:N0} reacquisitions",
                accuracy.TaskKind == "tracking pursuit"
                    ? "For tracking, this counts initial target acquisition and later returns to the same hitbox after leaving it."
                    : "For target-acquisition drills, delay is measured from the first valid observation of each target to first hitbox entry; this is not reaction time from visual target spawn unless a spawn timestamp is separately recorded."),
        };
        foreach (var it in accuracyRows)
        {
            var r = new Rect2(x, y, w, rowH);
            Row(it.Label, it.Value, it.Help, r);
            y += rowH;
        }

        HeadingRow("CURRENT REPLAY FRAME", $"PLAYHEAD {t:0.000}s");
        var currentFrame = FindMetricFrame(metrics.Frames, t);
        if (currentFrame != null)
        {
            var cf = currentFrame;
            var frameRows = new (string Label, string Value, string Help)[]
            {
                ("Observed input ΔX / ΔY", $"{cf.InputDxObserved:0.##} / {cf.InputDyObserved:0.##}",
                    "Per-frame Godot ScreenRelative values. With Raw Accel active they may already be driver-transformed; these are not verified pre-driver HID counts."),
                ("Observed input speed", cf.InputSpeedObservedCountsPerSecond is { } ispd ? $"{ispd:0.##} counts/s" : "—",
                    "Magnitude of this frame's ScreenRelative delta divided by elapsed frame time. It is an observed in-game pointer rate, not physical hand speed."),
                ("Camera ΔYaw / ΔPitch", $"{MetricFmt(cf.CameraDeltaYawDeg)}° / {MetricFmt(cf.CameraDeltaPitchDeg)}°",
                    "Difference between this frame and the previous recorded camera yaw / pitch. Yaw is wrap-corrected across ±180°."),
                ("Camera angular speed", cf.CameraAngularSpeedDegPerSecond is { } asp ? $"{asp:0.##}°/s" : "—",
                    "Angular distance travelled by the camera during this frame divided by real frame time."),
                ("Camera angular acceleration", cf.CameraAngularAccelerationDegPerSecond2 is { } acc ? $"{acc:0.##}°/s²" : "—",
                    "Change in camera angular speed per second. It is an observed camera-response derivative, not acceleration of the user's hand."),
                ("Camera angular jerk", cf.CameraAngularJerkDegPerSecond3 is { } jerk ? $"{jerk:0.##}°/s³" : "—",
                    "Change in angular acceleration per second. It helps reveal abrupt starts, braking and oscillation in the camera path."),
                ("Target error", cf.TargetErrorDeg is { } err ? $"{err:0.000}°" : "—",
                    "Angular distance from the crosshair to the focused target centre."),
                ("Target-normalized error", cf.TargetErrorRadii is { } radii ? $"{radii:0.000}× radius" : "—",
                    "Target error divided by the target's angular radius. 1.0× is exactly one target radius from centre."),
                ("Target error reduction rate", cf.TargetErrorRateDegPerSecond is { } rate ? $"{rate:0.##}°/s" : "—",
                    "Positive values mean the target-relative angular error decreased between adjacent frames; negative values mean it increased."),
                ("On target", cf.OnTarget is { } isOnTarget ? (isOnTarget ? "YES" : "NO") : "NO FOCUS",
                    "YES means target-relative angular error was within the recorded target radius on this frame."),
                ("Player movement speed", $"{cf.PlayerSpeedMetersPerSecond:0.##} m/s",
                    "In-game ground movement speed. It is independent of mouse movement speed."),
                ("Frame timing", cf.TimingValid ? $"{cf.DeltaSeconds * 1000:0.00} ms" : "INVALID / GAP",
                    "Wall-clock interval to the previous recorded frame. Large gaps and invalid intervals are excluded from derivative calculations."),
            };
            foreach (var it in frameRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }
        }
        else
        {
            var r = new Rect2(x, y, w, rowH);
            Row("Current frame metrics", "NOT AVAILABLE", "This replay has no valid frame sample at the current playhead.", r);
            y += rowH;
        }

        foreach (var group in grouped)
        {
            HeadingRow(RunMetricCatalog.FamilyLabel(group.Key), $"{group.Count()} METRICS");
            foreach (var def in group)
            {
                float value = metrics.Metrics[def.Key];
                var r = new Rect2(x, y, w, rowH);
                Row(def.Label, RunMetricCatalog.Format(def.Key, value),
                    RunMetricCatalog.Tooltip(def.Key), r);
                y += rowH;
            }
        }

        if (metrics.NativeAnalysis is { } native)
        {
            var quality = native.DataQuality;
            HeadingRow("NATIVE CAPTURE QUALITY", $"{quality.FrameCount:N0} FRAMES · {quality.RawInputEventCount:N0} RAW INPUT");
            var qualityRows = new (string Label, string Value, string Help)[]
            {
                ("Applied / raw input events", $"{quality.AppliedInputEventCount:N0} / {quality.RawInputEventCount:N0}",
                    "Number of camera-applied input events and passive WM_INPUT packets captured for this session."),
                ("Dropped applied / raw events", $"{quality.DroppedAppliedInputEvents} / {quality.DroppedRawInputEvents}",
                    "Events that could not be retained by the session capture buffers. Any non-zero value can affect stream correlation."),
                ("Raw-input devices", quality.DistinctRawInputDevices.ToString(Inv),
                    "Number of distinct Windows Raw Input device paths observed during this run."),
                ("Capture status", quality.RawInputCaptureStatus,
                    quality.RawInputCaptureMessage),
                ("Pre-driver physical input", quality.PreDriverPhysicalInputAvailable ? "AVAILABLE" : "NOT AVAILABLE",
                    "The app cannot currently verify a physical HID stream before Raw Accel. WM_INPUT / ScreenRelative values may already include driver transformation."),
                ("Raw Accel driver curve replay", quality.RawAccelDriverCurveReplayAvailable ? "AVAILABLE" : "NOT AVAILABLE",
                    "This flag is only true when the native report has a verified driver-side input/output stream. A theoretical imported curve does not satisfy this flag."),
            };
            foreach (var it in qualityRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }

            var correlation = native.StreamCorrelation;
            HeadingRow("INPUT STREAM CORRELATION", correlation.Available ? $"{correlation.SharedBins} SHARED BINS" : correlation.Status);
            var corrRows = new (string Label, string Value, string Help)[]
            {
                ("Best lag", correlation.BestLagMilliseconds is { } lag ? $"{lag} ms" : "—",
                    "Time offset between passive Raw Input and camera-applied input that maximizes their correlation."),
                ("Horizontal / vertical correlation", $"{MetricFmt(correlation.HorizontalPearson)} / {MetricFmt(correlation.VerticalPearson)}",
                    "Pearson correlation between the two observable input streams. High correlation suggests a consistent mapping, but does not prove which stream is pre-driver."),
                ("Multiple physical devices", correlation.MultiplePhysicalDevices ? "YES" : "NO",
                    "Indicates whether more than one mouse / HID device contributed Raw Input packets during this run."),
            };
            foreach (var it in corrRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }

            var camera = native.CameraResponse;
            HeadingRow("CAMERA RESPONSE MODEL", camera.Available ? $"{camera.HorizontalSamples + camera.VerticalSamples} AXIS SAMPLES" : camera.Status);
            var cameraRows = new (string Label, string Value, string Help)[]
            {
                ("Expected / observed yaw per count", $"{MetricFmt(camera.ExpectedDegreesPerCount)} / {MetricFmt(camera.ObservedYawDegreesPerCount)}°",
                    "Expected camera rotation from the current sensitivity and DPI compared with observed yaw rotation per captured count."),
                ("Observed pitch per count", MetricFmt(camera.ObservedPitchDegreesPerCount) + "°",
                    "Observed vertical camera rotation per captured count."),
                ("Horizontal / vertical RMSE", $"{MetricFmt(camera.HorizontalRootMeanSquareErrorDegrees)}° / {MetricFmt(camera.VerticalRootMeanSquareErrorDegrees)}°",
                    "Root-mean-square error between expected and observed camera transform on each axis. A high value can signal a mismatched input source or non-linear response."),
                ("Transform consistent", camera.TransformConsistent is { } consistent ? (consistent ? "YES" : "NO") : "UNKNOWN",
                    "Whether the measured camera response is sufficiently close to the expected linear transform for this run."),
            };
            foreach (var it in cameraRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }

            var target = native.TargetPerformance;
            HeadingRow("TARGET PERFORMANCE EPISODES", target.Available ? $"{target.EpisodeCount} EPISODES" : target.Status);
            var targetRows = new (string Label, string Value, string Help)[]
            {
                ("On-target / mean error", $"{MetricFmt(target.OnTargetPercentage)}% / {MetricFmt(target.MeanAngularErrorDegrees)}°",
                    "Aggregate target focus time inside target radius and average angular distance to target centre across focus episodes."),
                ("RMS / P95 angular error", $"{MetricFmt(target.RootMeanSquareAngularErrorDegrees)}° / {MetricFmt(target.P95AngularErrorDegrees)}°",
                    "RMS emphasizes large errors; P95 describes the 95th-percentile worst error while reducing sensitivity to one extreme outlier."),
                ("Normalized error", MetricFmt(target.MeanNormalizedAngularError) + "× radius",
                    "Angular target error divided by target radius; comparable across different target sizes."),
                ("Final residual / acquisition", $"{MetricFmt(target.MedianFinalResidualErrorDegrees)}° / {MetricFmt(target.MedianAcquisitionMilliseconds)} ms",
                    "Median remaining error when the engagement settles, and median time required to reach the target."),
                ("Reversals / stable settles", $"{target.ApproachDirectionReversals} / {target.StableSettleEpisodes}",
                    "Number of approach-direction reversals and episodes that met the stable-settle condition."),
                ("Over / under proxies", $"{target.OvershootProxyEpisodes} / {target.UndershootProxyEpisodes}",
                    "Conservative episode-level proxies from target-relative error. Replay path depth in Flick / Micro is a separate, more direct measure."),
                ("Shots / hits / misses", $"{target.Shots} / {target.Hits} / {target.Misses}",
                    "Shot outcomes recorded inside analysed target episodes."),
            };
            foreach (var it in targetRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }

            foreach (var range in new[]
            {
                (Label: "SHORT TARGETS", Value: ReadRange(native.TargetPerformance, "ShortRange", "Short")),
                (Label: "MEDIUM TARGETS", Value: ReadRange(native.TargetPerformance, "MediumRange", "Medium")),
                (Label: "LONG TARGETS", Value: ReadRange(native.TargetPerformance, "LongRange", "Long")),
            })
            {
                if (range.Value == null) continue;
                var r = new Rect2(x, y, w, rowH);
                Row(range.Label, DescribeRange(range.Value),
                    "Range-specific target performance. Error and acquisition measurements are separated by target-distance band so near and far engagements are not averaged into one misleading value.",
                    r);
                y += rowH;
            }

            var inputMove = native.InputMovement;
            HeadingRow("OBSERVED INPUT MOVEMENT", inputMove.Status);
            var inputRows = new (string Label, string Value, string Help)[]
            {
                ("X / Y travel", $"{inputMove.HorizontalTravelCounts:0.##} / {inputMove.VerticalTravelCounts:0.##} counts",
                    "Sum of absolute horizontal and vertical counts in the observable input stream. This may already be post-driver."),
                ("Vector path", $"{inputMove.VectorPathCounts:0.##} counts",
                    "Sum of the observed movement-vector magnitudes over the session."),
                ("X / Y reversals", $"{inputMove.HorizontalDirectionReversals} / {inputMove.VerticalDirectionReversals}",
                    "Number of direction changes by axis in the observable input stream."),
            };
            foreach (var it in inputRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }

            var pathModels = native.CameraPathModels;
            HeadingRow("CAMERA PATH MODEL", pathModels.Status);
            var modelRows = new (string Label, NativeResponseAxisSummary Axis, string AxisName)[]
            {
                ("X", pathModels.Horizontal, "Horizontal"),
                ("Y", pathModels.Vertical, "Vertical"),
            };
            foreach (var item in modelRows)
            {
                var a = item.Axis;
                var r = new Rect2(x, y, w, rowH);
                Row($"{item.AxisName} model · {a.PreferredModel}",
                    $"{a.Samples} samples · gain {MetricFmt(a.MeanNormalizedGain)}",
                    $"Speed band {MetricFmt(a.MinimumSpeedCountsPerSecond)}–{MetricFmt(a.MaximumSpeedCountsPerSecond)} counts/s; {a.DistinctLogSpeedBands} log-speed bands; BIC constant {MetricFmt(a.ConstantBic)}, smooth-log {MetricFmt(a.SmoothLogSpeedBic)}, slope {MetricFmt(a.SlopePerLogSpeed)}. Driver curve identifiable: {a.DriverCurveIdentifiable}. {a.Status}",
                    r);
                y += rowH;
            }
            var modelStatus = new Rect2(x, y, w, rowH);
            Row("Driver curve identifiable", pathModels.DriverCurveIdentifiable ? "YES" : "NO",
                "The path model must have sufficient independent input-speed variation and a verified input / output relationship before being interpreted as the active Raw Accel driver's curve.",
                modelStatus);
            y += rowH;

            if (native.SensFinderPerformance is { } sf)
            {
                HeadingRow(sf.IsRawAccel ? "RAW ACCEL BASE SENS CANDIDATES" : "SENS FINDER CANDIDATES",
                    $"{sf.Candidates.Count} CANDIDATES · {sf.TotalBlocks} BLOCKS");
                var searchSummary = new Rect2(x, y, w, rowH);
                Row(sf.IsRawAccel ? "Best observed Base Sens" : "Best observed Sens",
                    $"{sf.BestObservedSensitivity:0.000} · range {sf.RangeMinSensitivity:0.000}–{sf.RangeMaxSensitivity:0.000}",
                    sf.Status, searchSummary);
                y += rowH;
                foreach (var candidate in sf.Candidates.OrderBy(c => c.Sensitivity))
                {
                    string label = sf.IsRawAccel ? $"BASE SENS {candidate.Sensitivity:0.000}" : $"SENS {candidate.Sensitivity:0.000}";
                    string value =
                        $"Flick {candidate.FlickHits}/{candidate.FlickTrials} · Micro {candidate.MicroHits}/{candidate.MicroTrials} · Track {MetricFmt(candidate.TrackingOnTargetPercent)}%";
                    string help =
                        $"Blocks {candidate.Blocks}, stages {candidate.Stages}, composite {candidate.MeanBlockScore:0.###} ± {candidate.BlockScoreStandardError:0.###}. " +
                        $"Flick Replay over/under {candidate.FlickReplayOvershoots}/{candidate.FlickReplayUndershoots}; " +
                        $"Micro Replay over/under {candidate.MicroReplayOvershoots}/{candidate.MicroReplayUndershoots}. " +
                        $"Median replay depth over/under: Flick {MetricFmt(candidate.MedianFlickOvershootDegrees)}/{MetricFmt(candidate.MedianFlickUndershootDegrees)}°; " +
                        $"Micro {MetricFmt(candidate.MedianMicroOvershootDegrees)}/{MetricFmt(candidate.MedianMicroUndershootDegrees)}°. " +
                        $"Replay frames analysed {candidate.ReplayFramesAnalyzed}.";
                    var r = new Rect2(x, y, w, rowH);
                    Row(label, value, help, r);
                    y += rowH;
                }
            }
        }

        if (metrics.RawAccelRunTelemetry is { } capture)
        {
            HeadingRow("RAW ACCEL SESSION CAPTURE", $"{capture.ModeName} · {capture.RunStatus}");
            var captureRows = new (string Label, string Value, string Help)[]
            {
                ("Mode / category / session kind", $"{capture.Mode} / {capture.ModeCategory} / {capture.SessionKind}",
                    "The ValTrainer mode, mode family and telemetry type attached to this exact Replay."),
                ("Started / ended UTC", $"{capture.StartedUtc:yyyy-MM-dd HH:mm:ss} / {(capture.EndedUtc is { } ended ? ended.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "NOT FINALIZED")}",
                    "Wall-clock capture timestamps stored in the linked .ratt.json sidecar."),
                ("Run status / exit reason", $"{capture.RunStatus} / {capture.ExitReason ?? "—"}",
                    "Whether this session completed, was interrupted or ended for another recorded reason."),
                ("Base Sens / DPI / polling", $"{capture.StartingBaseSens:0.000} / {capture.Dpi:N0} / {(capture.PollingHzConfigured > 0 ? $"{capture.PollingHzConfigured:N0} Hz" : "not configured")}",
                    "Base Sens and user-configured input setup captured at run start. Polling rate is user-entered metadata, not measured by ValTrainer."),
                ("Playstyle / physical mousepad", $"{capture.Playstyle} / {(capture.MousepadWidthCm > 0 && capture.MousepadHeightCm > 0 ? $"{capture.MousepadWidthCm:0.00} × {capture.MousepadHeightCm:0.00} cm" : "not configured")}",
                    "User-entered global aiming style and exact physical pad dimensions in centimetres, saved with this session. These values are setup metadata, not sensor measurements."),
                ("Movement / events / curve points", $"{capture.AppliedMovementSampleCount:N0} / {capture.EventCount:N0} / {capture.TheoreticalCurvePointCount:N0}",
                    "Recorded game-observed movement samples, timestamped events and theoretical curve points in the sidecar."),
                ("Dropped movement samples", capture.DroppedAppliedMovementSamples.ToString("N0", CultureInfo.InvariantCulture),
                    "Movement samples that could not be retained. A non-zero count means the recorded high-rate trace is incomplete."),
                ("Profile selection / active driver", $"{(capture.ProfileManuallyConfirmed ? "MANUALLY CONFIRMED" : "NOT MANUALLY CONFIRMED")} / {(capture.ActiveDriverProfileVerified ? "VERIFIED" : "NOT VERIFIED")}",
                    "The settings.json snapshot and user confirmation do not independently prove which profile is active inside the external kernel driver."),
                ("Hardware movement capture", capture.HardwareMovementAvailable ? $"AVAILABLE · {capture.HardwareMovementStatus}" : $"NOT AVAILABLE · {capture.HardwareMovementStatus}",
                    "This status describes the separate hardware/raw-input channel. The game-observed ScreenRelative stream below may already include driver transformation."),
                ("Observed input source", capture.AppliedInputSource,
                    "Provenance label for the per-frame movement stream. It must not be interpreted as pre-driver physical HID unless explicitly verified."),
                ("Profile read status", capture.RawAccelProfileStatus,
                    "Read-only settings.json discovery result. It does not control Raw Accel or change driver assignments."),
            };
            foreach (var item in captureRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(item.Label, item.Value, item.Help, r);
                y += rowH;
            }
        }

        if (metrics.RawAccelProfile is { } raw)
        {
            HeadingRow("RAW ACCEL PROFILE", $"{raw.Name} · {(raw.CombinedInput == true ? "WHOLE" : "BY COMPONENT")}");
            string AxisName(RawAccelSettingsService.Axis axis) =>
                $"{axis.Mode} · {(axis.GainEnabled == true ? "GAIN" : "LEGACY")} · Sync {axis.SyncSpeed:0.###} · Mot {axis.Motivity:0.###} · γ {axis.Gamma:0.###} · Jump {axis.JumpInput:0.###}/{axis.JumpOutput:0.###}";
            var profileRows = new (string Label, string Value, string Help)[]
            {
                ("X / horizontal", AxisName(raw.Horizontal), "Selected horizontal / whole curve. Jump and Synchronous modes are evaluated with their official mathematical definitions; other curve modes are marked unsupported by this first math evaluator."),
                ("Y / vertical", AxisName(raw.Vertical), "Independent vertical curve in By Component mode. In Whole mode Raw Accel uses the shared X curve for the whole input vector."),
                ("Domain X / Y", $"{raw.DomainX:0.###} / {raw.DomainY:0.###}", "Domain scales the normalized input-speed component before curve evaluation. It changes where the curve is sampled, not the output multiplier directly."),
                ("Range X / Y", $"{raw.RangeX:0.###} / {raw.RangeY:0.###}", "Range scales the acceleration delta: multiplier = 1 + (curve multiplier − 1) × range weight. In Whole mode the weight is interpolated by input-vector direction."),
                ("Input / Scale / Output half-life", $"{raw.InputHalfLifeMs:0.###} / {raw.ScaleHalfLifeMs:0.###} / {raw.OutputHalfLifeMs:0.###} ms",
                    "Three independent stateful filters. Input speed uses linear EMA with trend; scale uses simple EMA; output movement uses linear EMA with trend. Their live effect depends on prior input packets."),
                ("Output DPI / YX ratio", $"{raw.OutputDpi:0.###} / {raw.YxOutputDpiRatio:0.###}", "Output DPI scales the final movement after acceleration and smoothing. Y/X ratio then multiplies the complete vertical output."),
                ("Input speed cap", $"{raw.InputSpeedCap:0.###}", "Upper clamp of the normalized input-speed magnitude before Domain X/Y and curve evaluation. Zero means no cap."),
                ("L/R · U/D output ratios", $"{raw.LrOutputDpiRatio:0.###} / {raw.UdOutputDpiRatio:0.###}", "Directional output ratios applied after acceleration. L/R affects negative X; U/D affects negative Y."),
                ("Lp Norm / rotation / angle snap", $"{raw.LpNorm:0.###} / {raw.RotationDegrees:0.###}° / {raw.AngleSnappingDegrees:0.###}°",
                    "Lp Norm controls how Whole / Combined mode combines the two axis speeds. Rotation transforms the input vector before curve evaluation; Angle Snap constrains near-horizontal or near-vertical movement."),
            };
            foreach (var it in profileRows)
            {
                var r = new Rect2(x, y, w, rowH);
                Row(it.Label, it.Value, it.Help, r);
                y += rowH;
            }
            if (metrics.RawAccelSensFinderProfile is { } sfp)
            {
                HeadingRow("RAW ACCEL SENS FINDER PROFILE", sfp.Name);
                var rows = new (string Label, string Value, string Help)[]
                {
                    ("Curve X / Y", $"{sfp.ModeX} / {sfp.ModeY}", "Modes read from the exact profile snapshot used when this Raw Accel Sens Finder run started."),
                    ("Motivity X / Y", $"{sfp.MotivityX:0.###} / {sfp.MotivityY:0.###}", "Motivity controls the lower and upper multiplier range of the Synchronous activation curve."),
                    ("Gamma X / Y", $"{sfp.GammaX:0.###} / {sfp.GammaY:0.###}", "Gamma changes the logarithmic response shape around Sync Speed."),
                    ("Sync Speed X / Y", $"{sfp.SyncSpeedX:0.###} / {sfp.SyncSpeedY:0.###}", "Reference input speed where the Synchronous legacy curve crosses multiplier 1.0, after Domain weighting."),
                    ("Smooth X / Y", $"{sfp.SmoothX:0.###} / {sfp.SmoothY:0.###}", "Synchronous activation shape sharpness. This is separate from the three time-based half-life filters."),
                    ("Gain X / Y", $"{(sfp.GainX ? "ON" : "OFF")} / {(sfp.GainY ? "ON" : "OFF")}", "Gain mode integrates the activation curve and divides the integral by speed. Legacy uses the activation curve directly."),
                };
                foreach (var item in rows)
                {
                    Row(item.Label, item.Value, item.Help, new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }

            if (metrics.RawAccelSearchResult is { } search)
            {
                HeadingRow("RAW ACCEL BASE SENS SEARCH", search.Confidence);
                var rows = new (string Label, string Value, string Help)[]
                {
                    ("Start / recommended Base Sens", $"{search.StartingBaseSens:0.000} / {search.RecommendedBaseSens:0.000}", "Acceleration makes effective sensitivity velocity-dependent; this recommendation is Base Sens, not a fixed cm/360."),
                    ("Best observed Base Sens", $"{search.BestObservedBaseSens:0.000}", "Best candidate observed in the tested conditions; not a guaranteed global optimum."),
                    ("Near-best tested range", $"{search.NearBestRangeMinBaseSens:0.000}–{search.NearBestRangeMaxBaseSens:0.000}", "Range of tested candidates that met the near-best uncertainty criterion."),
                    ("Candidates tested / competitive", $"{search.TestedBaseSens.Count} / {search.CompetitiveBaseSens.Count}", "Unique Base Sens candidates tested and those within the competitive range."),
                    ("Search / decisive steps", $"{search.SearchSteps} / {search.DecisiveSteps}", "Total search steps and decisive comparisons."),
                    ("Change / direction flips", $"{search.ChangePercent:0.0}% / {search.DirectionFlips}", "Recommended change from starting Base Sens and the number of times the search direction reversed."),
                    ("Confirmation / search limit", $"{(search.Confirmed ? "CONFIRMED" : "NOT CONFIRMED")} / {(search.AtSearchLimit ? "AT LIMIT" : "WITHIN LIMIT")}", "Whether the final comparison was confirmed and whether configured limits were reached."),
                    ("Playstyle / physical mousepad", $"{search.AimingStyle} / {(search.MousepadWidthCm > 0 && search.MousepadHeightCm > 0 ? $"{search.MousepadWidthCm:0.00} × {search.MousepadHeightCm:0.00} cm" : "not configured")}", "Global Hybrid / Arm Only / Wrist Only preference and exact physical pad dimensions saved for this run."),
                    ("Base Sens search width", search.BaseSensRangePadCm > 0 ? $"{search.BaseSensRangePadCm} cm" : "automatic / not specified", "The horizontal usable-width limit used for Base Sens search. It is separate from full physical mousepad dimensions."),
                };
                foreach (var item in rows)
                {
                    Row(item.Label, item.Value, item.Help, new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }

            if (metrics.RawAccelComparison is { } comparison)
            {
                HeadingRow("FINAL BASE SENS COMPARISON", comparison.Confidence);
                var rows = new (string Label, string Value, string Help)[]
                {
                    ("Compared A / B", $"{comparison.SensA:0.000} / {comparison.SensB:0.000}", "Two blind Base Sens candidates. The imported Raw Accel profile and DPI remain fixed during this comparison."),
                    ("Suggested Base Sens", $"{comparison.SuggestedBaseSens:0.000}", "Recommendation from the paired final comparison; not an absolute effective sensitivity for every speed."),
                    ("Winner / strength", $"{comparison.Winner} / {comparison.Strength}", "Winning blind condition and comparison-strength category."),
                    ("Difference / standard error", $"{comparison.Difference:0.###} / {comparison.StandardError:0.###}", "Observed paired score difference and its standard error."),
                    ("Flick / Micro / Tracking T", $"{comparison.FlickT:0.###} / {comparison.MicroT:0.###} / {comparison.TrackT:0.###}", "Task-specific comparison statistics. A win in one task does not guarantee a win in the others."),
                };
                foreach (var item in rows)
                {
                    Row(item.Label, item.Value, item.Help, new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }

            if (metrics.RawAccelAppliedMovement.Count > 0)
            {
                HeadingRow("RAW ACCEL PER-FRAME MOVEMENT", $"{metrics.RawAccelAppliedMovement.Count:N0} SAMPLES");
                var currentRaw = FindRawAccelFrame(metrics.RawAccelAppliedMovement, t);
                if (currentRaw != null)
                {
                    var rows = new (string Label, string Value, string Help)[]
                    {
                        ("Task / Base Sens", $"{currentRaw.Task} / {currentRaw.BaseSens:0.000}", "Task phase and Base Sens active for this exact Raw Accel Sens Finder sample."),
                        ("Stage / block / target", $"{currentRaw.StageIndex + 1} / {currentRaw.BlockIndex + 1} / {currentRaw.TargetId}", "Search stage, randomized block and current target identifier."),
                        ("Applied ΔX / ΔY", $"{currentRaw.AppliedDx:0.##} / {currentRaw.AppliedDy:0.##}", "Godot ScreenRelative values may already include Raw Accel transformation; they are not raw physical HID counts."),
                        ("Observed delta speed", $"{currentRaw.AppliedDeltaMagnitudePerSecond:0.##} counts/s", "Observed in-game delta magnitude divided by wall-clock interval, not physical hand speed."),
                        ("Target error / radius", $"{currentRaw.TargetErrorDeg:0.###}° / {currentRaw.FocusRadiusDeg:0.###}°", "Angular crosshair error and target radius at this exact frame."),
                        ("On target / clicked", $"{(currentRaw.OnTarget ? "YES" : "NO")} / {(currentRaw.Clicked ? "YES" : "NO")}", "Whether aim was inside the target radius and whether a click was recorded."),
                        ("FPS / real Δt", $"{currentRaw.ObservedFrameRateHz:0.0} Hz / {currentRaw.RealFrameDeltaSeconds * 1000:0.00} ms", "Observed frame rate and wall-clock interval measured with the high-resolution timer."),
                    };
                    foreach (var item in rows)
                    {
                        Row(item.Label, item.Value, item.Help, new Rect2(x, y, w, rowH));
                        y += rowH;
                    }
                }
            }

            if (metrics.RawAccelBlocks.Count > 0)
            {
                HeadingRow("RAW ACCEL BLOCK HISTORY", $"{metrics.RawAccelBlocks.Count} BLOCKS");
                foreach (var b in metrics.RawAccelBlocks.OrderBy(v => v.StageIndex).ThenBy(v => v.BlockIndex))
                {
                    Row($"S{b.StageIndex + 1} · B{b.BlockIndex + 1} · {b.BlindLabel}",
                        $"Base {b.BaseSens:0.000} · score {b.Score:0.###}",
                        $"Flick {b.FlickSamples} samples; Micro {b.MicroSamples}; Tracking on-target {b.TrackingOnPercent:0.0}%; mean error {b.MeanErrorDeg:0.###}°; target radius {b.MeanTargetRadiusDeg:0.###}°; flick movement time {b.MeanFlickMovementTimeMs:0.##} ms; Micro settle {b.MicroSettleMs:0.##} ms; Micro overshoots {b.MicroOvershoots}; Micro exits {b.MicroExits}; mirrored {b.Mirrored}.",
                        new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }
            if (metrics.RawAccelTrials.Count > 0)
            {
                HeadingRow("RAW ACCEL TRIAL RESULTS", $"{metrics.RawAccelTrials.Count} TRIALS");
                foreach (var trial in metrics.RawAccelTrials)
                {
                    Row($"{trial.Task.ToUpperInvariant()} · S{trial.StageIndex + 1} B{trial.BlockIndex + 1}",
                        $"Base {trial.BaseSens:0.000} · {(trial.Hit ? "HIT" : "MISS")}",
                        $"Condition {trial.Condition}; target amplitude {trial.TargetAmplitudeDeg:0.###}°; radius {trial.TargetRadiusDeg:0.###}°; movement {trial.MovementTimeSeconds:0.###} s; error {trial.ErrorInTargetRadii:0.###} target radii; scored {trial.Scored}; misses before hit {trial.MissesBeforeHit}; overshot {trial.Overshot}; exits {trial.Exits}.",
                        new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }
            if (metrics.RawAccelStages.Count > 0)
            {
                HeadingRow("RAW ACCEL SEARCH STAGES", $"{metrics.RawAccelStages.Count} STAGES");
                foreach (var stage in metrics.RawAccelStages)
                {
                    Row($"STEP {stage.Step} · {(stage.Confirm ? "CONFIRM" : stage.Compare ? "COMPARE" : "SEARCH")}",
                        $"{stage.Sens0:0.000} / {stage.Sens1:0.000} · winner {stage.Winner}",
                        $"Centre {stage.Centre:0.000}; half-width {stage.HalfWidth:0.000}; difference {stage.Difference:0.###}; SE {stage.StandardError:0.###}; T {stage.TStatistic:0.###}; Flick/Micro/Track T {stage.FlickT:0.###}/{stage.MicroT:0.###}/{stage.TrackT:0.###}; accuracy {stage.Accuracy:0.###}; samples F {stage.FlickN0}/{stage.FlickN1}, M {stage.MicroN0}/{stage.MicroN1}, T {stage.TrackN0}/{stage.TrackN1}.",
                        new Rect2(x, y, w, rowH));
                    y += rowH;
                }
            }

            if (metrics.RawAccelEvents.Count > 0)
            {
                HeadingRow("RAW ACCEL SESSION EVENTS", $"{metrics.RawAccelEvents.Count} EVENTS");
                var eventOrder = sortedRawAccelEventIndices
                    ?? Enumerable.Range(0, metrics.RawAccelEvents.Count).ToList();
                int firstVisibleEvent = Math.Clamp((int)MathF.Floor((c.Position.Y - y) / rowH), 0, eventOrder.Count);
                int lastVisibleEvent = Math.Clamp((int)MathF.Ceiling((c.End.Y - y) / rowH), firstVisibleEvent, eventOrder.Count);
                for (int eventIndex = firstVisibleEvent; eventIndex < lastVisibleEvent; eventIndex++)
                {
                    var rawEvent = metrics.RawAccelEvents[eventOrder[eventIndex]];
                    Row($"{rawEvent.T:0.000}s · {rawEvent.Kind}",
                        $"A {rawEvent.A:0.###} · B {rawEvent.B:0.###}",
                        "Timestamped event from the linked per-run Raw Accel .ratt.json sidecar. A / B are the original numeric payloads; their meaning depends on the event kind and is not reinterpreted here.",
                        new Rect2(x, y + eventIndex * rowH, w, rowH));
                }
                y += eventOrder.Count * rowH;
            }

            if (metrics.RawAccelTheoreticalCurve.Count > 0)
            {
                var xPoints = metrics.RawAccelTheoreticalCurve.Where(p => p.Axis == "X").ToList();
                var yPoints = metrics.RawAccelTheoreticalCurve.Where(p => p.Axis == "Y").ToList();
                float graphHeight = 92 * k;
                var graphRect = new Rect2(x, y, w, graphHeight);
                view.DrawRect(graphRect, new Color(1, 1, 1, 0.025f));
                DrawCurve(xPoints, graphRect, new Color(0.94f, 0.53f, 0.28f));
                DrawCurve(yPoints, graphRect, new Color(0.32f, 0.74f, 0.96f));
                Gfx.Text(view, UiTheme.HudWide, "X", x + 8 * k, y + 14 * k, UiTheme.Fs(10, k), new Color(0.94f, 0.53f, 0.28f));
                Gfx.Text(view, UiTheme.HudWide, "Y", x + 30 * k, y + 14 * k, UiTheme.Fs(10, k), new Color(0.32f, 0.74f, 0.96f));
                if (graphRect.HasPoint(mouse))
                {
                    hoverHelpTitle = "THEORETICAL ACCELERATION CURVE";
                    hoverHelpText = metrics.RawAccelCurveNote + " The horizontal axis is speed divided by Sync Speed (Synchronous) or Jump Input (Jump); the vertical axis is the curve multiplier.";
                    hoverHelpRect = graphRect;
                }
                y += graphHeight + 4 * k;
            }
            // The read-only snapshot / driver-verification caveat is included in the profile and curve hover tooltips.
            if (metrics.RawAccelSensFinderProfile is { } sfpSnapshot)
            {
                HeadingRow("RAW ACCEL SENS FINDER PROFILE SNAPSHOT", sfpSnapshot.Name);
                var sfpRows = new (string Label, string Value, string Help)[]
                {
                    ("Curve mode X / Y", $"{sfpSnapshot.ModeX} / {sfpSnapshot.ModeY}", "Modes read from the exact profile snapshot used when this Raw Accel Sens Finder run started."),
                    ("Motivity X / Y", $"{sfpSnapshot.MotivityX:0.###} / {sfpSnapshot.MotivityY:0.###}", "Motivity controls the lower and upper multiplier range of the Synchronous activation curve. It is not the final sensitivity by itself."),
                    ("Gamma X / Y", $"{sfpSnapshot.GammaX:0.###} / {sfpSnapshot.GammaY:0.###}", "Gamma changes the logarithmic response shape around Sync Speed. It changes how quickly the curve moves between low-speed and high-speed gain."),
                    ("Sync Speed X / Y", $"{sfpSnapshot.SyncSpeedX:0.###} / {sfpSnapshot.SyncSpeedY:0.###}", "Reference input speed where the Synchronous legacy curve crosses multiplier 1.0, after Domain weighting."),
                    ("Smooth X / Y", $"{sfpSnapshot.SmoothX:0.###} / {sfpSnapshot.SmoothY:0.###}", "Synchronous activation shape sharpness. This is separate from the three time-based Input / Scale / Output half-life filters."),
                    ("Gain X / Y", $"{(sfpSnapshot.GainX ? "ON" : "OFF")} / {(sfpSnapshot.GainY ? "ON" : "OFF")}", "Gain mode integrates the activation curve and divides the integral by speed. Legacy mode uses the activation curve directly."),
                    ("Output DPI / YX", $"{sfpSnapshot.OutputDpi:0.###} / {sfpSnapshot.YxOutputDpiRatio:0.###}", "Global output DPI multiplier and vertical-to-horizontal output ratio from the imported profile."),
                };
                foreach (var it in sfpRows)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row(it.Label, it.Value, it.Help, r);
                    y += rowH;
                }
            }

            if (metrics.RawAccelSearchResult is { } searchSnapshot)
            {
                HeadingRow("RAW ACCEL BASE SENS SEARCH", searchSnapshot.Confidence);
                var searchRows = new (string Label, string Value, string Help)[]
                {
                    ("Starting / recommended Base Sens", $"{searchSnapshot.StartingBaseSens:0.000} / {searchSnapshot.RecommendedBaseSens:0.000}",
                        "The starting and recommended Base Sens values. Acceleration makes effective sensitivity velocity-dependent; this is not a fixed cm/360."),
                    ("Best observed Base Sens", searchSnapshot.BestObservedBaseSens.ToString("0.000", CultureInfo.InvariantCulture),
                        "Best candidate observed in the tested conditions. It is not a guaranteed global optimum."),
                    ("Near-best tested Base Sens range", $"{searchSnapshot.NearBestRangeMinBaseSens:0.000}–{searchSnapshot.NearBestRangeMaxBaseSens:0.000}",
                        "Range of tested candidates within the search's near-best uncertainty criterion. This is a practical tested range, not a continuous guarantee."),
                    ("Tested / competitive candidates", $"{searchSnapshot.TestedBaseSens.Count} / {searchSnapshot.CompetitiveBaseSens.Count}",
                        "Number of unique candidate Base Sens values tested and number that fell inside the competitive range."),
                    ("Search blocks / decisive steps", $"{searchSnapshot.SearchSteps} / {searchSnapshot.DecisiveSteps}",
                        "Number of search steps and steps that produced a decisive comparisonSnapshot."),
                    ("Change / direction flips", $"{searchSnapshot.ChangePercent:0.0}% / {searchSnapshot.DirectionFlips}",
                        "Recommended change from starting Base Sens, and the number of times the search direction reversed."),
                    ("Confirmation / search limit", $"{(searchSnapshot.Confirmed ? "CONFIRMED" : "NOT CONFIRMED")} / {(searchSnapshot.AtSearchLimit ? "AT LIMIT" : "WITHIN LIMIT")}",
                        "Whether a final comparison was confirmed and whether the search reached configured bounds."),
                    ("Aiming style / mousepad", $"{searchSnapshot.AimingStyle} / {searchSnapshot.MousepadWidthCm} cm",
                        "User-selected Wrist / Hybrid / Arm style and usable pad width. These constraints affect the Base Sens search domain, not the Raw Accel curve formula."),
                };
                foreach (var it in searchRows)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row(it.Label, it.Value, it.Help, r);
                    y += rowH;
                }
            }

            if (metrics.RawAccelComparison is { } comparisonSnapshot)
            {
                HeadingRow("FINAL BASE SENS COMPARISON", comparisonSnapshot.Confidence);
                var comparisonRows = new (string Label, string Value, string Help)[]
                {
                    ("Compared Base Sens A / B", $"{comparisonSnapshot.SensA:0.000} / {comparisonSnapshot.SensB:0.000}",
                        "Two Base Sens candidates in the final blind comparisonSnapshot. The imported Raw Accel profile and DPI remain fixed during this comparisonSnapshot."),
                    ("Suggested Base Sens", comparisonSnapshot.SuggestedBaseSens.ToString("0.000", CultureInfo.InvariantCulture),
                        "Base Sens suggested by the paired final comparisonSnapshot. It is not an absolute effective sensitivity for every movement speed."),
                    ("Winner / strength", $"{comparisonSnapshot.Winner} / {comparisonSnapshot.Strength}",
                        "Winning blind condition and strength category returned by the comparison algorithm."),
                    ("Difference / standard error", $"{comparisonSnapshot.Difference:0.###} / {comparisonSnapshot.StandardError:0.###}",
                        "Observed paired score difference and its standard error. Wider uncertainty means the candidate ranking is less decisive."),
                    ("Flick / Micro / Tracking T", $"{comparisonSnapshot.FlickT:0.###} / {comparisonSnapshot.MicroT:0.###} / {comparisonSnapshot.TrackT:0.###}",
                        "Task-specific comparison statistics. A large value in one task does not imply the same candidate wins the other tasks."),
                };
                foreach (var it in comparisonRows)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row(it.Label, it.Value, it.Help, r);
                    y += rowH;
                }
            }

            if (metrics.RawAccelAppliedMovement.Count > 0)
            {
                HeadingRow("RAW ACCEL PER-FRAME APPLIED MOVEMENT", $"{metrics.RawAccelAppliedMovement.Count:N0} SAMPLES");
                var currentRaw = FindRawAccelFrame(metrics.RawAccelAppliedMovement, t);
                if (currentRaw != null)
                {
                    var rawRows = new (string Label, string Value, string Help)[]
                    {
                        ("Task / Base Sens", $"{currentRaw.Task} / {currentRaw.BaseSens:0.000}", "Task phase and Base Sens active for this exact Raw Accel Sens Finder sample."),
                        ("Stage / block / target", $"{currentRaw.StageIndex + 1} / {currentRaw.BlockIndex + 1} / {currentRaw.TargetId}", "Search stage, randomized block and current target identifier."),
                        ("Applied ΔX / ΔY", $"{currentRaw.AppliedDx:0.##} / {currentRaw.AppliedDy:0.##}", "Godot ScreenRelative movement delivered to the game. It may already include Raw Accel transformation and is not raw physical HID."),
                        ("Observed delta speed", $"{currentRaw.AppliedDeltaMagnitudePerSecond:0.##} counts/s", "Observed ScreenRelative delta magnitude divided by wall-clock frame interval. It is not physical hand speed."),
                        ("Target error / radius", $"{currentRaw.TargetErrorDeg:0.###}° / {currentRaw.FocusRadiusDeg:0.###}°", "Angular crosshair error and target radius for the exact frame."),
                        ("On target / clicked", $"{(currentRaw.OnTarget ? "YES" : "NO")} / {(currentRaw.Clicked ? "YES" : "NO")}", "Whether aim was inside the target radius and whether a click was recorded on this frame."),
                        ("Frame rate / real Δt", $"{currentRaw.ObservedFrameRateHz:0.0} Hz / {currentRaw.RealFrameDeltaSeconds * 1000:0.00} ms", "Observed game frame rate and wall-clock interval measured with the high-resolution timer."),
                    };
                    foreach (var it in rawRows)
                    {
                        var r = new Rect2(x, y, w, rowH);
                        Row(it.Label, it.Value, it.Help, r);
                        y += rowH;
                    }
                }
            }

            if (metrics.RawAccelBlocks.Count > 0)
            {
                HeadingRow("RAW ACCEL BLOCK HISTORY", $"{metrics.RawAccelBlocks.Count} BLOCKS");
                foreach (var block in metrics.RawAccelBlocks.OrderBy(x => x.StageIndex).ThenBy(x => x.BlockIndex))
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row($"S{block.StageIndex + 1} · B{block.BlockIndex + 1} · {block.BlindLabel}",
                        $"Base {block.BaseSens:0.000} · score {block.Score:0.###}",
                        $"Flick samples {block.FlickSamples}; Micro samples {block.MicroSamples}; Tracking on-target {block.TrackingOnPercent:0.0}%; mean error {block.MeanErrorDeg:0.###}°; target radius {block.MeanTargetRadiusDeg:0.###}°; flick movement time {block.MeanFlickMovementTimeMs:0.##} ms; Micro settle {block.MicroSettleMs:0.##} ms; Micro overshoots {block.MicroOvershoots}; Micro exits {block.MicroExits}; mirrored {block.Mirrored}.",
                        r);
                    y += rowH;
                }
            }
            if (metrics.RawAccelTrials.Count > 0)
            {
                HeadingRow("RAW ACCEL TRIAL-LEVEL RESULTS", $"{metrics.RawAccelTrials.Count} TRIALS");
                foreach (var trial in metrics.RawAccelTrials)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row($"{trial.Task.ToUpperInvariant()} · S{trial.StageIndex + 1} B{trial.BlockIndex + 1}",
                        $"Base {trial.BaseSens:0.000} · {(trial.Hit ? "HIT" : "MISS")}",
                        $"Condition {trial.Condition}; target amplitude {trial.TargetAmplitudeDeg:0.###}°; radius {trial.TargetRadiusDeg:0.###}°; movement {trial.MovementTimeSeconds:0.###} s; error {trial.ErrorInTargetRadii:0.###} target radii; scored {trial.Scored}; misses before hit {trial.MissesBeforeHit}; overshot {trial.Overshot}; exits {trial.Exits}.",
                        r);
                    y += rowH;
                }
            }
            if (metrics.RawAccelStages.Count > 0)
            {
                HeadingRow("RAW ACCEL SEARCH STAGES", $"{metrics.RawAccelStages.Count} STAGES");
                foreach (var stage in metrics.RawAccelStages)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row($"STEP {stage.Step} · {(stage.Confirm ? "CONFIRM" : stage.Compare ? "COMPARE" : "SEARCH")}",
                        $"{stage.Sens0:0.000} / {stage.Sens1:0.000} · winner {stage.Winner}",
                        $"Centre {stage.Centre:0.000}; half-width {stage.HalfWidth:0.000}; difference {stage.Difference:0.###}; SE {stage.StandardError:0.###}; T {stage.TStatistic:0.###}; task T Flick/Micro/Track {stage.FlickT:0.###}/{stage.MicroT:0.###}/{stage.TrackT:0.###}; accuracy {stage.Accuracy:0.###}; samples F {stage.FlickN0}/{stage.FlickN1}, M {stage.MicroN0}/{stage.MicroN1}, T {stage.TrackN0}/{stage.TrackN1}.",
                        r);
                    y += rowH;
                }
            }
            // The read-only snapshot / driver-verification caveat is included in the profile and curve hover tooltips.
            y += 6 * k;
        }
        else if (metrics.RawAccelSensFinderProfile != null)
        {
            HeadingRow("RAW ACCEL SENS FINDER TELEMETRY", "SETTINGS.JSON PROFILE SNAPSHOT");
            var snapshot = metrics.RawAccelSensFinderProfile;
            var r = new Rect2(x, y, w, rowH);
            Row("X / Y Sync Speed", $"{snapshot.SyncSpeedX:0.###} / {snapshot.SyncSpeedY:0.###}",
                "Sync Speed is the reference speed in the Synchronous curve after the configured Domain weighting.", r);
            y += rowH;
        }
        else if (metrics.RawAccelRunTelemetry != null)
        {
            if (metrics.RawAccelAppliedMovement.Count > 0)
            {
                HeadingRow("RAW ACCEL PER-FRAME MOVEMENT", $"{metrics.RawAccelAppliedMovement.Count:N0} SAMPLES");
                var currentRaw = FindRawAccelFrame(metrics.RawAccelAppliedMovement, t);
                if (currentRaw != null)
                {
                    var r = new Rect2(x, y, w, rowH);
                    Row("Task / Base Sens", $"{currentRaw.Task} / {currentRaw.BaseSens:0.000}",
                        "Task phase and Base Sens active for this exact game-observed movement sample.", r);
                    y += rowH;
                    r = new Rect2(x, y, w, rowH);
                    Row("Stage / block / target", $"{currentRaw.StageIndex + 1} / {currentRaw.BlockIndex + 1} / {currentRaw.TargetId}",
                        "Stage, block and target identifiers, when the mode provides them.", r);
                    y += rowH;
                    r = new Rect2(x, y, w, rowH);
                    Row("Observed ΔX / ΔY", $"{currentRaw.AppliedDx:0.##} / {currentRaw.AppliedDy:0.##}",
                        "Godot ScreenRelative values may already include Raw Accel driver transformation; they are not raw physical HID counts.", r);
                    y += rowH;
                    r = new Rect2(x, y, w, rowH);
                    Row("Observed speed / frame Δt", $"{currentRaw.AppliedDeltaMagnitudePerSecond:0.##} counts/s / {currentRaw.RealFrameDeltaSeconds * 1000:0.00} ms",
                        "Observed delta magnitude divided by wall-clock frame interval. This is not physical hand speed.", r);
                    y += rowH;
                    r = new Rect2(x, y, w, rowH);
                    Row("Target error / radius / on-target", $"{currentRaw.TargetErrorDeg:0.###}° / {currentRaw.FocusRadiusDeg:0.###}° / {(currentRaw.OnTarget ? "YES" : "NO")}",
                        "Game-space angular target error and focus radius recorded for this frame.", r);
                    y += rowH;
                }
            }
            if (metrics.RawAccelEvents.Count > 0)
            {
                HeadingRow("RAW ACCEL SESSION EVENTS", $"{metrics.RawAccelEvents.Count} EVENTS");
                var eventOrder = sortedRawAccelEventIndices
                    ?? Enumerable.Range(0, metrics.RawAccelEvents.Count).ToList();
                int firstVisibleEvent = Math.Clamp((int)MathF.Floor((c.Position.Y - y) / rowH), 0, eventOrder.Count);
                int lastVisibleEvent = Math.Clamp((int)MathF.Ceiling((c.End.Y - y) / rowH), firstVisibleEvent, eventOrder.Count);
                for (int eventIndex = firstVisibleEvent; eventIndex < lastVisibleEvent; eventIndex++)
                {
                    var rawEvent = metrics.RawAccelEvents[eventOrder[eventIndex]];
                    var r = new Rect2(x, y + eventIndex * rowH, w, rowH);
                    Row($"{rawEvent.T:0.000}s · {rawEvent.Kind}", $"A {rawEvent.A:0.###} · B {rawEvent.B:0.###}",
                        "Original timestamped event payload from the per-run Raw Accel sidecar.", r);
                }
                y += eventOrder.Count * rowH;
            }
        }
        if (metrics.RawAccelTheoreticalCurve.Count == 0 && metrics.RawAccelSensFinderCurve.Count > 0)
        {
            HeadingRow("RAW ACCEL THEORETICAL SYNCHRONOUS CURVE", $"{metrics.RawAccelSensFinderCurve.Count} POINTS");
            Row("Speed ratio", "Horizontal / Vertical multiplier",
                "The X-axis is input speed divided by the matching axis Sync Speed. These are theoretical values from settings.json, not measured physical movement.", new Rect2(x, y, w, rowH));
            y += rowH;
            foreach (var point in metrics.RawAccelSensFinderCurve)
            {
                Row($"{point.InputSpeedSyncRatio:0.###}× Sync Speed",
                    $"{point.HorizontalMultiplier:0.000}× / {point.VerticalMultiplier:0.000}×",
                    "Instantaneous theoretical curve multipliers evaluated from the imported Synchronous profile. Input / Scale / Output time smoothing and the actual driver's stateful history are not inferred from this static curve point.",
                    new Rect2(x, y, w, rowH));
                y += rowH;
            }
        }

        if (metrics.RawAccelProfile == null && metrics.RawAccelSensFinderProfile == null)
        {
            var r = new Rect2(x, y, w, 36 * k);
            Row("Raw Accel profile", "No settings snapshot", metrics.RawAccelProfileStatus, r);
            y += 36 * k;
        }

        // y is the absolute content end after applying the current scroll offset. Undo that offset once
        // to recover the stable full content height; adding it again makes the scroll range grow while scrolling.
        metricsContentHeight = Math.Max(c.Size.Y, y - (c.Position.Y - metricsScroll));
        float maxMetricsScroll = Math.Max(0, metricsContentHeight - c.Size.Y);
        float clampedMetricsScroll = Mathf.Clamp(metricsScroll, 0, maxMetricsScroll);
        if (!Mathf.IsEqualApprox(clampedMetricsScroll, metricsScroll))
        {
            metricsScroll = clampedMetricsScroll;
            view.QueueRedraw();
        }
        if (metricsContentHeight > c.Size.Y)
        {
            float trackH = c.Size.Y - 10 * k;
            float thumbH = trackH * (c.Size.Y / metricsContentHeight);
            float thumbY = c.Position.Y + 5 * k + (trackH - thumbH) *
                (metricsScroll / Math.Max(1, metricsContentHeight - c.Size.Y));
            view.DrawRect(new Rect2(c.End.X - 3 * k, c.Position.Y + 5 * k, 2 * k, trackH), new Color(UiTheme.Text, 0.09f));
            view.DrawRect(new Rect2(c.End.X - 3 * k, thumbY, 2 * k, thumbH), new Color(UiTheme.Accent, 0.8f));
        }

        void DrawCurve(List<RawAccelCurveReference> points, Rect2 r, Color color)
        {
            if (points.Count < 2) return;
            double min = points.Min(p => p.RangeAdjustedMultiplier), max = points.Max(p => p.RangeAdjustedMultiplier);
            double span = Math.Max(0.001, max - min);
            float px = r.Size.X / (points.Count - 1);
            for (int i = 1; i < points.Count; i++)
            {
                float ax = r.Position.X + (i - 1) * px;
                float bx = r.Position.X + i * px;
                float ay = r.End.Y - 8 * k - (float)((points[i - 1].RangeAdjustedMultiplier - min) / span) * (r.Size.Y - 20 * k);
                float by = r.End.Y - 8 * k - (float)((points[i].RangeAdjustedMultiplier - min) / span) * (r.Size.Y - 20 * k);
                view.DrawLine(new Vector2(ax, ay), new Vector2(bx, by), color, 1.8f * k);
            }
        }
    }

    static object? ReadRange(object source, params string[] names)
    {
        foreach (string name in names)
        {
            var property = source.GetType().GetProperty(name);
            if (property != null) return property.GetValue(source);
        }
        return null;
    }

    static string DescribeRange(object range)
    {
        string Read(params string[] names)
        {
            foreach (string name in names)
            {
                var property = range.GetType().GetProperty(name);
                var value = property?.GetValue(range);
                if (value is IFormattable formatted)
                    return formatted.ToString("0.##", CultureInfo.InvariantCulture);
            }
            return "—";
        }
        return $"episodes {Read("EpisodeCount", "Episodes", "Count")} · on-target {Read("OnTargetPercentage", "OnTargetPercent")}% · " +
            $"mean error {Read("MeanAngularErrorDegrees", "MeanErrorDegrees", "MeanErrorDeg")}° · " +
            $"P95 {Read("P95AngularErrorDegrees", "P95ErrorDegrees", "P95ErrorDeg")}° · " +
            $"acquire {Read("MedianAcquisitionMilliseconds", "MedianAcquisitionMs")} ms · " +
            $"hit rate {Read("HitRatePercentage", "HitRatePercent")}%";
    }

    RawAccelAppliedSample? FindRawAccelFrame(List<RawAccelAppliedSample> samples, float time)
    {
        if (samples.Count == 0) return null;
        int lo = 0, hi = samples.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (samples[mid].T < time) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && Math.Abs(samples[lo - 1].T - time) < Math.Abs(samples[lo].T - time)) lo--;
        return samples[lo];
    }

    RunMetricFrame? FindMetricFrame(List<RunMetricFrame> samples, float time)
    {
        if (samples.Count == 0) return null;
        int lo = 0, hi = samples.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (samples[mid].T < time) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && Math.Abs(samples[lo - 1].T - time) < Math.Abs(samples[lo].T - time)) lo--;
        return samples[lo];
    }

    static string MetricFmt(double? value) => value.HasValue && double.IsFinite(value.Value)
        ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "—";

    void DrawMetricHoverTooltip()
    {
        if (string.IsNullOrWhiteSpace(hoverHelpTitle) || string.IsNullOrWhiteSpace(hoverHelpText) || hoverHelpRect == null) return;
        float width = Math.Min(280 * k, side.Size.X - 24 * k);
        float height = 88 * k;
        float x = mouse.X + 12 * k;
        float y = mouse.Y + 12 * k;
        if (x + width > side.End.X) x = mouse.X - width - 12 * k;
        if (y + height > side.End.Y) y = mouse.Y - height - 12 * k;
        x = Mathf.Clamp(x, side.Position.X + 8 * k, side.End.X - width - 8 * k);
        y = Mathf.Clamp(y, side.Position.Y + 8 * k, side.End.Y - height - 8 * k);
        var r = new Rect2(x, y, width, height);
        Gfx.Plate(view, r, 8 * k, new Color(0.035f, 0.055f, 0.08f, 0.99f), new Color(UiTheme.Accent, 0.85f));
        Gfx.TextFit(view, UiTheme.HudWide, hoverHelpTitle!, x + 10 * k, y + 18 * k,
            UiTheme.Fs(11, k), UiTheme.Accent, width - 20 * k);
        var lines = WrapHelp(hoverHelpText!, width - 20 * k, UiTheme.Fs(10.5f, k), 4);
        for (int i = 0; i < lines.Count; i++)
            Gfx.TextFit(view, UiTheme.Body, lines[i], x + 10 * k, y + (36 + 13 * i) * k,
                UiTheme.Fs(10.5f, k), UiTheme.Text, width - 20 * k);
    }

    List<string> WrapHelp(string text, float width, int fontSize, int maxLines)
    {
        var lines = new List<string>();
        string current = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && Gfx.TextW(UiTheme.Body, candidate, fontSize) > width)
            {
                lines.Add(current);
                current = word;
                if (lines.Count >= maxLines) break;
            }
            else current = candidate;
        }
        if (lines.Count < maxLines && current.Length > 0) lines.Add(current);
        if (lines.Count == maxLines && lines[^1].Length > 3 && Gfx.TextW(UiTheme.Body, lines[^1] + "…", fontSize) > width)
            lines[^1] = lines[^1][..Math.Max(1, lines[^1].Length - 2)] + "…";
        return lines;
    }

    float Section(string title, string right, float x, float y, float w)
    {
        int cs = UiTheme.Fs(13, k);
        float cy = y + 8 * k;
        view.DrawRect(new Rect2(x, cy - 3 * k, 6 * k, 6 * k), UiTheme.Accent);
        float tw = Gfx.TextW(UiTheme.HudWide, title, cs);
        Gfx.Text(view, UiTheme.HudWide, title, x + 14 * k, Gfx.Mid(cy, cs), cs, UiTheme.Dim);
        float rw = right.Length > 0 ? Gfx.TextW(UiTheme.HudWide, right, cs) + 12 * k : 0;
        if (right.Length > 0) Gfx.TextR(view, UiTheme.HudWide, right, x + w, Gfx.Mid(cy, cs), cs, UiTheme.Faint);
        float lx = x + 28 * k + tw, lw = w - 28 * k - tw - rw;
        if (lw > 4) view.DrawRect(new Rect2(lx, cy, lw, 1), new Color(UiTheme.Text, 0.1f));
        return y + 30 * k;
    }

    void Tile(Rect2 r, string caption, string value, string? sub, Color vc, string? help = null)
    {
        if (help != null && r.HasPoint(mouse))
        {
            hoverHelpTitle = caption;
            hoverHelpText = help;
            hoverHelpRect = r;
        }
        view.DrawRect(r, new Color(1, 1, 1, 0.035f));
        view.DrawRect(new Rect2(r.Position, new Vector2(2 * k, r.Size.Y)), new Color(UiTheme.Text, 0.2f));
        int cs = UiTheme.Fs(11, k), vs = UiTheme.Fs(28, k), ss = UiTheme.Fs(11, k);
        float pad = 10 * k;
        Gfx.TextFit(view, UiTheme.HudWide, caption, r.Position.X + pad, r.Position.Y + 8 * k + cs, cs, UiTheme.Dim, r.Size.X - pad * 2);
        float vy = r.Position.Y + (sub != null ? 44 * k : 52 * k);
        Gfx.TextFit(view, UiTheme.Display, value, r.Position.X + pad, vy, vs, vc, r.Size.X - pad * 2);
        if (sub != null) Gfx.TextFit(view, UiTheme.Body, sub, r.Position.X + pad, r.End.Y - 6 * k, ss, UiTheme.Dim, r.Size.X - pad * 2);
    }

    /// <summary>A big statistic: caption, value, note. Returns the next y.</summary>
    float Stat(float x, float y, float w, string caption, string value, string note, Color vc)
    {
        int cs = UiTheme.Fs(11, k), vs = UiTheme.Fs(34, k), ns = UiTheme.Fs(13, k);
        Gfx.TextFit(view, UiTheme.HudWide, caption, x, y + cs, cs, UiTheme.Dim, w);
        Gfx.TextFit(view, UiTheme.Display, value, x, y + cs + vs * 0.95f + 4 * k, vs, vc, w);
        Gfx.TextFit(view, UiTheme.Body, note, x, y + cs + vs + ns + 8 * k, ns, UiTheme.Dim, w);
        return y + cs + vs + ns + 24 * k;
    }

    static string Pct(float v) => float.IsNaN(v) ? "—" : $"{v:0}%";

    // ---------------- shots ----------------

    void ShotsTab(Rect2 c, TrialInfo? tr)
    {
        var I = ins!;
        int ls = UiTheme.Fs(12, k);
        float sq = Mathf.Min(c.Size.X * 0.56f, c.Size.Y - 30 * k);
        bool stack = c.Size.X - sq - 20 * k < 130 * k;
        if (stack) sq = Mathf.Min(c.Size.X, c.Size.Y * 0.55f);
        var box = new Rect2(c.Position.X, c.Position.Y, sq, sq);
        view.DrawRect(box, new Color(0.02f, 0.035f, 0.05f, 0.9f));
        view.DrawRect(box, new Color(UiTheme.Text, 0.12f), false, 1f);
        var o = box.GetCenter();
        const float range = 3f;
        float pr = sq / 2 / range; // px per target radius
        var enemy = Main.I?.EnemyColor ?? UiTheme.EnemyColors[0];
        view.DrawLine(new Vector2(box.Position.X, o.Y), new Vector2(box.End.X, o.Y), new Color(1, 1, 1, 0.07f), 1f);
        view.DrawLine(new Vector2(o.X, box.Position.Y), new Vector2(o.X, box.End.Y), new Color(1, 1, 1, 0.07f), 1f);
        view.DrawArc(o, pr * 2, 0, Mathf.Tau, 48, new Color(1, 1, 1, 0.07f), 1f, true);
        view.DrawCircle(o, pr, new Color(enemy, 0.16f));
        view.DrawArc(o, pr, 0, Mathf.Tau, 48, new Color(enemy, 0.8f), Mathf.Max(1, 1.5f * k), true);
        Gfx.Text(view, UiTheme.Body, "target", o.X + pr * 0.72f, o.Y - pr * 0.78f, UiTheme.Fs(11, k), new Color(enemy, 0.9f));
        float trT0 = tr?.T0 ?? -1, trT1 = tr?.TEnd + 0.1f ?? -1;
        // Scatter is a full recording, but the preview only needs one sample every few pixels at this zoom.
        // Keep the original list untouched for counts and analysis; cap drawing work at 800 points.
        int scatterStep = Math.Max(1, (I.Scatter.Count + 799) / 800);
        for (int scatterIndex = 0; scatterIndex < I.Scatter.Count; scatterIndex += scatterStep)
        {
            var s = I.Scatter[scatterIndex];
            var v = new Vector2(s.X, -s.Y);
            bool outside = v.Length() > range * 0.96f;
            if (outside) v = v.Normalized() * range * 0.96f;
            var p = o + v * pr;
            var col = s.Hit ? RewindData.HitColor : RewindData.MissColor;
            float r = 3.2f * k;
            bool mine = tr != null && s.T >= trT0 && s.T <= trT1;
            if (outside) view.DrawArc(p, r, 0, Mathf.Tau, 12, new Color(col, 0.8f), Mathf.Max(1, 1.2f * k), true);
            else view.DrawCircle(p, r, new Color(col, mine ? 1f : 0.7f));
            if (mine) view.DrawArc(p, r + 3 * k, 0, Mathf.Tau, 16, UiTheme.Text, Mathf.Max(1, 1.5f * k), true);
        }
        // legend under the box
        float ly = box.End.Y + 18 * k;
        float lx = box.Position.X;
        view.DrawCircle(new Vector2(lx + 4 * k, ly - ls * 0.35f), 3.5f * k, RewindData.HitColor);
        Gfx.Text(view, UiTheme.Body, "hit", lx + 12 * k, ly, ls, UiTheme.Dim);
        lx += 12 * k + Gfx.TextW(UiTheme.Body, "hit", ls) + 12 * k;
        view.DrawCircle(new Vector2(lx + 4 * k, ly - ls * 0.35f), 3.5f * k, RewindData.MissColor);
        Gfx.Text(view, UiTheme.Body, "miss", lx + 12 * k, ly, ls, UiTheme.Dim);
        lx += 12 * k + Gfx.TextW(UiTheme.Body, "miss", ls) + 12 * k;
        if (tr != null)
        {
            view.DrawArc(new Vector2(lx + 4 * k, ly - ls * 0.35f), 5 * k, 0, Mathf.Tau, 16, UiTheme.Text, Mathf.Max(1, 1.2f * k), true);
            Gfx.TextFit(view, UiTheme.Body, "this engagement", lx + 14 * k, ly, ls, UiTheme.Dim, box.End.X - lx - 14 * k + (stack ? 0 : 200 * k));
        }

        // numbers
        float sx = stack ? c.Position.X : box.End.X + 22 * k, sy = stack ? ly + 18 * k : c.Position.Y, sw = stack ? c.Size.X : c.End.X - sx;
        int hits = cachedScatterHitCount;
        float fb = I.FirstBulletAcc * 100f;
        if (stack)
        {
            // two columns
            float cw = (sw - 16 * k) / 2;
            Stat(sx, sy, cw, L.N("FIRST BULLET"), Pct(fb), L.F($"{I.FirstHits} of {I.FirstShots} hit"), fb >= 60 ? UiTheme.Good : UiTheme.Text);
            Stat(sx + cw + 16 * k, sy, cw, L.N("WHILE MOVING"), Pct(I.MovingShotPct), L.F($"{I.MovingShots} of {I.Shots} shots"), I.MovingShotPct > 15 ? UiTheme.Warn : UiTheme.Text);
            return;
        }
        sy = Stat(sx, sy, sw, L.N("FIRST BULLET"), Pct(fb), I.FirstShots > 0 ? L.F($"{I.FirstHits} of {I.FirstShots} first shots hit") : L.T("no first shots"), fb >= 60 ? UiTheme.Good : UiTheme.Text);
        sy = Stat(sx, sy, sw, L.N("SHOTS WHILE MOVING"), Pct(I.MovingShotPct), L.F($"{I.MovingShots} of {I.Shots} shots"), I.MovingShotPct > 15 ? UiTheme.Warn : UiTheme.Text);
        if (sy < c.End.Y - 60 * k && I.Scatter.Count > 0)
            Stat(sx, sy, sw, L.N("ALL SHOTS"), $"{100f * hits / I.Scatter.Count:0}%", L.F($"{hits} of {I.Scatter.Count} hit"), UiTheme.Text);
    }

    // ---------------- time to hit ----------------

    static readonly (string Name, string What, Color C)[] Phases =
    {
        (L.N("React"), L.N("target appears → you start moving"), new Color(0.35f, 0.8f, 0.95f)),
        (L.N("Flick"), L.N("the main movement"), new Color(0.45f, 0.55f, 1f)),
        (L.N("Settle"), L.N("small corrections until on it"), UiTheme.Warn),
        (L.N("Click"), L.N("on the target → the hit"), new Color(0.85f, 0.5f, 1f)),
    };

    void TtkTab(Rect2 c, TrialInfo? tr)
    {
        var tk = ins!.Ttk;
        float x = c.Position.X, w = c.Size.X, y = c.Position.Y;
        int cs = UiTheme.Fs(12, k), vs = UiTheme.Fs(34, k), bs = UiTheme.Fs(15, k), ns = UiTheme.Fs(13, k);
        float[] med = { tk.ReactMs, tk.FlickMs, tk.SettleMs, tk.ClickMs };
        float total = float.IsNaN(tk.TotalMs) ? med.Where(v => !float.IsNaN(v)).Sum() : tk.TotalMs;
        float[]? mine = null;
        if (tr is { Hit: true })
        {
            float D(float a, float b) => float.IsNaN(a) || float.IsNaN(b) || b < a ? float.NaN : (b - a) * 1000f;
            mine = new[] { D(tr.T0, tr.TOnset), D(tr.TOnset, tr.TPrimEnd), D(tr.TPrimEnd, tr.TOnTarget), D(tr.TOnTarget, tr.THit) };
            if (mine.All(float.IsNaN)) mine = null;
        }
        Gfx.Text(view, UiTheme.HudWide, "MEDIAN TIME TO HIT", x, y + cs, cs, UiTheme.Dim);
        Gfx.Text(view, UiTheme.Display, L.F($"{total:0} ms"), x, y + cs + vs + 2 * k, vs, UiTheme.Text);
        Gfx.TextR(view, UiTheme.Body, L.P(tk.N, $"over {tk.N} hit", $"over {tk.N} hits"), x + w, y + cs + vs + 2 * k, ns, UiTheme.Dim);
        y += cs + vs + 22 * k;

        float scale = Mathf.Max(1f, Mathf.Max(med.Where(v => !float.IsNaN(v)).Sum(), mine?.Where(v => !float.IsNaN(v)).Sum() ?? 0));
        y = Bar(x, y, w, 34 * k, med, scale, L.N("TYPICAL"));
        if (mine != null) y = Bar(x, y + 4 * k, w, 22 * k, mine, scale, L.N("THIS ENGAGEMENT"));
        y += 8 * k;

        for (int i = 0; i < 4; i++)
        {
            if (y + bs > c.End.Y) break;
            var (name, what, col) = Phases[i];
            view.DrawRect(new Rect2(x, y + bs * 0.15f, 12 * k, 12 * k), col);
            Gfx.Text(view, UiTheme.Body, name, x + 22 * k, y + bs, bs, UiTheme.Text);
            float nw = 90 * k;
            string val = float.IsNaN(med[i]) ? "—" : $"{med[i]:0} ms";
            float vw = Gfx.TextR(view, UiTheme.Hud, val, x + w, y + bs, bs, UiTheme.Text);
            Gfx.TextFit(view, UiTheme.Body, what, x + 22 * k + nw, y + bs, ns, UiTheme.Dim, w - 22 * k - nw - vw - 12 * k);
            y += bs + 14 * k;
        }
    }

    float Bar(float x, float y, float w, float h, float[] ms, float scale, string caption)
    {
        int cs = UiTheme.Fs(11, k), vs = UiTheme.Fs(12, k);
        Gfx.Text(view, UiTheme.HudWide, caption, x, y + cs, cs, UiTheme.Faint);
        y += cs + 6 * k;
        view.DrawRect(new Rect2(x, y, w, h), new Color(1, 1, 1, 0.04f));
        float bx = x;
        for (int i = 0; i < 4; i++)
        {
            if (float.IsNaN(ms[i]) || ms[i] <= 0) continue;
            float sw = w * ms[i] / scale;
            view.DrawRect(new Rect2(bx, y, Mathf.Max(1, sw - 1), h), Phases[i].C);
            string l = $"{ms[i]:0}";
            if (Gfx.TextW(UiTheme.Hud, l, vs) + 8 * k < sw && h >= 18 * k)
                Gfx.TextC(view, UiTheme.Hud, l, bx + sw / 2, Gfx.Mid(y + h / 2, vs), vs, new Color(0.03f, 0.05f, 0.07f));
            bx += sw;
        }
        return y + h + 12 * k;
    }

    // ---------------- flick directions ----------------

    void DirsTab(Rect2 c, TrialInfo? tr)
    {
        var I = ins!;
        int ls = UiTheme.Fs(12, k), bs = UiTheme.Fs(14, k);
        float sq = Mathf.Min(c.Size.X * 0.6f, c.Size.Y - 20 * k);
        bool stack = c.Size.X - sq - 20 * k < 140 * k;
        if (stack) sq = Mathf.Min(c.Size.X, c.Size.Y * 0.6f);
        var box = new Rect2(c.Position.X, c.Position.Y, sq, sq);
        var o = box.GetCenter();
        float R = sq / 2 - 24 * k;
        int maxN = Math.Max(1, I.SectorN.Max());
        view.DrawArc(o, R, 0, Mathf.Tau, 64, new Color(1, 1, 1, 0.1f), 1f, true);
        view.DrawArc(o, R * 0.5f, 0, Mathf.Tau, 48, new Color(1, 1, 1, 0.06f), 1f, true);
        int cur = tr != null && !float.IsNaN(tr.DirDeg) ? (int)MathF.Round(tr.DirDeg / 45f) % 8 : -1;
        for (int s = 0; s < 8; s++)
        {
            float a = s * Mathf.Pi / 4;
            var d = new Vector2(Mathf.Cos(a), -Mathf.Sin(a));
            view.DrawLine(o, o + d * R, new Color(1, 1, 1, 0.05f), 1f);
            int n = I.SectorN[s];
            if (n <= 0) continue;
            float len = R * (0.3f + 0.7f * Mathf.Sqrt((float)n / maxN));
            var col = SectorColor(I, s);
            Wedge(o, a, len, col, s == cur);
            float g = I.SectorGain[s];
            string l = float.IsNaN(g) ? $"{n}" : $"{(g - 1f) * 100f:+0;-0;0}%";
            var lp = o + d * (len + 14 * k);
            Gfx.TextC(view, UiTheme.Hud, l, lp.X, Gfx.Mid(lp.Y, ls), ls, UiTheme.Text);
        }
        // the crosshair at the centre
        view.DrawRect(new Rect2(o.X - 6 * k, o.Y - 1 * k, 12 * k, 2 * k), UiTheme.Text);
        view.DrawRect(new Rect2(o.X - 1 * k, o.Y - 6 * k, 2 * k, 12 * k), UiTheme.Text);

        float sx = stack ? c.Position.X : box.End.X + 20 * k, sy = stack ? box.End.Y + 10 * k : c.Position.Y + 4 * k, sw = stack ? c.Size.X : c.End.X - sx;
        void Key(Color col, string text)
        {
            view.DrawRect(new Rect2(sx, sy + ls * 0.1f, 12 * k, 12 * k), col);
            Gfx.TextFit(view, UiTheme.Body, text, sx + 20 * k, sy + ls, ls, UiTheme.Dim, sw - 20 * k);
            sy += ls + 12 * k;
        }
        Key(OverCol, L.N("mostly overshoot"));
        Key(ShortCol, L.N("mostly short"));
        Key(OkCol, L.N("about right"));
        sy += 4 * k;
        Gfx.TextFit(view, UiTheme.Body, "length = how many flicks", sx, sy + ls, ls, UiTheme.Faint, sw);
        sy += ls + 8 * k;
        Gfx.TextFit(view, UiTheme.Body, "% = past (+) or short (−)", sx, sy + ls, ls, UiTheme.Faint, sw);
        sy += ls + 18 * k;

        // the worst direction, in words
        int worst = -1;
        float worstOff = 0.08f;
        for (int s = 0; s < 8; s++)
        {
            float g = I.SectorGain[s];
            if (I.SectorN[s] < 2 || float.IsNaN(g)) continue;
            if (Mathf.Abs(g - 1f) > worstOff) { worstOff = Mathf.Abs(g - 1f); worst = s; }
        }
        string summary;
        if (worst < 0) summary = L.T(I.SectorN.Sum() < 6 ? "Not many flicks yet — play longer for a clearer picture." : "Your flicks land about right in every direction.");
        else
        {
            string dir = RewindData.SectorName(worst);
            float off = (I.SectorGain[worst] - 1f) * 100f;
            int fn = I.SectorN[worst];
            summary = I.SectorGain[worst] > 1
                ? L.F($"Flicks {dir} overshoot the most ({off:+0;-0}%, {fn} flicks).")
                : L.F($"Flicks {dir} fall short the most ({off:+0;-0}%, {fn} flicks).");
        }
        if (sy + bs < c.End.Y) Para(summary, sx, sy, sw, bs, UiTheme.Text, 4);
    }

    static readonly Color OverCol = new(1f, 0.42f, 0.4f), ShortCol = new(0.35f, 0.75f, 1f), OkCol = new(0.36f, 0.86f, 0.55f);

    static Color SectorColor(RunInsights I, int s)
    {
        int n = Math.Max(1, I.SectorN[s]);
        float over = (float)I.SectorOver[s] / n, under = (float)I.SectorUnder[s] / n;
        float g = I.SectorGain[s];
        if (!float.IsNaN(g) && I.SectorOver[s] + I.SectorUnder[s] == 0) return g > 1.08f ? OverCol : g < 0.92f ? ShortCol : OkCol;
        if (over > under + 0.15f) return OverCol;
        if (under > over + 0.15f) return ShortCol;
        return OkCol;
    }

    void Wedge(Vector2 o, float a, float len, Color c, bool current)
    {
        const int seg = 8;
        float half = Mathf.DegToRad(19f);
        Span<Vector2> p = stackalloc Vector2[seg + 2];
        p[0] = o;
        for (int i = 0; i <= seg; i++)
        {
            float aa = a - half + 2 * half * i / seg;
            p[i + 1] = o + new Vector2(Mathf.Cos(aa), -Mathf.Sin(aa)) * len;
        }
        view.FillPoly(p, new Color(c, current ? 0.95f : 0.7f));
        if (current)
        {
            Span<Vector2> q = stackalloc Vector2[seg + 3];
            p.CopyTo(q);
            q[seg + 2] = o;
            view.Polyline(q, UiTheme.Text, Mathf.Max(1, 1.5f * k), true);
        }
    }

    /// <summary>Word-wrapped paragraph (at most <paramref name="maxLines"/> lines). Translates <paramref name="text"/> once
    /// (L.T), then measures and draws the pieces as they are.</summary>
    void Para(string text, float x, float y, float w, int fs, Color c, int maxLines)
    {
        text = L.T(text);
        var line = "";
        int n = 0;
        foreach (var word in text.Split(' '))
        {
            string tryLine = line.Length == 0 ? word : line + " " + word;
            if (Gfx.RawW(UiTheme.Body, tryLine, fs) > w && line.Length > 0)
            {
                Gfx.TextRaw(view, UiTheme.Body, line, x, y + fs, fs, c);
                y += fs * 1.35f;
                if (++n >= maxLines) return;
                line = word;
            }
            else line = tryLine;
        }
        if (line.Length > 0) Gfx.TextRaw(view, UiTheme.Body, line, x, y + fs, fs, c);
    }
}

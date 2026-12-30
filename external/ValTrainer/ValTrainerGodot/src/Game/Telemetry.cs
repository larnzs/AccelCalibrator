using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
using ValTrainer.Core;

namespace ValTrainer.Game;

/// <summary>Per-frame aim sample. Angles in degrees; Focus* = where the current target is relative to the crosshair.</summary>
public struct FrameSample
{
    public float T;                 // seconds since the run started
    public float Yaw, Pitch;        // crosshair direction (view + recoil)
    public float Dx, Dy;            // raw mouse counts this frame
    public int FocusId;             // 0 = no target
    public float FocusYaw, FocusPitch; // target centre minus crosshair (+yaw = target is to the right, +pitch = above)
    public float FocusRadius;       // target angular radius (deg)
    public float Speed;             // player ground speed (m/s)
    public byte Flags;              // FrameFlags

    public float FocusErr => MathF.Sqrt(FocusYaw * FocusYaw + FocusPitch * FocusPitch);
    public bool Has(FrameFlags f) => (Flags & (byte)f) != 0;
}

[Flags]
public enum FrameFlags : byte { None = 0, Firing = 1, Ads = 2, Accurate = 4, Crouch = 8, Blind = 16, Alive = 32, Airborne = 64 }

/// <summary>One bullet. Err* = bullet direction minus target centre (deg), Zone -1 = miss.</summary>
public struct ShotSample
{
    public float T, Yaw, Pitch;
    public sbyte Zone;              // -1 miss, 0 head, 1 body, 2 legs
    public int FocusId;
    public float ErrYaw, ErrPitch, FocusRadius;
    public float Speed;
    public bool Accurate;
    public bool Hit => Zone >= 0;
    public float Err => MathF.Sqrt(ErrYaw * ErrYaw + ErrPitch * ErrPitch);
}

/// <summary>
/// Gameplay event. Kinds (A/B meaning):
/// target_spawn (id, angular distance from crosshair) · target_hit (id, ms since spawn) · target_expired (id) ·
/// kill (ms time-to-kill, 1 = headshot) · bot_seen (placement error deg, pitch error deg: + = crosshair too high) ·
/// stop (ms, 1 = counter-strafe) · died · flash (grade 0 dodged/1 partial/2 flashed, turn-away ms or -1) ·
/// spray_end (bullets, % on target) · spray_residual (vertical deg, horizontal deg; + = above / right of target) ·
/// reaction (ms) · early_click · round_won · round_lost ·
/// jump (horizontal speed m/s at take-off) · land (air time ms, fall height m from the highest point) · fall_damage (hp) ·
/// spot (Jump Peek: distance m, 1 = mid-jump)
/// </summary>
public sealed record TelemetryEvent(float T, string Kind, float A = 0, float B = 0);

/// <summary>Everything recorded during one run. Saved compactly so the coach can analyse recent sessions.</summary>
public sealed class RunTelemetry
{
    public string SessionId = Guid.NewGuid().ToString("N");
    public string Mode = "";
    public int Tier;
    public float Sens;
    public int Dpi;
    public string Weapon = "";
    public string Map = "";
    public DateTime When = DateTime.Now;
    public float Duration;
    public float HFov = PlayerView.HipHFov;
    /// <summary>Valorant's ADS/scoped sensitivity multiplier for this run's weapon (zoomed look = sens × mult / zoom).</summary>
    public float ZoomSensMult = 1f;
    /// <summary>Read-only Raw Accel settings.json snapshot captured when this run began; does not prove active driver assignment.</summary>
    public RawAccelSettingsService.Profile? RawAccelProfile;
    public RawAccelSettingsService.Device? RawAccelDevice;
    public string RawAccelProfileStatus = "Raw Accel settings have not been read for this run.";
    public string? RawAccelTelemetryFile;
    /// <summary>Compact per-run Raw Accel header; high-rate samples remain in the .ratt.json sidecar.</summary>
    public RawAccelRunTelemetryInfo? RawAccelRunTelemetry;
    public readonly List<FrameSample> Frames = new(16384);
    public readonly List<ShotSample> Shots = new(512);
    public readonly List<TelemetryEvent> Events = new(256);
    /// <summary>3D Rewind recording of this run (in memory after a run; loaded from the .vtr sidecar on demand).</summary>
    public Replay.ReplayRecording? Replay;
    /// <summary>The .vtt this run was loaded from (null for the run just played), to find its .vtr sidecar.</summary>
    public string? SourceFile;

    public static string Dir
    {
        get => Paths.DataSubDir("telemetry"); // Career / Coach source files.
    }

    /// <summary>Permanent archive for every non-Career run, including 2D timeline-only recordings.</summary>
    public static string ReplaysDir => Paths.DataSubDir("telemetry/replays");

    const int Magic = 0x31545456; // "VTT1"

    /// <summary>Where <see cref="Save"/> writes this run in <paramref name="dir"/>.</summary>
    /// <summary>Mode keys can carry an argument ("flashpeek:skye"); ':' and other invalid file-name characters become '-'.</summary>
    static string SafeName(string mode) => string.Concat(mode.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));

    public string FileIn(string dir)
    {
        string id = string.IsNullOrWhiteSpace(SessionId) ? Guid.NewGuid().ToString("N") : SessionId;
        string shortId = id.Length > 8 ? id[..8] : id;
        return Path.Combine(dir, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{When:yyyyMMdd_HHmmss_fff}_{SafeName(Mode)}_{shortId}.vtt"));
    }

    public string Save(string? dir = null, int keep = int.MaxValue)
    {
        dir ??= Dir;
        Directory.CreateDirectory(dir);
        var file = FileIn(dir);
        using (var bw = new BinaryWriter(File.Create(file)))
        {
            bw.Write(Magic);
            var meta = JsonSerializer.Serialize(new { SessionId, Mode, Tier, Sens, Dpi, Weapon, Map, When, Duration, HFov, ZoomSensMult,
                RawAccelProfile, RawAccelDevice, RawAccelProfileStatus, RawAccelTelemetryFile, RawAccelRunTelemetry });
            bw.Write(meta);
            bw.Write(Frames.Count);
            foreach (var f in Frames)
            {
                bw.Write(f.T); bw.Write(f.Yaw); bw.Write(f.Pitch); bw.Write(f.Dx); bw.Write(f.Dy);
                bw.Write(f.FocusId); bw.Write(f.FocusYaw); bw.Write(f.FocusPitch); bw.Write(f.FocusRadius); bw.Write(f.Speed); bw.Write(f.Flags);
            }
            bw.Write(Shots.Count);
            foreach (var s in Shots)
            {
                bw.Write(s.T); bw.Write(s.Yaw); bw.Write(s.Pitch); bw.Write(s.Zone); bw.Write(s.FocusId);
                bw.Write(s.ErrYaw); bw.Write(s.ErrPitch); bw.Write(s.FocusRadius); bw.Write(s.Speed); bw.Write(s.Accurate);
            }
            bw.Write(Events.Count);
            foreach (var e in Events) { bw.Write(e.T); bw.Write(e.Kind); bw.Write(e.A); bw.Write(e.B); }
        }
        // The 3D Rewind sidecar (.vtr) next to it; a failure only costs the 3D view of this run.
        if (Replay != null)
        {
            try { ValTrainer.Game.Replay.ReplayFile.Save(Replay, ValTrainer.Game.Replay.ReplayFile.SidecarOf(file)); }
            catch (Exception e) { Log.Error($"Saving the Rewind sidecar failed: {e.Message}"); }
        }
        // Replay history is permanent. Retention and deletion are explicit user-controlled actions only.
        return file;
    }

    /// <summary>Stable identity for legacy files whose VTT1 metadata predates SessionId.</summary>
    public static string LegacySessionId(string file)
    {
        string source = Path.GetFullPath(file).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(source));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    public static RunTelemetry? Load(string file)
    {
        try
        {
            using var br = new BinaryReader(File.OpenRead(file));
            if (br.ReadInt32() != Magic) return null;
            using var doc = JsonDocument.Parse(br.ReadString());
            var m = doc.RootElement;
            var t = new RunTelemetry
            {
                SessionId = m.TryGetProperty("SessionId", out var sid) && !string.IsNullOrWhiteSpace(sid.GetString())
                    ? sid.GetString()! : LegacySessionId(file),
                Mode = m.GetProperty("Mode").GetString() ?? "",
                Tier = m.GetProperty("Tier").GetInt32(),
                Sens = m.GetProperty("Sens").GetSingle(),
                Dpi = m.GetProperty("Dpi").GetInt32(),
                Weapon = m.GetProperty("Weapon").GetString() ?? "",
                Map = m.GetProperty("Map").GetString() ?? "",
                When = m.GetProperty("When").GetDateTime(),
                Duration = m.GetProperty("Duration").GetSingle(),
                HFov = m.TryGetProperty("HFov", out var hf) ? hf.GetSingle() : PlayerView.HipHFov,
                ZoomSensMult = m.TryGetProperty("ZoomSensMult", out var zm) ? zm.GetSingle() : 1f,
                RawAccelProfile = m.TryGetProperty("RawAccelProfile", out var rp) && rp.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelSettingsService.Profile>(rp.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                RawAccelDevice = m.TryGetProperty("RawAccelDevice", out var rd) && rd.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelSettingsService.Device>(rd.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                RawAccelProfileStatus = m.TryGetProperty("RawAccelProfileStatus", out var rs) ? rs.GetString() ?? "" : "No Raw Accel profile snapshot exists in this legacy Replay.",
                RawAccelTelemetryFile = m.TryGetProperty("RawAccelTelemetryFile", out var rat) ? rat.GetString() : null,
                RawAccelRunTelemetry = m.TryGetProperty("RawAccelRunTelemetry", out var rrt) && rrt.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelRunTelemetryInfo>(rrt.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                SourceFile = file, // its .vtr sidecar (3D Rewind) sits next to it
            };
            int n = br.ReadInt32();
            for (int i = 0; i < n; i++)
                t.Frames.Add(new FrameSample
                {
                    T = br.ReadSingle(), Yaw = br.ReadSingle(), Pitch = br.ReadSingle(), Dx = br.ReadSingle(), Dy = br.ReadSingle(),
                    FocusId = br.ReadInt32(), FocusYaw = br.ReadSingle(), FocusPitch = br.ReadSingle(), FocusRadius = br.ReadSingle(),
                    Speed = br.ReadSingle(), Flags = br.ReadByte(),
                });
            n = br.ReadInt32();
            for (int i = 0; i < n; i++)
                t.Shots.Add(new ShotSample
                {
                    T = br.ReadSingle(), Yaw = br.ReadSingle(), Pitch = br.ReadSingle(), Zone = br.ReadSByte(), FocusId = br.ReadInt32(),
                    ErrYaw = br.ReadSingle(), ErrPitch = br.ReadSingle(), FocusRadius = br.ReadSingle(), Speed = br.ReadSingle(), Accurate = br.ReadBoolean(),
                });
            n = br.ReadInt32();
            for (int i = 0; i < n; i++) t.Events.Add(new TelemetryEvent(br.ReadSingle(), br.ReadString(), br.ReadSingle(), br.ReadSingle()));
            return t;
        }
        catch { return null; }
    }

    /// <summary>Most recent saved Career runs (newest first); excludes the universal replay archive.</summary>
    public static IEnumerable<string> RecentFiles(int max = 80)
    {
        try { return Directory.GetFiles(Dir, "*.vtt").OrderByDescending(f => f).Take(max).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Every saved run with a timeline recording. No retention cap: this is the source of replay history.</summary>
    public static IReadOnlyList<string> ReplayFiles()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in new[] { Dir, ReplaysDir, Paths.DataSubDir("telemetry/sensfinder-replays") })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.vtt", SearchOption.TopDirectoryOnly))
                    found.Add(Path.GetFullPath(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"[replay-archive] could not list {dir}: {ex.Message}");
            }
        }
        return found.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }

    /// <summary>Reads just the .vtt header; large frame and shot arrays load only when the replay is opened.</summary>
    public static RunTelemetry? ReadHeader(string file)
    {
        try
        {
            using var br = new BinaryReader(File.OpenRead(file));
            if (br.ReadInt32() != Magic) return null;
            using var doc = JsonDocument.Parse(br.ReadString());
            var m = doc.RootElement;
            return new RunTelemetry
            {
                SessionId = m.TryGetProperty("SessionId", out var sid) && !string.IsNullOrWhiteSpace(sid.GetString())
                    ? sid.GetString()! : LegacySessionId(file),
                Mode = m.GetProperty("Mode").GetString() ?? "",
                Tier = m.GetProperty("Tier").GetInt32(),
                Sens = m.GetProperty("Sens").GetSingle(),
                Dpi = m.GetProperty("Dpi").GetInt32(),
                Weapon = m.GetProperty("Weapon").GetString() ?? "",
                Map = m.GetProperty("Map").GetString() ?? "",
                When = m.GetProperty("When").GetDateTime(),
                Duration = m.GetProperty("Duration").GetSingle(),
                HFov = m.TryGetProperty("HFov", out var hf) ? hf.GetSingle() : PlayerView.HipHFov,
                ZoomSensMult = m.TryGetProperty("ZoomSensMult", out var zm) ? zm.GetSingle() : 1f,
                RawAccelProfile = m.TryGetProperty("RawAccelProfile", out var rp) && rp.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelSettingsService.Profile>(rp.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                RawAccelDevice = m.TryGetProperty("RawAccelDevice", out var rd) && rd.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelSettingsService.Device>(rd.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                RawAccelProfileStatus = m.TryGetProperty("RawAccelProfileStatus", out var rs) ? rs.GetString() ?? "" : "No Raw Accel profile snapshot exists in this legacy Replay.",
                RawAccelTelemetryFile = m.TryGetProperty("RawAccelTelemetryFile", out var rat) ? rat.GetString() : null,
                RawAccelRunTelemetry = m.TryGetProperty("RawAccelRunTelemetry", out var rrt) && rrt.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<RawAccelRunTelemetryInfo>(rrt.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    : null,
                SourceFile = file,
            };
        }
        catch { return null; }
    }
}

/// <summary>A mode's current aim focus: what the player should be aiming at right now.</summary>
public readonly record struct AimFocus(int Id, Vector3 Point, float Radius);

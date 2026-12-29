using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ValTrainer.Game;

/// <summary>
/// Best-effort loopback link from a ValTrainer run to an active AccelCalibrator
/// recording. The per-frame source data stays in ValTrainer's own telemetry;
/// these small beacons provide a durable join key and QPC clock evidence.
/// </summary>
internal sealed class GameSessionLink : IDisposable
{
    const int Port = 47631;
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);

    readonly SessionAnalysisTelemetry telemetry;
    readonly UdpClient client;
    long lastHeartbeatTicks;
    bool disposed;

    public GameSessionLink(SessionAnalysisTelemetry telemetry)
    {
        this.telemetry = telemetry;
        client = new UdpClient(AddressFamily.InterNetwork);
        client.Client.Blocking = false;
        client.Connect(IPAddress.Loopback, Port);
        Send("game_session_start");
        lastHeartbeatTicks = Stopwatch.GetTimestamp();
    }

    public void Tick()
    {
        if (disposed) return;
        long now = Stopwatch.GetTimestamp();
        long intervalTicks = (long)(HeartbeatInterval.TotalSeconds * Stopwatch.Frequency);
        if (now - lastHeartbeatTicks < intervalTicks) return;
        Send("game_session_heartbeat", timestampTicks: now);
        lastHeartbeatTicks = now;
    }

    public void Finish(string status, string? exitReason)
    {
        if (disposed) return;
        Send("game_session_end", status, exitReason);
        Dispose();
    }

    void Send(string eventType, string? status = null, string? exitReason = null,
        long? timestampTicks = null)
    {
        if (disposed) return;
        long ticks = timestampTicks ?? Stopwatch.GetTimestamp();
        var payload = new Dictionary<string, object?>
        {
            ["schema_version"] = 2,
            ["event_type"] = eventType,
            ["timestamp_ns"] = SessionAnalysisTelemetry.QpcToNanoseconds(ticks),
            ["clock_domain"] = "windows_qpc",
            ["clock_frequency_hz"] = Stopwatch.Frequency,
            ["clock_timestamp_ticks"] = ticks,
            ["game_session_id"] = telemetry.SessionId,
            ["process_id"] = Environment.ProcessId,
            ["mode_key"] = telemetry.ModeKey,
            ["session_kind"] = telemetry.SessionKind,
            ["rawaccel_profile_name"] = telemetry.UserSelectedRawAccelProfile,
            ["rawaccel_base_sensitivity"] =
                telemetry.UserConfiguredRawAccelBaseSensitivity is { } baseSensitivity &&
                float.IsFinite(baseSensitivity) && baseSensitivity > 0
                    ? baseSensitivity
                    : null,
            ["status"] = status,
            ["exit_reason"] = exitReason is null
                ? null
                : exitReason.Length > 256 ? exitReason[..256] : exitReason,
        };
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            if (bytes.Length <= 8192) client.Send(bytes, bytes.Length);
        }
        catch (SocketException)
        {
            // The recorder may not be running. A later heartbeat can still link
            // the sessions if its loopback listener starts before the run ends.
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (System.Text.Json.JsonException) { }
        catch (ArgumentException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        client.Dispose();
    }
}

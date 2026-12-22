using System.Net.Sockets;
using System.Text;

namespace SubControlMAUI.Services;

public enum RtspProbeStatus
{
    Available,      // 200 OK        - stream is published and ready
    AuthRequired,   // 401           - path exists, credentials needed
    NotFound,       // 404           - no publisher on that path
    Unreachable,    // TCP connect failed / refused
    Timeout,        // no reply within the timeout
    Error           // anything unexpected
}

public readonly record struct RtspProbeResult(RtspProbeStatus Status, string Detail)
{
    /// <summary>True if the stream path exists (even if it needs credentials).</summary>
    public bool IsPresent => Status is RtspProbeStatus.Available or RtspProbeStatus.AuthRequired;
}

/// <summary>
/// Lightweight check that an RTSP path is actually being served, without
/// starting FFmpeg: opens a TCP connection and sends a single RTSP DESCRIBE.
/// MediaMTX answers 200 when the path has a ready publisher and 404 when not.
/// </summary>
public static class RtspProbe
{
    public static async Task<RtspProbeResult> CheckAsync(
        string host, int port, string path, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token);
            await using var stream = client.GetStream();

            if (!path.StartsWith('/')) path = "/" + path;

            var request =
                $"DESCRIBE rtsp://{host}:{port}{path} RTSP/1.0\r\n" +
                "CSeq: 1\r\n" +
                "Accept: application/sdp\r\n" +
                "User-Agent: SubControl-Probe\r\n\r\n";

            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);

            // Only the status line is needed
            var buffer = new byte[512];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(total), cts.Token);
                if (n == 0) break;
                total += n;
                if (Array.IndexOf(buffer, (byte)'\n', 0, total) >= 0) break;
            }

            var text = Encoding.ASCII.GetString(buffer, 0, total);
            var eol = text.IndexOf('\n');
            var statusLine = (eol >= 0 ? text[..eol] : text).Trim();

            var parts = statusLine.Split(' ', 3);
            if (parts.Length < 2 ||
                !parts[0].StartsWith("RTSP/", StringComparison.Ordinal) ||
                !int.TryParse(parts[1], out int code))
            {
                return new(RtspProbeStatus.Error, $"Unexpected reply: '{statusLine}'");
            }

            return code switch
            {
                200 => new(RtspProbeStatus.Available, "OK"),
                401 => new(RtspProbeStatus.AuthRequired, "Authentication required"),
                404 => new(RtspProbeStatus.NotFound, "Stream not found"),
                _ => new(RtspProbeStatus.Error, statusLine)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;   // caller cancelled — propagate
        }
        catch (OperationCanceledException)
        {
            return new(RtspProbeStatus.Timeout, "No response");
        }
        catch (SocketException ex)
        {
            return new(RtspProbeStatus.Unreachable, ex.Message);
        }
        catch (Exception ex)
        {
            return new(RtspProbeStatus.Error, ex.Message);
        }
    }
}
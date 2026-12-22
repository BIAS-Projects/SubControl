using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SubControlMAUI.Services;

public static class NetworkChecks
{
    /// <summary>
    /// ICMP ping. Retries once by default because the first echo after a
    /// network change (or ARP resolution) is sometimes lost.
    /// Accepts an IP address or a host name.
    /// </summary>
    public static async Task<(bool Reachable, string Detail)> PingAsync(
        string? host, TimeSpan timeout, int attempts = 2)
    {
        if (string.IsNullOrWhiteSpace(host))
            return (false, "No IP address configured");

        string detail = "No reply";

        for (int i = 1; i <= attempts; i++)
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(host, (int)timeout.TotalMilliseconds);

                if (reply.Status == IPStatus.Success)
                    return (true, $"{reply.RoundtripTime} ms");

                detail = reply.Status.ToString();   // TimedOut, DestinationHostUnreachable, ...
            }
            catch (Exception ex)
            {
                // PingException: e.g. host name couldn't be resolved
                detail = ex.InnerException?.Message ?? ex.Message;
            }
        }

        return (false, detail);
    }

    /// <summary>
    /// Opens (and immediately closes) a TCP connection to the real service port.
    /// More reliable than ICMP because firewalls often block echo requests but
    /// must allow the port you actually use.
    /// </summary>
    public static async Task<(bool Reachable, string Detail)> TcpConnectAsync(
        string? host, int port, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(host))
            return (false, "No IP address configured");

        using var cts = new CancellationTokenSource(timeout);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token);
            return (true, "OK");
        }
        catch (OperationCanceledException)
        {
            return (false, "Timed out");
        }
        catch (SocketException ex)
        {
            // ConnectionRefused = machine is up but nothing listening on that port
            return (false, ex.SocketErrorCode.ToString());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
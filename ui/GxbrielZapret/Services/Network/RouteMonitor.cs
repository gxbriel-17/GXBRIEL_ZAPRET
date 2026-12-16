using System.Net;
using System.Net.NetworkInformation;

namespace GxbrielZapret.Services.Network;

internal sealed record RouteSample(int Hop, IPAddress? Address, IPStatus Status, long? LatencyMs);

internal static class RouteMonitor
{
    // ICMP probes can be filtered or rate limited. Intermediate timeouts do not prove traffic loss.
    public static async Task<IReadOnlyList<RouteSample>> TraceAsync(IPAddress destination, CancellationToken ct)
    {
        var samples = new List<RouteSample>();
        using var ping = new Ping();
        for (int ttl = 1; ttl <= 30; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(destination, TimeSpan.FromMilliseconds(700),
                    new byte[32], new PingOptions(ttl, false), ct).ConfigureAwait(false);
                samples.Add(new(ttl, reply.Status == IPStatus.TimedOut ? null : reply.Address,
                    reply.Status, reply.Status == IPStatus.Success || reply.Status == IPStatus.TtlExpired ? reply.RoundtripTime : null));
                if (reply.Status == IPStatus.Success) break;
            }
            catch (PingException) { samples.Add(new(ttl, null, IPStatus.Unknown, null)); }
            catch (ArgumentException) { samples.Add(new(ttl, null, IPStatus.Unknown, null)); break; }
        }
        return samples;
    }

    public static async Task<IReadOnlyList<long?>> MeasureAsync(IPAddress destination, int count, CancellationToken ct)
    {
        var samples = new List<long?>();
        using var ping = new Ping();
        for (int i = 0; i < Math.Clamp(count, 1, 300); i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(destination, TimeSpan.FromMilliseconds(1000),
                    new byte[32], new PingOptions(), ct).ConfigureAwait(false);
                samples.Add(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
            }
            catch (PingException) { samples.Add(null); }
            if (i + 1 < count) await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        return samples;
    }

    // Repeated TTL probes follow the actual destination route. Results are grouped by hop
    // and responder because load balancing may change the address at a given TTL.
    public static async Task<IReadOnlyList<RouteSample>> MonitorAsync(IPAddress destination, int rounds, CancellationToken ct)
    {
        var all = new List<RouteSample>();
        for (int i = 0; i < Math.Clamp(rounds, 1, 5); i++)
        {
            ct.ThrowIfCancellationRequested();
            all.AddRange(await TraceAsync(destination, ct).ConfigureAwait(false));
            if (i + 1 < rounds) await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        return all;
    }
}

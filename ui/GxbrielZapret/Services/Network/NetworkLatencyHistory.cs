using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace GxbrielZapret.Services.Network;

internal enum LatencySource { Icmp, TcpConnect }
internal sealed record NetworkLatencySample(DateTimeOffset Timestamp, LatencySource Source, long? LatencyMs, string Status)
{
    public bool IsSpike => LatencyMs >= 500;
}

// Keeps failed probes alongside successful ones so charts and reports preserve gaps.
internal sealed class NetworkLatencyHistory(int capacity = 300)
{
    private readonly List<NetworkLatencySample> samples = [];
    public IReadOnlyList<NetworkLatencySample> Samples => samples;
    public void Add(NetworkLatencySample sample)
    {
        samples.Add(sample);
        int excess = samples.Count - Math.Max(1, capacity);
        if (excess > 0) samples.RemoveRange(0, excess);
    }
    public void Clear() => samples.Clear();
}

internal static class NetworkLatencyProbe
{
    public static async Task<NetworkLatencySample> IcmpAsync(IPAddress address, CancellationToken ct)
    {
        var timestamp = DateTimeOffset.UtcNow;
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(1000),
                new byte[32], new PingOptions(), ct).ConfigureAwait(false);
            return new(timestamp, LatencySource.Icmp, reply.Status == IPStatus.Success ? reply.RoundtripTime : null, reply.Status.ToString());
        }
        catch (PingException) { return new(timestamp, LatencySource.Icmp, null, "PingError"); }
    }

    public static async Task<NetworkLatencySample> TcpAsync(IPAddress address, int port, CancellationToken ct)
    {
        var timestamp = DateTimeOffset.UtcNow;
        using var client = new TcpClient(address.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var timer = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
            return new(timestamp, LatencySource.TcpConnect, timer.ElapsedMilliseconds, "Connected");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return new(timestamp, LatencySource.TcpConnect, null, "Timeout"); }
        catch (SocketException ex)
        { return new(timestamp, LatencySource.TcpConnect, null, ex.SocketErrorCode.ToString()); }
    }
}

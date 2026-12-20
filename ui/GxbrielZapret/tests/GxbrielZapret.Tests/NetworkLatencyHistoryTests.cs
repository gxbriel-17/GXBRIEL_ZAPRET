using System.Net;
using System.Net.Sockets;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class NetworkLatencyHistoryTests
{
    [Fact]
    public void HistoryKeepsFailuresAndEvictsOldest()
    {
        var history = new NetworkLatencyHistory(2);
        var time = DateTimeOffset.UtcNow;
        history.Add(new(time, LatencySource.Icmp, 499, "Success"));
        history.Add(new(time.AddSeconds(1), LatencySource.Icmp, null, "TimedOut"));
        history.Add(new(time.AddSeconds(2), LatencySource.TcpConnect, 500, "Connected"));
        Assert.Equal(2, history.Samples.Count);
        Assert.Null(history.Samples[0].LatencyMs);
        Assert.False(history.Samples[0].IsSpike);
        Assert.True(history.Samples[1].IsSpike);
        history.Clear();
        Assert.Empty(history.Samples);
    }

    [Fact]
    public async Task TcpProbeMeasuresLocalConnectionAndHonorsCancellation()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var sample = await NetworkLatencyProbe.TcpAsync(IPAddress.Loopback, port, CancellationToken.None);
            using var accepted = await listener.AcceptTcpClientAsync();
            Assert.Equal(LatencySource.TcpConnect, sample.Source);
            Assert.Equal("Connected", sample.Status);
            Assert.NotNull(sample.LatencyMs);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                NetworkLatencyProbe.TcpAsync(IPAddress.Loopback, port, cts.Token));
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ScopedHealthChecksKeepSeparateTimestamps()
    {
        using var monitor = new ServiceHealthMonitor(
            _ => Task.FromResult((true, "Discord")),
            _ => Task.FromResult((true, "YouTube")));
        var first = await monitor.ProbeAllAsync(CancellationToken.None, AutoScope.Discord);
        Assert.NotEqual(default, first.DiscordCheckedUtc);
        Assert.Equal(default, first.YouTubeCheckedUtc);
        var second = await monitor.ProbeAllAsync(CancellationToken.None, AutoScope.YouTube);
        Assert.Equal(first.DiscordCheckedUtc, second.DiscordCheckedUtc);
        Assert.NotEqual(default, second.YouTubeCheckedUtc);
        monitor.Reset();
        Assert.Equal(default, monitor.GetSnapshot().DiscordCheckedUtc);
        Assert.Equal(default, monitor.GetSnapshot().YouTubeCheckedUtc);
    }
}

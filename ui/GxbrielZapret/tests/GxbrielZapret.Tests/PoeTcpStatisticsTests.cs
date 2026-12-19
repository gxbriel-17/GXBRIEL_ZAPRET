using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public class PoeTcpStatisticsTests
{
    [Fact]
    public void CountsSpikesAndKeepsJitterInTimeOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var samples = new long[] { 10, 1000, 20, 2000 }.Select(ms =>
            new Poe2ProbeSample(now, "192.0.2.1", 6112, ms, true, ms >= 500)).ToArray();
        var stats = PoeTcpStatistics.Calculate(samples);
        Assert.Equal(2, stats.Spikes500);
        Assert.Equal(2, stats.Spikes1000);
        Assert.Equal(1, stats.Spikes2000);
        Assert.Equal((990d + 980 + 1980) / 3, stats.JitterMs!.Value, 5);
        Assert.Null(stats.P95Ms);
        Assert.DoesNotContain("192.0.2.1", PoeTcpStatistics.Export(samples, true));
    }
}

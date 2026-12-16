using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class Poe2DiagnosticsTests
{
    [Fact]
    public void ParseClientLogLines_ExtractsAuthInstanceAndErrors()
    {
        string[] lines =
        [
            "2026/12/08 11:11:33 3079250 4f3e4d2c [INFO Client 18056] Async connecting to sto.login.pathofexile2.com:21261",
            "2026/12/08 11:11:55 3101406 6746b8fd [INFO Client 18056] Ошибка подключения к серверу авторизации.",
            "2026/12/08 11:15:10 3300000 11223344 [INFO Client 18056] Connecting to instance server at 134.168.255.8:6112"
        ];

        var events = Poe2DiagnosticsService.ParseClientLogLines(lines);

        Assert.Equal(3, events.Count);
        Assert.Equal("AuthConnect", events[0].Kind);
        Assert.Equal("sto.login.pathofexile2.com", events[0].TargetHostOrIp);
        Assert.Equal(21261, events[0].Port);

        Assert.Equal("ConnectionError", events[1].Kind);

        Assert.Equal("InstanceConnect", events[2].Kind);
        Assert.Equal("134.168.255.8", events[2].TargetHostOrIp);
        Assert.Equal(6112, events[2].Port);
    }

    [Fact]
    public void AnalyzeCause_DetectsLocalDnsProxyConflict_WhenDnsProxyAndSynSent()
    {
        var cause = Poe2DiagnosticsService.AnalyzeCause([], hasLocalDnsProxy: true, authStuckSynSent: true);
        Assert.Equal(Poe2ProbableCause.LocalDnsProxyConflict, cause);
    }

    [Fact]
    public void AnalyzeCause_DetectsTransitOrServerSpike_WhenLatencyExceedsThreshold()
    {
        var samples = new[]
        {
            new Poe2ProbeSample(DateTimeOffset.UtcNow, "134.168.255.8", 6112, 42, true, false),
            new Poe2ProbeSample(DateTimeOffset.UtcNow, "134.168.255.8", 6112, 2450, true, true)
        };

        var cause = Poe2DiagnosticsService.AnalyzeCause(samples, hasLocalDnsProxy: false, authStuckSynSent: false);
        Assert.Equal(Poe2ProbableCause.TransitOrServerSpike, cause);
    }

    [Fact]
    public void AnalyzeCause_ReturnsHealthy_WhenAllSamplesLowLatency()
    {
        var samples = new[]
        {
            new Poe2ProbeSample(DateTimeOffset.UtcNow, "134.168.255.8", 6112, 35, true, false),
            new Poe2ProbeSample(DateTimeOffset.UtcNow, "134.168.255.8", 6112, 41, true, false)
        };

        var cause = Poe2DiagnosticsService.AnalyzeCause(samples, hasLocalDnsProxy: false, authStuckSynSent: false);
        Assert.Equal(Poe2ProbableCause.Healthy, cause);
    }

    [Fact]
    public void FormatTraceSummary_FormatsHopsAndTimeouts()
    {
        var hops = new[]
        {
            new Poe2HopSample(1, "192.168.0.1", 1, false),
            new Poe2HopSample(2, "*", null, true),
            new Poe2HopSample(3, "134.168.255.8", 42, false)
        };

        string text = Poe2DiagnosticsService.FormatTraceSummary(hops);
        Assert.Contains("1:192.168.0.1(1мс)", text);
        Assert.Contains("2:*", text);
        Assert.Contains("3:134.168.255.8(42мс)", text);
    }
}

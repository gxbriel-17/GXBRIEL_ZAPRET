using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class StrategyStabilityRankerTests
{
    [Fact]
    public void SelectWinner_PrefersReliableThreeOfThreeOverFastOneOfThree()
    {
        var fastFlaky = new StrategyStabilitySample("fast-flaky", 1, 3, 5, 5, 95.0, 50);
        var reliable = new StrategyStabilitySample("reliable", 3, 3, 5, 5, 45.0, 300);

        var winner = StrategyStabilityRanker.SelectWinner(new[] { fastFlaky, reliable });
        Assert.NotNull(winner);
        Assert.Equal("reliable", winner.Fingerprint);
        Assert.True(winner.IsFullyReliableWork);
        Assert.False(fastFlaky.IsFullyReliableWork);
    }

    [Fact]
    public void SelectWinner_UsesThroughputAndValidLatencyWhenStabilityTies()
    {
        var slow = new StrategyStabilitySample("slow", 3, 3, 5, 5, 20.0, 120);
        var fast = new StrategyStabilitySample("fast", 3, 3, 5, 5, 80.0, 90);
        var invalidRtt = new StrategyStabilitySample("invalid-rtt", 3, 3, 5, 5, 80.0, 0);

        var winner = StrategyStabilityRanker.SelectWinner(new[] { slow, invalidRtt, fast });
        Assert.NotNull(winner);
        Assert.Equal("fast", winner.Fingerprint);
    }
}

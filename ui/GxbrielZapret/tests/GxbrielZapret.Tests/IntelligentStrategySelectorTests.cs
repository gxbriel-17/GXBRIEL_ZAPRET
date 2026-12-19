using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class IntelligentStrategySelectorTests
{
    [Fact]
    public void PrefersStableStrategyOverLowerAverageWithSpikes()
    {
        var profiles = IntelligentStrategySelector.DefaultProfiles.Where(p => p.Target == OptimizationTarget.Poe2);
        var samples = new[]
        {
            new StrategyQualitySample("low-average-spiky", OptimizationTarget.Poe2, [24, 25, 23, 1900, 2200], 0, 0),
            new StrategyQualitySample("stable", OptimizationTarget.Poe2, [57, 58, 56, 60, 59], 0, 0)
        };
        var ranked = IntelligentStrategySelector.Rank(samples, profiles);
        Assert.Equal("stable", ranked[0].StrategyId);
        Assert.True(ranked[0].P95Ms < ranked[1].P95Ms);
    }

    [Fact]
    public void UserPriorityCanFavorPoeOverYouTube()
    {
        var samples = new[]
        {
            new StrategyQualitySample("youtube-only", OptimizationTarget.YouTube, [20, 20], 0, 0, 100, 80),
            new StrategyQualitySample("poe", OptimizationTarget.Poe2, [50, 50], 0, 0)
        };
        var ranked = IntelligentStrategySelector.Rank(samples, IntelligentStrategySelector.DefaultProfiles,
            new Dictionary<OptimizationTarget, double> { [OptimizationTarget.Poe2] = 3, [OptimizationTarget.YouTube] = 1 });
        Assert.Equal("poe", ranked[0].StrategyId);
    }

    [Fact]
    public void HysteresisDoesNotSwitchForTinyImprovement()
    {
        var ranked = new[]
        {
            new StrategyQualityScore("new", 101, 0, 0, 0, 0, 0, 0, ""),
            new StrategyQualityScore("current", 100, 0, 0, 0, 0, 0, 0, "")
        };
        Assert.Equal("current", IntelligentStrategySelector.SelectWithHysteresis(ranked, "current"));
    }

    [Fact]
    public void JitterPreservesTemporalOrder_AndSkipsNegativeGaps()
    {
        var profile = IntelligentStrategySelector.DefaultProfiles.First(p => p.Target == OptimizationTarget.Poe2);
        var alternating = IntelligentStrategySelector.Score(
            new StrategyQualitySample("alt", OptimizationTarget.Poe2, [10, -1, 100, 10, 100], 20, 0),
            profile);
        var grouped = IntelligentStrategySelector.Score(
            new StrategyQualitySample("grp", OptimizationTarget.Poe2, [10, 10, 100, 100], 0, 0),
            profile);

        Assert.Equal(90, alternating.JitterMs);
        Assert.Equal(30, grouped.JitterMs);
        Assert.Equal(alternating.MedianMs, grouped.MedianMs);
        Assert.Equal(alternating.P95Ms, grouped.P95Ms);
    }

    [Fact]
    public void EmptyLatencies_ReturnsFallbackPercentileAndZeroJitter()
    {
        var profile = IntelligentStrategySelector.DefaultProfiles.First(p => p.Target == OptimizationTarget.Poe2);
        var empty = IntelligentStrategySelector.Score(
            new StrategyQualitySample("empty", OptimizationTarget.Poe2, [-1, -1], 100, 1),
            profile);

        Assert.Equal(0, empty.JitterMs);
        Assert.Equal(10000, empty.MedianMs);
    }
}

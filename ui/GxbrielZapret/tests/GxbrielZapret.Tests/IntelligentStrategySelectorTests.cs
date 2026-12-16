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
}

using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class StrategyScoringTests
{
    [Fact]
    public void RankCandidates_PrefersStableStrategy_OverLowMedianWithCriticalSpikes()
    {
        var priorities = new[]
        {
            new PriorityServiceProfile(PriorityServiceKind.Poe2, "Path of Exile 2", ServiceOptimizationGoal.LatencyAndLoss, 100, true)
        };

        // Strategy #2: 24 ms median, but 1900 ms and 2200 ms spikes
        var strat2Samples = new Dictionary<PriorityServiceKind, IReadOnlyList<ServiceMetricSample>>
        {
            [PriorityServiceKind.Poe2] =
            [
                new(24, true), new(25, true), new(23, true), new(1900, true),
                new(28, true), new(24, true), new(2200, true)
            ]
        };

        // Strategy #5: ~58 ms stable, no spikes
        var strat5Samples = new Dictionary<PriorityServiceKind, IReadOnlyList<ServiceMetricSample>>
        {
            [PriorityServiceKind.Poe2] =
            [
                new(57, true), new(58, true), new(56, true), new(60, true),
                new(57, true), new(59, true), new(58, true)
            ]
        };

        var ranked = StrategyScoringEngine.RankCandidates(
            priorities,
            [
                ("s2", "Стратегия #2", strat2Samples),
                ("s5", "Стратегия #5", strat5Samples)
            ]);

        Assert.Equal(2, ranked.Count);
        Assert.Equal("s5", ranked[0].StrategyId);
        Assert.True(ranked[0].TotalScore > ranked[1].TotalScore);
    }

    [Fact]
    public void RankCandidates_RespectsUserPriorityWeights()
    {
        var priorities = new[]
        {
            new PriorityServiceProfile(PriorityServiceKind.Poe2, "Path of Exile 2", ServiceOptimizationGoal.LatencyAndLoss, 100, true),
            new PriorityServiceProfile(PriorityServiceKind.YouTube, "YouTube", ServiceOptimizationGoal.SpeedAndStability, 20, true)
        };

        // Strategy A: great for PoE 2, mediocre for YouTube
        var stratA = new Dictionary<PriorityServiceKind, IReadOnlyList<ServiceMetricSample>>
        {
            [PriorityServiceKind.Poe2] = [new(30, true), new(32, true), new(31, true)],
            [PriorityServiceKind.YouTube] = [new(250, true, 1200), new(260, true, 1100)]
        };

        // Strategy B: great for YouTube, bad for PoE 2
        var stratB = new Dictionary<PriorityServiceKind, IReadOnlyList<ServiceMetricSample>>
        {
            [PriorityServiceKind.Poe2] = [new(180, true), new(650, true), new(200, true)],
            [PriorityServiceKind.YouTube] = [new(40, true, 15000), new(42, true, 16000)]
        };

        var ranked = StrategyScoringEngine.RankCandidates(
            priorities,
            [
                ("a", "PoE2-focused", stratA),
                ("b", "YouTube-focused", stratB)
            ]);

        Assert.Equal("a", ranked[0].StrategyId);
    }
}

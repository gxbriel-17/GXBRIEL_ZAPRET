using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class StrategyOptimizationCoordinatorTests
{
    [Fact]
    public async Task RunsEveryStrategyAgainstEverySelectedTargetAndChoosesStableWinner()
    {
        var coordinator = new StrategyOptimizationCoordinator();
        var calls = new List<(string Strategy, OptimizationTarget Target)>();
        var result = await coordinator.OptimizeAsync(
            new(["fast", "stable"], [OptimizationTarget.Poe2, OptimizationTarget.YouTube]),
            (strategy, target, _) =>
            {
                calls.Add((strategy, target));
                var values = strategy == "fast" ? new long[] { 20, 20, 1900 } : new long[] { 55, 56, 57 };
                return Task.FromResult(new StrategyQualitySample(strategy, target, values, 0, 0, 100, target == OptimizationTarget.YouTube ? 50 : 0));
            });
        Assert.Equal(4, calls.Count);
        Assert.Equal("stable", result.SelectedStrategyId);
        Assert.Single(coordinator.History);
    }
    [Fact]
    public async Task MissingMeasurementsCannotWin()
    {
        var result = await new StrategyOptimizationCoordinator().OptimizeAsync(
            new(["missing"], [OptimizationTarget.Poe2], CurrentStrategyId: "missing"),
            (id, target, _) => Task.FromResult(new StrategyQualitySample(id, target, [], 0, 0)));
        Assert.Null(result.SelectedStrategyId);
        Assert.Empty(result.Ranking);
    }
}

using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class StrategyLifecycleOptimizerTests
{
    [Fact]
    public async Task AppliesBeforeEachProbeAndLimitsCandidates()
    {
        var events = new List<string>();
        var optimizer = new StrategyLifecycleOptimizer();
        var result = await optimizer.RunAsync(
            new(["a", "b", "c"], [OptimizationTarget.Poe2]),
            async (id, _) => { events.Add($"apply:{id}"); await Task.CompletedTask; },
            (id, target, _) =>
            {
                events.Add($"probe:{id}:{target}");
                return Task.FromResult(new StrategyQualitySample(id, target, [50, 51, 49], 0, 0));
            },
            new StrategyLifecycleOptions(TimeSpan.Zero, 2));
        Assert.Equal(2, result.Ranking.Count);
        Assert.Equal(["apply:a", "probe:a:Poe2", "apply:b", "probe:b:Poe2"], events);
    }
}

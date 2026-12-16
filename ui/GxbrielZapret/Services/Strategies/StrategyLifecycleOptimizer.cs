namespace GxbrielZapret.Services.Strategies;

public sealed record StrategyLifecycleOptions(TimeSpan StabilizationDelay, int MaxStrategies = 8);

/// <summary>Runs real strategy transitions and application probes through injected engine callbacks.</summary>
public sealed class StrategyLifecycleOptimizer
{
    private readonly StrategyOptimizationCoordinator _coordinator;
    public StrategyLifecycleOptimizer(StrategyOptimizationCoordinator? coordinator = null) => _coordinator = coordinator ?? new();

    public Task<StrategyOptimizationResult> RunAsync(
        StrategyOptimizationRequest request,
        Func<string, CancellationToken, Task> applyStrategy,
        Func<string, OptimizationTarget, CancellationToken, Task<StrategyQualitySample>> probe,
        StrategyLifecycleOptions? options = null,
        IProgress<StrategyOptimizationProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(applyStrategy);
        ArgumentNullException.ThrowIfNull(probe);
        return RunCoreAsync(request, applyStrategy, probe, options ?? new(TimeSpan.FromSeconds(3)), progress, ct);
    }

    private async Task<StrategyOptimizationResult> RunCoreAsync(
        StrategyOptimizationRequest request,
        Func<string, CancellationToken, Task> applyStrategy,
        Func<string, OptimizationTarget, CancellationToken, Task<StrategyQualitySample>> probe,
        StrategyLifecycleOptions options,
        IProgress<StrategyOptimizationProgress>? progress,
        CancellationToken ct)
    {
        var ids = request.StrategyIds.Distinct(StringComparer.OrdinalIgnoreCase).Take(Math.Max(1, options.MaxStrategies)).ToArray();
        var bounded = request with { StrategyIds = ids };
        async Task<StrategyQualitySample> ProbeAfterApply(string strategy, OptimizationTarget target, CancellationToken token)
        {
            await applyStrategy(strategy, token).ConfigureAwait(false);
            if (options.StabilizationDelay > TimeSpan.Zero)
                await Task.Delay(options.StabilizationDelay, token).ConfigureAwait(false);
            return await probe(strategy, target, token).ConfigureAwait(false);
        }
        return await _coordinator.OptimizeAsync(bounded, ProbeAfterApply, progress, ct).ConfigureAwait(false);
    }
}

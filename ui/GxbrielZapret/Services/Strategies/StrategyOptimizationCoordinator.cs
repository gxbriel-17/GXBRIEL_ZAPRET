using System.Collections.Concurrent;

namespace GxbrielZapret.Services.Strategies;

public sealed record StrategyOptimizationRequest(
    IReadOnlyList<string> StrategyIds,
    IReadOnlyList<OptimizationTarget> Targets,
    IReadOnlyDictionary<OptimizationTarget, double>? Priorities = null,
    string? CurrentStrategyId = null,
    double MinimumImprovementPercent = 12);

public sealed record StrategyOptimizationProgress(string StrategyId, int Completed, int Total, string Message);

public sealed record StrategyOptimizationResult(
    string? SelectedStrategyId,
    IReadOnlyList<StrategyQualityScore> Ranking,
    IReadOnlyList<StrategyQualitySample> Samples,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string Explanation);

/// <summary>
/// Coordinates real application probes for multiple strategies. Applying and
/// stopping a strategy stays in the engine, supplied by the caller, so this
/// layer cannot silently change network state.
/// </summary>
public sealed class StrategyOptimizationCoordinator
{
    private readonly IReadOnlyList<ServiceOptimizationProfile> _profiles;
    private readonly ConcurrentQueue<StrategyOptimizationResult> _history = new();

    public StrategyOptimizationCoordinator(IEnumerable<ServiceOptimizationProfile>? profiles = null)
    {
        _profiles = (profiles ?? IntelligentStrategySelector.DefaultProfiles).ToArray();
    }

    public IReadOnlyList<StrategyOptimizationResult> History => _history.ToArray();

    public async Task<StrategyOptimizationResult> OptimizeAsync(
        StrategyOptimizationRequest request,
        Func<string, OptimizationTarget, CancellationToken, Task<StrategyQualitySample>> probe,
        IProgress<StrategyOptimizationProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);
        if (request.StrategyIds.Count == 0) throw new ArgumentException("Не выбраны стратегии.", nameof(request));
        if (request.Targets.Count == 0) throw new ArgumentException("Не выбраны сервисы.", nameof(request));

        var started = DateTimeOffset.UtcNow;
        var samples = new List<StrategyQualitySample>();
        var total = request.StrategyIds.Count * request.Targets.Count;
        var completed = 0;
        foreach (var strategy in request.StrategyIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var target in request.Targets.Distinct())
            {
                ct.ThrowIfCancellationRequested();
                var sample = await probe(strategy, target, ct).ConfigureAwait(false);
                if (!string.Equals(sample.StrategyId, strategy, StringComparison.OrdinalIgnoreCase) || sample.Target != target)
                    throw new InvalidOperationException("Проба вернула несовпадающую стратегию или цель.");
                samples.Add(sample);
                progress?.Report(new(strategy, ++completed, total, $"Проверена цель {target}"));
            }
        }

        // A missing measurement cannot establish a working strategy.
        var eligible = samples.GroupBy(s => s.StrategyId, StringComparer.OrdinalIgnoreCase)
            .Where(g => request.Targets.Distinct().All(t => g.Any(s => s.Target == t &&
                s.LatenciesMs.Any(v => v >= 0))) && g.All(s => _profiles.Any(p => p.Target == s.Target)))
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ranking = RankAcrossTargets(samples.Where(s => eligible.Contains(s.StrategyId)).ToArray(), request.Targets, request.Priorities);
        var selected = ranking.Count == 0 ? null : IntelligentStrategySelector.SelectWithHysteresis(ranking, request.CurrentStrategyId, request.MinimumImprovementPercent);
        var explanation = selected is null
            ? "Недостаточно данных для выбора стратегии."
            : $"Выбрана {selected}. Рейтинг рассчитан по {samples.Count} прикладным пробам с учётом приоритетов и стабильности.";
        var result = new StrategyOptimizationResult(selected, ranking, samples, started, DateTimeOffset.UtcNow, explanation);
        _history.Enqueue(result);
        while (_history.Count > 20 && _history.TryDequeue(out _)) { }
        return result;
    }

    private IReadOnlyList<StrategyQualityScore> RankAcrossTargets(
        IReadOnlyList<StrategyQualitySample> samples,
        IReadOnlyList<OptimizationTarget> targets,
        IReadOnlyDictionary<OptimizationTarget, double>? priorities)
    {
        var profiles = _profiles.Where(p => targets.Contains(p.Target)).ToDictionary(p => p.Target);
        var byStrategy = samples.GroupBy(s => s.StrategyId, StringComparer.OrdinalIgnoreCase);
        return byStrategy.Select(group =>
        {
            var scores = group.Where(s => profiles.ContainsKey(s.Target))
                .Select(s => IntelligentStrategySelector.Score(s, profiles[s.Target], priorities)).ToArray();
            var score = scores.Length == 0 ? 0 : scores.Average(s => s.Score);
            return new StrategyQualityScore(group.Key, Math.Round(score, 2), scores.Length == 0 ? 0 : scores.Average(s => s.MedianMs),
                scores.Length == 0 ? 0 : scores.Max(s => s.P95Ms), scores.Length == 0 ? 0 : scores.Max(s => s.P99Ms),
                scores.Length == 0 ? 0 : scores.Average(s => s.JitterMs), scores.Length == 0 ? 100 : scores.Average(s => s.LossPercent),
                scores.Sum(s => s.Disconnects), string.Join(" · ", scores.Select(s => s.Explanation)));
        }).OrderByDescending(x => x.Score).ToArray();
    }

}

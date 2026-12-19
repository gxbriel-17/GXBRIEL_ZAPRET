namespace GxbrielZapret.Services.Strategies;

public enum OptimizationTarget { Poe2, YouTube, Telegram, Discord }

public sealed record ServiceOptimizationProfile(
    OptimizationTarget Target,
    double Priority,
    double LatencyWeight,
    double JitterWeight,
    double LossWeight,
    double P95Weight,
    double AvailabilityWeight,
    double ThroughputWeight = 0);

public sealed record StrategyQualitySample(
    string StrategyId,
    OptimizationTarget Target,
    IReadOnlyList<long> LatenciesMs,
    double LossPercent,
    int Disconnects,
    double AvailabilityPercent = 100,
    double ThroughputMbps = 0);

public sealed record StrategyQualityScore(
    string StrategyId,
    double Score,
    double MedianMs,
    double P95Ms,
    double P99Ms,
    double JitterMs,
    double LossPercent,
    int Disconnects,
    string Explanation);

public sealed class IntelligentStrategySelector
{
    public static IReadOnlyList<ServiceOptimizationProfile> DefaultProfiles { get; } =
    [
        new(OptimizationTarget.Poe2, 1.0, 0.35, 0.25, 0.20, 0.15, 0.05),
        new(OptimizationTarget.YouTube, 0.8, 0.10, 0.10, 0.10, 0.10, 0.25, 0.35),
        new(OptimizationTarget.Telegram, 0.6, 0.20, 0.20, 0.20, 0.15, 0.25),
        new(OptimizationTarget.Discord, 0.7, 0.25, 0.25, 0.20, 0.15, 0.15)
    ];

    public static IReadOnlyList<StrategyQualityScore> Rank(
        IEnumerable<StrategyQualitySample> samples,
        IEnumerable<ServiceOptimizationProfile> profiles,
        IReadOnlyDictionary<OptimizationTarget, double>? priorities = null)
    {
        var profileMap = profiles.ToDictionary(p => p.Target);
        var list = samples.Select(sample => Score(sample, profileMap[sample.Target], priorities)).ToList();
        return list.OrderByDescending(x => x.Score).ThenBy(x => x.P95Ms).ToArray();
    }

    public static StrategyQualityScore Score(StrategyQualitySample sample, ServiceOptimizationProfile profile,
        IReadOnlyDictionary<OptimizationTarget, double>? priorities = null)
    {
        var sequential = sample.LatenciesMs.Where(x => x >= 0).ToArray();
        var sorted = sequential.OrderBy(x => x).ToArray();
        var median = Percentile(sorted, .50);
        var p95 = Percentile(sorted, .95);
        var p99 = Percentile(sorted, .99);
        var jitter = sequential.Length < 2 ? 0 : sequential.Zip(sequential.Skip(1), (a, b) => Math.Abs(b - a)).Average();
        var priority = Math.Max(.01, priorities?.GetValueOrDefault(sample.Target, profile.Priority) ?? profile.Priority);
        var score = priority * (1000
            - profile.LatencyWeight * median
            - profile.JitterWeight * jitter
            - profile.LossWeight * sample.LossPercent * 10
            - profile.P95Weight * p95
            - (100 - sample.AvailabilityPercent) * profile.AvailabilityWeight * 10
            + profile.ThroughputWeight * sample.ThroughputMbps * 10
            - sample.Disconnects * 25);
        var explanation = $"{sample.Target}: median {median:F0} ms, p95 {p95:F0} ms, p99 {p99:F0} ms, jitter {jitter:F0} ms, loss {sample.LossPercent:F2}%, disconnects {sample.Disconnects}";
        return new(sample.StrategyId, Math.Round(score, 2), median, p95, p99, jitter, sample.LossPercent, sample.Disconnects, explanation);
    }

    public static string? SelectWithHysteresis(IReadOnlyList<StrategyQualityScore> ranked, string? current,
        double minimumImprovementPercent = 12)
    {
        if (ranked.Count == 0) return current;
        var best = ranked[0];
        if (string.IsNullOrWhiteSpace(current)) return best.StrategyId;
        var active = ranked.FirstOrDefault(x => string.Equals(x.StrategyId, current, StringComparison.OrdinalIgnoreCase));
        if (active is null) return best.StrategyId;
        if (string.Equals(active.StrategyId, best.StrategyId, StringComparison.OrdinalIgnoreCase)) return current;
        var improvement = active.Score == 0 ? 100 : (best.Score - active.Score) / Math.Abs(active.Score) * 100;
        return improvement >= minimumImprovementPercent ? best.StrategyId : current;
    }

    private static double Percentile(IReadOnlyList<long> sorted, double percentile)
    {
        if (sorted.Count == 0) return 10000;
        var index = Math.Clamp((int)Math.Ceiling(percentile * sorted.Count) - 1, 0, sorted.Count - 1);
        return sorted[index];
    }
}

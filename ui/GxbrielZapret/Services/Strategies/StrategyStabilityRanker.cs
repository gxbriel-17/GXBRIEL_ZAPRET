using System;
using System.Collections.Generic;
using System.Linq;

namespace GxbrielZapret.Services.Strategies;

public sealed record StrategyStabilitySample(
    string Fingerprint,
    int SuccessfulRepeats,
    int RepeatCount,
    int ServiceCoverage,
    int TotalServices,
    double MedianMbps,
    long MedianLatencyMs)
{
    public const int RequiredReliableRepeats = 3;
    public double PassRate => RepeatCount > 0 ? (double)SuccessfulRepeats / RepeatCount : 0.0;
    public bool IsFullyReliableWork => RepeatCount >= RequiredReliableRepeats &&
        SuccessfulRepeats == RepeatCount && ServiceCoverage >= TotalServices && TotalServices > 0;
}

/// <summary>
/// Ranks verified WORK finalists by reproducibility and stability before throughput and RTT (#24).
/// Ensures a 3/3 reliable WORK strategy beats a 1/3 transient WORK strategy even if RTT is higher.
/// </summary>
public static class StrategyStabilityRanker
{
    public static int Compare(StrategyStabilitySample left, StrategyStabilitySample right)
    {
        // 1. Reproducible verified flows (pass rate)
        int cmp = right.PassRate.CompareTo(left.PassRate);
        if (cmp != 0) return cmp;

        // 2. Absolute successful repeats (e.g. 3/3 > 1/1 when pass rates tie)
        cmp = right.SuccessfulRepeats.CompareTo(left.SuccessfulRepeats);
        if (cmp != 0) return cmp;

        // 3. Service coverage
        cmp = right.ServiceCoverage.CompareTo(left.ServiceCoverage);
        if (cmp != 0) return cmp;

        // 4. Median media throughput (higher is better)
        cmp = right.MedianMbps.CompareTo(left.MedianMbps);
        if (cmp != 0) return cmp;

        // 5. Median latency (lower is better; ignore non-positive invalid RTTs)
        long leftLat = left.MedianLatencyMs > 0 ? left.MedianLatencyMs : long.MaxValue;
        long rightLat = right.MedianLatencyMs > 0 ? right.MedianLatencyMs : long.MaxValue;
        return leftLat.CompareTo(rightLat);
    }

    public static StrategyStabilitySample? SelectWinner(IEnumerable<StrategyStabilitySample> finalists)
    {
        return finalists
            .Where(f => f.IsFullyReliableWork)
            .OrderBy(f => f, Comparer<StrategyStabilitySample>.Create(Compare))
            .FirstOrDefault();
    }
}

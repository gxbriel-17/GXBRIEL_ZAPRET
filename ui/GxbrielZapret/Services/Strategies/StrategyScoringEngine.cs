namespace GxbrielZapret.Services.Strategies;

public enum PriorityServiceKind
{
    Poe2,
    YouTube,
    Telegram,
    Discord
}

public enum ServiceOptimizationGoal
{
    LatencyAndLoss,
    SpeedAndStability,
    ConnectionStability,
    VoiceLatencyAndJitter
}

public sealed record PriorityServiceProfile(
    PriorityServiceKind Kind,
    string DisplayName,
    ServiceOptimizationGoal Goal,
    int PriorityWeight,
    bool Enabled = true);

public sealed record ServiceMetricSample(
    long LatencyMs,
    bool Succeeded,
    long? ThroughputKbps = null);

public sealed record ServiceScoreBreakdown(
    PriorityServiceKind Service,
    double MedianMs,
    double P95Ms,
    double P99Ms,
    double JitterMs,
    double LossPercent,
    int SpikeCount,
    int CriticalSpikeCount,
    double Score,
    string Summary);

public sealed record StrategyCandidateEvaluation(
    string StrategyId,
    string StrategyName,
    IReadOnlyDictionary<PriorityServiceKind, ServiceScoreBreakdown> ByService,
    double TotalScore,
    string Explanation);

/// <summary>
/// Evaluates and ranks DPI bypass strategies using real connection metrics
/// (median, p95/p99 latency, jitter, packet/connect loss, and spike penalties)
/// weighted by user-selected priority services.
/// </summary>
public static class StrategyScoringEngine
{
    public const long SpikeThresholdMs = 500;
    public const long CriticalSpikeThresholdMs = 1800;

    public static IReadOnlyList<PriorityServiceProfile> CreateDefaultProfiles() =>
    [
        new(PriorityServiceKind.Poe2, "Path of Exile 2", ServiceOptimizationGoal.LatencyAndLoss, PriorityWeight: 100, Enabled: true),
        new(PriorityServiceKind.YouTube, "YouTube", ServiceOptimizationGoal.SpeedAndStability, PriorityWeight: 70, Enabled: true),
        new(PriorityServiceKind.Telegram, "Telegram", ServiceOptimizationGoal.ConnectionStability, PriorityWeight: 60, Enabled: true),
        new(PriorityServiceKind.Discord, "Discord", ServiceOptimizationGoal.VoiceLatencyAndJitter, PriorityWeight: 50, Enabled: false)
    ];

    public static ServiceScoreBreakdown EvaluateService(
        PriorityServiceProfile profile,
        IReadOnlyList<ServiceMetricSample> samples)
    {
        if (samples.Count == 0)
        {
            return new ServiceScoreBreakdown(
                profile.Kind, 0, 0, 0, 0, 100, 0, 0, 0,
                $"{profile.DisplayName}: нет замеров.");
        }

        int total = samples.Count;
        int failed = samples.Count(s => !s.Succeeded);
        double lossPercent = (failed * 100.0) / total;

        var okLatencies = samples
            .Where(s => s.Succeeded)
            .Select(s => (double)Math.Max(0, s.LatencyMs))
            .OrderBy(x => x)
            .ToArray();

        if (okLatencies.Length == 0)
        {
            return new ServiceScoreBreakdown(
                profile.Kind, 0, 0, 0, 0, 100, total, total, 0,
                $"{profile.DisplayName}: 100% потерь ({failed}/{total} сбоев).");
        }

        double median = Percentile(okLatencies, 0.50);
        double p95 = Percentile(okLatencies, 0.95);
        double p99 = Percentile(okLatencies, 0.99);
        double jitter = okLatencies.Average(x => Math.Abs(x - median));

        int spikes = okLatencies.Count(x => x >= SpikeThresholdMs);
        int criticalSpikes = okLatencies.Count(x => x >= CriticalSpikeThresholdMs);

        // Start from 100 and subtract penalties for loss, latency, tail-latency, jitter, and spikes.
        double score = 100.0;
        score -= lossPercent * 2.5;
        score -= Math.Min(35.0, median / 10.0);
        score -= Math.Min(25.0, Math.Max(0.0, p95 - median) / 25.0);
        score -= Math.Min(15.0, jitter / 20.0);
        score -= spikes * 4.0;
        score -= criticalSpikes * 22.0;

        if (profile.Goal == ServiceOptimizationGoal.SpeedAndStability)
        {
            var throughputs = samples.Where(s => s.Succeeded && s.ThroughputKbps.HasValue).Select(s => s.ThroughputKbps!.Value).ToArray();
            if (throughputs.Length > 0)
            {
                double avgKbps = throughputs.Average();
                if (avgKbps < 2000)
                    score -= Math.Min(20.0, (2000 - avgKbps) / 100.0);
            }
        }

        score = Math.Clamp(Math.Round(score, 2), 0.0, 100.0);

        string summary = $"{profile.DisplayName}: медиана {median:F0} мс, p95 {p95:F0} мс, jitter {jitter:F0} мс, потери {lossPercent:F1}%, спайки {spikes} (крит. {criticalSpikes}) → {score:F1}/100";
        return new ServiceScoreBreakdown(
            profile.Kind,
            Math.Round(median, 1),
            Math.Round(p95, 1),
            Math.Round(p99, 1),
            Math.Round(jitter, 1),
            Math.Round(lossPercent, 1),
            spikes,
            criticalSpikes,
            score,
            summary);
    }

    public static IReadOnlyList<StrategyCandidateEvaluation> RankCandidates(
        IReadOnlyList<PriorityServiceProfile> priorities,
        IReadOnlyList<(string Id, string Name, IReadOnlyDictionary<PriorityServiceKind, IReadOnlyList<ServiceMetricSample>> Samples)> candidates)
    {
        var active = priorities.Where(p => p.Enabled && p.PriorityWeight > 0).ToArray();
        double totalWeight = active.Sum(p => p.PriorityWeight);
        if (totalWeight <= 0 || candidates.Count == 0)
            return [];

        var results = new List<StrategyCandidateEvaluation>(candidates.Count);
        foreach (var (id, name, sampleMap) in candidates)
        {
            var byService = new Dictionary<PriorityServiceKind, ServiceScoreBreakdown>();
            double weightedSum = 0.0;

            foreach (var profile in active)
            {
                var samples = sampleMap.TryGetValue(profile.Kind, out var list) ? list : [];
                var breakdown = EvaluateService(profile, samples);
                byService[profile.Kind] = breakdown;
                weightedSum += breakdown.Score * (profile.PriorityWeight / totalWeight);
            }

            double finalScore = Math.Round(weightedSum, 2);
            string explanation = string.Join(" | ", byService.Values.Select(v => v.Summary));
            results.Add(new StrategyCandidateEvaluation(id, name, byService, finalScore, explanation));
        }

        return results
            .OrderByDescending(r => r.TotalScore)
            .ToArray();
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        if (sorted.Length == 1) return sorted[0];

        double index = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(index);
        int hi = (int)Math.Ceiling(index);
        if (lo == hi) return sorted[lo];
        double frac = index - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }
}

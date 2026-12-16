using GxbrielZapret.Models;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Services.Strategies;

public sealed record FinalistAttemptSample(
    bool Passed,
    bool IsInconclusive,
    long LatencyMs,
    double? VideoMbps,
    long DurationMs,
    bool CheckUnavailable = false);

public sealed record FinalistVerdict(
    bool KeepWork,
    string Status,
    string Reason,
    int SuccessfulRepeats,
    int RepeatCount,
    long MedianLatencyMs,
    double? MedianVideoMbps);

public sealed record ScanStabilityMetrics(
    int RecheckAttempted,
    int RecheckPassed,
    double? RecheckPassRate,
    long? TimeToFirstWorkMs,
    long? TimeToStableWorkMs);

/// <summary>
/// Bounded reliability evaluation and ranking for WORK finalists (Issue #24):
/// prioritizes reproducible verified flows over raw single-pass latency/RTT.
/// </summary>
public static class FinalistStabilityService
{
    // Fast Pick may inspect the ordered reference catalog, but must recheck every
    // verified WORK result it finds; otherwise later, more reliable winners are ignored.
    public const int FastPickMaxFinalists = 39;
    public const int FullScanMaxFinalists = 3;

    public static FinalistVerdict EvaluateFinalistStability(IReadOnlyList<FinalistAttemptSample> samples)
    {
        if (samples is null || samples.Count == 0)
            return new FinalistVerdict(false, "UNTESTED", "unproven", 0, 0, 0, null);

        int total = samples.Count;
        int passed = samples.Count(s => s.Passed);
        bool anyHardFail = samples.Any(s => !s.Passed && !s.IsInconclusive && !s.CheckUnavailable);

        var passedSamples = samples.Where(s => s.Passed).ToList();
        var latencySource = (passedSamples.Count > 0 ? passedSamples : samples)
            .Select(s => s.LatencyMs)
            .Where(ms => ms > 0)
            .ToList();
        long medianLatency = latencySource.Count > 0 ? Median(latencySource) : 0;

        var videoSource = passedSamples
            .Where(s => s.VideoMbps.HasValue && s.VideoMbps.Value > 0)
            .Select(s => s.VideoMbps!.Value)
            .ToList();
        double? medianVideo = videoSource.Count > 0 ? Math.Round(Median(videoSource), 2) : null;

        if (total == 1)
        {
            if (passed == 1)
                return new FinalistVerdict(true, "WORK", "verified_single_1_of_1", 1, 1, medianLatency, medianVideo);
            return new FinalistVerdict(false, anyHardFail ? "BROKEN" : "INCONCLUSIVE",
                anyHardFail ? "failed_0_of_1" : "inconclusive_0_of_1", 0, 1, medianLatency, medianVideo);
        }

        // Strict k-of-n stability: 1/2 or 1/3 is never promoted as reliable green WORK,
        // while preserving SuccessfulRepeats/RepeatCount evidence.
        bool keepWork = passed >= 2 && passed * 2 >= total;
        string status = keepWork ? "WORK" : (anyHardFail ? "BROKEN" : "INCONCLUSIVE");
        string reason = keepWork
            ? $"verified_stable_{passed}_of_{total}"
            : (anyHardFail ? $"unstable_finalist_{passed}_of_{total}" : $"inconclusive_finalist_{passed}_of_{total}");

        return new FinalistVerdict(keepWork, status, reason, passed, total, medianLatency, medianVideo);
    }

    /// <summary>
    /// Ensures a verified multi-pass winner does not lose WORK from a single inconclusive error,
    /// while preserving attempt history.
    /// </summary>
    public static (string Status, string Reason, int SuccessfulRepeats, int RepeatCount) ApplyInconclusiveCheck(
        string currentStatus,
        string currentReason,
        int prevSuccessful,
        int prevRepeatCount)
    {
        int newRepeatCount = Math.Max(prevRepeatCount, 0) + 1;
        bool wasStableWinner = string.Equals(currentStatus, "WORK", StringComparison.OrdinalIgnoreCase) && prevSuccessful >= 2;
        if (wasStableWinner)
            return ("WORK", string.IsNullOrWhiteSpace(currentReason) ? $"verified_stable_{prevSuccessful}_of_{prevRepeatCount}" : currentReason, prevSuccessful, newRepeatCount);

        return ("INCONCLUSIVE", "inconclusive_single_check", prevSuccessful, newRepeatCount);
    }

    public static IReadOnlyList<Preset> RankWorkPresets(
        IEnumerable<Preset> workPresets,
        AutoScope scope,
        IReadOnlyDictionary<string, int> refOrder) =>
        workPresets
            .OrderByDescending(p => StabilityRatio(p))
            .ThenByDescending(p => p.SuccessfulRepeats >= 2 ? 1 : 0)
            .ThenByDescending(p => p.SuccessfulRepeats)
            .ThenBy(p => p.LatencyMs > 0 ? p.LatencyMs : long.MaxValue)
            .ThenByDescending(p => scope != AutoScope.Discord ? (p.MedianVideoMbps ?? p.VerifiedVideoMbps ?? -1) : 0)
            .ThenBy(p => p.ReferenceId != null && refOrder.TryGetValue(p.ReferenceId, out int idx) ? idx : 999)
            .ToList();

    public static double StabilityRatio(Preset p)
    {
        if (p.RepeatCount <= 0) return p.IsWork ? 1.0 : 0.0;
        return (double)Math.Max(0, p.SuccessfulRepeats) / p.RepeatCount;
    }

    public static long Median(IReadOnlyList<long> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}

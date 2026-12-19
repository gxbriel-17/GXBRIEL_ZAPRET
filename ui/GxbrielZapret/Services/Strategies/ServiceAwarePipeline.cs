using GxbrielZapret.Models;
using System.Diagnostics;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Telegram;

namespace GxbrielZapret.Services.Strategies;

public enum ServiceProbeStatus
{
    Passed,
    Failed,
    Inconclusive,
    NotMeasured
}

public enum ServiceProbeStage
{
    Baseline,
    Process,
    Application,
    Media,
    Gateway,
    Voice,
    Chat,
    GameSession,
    Stability,
    PostApply
}

/// <summary>One service-specific observation. An absent or unsupported measurement is never a pass.</summary>
public sealed record ServiceProbeEvidence(
    SelectedServices Service,
    ServiceProbeStage Stage,
    ServiceProbeStatus Status,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    string Detail,
    long? LatencyMs = null,
    long? P95Ms = null,
    double? JitterMs = null,
    // Fraction of failed application probes; never measured IP packet loss.
    double? LossRate = null,
    int Attempts = 1,
    string? ErrorCode = null)
{
    public bool IsCurrent(DateTimeOffset now, TimeSpan maxAge) =>
        StartedAt <= now && now - StartedAt <= maxAge;
}

public sealed record ServiceCandidateAssessment(
    string CandidateId,
    IReadOnlyDictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>> Services,
    DateTimeOffset AssessedAt,
    string SelectionKey = "",
    IReadOnlyDictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>? BaselineServices = null)
{
    public IReadOnlyList<ServiceProbeEvidence> AllEvidence => Services.Values.SelectMany(x => x).ToArray();

    public bool MeetsSelectedServices(IReadOnlyList<SelectedServices> selected) =>
        selected.Count > 0 && selected.All(service =>
            Services.TryGetValue(service, out var evidence) && evidence.Count > 0 &&
            evidence.All(item => item.Status == ServiceProbeStatus.Passed));

    public string Key => string.Join(",", Services.Keys.OrderBy(x => x).Select(x => (int)x));
}

public sealed record ServiceAssessmentWeight(SelectedServices Service, double Priority, double Reliability = 1.0);

public sealed record ServiceCandidateRank(
    string CandidateId,
    bool Eligible,
    double? Score,
    IReadOnlyDictionary<SelectedServices, double?> ServiceScores,
    IReadOnlyList<string> Exclusions);

/// <summary>Ranks only candidates with complete current evidence for every selected service.</summary>
public static class ServiceAwareCandidateRanker
{
    public static IReadOnlyList<ServiceCandidateRank> Rank(
        IReadOnlyList<ServiceCandidateAssessment> candidates,
        IReadOnlyList<ServiceAssessmentWeight> weights,
        DateTimeOffset now,
        TimeSpan maxEvidenceAge,
        string? currentCandidateId = null,
        double hysteresisRatio = 0.05)
    {
        var results = new List<ServiceCandidateRank>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var exclusions = new List<string>();
            var serviceScores = new Dictionary<SelectedServices, double?>();
            double weightedScore = 0;
            double totalWeight = 0;

            foreach (var weight in weights.Where(w => w.Priority > 0))
            {
                if (!candidate.Services.TryGetValue(weight.Service, out var samples) || samples.Count == 0)
                {
                    exclusions.Add($"{weight.Service}: no evidence");
                    serviceScores[weight.Service] = null;
                    continue;
                }

                var current = samples.Where(x => x.IsCurrent(now, maxEvidenceAge)).ToArray();
                if (current.Length == 0 || current.Length != samples.Count)
                {
                    exclusions.Add($"{weight.Service}: stale or incomplete evidence");
                    serviceScores[weight.Service] = null;
                    continue;
                }

                if (current.Any(x => x.Status is ServiceProbeStatus.Failed or ServiceProbeStatus.Inconclusive or ServiceProbeStatus.NotMeasured))
                {
                    exclusions.Add($"{weight.Service}: probe did not conclusively pass");
                    serviceScores[weight.Service] = null;
                    continue;
                }

                if (current.Any(x => !x.LatencyMs.HasValue || !x.LossRate.HasValue || (!x.P95Ms.HasValue && x.Attempts < 3)))
                {
                    exclusions.Add($"{weight.Service}: repeated latency/loss metrics are incomplete");
                    serviceScores[weight.Service] = null;
                    continue;
                }

                // A short series can establish a median and variation without claiming a tail percentile.
                var measured = current.Select(x => (double)(x.P95Ms ?? x.LatencyMs!.Value)).Order().ToArray();
                double? latencyScore = 100.0 / (1.0 + SelectedServicePriorities.Percentile(measured, 0.95));
                double reliability = current.Average(x => Math.Clamp(1.0 - (x.LossRate ?? 0), 0, 1));
                // Penalize measured variation between consecutive probes.
                var jitter = current.Where(x => x.JitterMs.HasValue).Select(x => Math.Max(0, x.JitterMs!.Value)).ToArray();
                double stability = jitter.Length == 0 ? 1 : 1.0 / (1.0 + jitter.Average() / 100.0);
                double? score = latencyScore.HasValue && current.All(x => x.LossRate.HasValue)
                    ? latencyScore.Value * reliability * stability * Math.Clamp(weight.Reliability, 0, 1) : null;
                serviceScores[weight.Service] = score;
                if (score.HasValue)
                {
                    weightedScore += score.Value * weight.Priority;
                    totalWeight += weight.Priority;
                }
                else
                {
                    exclusions.Add($"{weight.Service}: latency not measured");
                }
            }

            bool eligible = weights.Where(w => w.Priority > 0).Any() &&
                weights.Where(w => w.Priority > 0).All(w => serviceScores.TryGetValue(w.Service, out var score) && score.HasValue);
            results.Add(new ServiceCandidateRank(candidate.CandidateId, eligible,
                eligible && totalWeight > 0 ? weightedScore / totalWeight : null,
                serviceScores, exclusions));
        }

        var ordered = results
            .OrderByDescending(x => x.Eligible)
            .ThenByDescending(x => x.Score ?? double.NegativeInfinity)
            .ToArray();

        if (!string.IsNullOrWhiteSpace(currentCandidateId) && ordered.Length > 1 && ordered[0].Eligible && ordered[0].Score is { } bestScore && bestScore > 0)
        {
            int currentIdx = Array.FindIndex(ordered, x => x.Eligible && string.Equals(x.CandidateId, currentCandidateId, StringComparison.OrdinalIgnoreCase));
            if (currentIdx > 0 && ordered[currentIdx].Score is { } currentScore && currentScore >= bestScore * (1.0 - Math.Clamp(hysteresisRatio, 0, 0.5)))
            {
                var current = ordered[currentIdx];
                var list = ordered.ToList();
                list.RemoveAt(currentIdx);
                list.Insert(0, current);
                return list;
            }
        }

        return ordered;
    }

}

/// <summary>Runs the existing application-specific probes and converts their observations into the common evidence contract.</summary>
public sealed class SelectedServiceProbeRunner
{
    private readonly TelegramProxyService _telegram;
    private readonly RiotDiagnosticsService _riot;
    private readonly FortniteDiagnosticsService _fortnite;
    private readonly Func<SelectedServices, CancellationToken, Task<IReadOnlyList<ServiceProbeEvidence>>>? _extensionProbe;

    public SelectedServiceProbeRunner(TelegramProxyService? telegram = null,
        RiotDiagnosticsService? riot = null, FortniteDiagnosticsService? fortnite = null,
        Func<SelectedServices, CancellationToken, Task<IReadOnlyList<ServiceProbeEvidence>>>? extensionProbe = null)
    {
        _telegram = telegram ?? new TelegramProxyService();
        _riot = riot ?? new RiotDiagnosticsService();
        _fortnite = fortnite ?? new FortniteDiagnosticsService();
        _extensionProbe = extensionProbe;
    }

    public async Task<IReadOnlyList<ServiceProbeEvidence>> ProbeAsync(
        SelectedServices service, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        IReadOnlyList<ServiceProbeEvidence> result;
        switch (service)
        {
            case SelectedServices.YouTube:
            {
                var samples = new List<FlowEvidence>(3);
                for (int i = 0; i < 3; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    samples.Add(await ApplicationFlowProbe.ProbeYouTubeVideoAsync(ct).ConfigureAwait(false));
                }
                var passedSamples = samples.Where(x => x.Passed == true).ToArray();
                bool? ytPassed = samples.Any(x => x.Passed == false) ? false : samples.All(x => x.Passed == true) ? true : null;
                long[] transfer = passedSamples.Where(x => x.TransferMs.HasValue).Select(x => x.TransferMs!.Value).Order().ToArray();
                long? ytP95 = transfer.Length >= 20 ? transfer[(int)Math.Ceiling(transfer.Length * .95) - 1] : null;
                double? ytLoss = samples.All(x => x.Passed.HasValue) ? (double)samples.Count(x => x.Passed != true) / samples.Count : null;
                result = [Evidence(service, ServiceProbeStage.Media, ytPassed,
                    string.Join(" | ", samples.Select(x => x.Detail)), timer.Elapsed,
                    transfer.Length > 0 ? FinalistStabilityService.Median(transfer) : null, p95: ytP95, loss: ytLoss) with { JitterMs = FlowJitter(passedSamples.Select(x => x.TransferMs)), Attempts = samples.Count }];
                break;
            }
            case SelectedServices.Discord:
            {
                var stages = new List<ApplicationFlowProbe.DiscordFlowStages>(3);
                for (int i = 0; i < 3; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    stages.Add(await ApplicationFlowProbe.ProbeDiscordStagesAsync(ct).ConfigureAwait(false));
                }
                var samples = stages.Select(x => x.Gateway).ToList();
                var httpsSamples = stages.Select(x => x.Https).ToArray();
                bool? dcPassed = samples.Any(x => x.Passed == false) ? false : samples.All(x => x.Passed == true) ? true : null;
                long[] firstBytes = samples.Where(x => x.Passed == true && x.FirstByteMs.HasValue).Select(x => x.FirstByteMs!.Value).Order().ToArray();
                long? dcP95 = firstBytes.Length >= 20 ? firstBytes[(int)Math.Ceiling(firstBytes.Length * .95) - 1] : null;
                double? dcLoss = samples.All(x => x.Passed.HasValue) ? (double)samples.Count(x => x.Passed != true) / samples.Count : null;
                var httpsTimes = httpsSamples.Where(x => x.Passed == true && x.FirstByteMs.HasValue).Select(x => x.FirstByteMs!.Value).Order().ToArray();
                bool? httpsPassed = httpsSamples.Any(x => x.Passed == false) ? false : httpsSamples.All(x => x.Passed == true) ? true : null;
                result = [
                    Evidence(service, ServiceProbeStage.Application, httpsPassed, string.Join(" | ", httpsSamples.Select(x => x.Detail)), timer.Elapsed,
                        httpsTimes.Length > 0 ? FinalistStabilityService.Median(httpsTimes) : null,
                        p95: httpsTimes.Length >= 20 ? httpsTimes[(int)Math.Ceiling(httpsTimes.Length * .95) - 1] : null,
                        loss: httpsSamples.All(x => x.Passed.HasValue) ? (double)httpsSamples.Count(x => x.Passed != true) / 3 : null)
                        with { JitterMs = FlowJitter(httpsSamples.Select(x => x.FirstByteMs)), Attempts = httpsSamples.Length },
                    Evidence(service, ServiceProbeStage.Gateway, dcPassed,
                        string.Join(" | ", samples.Select(x => x.Detail)) + " | Voice: NOT_TESTED", timer.Elapsed,
                        firstBytes.Length > 0 ? FinalistStabilityService.Median(firstBytes) : null, p95: dcP95, loss: dcLoss)
                        with { JitterMs = FlowJitter(samples.Select(x => x.FirstByteMs)), Attempts = samples.Count }
                ];
                break;
            }
            case SelectedServices.Telegram:
            {
                bool running = _telegram.IsRunning;
                var bridgeEvidence = new List<ServiceProbeEvidence>();
                if (running)
                {
                    foreach (int dc in new[] { 2, -2, 2 })
                    {
                        ct.ThrowIfCancellationRequested();
                        var probe = await _telegram.ProbeBridgeAsync(dc, ct).ConfigureAwait(false);
                        bridgeEvidence.Add(Evidence(service, ServiceProbeStage.Application, probe.Passed,
                            $"Local MTProto resPQ handshake ({(dc < 0 ? "media" : "chat")} lane): {probe.Detail}. Candidate route attribution unconfirmed.",
                            TimeSpan.FromMilliseconds(probe.ElapsedMs), probe.ElapsedMs));
                    }
                }
                result =
                [
                    Evidence(service, ServiceProbeStage.Process, running,
                        running ? "Telegram local proxy process is running." : "Telegram local proxy is stopped.", timer.Elapsed),
                    Evidence(service, ServiceProbeStage.Chat, null,
                        "Telegram chat through the candidate strategy was not measured; upstream self-tests run independently of this candidate.", timer.Elapsed) with { Status = ServiceProbeStatus.NotMeasured },
                    Evidence(service, ServiceProbeStage.Media, null,
                        "Telegram media transfer through the candidate strategy was not measured.", timer.Elapsed) with { Status = ServiceProbeStatus.NotMeasured },
                    Evidence(service, ServiceProbeStage.Stability, null,
                        "Telegram reconnect/recovery through the candidate strategy was not measured.", timer.Elapsed) with { Status = ServiceProbeStatus.NotMeasured }
                ];
                result = result.Concat(bridgeEvidence).ToArray();
                break;
            }
            case SelectedServices.LeagueOfLegends:
            {
                var report = await _riot.CheckAsync(ct).ConfigureAwait(false);
                result = report.Endpoints.Select(item => Evidence(service, ServiceProbeStage.Application,
                        EndpointOutcome(item.IsReachable, item.Tls12, item.Tls13, item.Http), $"{item.Name}: {(item.IsReachable ? "reachable" : "endpoint unavailable or inconclusive")}", timer.Elapsed))
                    .Append(report.RegionalChats.Count > 0
                        ? Evidence(service, ServiceProbeStage.Chat,
                            report.RegionalChats.All(item => item.IsReachable) ? true : report.RegionalChats.Any(item => item.IsReachable) ? null : false,
                            "Riot XMPP chat: " + string.Join("; ", report.RegionalChats.Select(item => item.Detail)), timer.Elapsed)
                        : Evidence(service, ServiceProbeStage.Chat, null, "Riot chat not measured", timer.Elapsed))
                    .ToArray();
                break;
            }
            case SelectedServices.Fortnite:
            {
                var report = await _fortnite.CheckAsync(ct).ConfigureAwait(false);
                result = report.Endpoints.Select(item => Evidence(service, ServiceProbeStage.Application,
                    EndpointOutcome(item.IsReachable, item.Tls12, item.Tls13, item.Http), $"{item.Name}: {(item.IsReachable ? "reachable" : "endpoint unavailable or inconclusive")}", timer.Elapsed))
                    .Append(Evidence(service, ServiceProbeStage.Chat, report.Xmpp.IsReachable ? true : null,
                        report.Xmpp.Detail, timer.Elapsed, report.Xmpp.LatencyMs,
                        p95: report.Xmpp.IsReachable ? report.Xmpp.LatencyMs : null,
                        loss: report.Xmpp.IsReachable ? 0 : null))
                    .ToArray();
                break;
            }
            case SelectedServices.PathOfExile2:
            {
                // TCP connect latency is not game-session RTT. Do not interrupt an active instance.
                var pids = Poe2DiagnosticsService.DetectGamePids();
                result = [new ServiceProbeEvidence(service, ServiceProbeStage.GameSession,
                    ServiceProbeStatus.NotMeasured, started, timer.Elapsed,
                    pids.Count > 0 ? "Active PoE 2 session detected; probing is deferred to avoid interrupting gameplay. In-game RTT is not sampled." :
                    "No active PoE 2 game session; in-game RTT and instance stability cannot be measured.", ErrorCode: "POE2_GAMEPLAY_NOT_MEASURED")];
                break;
            }
            default:
                result = _extensionProbe is null
                    ? [Evidence(service, ServiceProbeStage.Application, null, "No probe is registered for this service.", timer.Elapsed)]
                    : await _extensionProbe(service, ct).ConfigureAwait(false);
                break;
        }

        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<ServiceCandidateAssessment> AssessCandidateAsync(
        string candidateId, IReadOnlyList<SelectedServices> selectedServices, CancellationToken ct,
        IReadOnlyDictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>? baselineServices = null)
    {
        var evidence = new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>();
        foreach (var service in selectedServices)
        {
            ct.ThrowIfCancellationRequested();
            int attempts = _extensionProbe is not null || service is SelectedServices.LeagueOfLegends or SelectedServices.Fortnite ? 3 : 1;
            var samples = new List<ServiceProbeEvidence>();
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                samples.AddRange(await ProbeAsync(service, ct).ConfigureAwait(false));
                if (samples.Count > 0 && samples.All(x => x.Status == ServiceProbeStatus.NotMeasured)) break;
            }

            evidence[service] = Aggregate(service, samples, attempts);
        }
        return new ServiceCandidateAssessment(candidateId, evidence, DateTimeOffset.UtcNow,
            string.Join(",", selectedServices.OrderBy(x => x).Select(x => (int)x)), baselineServices);
    }

    public async Task<BaselineCheckResult> MeasureBaselineOffAsync(
        IReadOnlyList<SelectedServices> selectedServices, CancellationToken ct)
    {
        var assessment = await AssessCandidateAsync("baseline-off", selectedServices, ct).ConfigureAwait(false);
        var selected = assessment.AllEvidence.ToArray();
        if (selected.Length == 0 || selected.Any(x => x.Status is ServiceProbeStatus.Inconclusive or ServiceProbeStatus.NotMeasured))
            return new BaselineCheckResult(BaselineCheckStatus.Inconclusive,
                "Baseline OFF contains inconclusive or unmeasured application flows; candidate scan cannot claim these services as verified.",
                Evidence: assessment.Services);
        if (selected.Any(x => x.Status == ServiceProbeStatus.Failed))
            return new BaselineCheckResult(BaselineCheckStatus.BypassNeeded,
                "Baseline OFF confirmed one or more selected application flows fail.",
                Evidence: assessment.Services);
        return new BaselineCheckResult(BaselineCheckStatus.NotNeeded,
            "All selected application probes passed without a candidate strategy.",
            Evidence: assessment.Services);
    }

    public bool CanSkipStrategySearch(IReadOnlyList<SelectedServices> selectedServices) =>
        selectedServices.All(service => service is SelectedServices.YouTube or SelectedServices.Discord) &&
        selectedServices.Count > 0;

    internal static double? FlowJitter(IEnumerable<long?> measurements)
    {
        var values = measurements.ToArray();
        if (values.Length < 2 || values.Any(x => !x.HasValue)) return null;
        return values.Zip(values.Skip(1), (a, b) => Math.Abs((double)b!.Value - a!.Value)).Average();
    }

    private static IReadOnlyList<ServiceProbeEvidence> Aggregate(SelectedServices service,
        IReadOnlyList<ServiceProbeEvidence> samples, int plannedAttempts)
    {
        if (samples.Count == 0) return [new ServiceProbeEvidence(service, ServiceProbeStage.Application,
            ServiceProbeStatus.Inconclusive, DateTimeOffset.UtcNow, TimeSpan.Zero, "Probe returned no evidence.",
            Attempts: plannedAttempts, ErrorCode: "EMPTY_SERVICE_EVIDENCE")];

        return samples.GroupBy(x => x.Stage).Select(group =>
        {
            var ordered = group.OrderBy(x => x.StartedAt).ToArray();
            if (ordered.Length == 1) return ordered[0];
            var latencies = ordered.Where(x => x.LatencyMs.HasValue).Select(x => (double)x.LatencyMs!.Value).ToArray();
            int failed = ordered.Count(x => x.Status != ServiceProbeStatus.Passed);
            var status = ordered.All(x => x.Status == ServiceProbeStatus.Passed)
                ? ServiceProbeStatus.Passed
                : ordered.All(x => x.Status == ServiceProbeStatus.Failed)
                    ? ServiceProbeStatus.Failed
                    : ordered.Any(x => x.Status == ServiceProbeStatus.NotMeasured)
                        ? ServiceProbeStatus.NotMeasured
                        : ServiceProbeStatus.Inconclusive;
            double jitter = latencies.Length < 2 ? 0 : latencies.Zip(latencies.Skip(1), (a, b) => Math.Abs(b - a)).Average();
            return new ServiceProbeEvidence(service, group.Key, status, ordered[0].StartedAt,
                TimeSpan.FromTicks(ordered.Sum(x => x.Duration.Ticks)),
                string.Join(" | ", ordered.Select(x => x.Detail)),
            LatencyMs: latencies.Length == 0 ? null : (long)Math.Round(SelectedServicePriorities.Percentile(latencies, 0.50)),
                P95Ms: latencies.Length < 20 ? null : (long)Math.Round(SelectedServicePriorities.Percentile(latencies, 0.95)),
                JitterMs: latencies.Length < 2 ? null : jitter,
                LossRate: ordered.Length == 0 ? null : (double)failed / ordered.Length,
                Attempts: ordered.Length,
                ErrorCode: ordered.FirstOrDefault(x => x.ErrorCode is not null)?.ErrorCode);
        }).ToArray();
    }

    private static ServiceProbeEvidence Evidence(SelectedServices service, ServiceProbeStage stage,
        bool? passed, string detail, TimeSpan duration, long? latencyMs = null,
        long? p95 = null, double? loss = null) =>
        new(service, stage, passed == true ? ServiceProbeStatus.Passed : passed == false ? ServiceProbeStatus.Failed : ServiceProbeStatus.Inconclusive,
            DateTimeOffset.UtcNow, duration, detail, latencyMs, p95, LossRate: loss);

    private static bool? EndpointOutcome(bool reachable, GxbrielZapret.Models.DiagStatus tls12,
        GxbrielZapret.Models.DiagStatus tls13, GxbrielZapret.Models.DiagStatus http) =>
        reachable ? true : tls12 is GxbrielZapret.Models.DiagStatus.Fail ||
            tls13 is GxbrielZapret.Models.DiagStatus.Fail || http is GxbrielZapret.Models.DiagStatus.Fail ? false : null;
}

public static class SelectedServicePriorities
{
    public static double Get(SelectedServices service) => service switch
    {
        SelectedServices.PathOfExile2 => 100,
        SelectedServices.YouTube => 70,
        SelectedServices.Telegram => 60,
        SelectedServices.Discord or SelectedServices.LeagueOfLegends or SelectedServices.Fortnite => 50,
        _ => 0
    };

    public static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0) throw new ArgumentException("At least one sample is required.", nameof(values));
        int index = Math.Clamp((int)Math.Ceiling(percentile * values.Count) - 1, 0, values.Count - 1);
        return values.Order().ElementAt(index);
    }
}

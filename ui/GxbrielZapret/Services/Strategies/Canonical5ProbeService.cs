using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Services.Strategies;

public sealed record ProbeLaunchOptions(string? HostlistPath = null, bool GameFilter = false,
    bool LeagueTcp2099Bypass = false, bool RiotEntitlementsBypass = false,
    bool RiotXmppChatBypass = false, bool FortniteBypass = false, bool? YouTubeWindowSizeOverride = null,
    YouTubeWsMode YouTubeWsActionMode = YouTubeWsMode.Disabled)
{
    public List<string> BuildArguments(Preset preset, bool bypassAll, bool disableQuic) =>
        EngineService.BuildArguments(preset, HostlistPath, gameFilter: GameFilter, bypassAll: bypassAll,
            disableQuic: disableQuic, leagueTcp2099Bypass: LeagueTcp2099Bypass,
            riotEntitlementsBypass: RiotEntitlementsBypass,
            riotXmppChatBypass: RiotXmppChatBypass,
            fortniteBypass: FortniteBypass,
            forLaunch: true, youTubeWindowSizeOverride: YouTubeWindowSizeOverride, youTubeWsActionMode: YouTubeWsActionMode);

    public string VerificationKey(bool bypassAll, bool disableQuic)
    {
        string list = HostlistPath is null ? "" : Path.GetFullPath(HostlistPath);
        string contents = File.Exists(list) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(list))) : "missing";
        return $"{BlockcheckProfileStore.OptionsKey(bypassAll, disableQuic)};game={GameFilter};league={LeagueTcp2099Bypass};riot={RiotEntitlementsBypass};riotchat={RiotXmppChatBypass};fortnite={FortniteBypass};ytWindow={YouTubeWindowSizeOverride};ytWs={YouTubeWsActionMode};list={list};sha={contents}";
    }
}

public enum ProbeTargetOutcome
{
    Pass,
    ConfirmedFail,
    TransientTimeout,
    DnsError,
    TransportError,
    NetworkOffline,
    NotTested
}

public sealed record ProbePhaseTimings(
    long StartupMs,
    long Stage1Ms,
    long Stage2Ms,
    long FlowsMs,
    long StopMs,
    long TotalMs);

public enum BaselineCheckStatus
{
    BypassNeeded,
    NotNeeded,
    NetworkOffline,
    Inconclusive,
    Unavailable
}

public sealed record BaselineCheckResult(
    BaselineCheckStatus Status,
    string Summary,
    ApplicationFlowResult? Flows = null,
    IReadOnlyDictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>? Evidence = null);

public sealed record Canonical5ProbeResult(
    string StrategyName,
    string StrategyId,
    bool IsWork,
    int PassCount,
    int TotalCount,
    long LatencyMs,
    Dictionary<string, bool> Probes,
    string Summary,
    ApplicationFlowResult? Flows = null,
    bool CheckUnavailable = false,
    Dictionary<string, string>? TargetDetails = null,
    IReadOnlyDictionary<string, ProbeTargetOutcome>? TargetOutcomes = null,
    ProbePhaseTimings? PhaseTimings = null,
    ServiceCandidateAssessment? ServiceAssessment = null
)
{
    public bool IsInconclusive => !IsWork && (CheckUnavailable ||
        TargetOutcomes?.Values.Any(outcome => outcome is ProbeTargetOutcome.TransientTimeout or ProbeTargetOutcome.DnsError or ProbeTargetOutcome.TransportError or ProbeTargetOutcome.NetworkOffline or ProbeTargetOutcome.NotTested) == true ||
        TotalCount > 0 && PassCount == TotalCount &&
        Canonical5ProbeService.ScopeForTargets(Probes.Keys) is { } scope && Flows?.IsConclusive(scope) != true);
    public string Status => IsWork ? "WORK" : IsInconclusive ? "INCONCLUSIVE" : "BROKEN";
}

/// <summary>
/// Probes a winws2 strategy against the 5 canonical mandatory endpoints:
/// 1. www.youtube.com
/// 2. redirector.googlevideo.com
/// 3. i.ytimg.com
/// 4. discord.com/api/v10/gateway
/// 5. gateway.discord.gg
///
/// A strategy is WORK when the engine is alive and all selected targets pass.
/// Partial results (e.g. YouTube works while Discord fails) are not WORK for a combined scope.
/// </summary>
public sealed class Canonical5ProbeService : IDisposable
{
    public static readonly IReadOnlyList<string> CanonicalTargets = new[]
    {
        "www.youtube.com",
        "redirector.googlevideo.com",
        "i.ytimg.com",
        "discord.com",
        "gateway.discord.gg"
    };

    private readonly IProbeEngineRunner _runner;
    private readonly bool _defaultFlowProbe;
    private readonly Func<string, CancellationToken, Task<FlowEvidence>> _probeTarget;
    private readonly Func<AutoScope, CancellationToken, Task<ApplicationFlowResult>> _probeFlows;

    public Canonical5ProbeService()
    {
        _runner = new ProbeEngineRunner();
        _defaultFlowProbe = true;
        _probeTarget = ProbeTargetWithDetailAsync;
        _probeFlows = CreateFlowProbe();
    }

    private static Func<AutoScope, CancellationToken, Task<ApplicationFlowResult>> CreateFlowProbe()
    {
        // Each sample must include discovery/startup of the video, with no warm session from another candidate.
        return ApplicationFlowProbe.CheckAsync;
    }

    internal Canonical5ProbeService(IProbeEngineRunner runner,
        Func<string, CancellationToken, Task<bool>> probeTarget,
        Func<AutoScope, CancellationToken, Task<ApplicationFlowResult>> probeFlows)
    {
        _runner = runner;
        _probeTarget = async (host, ct) => new FlowEvidence(await probeTarget(host, ct).ConfigureAwait(false), "injected transport probe");
        _probeFlows = probeFlows;
    }

    internal Canonical5ProbeService(IProbeEngineRunner runner,
        Func<string, CancellationToken, Task<FlowEvidence>> probeTarget,
        Func<AutoScope, CancellationToken, Task<ApplicationFlowResult>> probeFlows,
        bool evidenceProbe)
    {
        _runner = runner;
        _probeTarget = probeTarget;
        _probeFlows = probeFlows;
    }

    public void Dispose() => _runner.Dispose();

    // Capture full candidate wall-clock duration INCLUDING cleanup. An earlier version
    // logged phase timings before finally stopped winws2, underreporting total scan cost.
    public async Task<Canonical5ProbeResult> EvaluateCandidateAsync(
        Preset preset,
        Action<string, bool>? onHostProbed,
        CancellationToken ct,
        bool bypassAll = false,
        IReadOnlyList<string>? targets = null,
        bool disableQuic = false,
        AutoScope? applicationScope = null,
        ProbeLaunchOptions? launchOptions = null,
        Action<string>? onProgress = null,
        Func<CancellationToken, Task<ServiceCandidateAssessment>>? serviceProbe = null)
    {
        var wallClock = Stopwatch.StartNew();
        Canonical5ProbeResult? result = null;
        long stopMs = 0;
        try
        {
            result = await EvaluateCandidateCoreAsync(
                preset, onHostProbed, ct, bypassAll, targets, disableQuic,
                applicationScope, launchOptions, onProgress, serviceProbe).ConfigureAwait(false);
        }
        finally
        {
            var stopWatch = Stopwatch.StartNew();
            try
            {
                _runner.Stop();
                // Retain the proven inter-candidate settling interval. Optimize only
                // after live WinDivert detach measurements; cancellation still cleans up.
                await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                stopMs = stopWatch.ElapsedMilliseconds;
            }
        }

        // All early exits (including Stage 1 rejection and engine-not-ready) report
        // their actual stop time rather than synthetic 0/200 ms. Log only now.
        var phases = result!.PhaseTimings ?? new ProbePhaseTimings(0, 0, 0, 0, 0, 0);
        result = result with
        {
            PhaseTimings = phases with { StopMs = stopMs, TotalMs = wallClock.ElapsedMilliseconds }
        };
        ScanProbeLog.Append(result);
        return result;
    }

    private async Task<Canonical5ProbeResult> EvaluateCandidateCoreAsync(
        Preset preset,
        Action<string, bool>? onHostProbed,
        CancellationToken ct,
        bool bypassAll = false,
        IReadOnlyList<string>? targets = null,
        bool disableQuic = false,
        AutoScope? applicationScope = null,
        ProbeLaunchOptions? launchOptions = null,
        Action<string>? onProgress = null,
        Func<CancellationToken, Task<ServiceCandidateAssessment>>? serviceProbe = null)
    {
        targets ??= CanonicalTargets;
        targets = targets.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (targets.Count == 0 && serviceProbe is null) throw new ArgumentException("At least one probe target is required.", nameof(targets));
        // Omitting the scope must never silently turn a service check into HTTPS-only WORK.
        var inferredScope = ScopeForTargets(targets);
        if (applicationScope.HasValue && applicationScope != AutoScope.SelectedServices && inferredScope.HasValue && applicationScope != inferredScope)
            throw new ArgumentException("Режим проверки должен соответствовать выбранным сервисам.", nameof(applicationScope));
        if (applicationScope != AutoScope.SelectedServices) applicationScope ??= inferredScope;
        ct.ThrowIfCancellationRequested();
        var probeResults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var targetDetails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets) probeResults[t] = false;

        using var progress = new ProbeProgress(onProgress);
        var sw = Stopwatch.StartNew();
        long startupMs = 0, stage1Ms = 0, stage2Ms = 0, flowsMs = 0;
        ServiceCandidateAssessment? serviceAssessment = null;
        try
        {
            var args = (launchOptions ?? new()).BuildArguments(preset, bypassAll, disableQuic);
            progress.Stage("Запуск стратегии и ожидание готовности движка");
            var phaseSw = Stopwatch.StartNew();
            await Task.Run(() => _runner.Start(args), ct).ConfigureAwait(false);
            await _runner.WaitReadyAsync(ct).ConfigureAwait(false);

            if (!_runner.IsReady)
            {
                await Task.Delay(300, ct).ConfigureAwait(false);
                await Task.Run(() => _runner.Start(args), ct).ConfigureAwait(false);
                await _runner.WaitReadyAsync(ct).ConfigureAwait(false);
            }
            startupMs = phaseSw.ElapsedMilliseconds;

            if (serviceProbe is not null && targets.Count == 0)
            {
                phaseSw.Restart();
                var assessment = await serviceProbe(ct).ConfigureAwait(false);
                flowsMs = phaseSw.ElapsedMilliseconds;
                sw.Stop();
                bool passed = assessment.MeetsSelectedServices(assessment.Services.Keys.ToArray());
                string serviceSummary = string.Join(" · ", assessment.AllEvidence.Select(x => $"{x.Service}/{x.Stage}={x.Status}"));
                return Finish(new Canonical5ProbeResult(preset.Name, preset.ReferenceId ?? preset.Fingerprint,
                    passed, passed ? 1 : 0, 1, assessment.AllEvidence.Where(x => x.LatencyMs.HasValue)
                        .Select(x => x.LatencyMs!.Value).DefaultIfEmpty(0).Max(), probeResults, serviceSummary,
                    PhaseTimings: new ProbePhaseTimings(startupMs, 0, 0, flowsMs, 200, sw.ElapsedMilliseconds),
                    ServiceAssessment: assessment));
            }

            if (!_runner.IsReady)
            {
                sw.Stop();
                return Finish(new Canonical5ProbeResult(
                    preset.Name,
                    preset.ReferenceId ?? preset.Fingerprint,
                    IsWork: false,
                    PassCount: 0,
                    TotalCount: targets.Count,
                    LatencyMs: 0,
                    Probes: probeResults,
                    Summary: Loc.T("Движок не запустился") + ": " + _runner.DiagnosticOutput,
                    CheckUnavailable: true,
                    PhaseTimings: new ProbePhaseTimings(startupMs, 0, 0, 0, 0, sw.ElapsedMilliseconds)
                ));
            }

            using var sem = new SemaphoreSlim(6);
            var durations = new List<long>();
            var hostAnyOk = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var targetAttempts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var targetOutcomes = new Dictionary<string, ProbeTargetOutcome>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in targets)
            {
                targetAttempts[t] = new List<string>();
                targetOutcomes[t] = ProbeTargetOutcome.NotTested;
            }

            // --- STAGE 1: Первичный отсев (1 запрос на target, fail-fast при первом подтверждённом отказе) ---
            progress.Stage("Первичный отсев · по 1 запросу на цель");
            phaseSw.Restart();
            bool stage1Passed = true;
            string? firstFailHost = null;
            object stage1Lock = new();
            using (var stage1Cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var stage1Tasks = targets.Select(async target =>
                {
                    await sem.WaitAsync(stage1Cts.Token).ConfigureAwait(false);
                    try
                    {
                        stage1Cts.Token.ThrowIfCancellationRequested();
                        var timer = Stopwatch.StartNew();
                        progress.Update($"{target} · первичный запрос");
                        var evidence = await _probeTarget(target, stage1Cts.Token).ConfigureAwait(false);
                        timer.Stop();

                        // GXB-141: Дешёвый быстрый повтор перед тем, как считать цель сбойной
                        if (evidence.Passed != true && !stage1Cts.IsCancellationRequested && !ct.IsCancellationRequested)
                        {
                            await Task.Delay(150, stage1Cts.Token).ConfigureAwait(false);
                            var retryTimer = Stopwatch.StartNew();
                            var retryEvidence = await _probeTarget(target, stage1Cts.Token).ConfigureAwait(false);
                            retryTimer.Stop();
                            if (retryEvidence.Passed == true)
                            {
                                evidence = retryEvidence;
                                timer = retryTimer;
                            }
                        }

                        lock (durations) durations.Add(Math.Max(1, timer.ElapsedMilliseconds));
                        bool stepOk = evidence.Passed == true;
                        lock (stage1Lock)
                        {
                            probeResults[target] = stepOk;
                            hostAnyOk[target] = stepOk;
                            targetOutcomes[target] = stepOk
                                ? ProbeTargetOutcome.Pass
                                : ClassifyFailureOutcome(evidence.Detail);
                            targetAttempts[target].Add($"1/3: {evidence.Detail} ({timer.ElapsedMilliseconds} ms)");
                            if (!stepOk)
                            {
                                stage1Passed = false;
                                firstFailHost ??= target;
                                // Только достоверный отказ целевого сервиса безопасен для fail-fast.
                                // Ошибки транспорта требуют собрать независимые результаты целей.
                                if (targetOutcomes[target] == ProbeTargetOutcome.ConfirmedFail)
                                    try { stage1Cts.Cancel(); } catch (ObjectDisposedException) { }
                            }
                        }
                        onHostProbed?.Invoke(target, stepOk);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Canceled by fail-fast because another target confirmed failure
                        lock (stage1Lock)
                        {
                            targetOutcomes[target] = ProbeTargetOutcome.NotTested;
                            targetAttempts[target].Add($"пропущен (fail-fast отсев после отказа на {firstFailHost ?? "другом хосте"})");
                        }
                    }
                    finally
                    {
                        sem.Release();
                    }
                });

                try
                {
                    await Task.WhenAll(stage1Tasks).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Fail-fast triggered
                }
            }

            stage1Ms = phaseSw.ElapsedMilliseconds;
            ct.ThrowIfCancellationRequested();

            if (!stage1Passed || !_runner.IsAlive || !targets.All(t => probeResults.TryGetValue(t, out bool ok) && ok))
            {
                sw.Stop();
                bool engineAliveEarly = _runner.IsAlive;
                if (!engineAliveEarly)
                    foreach (var target in targets) probeResults[target] = false;

                foreach (var t in targets)
                {
                    targetDetails[t] = targetAttempts[t].Count > 0
                        ? string.Join("; ", targetAttempts[t])
                        : "пропущен (fail-fast отсев)";
                }

                int earlyPassCount = probeResults.Values.Count(v => v);
                int earlyTotalCount = targets.Count;
                long earlyLatencyMs = durations.Count > 0 ? durations.Max() : 0;
                string earlySummary = Loc.T("{0}/{1} целей (не прошло)", earlyPassCount, earlyTotalCount);
                earlySummary += $" · первичный отсев; худшая задержка {earlyLatencyMs} ms";
                if (earlyPassCount < earlyTotalCount)
                    earlySummary += " · " + string.Join("; ", targetDetails.Where(p => !probeResults[p.Key]).Select(p => p.Key + ": " + p.Value));

                return Finish(new Canonical5ProbeResult(
                    preset.Name,
                    preset.ReferenceId ?? preset.Fingerprint,
                    IsWork: false,
                    PassCount: earlyPassCount,
                    TotalCount: earlyTotalCount,
                    LatencyMs: earlyLatencyMs,
                    Probes: probeResults,
                    Summary: earlySummary,
                    Flows: null,
                    CheckUnavailable: !engineAliveEarly,
                    TargetDetails: targetDetails,
                    TargetOutcomes: targetOutcomes,
                    PhaseTimings: new ProbePhaseTimings(startupMs, stage1Ms, 0, 0, 0, sw.ElapsedMilliseconds)
                ));
            }

            // --- STAGE 2: Финальное подтверждение WORK (повторные проверки до 3 запросов на цель + потоковые пробы) ---
            progress.Stage("Подтверждение WORK · повторные проверки 2-3");
            phaseSw.Restart();
            var stage2Tasks = targets.Select(async target =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    bool ok = probeResults[target];
                    bool anyOk = hostAnyOk.TryGetValue(target, out bool aOk) && aOk;
                    for (int attempt = 1; attempt < 3; attempt++)
                    {
                        var timer = Stopwatch.StartNew();
                        progress.Update($"{target} · запрос {attempt + 1}/3");
                        var evidence = await _probeTarget(target, ct).ConfigureAwait(false);
                        timer.Stop();
                        lock (durations) durations.Add(Math.Max(1, timer.ElapsedMilliseconds));
                        bool stepOk = evidence.Passed == true;
                        ok &= stepOk;
                        anyOk |= stepOk;
                        lock (targetAttempts)
                        {
                            targetAttempts[target].Add($"{attempt + 1}/3: {evidence.Detail} ({timer.ElapsedMilliseconds} ms)");
                        }
                        if (!stepOk)
                        {
                            lock (targetOutcomes) targetOutcomes[target] = ClassifyFailureOutcome(evidence.Detail);
                            break;
                        }
                    }
                    lock (probeResults)
                    {
                        probeResults[target] = ok;
                        hostAnyOk[target] = anyOk;
                        if (ok) targetOutcomes[target] = ProbeTargetOutcome.Pass;
                    }
                    onHostProbed?.Invoke(target, ok);
                    return ok;
                }
                finally
                {
                    sem.Release();
                }
            });

            await Task.WhenAll(stage2Tasks).ConfigureAwait(false);
            stage2Ms = phaseSw.ElapsedMilliseconds;
            ct.ThrowIfCancellationRequested();

            foreach (var t in targets)
            {
                targetDetails[t] = string.Join("; ", targetAttempts[t]);
            }

            bool engineAlive = _runner.IsAlive;
            if (!engineAlive)
                foreach (var target in targets) probeResults[target] = false;

            int passCount = probeResults.Values.Count(v => v);
            int totalCount = targets.Count;
            // A strategy is usable only when every selected target passes. A majority result can
            // hide a broken service (for example all YouTube targets pass while Discord is dead),
            // and Fast Pick must never stop on that partial result.
            bool isWork = engineAlive && totalCount > 0 && passCount == totalCount;
            ApplicationFlowResult? flows = null;
            if (serviceProbe is null && isWork && engineAlive && applicationScope is { } activeScope && activeScope != AutoScope.SelectedServices)
            {
                phaseSw.Restart();
                bool ytHasHtml = !targets.Any(t => t.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase))
                    || (hostAnyOk.TryGetValue("www.youtube.com", out bool ytAny) && ytAny);
                bool dcHasApiOrGateway = !targets.Any(t => t.Equals("discord.com", StringComparison.OrdinalIgnoreCase)
                                                        || t.Equals("gateway.discord.gg", StringComparison.OrdinalIgnoreCase))
                    || (hostAnyOk.TryGetValue("discord.com", out bool dc1) && dc1)
                    || (hostAnyOk.TryGetValue("gateway.discord.gg", out bool dc2) && dc2);
                var session = new YouTubeMediaSession();
                bool ytStopped = false;
                bool dcStopped = false;

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var timer = Stopwatch.StartNew();
                    string serviceName = applicationScope == AutoScope.Discord ? "Gateway Discord" : applicationScope == AutoScope.YouTube ? "Видеоданные YouTube" : "Видеоданные YouTube + Gateway Discord";
                    progress.Stage($"{serviceName} · замер {attempt + 1}/3", applicationScope == AutoScope.Discord ? 12 : 25);

                    ApplicationFlowResult sample;
                    if (_defaultFlowProbe)
                    {
                        var needYt = applicationScope.Value is AutoScope.YouTube or AutoScope.Both;
                        var needDc = applicationScope.Value is AutoScope.Discord or AutoScope.Both;
                        FlowEvidence ytEv;
                        FlowEvidence dcEv;

                        if (needYt && (!ytHasHtml || ytStopped))
                            ytEv = !ytHasHtml
                                ? new FlowEvidence(null, "получение тестовой ссылки: сайт недоступен (0/3); передача видео не проверена")
                                : flows!.YouTubeVideo;
                        else if (!needYt)
                            ytEv = new FlowEvidence(null, "не выбран");
                        else
                            ytEv = default!;

                        if (needDc && (!dcHasApiOrGateway || dcStopped))
                            dcEv = !dcHasApiOrGateway
                                ? new FlowEvidence(false, "API/Gateway: сайт недоступен (0/3)")
                                : flows!.DiscordGateway;
                        else if (!needDc)
                            dcEv = new FlowEvidence(null, "не выбран");
                        else
                            dcEv = default!;

                        bool runYt = needYt && ytHasHtml && !ytStopped;
                        bool runDc = needDc && dcHasApiOrGateway && !dcStopped;

                        async Task<FlowEvidence> RunYouTubeVerifiedFlowAsync()
                        {
                            if (attempt == 0)
                            {
                                var app = await YouTubeApplicationProbe.CheckAsync(ct).ConfigureAwait(false);
                                if (!app.Ok)
                                    return new FlowEvidence(false, app.Details);
                            }
                            return (await ApplicationFlowProbe.CheckAsync(AutoScope.YouTube, session, ct, progress.Update).ConfigureAwait(false)).YouTubeVideo;
                        }

                        if (runYt && runDc)
                        {
                            var ytTask = RunYouTubeVerifiedFlowAsync();
                            var dcTask = ApplicationFlowProbe.CheckAsync(AutoScope.Discord, session, ct, progress.Update);
                            await Task.WhenAll(ytTask, dcTask).ConfigureAwait(false);
                            ytEv = await ytTask.ConfigureAwait(false);
                            dcEv = (await dcTask.ConfigureAwait(false)).DiscordGateway;
                        }
                        else if (runYt)
                        {
                            ytEv = await RunYouTubeVerifiedFlowAsync().ConfigureAwait(false);
                        }
                        else if (runDc)
                        {
                            dcEv = (await ApplicationFlowProbe.CheckAsync(AutoScope.Discord, session, ct, progress.Update).ConfigureAwait(false)).DiscordGateway;
                        }

                        sample = new ApplicationFlowResult(ytEv, dcEv);
                        if (ytEv.Passed == false) ytStopped = true;
                        if (dcEv.Passed == false) dcStopped = true;
                    }
                    else
                    {
                        sample = await _probeFlows(applicationScope.Value, ct).ConfigureAwait(false);
                    }

                    progress.Update(sample.Summary);
                    timer.Stop();
                    durations.Add(Math.Max(1, timer.ElapsedMilliseconds));
                    ct.ThrowIfCancellationRequested();
                    // Keep each service's weakest evidence independently; Discord must not hide YouTube.
                    flows = flows is null ? sample : new(
                        Weakest(flows.YouTubeVideo, sample.YouTubeVideo),
                        Weakest(flows.DiscordGateway, sample.DiscordGateway));
                    isWork &= _runner.IsAlive && sample.Passes(applicationScope.Value);
                    if (!_runner.IsAlive) break;
                    if (_defaultFlowProbe &&
                        (applicationScope == AutoScope.YouTube && ytStopped ||
                         applicationScope == AutoScope.Discord && dcStopped ||
                         applicationScope == AutoScope.Both && (!ytHasHtml || ytStopped) && (!dcHasApiOrGateway || dcStopped)))
                    {
                        break;
                    }
                }
                flowsMs = phaseSw.ElapsedMilliseconds;
            }
            sw.Stop();
            // Worst measured request/flow, excluding engine startup and semaphore queue time.
            long latencyMs = durations.Count > 0 ? durations.Max() : 0;

            string summary = isWork
                ? Loc.T("{0}/{1} целей доступны ({2} ms)", passCount, totalCount, latencyMs)
                : passCount == totalCount && flows?.IsConclusive(applicationScope ?? AutoScope.Both) != true
                ? $"HTTPS {passCount}/{totalCount}; прикладная проверка не подтверждена"
                : Loc.T("{0}/{1} целей (не прошло)", passCount, totalCount);
            if (flows is not null) summary += " · " + flows.Summary;

            if (serviceProbe is not null)
            {
                phaseSw.Restart();
                var assessment = await serviceProbe(ct).ConfigureAwait(false);
                flowsMs += phaseSw.ElapsedMilliseconds;
                bool servicesPass = assessment.MeetsSelectedServices(assessment.Services.Keys.ToArray());
                isWork &= servicesPass;
                summary += " · " + string.Join(" · ", assessment.AllEvidence.Select(x => $"{x.Service}/{x.Stage}={x.Status}"));
                serviceAssessment = assessment;
            }
            summary += $" · до 3 повторов; худшая задержка {latencyMs} ms";
            if (passCount < totalCount)
                summary += " · " + string.Join("; ", targetDetails.Where(p => !probeResults[p.Key]).Select(p => p.Key + ": " + p.Value));

            return Finish(new Canonical5ProbeResult(
                preset.Name,
                preset.ReferenceId ?? preset.Fingerprint,
                IsWork: isWork,
                PassCount: passCount,
                TotalCount: totalCount,
                LatencyMs: latencyMs,
                Probes: probeResults,
                Summary: summary,
                Flows: flows,
                TargetDetails: targetDetails,
                TargetOutcomes: targetOutcomes,
                PhaseTimings: new ProbePhaseTimings(startupMs, stage1Ms, stage2Ms, flowsMs, 200, sw.ElapsedMilliseconds),
                ServiceAssessment: serviceAssessment
            ));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            foreach (var target in targets) probeResults[target] = false;
            return Finish(new Canonical5ProbeResult(preset.Name, preset.ReferenceId ?? preset.Fingerprint,
                false, 0, targets.Count, 0, probeResults, Loc.T("Ошибка проверки: {0}", ex.Message), CheckUnavailable: true));
        }
    }

    private static FlowEvidence Weakest(FlowEvidence previous, FlowEvidence next)
    {
        static int Rank(FlowEvidence value) => value.Passed == false ? 0 : value.Passed is null ? 1 : 2;
        if (Rank(next) < Rank(previous)) return next;
        if (Rank(next) > Rank(previous)) return previous;
        return next.MegabitsPerSecond is { } speed &&
            (previous.MegabitsPerSecond is null || speed < previous.MegabitsPerSecond) ? next : previous;
    }

    // The outer EvaluateCandidateAsync logs once cleanup and wall-clock timing are complete.
    private static Canonical5ProbeResult Finish(Canonical5ProbeResult result) => result;

    internal static ProbeTargetOutcome ClassifyFailureOutcome(string detail, bool? isNetworkOnline = null)
    {
        if (!(isNetworkOnline ?? NetworkInterface.GetIsNetworkAvailable()))
            return ProbeTargetOutcome.NetworkOffline;
        // curl's exit code is more reliable than localized error text. Missing
        // response caused by DNS/connect/reset/SSL failure must not become
        // ConfirmedFail and trigger Stage 1 fail-fast. Exit 22 is the exception:
        // with --fail, curl returns it for an actual HTTP >= 400 response.
        int lastParen = detail.LastIndexOf('(');
        if (lastParen >= 0 && detail.EndsWith(')') &&
            int.TryParse(detail.AsSpan(lastParen + 1, detail.Length - lastParen - 2), out int curlExitCode) &&
            curlExitCode != 0)
            return curlExitCode switch
            {
                5 or 6 => ProbeTargetOutcome.DnsError,
                28 => ProbeTargetOutcome.TransientTimeout,
                22 => ProbeTargetOutcome.ConfirmedFail,
                _ => ProbeTargetOutcome.TransportError
            };
        if (detail.Contains("ошибка транспорта", StringComparison.OrdinalIgnoreCase))
            return ProbeTargetOutcome.TransportError;
        if (detail.Contains("DNS", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("name resolution", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("(5)", StringComparison.Ordinal) ||
            detail.Contains("(6)", StringComparison.Ordinal))
            return ProbeTargetOutcome.DnsError;
        if (detail.Contains("тайм-аут", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("(28)", StringComparison.Ordinal))
            return ProbeTargetOutcome.TransientTimeout;
        if (detail.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("соединен", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("(7)", StringComparison.Ordinal) ||
            detail.Contains("(35)", StringComparison.Ordinal) ||
            detail.Contains("(52)", StringComparison.Ordinal) ||
            detail.Contains("(55)", StringComparison.Ordinal) ||
            detail.Contains("(56)", StringComparison.Ordinal) ||
            detail.Contains("(60)", StringComparison.Ordinal) ||
            detail.Contains("(92)", StringComparison.Ordinal))
            return ProbeTargetOutcome.TransportError;
        return ProbeTargetOutcome.ConfirmedFail;
    }

    public Task<BaselineCheckResult> MeasureBaselineOffAsync(AutoScope scope, CancellationToken ct, Action<string>? onProgress = null)
        => MeasureBaselineOffAsync(scope, ct, onProgress, networkAvailableOverride: null);

    internal async Task<BaselineCheckResult> MeasureBaselineOffAsync(AutoScope scope, CancellationToken ct, Action<string>? onProgress, bool? networkAvailableOverride)
    {
        if (!(networkAvailableOverride ?? NetworkInterface.GetIsNetworkAvailable()))
            return new BaselineCheckResult(BaselineCheckStatus.NetworkOffline, Loc.T("Нет подключения к сети (оффлайн). Проверьте Wi-Fi или кабель."));

        try
        {
            var targets = scope.GoalHosts();
            onProgress?.Invoke(Loc.T("Базовая проверка без обхода (OFF)…"));
            var hostTasks = targets.Select(t => _probeTarget(t, ct)).ToArray();
            var hostResults = await Task.WhenAll(hostTasks).ConfigureAwait(false);
            var failedTargets = hostResults.Where(r => r.Passed != true).ToArray();
            if (failedTargets.Length > 0)
            {
                var failureOutcomes = failedTargets.Select(r => r.Passed is null
                    ? ProbeTargetOutcome.NotTested
                    : ClassifyFailureOutcome(r.Detail, isNetworkOnline: true)).ToArray();
                if (failureOutcomes.Any(outcome => outcome == ProbeTargetOutcome.NetworkOffline))
                    return new BaselineCheckResult(BaselineCheckStatus.NetworkOffline, Loc.T("Сеть отключилась во время базовой проверки."));
                if (failureOutcomes.Any(outcome => outcome is ProbeTargetOutcome.TransientTimeout or ProbeTargetOutcome.DnsError or ProbeTargetOutcome.TransportError or ProbeTargetOutcome.NotTested))
                    return new BaselineCheckResult(BaselineCheckStatus.Inconclusive, Loc.T("Базовая проверка не дала надёжного сетевого ответа. Проверьте соединение и повторите; скан стратегий не запускался."));
                return new BaselineCheckResult(BaselineCheckStatus.BypassNeeded, Loc.T("Без обхода часть целей недоступна — нужен подбор стратегии."));
            }

            var flows = await _probeFlows(scope, ct).ConfigureAwait(false);
            if (flows.Passes(scope))
                return new BaselineCheckResult(
                    BaselineCheckStatus.NotNeeded,
                    Loc.T("Выбранные сервисы (включая видео/Gateway) уже работают напрямую без обхода (NOT_NEEDED)."),
                    flows);

            var selectedFlows = new List<FlowEvidence>();
            if (scope != AutoScope.Discord) selectedFlows.Add(flows.YouTubeVideo);
            if (scope != AutoScope.YouTube) selectedFlows.Add(flows.DiscordGateway);
            if (selectedFlows.Any(flow => flow.Passed is null ||
                    flow.Passed == false && ClassifyFailureOutcome(flow.Detail, isNetworkOnline: true) is ProbeTargetOutcome.TransientTimeout or ProbeTargetOutcome.DnsError or ProbeTargetOutcome.TransportError or ProbeTargetOutcome.NetworkOffline))
                return new BaselineCheckResult(BaselineCheckStatus.Inconclusive, Loc.T("Прикладной поток не удалось проверить из-за временной сетевой ошибки. Повторите проверку; скан стратегий не запускался."), flows);

            return new BaselineCheckResult(BaselineCheckStatus.BypassNeeded, Loc.T("Без обхода поток не проходит — запускаю подбор стратегии."), flows);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new BaselineCheckResult(BaselineCheckStatus.Unavailable, ex.Message);
        }
    }

    public static async Task<bool> ProbeTargetAsync(string target, CancellationToken ct)
        => (await ProbeTargetWithDetailAsync(target, ct).ConfigureAwait(false)).Passed == true;

    private static async Task<FlowEvidence> ProbeTargetWithDetailAsync(string target, CancellationToken ct)
    {
        var (ok, code, exitCode) = await NetProbe.RunCurlAsync(NetProbe.HostToUrl(target), null, ct).ConfigureAwait(false);
        string detail = exitCode switch { 0 => "ответ получен", 28 => "тайм-аут", 35 => "ошибка соединения/TLS", _ => "ошибка транспорта" };
        return new(ok && IsExpectedTargetResponse(target, code), $"HTTP {code}; {detail} ({exitCode})");
    }

    internal static AutoScope? ScopeForTargets(IEnumerable<string> targets)
    {
        var hosts = targets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool youtube = AutoScope.YouTube.GoalHosts().Any(hosts.Contains);
        bool discord = AutoScope.Discord.GoalHosts().Any(hosts.Contains);
        if (youtube && discord) return AutoScope.Both;
        if (youtube) return AutoScope.YouTube;
        if (discord) return AutoScope.Discord;
        return null;
    }

    internal static bool IsExpectedTargetResponse(string target, string code)
    {
        if (int.TryParse(code, out int status) && status is >= 200 and <= 299) return true;
        // These bare service roots intentionally return an error. This is reachability evidence
        // only; WORK additionally requires real video bytes and/or the Discord WebSocket Hello.
        return target.Trim().ToLowerInvariant() switch
        {
            "cdn.discordapp.com" or "challenges.cloudflare.com" => code == "403",
            "i.ytimg.com" or "updates.discord.com" => code == "404",
            "gateway.discord.gg" => code is "400" or "404",
            "clientconfig.rpg.riotgames.com" => code == "405",
            "auth.riotgames.com" => code == "404",
            "entitlements.auth.riotgames.com" => code == "307",
            _ => false
        };
    }
}

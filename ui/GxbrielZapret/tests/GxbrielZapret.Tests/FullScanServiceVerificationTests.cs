using System.IO;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class FullScanServiceVerificationTests : IDisposable
{
    private readonly string? _previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
    public FullScanServiceVerificationTests() => Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT",
        Path.Combine(Path.GetTempPath(), "gx-fullscan-proof-" + Guid.NewGuid().ToString("N")));
    public void Dispose() => Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", _previous);

    internal static ApplicationFlowResult Flows(bool? video = true, bool gateway = true) =>
        new(new(video, "video evidence", video == true ? ApplicationFlowProbe.VideoSampleBytes : 0),
            new(gateway, "gateway evidence"));

    [Fact]
    public async Task DiscordTransportFailureTriggersFailFastAndSkipsFlowMeasures()
    {
        int samples = 0;
        using var service = new Canonical5ProbeService(new FakeRunner(),
            (host, _) => Task.FromResult(host != "discord.com"),
            (_, _) => { samples++; return Task.FromResult(Flows()); });
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: AutoScope.Both.GoalHosts());
        Assert.Equal(0, samples);
        Assert.Null(result.Flows);
        Assert.False(result.IsWork);
        Assert.Contains("первичный отсев", result.Summary);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(null, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task NineHttpsSuccessesRequireApplicationProofEvenWhenCallerOmitsScope(bool? video, bool gateway, bool expected)
    {
        var runner = new FakeRunner();
        AutoScope? checkedScope = null;
        using var service = new Canonical5ProbeService(runner, (_, _) => Task.FromResult(true), (scope, _) =>
        {
            checkedScope = scope;
            return Task.FromResult(Flows(video, gateway));
        });
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: AutoScope.Both.GoalHosts());
        Assert.Equal(9, result.PassCount);
        Assert.Equal(AutoScope.Both, checkedScope);
        Assert.Equal(expected, result.IsWork);
        Assert.Equal(video is null && gateway, result.IsInconclusive);
        Assert.False(runner.IsAlive);
        var score = MainViewModel.ScoreFromCanonicalResult(result);
        Assert.Equal(expected, score.IsStrictWork);
        if (!expected) Assert.DoesNotContain("всё прошло", score.Detail);
    }

    [Fact]
    public async Task YoutubeOnlyDoesNotRequireUnselectedDiscord()
    {
        using var service = new Canonical5ProbeService(new FakeRunner(), (_, _) => Task.FromResult(true), (scope, _) =>
        {
            Assert.Equal(AutoScope.YouTube, scope);
            return Task.FromResult(Flows(gateway: false));
        });
        Assert.True((await service.EvaluateCandidateAsync(new Preset(), null, CancellationToken.None,
            targets: AutoScope.YouTube.GoalHosts())).IsWork);
    }

    [Fact]
    public async Task CancellationDuringVideoCheckStopsCandidateAndCannotProduceWork()
    {
        var runner = new FakeRunner();
        using var stop = new CancellationTokenSource();
        using var service = new Canonical5ProbeService(runner, (_, _) => Task.FromResult(true), (_, token) =>
        {
            stop.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Flows());
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EvaluateCandidateAsync(
            new Preset(), null, stop.Token));
        Assert.False(runner.IsAlive);
    }

    [Fact]
    public async Task ProbeUsesTheSameHostlistAndCaptureOptionsAsNormalLaunch()
    {
        Directory.CreateDirectory(AppPaths.AppDataRoot);
        string hostlist = Path.Combine(AppPaths.AppDataRoot, "selected.txt");
        File.WriteAllText(hostlist, "youtube.com\ndiscord.com\n");
        var options = new ProbeLaunchOptions(hostlist, GameFilter: true);
        var preset = ReferenceStrategyCatalog.All[0].ToPreset();
        var expected = EngineService.BuildArguments(preset, hostlist, gameFilter: true, disableQuic: true, forLaunch: true);
        var runner = new FakeRunner();
        using var service = new Canonical5ProbeService(runner, (_, _) => Task.FromResult(true), (_, _) => Task.FromResult(Flows()));
        await service.EvaluateCandidateAsync(preset, null, CancellationToken.None, disableQuic: true, launchOptions: options);
        Assert.Equal(expected, runner.Arguments);
        Assert.DoesNotContain(runner.Arguments, arg => arg.Contains("probe-targets-"));
    }

    [Theory]
    [InlineData("discord.com", "403", false)]
    [InlineData("discord.com", "429", false)]
    [InlineData("discord.com", "503", false)]
    [InlineData("redirector.googlevideo.com", "403", false)]
    [InlineData("gateway.discord.gg", "503", false)]
    [InlineData("updates.discord.com", "503", false)]
    [InlineData("discord.com", "200", true)]
    [InlineData("cdn.discordapp.com", "403", true)]
    [InlineData("i.ytimg.com", "404", true)]
    [InlineData("clientconfig.rpg.riotgames.com", "405", true)]
    [InlineData("auth.riotgames.com", "404", true)]
    [InlineData("entitlements.auth.riotgames.com", "307", true)]
    [InlineData("clientconfig.rpg.riotgames.com", "503", false)]
    [InlineData("clientconfig.rdevs.com", "405", false)]
    public void TransportResponseIsNotAutomaticallyServiceSuccess(string host, string code, bool expected) =>
        Assert.Equal(expected, Canonical5ProbeService.IsExpectedTargetResponse(host, code));

    [Fact]
    public void RiotGoalHostsExcludedFromAutoScope_WorkIsExclusivelyDiscordAndYouTube()
    {
        var hosts = AutoScope.Both.GoalHosts();
        Assert.DoesNotContain("clientconfig.rdevs.com", hosts);
        Assert.DoesNotContain("clientconfig.rpg.riotgames.com", hosts);
        Assert.DoesNotContain("bacon.secure.dyn.riotcdn.net", hosts);
        Assert.Equal(AutoScope.Both, Canonical5ProbeService.ScopeForTargets(hosts));
    }

    [Fact]
    public void HttpsOnlyCannotBeWrittenAsWork()
    {
        var service = new PresetService();
        service.LoadForNetwork("net");
        var preset = service.ReferencePresets[0];
        Assert.Throws<InvalidOperationException>(() => service.UpdateStrategyProbeState(preset, "WORK",
            "verified_Discord + YouTube_9_of_9", AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true), 9, 9, 10, "net"));
        Assert.False(preset.IsWork);
    }

    [Fact]
    public void SelectedServiceWorkCanBePersistedWithoutRequiringWebTargets()
    {
        var service = new PresetService();
        service.LoadForNetwork("telegram-only");
        var preset = service.ReferencePresets[0];
        var now = DateTimeOffset.UtcNow;
        var evidence = new ServiceProbeEvidence(SelectedServices.Telegram, ServiceProbeStage.Chat,
            ServiceProbeStatus.Passed, now, TimeSpan.FromMilliseconds(50), "Telegram chat handshake", LatencyMs: 50,
            P95Ms: 50, LossRate: 0, Attempts: 3);
        var assessment = new ServiceCandidateAssessment("GX-B01",
            new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>
            {
                [SelectedServices.Telegram] = [evidence]
            }, now, "4");

        service.UpdateStrategyProbeState(preset, "WORK", "verified_selected_services_4",
            new Dictionary<string, bool>(), 0, 0, 50, "telegram-only", serviceAssessment: assessment);

        Assert.True(preset.IsWork);
        Assert.False(preset.IsWorkFor(AutoScope.Both.GoalHosts()));
        Assert.True(preset.ServiceAssessments["4"].MeetsSelectedServices([SelectedServices.Telegram]));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void OlderWorkIsInvalidatedWithoutErasingHistoricalResult(int version)
    {
        StrategyStateStore.SaveSingleState("net", new()
        {
            Id = "GX-B01", Status = "WORK", Reason = "verified_Discord + YouTube_9_of_9", ValidationVersion = version,
            PassCount = 9, TotalCount = 9, Probes = AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true)
        });
        string before = File.ReadAllText(StrategyStateStore.StateFilePath);
        var service = new PresetService();
        service.LoadForNetwork("net");
        Assert.True(service.ReferencePresets[0].IsUntested);
        Assert.Equal(before, File.ReadAllText(StrategyStateStore.StateFilePath));
    }

    [Fact]
    public void VerifiedFlowsSurviveReloadButChangedLaunchSettingsRequireRecheck()
    {
        var service = new PresetService();
        service.LoadForNetwork("net", referenceOptionsKey: "same-launch");
        service.UpdateStrategyProbeState(service.ReferencePresets[0], "WORK", "verified_Discord + YouTube_9_of_9",
            AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true), 9, 9, 10, "net", Flows(), "same-launch");
        service.LoadForNetwork("net", referenceOptionsKey: "same-launch");
        Assert.True(service.ReferencePresets[0].IsWork);
        Assert.Contains("video evidence", service.ReferencePresets[0].VerifiedFlowSummary);
        service.LoadForNetwork("net", referenceOptionsKey: "changed-launch");
        Assert.True(service.ReferencePresets[0].IsUntested);
        service.LoadForNetwork("net", referenceOptionsKey: "same-launch");
        Assert.True(service.ReferencePresets[0].IsWork);
    }

    [Fact]
    public void UnknownVideoSurvivesReloadAsNeitherWorkNorBroken()
    {
        var service = new PresetService();
        service.LoadForNetwork("net");
        service.UpdateStrategyProbeState(service.ReferencePresets[0], "INCONCLUSIVE", "inconclusive_Both_9_of_9",
            AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true), 9, 9, 20, "net", Flows(null));
        service.LoadForNetwork("net");
        var preset = service.ReferencePresets[0];
        Assert.True(preset.IsInconclusive);
        Assert.True(preset.IsUntested);
        Assert.False(preset.IsWork);
        Assert.False(preset.IsFailed);
        Assert.Contains("video evidence", preset.PoolStatusHint);
    }

    [Fact]
    public void LegacyFalseBrokenIsReclassifiedWithoutChangingHistoricalFile()
    {
        StrategyStateStore.SaveSingleState("net", new()
        {
            Id = "GX-B01", Status = "BROKEN", ValidationVersion = 3, PassCount = 9, TotalCount = 9,
            Probes = AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true), Flows = Flows(null)
        });
        string before = File.ReadAllText(StrategyStateStore.StateFilePath);
        var service = new PresetService();
        service.LoadForNetwork("net");
        Assert.True(service.ReferencePresets[0].IsInconclusive);
        Assert.Equal(before, File.ReadAllText(StrategyStateStore.StateFilePath));
    }

    [Fact]
    public void ProbeLogRedactsSignedMediaUrls()
    {
        string detail = ScanProbeLog.Redact("failed https://rr.googlevideo.com/video?sig=secret and wss://gateway.discord.gg/?token=secret end");
        Assert.DoesNotContain("secret", detail);
        Assert.Contains("end", detail);
    }

    [Fact]
    public async Task EngineReadinessFailureCannotClassifyTheStrategyAsBroken()
    {
        var runner = new FakeRunner(ready: false);
        using var service = new Canonical5ProbeService(runner,
            (_, _) => throw new Exception("No network probe is allowed before readiness"),
            (_, _) => throw new Exception("No flow probe is allowed before readiness"));
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None);
        Assert.True(result.CheckUnavailable);
        Assert.Equal("INCONCLUSIVE", result.Status);
        Assert.False(runner.IsAlive);
    }

    [Fact]
    public async Task InitialFailureFailsFastOnFirstAttemptWithoutStage2RepeatsOrFlows()
    {
        int calls = 0, flowCalls = 0;
        var runner = new FakeRunner();
        using var service = new Canonical5ProbeService(runner,
            (_, _) => { calls++; return Task.FromResult(false); },
            (_, _) => { flowCalls++; return Task.FromResult(Flows()); });
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: new[] { "www.youtube.com" });
        Assert.Equal(2, calls); // 1 initial probe + 1 cheap retry before confirming failure
        Assert.Equal(0, flowCalls);
        Assert.False(result.IsWork);
        Assert.False(runner.IsAlive);
        Assert.Contains("1/3", result.TargetDetails!["www.youtube.com"]);
    }

    [Fact]
    public async Task TransientFailureRecoveredByRetryDoesNotMarkBrokenImmediately()
    {
        int calls = 0, flowCalls = 0;
        var runner = new FakeRunner();
        using var service = new Canonical5ProbeService(runner,
            (_, _) => Task.FromResult(++calls > 1), // 1st probe fails, retry passes
            (_, _) => { flowCalls++; return Task.FromResult(Flows()); });
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: new[] { "www.youtube.com" });
        Assert.True(result.IsWork);
        Assert.True(flowCalls > 0);
    }

    [Fact]
    public async Task PassingStage1ExecutesStage2RepeatsAndFlowConfirmation()
    {
        var targetCalls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int flowCalls = 0;
        var runner = new FakeRunner();
        using var service = new Canonical5ProbeService(runner,
            (host, _) =>
            {
                lock (targetCalls)
                {
                    targetCalls[host] = targetCalls.TryGetValue(host, out int c) ? c + 1 : 1;
                }
                return Task.FromResult(true);
            },
            (_, _) =>
            {
                Interlocked.Increment(ref flowCalls);
                return Task.FromResult(Flows());
            });

        var targets = new[] { "www.youtube.com", "discord.com" };
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: targets, applicationScope: AutoScope.Both);

        Assert.True(result.IsWork);
        Assert.Equal(3, targetCalls["www.youtube.com"]);
        Assert.Equal(3, targetCalls["discord.com"]);
        Assert.Equal(3, flowCalls);
        Assert.NotNull(result.Flows);
    }

    [Fact]
    public async Task Stage2RepeatFailureRejectsCandidateFromWork()
    {
        int call = 0;
        int flowCalls = 0;
        var runner = new FakeRunner();
        using var service = new Canonical5ProbeService(runner,
            (_, _) =>
            {
                int current = Interlocked.Increment(ref call);
                // Call 1 (stage 1) passes, Call 2 (stage 2 repeat) fails
                return Task.FromResult(current != 2);
            },
            (_, _) =>
            {
                Interlocked.Increment(ref flowCalls);
                return Task.FromResult(Flows());
            });

        var targets = new[] { "www.youtube.com" };
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: targets, applicationScope: AutoScope.YouTube);

        Assert.False(result.IsWork);
        Assert.False(result.Probes["www.youtube.com"]);
        Assert.Equal(0, flowCalls);
        Assert.Null(result.Flows);
    }

    [Fact]
    public async Task RepeatedVideoFailureRejectsOtherwiseWorkingTransport()
    {
        int flowCalls = 0;
        using var service = new Canonical5ProbeService(new FakeRunner(), (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows(video: ++flowCalls != 2)));
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: new[] { "www.youtube.com" });
        Assert.Equal(3, flowCalls);
        Assert.False(result.IsWork);
        Assert.False(result.Flows!.YouTubeVideo.Passed);
    }

    [Fact]
    public async Task LatencyExcludesEngineStartupAndDoesNotDivideByTargetCount()
    {
        // Keep a wide margin for scheduler jitter on hosted Windows runners while still ensuring
        // the deliberately slow engine startup is excluded from the reported probe latency.
        using var service = new Canonical5ProbeService(new FakeRunner(startupMs: 3_000),
            async (_, ct) => { await Task.Delay(20, ct); return true; },
            (_, _) => Task.FromResult(Flows()));
        var result = await service.EvaluateCandidateAsync(ReferenceStrategyCatalog.All[0].ToPreset(), null,
            CancellationToken.None, targets: AutoScope.YouTube.GoalHosts());
        Assert.True(result.IsWork);
        Assert.InRange(result.LatencyMs, 15, 2_500);
    }

    [Fact]
    public void FastPickOrderPrioritizesRecommendedComboAndHostfakesplit()
    {
        var all = ReferenceStrategyCatalog.All.Select(r => r.ToPreset()).ToList();
        var ordered = MainViewModel.BuildFastPickOrder(all, AutoScope.Both.GoalHosts());
        Assert.Equal("GX-B01", ordered[0].ReferenceId);
        Assert.Equal("GX-C16", ordered[1].ReferenceId);
        Assert.Equal("GX-C15", ordered[2].ReferenceId);
    }

    [Fact]
    public void ScopeCatchAllToTargetsPreservesHostlistDomainsProfiles()
    {
        var preset = new Preset
        {
            Name = "domain-scoped",
            Args = new()
            {
                "--wf-tcp-out=443", "--wf-udp-out=443",
                "--filter-tcp=443", "--filter-l7=tls",
                "--hostlist-domains=googlevideo.com", "--hostlist-exclude-domains=redirector.googlevideo.com",
                "--payload=tls_client_hello", "--lua-desync=wssize:wsize=1:scale=6"
            }
        };
        var args = EngineService.BuildArguments(preset, null, bypassAll: false, disableQuic: true, forLaunch: false);
        int domIdx = args.IndexOf("--hostlist-domains=googlevideo.com");
        Assert.True(domIdx >= 0);
        int start = args.FindLastIndex(domIdx, a => a == "--new") + 1;
        int end = args.FindIndex(domIdx, a => a == "--new");
        var segment = args.GetRange(start, (end < 0 ? args.Count : end) - start);
        Assert.DoesNotContain(segment, a => a.StartsWith("--hostlist=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailFastSkippedTargetsAreMarkedNotTestedInsteadOfConfirmedFail()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(),
            async (host, ct) =>
            {
                if (host == "www.youtube.com") return false;
                await Task.Delay(500, ct);
                return true;
            },
            (_, _) => Task.FromResult(Flows()));

        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(),
            null,
            CancellationToken.None,
            targets: new[] { "www.youtube.com", "discord.com" });

        Assert.False(result.IsWork);
        Assert.NotNull(result.TargetOutcomes);
        Assert.Equal(ProbeTargetOutcome.ConfirmedFail, result.TargetOutcomes!["www.youtube.com"]);
        Assert.Equal(ProbeTargetOutcome.NotTested, result.TargetOutcomes!["discord.com"]);
    }

    [Fact]
    public async Task BaselineOff_DistinguishesNotNeeded_BypassNeeded_AndOffline()
    {
        using var notNeededService = new Canonical5ProbeService(
            new FakeRunner(),
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows(video: true, gateway: true)));
        var notNeeded = await notNeededService.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: true);
        Assert.Equal(BaselineCheckStatus.NotNeeded, notNeeded.Status);

        using var videoBlockedService = new Canonical5ProbeService(
            new FakeRunner(),
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows(video: false, gateway: true)));
        var bypassNeeded = await videoBlockedService.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: true);
        Assert.Equal(BaselineCheckStatus.BypassNeeded, bypassNeeded.Status);

        var offline = await notNeededService.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: false);
        Assert.Equal(BaselineCheckStatus.NetworkOffline, offline.Status);
    }

    [Theory]
    [InlineData("HTTP 000; ошибка DNS прокси (5)", ProbeTargetOutcome.DnsError)]
    [InlineData("HTTP 000; ошибка DNS (6)", ProbeTargetOutcome.DnsError)]
    [InlineData("HTTP 000; тайм-аут (28)", ProbeTargetOutcome.TransientTimeout)]
    [InlineData("HTTP 000; ошибка соединения/TLS (35)", ProbeTargetOutcome.TransportError)]
    public async Task BaselineOff_TransientTargetFailuresAreInconclusiveAndDoNotRequestScan(string detail, ProbeTargetOutcome expected)
    {
        int flowProbeCalls = 0;
        using var service = new Canonical5ProbeService(
            new FakeRunner(),
            (_, _) => Task.FromResult(new FlowEvidence(false, detail)),
            (_, _) =>
            {
                flowProbeCalls++;
                return Task.FromResult(Flows(video: false, gateway: false));
            },
            evidenceProbe: true);

        var result = await service.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: true);

        Assert.Equal(expected, Canonical5ProbeService.ClassifyFailureOutcome(detail, isNetworkOnline: true));
        Assert.Equal(BaselineCheckStatus.Inconclusive, result.Status);
        Assert.Equal(0, flowProbeCalls);
    }

    [Fact]
    public async Task BaselineOff_TransientApplicationFlowFailureIsInconclusive()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(),
            (_, _) => Task.FromResult(new FlowEvidence(true, "HTTP 200; ответ получен")),
            (_, _) => Task.FromResult(new ApplicationFlowResult(
                new FlowEvidence(false, "передача видео: тайм-аут"),
                new FlowEvidence(true, "Gateway Hello", 1))),
            evidenceProbe: true);

        var result = await service.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: true);

        Assert.Equal(BaselineCheckStatus.Inconclusive, result.Status);
    }

    [Fact]
    public async Task BaselineOff_ConfirmedHttpRejectionIsBypassNeeded()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(),
            (_, _) => Task.FromResult(new FlowEvidence(false, "HTTP 503; ответ получен (22)")),
            (_, _) => Task.FromResult(Flows(video: false, gateway: false)),
            evidenceProbe: true);

        var result = await service.MeasureBaselineOffAsync(AutoScope.Both, CancellationToken.None, null, networkAvailableOverride: true);

        Assert.Equal(BaselineCheckStatus.BypassNeeded, result.Status);
    }
    [Theory]
    [InlineData("HTTP 000; ошибка соединения/TLS (35)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (5)", ProbeTargetOutcome.DnsError)]
    [InlineData("HTTP 000; ошибка транспорта (6)", ProbeTargetOutcome.DnsError)]
    [InlineData("HTTP 000; ошибка транспорта (7)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (52)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (55)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (56)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (60)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка транспорта (92)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 503; ответ получен (22)", ProbeTargetOutcome.ConfirmedFail)]
    [InlineData("HTTP 503; ответ получен (0)", ProbeTargetOutcome.ConfirmedFail)]
    [InlineData("HTTP 000; ошибка TLS сертификата (60)", ProbeTargetOutcome.TransportError)]
    [InlineData("HTTP 000; ошибка DNS (6)", ProbeTargetOutcome.DnsError)]
    [InlineData("HTTP 000; тайм-аут (28)", ProbeTargetOutcome.TransientTimeout)]
    [InlineData("HTTP 503; ответ получен", ProbeTargetOutcome.ConfirmedFail)]
    public void FailureClassificationSeparatesTransportErrorsFromServiceRejections(string detail, ProbeTargetOutcome expected)
    {
        Assert.Equal(expected, Canonical5ProbeService.ClassifyFailureOutcome(detail, isNetworkOnline: true));
    }

    [Fact]
    public async Task TransportFailureCollectsOtherTargetsAndMarksCandidateInconclusive()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(),
            async (host, ct) =>
            {
                if (host == "www.youtube.com") return new FlowEvidence(false, "HTTP 000; ошибка транспорта (6)");
                await Task.Delay(20, ct);
                return new FlowEvidence(true, "HTTP 200; ответ получен");
            },
            (_, _) => Task.FromResult(Flows()), evidenceProbe: true);

        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None,
            targets: new[] { "www.youtube.com", "discord.com" });

        Assert.False(result.IsWork);
        Assert.True(result.IsInconclusive);
        Assert.Equal(ProbeTargetOutcome.DnsError, result.TargetOutcomes!["www.youtube.com"]);
        Assert.Equal(ProbeTargetOutcome.Pass, result.TargetOutcomes["discord.com"]);
    }

    [Fact]
    public async Task EvaluateCandidate_RecordsPerPhaseTimings()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(startupMs: 5),
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows()));

        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None);

        Assert.True(result.IsWork);
        Assert.NotNull(result.PhaseTimings);
        Assert.True(result.PhaseTimings!.StartupMs >= 0);
        Assert.True(result.PhaseTimings.Stage1Ms >= 0);
        Assert.True(result.PhaseTimings.FlowsMs >= 0);
        Assert.True(result.PhaseTimings.StopMs >= 0);
        Assert.True(result.PhaseTimings.TotalMs >= result.PhaseTimings.StartupMs);
    }

    [Fact]
    public async Task EvaluateCandidate_IncludesActualStopAndSettleTimeInWallClock()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(startupMs: 5, stopMs: 35),
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows()));

        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None);
        elapsed.Stop();

        var phases = Assert.IsType<ProbePhaseTimings>(result.PhaseTimings);
        Assert.True(phases.StopMs >= 225, $"Stop+settle was underreported: {phases.StopMs}ms");
        Assert.True(phases.TotalMs >= phases.StopMs + phases.StartupMs,
            $"Total {phases.TotalMs}ms excludes stop {phases.StopMs}ms + startup {phases.StartupMs}ms");
        Assert.InRange(phases.TotalMs, 0, elapsed.ElapsedMilliseconds);
    }

    [Fact]
    public async Task EvaluateCandidate_FailFastStillReportsActualCleanup()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(stopMs: 30),
            (_, _) => Task.FromResult(false),
            (_, _) => Task.FromResult(Flows()));

        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None,
            targets: new[] { "www.youtube.com" });

        Assert.False(result.IsWork);
        var phases = Assert.IsType<ProbePhaseTimings>(result.PhaseTimings);
        Assert.True(phases.StopMs >= 220, $"Fail-fast stop time was not recorded: {phases.StopMs}ms");
        Assert.True(phases.TotalMs >= phases.StopMs + phases.StartupMs);
    }

    [Fact]
    public async Task EvaluateCandidate_EngineNotReadyStillMeasuresCleanup()
    {
        using var service = new Canonical5ProbeService(
            new FakeRunner(ready: false, stopMs: 25),
            (_, _) => Task.FromResult(true),
            (_, _) => Task.FromResult(Flows()));

        var result = await service.EvaluateCandidateAsync(
            ReferenceStrategyCatalog.All[0].ToPreset(), null, CancellationToken.None);

        Assert.False(result.IsWork);
        Assert.True(result.CheckUnavailable);
        var phases = Assert.IsType<ProbePhaseTimings>(result.PhaseTimings);
        Assert.True(phases.StopMs >= 215, $"Engine-not-ready cleanup missing: {phases.StopMs}ms");
        Assert.True(phases.TotalMs >= phases.StopMs + phases.StartupMs);
    }

    private sealed class FakeRunner(bool ready = true, int startupMs = 0, int stopMs = 0) : IProbeEngineRunner
    {
        public bool IsAlive { get; private set; }
        public bool IsReady => IsAlive && ready;
        public List<string> Arguments { get; private set; } = new();
        public void Start(List<string> args) { Arguments = args; IsAlive = true; }
        public Task WaitReadyAsync(CancellationToken ct) => Task.Delay(startupMs, ct);
        public void Stop()
        {
            if (stopMs > 0) Thread.Sleep(stopMs);
            IsAlive = false;
        }
        public void Dispose() => Stop();
    }
}

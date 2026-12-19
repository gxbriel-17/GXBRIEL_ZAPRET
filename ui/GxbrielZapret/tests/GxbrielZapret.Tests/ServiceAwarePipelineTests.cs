using GxbrielZapret.Models;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class ServiceAwarePipelineTests
{
    private static ServiceCandidateAssessment Candidate(string id, DateTimeOffset now, params ServiceProbeEvidence[] evidence) =>
        new(id, evidence.GroupBy(x => x.Service).ToDictionary(x => x.Key, x => (IReadOnlyList<ServiceProbeEvidence>)x.ToArray()), now);

    private static ServiceProbeEvidence Sample(SelectedServices service, ServiceProbeStatus status,
        DateTimeOffset now, long? latency, double? loss = 0) =>
        new(service, ServiceProbeStage.Application, status, now, TimeSpan.FromMilliseconds(40), status.ToString(),
            LatencyMs: latency, P95Ms: latency, LossRate: loss);

    [Fact]
    public void FivePassingCandidatesAreRankedByP95RatherThanFirstPass()
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = Enumerable.Range(1, 5).Select(i => Candidate($"candidate-{i}", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, i == 4 ? 18 : 80 + i))).ToArray();

        var ranked = ServiceAwareCandidateRanker.Rank(candidates,
            [new(SelectedServices.YouTube, 1)], now, TimeSpan.FromMinutes(5));

        Assert.Equal("candidate-4", ranked[0].CandidateId);
        Assert.All(ranked, candidate => Assert.True(candidate.Eligible));
    }

    [Theory]
    [InlineData(ServiceProbeStatus.Inconclusive)]
    [InlineData(ServiceProbeStatus.NotMeasured)]
    [InlineData(ServiceProbeStatus.Failed)]
    public void UnprovenServicesAreIneligible(ServiceProbeStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        var candidate = Candidate("unknown", now,
            Sample(SelectedServices.PathOfExile2, status, now, null));

        var ranked = ServiceAwareCandidateRanker.Rank([candidate],
            [new(SelectedServices.PathOfExile2, 1)], now, TimeSpan.FromMinutes(5));

        Assert.False(ranked[0].Eligible);
        Assert.Null(ranked[0].Score);
    }

    [Fact]
    public void MissingOrStaleSelectedServiceEvidenceExcludesCandidate()
    {
        var now = DateTimeOffset.UtcNow;
        var stale = now - TimeSpan.FromMinutes(20);
        var candidate = Candidate("stale", now, Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, stale, 10));

        var ranked = ServiceAwareCandidateRanker.Rank([candidate],
            [new(SelectedServices.YouTube, 1), new(SelectedServices.Discord, 1)], now, TimeSpan.FromMinutes(5));

        Assert.False(ranked[0].Eligible);
        Assert.Equal(2, ranked[0].Exclusions.Count);
    }

    [Fact]
    public void MissingP95OrLossEvidenceCannotProduceAnObjectiveWinner()
    {
        var now = DateTimeOffset.UtcNow;
        var evidence = new ServiceProbeEvidence(SelectedServices.Discord, ServiceProbeStage.Gateway,
            ServiceProbeStatus.Passed, now, TimeSpan.FromMilliseconds(20), "Hello", LatencyMs: 20);
        var candidate = Candidate("single-sample", now, evidence);

        var ranked = ServiceAwareCandidateRanker.Rank([candidate],
            [new(SelectedServices.Discord, 1)], now, TimeSpan.FromMinutes(1));

        Assert.False(ranked[0].Eligible);
        Assert.Null(ranked[0].Score);
        Assert.Contains(ranked[0].Exclusions, item => item.Contains("metrics are incomplete", StringComparison.Ordinal));
    }

    [Fact]
    public void SelectedServiceSetIsPersistedAsAStableKey()
    {
        var now = DateTimeOffset.UtcNow;
        var services = new[] { SelectedServices.PathOfExile2, SelectedServices.YouTube };
        var evidence = services.ToDictionary(service => service,
            service => (IReadOnlyList<ServiceProbeEvidence>)[Sample(service, ServiceProbeStatus.NotMeasured, now, null)]);
        var assessment = new ServiceCandidateAssessment("candidate", evidence, now, "1,32");

        Assert.Equal("1,32", assessment.SelectionKey);
        Assert.False(assessment.MeetsSelectedServices(services));
    }

    [Fact]
    public async Task CandidateAssessmentCollectsThreeSamplesAndReportsLossAndP95()
    {
        var service = (SelectedServices)(1 << 6);
        int calls = 0;
        long[] latency = [25, 40, 120];
        var runner = new SelectedServiceProbeRunner(extensionProbe: (requested, _) =>
        {
            Assert.Equal(service, requested);
            long sample = latency[calls++];
            IReadOnlyList<ServiceProbeEvidence> result =
            [new(requested, ServiceProbeStage.Application, ServiceProbeStatus.Passed,
                DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(sample), "sample", LatencyMs: sample)];
            return Task.FromResult(result);
        });

        var assessment = await runner.AssessCandidateAsync("candidate", [service], CancellationToken.None);
        var measured = Assert.Single(assessment.Services[service]);

        Assert.Equal(3, calls);
        Assert.Equal(3, measured.Attempts);
        Assert.Equal(40, measured.LatencyMs);
        Assert.Equal(120, measured.P95Ms);
        Assert.Equal(0, measured.LossRate);
        Assert.True(assessment.MeetsSelectedServices([service]));
    }

    [Fact]
    public async Task TelegramProxyStateDoesNotPretendCandidateChatMediaOrRecoveryPassed()
    {
        using var telegram = new GxbrielZapret.Services.Telegram.TelegramProxyService();
        var runner = new SelectedServiceProbeRunner(telegram);

        var assessment = await runner.AssessCandidateAsync("candidate", [SelectedServices.Telegram], CancellationToken.None);

        Assert.Equal(ServiceProbeStatus.NotMeasured,
            assessment.Services[SelectedServices.Telegram].Single(x => x.Stage == ServiceProbeStage.Chat).Status);
        Assert.Equal(ServiceProbeStatus.NotMeasured,
            assessment.Services[SelectedServices.Telegram].Single(x => x.Stage == ServiceProbeStage.Media).Status);
        Assert.False(assessment.MeetsSelectedServices([SelectedServices.Telegram]));
    }

    [Fact]
    public void RankerPreservesCurrentCandidateOnTieOrWithinHysteresis()
    {
        var now = DateTimeOffset.UtcNow;
        var current = Candidate("current-strategy", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, 100));
        var challenger = Candidate("challenger-strategy", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, 98));

        var ranked = ServiceAwareCandidateRanker.Rank(
            [challenger, current],
            [new(SelectedServices.YouTube, 1)],
            now,
            TimeSpan.FromMinutes(5),
            currentCandidateId: "current-strategy",
            hysteresisRatio: 0.05);

        Assert.Equal("current-strategy", ranked[0].CandidateId);
    }

    [Fact]
    public void RankerRespectsUserServicePrioritiesOnTradeoff()
    {
        var now = DateTimeOffset.UtcNow;
        var fastYoutube = Candidate("fast-youtube", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, 20),
            Sample(SelectedServices.Discord, ServiceProbeStatus.Passed, now, 180));
        var fastDiscord = Candidate("fast-discord", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, 180),
            Sample(SelectedServices.Discord, ServiceProbeStatus.Passed, now, 20));

        var youtubeFirst = ServiceAwareCandidateRanker.Rank(
            [fastYoutube, fastDiscord],
            [new(SelectedServices.YouTube, 100), new(SelectedServices.Discord, 10)],
            now, TimeSpan.FromMinutes(5));
        var discordFirst = ServiceAwareCandidateRanker.Rank(
            [fastYoutube, fastDiscord],
            [new(SelectedServices.YouTube, 10), new(SelectedServices.Discord, 100)],
            now, TimeSpan.FromMinutes(5));

        Assert.Equal("fast-youtube", youtubeFirst[0].CandidateId);
        Assert.Equal("fast-discord", discordFirst[0].CandidateId);
    }

    [Fact]
    public void YouTubeHtmlWithoutVideoAndDiscordSummaryReportHonestLimitations()
    {
        Assert.Null(GxbrielZapret.Services.Network.ApplicationFlowProbe.FindDirectVideoUrl("<html><body>ok</body></html>"));
        var result = new GxbrielZapret.Services.Network.ApplicationFlowResult(
            new GxbrielZapret.Services.Network.FlowEvidence(null, "YouTube не предоставил пригодный поток"),
            new GxbrielZapret.Services.Network.FlowEvidence(true, "Gateway OK"));

        Assert.False(result.Passes(AutoScope.Both));
        Assert.False(result.HasFailure(AutoScope.Both));
        Assert.Contains("Voice: NOT_TESTED", result.Summary);
    }
    [Fact]
    public void FiveWorkCandidatesPreferLowerMeasuredJitter()
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = Enumerable.Range(1, 5).Select(i => Candidate($"work-{i}", now,
            Sample(SelectedServices.YouTube, ServiceProbeStatus.Passed, now, 50) with
            { JitterMs = i == 4 ? 1 : 30 })).ToArray();
        var ranked = ServiceAwareCandidateRanker.Rank(candidates,
            [new(SelectedServices.YouTube, 1)], now, TimeSpan.FromMinutes(1));
        Assert.Equal("work-4", ranked[0].CandidateId);
    }
    [Fact]
    public void FlowJitterUsesChronologicalSamplesAndRequiresCompleteEvidence()
    {
        Assert.Equal(90, SelectedServiceProbeRunner.FlowJitter([10, 100, 10, 100]));
        Assert.Null(SelectedServiceProbeRunner.FlowJitter([10, null, 100]));
    }
}

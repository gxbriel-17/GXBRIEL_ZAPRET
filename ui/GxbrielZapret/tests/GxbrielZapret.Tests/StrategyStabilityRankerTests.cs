using GxbrielZapret.Models;
using GxbrielZapret.Services.Strategies;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class StrategyStabilityRankerTests
{
    [Fact]
    public void SelectWinner_PrefersReliableThreeOfThreeOverFastOneOfThree()
    {
        var fastFlaky = new StrategyStabilitySample("fast-flaky", 1, 3, 5, 5, 95.0, 50);
        var reliable = new StrategyStabilitySample("reliable", 3, 3, 5, 5, 45.0, 300);

        var winner = StrategyStabilityRanker.SelectWinner(new[] { fastFlaky, reliable });
        Assert.NotNull(winner);
        Assert.Equal("reliable", winner.Fingerprint);
        Assert.True(winner.IsFullyReliableWork);
        Assert.False(fastFlaky.IsFullyReliableWork);
    }

    [Fact]
    public void SelectWinner_UsesThroughputAndValidLatencyWhenStabilityTies()
    {
        var slow = new StrategyStabilitySample("slow", 3, 3, 5, 5, 20.0, 120);
        var fast = new StrategyStabilitySample("fast", 3, 3, 5, 5, 80.0, 90);
        var invalidRtt = new StrategyStabilitySample("invalid-rtt", 3, 3, 5, 5, 80.0, 0);

        var winner = StrategyStabilityRanker.SelectWinner(new[] { slow, invalidRtt, fast });
        Assert.NotNull(winner);
        Assert.Equal("fast", winner.Fingerprint);
    }

    [Fact]
    public void SelectBestWorkPreset_PrefersReliableRepeatOverFasterTransientPreset()
    {
        var targets = Canonical5ProbeService.CanonicalTargets;
        var probes = targets.ToDictionary(t => t, _ => true, StringComparer.OrdinalIgnoreCase);

        var fastFlaky = new Preset
        {
            Name = "FastFlaky",
            ReferenceId = "GX-B01",
            Status = "WORK",
            PassCount = 5,
            TotalCount = 5,
            ProbeResults = new Dictionary<string, bool>(probes, StringComparer.OrdinalIgnoreCase),
            LatencyMs = 50,
            VerifiedVideoMbps = 95.0,
            SuccessfulRepeats = 1,
            RepeatCount = 3
        };

        var reliable = new Preset
        {
            Name = "Reliable",
            ReferenceId = "GX-B02",
            Status = "WORK",
            PassCount = 5,
            TotalCount = 5,
            ProbeResults = new Dictionary<string, bool>(probes, StringComparer.OrdinalIgnoreCase),
            LatencyMs = 300,
            VerifiedVideoMbps = 45.0,
            SuccessfulRepeats = 3,
            RepeatCount = 3
        };

        var winner = MainViewModel.SelectBestWorkPreset(new[] { fastFlaky, reliable }, targets, AutoScope.Both);
        Assert.NotNull(winner);
        Assert.Equal("Reliable", winner.Name);
    }
}

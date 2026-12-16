using GxbrielZapret.Models;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public class WorkRankingLatencyTests
{
    [Fact]
    public void FastPickFinalistLimitCoversEntireReferenceCatalog()
    {
        Assert.Equal(FinalistStabilityService.FastPickMaxFinalists, ReferenceStrategyCatalog.All.Count);
    }

    [Fact]
    public void EqualStability_PrefersLowerLatencyOverVideoThroughput()
    {
        var fast = new Preset { Name = "fast", LatencyMs = 30, VerifiedVideoMbps = 20, SuccessfulRepeats = 2, RepeatCount = 2 };
        var video = new Preset { Name = "video", LatencyMs = 90, VerifiedVideoMbps = 100, SuccessfulRepeats = 2, RepeatCount = 2 };
        var ranked = FinalistStabilityService.RankWorkPresets(
            new[] { video, fast }, AutoScope.Both, new Dictionary<string, int>());
        Assert.Same(fast, ranked[0]);
    }

    [Fact]
    public void HigherStability_WinsBeforeLowerLatency()
    {
        var stable = new Preset { Name = "stable", LatencyMs = 90, SuccessfulRepeats = 3, RepeatCount = 3 };
        var unstable = new Preset { Name = "unstable", LatencyMs = 10, SuccessfulRepeats = 2, RepeatCount = 3 };
        var ranked = FinalistStabilityService.RankWorkPresets(
            new[] { unstable, stable }, AutoScope.Both, new Dictionary<string, int>());
        Assert.Same(stable, ranked[0]);
    }

    [Fact]
    public void MissingLatency_DoesNotBeatMeasuredLatency()
    {
        var unknown = new Preset { Name = "unknown", LatencyMs = 0, SuccessfulRepeats = 2, RepeatCount = 2 };
        var measured = new Preset { Name = "measured", LatencyMs = 80, SuccessfulRepeats = 2, RepeatCount = 2 };
        var ranked = FinalistStabilityService.RankWorkPresets(
            new[] { unknown, measured }, AutoScope.Both, new Dictionary<string, int>());
        Assert.Same(measured, ranked[0]);
    }
}

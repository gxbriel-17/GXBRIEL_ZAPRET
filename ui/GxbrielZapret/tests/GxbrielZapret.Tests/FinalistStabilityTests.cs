using System.IO;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class FinalistStabilityTests
{
    [Fact]
    public void Reliability_3Of3With300ms_Beats_1Of3With50ms()
    {
        var flakyFast = new Preset
        {
            Name = "FlakyFast",
            ReferenceId = "GX-B01",
            Status = "WORK",
            PassCount = 5,
            TotalCount = 5,
            ProbeResults = AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true),
            LatencyMs = 50,
            VerifiedVideoMbps = 25,
            MedianVideoMbps = 25,
            SuccessfulRepeats = 1,
            RepeatCount = 3
        };

        var stableSlow = new Preset
        {
            Name = "StableSlow",
            ReferenceId = "GX-B02",
            Status = "WORK",
            PassCount = 5,
            TotalCount = 5,
            ProbeResults = AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true),
            LatencyMs = 300,
            VerifiedVideoMbps = 12,
            MedianVideoMbps = 12,
            SuccessfulRepeats = 3,
            RepeatCount = 3
        };

        var refOrder = new Dictionary<string, int> { ["GX-B01"] = 0, ["GX-B02"] = 1 };
        var ranked = FinalistStabilityService.RankWorkPresets(
            new[] { flakyFast, stableSlow }, AutoScope.Both, refOrder);

        Assert.Equal("StableSlow", ranked[0].Name);
    }

    [Fact]
    public void Stability_TwoFullWorkCandidates_CompareReliabilityThenMedianSpeed()
    {
        var slower = new Preset
        {
            Name = "Stable8Mbps",
            ReferenceId = "GX-B01",
            Status = "WORK",
            SuccessfulRepeats = 2,
            RepeatCount = 2,
            MedianVideoMbps = 8,
            LatencyMs = 40
        };
        var faster = new Preset
        {
            Name = "Stable22Mbps",
            ReferenceId = "GX-B02",
            Status = "WORK",
            SuccessfulRepeats = 2,
            RepeatCount = 2,
            MedianVideoMbps = 22,
            LatencyMs = 150
        };

        var refOrder = new Dictionary<string, int> { ["GX-B01"] = 0, ["GX-B02"] = 1 };
        var ranked = FinalistStabilityService.RankWorkPresets(
            new[] { slower, faster }, AutoScope.Both, refOrder);

        Assert.Equal("Stable22Mbps", ranked[0].Name);
    }

    [Fact]
    public void Finalist1Of2_HardFail_IsDowngraded_AndPreservesHistory()
    {
        var verdict = FinalistStabilityService.EvaluateFinalistStability(new[]
        {
            new FinalistAttemptSample(Passed: true, IsInconclusive: false, LatencyMs: 120, VideoMbps: 18, DurationMs: 2500),
            new FinalistAttemptSample(Passed: false, IsInconclusive: false, LatencyMs: 40, VideoMbps: null, DurationMs: 1800)
        });

        Assert.False(verdict.KeepWork);
        Assert.Equal("BROKEN", verdict.Status);
        Assert.Equal("unstable_finalist_1_of_2", verdict.Reason);
        Assert.Equal(1, verdict.SuccessfulRepeats);
        Assert.Equal(2, verdict.RepeatCount);
    }

    [Fact]
    public void Finalist1Of2Inconclusive_UsesTiebreaker3_AndResolves()
    {
        var verdict = FinalistStabilityService.EvaluateFinalistStability(new[]
        {
            new FinalistAttemptSample(Passed: true, IsInconclusive: false, LatencyMs: 120, VideoMbps: 14, DurationMs: 2400),
            new FinalistAttemptSample(Passed: false, IsInconclusive: true, LatencyMs: 0, VideoMbps: null, DurationMs: 5000),
            new FinalistAttemptSample(Passed: true, IsInconclusive: false, LatencyMs: 140, VideoMbps: 16, DurationMs: 2600)
        });

        Assert.True(verdict.KeepWork);
        Assert.Equal("WORK", verdict.Status);
        Assert.Equal("verified_stable_2_of_3", verdict.Reason);
        Assert.Equal(2, verdict.SuccessfulRepeats);
        Assert.Equal(3, verdict.RepeatCount);
        Assert.Equal(130, verdict.MedianLatencyMs);
        Assert.Equal(15, verdict.MedianVideoMbps);
    }

    [Fact]
    public void SingleInconclusiveCheck_DoesNotStripStableWinner()
    {
        string root = Path.Combine(Path.GetTempPath(), "gx-finalist-" + Guid.NewGuid().ToString("N"));
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", root);
            var service = new PresetService();
            service.LoadForNetwork("stable-net");
            var preset = service.ReferencePresets[0];
            var probes = AutoScope.Both.GoalHosts().ToDictionary(h => h, _ => true);

            service.UpdateStrategyProbeState(
                preset, "WORK", "verified_Discord + YouTube_9_of_9_stable_2_of_2", probes, probes.Count, probes.Count,
                140, "stable-net", FullScanServiceVerificationTests.Flows(), successfulRepeats: 2, repeatCount: 2, medianVideoMbps: 15);

            // Simulate a later single inconclusive probe attempt without wiping verified winner
            service.UpdateStrategyProbeState(
                preset, "INCONCLUSIVE", "transient_timeout", probes, probes.Count - 1, probes.Count,
                0, "stable-net", null);

            Assert.True(preset.IsWork);
            Assert.Equal(2, preset.SuccessfulRepeats);
            Assert.Equal(3, preset.RepeatCount);

            var reloaded = new PresetService();
            reloaded.LoadForNetwork("stable-net");
            var stored = reloaded.ReferencePresets[0];
            Assert.True(stored.IsWork);
            Assert.Equal(2, stored.SuccessfulRepeats);
            Assert.Equal(3, stored.RepeatCount);
            Assert.Equal(15, stored.MedianVideoMbps);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}

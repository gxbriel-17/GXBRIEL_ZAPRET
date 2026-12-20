using GxbrielZapret.Models;
using GxbrielZapret.Services.Strategies;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public class ComparisonTests
{
    [Fact]
    public void MissingEvidenceDoesNotBecomeZeroLatencyOrSuccess()
    {
        var row = Assert.Single(ComparisonRow.From(new AutoScore("legacy", 1, 0, 1)));
        Assert.Null(row.P95Ms);
        Assert.Null(row.FailedStages);
        Assert.Null(row.DurationMs);
    }

    [Fact]
    public void ComparisonPreservesServiceStageAndMissingMeasurements()
    {
        var evidence = new ServiceProbeEvidence(SelectedServices.YouTube, ServiceProbeStage.Media,
            ServiceProbeStatus.NotMeasured, DateTimeOffset.UtcNow, TimeSpan.Zero, "No video sample");
        var assessment = new ServiceCandidateAssessment("candidate",
            new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>
            { [SelectedServices.YouTube] = new[] { evidence } }, DateTimeOffset.UtcNow);
        var row = Assert.Single(ComparisonRow.From(new AutoScore("candidate", 0, 0, 1, Assessment: assessment)));
        Assert.Equal("YouTube", row.Service);
        Assert.Equal("Media", row.Stage);
        Assert.Null(row.P95Ms);
        Assert.Null(row.FailedStages);
        Assert.Null(row.DurationMs);
        Assert.Equal(evidence.StartedAt, row.CheckedAt);
        Assert.Equal("Не проверено", row.StatusText);
    }
}

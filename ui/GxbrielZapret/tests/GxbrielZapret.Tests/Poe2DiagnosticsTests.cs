using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class Poe2DiagnosticsTests
{
    [Theory]
    [InlineData("PathOfExileSteam.exe")]
    [InlineData("PathOfExile_x64")]
    public void RecognizesPoe2Processes(string name) => Assert.True(Poe2DiagnosticsService.IsPoe2ProcessName(name));

    [Fact]
    public void RejectsUnrelatedProcesses() => Assert.False(Poe2DiagnosticsService.IsPoe2ProcessName("PathOfExile2.exe"));

    [Fact]
    public void SummaryReportsMissingGame()
    {
        var text = Poe2DiagnosticsService.BuildSummary(false, 0, null, []);
        Assert.Contains("не запущен", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckUsesActualObservedEndpointAndCalculatesLoss()
    {
        var service = new Poe2DiagnosticsService(
            () => [new Poe2TcpConnection("system-tcp-table", "203.0.113.10", 6112, System.Net.NetworkInformation.TcpState.Established)],
            (_, _) => Task.FromResult((true, 42L)));
        var report = await service.CheckAsync(3);
        Assert.Equal(["203.0.113.10"], report.InstanceAddresses);
        Assert.Equal(3, report.Received);
        Assert.Equal(0, report.Lost);
        Assert.Equal(42, report.AverageLatencyMs);
    }
}

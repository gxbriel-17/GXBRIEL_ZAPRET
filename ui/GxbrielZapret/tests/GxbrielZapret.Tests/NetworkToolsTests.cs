using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class NetworkToolsTests
{
    [Theory]
    [InlineData(NetworkToolStatus.NotChecked, "Не проверено")]
    [InlineData(NetworkToolStatus.Working, "Работает")]
    [InlineData(NetworkToolStatus.Error, "Ошибка")]
    [InlineData(NetworkToolStatus.InsufficientData, "Недостаточно данных")]
    public void ToDisplayText_MapsAllStatuses(NetworkToolStatus status, string expected)
    {
        Assert.Equal(expected, NetworkToolStatusMapper.ToDisplayText(status));
    }

    [Fact]
    public void FromProbeResult_DistinguishesInsufficientDataAndError()
    {
        Assert.Equal(NetworkToolStatus.NotChecked, NetworkToolStatusMapper.FromProbeResult(0, 0, false));
        Assert.Equal(NetworkToolStatus.InsufficientData, NetworkToolStatusMapper.FromProbeResult(1, 1, false));
        Assert.Equal(NetworkToolStatus.Error, NetworkToolStatusMapper.FromProbeResult(3, 0, true));
        Assert.Equal(NetworkToolStatus.Working, NetworkToolStatusMapper.FromProbeResult(3, 3, false));
    }

    [Fact]
    public void SanitizeReportText_RedactsUserProfilePath()
    {
        string userDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(userDir))
            return;

        string input = $"Log path: {userDir}\\AppData\\Local\\GXBRIEL_ZAPRET\\log.txt";
        string output = NetworkToolStatusMapper.SanitizeReportText(input);
        Assert.DoesNotContain(userDir, output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", output);
    }

    [Fact]
    public void ParseDohJsonAddresses_ExtractsTypeARecords()
    {
        const string json = """
        {
          "Status": 0,
          "Answer": [
            { "name": "example.com.", "type": 5, "data": "alias.example.com." },
            { "name": "example.com.", "type": 1, "data": "134.168.255.8" }
          ]
        }
        """;

        var ips = NetworkToolsDiagnosticsService.ParseDohJsonAddresses(json);
        Assert.Single(ips);
        Assert.Equal("134.168.255.8", ips[0]);
    }

    [Fact]
    public void FormatDnsBenchmarkReport_FormatsSuccessAndError()
    {
        var results = new[]
        {
            new DnsProbeResult("Системный DNS", "sto.login.pathofexile2.com", 12, true, ["157.173.27.128"]),
            new DnsProbeResult("DoH Cloudflare (1.1.1.1)", "sto.login.pathofexile2.com", 45, false, [], "Timeout")
        };

        string report = NetworkToolsDiagnosticsService.FormatDnsBenchmarkReport(results);
        Assert.Contains("Системный DNS: 12 мс", report);
        Assert.Contains("157.173.27.128", report);
        Assert.Contains("ОШИБКА (45 мс) — Timeout", report);
    }
}

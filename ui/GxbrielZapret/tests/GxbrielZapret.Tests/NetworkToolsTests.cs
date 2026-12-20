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
}

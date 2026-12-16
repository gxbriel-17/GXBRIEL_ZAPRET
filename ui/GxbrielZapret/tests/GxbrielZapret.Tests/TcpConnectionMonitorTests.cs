using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public class TcpConnectionMonitorTests
{
    [Theory]
    [InlineData(0x0000u, 0)]
    [InlineData(0xE017u, 6112)]
    [InlineData(0xBB01u, 443)]
    public void DecodesNetworkOrderPort(uint value, int expected) =>
        Assert.Equal(expected, TcpConnectionMonitor.DecodePort(value));
}

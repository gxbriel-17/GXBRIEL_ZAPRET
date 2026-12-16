using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public class PoeInstanceEndpointTests
{
    [Theory]
    [InlineData("2026 [INFO Client] Connecting to instance server at 192.0.2.1:6112", "192.0.2.1:6112")]
    [InlineData("Connecting to instance server at [2001:db8::1]:1234", "[2001:db8::1]:1234")]
    public void ParsesEndpoint(string line, string expected) =>
        Assert.Equal(expected, PoeInstanceEndpoint.Parse(line)?.ToString());

    [Theory]
    [InlineData("Connecting to instance server at 192.0.2.1:99999")]
    [InlineData("Connecting to instance server at invalid:123")]
    [InlineData("unrelated 192.0.2.1:6112")]
    public void RejectsInvalidInput(string line) => Assert.Null(PoeInstanceEndpoint.Parse(line));
}

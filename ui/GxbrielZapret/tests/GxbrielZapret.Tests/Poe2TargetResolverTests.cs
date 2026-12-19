using System.Net;
using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public class Poe2TargetResolverTests
{
    [Fact]
    public void PrefersAnObservedConnectionMatchingTheLog()
    {
        var first = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 6112);
        var last = new IPEndPoint(IPAddress.Parse("192.0.2.2"), 6112);
        var result = Poe2TargetResolver.Select([first, last], [first], "login");
        Assert.Equal("192.0.2.1", result.Host);
        Assert.True(result.IsInstance);
        Assert.Contains("TCP", result.Source);
    }

    [Fact]
    public void FallbackIsClearlyIdentifiedAsLogin()
    {
        var result = Poe2TargetResolver.Select([], [], "login");
        Assert.False(result.IsInstance);
        Assert.Equal(Poe2DiagnosticsService.AuthPort, result.Port);
    }
}

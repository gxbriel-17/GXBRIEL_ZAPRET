using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityAutoProxyResolverTests
{
    private static LocalProxyCandidate Candidate(string name, string url) => new(name, url);

    [Fact]
    public void ExplicitProxyHasPriorityOverEnvironmentWindowsAndLocal()
    {
        var picked = AntigravityAutoProxyResolver.Pick(
            "http://127.0.0.1:7000",
            "socks5://127.0.0.1:8001",
            "http://127.0.0.1:9000",
            [Candidate("Xray", "http://127.0.0.1:8000")]);
        Assert.Equal("http://127.0.0.1:7000/", picked.ProxyUrl);
        Assert.Equal("Настроенный прокси GX", picked.Source);
    }

    [Fact]
    public void EnvironmentProxyWinsOverSystemAndLocal()
    {
        var picked = AntigravityAutoProxyResolver.Pick(
            null, "socks5://127.0.0.1:10808", "http://127.0.0.1:7890",
            [Candidate("Xray", "http://127.0.0.1:8000")]);
        Assert.Equal("socks5://127.0.0.1:10808/", picked.ProxyUrl);
        Assert.Equal("Прокси окружения пользователя", picked.Source);
    }

    [Fact]
    public void AutoPrefersVerifiedAgyUnlockPortEvenIfSecondInList()
    {
        var picked = AntigravityAutoProxyResolver.Pick(
            null, null, null,
            [
                Candidate("Clash", "http://127.0.0.1:7890"),
                Candidate("Agy Unlock / Xray mixed", "http://127.0.0.1:8000")
            ]);
        Assert.Equal("http://127.0.0.1:8000", picked.ProxyUrl);
        Assert.Contains("Agy Unlock", picked.Source);
    }

    [Fact]
    public void InactiveOrUnrecognizedProxyCannotBeMistakenForAValidRoute()
    {
        var empty = AntigravityAutoProxyResolver.Pick(null, null, null, []);
        Assert.False(empty.HasProxy);
        Assert.Null(empty.ProxyUrl);

        var invalid = AntigravityAutoProxyResolver.Pick("not-a-url", "http://host:0", null, []);
        Assert.False(invalid.HasProxy);
    }

    [Theory]
    [InlineData("127.0.0.1:8000", "http://127.0.0.1:8000/")]
    [InlineData("http=127.0.0.1:8888;https=127.0.0.1:8443", "http://127.0.0.1:8443/")]
    [InlineData("socks=127.0.0.1:1080", "socks5://127.0.0.1:1080/")]
    [InlineData("http=127.0.0.1:7890", "http://127.0.0.1:7890/")]
    public void ParsesWindowsStaticProxyFormatsWithoutMutatingRegistry(string input, string expected)
    {
        Assert.Equal(expected, AntigravityAutoProxyResolver.ParseWindowsServer(input));
    }

    [Fact]
    public void MalformedProxyFailsClosed()
    {
        Assert.Null(AntigravityAutoProxyResolver.ParseWindowsServer("https=not a url"));
        Assert.Null(AntigravityAutoProxyResolver.ParseWindowsServer("socks=127.0.0.1:0"));
        Assert.Null(AntigravityAutoProxyResolver.ParseWindowsServer(""));
    }

    [Fact]
    public void ProxyCredentialsAreNotIncludedInUserVisibleOrigin()
    {
        var selected = AntigravityAutoProxyResolver.Pick(
            "http://alice:supersecret@127.0.0.1:8080", null, null, []);
        Assert.True(selected.HasProxy);
        Assert.DoesNotContain("alice", selected.Source);
        Assert.DoesNotContain("supersecret", selected.Source);
        Assert.Contains("supersecret", selected.ProxyUrl);
    }
}

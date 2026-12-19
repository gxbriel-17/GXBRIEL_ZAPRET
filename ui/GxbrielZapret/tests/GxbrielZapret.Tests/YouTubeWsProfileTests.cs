using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class YouTubeWsProfileTests
{
    [Fact]
    public void DisabledMode_ProducesNoFilterArgs()
    {
        var args = YouTubeWsProfileService.BuildIsolatedFilterArgs(YouTubeWsMode.Disabled);
        Assert.Empty(args);
    }

    [Theory]
    [InlineData("ws-fake", YouTubeWsMode.WsFake, "fake:blob=tls_google")]
    [InlineData("ws-disorder", YouTubeWsMode.WsDisorder, "multidisorder:pos=1,midsld-1")]
    [InlineData("ws-disorder2", YouTubeWsMode.WsDisorder2, "multidisorder:pos=1,sld+2,midsld+2,endhost-3")]
    public void ActiveModes_GenerateIsolatedGooglevideoProfile(string modeName, YouTubeWsMode expectedMode, string expectedDesync)
    {
        var parsed = YouTubeWsProfileService.ParseMode(modeName);
        Assert.Equal(expectedMode, parsed);
        Assert.Equal(modeName, YouTubeWsProfileService.ToModeString(parsed));

        var args = YouTubeWsProfileService.BuildIsolatedFilterArgs(parsed);
        Assert.Contains("--hostlist-domains=googlevideo.com", args);
        Assert.Contains("--hostlist-exclude-domains=redirector.googlevideo.com", args);
        Assert.Contains(args, a => a.Contains(expectedDesync, StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("discord", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(args, a => a.Contains("pathofexile", StringComparison.OrdinalIgnoreCase));
    }
}

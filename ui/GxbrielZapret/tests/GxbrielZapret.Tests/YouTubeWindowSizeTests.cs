using GxbrielZapret.Services.Engine;
using Xunit;

namespace GxbrielZapret.Tests;

public class YouTubeWindowSizeTests
{
    [Fact]
    public void OverrideTouchesOnlyExplicitYouTubeTlsBlocks()
    {
        string[] args = ["--filter-tcp=443", "--filter-l7=tls", "{HOSTLIST:discord}", "--new",
            "--filter-tcp=443", "--filter-l7=tls", "{HOSTLIST:youtube}", "--lua-desync=multisplit:pos=2",
            "--new", "--filter-udp=443", "{HOSTLIST:youtube}"];
        var enabled = YouTubeWindowSize.Apply(args, true);
        Assert.Equal(1, enabled.Count(a => a.StartsWith("--lua-desync=wssize")));
        Assert.Equal(args, YouTubeWindowSize.Apply(enabled, false));
        Assert.Equal(args, YouTubeWindowSize.Apply(args, null));
    }
}

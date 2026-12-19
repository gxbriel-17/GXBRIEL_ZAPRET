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
    [InlineData("ws-fake", YouTubeWsMode.WsFake, "fake:blob=gx_yt_zero")]
    [InlineData("ws-disorder", YouTubeWsMode.WsDisorder, "multidisorder:pos=1,midsld-1")]
    [InlineData("ws-disorder2", YouTubeWsMode.WsDisorder2, "multidisorder:pos=1,sld+2,midsld+2,endhost-3")]
    public void ActiveModes_GenerateIsolatedGooglevideoProfile(string modeName, YouTubeWsMode expectedMode, string expectedDesync)
    {
        var parsed = YouTubeWsProfileService.ParseMode(modeName);
        Assert.Equal(expectedMode, parsed);
        Assert.Equal(modeName, YouTubeWsProfileService.ToModeString(parsed));

        var args = YouTubeWsProfileService.BuildIsolatedFilterArgs(parsed);
        Assert.Contains("--hostlist-domains=googlevideo.com", args);
        Assert.Contains(args, a => a.Contains(expectedDesync, StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("discord", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(args, a => a.Contains("pathofexile", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public void Apply_ChangesOnlyExplicitYoutubeTlsBlock()
    {
        string[] original =
        [
            "--filter-tcp=443", "--filter-l7=tls", "{HOSTLIST:discord}", "--lua-desync=multisplit",
            "--new", "--filter-tcp=443-65535", "--filter-l7=tls", "{HOSTLIST:youtube}", "--lua-desync=multisplit",
            "--new", "--filter-udp=443", "{HOSTLIST:youtube}"
        ];
        Assert.Same(original, YouTubeWsProfileService.Apply(original, YouTubeWsMode.Disabled));
        var effective = YouTubeWsProfileService.Apply(original, YouTubeWsMode.WsFake).ToArray();
        Assert.Equal(original.Take(5), effective.Take(5));
        Assert.Contains("--hostlist-domains=googlevideo.com", effective);
        Assert.Contains("--lua-desync=fake:blob=gx_yt_zero:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5", effective);
        Assert.Contains("--lua-desync=multidisorder:pos=1,midsld:ip_id=zero", effective);
        Assert.Equal(original.TakeLast(3), effective.TakeLast(3));
    }

    [Fact]
    public void Apply_DoesNotAddRulesForOtherServices()
    {
        string[] original = ["--filter-tcp=443", "--filter-l7=tls", "{HOSTLIST:discord}", "--lua-desync=multisplit"];
        Assert.Equal(original, YouTubeWsProfileService.Apply(original, YouTubeWsMode.WsDisorder));
    }

    [Fact]
    public void ProbeAndProductionUseSameModeInVerificationKey()
    {
        var options = new ProbeLaunchOptions(YouTubeWsActionMode: YouTubeWsMode.WsDisorder);
        Assert.NotEqual(new ProbeLaunchOptions().VerificationKey(false, false), options.VerificationKey(false, false));
    }

    [Theory]
    [InlineData("function fake(ctx, desync)", "fake", true)]
    [InlineData("-- function fake(ctx, desync)", "fake", false)]
    [InlineData("function multidisorder(ctx, desync)", "fake", false)]
    public void LuaFunctionDetectionRequiresADeclaration(string lua, string name, bool expected)
    {
        Assert.Equal(expected, YouTubeWsProfileService.HasFunction(lua, name));
    }

    [Fact]
    public void ProbeAndProductionBuildIdenticalArguments()
    {
        var preset = new GxbrielZapret.Models.Preset
        {
            Args = new() { "--filter-tcp=443", "--filter-l7=tls", "{HOSTLIST:youtube}", "--lua-desync=multisplit" }
        };
        var options = new ProbeLaunchOptions(YouTubeWsActionMode: YouTubeWsMode.WsFake);
        var probe = options.BuildArguments(preset, false, false);
        var production = GxbrielZapret.Services.Engine.EngineService.BuildArguments(preset, null,
            forLaunch: true, youTubeWsActionMode: YouTubeWsMode.WsFake);
        Assert.Equal(production, probe);
        Assert.Contains("--blob=gx_yt_zero:0x00000000", probe);
        Assert.Contains("--hostlist-domains=googlevideo.com", probe);
    }

}

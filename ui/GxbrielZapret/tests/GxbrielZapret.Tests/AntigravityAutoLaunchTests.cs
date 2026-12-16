using System.IO;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityAutoLaunchTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gx-agsafe-launch-" + Guid.NewGuid().ToString("N"));

    private string Executable()
    {
        Directory.CreateDirectory(_directory);
        string exe = Path.Combine(_directory, "Antigravity.exe");
        File.WriteAllBytes(exe, "fixture"u8.ToArray());
        return exe;
    }

    [Fact]
    public void ExplicitProxyIsPassedOnlyToTheChildInBothEnvironmentCases()
    {
        var info = AntigravityLauncher.BuildStartInfo(
            Executable(), directConnection: false, customProxy: "http://127.0.0.1:8000");
        foreach (string key in new[] { "AG_LS_PROXY", "HTTP_PROXY", "http_proxy",
                                         "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy" })
            Assert.Equal("http://127.0.0.1:8000", info.Environment[key]);
        Assert.Equal("localhost,127.0.0.1,::1", info.Environment["NO_PROXY"]);
        Assert.Equal("localhost,127.0.0.1,::1", info.Environment["no_proxy"]);
    }

    [Fact]
    public void DirectModeDoesNotInheritProxyVariablesFromParent()
    {
        var info = AntigravityLauncher.BuildStartInfo(Executable(), directConnection: true,
            customProxy: "http://127.0.0.1:8000");
        foreach (string key in new[] { "AG_LS_PROXY", "HTTP_PROXY", "http_proxy",
                                         "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy" })
            Assert.False(info.Environment.ContainsKey(key), key);
    }

    [Fact]
    public void SelectiveHttpsDoesNotAccidentallyProxyHttpTraffic()
    {
        var info = AntigravityLauncher.BuildStartInfo(Executable(), directConnection: false,
            customProxy: "http://127.0.0.1:8000", selectiveHttps: true);
        Assert.Equal("http://127.0.0.1:8000", info.Environment["AG_LS_PROXY"]);
        Assert.Equal("http://127.0.0.1:8000", info.Environment["HTTPS_PROXY"]);
        foreach (string key in new[] { "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy" })
            Assert.False(info.Environment.ContainsKey(key), key);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

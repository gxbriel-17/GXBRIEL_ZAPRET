using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class BlockcheckAndApplicationProbeTests
{
    [Theory]
    [InlineData("winws2 --lua-desync=fake\nfailed")]
    [InlineData("!!!!! working strategy found: winws2 --lua-desync=fake !!!!!")]
    [InlineData("* SUMMARY\nhttps_tls12 ipv4 youtube.com : winws2 not working")]
    [InlineData("* SUMMARY\nhttps_tls12 ipv4 youtube.com : working without bypass")]
    public void TraceAndFailuresNeverBecomeRecommendations(string output) =>
        Assert.Null(Blockcheck2Runner.ExtractPreset(output, new[] { "youtube.com" }));

    [Fact]
    public void OnlyCommonStrategiesCanBeImportedForMultipleDomains()
    {
        const string summary = "* SUMMARY\nhttps_tls12 ipv4 youtube.com : winws2 --wf-tcp=443 --lua-desync=fake";
        Assert.Null(Blockcheck2Runner.ExtractPreset(summary, new[] { "youtube.com", "discord.com" }));
        var preset = Blockcheck2Runner.ExtractPreset(summary + "\n* COMMON\nhttps_tls12 ipv4 : winws2 --wf-tcp=443 --lua-desync=multisplit:pos=1", new[] { "youtube.com", "discord.com" });
        Assert.NotNull(preset);
        Assert.Equal("UNTESTED", preset.Status);
        Assert.False(preset.IsGenerated);
        Assert.Equal("UPSTREAM_BLOCKCHECK2", preset.Provenance);
        Assert.Contains("--lua-desync=multisplit:pos=1", preset.Args);
    }

    [Fact]
    public void ScriptLaunchDoesNotDependOnLoginProfileOrWorkingDirectory()
    {
        const string root = @"C:\Temp\Другой ПК\runtime";
        var runtime = new Blockcheck2Environment(root, root + @"\cygwin\bin\bash.exe", root + @"\blockcheck2.sh", root + @"\cygwin\usr\local\bin\curl.exe", root + @"\winws2.exe", root + @"\mdig.exe");
        var psi = Blockcheck2Runner.CreateStartInfo(runtime, new[] { "YouTube.com", "discord.com", "youtube.com" });
        Assert.Equal(new[] { "--noprofile", "--norc", "/cygdrive/c/Temp/Другой ПК/runtime/blockcheck2.sh" }, psi.ArgumentList);
        Assert.Equal("youtube.com discord.com", psi.Environment["DOMAINS"]);
        Assert.Equal("1", psi.Environment["CURL_HTTPS_GET"]);
        Assert.DoesNotContain("-lc", psi.ArgumentList);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.RedirectStandardError);
    }

    [Theory]
    [InlineData("'youtube.com'")]
    [InlineData("https://youtube.com/")]
    [InlineData("youtube.com;exit")]
    [InlineData("a b.com")]
    public void InvalidDomainsNeverReachShell(string domain) =>
        Assert.ThrowsAny<ArgumentException>(() => Blockcheck2Runner.NormalizeDomains(new[] { domain }));

    [Fact]
    public async Task BundledEnvironmentReallyStartsOutsideRepository()
    {
        using var runner = new Blockcheck2Runner();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var result = await runner.CheckEnvironmentAsync(deadline.Token);
        Assert.True(result.ExitCode == 0, $"exit={result.ExitCode}\n{result.Output}\n{result.Error}\n{result.LogPath}");
        Assert.Contains("BLOCKCHECK2_ENVIRONMENT_OK", result.Output);
        Assert.True(File.Exists(result.LogPath));
        Assert.True(Blockcheck2Runtime.HasBundledPayload());
        Assert.True(Blockcheck2Runtime.IsCachedInstalled());
    }

    [Fact]
    public async Task NativeOutputIsLiveAndCancellationKillsChildren()
    {
        var runtime = Blockcheck2Runtime.EnsureInstalled();
        var psi = Blockcheck2Runner.CreateStartInfo(runtime, new[] { "example.org" });
        psi.ArgumentList.Clear();
        foreach (string arg in new[] { "--noprofile", "--norc", "-c", "echo LIVE; echo ERROR >&2; sleep 120 & child=$!; echo CHILD=$child; wait $child" }) psi.ArgumentList.Add(arg);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var lines = new List<string>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Blockcheck2Runner.RunProcessAsync(psi, runtime.Script, stop.Token,
            new InlineProgress(line => { lock (lines) lines.Add(line); if (line.StartsWith("CHILD=")) ready.TrySetResult(); }));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(run.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(12)));
        Assert.Contains("LIVE", lines);
        Assert.Contains("[stderr] ERROR", lines);
    }

    [Fact]
    public async Task Http200ErrorPageIsNotYouTubeSuccess()
    {
        using var client = Client(_ => Response("<html>access denied</html>"));
        var result = await YouTubeApplicationProbe.CheckAsync(client, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("HTML", result.Stage);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task HttpErrorsAreNotHealthy(HttpStatusCode status)
    {
        using var client = Client(_ => new HttpResponseMessage(status));
        Assert.False((await YouTubeApplicationProbe.CheckAsync(client, CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task HtmlWithoutWorkingJavaScriptIsNotHealthy()
    {
        using var client = Client(request => request.RequestUri!.AbsolutePath == "/"
            ? Response(Page) : Response("<html>blocked</html>"));
        var result = await YouTubeApplicationProbe.CheckAsync(client, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("JavaScript", result.Stage);
    }

    [Fact]
    public async Task SuccessfulPageProbeNeverClaimsVideoPlayback()
    {
        using var client = Client(request => request.RequestUri!.AbsolutePath == "/" ? Response(Page) : Response("function main(){}" + new string(' ', 2048)));
        var result = await YouTubeApplicationProbe.CheckAsync(client, CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Contains("не проверены", result.Details);
    }

    [Fact]
    public void UntrustedScriptUrlsAreNotRequested()
    {
        Assert.Null(YouTubeApplicationProbe.FindApplicationScript("<script src='https://evil.test/s/desktop/app.js'></script>"));
        Assert.Null(YouTubeApplicationProbe.FindApplicationScript("<script src='http://www.youtube.com/s/desktop/app.js'></script>"));
        Assert.NotNull(YouTubeApplicationProbe.FindApplicationScript(Page));
    }

    [Fact]
    public async Task ApplicationProbePreservesUserCancellation()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        using var client = Client(_ => Response(Page));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => YouTubeApplicationProbe.CheckAsync(client, stop.Token));
    }

    [Fact]
    public void Blockcheck2Runtime_InstallFromVerifiedArchive_VerifiesHashAndProtectsZipSlip()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"bc2_install_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string zipPath = Path.Combine(tempRoot, "pack.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("blockcheck2.sh");
                using var w = new StreamWriter(entry.Open());
                w.Write("#!/bin/sh\necho ok\n");
            }

            string sha;
            using (var fs = File.OpenRead(zipPath))
                sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));

            string target = Path.Combine(tempRoot, "installed");
            Assert.Throws<InvalidDataException>(() =>
                Blockcheck2Runtime.InstallFromVerifiedArchive(zipPath, "0000000000000000000000000000000000000000000000000000000000000000", target));
            Assert.False(Directory.Exists(target));

            Blockcheck2Runtime.InstallFromVerifiedArchive(zipPath, sha, target);
            Assert.True(File.Exists(Path.Combine(target, "blockcheck2.sh")));
            Assert.Equal(sha, File.ReadAllText(Path.Combine(target, "payload.sha256")));

            string slipZip = Path.Combine(tempRoot, "slip.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(slipZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../evil.txt");
                using var w = new StreamWriter(entry.Open());
                w.Write("evil");
            }
            string slipSha;
            using (var fs = File.OpenRead(slipZip))
                slipSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));

            Assert.Throws<InvalidDataException>(() => Blockcheck2Runtime.InstallFromVerifiedArchive(slipZip, slipSha, Path.Combine(tempRoot, "slip_target")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task Blockcheck2PackageService_DownloadsOnlySignedVersionPinnedArchive()
    {
        string version = UpdaterService.AppVersion;
        string repository = "gxbriel-17/GXBRIEL_ZAPRET";
        Assert.Equal(repository, Blockcheck2PackageService.ReleaseRepository);
        byte[] archive = CreateBlockcheckArchive();
        using var signer = RSA.Create(2048);
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new Blockcheck2PackageManifest(
            version, Blockcheck2PackageService.ArchiveFileName,
            Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ArchiveFileName).AbsoluteUri,
            Convert.ToHexString(SHA256.HashData(archive)), archive.Length));
        byte[] signature = signer.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string publicKey = signer.ExportSubjectPublicKeyInfoPem();
        string manifestUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ManifestFileName).AbsoluteUri;
        string signatureUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.SignatureFileName).AbsoluteUri;
        string archiveUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ArchiveFileName).AbsoluteUri;
        string releaseApi = $"https://api.github.com/repos/{repository}/releases/tags/v{version}";
        using var client = Client(request => request.RequestUri!.AbsoluteUri switch
        {
            var url when url == releaseApi => Response("{\"tag_name\":\"v" + version + "\",\"draft\":false,\"prerelease\":false}"),
            var url when url == manifestUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) },
            var url when url == signatureUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signature) },
            var url when url == archiveUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        string target = Path.Combine(Path.GetTempPath(), "bc2_signed_" + Guid.NewGuid().ToString("N"));
        try
        {
            await Blockcheck2PackageService.InstallLatestAsync(client, repository, version, publicKey, target, CancellationToken.None);
            Assert.Equal("#!/bin/sh\necho ok\n", File.ReadAllText(Path.Combine(target, "blockcheck2.sh")));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(archive)), File.ReadAllText(Path.Combine(target, "payload.sha256")));
        }
        finally { try { Directory.Delete(target, true); } catch { } }
    }

    [Fact]
    public async Task Blockcheck2PackageService_RejectsBadSignatureTamperedPartialAndBlockedDownloads()
    {
        string version = UpdaterService.AppVersion;
        string repository = "gxbriel-17/GXBRIEL_ZAPRET";
        byte[] archive = CreateBlockcheckArchive();
        using var signer = RSA.Create(2048);
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new Blockcheck2PackageManifest(
            version, Blockcheck2PackageService.ArchiveFileName,
            Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ArchiveFileName).AbsoluteUri,
            Convert.ToHexString(SHA256.HashData(archive)), archive.Length + 1));
        byte[] signature = signer.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string publicKey = signer.ExportSubjectPublicKeyInfoPem();
        string manifestUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ManifestFileName).AbsoluteUri;
        string signatureUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.SignatureFileName).AbsoluteUri;
        string archiveUrl = Blockcheck2PackageService.AssetUri(repository, "v" + version, Blockcheck2PackageService.ArchiveFileName).AbsoluteUri;
        string releaseApi = $"https://api.github.com/repos/{repository}/releases/tags/v{version}";

        var tamperedSignature = signature.ToArray();
        tamperedSignature[0] ^= 0xff;
        Assert.Throws<InvalidDataException>(() => Blockcheck2PackageService.VerifyManifest(manifestBytes, tamperedSignature, publicKey, repository, version));

        string tamperedTarget = Path.Combine(Path.GetTempPath(), "bc2_tampered_" + Guid.NewGuid().ToString("N"));
        byte[] tamperedArchive = archive.ToArray();
        tamperedArchive[^1] ^= 0xff;
        using (var tamperedClient = Client(request => request.RequestUri!.AbsoluteUri switch
        {
            var url when url == releaseApi => Response("{\"tag_name\":\"v" + version + "\",\"draft\":false,\"prerelease\":false}"),
            var url when url == manifestUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) },
            var url when url == signatureUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signature) },
            var url when url == archiveUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tamperedArchive) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Blockcheck2PackageService.InstallLatestAsync(tamperedClient, repository, version, publicKey, tamperedTarget, CancellationToken.None));
            Assert.False(Directory.Exists(tamperedTarget));
        }

        string partialTarget = Path.Combine(Path.GetTempPath(), "bc2_partial_" + Guid.NewGuid().ToString("N"));
        using (var partialClient = Client(request => request.RequestUri!.AbsoluteUri switch
        {
            var url when url == releaseApi => Response("{\"tag_name\":\"v" + version + "\",\"draft\":false,\"prerelease\":false}"),
            var url when url == manifestUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) },
            var url when url == signatureUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(signature) },
            var url when url == archiveUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Blockcheck2PackageService.InstallLatestAsync(partialClient, repository, version, publicKey, partialTarget, CancellationToken.None));
            Assert.False(Directory.Exists(partialTarget));
        }

        using (var blockedClient = Client(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)))
        {
            string blockedTarget = Path.Combine(Path.GetTempPath(), "bc2_blocked_" + Guid.NewGuid().ToString("N"));
            await Assert.ThrowsAsync<HttpRequestException>(() => Blockcheck2PackageService.InstallLatestAsync(blockedClient, repository, version, publicKey, blockedTarget, CancellationToken.None));
            Assert.False(Directory.Exists(blockedTarget));
        }

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        using var offlineClient = Client(_ => throw new HttpRequestException("offline"));
        string canceledTarget = Path.Combine(Path.GetTempPath(), "bc2_cancelled_" + Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Blockcheck2PackageService.InstallLatestAsync(offlineClient, repository, version, publicKey, canceledTarget, cancel.Token));
        Assert.False(Directory.Exists(canceledTarget));
    }

    [Fact]
    public void Blockcheck2Runtime_CachedOfflinePackIsReusedAndQuarantinedFilesAreDetected()
    {
        string root = Path.Combine(Path.GetTempPath(), "bc2_cache_" + Guid.NewGuid().ToString("N"));
        string[] required =
        {
            "blockcheck2.sh", "config.default", "common/base.sh", "blockcheck2.d/standard/10-http-basic.sh",
            "cygwin/bin/bash.exe", "cygwin/bin/cygwin1.dll", "cygwin/bin/curl.exe", "cygwin/bin/gawk.exe",
            "cygwin/bin/grep.exe", "cygwin/bin/sed.exe", "cygwin/usr/local/bin/curl.exe"
        };
        try
        {
            foreach (string path in required)
            {
                string file = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "cached");
            }
            File.WriteAllText(Path.Combine(root, "payload.sha256"), new string('a', 64));
            Assert.True(Blockcheck2Runtime.IsCachedInstalledAt(root));
            Assert.False(Blockcheck2Runtime.NeedsOnDemandDownload(hasBundledPayload: false, cached: true));
            Assert.False(Blockcheck2Runtime.NeedsOnDemandDownload(hasBundledPayload: true, cached: false));

            File.Delete(Path.Combine(root, "cygwin/bin/grep.exe"));
            Assert.False(Blockcheck2Runtime.IsCachedInstalledAt(root));
            Assert.True(Blockcheck2Runtime.NeedsOnDemandDownload(hasBundledPayload: false, cached: false));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

#if VERIFY_BLOCKCHECK2_RELEASE_PACKAGE
    [Fact]
    public void Blockcheck2ReleasePackage_KeepsCoreOfflineAndExcludesOptionalPayload()
    {
        var application = typeof(Blockcheck2Runtime).Assembly;
        Assert.NotNull(application.GetManifestResourceInfo("GXBRIEL_ZAPRET.engine.zapret2-runtime.zip"));
        Assert.Null(application.GetManifestResourceInfo("GXBRIEL_ZAPRET.engine.blockcheck2-runtime.zip"));
    }
#endif

    private static byte[] CreateBlockcheckArchive()
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("blockcheck2.sh").Open()))
            writer.Write("#!/bin/sh\necho ok\n");
        return buffer.ToArray();
    }

    private const string Page = "<html><ytd-app></ytd-app><script>var ytInitialData = {};</script><script src='/s/desktop/123/jsbin/desktop_polymer.vflset/desktop_polymer.js'></script></html>";
    private static HttpResponseMessage Response(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(new Handler(respond));
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(respond(request)); }
    }
    private sealed class InlineProgress(Action<string> report) : IProgress<string> { public void Report(string value) => report(value); }
}

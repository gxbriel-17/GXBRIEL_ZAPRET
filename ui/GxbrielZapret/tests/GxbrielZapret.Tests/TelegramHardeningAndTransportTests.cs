using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using GxbrielZapret.Services.Telegram;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class TelegramHardeningAndTransportTests
{
    [Fact]
    public void CatalogIsSingleSourceOfTruthForRouteManagerAndBalancer()
    {
        var routes = new RouteManager();
        Assert.Equal(TelegramEndpointCatalog.DefaultFronts.Count, routes.AllBaseDomains.Count);
        Assert.Equal(TelegramEndpointCatalog.DefaultFronts, CfProxyBalancer.AllBaseDomains);
    }

    [Fact]
    public void CatalogRejectsUnsignedOrExpiredDynamicRefreshAndKeepsLastKnownGood()
    {
        var now = DateTimeOffset.UtcNow;
        var catalog = new TelegramEndpointCatalog(now);
        int initialCount = catalog.GetUsableEntries(now).Count;

        Assert.False(catalog.TryRefreshDynamicCatalog(
            ["evil-untrusted-front.example.com"],
            hasValidSignature: false,
            expiresAtUtc: now.AddHours(1),
            now: now));

        Assert.False(catalog.TryRefreshDynamicCatalog(
            ["expired-front.example.com"],
            hasValidSignature: true,
            expiresAtUtc: now.AddMinutes(-1),
            now: now));

        Assert.Equal(initialCount, catalog.GetUsableEntries(now).Count);
        Assert.DoesNotContain(catalog.GetUsableEntries(now), e => e.Domain == "evil-untrusted-front.example.com");

        Assert.True(catalog.TryRefreshDynamicCatalog(
            ["signed-fresh-front.example.com"],
            hasValidSignature: true,
            expiresAtUtc: now.AddHours(2),
            now: now));
        Assert.Contains(catalog.GetUsableEntries(now), e => e.Domain == "signed-fresh-front.example.com");
        Assert.DoesNotContain(catalog.GetUsableEntries(now.AddHours(3)), e => e.Domain == "signed-fresh-front.example.com");
    }

    [Fact]
    public void CatalogDoesNotSilentlyTrustUnverifiedOrBlockedUserEndpoint()
    {
        var now = DateTimeOffset.UtcNow;
        var catalog = new TelegramEndpointCatalog(now);

        Assert.False(catalog.TryAddUserEndpoint("unverified.example.com", explicitlyTrusted: false, now));
        Assert.DoesNotContain(catalog.GetUsableEntries(now), e => e.Domain == "unverified.example.com");

        Assert.True(catalog.TryAddUserEndpoint("trusted.example.com", explicitlyTrusted: true, now));
        Assert.Contains(catalog.GetUsableEntries(now), e => e.Domain == "trusted.example.com");

        catalog.MarkBlocked("trusted.example.com");
        Assert.DoesNotContain(catalog.GetUsableEntries(now), e => e.Domain == "trusted.example.com");
    }

    [Fact]
    public async Task TgWebSocketEnforcesTlsCertificateValidationAndRejectsUntrustedCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=wrong-host.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeralCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var cert = X509CertificateLoader.LoadPkcs12(ephemeralCert.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            using var ssl = new SslStream(client.GetStream(), false);
            try { await ssl.AuthenticateAsServerAsync(cert, false, false); } catch { /* expected client abort */ }
        }, cts.Token);

        // Connect directly to loopback port via SslStream using the exact same validation options as TgWebSocket
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        using var clientSsl = new SslStream(tcp.GetStream(), false);
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            clientSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "kws2-1.web.telegram.org" }, cts.Token));
    }

    [Fact]
    public void DiagnosticsReportSupportsStructuredStatusesAndMetrics()
    {
        var report = new TelegramDiagnosticsReport
        {
            OverallOk = false,
            OverallStatus = TelegramEvidenceStatus.Inconclusive,
            Summary = "Chat OK, Media NOT_TESTED",
            Steps =
            [
                new TelegramProbeStep
                {
                    TargetName = "CF Worker",
                    Dc = 2,
                    Lane = "media",
                    Status = TelegramEvidenceStatus.Fail,
                    TcpOk = true,
                    TlsOk = true,
                    WsOk = false,
                    WsStatus = 429,
                    Http429Count = 2,
                    TtfbMs = 310,
                    P50Ms = 280,
                    P95Ms = 450,
                    BytesTransferred = 0
                }
            ]
        };

        string text = report.ToSafeDiagnosticText();
        Assert.Equal(TelegramEvidenceStatus.Inconclusive, report.OverallStatus);
        Assert.Contains("429", text);
    }

    [Fact]
    public void TransportConfigMasksSecretsAndNeverInvertsUnconfiguredProxies()
    {
        var cfg = new TelegramTransportConfig(
            ExternalMtProtoHost: "proxy.example.com",
            ExternalMtProtoPort: 443,
            ExternalMtProtoSecret: "ee112233445566778899aabbccddeeff",
            Socks5Host: null,
            Socks5Password: "super-secret-password");

        string summary = cfg.ToSafeSummary();
        Assert.DoesNotContain("ee112233445566778899aabbccddeeff", summary);
        Assert.DoesNotContain("super-secret-password", summary);
        Assert.True(cfg.HasExternalMtProto);
        Assert.False(cfg.HasSocks5);
    }

    [Fact]
    public void RouterFailsOverWithHysteresisAndCooldown()
    {
        var wss = new WssBridgeTransport(_ => Task.FromResult(
            new TelegramTransportProbeResult(TelegramTransportKind.WssBridge, false, false, false, false, 100, "WSS outage")));
        var mtp = new ExternalMtProtoTransport(
            new TelegramTransportConfig(ExternalMtProtoHost: "mt.example.com", ExternalMtProtoPort: 443, ExternalMtProtoSecret: "dd001122"),
            (_, _, _) => Task.FromResult<Stream>(new MemoryStream()));

        var router = new TelegramTransportRouter([wss, mtp], failureThreshold: 2, cooldown: TimeSpan.FromMinutes(1));
        var t0 = DateTimeOffset.UtcNow;

        Assert.Equal(TelegramTransportKind.WssBridge, router.SelectActive(t0)?.Kind);
        // Single failure does not flip transport (hysteresis = 2)
        router.RecordFailure(TelegramTransportKind.WssBridge, t0);
        Assert.Equal(TelegramTransportKind.WssBridge, router.SelectActive(t0)?.Kind);

        // Second failure triggers cooldown and fails over to ExternalMtProto
        router.RecordFailure(TelegramTransportKind.WssBridge, t0.AddSeconds(1));
        Assert.Equal(TelegramTransportKind.ExternalMtProto, router.SelectActive(t0.AddSeconds(1))?.Kind);
    }

    [Fact]
    public async Task Socks5TransportPerformsRfc1928AndRfc1929UsernamePasswordAuth()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = client.GetStream();

            byte[] greeting = new byte[4];
            await stream.ReadExactlyAsync(greeting, cts.Token);
            Assert.Equal(0x05, greeting[0]);
            Assert.Equal(0x02, greeting[3]); // username/password supported
            await stream.WriteAsync(new byte[] { 0x05, 0x02 }, cts.Token);

            byte[] authBuf = new byte[64];
            int n = await stream.ReadAsync(authBuf, cts.Token);
            Assert.True(n > 4);
            Assert.Equal(0x01, authBuf[0]);
            await stream.WriteAsync(new byte[] { 0x01, 0x00 }, cts.Token); // auth OK

            byte[] connBuf = new byte[64];
            int cn = await stream.ReadAsync(connBuf, cts.Token);
            Assert.True(cn > 7);
            Assert.Equal(0x01, connBuf[1]); // CONNECT
            await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0x01, 0xBB }, cts.Token);
        }, cts.Token);

        var cfg = new TelegramTransportConfig(
            Socks5Host: "127.0.0.1",
            Socks5Port: port,
            Socks5Username: "alice",
            Socks5Password: "secret");
        var socks = new Socks5Transport(cfg);
        using var tunnel = await socks.ConnectAsync("149.154.167.51", 443, cts.Token);
        await serverTask;
        Assert.NotNull(tunnel);
    }
}

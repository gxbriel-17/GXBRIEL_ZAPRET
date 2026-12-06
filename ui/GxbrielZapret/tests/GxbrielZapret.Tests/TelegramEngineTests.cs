using System.Buffers.Binary;
using System.IO;
using System.Text;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Telegram;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public class TelegramEngineTests
{
    private sealed record ProbeOutcome(int Id, bool IsSuccess);

    [Fact]
    public async Task BoundedProbeBatch_CancelsLoserAndDisposesLateSuccess()
    {
        var loserStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateSuccessDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool loserCancelled = false;

        var result = await BoundedProbeBatch.RunAsync(
            new[] { 1, 2 },
            (id, ct) =>
            {
                if (id == 1)
                    return Task.FromResult(new ProbeOutcome(id, IsSuccess: true));

                loserStarted.SetResult();
                var completion = new TaskCompletionSource<ProbeOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() =>
                {
                    loserCancelled = true;
                    completion.TrySetResult(new ProbeOutcome(id, IsSuccess: true));
                });
                return completion.Task;
            },
            outcome => outcome.IsSuccess,
            outcome =>
            {
                Assert.Equal(2, outcome.Id);
                lateSuccessDisposed.SetResult();
            },
            CancellationToken.None);

        await loserStarted.Task;
        await lateSuccessDisposed.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, result.Winner?.Id);
        Assert.Empty(result.Failures);
        Assert.True(loserCancelled);
    }

    [Fact]
    public async Task BoundedProbeBatch_ReturnsAllFailuresWhenNoCandidateWins()
    {
        var result = await BoundedProbeBatch.RunAsync(
            new[] { 1, 2 },
            (id, _) => Task.FromResult(new ProbeOutcome(id, IsSuccess: false)),
            outcome => outcome.IsSuccess,
            _ => Assert.True(false, "There should be no successful result to dispose."),
            CancellationToken.None);

        Assert.Null(result.Winner);
        Assert.Equal(new[] { 1, 2 }, result.Failures.Select(outcome => outcome.Id));
    }

    [Fact]
    public void AesCtr_EncryptDecrypt_MatchesOriginalPlaintext()
    {
        byte[] key = TgProxyProto.RandomBytes(32);
        byte[] iv = TgProxyProto.RandomBytes(16);

        byte[] original = Encoding.UTF8.GetBytes("GXBRIEL_ZAPRET native Telegram MTProto-over-WSS stream test data with length 1234567890!");

        using var enc = new AesCtr(key, iv);
        using var dec = new AesCtr(key, iv);

        byte[] cipher = enc.Update(original);
        byte[] decrypted = dec.Update(cipher);

        Assert.Equal(original, decrypted);
    }

    [Fact]
    public void AesCtr_StreamingChunks_MaintainsKeystreamAcrossCalls()
    {
        byte[] key = TgProxyProto.RandomBytes(32);
        byte[] iv = TgProxyProto.RandomBytes(16);

        byte[] original = TgProxyProto.RandomBytes(1024);

        using var enc = new AesCtr(key, iv);
        using var dec = new AesCtr(key, iv);

        // Encrypt in chunks of 7, 13, 29, 64 bytes
        var cipherChunks = new List<byte>();
        int pos = 0;
        int[] chunkSizes = [7, 13, 29, 64, 128, 256, 527];

        foreach (int sz in chunkSizes)
        {
            if (pos >= original.Length) break;
            int take = Math.Min(sz, original.Length - pos);
            byte[] chunk = original[pos..(pos + take)];
            cipherChunks.AddRange(enc.Update(chunk));
            pos += take;
        }

        // Decrypt in different chunk sizes
        var plainChunks = new List<byte>();
        byte[] fullCipher = cipherChunks.ToArray();
        pos = 0;
        int[] decChunkSizes = [16, 32, 100, 200, 676];

        foreach (int sz in decChunkSizes)
        {
            if (pos >= fullCipher.Length) break;
            int take = Math.Min(sz, fullCipher.Length - pos);
            byte[] chunk = fullCipher[pos..(pos + take)];
            plainChunks.AddRange(dec.Update(chunk));
            pos += take;
        }

        Assert.Equal(original, plainChunks.ToArray());
    }

    [Fact]
    public void TgProxyProto_Handshake_DecodesSuccessfully()
    {
        byte[] secret = TgProxyProto.RandomBytes(16);
        byte[] protoTag = TgProxyProto.ProtoTagSecure;
        int expectedDc = 2;

        byte[] clientInit = TgProxyProto.GenerateClientInit(protoTag, expectedDc, secret);
        Assert.Equal(64, clientInit.Length);

        var decoded = TgProxyProto.TryHandshake(clientInit, secret);
        Assert.NotNull(decoded);

        var (dc, isMedia, parsedTag, prekeyIv) = decoded.Value;
        Assert.Equal(expectedDc, dc);
        Assert.False(isMedia);
        Assert.Equal(protoTag, parsedTag);
        Assert.Equal(48, prekeyIv.Length);
    }

    [Fact]
    public void TgProxyProto_TestDc_CorrectlyIdentified()
    {
        Assert.True(TgProxyProto.IsTestDc(10001));
        Assert.True(TgProxyProto.IsTestDc(10002));
        Assert.True(TgProxyProto.IsTestDc(10003));
        Assert.False(TgProxyProto.IsTestDc(1));
        Assert.False(TgProxyProto.IsTestDc(2));
        Assert.False(TgProxyProto.IsTestDc(4));
    }

    [Fact]
    public void TgProxyProto_NormalizeDc_MapsAliases()
    {
        Assert.Equal(2, TgProxyProto.NormalizeDc(203));
        Assert.Equal(1, TgProxyProto.NormalizeDc(1));
        Assert.Equal(2, TgProxyProto.NormalizeDc(2));
        Assert.Equal(4, TgProxyProto.NormalizeDc(4));
        Assert.Equal(2, TgProxyProto.NormalizeDc(99)); // Unknown falls back to DC2
    }

    [Fact]
    public void CfProxyBalancer_RotatesAndCoolsDownBadDomains()
    {
        var balancer = new CfProxyBalancer();
        var domains = balancer.DomainsForDc(2, isMedia: false).Take(5).ToList();
        Assert.NotEmpty(domains);

        string badDomain = domains.First();
        balancer.MarkBad(2, badDomain, cooldownMs: 60_000, isMedia: false);

        Assert.True(balancer.IsCooling(2, badDomain, isMedia: false));

        var freshDomains = balancer.DomainsForDc(2, isMedia: false).Take(5).ToList();
        Assert.DoesNotContain(badDomain, freshDomains);
    }

    [Fact]
    public void CfProxyBalancer_SeparatesChatAndMediaLanes()
    {
        var balancer = new CfProxyBalancer();
        string sampleDomain = "test.domain";

        balancer.MarkBad(2, sampleDomain, cooldownMs: 60_000, isMedia: true);

        // Media is cooling, Chat is NOT
        Assert.True(balancer.IsCooling(2, sampleDomain, isMedia: true));
        Assert.False(balancer.IsCooling(2, sampleDomain, isMedia: false));
    }

    [Fact]
    public void MsgSplitter_IntermediateFraming_SplitsPacketsCorrectly()
    {
        byte[] protoTag = TgProxyProto.ProtoTagIntermediate;
        byte[] relayInit = TgProxyProto.GenerateRelayInit(protoTag, 2);

        var splitter = new MsgSplitter(relayInit, TgProxyProto.ProtoIntermediateInt);

        // Create packet with intermediate framing: [len LE: 4] + payload
        byte[] payload1 = Encoding.ASCII.GetBytes("MessagePartOne12345");
        byte[] framed1 = new byte[4 + payload1.Length];
        BinaryPrimitives.WriteInt32LittleEndian(framed1, payload1.Length);
        Buffer.BlockCopy(payload1, 0, framed1, 4, payload1.Length);

        // Encrypt with relay cipher
        using var enc = new AesCtr(
            relayInit[TgProxyProto.SkipLen..(TgProxyProto.SkipLen + TgProxyProto.PrekeyLen)],
            relayInit[(TgProxyProto.SkipLen + TgProxyProto.PrekeyLen)..(TgProxyProto.SkipLen + TgProxyProto.PrekeyLen + TgProxyProto.IvLen)]);
        enc.Update(new byte[64]); // Fast-forward past relayInit

        byte[] encFramed1 = enc.Update(framed1);

        var parts = splitter.Split(encFramed1);
        Assert.Single(parts);
        Assert.Equal(encFramed1.Length, parts[0].Length);
    }

    [Fact]
    public void TelegramProxyService_Lifecycle_StartsAndStopsGracefully()
    {
        using var svc = new TelegramProxyService();
        svc.Configure(18443, null); // Use non-standard test port

        Assert.False(svc.IsRunning);

        bool started = svc.Start();
        if (started)
        {
            Assert.True(svc.IsRunning);
            Assert.StartsWith("tg://proxy?server=127.0.0.1", svc.ProxyLink);

            svc.Stop();
            Assert.False(svc.IsRunning);
        }
    }

    [Fact]
    public void RouteManager_ChatAndMediaCandidates_FollowsLanePreferences()
    {
        var mgr = new RouteManager();

        var chatCandidates = mgr.GetCandidates(2, isMedia: false).Take(5).ToList();
        Assert.NotEmpty(chatCandidates);
        Assert.True(chatCandidates.First().IsDirect); // Chat prefers Direct first

        var mediaCandidates = mgr.GetCandidates(2, isMedia: true).Take(5).ToList();
        Assert.NotEmpty(mediaCandidates);
        Assert.False(mediaCandidates.First().IsDirect); // Media prefers CF Fronts first
    }

    [Fact]
    public void RouteManager_Http429Backoff_IncreasesCooldown()
    {
        var mgr = new RouteManager();
        string domain = mgr.AllBaseDomains[0];

        var route = mgr.GetOrCreateRoute(domain);
        Assert.Equal(RouteState.Unknown, route.State);
        Assert.Equal(0, route.LatencyMs);
        Assert.False(route.IsVerified);

        // 1st 429
        mgr.RecordFailure(domain, "Http429", 429);
        Assert.True(route.IsCooling);
        Assert.Equal(RouteState.Cooldown, route.State);
        Assert.Equal(1, route.Http429Count);

        // 2nd 429
        mgr.RecordFailure(domain, "Http429", 429);
        Assert.Equal(2, route.Http429Count);
    }

    [Fact]
    public void RouteManager_Success_RecoversHealthScoreAndClearsCooldown()
    {
        var mgr = new RouteManager();
        string domain = mgr.AllBaseDomains[0];

        mgr.RecordFailure(domain, "ConnectFail");
        var route = mgr.GetOrCreateRoute(domain);
        Assert.True(route.IsCooling);

        mgr.RecordSuccess(domain, latencyMs: 80, ttfbMs: 150, bytesIn: 5000, bytesOut: 1000);
        Assert.False(route.IsCooling);
        Assert.Equal(1, route.ConsecutiveSuccesses);
        Assert.Equal(0, route.ConsecutiveFailures);
        Assert.Equal(RouteState.Healthy, route.State);
    }

    [Fact]
    public void StickyPort_GxRestart_ReusesSavedPortWithoutChanges()
    {
        string secretHex = "0123456789abcdef0123456789abcdef";
        int testPort = 19443;

        // Session 1: initial launch
        using (var svc1 = new TelegramProxyService())
        {
            svc1.Configure(testPort, secretHex);
            bool ok = svc1.Start();
            if (ok)
            {
                Assert.Equal(testPort, svc1.Port);
                Assert.False(svc1.IsReconfigureRequired);
                Assert.Equal($"tg://proxy?server=127.0.0.1&port={testPort}&secret=dd{secretHex}", svc1.ProxyLink);
                svc1.Stop();
            }
        }

        // Session 2: GX restarts and reuses saved port
        using (var svc2 = new TelegramProxyService())
        {
            svc2.Configure(testPort, secretHex);
            bool ok = svc2.Start();
            if (ok)
            {
                Assert.Equal(testPort, svc2.Port);
                Assert.False(svc2.IsReconfigureRequired);
                Assert.Equal($"tg://proxy?server=127.0.0.1&port={testPort}&secret=dd{secretHex}", svc2.ProxyLink);
                svc2.Stop();
            }
        }
    }

    [Fact]
    public void StickyPort_ConflictOccurs_FallsBackToFreePort_SetsReconfigureRequired_GeneratesNewLink()
    {
        string secretHex = "aabbccddeeff00112233445566778899";
        int initialPort = 19450;

        // 1. Occupy initialPort with another listener (simulating another process occupying the port)
        var dummyListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, initialPort);
        dummyListener.Start();

        int newSavedPort;
        try
        {
            // 2. Start Telegram Engine on the occupied port
            using var svc = new TelegramProxyService();
            svc.Configure(initialPort, secretHex);
            bool ok = svc.Start();
            Assert.True(ok);

            // 3. Verify it fell back to a different port and marked ReconfigureRequired
            Assert.NotEqual(initialPort, svc.Port);
            Assert.True(svc.IsReconfigureRequired);
            Assert.Contains($"port={svc.Port}", svc.ProxyLink);
            Assert.Contains($"secret=dd{secretHex}", svc.ProxyLink);

            newSavedPort = svc.Port;
            svc.Stop();
        }
        finally
        {
            // 4. Free the original port
            dummyListener.Stop();
        }

        // 5. Simulate GX restart: GX loads the NEW saved port (newSavedPort)
        // Verify GX does NOT jump back to initialPort (19450), retaining sticky port 
        using (var svcRestarted = new TelegramProxyService())
        {
            svcRestarted.Configure(newSavedPort, secretHex);
            bool ok = svcRestarted.Start();
            Assert.True(ok);

            Assert.Equal(newSavedPort, svcRestarted.Port);
            Assert.False(svcRestarted.IsReconfigureRequired); // No reconfigure needed now since it bound saved port
            Assert.Equal($"tg://proxy?server=127.0.0.1&port={newSavedPort}&secret=dd{secretHex}", svcRestarted.ProxyLink);

            svcRestarted.Stop();
        }
    }

    [Fact]
    public void StickyPort_SecretPersistence_KeepsConstantSecretAcrossRestarts()
    {
        string constantSecret = "11223344556677889900aabbccddeeff";
        using var svc = new TelegramProxyService();
        svc.Configure(19460, constantSecret);

        Assert.Equal(constantSecret, svc.SecretHex);
        Assert.StartsWith($"tg://proxy?server=127.0.0.1&port=19460&secret=dd{constantSecret}", svc.ProxyLink);
    }

    [Fact]
    public async Task TelegramProxyService_ClientHandshake_RejectsInvalidSecret()
    {
        using var svc = new TelegramProxyService();
        int testPort = 19470;
        string validSecret = "0123456789abcdef0123456789abcdef";
        string wrongSecret = "fedcba9876543210fedcba9876543210";
        svc.Configure(testPort, validSecret);
        Assert.True(svc.Start());

        try
        {
            using var cli = new System.Net.Sockets.TcpClient();
            await cli.ConnectAsync("127.0.0.1", testPort);
            var stream = cli.GetStream();

            // Send handshake with wrong secret
            byte[] init = TgProxyProto.GenerateClientInit(TgProxyProto.ProtoTagSecure, 2, Convert.FromHexString(wrongSecret));
            await stream.WriteAsync(init);
            await stream.FlushAsync();

            // Proxy should close stream because secret did not match
            var buf = new byte[64];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int read = await stream.ReadAsync(buf, cts.Token);
            Assert.Equal(0, read); // Disconnected by server
        }
        finally
        {
            svc.Stop();
        }
    }

    [Fact]
    public async Task TelegramProxyService_BridgeSelfTest_ExecutesWithoutExceptions()
    {
        using var svc = new TelegramProxyService();
        var logs = new List<string>();
        svc.LogLine += line => logs.Add(line);
        int testPort = 19480;
        svc.Configure(testPort, "0123456789abcdef0123456789abcdef");
        Assert.True(svc.Start());

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            string verdict = await svc.BridgeSelfTestAsync(2, cts.Token);
            Assert.NotEmpty(verdict);
            Assert.NotEmpty(logs);
        }
        finally
        {
            svc.Stop();
        }
    }

    [Fact]
    public void TelegramProxy_ToggleAndStop_SynchronizesDesiredStateAndSettings()
    {
        var settingsSvc = new SettingsService();
        settingsSvc.Settings.DesiredTelegramEnabled = false;
        settingsSvc.Settings.TelegramActual = "STOPPED";
        settingsSvc.Save();

        var vm = new MainViewModel();
        try
        {
            // Initial state: not running
            Assert.False(vm.IsTelegramProxyRunning);
            Assert.False(vm.Settings.DesiredTelegramEnabled);
            Assert.Equal("STOPPED", vm.Settings.TelegramActual);

            // 1. Toggle ON
            vm.ToggleTelegramProxy();
            Assert.True(vm.Settings.DesiredTelegramEnabled);
            if (vm.IsTelegramProxyRunning)
            {
                Assert.Equal("RUNNING", vm.Settings.TelegramActual);

                // 2. Toggle OFF
                vm.ToggleTelegramProxy();
                Assert.False(vm.IsTelegramProxyRunning);
                Assert.False(vm.Settings.DesiredTelegramEnabled);
                Assert.Equal("STOPPED", vm.Settings.TelegramActual);

                // 3. Setter ON
                vm.IsTelegramProxyEnabled = true;
                Assert.True(vm.IsTelegramProxyRunning);
                Assert.True(vm.Settings.DesiredTelegramEnabled);
                Assert.Equal("RUNNING", vm.Settings.TelegramActual);

                // 4. Setter OFF
                vm.IsTelegramProxyEnabled = false;
                Assert.False(vm.IsTelegramProxyRunning);
                Assert.False(vm.Settings.DesiredTelegramEnabled);
                Assert.Equal("STOPPED", vm.Settings.TelegramActual);
            }
        }
        finally
        {
            vm.StopTelegramProxy();
        }
    }

    [Fact]
    public void TelegramProxyLatency_WhenNoSuccessfulRoutes_ReturnsDashInsteadOfFakePing()
    {
        var vm = new MainViewModel();
        try
        {
            // When stopped
            Assert.Equal("—", vm.TelegramProxyLatencyText);

            // Start proxy
            vm.StartTelegramProxy(autoOpenClient: false);
            if (vm.IsTelegramProxyRunning)
            {
                // No route has had a successful probe yet
                Assert.Equal("—", vm.TelegramProxyLatencyText);
                Assert.DoesNotContain("75", vm.TelegramProxyLatencyText);
            }
        }
        finally
        {
            vm.StopTelegramProxy();
        }
    }

    [Fact]
    public async Task TgWebSocket_InvalidTlsCertificate_RejectsWithTlsCertStage()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var res = await TgWebSocket.ConnectAsync("1.1.1.1", "invalid.telegram.untrusted.local", TimeSpan.FromSeconds(3), ct: cts.Token);

        Assert.False(res.Ok);
        Assert.True(res.Stage == WsStage.TlsCert || res.Stage == WsStage.Tls || res.Stage == WsStage.Tcp);
    }

    [Fact]
    public async Task TgWebSocket_Valid101WithCorrectAccept_PassesHandshake()
    {
        string wsKey = "dGhlIHNhbXBsZSBub25jZQ==";
        string accept = TgWebSocket.ComputeSecWebSocketAccept(wsKey);
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", accept);

        string response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n";

        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(response));
        var (status, ok, error) = await TgWebSocket.ReadUpgradeResponseAsync(ms, wsKey, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(101, status);
        Assert.Null(error);
    }

    [Fact]
    public async Task TgWebSocket_InvalidAccept_FailsHandshake()
    {
        string wsKey = "dGhlIHNhbXBsZSBub25jZQ==";
        string response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: invalidAcceptKey==\r\n\r\n";

        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(response));
        var (status, ok, error) = await TgWebSocket.ReadUpgradeResponseAsync(ms, wsKey, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(101, status);
        Assert.Contains("Sec-WebSocket-Accept", error);
    }

    [Fact]
    public async Task TgWebSocket_MissingUpgradeHeaders_FailsHandshake()
    {
        string wsKey = "dGhlIHNhbXBsZSBub25jZQ==";
        string accept = TgWebSocket.ComputeSecWebSocketAccept(wsKey);
        string response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n";

        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(response));
        var (status, ok, error) = await TgWebSocket.ReadUpgradeResponseAsync(ms, wsKey, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(101, status);
        Assert.Contains("Upgrade", error);
    }

    [Fact]
    public async Task TgWebSocket_TruncatedEof_FailsHandshake()
    {
        string wsKey = "dGhlIHNhbXBsZSBub25jZQ==";
        string truncated = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n";

        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(truncated));
        var (status, ok, error) = await TgWebSocket.ReadUpgradeResponseAsync(ms, wsKey, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(0, status);
        Assert.NotNull(error);
    }

    [Fact]
    public void TelegramDiagnosticsReport_FormatsSafeDiagnosticTextWithoutSensitiveData()
    {
        var report = new TelegramDiagnosticsReport
        {
            OverallOk = false,
            Summary = "1 node available, 2 blocked"
        };
        report.Steps.Add(new TelegramProbeStep
        {
            TargetName = "Direct DC2",
            Dc = 2,
            Lane = "chat",
            DnsSource = "Direct IP",
            AttemptedEndpoint = "149.154.167.220:443",
            DnsOk = true,
            TcpOk = false,
            OutcomeSummary = "TCP Timeout/Blocked"
        });
        report.Steps.Add(new TelegramProbeStep
        {
            TargetName = "CF Front (example.co.uk)",
            Dc = 2,
            Lane = "chat",
            DnsSource = "DoH",
            AttemptedEndpoint = "188.114.96.1:443 (kws2.example.co.uk)",
            DnsOk = true,
            TcpOk = true,
            TlsOk = true,
            WsOk = true,
            WsStatus = 101,
            MtProtoResPqOk = true,
            LatencyMs = 85,
            OutcomeSummary = "OK"
        });

        string safeText = report.ToSafeDiagnosticText();
        Assert.Contains("=== GXBRIEL_ZAPRET Telegram Diagnostics", safeText);
        Assert.Contains("Direct DC2", safeText);
        Assert.Contains("TCP FAIL", safeText);
        Assert.Contains("CF Front (example.co.uk)", safeText);
        Assert.Contains("85 ms", safeText);
        Assert.DoesNotContain("secret", safeText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", safeText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TelegramDiagnostics_DetailedDiagnosticCheck_ProducesStructuredReport()
    {
        using var svc = new TelegramProxyService();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var report = await svc.DetailedDiagnosticCheckAsync(cts.Token);

        Assert.NotNull(report);
        Assert.NotEmpty(report.Summary);
        Assert.NotEmpty(report.Steps);
        foreach (var s in report.Steps)
        {
            Assert.NotEmpty(s.TargetName);
            Assert.NotEmpty(s.AttemptedEndpoint);
        }
    }

    [Fact]
    public void RouteItem_StartsAsUnknownWithoutFakeBaselineMetrics()
    {
        var mgr = new RouteManager();
        var direct = mgr.GetOrCreateRoute(RouteManager.DirectKey);
        var front = mgr.GetOrCreateRoute(mgr.AllBaseDomains[0]);

        Assert.Equal(RouteState.Unknown, direct.State);
        Assert.Equal(RouteState.Unknown, front.State);
        Assert.Equal(0, direct.LatencyMs);
        Assert.Equal(0, front.LatencyMs);
        Assert.Equal(0, direct.TimeToFirstDataMs);
        Assert.False(direct.IsVerified);
        Assert.False(front.IsVerified);

        // Zero-byte reachability success cannot verify Telegram relay traffic.
        mgr.RecordSuccess(front.Key, latencyMs: 42, ttfbMs: 0, bytesIn: 0, bytesOut: 0);
        Assert.Equal(RouteState.Unknown, front.State);
        Assert.Equal(42, front.LatencyMs);
        Assert.False(front.IsVerified);

        mgr.RecordSuccess(front.Key, latencyMs: 40, ttfbMs: 75, bytesIn: 128, bytesOut: 64);
        Assert.True(front.IsVerified);
    }

    [Fact]
    public void RouteManager_ZeroByteUpstreamProbeCannotBecomeHealthyInEitherLane()
    {
        var mgr = new RouteManager();
        string unverified = mgr.AllBaseDomains[0];
        string verified = mgr.AllBaseDomains[1];

        mgr.RecordSuccess(2, true, unverified, latencyMs: 30, ttfbMs: 0, bytesIn: 0, bytesOut: 0);
        Assert.Equal(RouteState.Unknown, mgr.GetOrCreateRoute(unverified).State);
        Assert.False(mgr.GetOrCreateRoute(unverified).IsVerified);

        mgr.RecordSuccess(2, true, verified, latencyMs: 60, ttfbMs: 85, bytesIn: 128, bytesOut: 64);
        Assert.Equal(RouteState.Healthy, mgr.GetOrCreateRoute(verified).State);
        Assert.True(mgr.GetOrCreateRoute(verified).IsVerified);

        // A faster WebSocket handshake without a Telegram response must never
        // outrank an endpoint with verified relayed bytes in the same lane.
        Assert.Equal(verified, mgr.GetCandidates(2, isMedia: true).First().Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RouteManager_ProbeAfterFailureDoesNotReverifyHistoricalTraffic(bool isMedia)
    {
        var mgr = new RouteManager();
        string key = mgr.AllBaseDomains[0];
        mgr.RecordSuccess(2, isMedia, key, 40, 80, 128, 64);
        var route = mgr.GetOrCreateRoute(key);
        mgr.RecordFailure(2, isMedia, key, "DeadFront");
        long cooldown = route.CooldownUntilTick;
        int sessions = route.RelayedSessions;
        mgr.RecordSuccess(2, isMedia, key, 20, 0, 0, 0);
        Assert.False(route.IsVerified);
        Assert.Equal(RouteState.Cooldown, route.State);
        Assert.Equal(cooldown, route.CooldownUntilTick);
        Assert.Equal(sessions, route.RelayedSessions);
        Assert.Equal(1, route.ConsecutiveFailures);
        Assert.Equal(128L, route.TotalBytesIn);
        Assert.Equal(80L, route.TimeToFirstDataMs);
        mgr.RecordSuccess(2, isMedia, key, 40, 80, 128, 64);
        Assert.True(route.IsVerified);
        Assert.Equal(RouteState.Healthy, route.State);
    }

    [Fact]
    public void RouteManager_RespectsExternalCoolingPredicateAndPrefersVerifiedRoutes()
    {
        var mgr = new RouteManager();
        string cooledFront = mgr.AllBaseDomains[0];
        string verifiedFront = mgr.AllBaseDomains[1];

        mgr.RecordSuccess(2, true, verifiedFront, latencyMs: 55, ttfbMs: 90, bytesIn: 256, bytesOut: 128);

        var candidates = mgr.GetCandidates(
            dc: 2,
            isMedia: true,
            isRouteCooling: (dc, key, isMedia) => isMedia && key == cooledFront).ToList();

        Assert.Equal(verifiedFront, candidates[0].BaseDomain);
        int cooledIdx = candidates.FindIndex(c => c.BaseDomain == cooledFront);
        int directIdx = candidates.FindIndex(c => c.IsDirect);
        Assert.True(cooledIdx > directIdx, "Cooled front must be deferred behind active routes and direct fallback.");
    }

    [Fact]
    public void RouteManager_KeepsFailureAndVerificationScopedToDcAndLane()
    {
        var mgr = new RouteManager();
        string failedChatFront = mgr.AllBaseDomains[0];
        mgr.RecordFailure(2, false, failedChatFront, "DeadFront");

        var chatDc2 = mgr.GetCandidates(2, isMedia: false).Select(x => x.Key).ToList();
        var mediaDc2 = mgr.GetCandidates(2, isMedia: true).Select(x => x.Key).ToList();
        Assert.Equal(failedChatFront, chatDc2[^1]);
        Assert.True(mediaDc2.IndexOf(failedChatFront) < mediaDc2.IndexOf(RouteManager.DirectKey),
            "A CHAT failure must not cool the same endpoint in the MEDIA lane.");

        string verifiedMediaFront = mgr.AllBaseDomains[1];
        mgr.RecordSuccess(4, true, verifiedMediaFront, latencyMs: 40, ttfbMs: 80, bytesIn: 128, bytesOut: 64);
        Assert.Equal(verifiedMediaFront, mgr.GetCandidates(4, isMedia: true).First().Key);

        var chatDc4 = mgr.GetCandidates(4, isMedia: false).Select(x => x.Key).ToList();
        Assert.True(chatDc4.IndexOf(failedChatFront) < chatDc4.Count - 1,
            "A failure in DC2 must not demote the route in DC4.");
    }

    [Fact]
    public void RouteManager_ExhaustionIsScopedToObservedLaneAndDc()
    {
        var mgr = new RouteManager();
        foreach (var route in mgr.GetAllRoutes())
            mgr.RecordFailure(2, false, route.Key, "DeadFront");

        Assert.True(mgr.IsLaneExhausted(isMedia: false));
        Assert.False(mgr.IsLaneExhausted(isMedia: true));

        mgr.RecordSuccess(4, false, mgr.AllBaseDomains[0], latencyMs: 40, ttfbMs: 70, bytesIn: 0, bytesOut: 0);
        Assert.False(mgr.IsLaneExhausted(isMedia: false),
            "An untested DC must keep the aggregate lane status inconclusive.");
    }

    [Fact]
    public async Task TgWebSocket_SlowlorisUpgrade_TimesOutUnderSingleDeadline()
    {
        using var slowStream = new SlowOneByteStream();
        var (status, ok, error) = await TgWebSocket.ReadUpgradeResponseAsync(
            slowStream, "dGhlIHNhbXBsZSBub25jZQ==", TimeSpan.FromMilliseconds(220), CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(0, status);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task TgWebSocket_CloseAsync_CompletesQuicklyOnStalledWriteStream()
    {
        using var stalled = new SlowOneByteStream();
        using var ws = TgWebSocket.OverStream(stalled);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await ws.CloseAsync();
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"CloseAsync took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task TelegramProxyService_SilentHandshake_TimesOutAndReleasesConnectionSlot()
    {
        using var svc = new TelegramProxyService { HandshakeTimeoutMs = 200 };
        svc.Configure(19449, "0123456789abcdef0123456789abcdef");
        if (!svc.Start()) return;

        using (var silentClient = new System.Net.Sockets.TcpClient())
        {
            await silentClient.ConnectAsync("127.0.0.1", svc.Port);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (DateTime.UtcNow < deadline && svc.ActiveClientConnections > 0)
            {
                await Task.Delay(50);
            }
            Assert.Equal(0, svc.ActiveClientConnections);
        }
        svc.Stop();
    }

    [Fact]
    public async Task TelegramProxyService_StopClosesAndDrainsSilentClientConnections()
    {
        using var svc = new TelegramProxyService { HandshakeTimeoutMs = 30_000 };
        using var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        portProbe.Start();
        int port = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        svc.Configure(port, "0123456789abcdef0123456789abcdef");
        Assert.True(svc.Start());

        var clients = Enumerable.Range(0, 32).Select(_ => new System.Net.Sockets.TcpClient()).ToArray();
        try
        {
            await Task.WhenAll(clients.Select(c => c.ConnectAsync("127.0.0.1", svc.Port)));
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (DateTime.UtcNow < deadline && svc.ActiveClientConnections < clients.Length)
                await Task.Delay(20);
            Assert.Equal(clients.Length, svc.ActiveClientConnections);

            svc.Stop();
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (DateTime.UtcNow < deadline && svc.ActiveClientConnections != 0)
                await Task.Delay(20);

            Assert.Equal(0, svc.ActiveClientConnections);
        }
        finally
        {
            svc.Stop();
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task TelegramProxyService_ClientDisconnectCancelsPendingUpstreamSetup()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (System.Net.IPEndPoint)listener.LocalEndpoint;
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(endpoint.Address, endpoint.Port);
        using var accepted = await listener.AcceptTcpClientAsync();

        var connectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingConnect = TelegramProxyService.RunWhileClientConnectedAsync(
            accepted.Client,
            async token =>
            {
                connectStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return true;
            },
            CancellationToken.None);

        await connectStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await pendingConnect.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void TelegramProxyService_NetworkTransitionClearsFreshTrafficAndRouteHealth()
    {
        using var svc = new TelegramProxyService();
        string route = svc.Routes.AllBaseDomains[0];
        svc.RecordRelayedTraffic(2, isMedia: false, routeKey: route, bytesFromTelegram: 128);
        svc.Routes.RecordSuccess(2, false, route, latencyMs: 40, ttfbMs: 70, bytesIn: 128, bytesOut: 64);
        Assert.True(svc.HasFreshRelayedTraffic(isMedia: false));

        svc.InvalidateNetworkEvidence();

        Assert.False(svc.HasFreshRelayedTraffic(isMedia: false));
        Assert.Equal(RouteState.Unknown, svc.Routes.GetAllRoutes().Single(r => r.Key == route).State);
    }

    private sealed class SlowOneByteStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(80, cancellationToken);
            if (buffer.Length == 0) return 0;
            buffer.Span[0] = (byte)'H';
            return 1;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(10_000, cancellationToken);
        }
    }

    [Fact]
    public void RouteManager_LaneCooldown_IsolatesDcAndMediaLane()
    {
        var rm = new RouteManager();
        string domain = rm.AllBaseDomains[0];

        rm.RecordLaneFailure(domain, dc: 2, isMedia: true, isHttp429: true);
        Assert.True(rm.IsLaneCooling(domain, dc: 2, isMedia: true));
        Assert.False(rm.IsLaneCooling(domain, dc: 2, isMedia: false));
        Assert.False(rm.IsLaneCooling(domain, dc: 4, isMedia: true));

        rm.RecordLaneSuccess(domain, dc: 2, isMedia: true);
        Assert.False(rm.IsLaneCooling(domain, dc: 2, isMedia: true));
    }

    [Fact]
    public void TelegramDiagnosticsReport_ToSafeDiagnosticText_DistinguishesWs101FromResPqAndRedactsSecrets()
    {
        var report = new TelegramDiagnosticsReport
        {
            OverallOk = false,
            Summary = "Чаты работают, медиа недоступны",
            Steps =
            {
                new TelegramProbeStep
                {
                    TargetName = "CF Chat",
                    Dc = 2,
                    Lane = "chat",
                    DnsSource = "DoH",
                    AttemptedEndpoint = "kws2.example.com",
                    DnsOk = true,
                    TcpOk = true,
                    TlsOk = true,
                    WsStatus = 101,
                    WsOk = true,
                    MtProtoResPqOk = true,
                    LatencyMs = 42
                },
                new TelegramProbeStep
                {
                    TargetName = "CF Media",
                    Dc = 2,
                    Lane = "media",
                    DnsSource = "DoH",
                    AttemptedEndpoint = "kws2-1.example.com",
                    DnsOk = true,
                    TcpOk = true,
                    TlsOk = true,
                    WsStatus = 101,
                    WsOk = true,
                    MtProtoResPqOk = false
                }
            }
        };

        string text = report.ToSafeDiagnosticText();
        Assert.Contains("OK (WS 101 + resPQ confirmed, 42 ms)", text);
        Assert.Contains("MTProto FAIL (WS 101 OK, but no valid resPQ response in 5s)", text);
        Assert.DoesNotContain("dd", text);
    }

    [Fact]
    public void CfProxyBalancer_MarkBadDirectKey_IsIsolatedPerLane()
    {
        var balancer = new CfProxyBalancer();
        balancer.MarkBad(2, CfProxyBalancer.DirectKey, 300_000, isMedia: true);

        Assert.True(balancer.IsCooling(2, CfProxyBalancer.DirectKey, isMedia: true));
        Assert.False(balancer.IsCooling(2, CfProxyBalancer.DirectKey, isMedia: false));
    }

    [Fact]
    public void RecordRelayedTraffic_TracksBidirectionalBytesAndTtfbPerLane()
    {
        using var svc = new TelegramProxyService();
        svc.RecordRelayedTraffic(2, isMedia: true, "front-a", bytesFromTelegram: 0, bytesToTelegram: 4096);
        svc.RecordRelayedTraffic(2, isMedia: true, "front-a", bytesFromTelegram: 8192, bytesToTelegram: 0, ttfbMs: 145);

        Assert.True(svc.HasFreshRelayedTraffic(isMedia: true));
        Assert.False(svc.HasFreshRelayedTraffic(isMedia: false));

        var snapshots = svc.GetLaneTrafficSnapshots();
        var mediaSnap = Assert.Single(snapshots, s => s.IsMedia && s.Dc == 2);
        Assert.Equal(8192, mediaSnap.BytesFromTelegram);
        Assert.Equal(4096, mediaSnap.BytesToTelegram);
        Assert.Equal(145, mediaSnap.LastTtfbMs);
    }

    [Fact]
    public async Task TgWebSocket_RecvAsync_AssemblesFragmentedMediaWithInterleavedPing()
    {
        byte[] part1 = Encoding.ASCII.GetBytes("MEDIA_HEAD_");
        byte[] ping = Encoding.ASCII.GetBytes("hb");
        byte[] part2 = Encoding.ASCII.GetBytes("MEDIA_TAIL");

        using var stream = new DuplexMemoryStream();
        // Frame 1: Binary, FIN=0
        stream.EnqueueServerFrame(opcode: 0x2, fin: false, part1);
        // Frame 2: Ping, FIN=1 (control frame interleaved mid-message per RFC 6455)
        stream.EnqueueServerFrame(opcode: 0x9, fin: true, ping);
        // Frame 3: Continuation, FIN=1
        stream.EnqueueServerFrame(opcode: 0x0, fin: true, part2);

        using var ws = TgWebSocket.OverStream(stream);
        byte[]? assembled = await ws.RecvAsync(CancellationToken.None);

        Assert.NotNull(assembled);
        Assert.Equal("MEDIA_HEAD_MEDIA_TAIL", Encoding.ASCII.GetString(assembled!));
        Assert.Equal(1, ws.AssembledMessages);
        Assert.True(stream.WrittenBytes.Length > 0, "Expected Pong control frame reply to be written.");
    }

    private sealed class DuplexMemoryStream : Stream
    {
        private readonly MemoryStream _read = new();
        private readonly MemoryStream _write = new();
        public byte[] WrittenBytes => _write.ToArray();

        public void EnqueueServerFrame(byte opcode, bool fin, byte[] payload)
        {
            long pos = _read.Position;
            _read.Position = _read.Length;
            _read.WriteByte((byte)((fin ? 0x80 : 0x00) | (opcode & 0x0F)));
            _read.WriteByte((byte)payload.Length); // test payloads < 126 bytes, unmasked server->client
            _read.Write(payload, 0, payload.Length);
            _read.Position = pos;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _read.Length;
        public override long Position { get => _read.Position; set => _read.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => _write.Write(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

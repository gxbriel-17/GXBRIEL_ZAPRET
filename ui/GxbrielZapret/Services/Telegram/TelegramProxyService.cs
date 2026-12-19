using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using GxbrielZapret.Localization;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Services.Telegram;

public enum TelegramProxyHealthState
{
    Stopped,
    LocalListening,
    CheckingUpstream,
    BridgeVerified,
    Failed
}

/// <summary>
/// Built-in local Telegram MTProto → WebSocket proxy (native C# port of Flowseal/tg-ws-proxy, MIT).
/// Telegram Desktop connects to it as an MTProto proxy on 127.0.0.1; the service relays each
/// connection to Telegram's data centers over WebSocket-TLS via Cloudflare-fronted domains, which
/// survives IP-based throttling/blocking the packet-desync engine cannot fix on its own.
///
/// No admin rights are required (a loopback listener + outbound TLS), so unlike the winws2 engine
/// this can run and be validated from a normal user session.
/// </summary>
public sealed class TelegramProxyService : IDisposable
{
    public TelegramProxyHealthState HealthState { get; private set; } = TelegramProxyHealthState.Stopped;
    private const int MaxUpstreamAttempts = 6;

    // Attempts held back from the first upstream step so the fallback always gets a turn (the direct
    // path only ever has two hostnames to try, so two is enough to cover it fully).
    private const int FallbackAttempts = 2;

    // Idle-watchdog poll interval. We do NOT send a proactive WS keepalive ping: a WS control PING made
    // the Cloudflare/Telegram edge drop the MTProto-over-WS tunnel at ~30 s, so every connection
    // reconnected every 30 s (DoH+TCP+TLS+WS+MTProto re-handshake) — which tanked speed and cut media
    // mid-transfer. Telegram's own MTProto transport pings (~75 s) flow as data frames and keep the
    // tunnel warm. If nothing crosses in either direction for 6 min the bridge is torn down as a
    // backstop (frees a stuck half-open socket); the client reconnects on demand.
    private const int IdlePollMs = 30_000;
    private const int IdleTimeoutMs = 360_000;
    private const int MaxConcurrentConnections = 64;
    internal int HandshakeTimeoutMs { get; set; } = 5_000;
    private int _activeClientConnections;
    internal int ActiveClientConnections => Volatile.Read(ref _activeClientConnections);
    private readonly ConcurrentDictionary<TcpClient, byte> _activeClients = new();

    public static bool IsTelegramDesktopRunning()
    {
        try
        {
            // GetProcessesByName materializes disposable Process handles. The
            // status UI may call this repeatedly; release every handle immediately.
            var matches = System.Diagnostics.Process.GetProcessesByName("Telegram");
            try { return matches.Length > 0; }
            finally
            {
                foreach (var process in matches) process.Dispose();
            }
        }
        catch { return false; }
    }

    // If the client has sent its handshake but Telegram answers nothing within this window, the front
    // upgraded to WS 101 but doesn't actually relay — tear the bridge down so the caller can blacklist
    // the front and the client's retry rotates to another (instead of Telegram "подключение" forever).
    private const int FirstResponseMs = 10_000;

    // A front that RELAYED but whose connection the UPSTREAM drops faster than this (the client didn't
    // close it) is flaky on this network — rotate off it briefly so the retry lands elsewhere. A healthy
    // (e.g. home/desktop) connection lives far longer, so this never fires there → no harm to PC users.
    private const int FlakyDeathMs = 6_000;

    // A path that just failed to connect costs a full 8 s timeout per attempt, and Telegram opens many
    // connections — so bench it briefly instead of paying that on every one of them. Both windows are
    // preferences, never hard blocks: they heal on their own, and the pool falls back to the full list
    // if everything is cooling (see CfProxyBalancer.DomainsForDc).
    private const int DirectFailCooldownMs = 60_000; // direct DC IP (2 domains × 8 s = 16 s when blocked)
    private const int FrontFailCooldownMs = 30_000;  // a Cloudflare front that didn't open

    private enum BridgeOutcome { Ok, DeadFront, FlakyDeath }

    public string Host { get; } = "127.0.0.1";
    public int Port { get; private set; } = 1443;

    private byte[] _secret = TgProxyProto.RandomBytes(16);
    public string SecretHex => Convert.ToHexString(_secret).ToLowerInvariant();

    /// <summary>The tg:// deep link that configures Telegram Desktop's proxy in one click.</summary>
    public string ProxyLink => $"tg://proxy?server={Host}&port={Port}&secret=dd{SecretHex}";

    public bool IsRunning { get; private set; }

    /// <summary>Human-readable reason the last <see cref="Start"/> failed (e.g. the port is busy), or
    /// null on success. The UI shows it on the Telegram card while the proxy is off.</summary>
    public string? StartError { get; private set; }

    /// <summary>Raised for user-facing log lines (subscriber marshals to the UI thread).</summary>
    public event Action<string>? LogLine;

    public void RaiseLogLine(string line) => LogLine?.Invoke(line);

    /// <summary>Verbose journal, driven by the same switch as the engine's. Telegram Desktop keeps
    /// several connections open at once and re-opens them on every network hiccup, so a line per
    /// connection buries the events that actually mean something (a front that stopped relaying, a
    /// failure to connect). Off by default: only notable events are logged.</summary>
    public bool Verbose { get; set; }

    /// <summary>Per-connection chatter — emitted only while <see cref="Verbose"/> is on.</summary>
    private void LogDetail(string line)
    {
        if (Verbose) LogLine?.Invoke(line);
    }
    /// <summary>Raised when <see cref="IsRunning"/> flips.</summary>
    public event Action? StateChanged;

    private readonly CfProxyBalancer _balancer = new();
    private readonly RouteManager _routeManager = new();
    private readonly ConcurrentDictionary<string, TelegramLaneTrafficSnapshot> _laneTraffic = new(StringComparer.OrdinalIgnoreCase);
    public RouteManager Routes => _routeManager;

    internal sealed record TelegramLaneTrafficSnapshot(int Dc, bool IsMedia, string RouteKey,
        DateTime LastTrafficUtc, long BytesFromTelegram, long BytesToTelegram, long LastTtfbMs);

    internal IReadOnlyCollection<TelegramLaneTrafficSnapshot> GetLaneTrafficSnapshots() => _laneTraffic.Values.ToArray();

    internal bool HasFreshRelayedTraffic(bool isMedia, TimeSpan? maxAge = null)
    {
        var ttl = maxAge ?? TimeSpan.FromMinutes(15);
        var now = DateTime.UtcNow;
        return _laneTraffic.Values.Any(x => x.IsMedia == isMedia && x.BytesFromTelegram > 0 &&
            now - x.LastTrafficUtc >= TimeSpan.Zero && now - x.LastTrafficUtc < ttl);
    }

    internal void RecordRelayedTraffic(int dc, bool isMedia, string routeKey, long bytesFromTelegram,
        long bytesToTelegram = 0, long ttfbMs = 0)
    {
        if (bytesFromTelegram <= 0 && bytesToTelegram <= 0) return;
        string key = $"{dc}|{(isMedia ? 'm' : 'c')}";
        var now = DateTime.UtcNow;
        _laneTraffic.AddOrUpdate(key,
            _ => new TelegramLaneTrafficSnapshot(dc, isMedia, routeKey, now,
                Math.Max(0, bytesFromTelegram), Math.Max(0, bytesToTelegram), Math.Max(0, ttfbMs)),
            (_, old) => new TelegramLaneTrafficSnapshot(dc, isMedia, routeKey, now,
                old.BytesFromTelegram + Math.Max(0, bytesFromTelegram),
                old.BytesToTelegram + Math.Max(0, bytesToTelegram),
                ttfbMs > 0 ? ttfbMs : old.LastTtfbMs));
    }

    /// <summary>Invalidate evidence after an interface or sleep transition. Existing tunnels belong
    /// to the old network path, so close them and let Telegram Desktop reconnect against fresh routes.</summary>
    internal void InvalidateNetworkEvidence()
    {
        _laneTraffic.Clear();
        _routeManager.ResetRuntimeHealth();
        _balancer.ResetRuntimeHealth();
        foreach (var client in _activeClients.Keys)
        {
            try { client.Dispose(); } catch { /* ignore */ }
        }
        if (IsRunning)
        {
            HealthState = TelegramProxyHealthState.LocalListening;
            StateChanged?.Invoke();
        }
    }
    private readonly DohResolver _doh = new();
    private TcpListener? _listener;
#pragma warning disable CS0649
    private CancellationTokenSource? _cts;
#pragma warning restore CS0649
    private bool _loggedFirstSuccess; // log Loc.T("соединение установлено") once per session, not per connection
    private int _connSeq;             // per-connection number, so open/close lines can be paired by eye
    private int _loggedFragmentation; // 0 until the "edge fragments messages" note has been printed once
    private readonly ConcurrentDictionary<int, byte> _loggedOddDc = new(); // raw DC indexes already reported

    /// <summary>Which lane a connection belongs to, for the journal. Telegram opens file transfers on
    /// their own connections, and they behave nothing like the chat one — reading the journal without
    /// knowing which is which is what made "всё работает, но медиа не грузится" so hard to place.</summary>
    private static string LaneName(bool isMedia) => isMedia ? Loc.T("медиа") : Loc.T("переписка");

    private static string HumanBytes(long n) =>
        n >= 1024L * 1024 ? Loc.T("{0:0.0} МБ", n / 1024.0 / 1024.0)
        : n >= 1024 ? Loc.T("{0:0} КБ", n / 1024.0)
        : Loc.T("{0} Б", n);

    /// <summary>Average rate over the connection's life — the number every existing check was missing.
    /// Blank for a connection too short or too idle to say anything meaningful.</summary>
    private static string HumanRate(long bytes, long ms) =>
        bytes <= 0 || ms < 250 ? "" : Loc.T(", {0}/с", HumanBytes((long)(bytes * 1000.0 / ms)));

    /// <summary>Apply persisted port/secret before starting. A blank/invalid secret keeps the
    /// current random one; supply the persisted value so the tg:// link stays stable across runs.</summary>
    public void Configure(int port, string? secretHex)
    {
        if (port is > 0 and <= 65535)
        {
            Port = port;
            IsReconfigureRequired = false;
        }
        if (!string.IsNullOrWhiteSpace(secretHex) && secretHex.Length == 32)
        {
            try { _secret = Convert.FromHexString(secretHex); }
            catch { /* keep existing */ }
        }
    }

    /// <summary>
    /// True if the local port was changed due to a conflict with another process and Telegram client needs reconfiguring.
    /// </summary>
    public bool IsReconfigureRequired { get; set; }

    public bool Start()
    {
        if (IsRunning) return true;
        StartError = null;
        IsReconfigureRequired = false;
        InvalidateNetworkEvidence();

        int requestedPort = Port;
        int chosenPort = Port;
        TcpListener? listener = null;
        Exception? lastEx = null;

        // 1. Always attempt the requested/saved port first with address reuse & retry
        for (int retry = 0; retry < 3; retry++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, requestedPort);
                l.ExclusiveAddressUse = false;
                l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                l.Start();
                listener = l;
                chosenPort = requestedPort;
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                lastEx = ex;
                listener = null;
                Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                lastEx = ex;
                listener = null;
                break;
            }
        }

        // 2. If saved port was occupied by another process, find next free local port without killing the other process
        if (listener == null)
        {
            for (int i = 1; i <= 50; i++)
            {
                int tryPort = requestedPort + i;
                if (tryPort > 65535) tryPort = 1444 + (i - 1);
                if (tryPort == requestedPort) continue;

                try
                {
                    listener = new TcpListener(IPAddress.Loopback, tryPort);
                    listener.Start();
                    chosenPort = tryPort;
                    break;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    lastEx = ex;
                    listener = null;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    listener = null;
                    break;
                }
            }
        }

        if (listener == null)
        {
            StartError = Loc.T("Не удалось запустить прокси на порту {0} (все порты заняты). Ошибка: {1}", requestedPort, lastEx?.Message ?? "unknown");
            LogLine?.Invoke($"[tg-proxy] {StartError}");
            StateChanged?.Invoke();
            return false;
        }

        bool portChanged = (chosenPort != requestedPort);
        Port = chosenPort;
        if (portChanged)
        {
            IsReconfigureRequired = true;
            LogLine?.Invoke(Loc.T("[tg-proxy] сохранённый порт {0} занят другим процессом, выбран свободный порт {1}. Требуется обновить Telegram.", requestedPort, chosenPort));
        }

        _listener = listener;
        IsRunning = true;
        HealthState = TelegramProxyHealthState.LocalListening;
        _cts = new CancellationTokenSource();
        _loggedFirstSuccess = false;

        LogLine?.Invoke(Loc.T("[tg-proxy] запущен на {0}:{1}", Host, Port));
        StateChanged?.Invoke();

        _ = AcceptLoopAsync(_listener, _cts.Token);
        return true;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        HealthState = TelegramProxyHealthState.Stopped;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _cts?.Dispose(); } catch { /* ignore */ }
        _cts = null;
        try { _listener?.Stop(); } catch { /* ignore */ }
        _listener = null;
        // Cancellation does not reliably interrupt every pending NetworkStream read on every Windows
        // runtime. Close owned loopback sockets as well so silent/half-open clients drain immediately.
        foreach (var client in _activeClients.Keys)
        {
            try { client.Dispose(); } catch { /* ignore */ }
        }
        LogLine?.Invoke(Loc.T("[tg-proxy] остановлен"));
        StateChanged?.Invoke();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }

            if (Interlocked.Increment(ref _activeClientConnections) > MaxConcurrentConnections)
            {
                Interlocked.Decrement(ref _activeClientConnections);
                try { client.Dispose(); } catch { }
                continue;
            }

            if (ct.IsCancellationRequested || !IsRunning)
            {
                client.Dispose();
                Interlocked.Decrement(ref _activeClientConnections);
                break;
            }

            _activeClients.TryAdd(client, 0);
            // Stop can race with the accept that just completed. Recheck after registration; Stop
            // disposes every registered socket, while this handler owns the matching slot release.
            if (ct.IsCancellationRequested || !IsRunning)
                try { client.Dispose(); } catch { /* ignore */ }

            _ = HandleClientWithAccountingAsync(client, ct);
        }
    }

    private async Task HandleClientWithAccountingAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            await HandleClientAsync(client, ct);
        }
        finally
        {
            _activeClients.TryRemove(client, out _);
            Interlocked.Decrement(ref _activeClientConnections);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        CryptoCtx? ctx = null;
        TgWebSocket? ws = null;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();

            byte[] handshake;
            using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hsCts.CancelAfter(HandshakeTimeoutMs);
                handshake = await ReadExactAsync(stream, TgProxyProto.HandshakeLen, hsCts.Token);
            }
            var decoded = TgProxyProto.TryHandshake(handshake, _secret);
            if (decoded is null)
            {
                LogLine?.Invoke(Loc.T("[tg-proxy] Подключение отклонено: неверный MTProto секрет или устаревший порт в Telegram. Нажмите «Открыть в Telegram» для автонастройки."));
                return; // wrong secret / not an MTProto client
            }

            var (dc, isMedia, protoTag, prekeyIv) = decoded.Value;

            // Telegram Desktop marks the TEST network by adding 10000 to the DC index. We only ever
            // reach the production edge, so such a connection can never authenticate — and routed into
            // production DC2 by the NormalizeDc fallback it just hangs as an eternal "подключение" with
            // nothing in the journal. Say what happened and drop it.
            if (TgProxyProto.IsTestDc(dc))
            {
                LogLine?.Invoke(Loc.T("[tg-proxy] клиент просит тестовый дата-центр (DC{0} ", dc - TgProxyProto.TestDcOffset)
                              + Loc.T("тестовой сети Telegram) — прокси работает только с обычным Telegram. "
                              + "Отключите тестовый режим в клиенте."));
                return;
            }

            int dcIdx = isMedia ? -dc : dc;
            uint protoInt = TgProxyProto.ProtoInt(protoTag);

            // The relay init keeps the client's RAW index (that is what Telegram routes on); everything
            // local — upstream selection, blacklist keying and the log — uses the real DC. See NormalizeDc.
            int dcKey = TgProxyProto.NormalizeDc(dc);

            // A DC the proxy has no WebSocket hostname for (a CDN node, say) is routed to DC2 while the
            // relay init still carries the raw index — the two disagree, and whatever the client wanted
            // from that node never arrives, while everything else looks perfect. Rare, but until now
            // completely invisible: the journal printed the normalised DC and hid the mismatch. Say it
            // once per distinct index so a burst of file connections can't flood the log.
            if (dcKey != dc && _loggedOddDc.TryAdd(dc, 0))
                LogLine?.Invoke(Loc.T("[tg-proxy] клиент просит DC{0} — такого узла у прокси нет, веду на DC{1}; "
                                    + "файлы именно с этого узла могут не загрузиться", dc, dcKey));

            byte[] relayInit = TgProxyProto.GenerateRelayInit(protoTag, dcIdx);
            ctx = TgProxyProto.BuildCryptoCtx(prekeyIv, _secret, relayInit);

            var up = await RunWhileClientConnectedAsync(
                client.Client,
                connectCt => ConnectUpstreamAsync(dcKey, isMedia, connectCt),
                ct);
            if (up is null)
                return; // ConnectUpstreamAsync already logged the specific cause (DNS/TCP/TLS/upgrade)
            ws = up.Value.Ws;

            var splitter = new MsgSplitter(relayInit, protoInt);
            await ws.SendAsync(relayInit, ct);

            // Number every bridge and log both ends of its life, so the journal can be read as pairs
            // instead of a wall of identical "DC2" lines (see BridgeAsync's closing note).
            int id = Interlocked.Increment(ref _connSeq);
            LogDetail(Loc.T("[tg-proxy] #{0} DC{1} {2}: открыто через {3}",
                id, dcKey, LaneName(isMedia), up.Value.FrontId ?? Loc.T("прямой IP")));

            string routeKey = up.Value.FrontId ?? RouteManager.DirectKey;
            var outcome = await BridgeAsync(stream, ws, ctx, splitter, dcKey, id, isMedia, routeKey, up.Value.ConnectLatencyMs, ct);
            if (up.Value.FrontId is { } frontId)
            {
                if (outcome == BridgeOutcome.DeadFront)
                {
                    _routeManager.RecordFailure(dcKey, isMedia, frontId, "DeadFront");
                    _balancer.MarkBad(dcKey, frontId, isMedia: isMedia);
                    _loggedFirstSuccess = false; // let the next working path re-announce success
                    if (!_routeManager.GetAllRoutes().Any(r => r.IsVerified && r.State == RouteState.Healthy) &&
                        HealthState == TelegramProxyHealthState.BridgeVerified)
                    {
                        HealthState = TelegramProxyHealthState.LocalListening;
                        StateChanged?.Invoke();
                    }
                    LogLine?.Invoke(Loc.T("[tg-proxy] DC{0}: {1} не доводит трафик до Telegram — исключаю на время", dcKey, frontId));
                }
                else if (outcome == BridgeOutcome.FlakyDeath)
                {
                    // Relayed but the upstream killed it almost instantly (mobile TSPU/CF) — rotate off it
                    // briefly so the client's retry lands on a different front instead of churning here.
                    _routeManager.RecordFailure(dcKey, isMedia, frontId, "FlakyDeath");
                    _balancer.MarkBad(dcKey, frontId, 30_000, isMedia);
                    _loggedFirstSuccess = false;
                    LogLine?.Invoke(Loc.T("[tg-proxy] DC{0}: {1} рвёт соединение сразу — пробую другой фронт", dcKey, frontId));
                }
                else if (outcome == BridgeOutcome.Ok && ws.BytesIn > 0 && ws.BytesOut > 0)
                {
                    _routeManager.RecordSuccess(dcKey, isMedia, frontId, 0, 0, ws.BytesIn, ws.BytesOut);
                }
            }
            else
            {
                if (outcome == BridgeOutcome.Ok && ws.BytesIn > 0 && ws.BytesOut > 0)
                {
                    _routeManager.RecordSuccess(dcKey, isMedia, RouteManager.DirectKey, 0, 0, ws.BytesIn, ws.BytesOut);
                }
                else if (outcome != BridgeOutcome.Ok)
                {
                    _routeManager.RecordFailure(dcKey, isMedia, RouteManager.DirectKey, outcome.ToString());
                    _balancer.MarkBad(dcKey, CfProxyBalancer.DirectKey, outcome == BridgeOutcome.FlakyDeath ? 30_000 : 120_000, isMedia);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (EndOfStreamException) { /* client disconnected */ }
        catch (IOException) { /* connection reset */ }
        catch (Exception ex) { LogLine?.Invoke(Loc.T("[tg-proxy] ошибка соединения: {0}", ex.Message)); }
        finally
        {
            if (ws is not null) { try { await ws.CloseAsync(); } catch { /* ignore */ } }
            ctx?.Dispose();
            try { client.Dispose(); } catch { /* ignore */ }
        }
    }

    /// <summary>Open the upstream over the direct DC IP or a Cloudflare-fronted domain (resolved via DoH,
    /// OS resolver second). Logs the first successful path once, and a human-readable cause on total
    /// failure so a blocked user sees whether it's DNS, IP or TLS.</summary>
    internal static async Task<T> RunWhileClientConnectedAsync<T>(
        Socket clientSocket,
        Func<CancellationToken, Task<T>> connectAsync,
        CancellationToken serviceToken)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(serviceToken);
        using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(serviceToken);
        var disconnectMonitor = CancelWhenClientDisconnectsAsync(clientSocket, connectCts, monitorCts.Token);
        try
        {
            return await connectAsync(connectCts.Token).ConfigureAwait(false);
        }
        finally
        {
            connectCts.Cancel();
            monitorCts.Cancel();
            await disconnectMonitor.ConfigureAwait(false);
        }
    }

    private static async Task CancelWhenClientDisconnectsAsync(
        Socket clientSocket,
        CancellationTokenSource connectCts,
        CancellationToken serviceToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(serviceToken).ConfigureAwait(false))
            {
                if (!clientSocket.Poll(0, SelectMode.SelectRead) || clientSocket.Available > 0)
                    continue;

                connectCts.Cancel();
                return;
            }
        }
        catch (OperationCanceledException) when (serviceToken.IsCancellationRequested)
        {
            // Service shutdown already cancels the shared connection token.
        }
        catch (SocketException)
        {
            connectCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            connectCts.Cancel();
        }
    }

    private async Task<(TgWebSocket Ws, string? FrontId, long ConnectLatencyMs)?> ConnectUpstreamAsync(int dc, bool isMedia, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(8);
        int attempts = 0;
        var fails = new List<string>();
        var candidates = _routeManager.GetCandidates(dc, isMedia, _balancer.IsCooling).ToList();

        // Preserve RouteManager ordering: CHAT starts with direct, while MEDIA prefers CF fronts.
        // Only adjacent CF candidates are probed in parallel so a direct fallback is never pulled ahead.
        const int ParallelFrontBatch = 2;
        int idx = 0;
        while (idx < candidates.Count && attempts < MaxUpstreamAttempts)
        {
            ct.ThrowIfCancellationRequested();
            var route = candidates[idx];

            if (route.IsDirect)
            {
                idx++;
                if (!TgProxyProto.DcRedirects.TryGetValue(dc, out string? ip)) continue;
                var ticket = _balancer.TryBeginDirect(dc);
                if (ticket == DirectTicket.Skip) continue;

                try
                {
                    int failsBefore = fails.Count;
                    foreach (string domain in TgProxyProto.WsDomains(dc, isMedia))
                    {
                        if (attempts >= MaxUpstreamAttempts) break;
                        attempts++;
                        long start = Environment.TickCount64;
                        var directTimeout = TimeSpan.FromMilliseconds(1500);
                        var r = await TgWebSocket.ConnectAsync(ip, domain, directTimeout, sni: domain, ct: ct);
                        long lat = Environment.TickCount64 - start;
                        if (r.Ok)
                        {
                            _balancer.EndDirect(dc, ticket, ok: true);
                            return LogSuccess(dc, $"{ip} ({domain})", r.Ws!, null, lat);
                        }
                        fails.Add($"{domain}: {StageText(r)}");
                        if (r.Stage == WsStage.Tcp) break; // Direct IP is blocked on TCP — skip remaining domain attempts on this IP
                    }
                    if (fails.Count > failsBefore)
                    {
                        _balancer.MarkBad(dc, CfProxyBalancer.DirectKey, 300_000, isMedia); // 5 min cooldown for blocked direct IP (lane-isolated)
                        _routeManager.RecordFailure(dc, isMedia, route.Key, "DirectFail");
                    }
                    _balancer.EndDirect(dc, ticket, ok: false);
                }
                catch
                {
                    _balancer.EndDirect(dc, ticket, ok: false);
                    throw;
                }
                continue;
            }

            var batch = new List<RouteItem>(ParallelFrontBatch);
            while (idx < candidates.Count &&
                   batch.Count < ParallelFrontBatch &&
                   attempts + batch.Count < MaxUpstreamAttempts &&
                   !candidates[idx].IsDirect)
            {
                batch.Add(candidates[idx]);
                idx++;
            }

            if (batch.Count == 0) continue;
            attempts += batch.Count;

            var batchResult = await BoundedProbeBatch.RunAsync(
                batch,
                (route, probeCt) => ProbeFrontCandidateAsync(route, dc, timeout, probeCt),
                outcome => outcome.Ws is not null,
                outcome => outcome.Ws?.Dispose(),
                ct);

            foreach (var outcome in batchResult.Failures)
            {
                if (outcome.DnsFailed)
                {
                    _balancer.MarkBad(dc, outcome.Route.BaseDomain, FrontFailCooldownMs, isMedia);
                    _routeManager.RecordFailure(dc, isMedia, outcome.Route.Key, "DnsFail");
                }
                else
                {
                    bool is429 = outcome.HttpStatus == 429;
                    _balancer.MarkBad(dc, outcome.Route.BaseDomain, is429 ? 45_000 : FrontFailCooldownMs, isMedia);
                    _routeManager.RecordFailure(dc, isMedia, outcome.Route.Key, is429 ? "Http429" : "FrontFail", outcome.HttpStatus);
                }
                if (outcome.FailureText is not null) fails.Add(outcome.FailureText);
            }

            if (batchResult.Winner is { Ws: not null } winner)
                return LogSuccess(dc, winner.Via!, winner.Ws, winner.Route.BaseDomain, winner.LatencyMs);
        }

        string summary = fails.Count == 0 ? Loc.T("нет доступных адресов") : string.Join("; ", fails.Take(4));
        LogLine?.Invoke(Loc.T("[tg-proxy] DC{0}: не удалось подключиться к Telegram — {1}", dc, summary));
        return null;
    }

    private sealed record FrontProbeOutcome(
        RouteItem Route,
        TgWebSocket? Ws,
        string? Via,
        long LatencyMs,
        bool DnsFailed,
        int HttpStatus,
        string? FailureText);

    private async Task<FrontProbeOutcome> ProbeFrontCandidateAsync(RouteItem route, int dc, TimeSpan timeout, CancellationToken ct)
    {
        string domain = $"kws{dc}.{route.BaseDomain}";
        string host, via;
        try
        {
            string[] dohIps = await _doh.ResolveAsync(domain, ct);
            if (dohIps.Length > 0)
            {
                host = dohIps[0];
                via = $"DoH {host}";
            }
            else
            {
                string? osIp = await TryOsResolveAsync(domain, ct);
                if (osIp is null)
                    return new FrontProbeOutcome(route, null, null, 0, true, 0, Loc.T("{0}: DNS не резолвится", domain));
                host = osIp;
                via = $"DNS {host}";
            }

            long start = Environment.TickCount64;
            var r = await TgWebSocket.ConnectAsync(host, domain, timeout, sni: domain, ct: ct);
            long lat = Environment.TickCount64 - start;
            if (r.Ok)
                return new FrontProbeOutcome(route, r.Ws, $"{domain} ({via})", lat, false, r.Status, null);

            return new FrontProbeOutcome(route, null, $"{domain} ({via})", lat, false, r.Status, $"{domain} ({via}): {StageText(r)}");
        }
        catch (OperationCanceledException)
        {
            return new FrontProbeOutcome(route, null, null, 0, false, 0, null);
        }
    }

    private (TgWebSocket Ws, string? FrontId, long ConnectLatencyMs) LogSuccess(int dc, string via, TgWebSocket ws, string? frontId, long connectLatencyMs)
    {
        if (!_loggedFirstSuccess)
        {
            _loggedFirstSuccess = true;
            // Only the WS channel is open here (101) — NOT proof Telegram's traffic flows. The bridge
            // logs "поток пошёл" on the first real answer, or the front is blacklisted as not-relaying.
            LogLine?.Invoke(Loc.T("[tg-proxy] канал до Telegram открыт (DC{0} через {1}) — проверяю поток", dc, via));
        }
        return (ws, frontId, connectLatencyMs);
    }

    private static string StageText(WsResult r) => r.Stage switch
    {
        WsStage.Tcp => Loc.T("TCP не открылся (таймаут / блок IP)"),
        WsStage.Tls => Loc.T("TLS оборван (DPI по SNI?)"),
        WsStage.TlsCert => Loc.T("TLS сертификат не прошёл проверку: {0}", r.ErrorMessage ?? "недействительный сертификат"),
        WsStage.Upgrade => r.ErrorMessage != null
            ? Loc.T("WebSocket Upgrade ошибка: {0}", r.ErrorMessage)
            : Loc.T("WebSocket-ответ {0}, не 101", r.Status),
        _ => Loc.T("ошибка: {0}", r.ErrorMessage ?? "неизвестно"),
    };

    private static async Task<string?> TryOsResolveAsync(string host, CancellationToken ct)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct);
            foreach (var a in addrs)
                if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
            return addrs.Length > 0 ? addrs[0].ToString() : null;
        }
        catch { return null; }
    }

    /// <summary>Probe the upstream paths to Telegram (DoH, system DNS, direct IP, Cloudflare fronts) and
    /// report where it breaks — for a user whose proxy "pings but won't connect". Logs each step and
    /// returns a short verdict for the card. Needs no admin and is independent of the local listener.</summary>
    public async Task<string> SelfTestAsync(CancellationToken ct = default)
    {
        var report = await DetailedDiagnosticCheckAsync(ct);
        return report.Summary;
    }

    /// <summary>Full structured diagnostics of Telegram network connectivity across all layers:
    /// DNS (DoH/OS) -> TCP -> TLS -> WebSocket Upgrade (101 + accept) -> MTProto resPQ.
    /// Safe to log or send to developers (no secrets, tokens or personal info).</summary>
    public async Task<TelegramDiagnosticsReport> DetailedDiagnosticCheckAsync(CancellationToken ct = default)
    {
        LogLine?.Invoke(Loc.T("[tg-proxy] ── проверка апстримов Telegram (DNS, прямой IP, Cloudflare-фронты) ──"));
        var timeout = TimeSpan.FromSeconds(5);
        var report = new TelegramDiagnosticsReport();
        int okCount = 0;
        int failCount = 0;

        // 1. Check DoH
        try
        {
            string[] ips = await _doh.ResolveAsync("web.telegram.org", ct);
            if (ips.Length > 0)
            {
                LogLine?.Invoke(Loc.T("[tg-proxy] DoH: web.telegram.org -> {0} (OK)", ips[0]));
            }
            else
            {
                LogLine?.Invoke(Loc.T("[tg-proxy] DoH: нет ответа, проверка через системный DNS"));
            }
        }
        catch (Exception ex)
        {
            LogLine?.Invoke(Loc.T("[tg-proxy] DoH ошибка: {0}", ex.Message));
        }

        // 2. Check Direct DC IP (DC2 / DC4)
        foreach (var (dc, ip) in TgProxyProto.DcRedirects)
        {
            var step = new TelegramProbeStep
            {
                TargetName = $"Direct DC{dc}",
                Dc = dc,
                Lane = "chat",
                DnsSource = "Direct IP",
                AttemptedEndpoint = $"{ip}:443"
            };
            report.Steps.Add(step);

            string domain = $"kws{dc}.web.telegram.org";
            long start = Environment.TickCount64;
            var r = await TgWebSocket.ConnectAsync(ip, domain, timeout, sni: domain, ct: ct);
            step.LatencyMs = Environment.TickCount64 - start;

            if (r.Ok)
            {
                step.TcpOk = true;
                step.TlsOk = true;
                step.WsOk = true;
                step.WsStatus = r.Status;

                bool relayOk = await TgProxyProto.ProbeRelayAsync(r.Ws!, dc, ct);
                step.MtProtoResPqOk = relayOk;
                if (relayOk)
                {
                    okCount++;
                    step.OutcomeSummary = "OK (WS 101 + MTProto resPQ)";
                    LogLine?.Invoke(Loc.T("[tg-proxy] Прямой IP DC{0} ({1}): WebSocket 101 + MTProto OK", dc, ip));
                }
                else
                {
                    failCount++;
                    step.OutcomeSummary = "WS 101 OK, но Telegram не ответил resPQ";
                    LogLine?.Invoke(Loc.T("[tg-proxy] Прямой IP DC{0} ({1}): WebSocket открылся, но Telegram не ответил", dc, ip));
                }
                await r.Ws!.CloseAsync();
            }
            else
            {
                failCount++;
                step.WsStatus = r.Status;
                step.WsError = r.ErrorMessage;
                switch (r.Stage)
                {
                    case WsStage.Tcp:
                        step.TcpOk = false;
                        step.OutcomeSummary = "TCP Timeout/Blocked";
                        break;
                    case WsStage.Tls:
                        step.TcpOk = true;
                        step.TlsOk = false;
                        step.TlsError = r.ErrorMessage ?? "TLS handshake failed";
                        step.OutcomeSummary = "TLS handshake failed";
                        break;
                    case WsStage.TlsCert:
                        step.TcpOk = true;
                        step.TlsOk = false;
                        step.TlsError = r.ErrorMessage ?? "Invalid certificate";
                        step.OutcomeSummary = "TLS Certificate invalid";
                        break;
                    case WsStage.Upgrade:
                        step.TcpOk = true;
                        step.TlsOk = true;
                        step.WsOk = false;
                        step.OutcomeSummary = $"WebSocket Upgrade failed ({r.Status})";
                        break;
                }
                LogLine?.Invoke(Loc.T("[tg-proxy] Прямой IP DC{0} ({1}): {2}", dc, ip, StageText(r)));
            }
        }

        // 3. Check sample of CF Fronts
        var fronts = _balancer.DomainsForDc(2, isMedia: false).Take(2).ToList();
        foreach (var baseDomain in fronts)
        {
            string domain = $"kws2.{baseDomain}";
            var step = new TelegramProbeStep
            {
                TargetName = $"CF Front ({baseDomain})",
                Dc = 2,
                Lane = "chat",
                AttemptedEndpoint = domain
            };
            report.Steps.Add(step);

            string[] dohIps = await _doh.ResolveAsync(domain, ct);
            string host;
            if (dohIps.Length > 0)
            {
                host = dohIps[0];
                step.DnsSource = "DoH";
                step.AttemptedEndpoint = $"{host}:443 ({domain})";
            }
            else
            {
                string? osIp = await TryOsResolveAsync(domain, ct);
                if (string.IsNullOrEmpty(osIp))
                {
                    failCount++;
                    step.DnsOk = false;
                    step.DnsError = "Domain not resolved";
                    step.OutcomeSummary = "DNS lookup failed";
                    LogLine?.Invoke(Loc.T("[tg-proxy] Фронт {0}: DNS не резолвится", domain));
                    continue;
                }
                host = osIp;
                step.DnsSource = "OS DNS";
                step.AttemptedEndpoint = $"{host}:443 ({domain})";
            }

            long start = Environment.TickCount64;
            var r = await TgWebSocket.ConnectAsync(host, domain, timeout, sni: domain, ct: ct);
            step.LatencyMs = Environment.TickCount64 - start;

            if (r.Ok)
            {
                step.TcpOk = true;
                step.TlsOk = true;
                step.WsOk = true;
                step.WsStatus = r.Status;

                bool relayOk = await TgProxyProto.ProbeRelayAsync(r.Ws!, 2, ct);
                step.MtProtoResPqOk = relayOk;
                if (relayOk)
                {
                    okCount++;
                    step.OutcomeSummary = "OK (WS 101 + MTProto resPQ)";
                    LogLine?.Invoke(Loc.T("[tg-proxy] Фронт {0} ({1}): WebSocket 101 + MTProto OK", domain, host));
                }
                else
                {
                    failCount++;
                    _routeManager.RecordFailure(2, false, baseDomain, "DeadFront");
                    _balancer.MarkBad(2, baseDomain, isMedia: false);
                    step.OutcomeSummary = "WS 101 OK, но Telegram не ответил resPQ";
                    LogLine?.Invoke(Loc.T("[tg-proxy] Фронт {0} ({1}): WebSocket открылся, но Telegram не ответил", domain, host));
                }
                await r.Ws!.CloseAsync();
            }
            else
            {
                failCount++;
                step.WsStatus = r.Status;
                step.WsError = r.ErrorMessage;
                switch (r.Stage)
                {
                    case WsStage.Tcp:
                        step.TcpOk = false;
                        step.OutcomeSummary = "TCP Timeout/Blocked";
                        break;
                    case WsStage.Tls:
                        step.TcpOk = true;
                        step.TlsOk = false;
                        step.TlsError = r.ErrorMessage ?? "TLS handshake failed";
                        step.OutcomeSummary = "TLS handshake failed";
                        break;
                    case WsStage.TlsCert:
                        step.TcpOk = true;
                        step.TlsOk = false;
                        step.TlsError = r.ErrorMessage ?? "Invalid certificate";
                        step.OutcomeSummary = "TLS Certificate invalid";
                        break;
                    case WsStage.Upgrade:
                        step.TcpOk = true;
                        step.TlsOk = true;
                        step.WsOk = false;
                        step.OutcomeSummary = $"WebSocket Upgrade failed ({r.Status})";
                        break;
                }
                LogLine?.Invoke(Loc.T("[tg-proxy] Фронт {0} ({1}): {2}", domain, host, StageText(r)));
            }
        }

        // If local proxy is running, also run bridge self-test
        if (IsRunning)
        {
            string chatVerdict = await BridgeSelfTestAsync(2, ct);
            bool chatOk = chatVerdict.Contains("МОСТ OK", StringComparison.OrdinalIgnoreCase);
            report.Steps.Add(new TelegramProbeStep
            {
                TargetName = "Local Loopback Bridge",
                Dc = 2,
                Lane = "chat",
                DnsSource = "Loopback",
                AttemptedEndpoint = $"127.0.0.1:{Port}",
                TcpOk = true,
                TlsOk = true,
                WsOk = true,
                MtProtoResPqOk = chatOk,
                OutcomeSummary = chatVerdict
            });

            if (!chatOk)
            {
                report.OverallOk = false;
                report.Summary = chatVerdict;
                return report;
            }

            string mediaVerdict = await BridgeSelfTestAsync(-2, ct);
            bool mediaOk = mediaVerdict.Contains("МОСТ OK", StringComparison.OrdinalIgnoreCase);
            report.Steps.Add(new TelegramProbeStep
            {
                TargetName = "Local Loopback Bridge",
                Dc = -2,
                Lane = "media",
                DnsSource = "Loopback",
                AttemptedEndpoint = $"127.0.0.1:{Port}",
                TcpOk = true,
                TlsOk = true,
                WsOk = true,
                MtProtoResPqOk = mediaOk,
                OutcomeSummary = mediaVerdict
            });

            report.OverallOk = chatOk && mediaOk;
            report.Summary = mediaOk
                ? Loc.T("{0}; медиа тоже OK", chatVerdict)
                : Loc.T("{0}; медиа: {1}", chatVerdict, mediaVerdict);
            return report;
        }

        report.OverallOk = okCount > 0;
        report.Summary = okCount > 0
            ? Loc.T("Проверка завершена: {0} узлов доступно, {1} заблокировано. Прокси готов к работе.", okCount, failCount)
            : Loc.T("Все проверенные узлы недоступны ({0} ошибок). Проверьте интернет-соединение или настройки DPI.", failCount);
        return report;
    }

    /// <summary>Bidirectional relay with re-encryption: client bytes are decrypted with the client
    /// cipher, re-encrypted with the Telegram cipher and split into per-packet WS frames; Telegram
    /// frames make the reverse trip.</summary>
    /// <summary>Drive the REAL bridge from a loopback client: connect to our own listener as a Telegram
    /// client (secure/dd, like the desktop app), send req_pq through the bridge and check that Telegram's
    /// resPQ survives the round-trip DECODABLE — i.e. the re-encryption + splitter are correct. This is
    /// the piece the front self-test skips, and it's testable non-elevated. Returns a short verdict.</summary>
    /// <param name="dcIdx">DC index to announce, exactly as a client would: positive for the chat lane,
    /// NEGATIVE for the media one. The two now take different upstreams by default, so a chat-only
    /// self-test no longer exercises the path file transfers actually use.</param>
    public async Task<string> BridgeSelfTestAsync(int dcIdx = 2, CancellationToken ct = default) =>
        (await ProbeBridgeAsync(dcIdx, ct)).Detail;

    public sealed record BridgeProbeResult(bool Passed, string Detail, long ElapsedMs);

    public async Task<BridgeProbeResult> ProbeBridgeAsync(int dcIdx, CancellationToken ct = default)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        if (!IsRunning) return new(false, Loc.T("тест моста: прокси не запущен"), timer.ElapsedMilliseconds);
        LogLine?.Invoke(Loc.T("[tg-proxy] ── тест моста, полоса «{0}» (loopback-клиент через реальный мост) ──",
            LaneName(dcIdx < 0)));
        using var cli = new TcpClient { NoDelay = true };
        try
        {
            await cli.ConnectAsync(Host, Port, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
            var ns = cli.GetStream();

            byte[] protoTag = TgProxyProto.ProtoTagSecure; // match the real "dd" desktop client
            byte[] init = TgProxyProto.GenerateClientInit(protoTag, dcIdx, _secret);
            byte[] prekeyIv = init[8..56];
            byte[] rev = (byte[])prekeyIv.Clone();
            Array.Reverse(rev);
            using var send = new AesCtr(TgProxyProto.DeriveKey(prekeyIv[..32], _secret), prekeyIv[32..]);
            using var recv = new AesCtr(TgProxyProto.DeriveKey(rev[..32], _secret), rev[32..]);
            send.Update(new byte[64]); // fast-forward past the init (mirrors the proxy's CltDec)

            await ns.WriteAsync(init, ct);

            // req_pq_multi, intermediate/secure framing: [len:4 LE][auth_key_id:0][msg_id][len:20][ctor|nonce]
            var msg = new byte[8 + 8 + 4 + 20];
            long msgId = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() << 32) & ~3L;
            BinaryPrimitives.WriteInt64LittleEndian(msg.AsSpan(8), msgId);
            BinaryPrimitives.WriteInt32LittleEndian(msg.AsSpan(16), 20);
            BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(20), 0xbe7e8ef1);
            var nonce = TgProxyProto.RandomBytes(16);
            nonce.CopyTo(msg, 24);
            var framed = new byte[4 + msg.Length];
            BinaryPrimitives.WriteInt32LittleEndian(framed, msg.Length);
            msg.CopyTo(framed, 4);
            await ns.WriteAsync(send.Update(framed), ct);
            await ns.FlushAsync(ct);

            // Read the response through the bridge, decrypt with the client cipher, look for resPQ's
            // constructor (0x05162463) at the fixed offset — proof the bytes came back intact.
            var buf = new byte[2048];
            var plain = new List<byte>();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
            to.CancelAfter(9000);
            try
            {
                while (plain.Count < 44)
                {
                    int n = await ns.ReadAsync(buf, to.Token);
                    if (n <= 0) break;
                    plain.AddRange(recv.Update(buf.AsSpan(0, n).ToArray()));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* timed out */ }

            string verdict;
            bool valid = false;
            if (plain.Count < 44)
                verdict = Loc.T("МОСТ: resPQ не дошёл ({0}б) — мост не донёс ответ Telegram до клиента", plain.Count);
            else
            {
                uint ctor = BinaryPrimitives.ReadUInt32LittleEndian(plain.ToArray().AsSpan(24, 4));
                valid = ctor == 0x05162463 && plain.Skip(28).Take(16).SequenceEqual(nonce);
                verdict = valid
                    ? Loc.T("МОСТ OK: resPQ прошёл через мост неповреждённым — re-encryption и splitter исправны")
                    : Loc.T("МОСТ ПОВРЕЖДЁН: ждал resPQ 0x05162463, пришло 0x{0:x8} — баг в мосте (не сеть!)", ctor);
            }
            LogLine?.Invoke("[tg-proxy] " + verdict);
            return new(valid, verdict, timer.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new(false, Loc.T("тест моста: ошибка ") + ex.Message, timer.ElapsedMilliseconds); }
    }

    /// <returns>How the bridge ended: <see cref="BridgeOutcome.DeadFront"/> (relayed nothing),
    /// <see cref="BridgeOutcome.FlakyDeath"/> (relayed but the upstream dropped it almost instantly), or
    /// <see cref="BridgeOutcome.Ok"/> — the caller cools the front down accordingly.</returns>
    private async Task<BridgeOutcome> BridgeAsync(NetworkStream client, TgWebSocket ws, CryptoCtx ctx,
        MsgSplitter splitter, int dc, int id, bool isMedia, string routeKey, long connectLatencyMs, CancellationToken outerCt)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        CancellationToken ct = linked.Token;
        long lastActivity = Environment.TickCount64;
        long clientSpokeAt = 0; // TickCount64 of the first client→Telegram bytes (0 = client silent so far)
        int tgResponded = 0;    // set to 1 once Telegram sends ≥1 frame back
        int clientClosed = 0;   // set to 1 when the CLIENT closes gracefully (r==0) — not an upstream drop
        bool deadFront = false; // client spoke but Telegram never answered → front upgraded but doesn't relay
        long startTick = Environment.TickCount64;

        // Who ended the bridge — first writer wins, because whoever finished first is the actual cause and
        // everyone else is just unwinding from its linked.Cancel().
        string? endCause = null;
        void EndedBy(string cause) => Interlocked.CompareExchange(ref endCause, cause, null);

        async Task ClientToTg()
        {
            var buf = new byte[65536];
            try
            {
                while (true)
                {
                    int r = await client.ReadAsync(buf, ct);
                    Volatile.Write(ref lastActivity, Environment.TickCount64);
                    if (r == 0)
                    {
                        Volatile.Write(ref clientClosed, 1); // client hung up gracefully — not an upstream kill
                        EndedBy(Loc.T("Telegram Desktop закрыл соединение"));
                        var tail = splitter.Flush();
                        if (tail.Count > 0) await ws.SendAsync(tail[0], ct);
                        break;
                    }
                    if (Volatile.Read(ref clientSpokeAt) == 0) Volatile.Write(ref clientSpokeAt, Environment.TickCount64);
                    byte[] plain = ctx.CltDec.Update(buf[..r]);
                    byte[] enc = ctx.TgEnc.Update(plain);
                    var parts = splitter.Split(enc);
                    if (parts.Count == 0) continue;
                    if (parts.Count > 1) await ws.SendBatchAsync(parts, ct);
                    else await ws.SendAsync(parts[0], ct);
                    RecordRelayedTraffic(dc, isMedia, routeKey, bytesFromTelegram: 0, bytesToTelegram: enc.Length);
                }
            }
            catch (OperationCanceledException) { /* the peer loop ended first — it owns the cause */ }
            catch { EndedBy(Loc.T("обрыв на стороне Telegram Desktop")); }
            finally { linked.Cancel(); }
        }

        async Task TgToClient()
        {
            try
            {
                while (true)
                {
                    byte[]? data = await ws.RecvAsync(ct);
                    if (data is null) { EndedBy(Loc.T("Telegram закрыл канал")); break; }
                    long firstTtfbMs = 0;
                    if (data.Length > 0 && ws.BytesOut > 0 && Interlocked.Exchange(ref tgResponded, 1) == 0)
                    {
                        long spoke = Volatile.Read(ref clientSpokeAt);
                        firstTtfbMs = spoke > 0 ? Environment.TickCount64 - spoke : 0;
                        _routeManager.RecordSuccess(dc, isMedia, routeKey, connectLatencyMs, firstTtfbMs, data.Length, ws.BytesOut);
                        if (HealthState != TelegramProxyHealthState.BridgeVerified)
                        {
                            HealthState = TelegramProxyHealthState.BridgeVerified;
                            StateChanged?.Invoke();
                        }
                        LogDetail(Loc.T("[tg-proxy] #{0} DC{1}: трафик пошёл (TTFB: {2} мс)", id, dc, firstTtfbMs));
                    }
                    if (data.Length > 0)
                        RecordRelayedTraffic(dc, isMedia, routeKey, bytesFromTelegram: data.Length, ttfbMs: firstTtfbMs);
                    Volatile.Write(ref lastActivity, Environment.TickCount64);
                    byte[] plain = ctx.TgDec.Update(data);
                    byte[] enc = ctx.CltEnc.Update(plain);
                    await client.WriteAsync(enc, ct);
                    await client.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { /* the peer loop ended first — it owns the cause */ }
            catch { EndedBy(Loc.T("обрыв канала до Telegram")); }
            finally { linked.Cancel(); }
        }

        // Idle watchdog: cancels the bridge once nothing has crossed in either direction past the idle
        // backstop, freeing the sockets/ciphers a stuck half-open connection would otherwise pin. It does
        // NOT ping upstream — a proactive WS control PING made the edge drop the tunnel at ~30 s (see the
        // IdlePollMs note). Dead peers surface through the read/write loops (RecvAsync EOF / SendAsync
        // throw); a truly-silent half-open is caught by the idle backstop below.
        async Task IdleWatch()
        {
            try
            {
                while (Environment.TickCount64 - Volatile.Read(ref lastActivity) <= IdleTimeoutMs)
                    await Task.Delay(IdlePollMs, ct);
                EndedBy(Loc.T("молчало {0} мин", IdleTimeoutMs / 60_000));
            }
            catch { /* cancelled */ }
            finally { linked.Cancel(); }
        }

        // Dead-front watch: a healthy front answers within one round-trip, so this never fires on a good
        // connection (tgResponded flips fast). It only catches a front that upgraded to WS 101 but never
        // carries Telegram's traffic — then tears the bridge down so the caller blacklists it.
        async Task FirstResponseWatch()
        {
            try
            {
                while (Volatile.Read(ref tgResponded) == 0)
                {
                    await Task.Delay(1500, ct);
                    if (Volatile.Read(ref tgResponded) != 0) return; // healthy → stop watching, keep the bridge UP
                    long spoke = Volatile.Read(ref clientSpokeAt);
                    if (spoke != 0 && Environment.TickCount64 - spoke > FirstResponseMs)
                    {
                        deadFront = true;
                        EndedBy(Loc.T("фронт не довёл трафик до Telegram"));
                        linked.Cancel(); // ONLY a genuinely dead front tears the bridge down
                        return;
                    }
                }
            }
            catch { /* cancelled elsewhere (connection closed) */ }
        }

        await Task.WhenAll(ClientToTg(), TgToClient(), IdleWatch(), FirstResponseWatch());

        long lifeMs = Environment.TickCount64 - startTick;
        bool relayed = Volatile.Read(ref tgResponded) != 0;
        bool stopping = outerCt.IsCancellationRequested; // we tore it down ourselves — nobody is at fault
        // Lifetime of a connection that actually flowed — the churn tell: sub-second repeatedly = still
        // torn down early; long/rare = healthy. Verbose-only, and always tagged with the connection
        // number: Telegram Desktop keeps ~4-8 connections open and re-opens them all on any network
        // change, so these lines arrive interleaved with the OPEN lines of the fresh connections. Without
        // the number the pair "открыто … закрыто через 45 с" reads as if a connection that just opened
        // claimed a 45-second life, when in fact the two lines belong to different connections.
        if (relayed)
        {
            string cause = stopping ? Loc.T("остановка прокси") : endCause ?? Loc.T("разрыв");
            // Volume and rate, not just "it connected": a media connection that opens, relays a few
            // kilobytes and dies looks identical to a healthy one in a connectivity-only journal.
            LogDetail(Loc.T("[tg-proxy] #{0} DC{1} {2}: закрыто через {3:0.0} с — {4}; принято {5}{6}, отправлено {7}",
                id, dc, LaneName(isMedia), lifeMs / 1000.0, cause,
                HumanBytes(ws.BytesIn), HumanRate(ws.BytesIn, lifeMs), HumanBytes(ws.BytesOut)));
        }

        // The edge splitting large messages across frames is exactly the case that used to truncate the
        // stream. It is handled now, so this is informational — but it is the one fact that decides
        // whether that bug was ever the cause here, so say it once per session at normal verbosity.
        if (ws.AssembledMessages > 0 && Interlocked.Exchange(ref _loggedFragmentation, 1) == 0)
            LogLine?.Invoke(Loc.T("[tg-proxy] канал дробит крупные сообщения — они собираются обратно (первых собрано: {0})",
                ws.AssembledMessages));

        // Stopping the proxy kills every bridge at once; without this guard those look exactly like an
        // upstream that drops connections instantly, and Stop would blacklist a pile of healthy fronts.
        if (stopping) return BridgeOutcome.Ok;
        if (deadFront || (!relayed && Volatile.Read(ref clientSpokeAt) != 0)) return BridgeOutcome.DeadFront;
        // Relayed, lived < FlakyDeathMs, and the CLIENT didn't close it → the upstream dropped it fast.
        if (relayed && Volatile.Read(ref clientClosed) == 0 && lifeMs < FlakyDeathMs) return BridgeOutcome.FlakyDeath;
        return BridgeOutcome.Ok;
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int n, CancellationToken ct)
    {
        var buf = new byte[n];
        int off = 0;
        while (off < n)
        {
            int r = await stream.ReadAsync(buf.AsMemory(off, n - off), ct);
            if (r == 0) throw new EndOfStreamException();
            off += r;
        }
        return buf;
    }

    public void Dispose()
    {
        Stop();
        _doh.Dispose();
    }
}

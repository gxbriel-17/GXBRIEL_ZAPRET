using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Authentication;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;

namespace GxbrielZapret.Services.Network;

public sealed record RiotEndpointProbeResult(
    string Name,
    string Host,
    DiagStatus Tls12,
    DiagStatus Tls13,
    DiagStatus Http,
    bool IsReachable)
{
    public bool Passes => IsReachable;
}

public sealed record RiotChatProbeResult(
    string Host,
    int Port,
    bool IsReachable,
    long LatencyMs,
    string Detail)
{
    public bool OsDnsHijacked { get; init; }
    public bool DpiBlocked { get; init; }
    public bool TlsHandshakeOk { get; init; }
    public string ResolvedOsIp { get; init; } = "";
    public string ResolvedDohIp { get; init; } = "";
}

public sealed record RiotDiagnosticsReport(
    bool AllReachable,
    int PassedCount,
    int TotalCount,
    IReadOnlyList<RiotEndpointProbeResult> Endpoints,
    string Summary,
    RiotChatProbeResult? Chat = null)
{
    public bool RiotClientRunning { get; init; }
    public bool LeagueClientRunning { get; init; }
    public IReadOnlyList<RiotChatProbeResult> RegionalChats { get; init; } = Array.Empty<RiotChatProbeResult>();
}

/// <summary>
/// Standalone opt-in diagnostics for Riot Games / League of Legends endpoints.
/// Probes clientconfig.rpg.riotgames.com, auth.riotgames.com, entitlements.auth.riotgames.com,
/// plus XMPP chat / friends list (TCP 5223 + TLS across OS DNS vs DoH).
/// Kept completely separate from the mandatory strategy score.
/// </summary>
public sealed class RiotDiagnosticsService
{
    public const string GroupName = "Riot Games";
    public const string ChatHost = "euw1.chat.si.riotgames.com";
    public const int ChatPort = 5223;
    public static readonly string[] RegionalChatHosts =
    {
        "euw1.chat.si.riotgames.com",
        "ru1.chat.si.riotgames.com",
        "eun1.chat.si.riotgames.com"
    };

    public static readonly (string Name, string Host)[] Endpoints = new[]
    {
        ("Client Config", "clientconfig.rpg.riotgames.com"),
        ("Auth", "auth.riotgames.com"),
        ("Entitlements", "entitlements.auth.riotgames.com")
    };

    private readonly Func<string, SslProtocols, CancellationToken, Task<DiagStatus>> _tlsProbe;
    private readonly Func<string, CancellationToken, Task<DiagStatus>> _reachProbe;
    private readonly Func<string, CancellationToken, Task<(bool ok, long ms)>> _pingProbe;
    private readonly Func<string, int, CancellationToken, Task<RiotChatProbeResult>> _chatProbe;

    public RiotDiagnosticsService() : this(NetProbe.TlsAsync, NetProbe.ReachAsync, NetProbe.PingAsync, ProbeTcpChatAsync) { }

    public RiotDiagnosticsService(
        Func<string, SslProtocols, CancellationToken, Task<DiagStatus>> tlsProbe,
        Func<string, CancellationToken, Task<DiagStatus>> reachProbe,
        Func<string, CancellationToken, Task<(bool ok, long ms)>>? pingProbe = null,
        Func<string, int, CancellationToken, Task<RiotChatProbeResult>>? chatProbe = null)
    {
        _tlsProbe = tlsProbe ?? throw new ArgumentNullException(nameof(tlsProbe));
        _reachProbe = reachProbe ?? throw new ArgumentNullException(nameof(reachProbe));
        _pingProbe = pingProbe ?? NetProbe.PingAsync;
        _chatProbe = chatProbe ?? ProbeTcpChatAsync;
    }

    private static async Task<(bool TcpOk, bool TlsOk, string Detail)> ProbeSingleIpTls5223Async(
        System.Net.IPAddress ip, string sniHost, int port, CancellationToken ct)
    {
        bool tcpOk = false;
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
            await tcp.ConnectAsync(ip, port, timeoutCts.Token).ConfigureAwait(false);
            tcpOk = true;

            using var ssl = new System.Net.Security.SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
            {
                TargetHost = sniHost,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, timeoutCts.Token).ConfigureAwait(false);
            return (true, true, "TLS OK");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            return (tcpOk, false, tcpOk ? "TLS таймаут (возможен DPI на 5223)" : "TCP таймаут");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (tcpOk, false, tcpOk ? $"TLS сброшен: {ex.Message}" : ex.Message);
        }
    }

    public static async Task<RiotChatProbeResult> ProbeTcpChatAsync(string host, int port, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            // 1. Resolve and probe via native OS DNS (what LeagueClientUx.exe actually uses!)
            string osIpStr = "";
            System.Net.IPAddress? osIp = null;
            try
            {
                var osAddrs = await System.Net.Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, timeoutCts.Token).ConfigureAwait(false);
                if (osAddrs.Length > 0)
                {
                    osIp = osAddrs[0];
                    osIpStr = osIp.ToString();
                }
            }
            catch { }

            (bool TcpOk, bool TlsOk, string Detail) osProbe = (false, false, "OS DNS ошибка");
            if (osIp is not null)
                osProbe = await ProbeSingleIpTls5223Async(osIp, host, port, timeoutCts.Token).ConfigureAwait(false);

            if (osProbe.TlsOk)
            {
                sw.Stop();
                return new RiotChatProbeResult(host, port, true, sw.ElapsedMilliseconds,
                    $"OS DNS ({osIpStr}) + TLS {port} OK")
                {
                    TlsHandshakeOk = true,
                    ResolvedOsIp = osIpStr
                };
            }

            // 2. Compare against clean DoH to detect Smart-DNS/VPN hijacking vs ISP DPI on port 5223
            string dohIpStr = "";
            System.Net.IPAddress? dohIp = null;
            try
            {
                using var doh = new DohResolver();
                var dohIps = await doh.ResolveAsync(host, timeoutCts.Token).ConfigureAwait(false);
                if (dohIps.Length > 0 && System.Net.IPAddress.TryParse(dohIps[0], out var parsed))
                {
                    dohIp = parsed;
                    dohIpStr = parsed.ToString();
                }
            }
            catch { }

            if (dohIp is not null && !string.Equals(osIpStr, dohIpStr, StringComparison.Ordinal))
            {
                var dohProbe = await ProbeSingleIpTls5223Async(dohIp, host, port, timeoutCts.Token).ConfigureAwait(false);
                sw.Stop();
                if (dohProbe.TlsOk)
                {
                    return new RiotChatProbeResult(host, port, false, sw.ElapsedMilliseconds,
                        $"Подмена DNS: OS DNS={osIpStr} ({osProbe.Detail}), а DoH={dohIpStr} TLS OK — включите фикс друзей LoL или исключите chat.si.riotgames.com из Smart-DNS")
                    {
                        OsDnsHijacked = true,
                        TlsHandshakeOk = false,
                        ResolvedOsIp = osIpStr,
                        ResolvedDohIp = dohIpStr
                    };
                }

                return new RiotChatProbeResult(host, port, false, sw.ElapsedMilliseconds,
                    $"OS DNS={osIpStr}: {osProbe.Detail} · DoH={dohIpStr}: {dohProbe.Detail}")
                {
                    DpiBlocked = osProbe.TcpOk || dohProbe.TcpOk,
                    ResolvedOsIp = osIpStr,
                    ResolvedDohIp = dohIpStr
                };
            }

            sw.Stop();
            return new RiotChatProbeResult(host, port, false, sw.ElapsedMilliseconds,
                string.IsNullOrEmpty(osIpStr) ? osProbe.Detail : $"{osIpStr}: {osProbe.Detail}")
            {
                DpiBlocked = osProbe.TcpOk,
                ResolvedOsIp = osIpStr,
                ResolvedDohIp = dohIpStr
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new RiotChatProbeResult(host, port, false, sw.ElapsedMilliseconds, "TCP/TLS timeout");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new RiotChatProbeResult(host, port, false, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    private static readonly string[] ActiveGameProcessNames =
    [
        "League of Legends",
        "VALORANT-Win64-Shipping",
        "FortniteClient-Win64-Shipping"
    ];

    public static bool IsActiveGameProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string normalized = System.IO.Path.GetFileNameWithoutExtension(processName.Trim());
        return ActiveGameProcessNames.Any(name => string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsActiveGameMatchRunning() =>
        IsActiveGameMatchRunning(name =>
        {
            // Process.GetProcessesByName returns disposable Process handles. The
            // watchdog checks repeatedly, so do not retain them across polls.
            var matches = System.Diagnostics.Process.GetProcessesByName(name);
            try { return matches.Length > 0; }
            finally
            {
                foreach (var process in matches) process.Dispose();
            }
        });

    // A failed process enumeration must *not* be interpreted as "no match".
    // Protect the user's ongoing LoL/Valorant/Fortnite match if Windows refuses
    // process enumeration or transiently fails during a Watchdog tick.
    internal static bool IsActiveGameMatchRunning(Func<string, bool> isProcessRunning)
    {
        ArgumentNullException.ThrowIfNull(isProcessRunning);
        try
        {
            foreach (string name in ActiveGameProcessNames)
                if (isProcessRunning(name)) return true;
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static bool IsRiotClientRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("RiotClientUx").Length > 0 || System.Diagnostics.Process.GetProcessesByName("RiotClientServices").Length > 0; }
        catch { return false; }
    }

    public static bool IsLeagueClientRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("LeagueClientUx").Length > 0 || System.Diagnostics.Process.GetProcessesByName("LeagueClient").Length > 0; }
        catch { return false; }
    }

    public static List<DiagRow> BuildRiotRows() =>
        Endpoints.Select(e => new DiagRow { Group = GroupName, Name = e.Name, Host = e.Host }).ToList();

    public async Task<RiotDiagnosticsReport> CheckAsync(CancellationToken ct = default)
    {
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budgetCts.CancelAfter(TimeSpan.FromSeconds(10));
        var token = budgetCts.Token;

        using var sem = new SemaphoreSlim(3);
        var tasks = Endpoints.Select(async ep =>
        {
            await sem.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var (name, host) = ep;
                var t12Task = _tlsProbe(host, SslProtocols.Tls12, token);
                var t13Task = _tlsProbe(host, SslProtocols.Tls13, token);
                var httpTask = _reachProbe(host, token);
                await Task.WhenAll(t12Task, t13Task, httpTask).ConfigureAwait(false);

                var tls12 = await t12Task;
                var tls13 = await t13Task;
                var http = await httpTask;
                bool reachable = (tls12 == DiagStatus.Ok || tls13 == DiagStatus.Ok) && http == DiagStatus.Ok;
                return new RiotEndpointProbeResult(name, host, tls12, tls13, http, reachable);
            }
            finally
            {
                sem.Release();
            }
        });

        var chatTask = _chatProbe(ChatHost, ChatPort, token);

        RiotEndpointProbeResult[] results;
        RiotChatProbeResult chatResult;
        try
        {
            results = await Task.WhenAll(tasks).ConfigureAwait(false);
            chatResult = await chatTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            results = Endpoints.Select(ep => new RiotEndpointProbeResult(ep.Name, ep.Host, DiagStatus.Timeout, DiagStatus.Timeout, DiagStatus.Timeout, false)).ToArray();
            chatResult = new RiotChatProbeResult(ChatHost, ChatPort, false, 0, "timeout");
        }

        int passed = results.Count(r => r.IsReachable);
        bool allReachable = passed == Endpoints.Length;
        bool riotRunning = IsRiotClientRunning();
        bool leagueRunning = IsLeagueClientRunning();
        string clientText = leagueRunning ? "LeagueClient запущен" : riotRunning ? "RiotClient запущен" : "клиент не запущен";
        string summary = allReachable
            ? (chatResult.IsReachable
                ? Loc.T("HTTPS Riot ({0}/{1}) и чат друзей XMPP 5223 доступны · {2}. Вход в матч (UDP 5000–5500) проверяется в игре.", passed, Endpoints.Length, clientText)
                : Loc.T("HTTPS Riot доступны ({0}/{1}), но список друзей/чат (TCP 5223) не работает ({2}) — проверьте chat.si.riotgames.com / Smart-DNS или включите обход XMPP 5223.", passed, Endpoints.Length, chatResult.Detail))
            : Loc.T("Доступно {0} из {1} HTTPS эндпоинтов Riot · Чат XMPP 5223: {2} · {3}.", passed, Endpoints.Length, chatResult.Detail, clientText);

        return new RiotDiagnosticsReport(allReachable, passed, Endpoints.Length, results, summary, chatResult)
        {
            RiotClientRunning = riotRunning,
            LeagueClientRunning = leagueRunning,
            RegionalChats = new[] { chatResult }
        };
    }

    public async Task ProbeRowAsync(DiagRow row, CancellationToken ct = default)
    {
        row.Ping = DiagStatus.Running;
        var (pOk, pMs) = await _pingProbe(row.Host, ct).ConfigureAwait(false);
        row.PingText = pOk ? Loc.T("{0} мс", pMs) : Loc.T("таймаут");
        row.Ping = pOk ? DiagStatus.Ok : DiagStatus.Timeout;

        row.Http = DiagStatus.Running;
        row.Http = await _reachProbe(row.Host, ct).ConfigureAwait(false);

        row.Tls12 = DiagStatus.Running;
        row.Tls12 = await _tlsProbe(row.Host, SslProtocols.Tls12, ct).ConfigureAwait(false);

        row.Tls13 = DiagStatus.Running;
        row.Tls13 = await _tlsProbe(row.Host, SslProtocols.Tls13, ct).ConfigureAwait(false);
    }
}

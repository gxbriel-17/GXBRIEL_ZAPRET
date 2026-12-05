using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;

namespace GxbrielZapret.Services.Network;

public sealed record FortniteEndpointProbeResult(
    string Name,
    string Host,
    DiagStatus Tls12,
    DiagStatus Tls13,
    DiagStatus Http,
    bool IsReachable)
{
    public bool Passes => IsReachable;
}

public sealed record FortniteXmppProbeResult(
    string Host,
    int Port5222,
    bool Tcp5222TlsOk,
    bool Port443Ok,
    long LatencyMs,
    string Detail)
{
    public bool IsReachable => Tcp5222TlsOk || Port443Ok;
}

public sealed record FortniteDiagnosticsReport(
    bool AllReachable,
    int PassedCount,
    int TotalCount,
    IReadOnlyList<FortniteEndpointProbeResult> Endpoints,
    FortniteXmppProbeResult Xmpp,
    bool LauncherRunning,
    bool GameRunning,
    string Summary);

/// <summary>
/// Standalone opt-in diagnostics for Epic Games Launcher &amp; Fortnite
/// (Auth, Launcher, Matchmaking API, and Friends/Party XMPP).
/// Completely isolated from the 39-strategy Discord+YouTube WORK pool.
/// </summary>
public sealed class FortniteDiagnosticsService
{
    public const string GroupName = "Fortnite / Epic Games";
    public const string XmppHost = "xmpp-service-prod.ol.epicgames.com";
    public const int XmppPort = 5222;

    public static readonly (string Name, string Host)[] Endpoints =
    {
        ("Epic Account Auth", "account-public-service-prod.ol.epicgames.com"),
        ("Epic Launcher", "launcher-public-service-prod06.ol.epicgames.com"),
        ("Fortnite Service", "fortnite-public-service-prod11.ol.epicgames.com")
    };

    private readonly Func<string, SslProtocols, CancellationToken, Task<DiagStatus>> _tlsProbe;
    private readonly Func<string, CancellationToken, Task<DiagStatus>> _reachProbe;
    private readonly Func<string, CancellationToken, Task<(bool ok, long ms)>> _pingProbe;
    private readonly Func<string, CancellationToken, Task<FortniteXmppProbeResult>> _xmppProbe;

    public FortniteDiagnosticsService()
        : this(NetProbe.TlsAsync, NetProbe.ReachAsync, NetProbe.PingAsync, ProbeXmppAsync)
    {
    }

    public FortniteDiagnosticsService(
        Func<string, SslProtocols, CancellationToken, Task<DiagStatus>> tlsProbe,
        Func<string, CancellationToken, Task<DiagStatus>> reachProbe,
        Func<string, CancellationToken, Task<(bool ok, long ms)>>? pingProbe = null,
        Func<string, CancellationToken, Task<FortniteXmppProbeResult>>? xmppProbe = null)
    {
        _tlsProbe = tlsProbe ?? throw new ArgumentNullException(nameof(tlsProbe));
        _reachProbe = reachProbe ?? throw new ArgumentNullException(nameof(reachProbe));
        _pingProbe = pingProbe ?? NetProbe.PingAsync;
        _xmppProbe = xmppProbe ?? ProbeXmppAsync;
    }

    public static bool IsEpicLauncherRunning()
    {
        try { return Process.GetProcessesByName("EpicGamesLauncher").Length > 0; }
        catch { return false; }
    }

    public static bool IsFortniteRunning()
    {
        try
        {
            return Process.GetProcessesByName("FortniteClient-Win64-Shipping").Length > 0
                || Process.GetProcessesByName("FortniteClient-Win64-Shipping_EAC_EOS").Length > 0
                || Process.GetProcessesByName("FortniteClient-Win64-Shipping_BE").Length > 0;
        }
        catch { return false; }
    }

    public static List<DiagRow> BuildFortniteRows() =>
        Endpoints.Select(e => new DiagRow { Group = GroupName, Name = e.Name, Host = e.Host }).ToList();

    public static async Task<FortniteXmppProbeResult> ProbeXmppAsync(string host, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        bool tcp5222Ok = false;
        string detail5222;
        try
        {
            var ips = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            if (ips.Length == 0)
            {
                detail5222 = "DNS не вернул IP";
            }
            else
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(ips[0], XmppPort, timeoutCts.Token).ConfigureAwait(false);
                // Epic XMPP 5222 starts plaintext <stream:stream> or direct connect reachability; verify socket stayed open & responsive.
                tcp5222Ok = tcp.Connected;
                detail5222 = tcp5222Ok ? "TCP 5222 OK" : "TCP 5222 закрыт";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { detail5222 = "TCP 5222 таймаут"; }
        catch (Exception ex) { detail5222 = $"TCP 5222: {ex.Message}"; }

        DiagStatus tls443 = DiagStatus.Fail;
        try
        {
            tls443 = await NetProbe.TlsAsync(host, SslProtocols.Tls13, ct).ConfigureAwait(false);
            if (tls443 != DiagStatus.Ok)
                tls443 = await NetProbe.TlsAsync(host, SslProtocols.Tls12, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        sw.Stop();
        bool ok443 = tls443 == DiagStatus.Ok;
        string detail = $"{detail5222} · XMPP WS 443: {(ok443 ? "TLS OK" : tls443.ToString())}";
        return new FortniteXmppProbeResult(host, XmppPort, tcp5222Ok, ok443, sw.ElapsedMilliseconds, detail);
    }

    public async Task<FortniteDiagnosticsReport> CheckAsync(CancellationToken ct = default)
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
                return new FortniteEndpointProbeResult(name, host, tls12, tls13, http, reachable);
            }
            finally
            {
                sem.Release();
            }
        });

        var xmppTask = _xmppProbe(XmppHost, token);

        FortniteEndpointProbeResult[] results;
        FortniteXmppProbeResult xmpp;
        try
        {
            results = await Task.WhenAll(tasks).ConfigureAwait(false);
            xmpp = await xmppTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            results = Endpoints.Select(ep => new FortniteEndpointProbeResult(ep.Name, ep.Host, DiagStatus.Timeout, DiagStatus.Timeout, DiagStatus.Timeout, false)).ToArray();
            xmpp = new FortniteXmppProbeResult(XmppHost, XmppPort, false, false, 0, "таймаут");
        }

        int passed = results.Count(r => r.IsReachable);
        bool allReachable = passed == Endpoints.Length;
        bool launcherRunning = IsEpicLauncherRunning();
        bool gameRunning = IsFortniteRunning();

        string clientState = gameRunning ? "Fortnite запущен" : launcherRunning ? "Epic Launcher запущен" : "клиент не запущен";
        string summary = allReachable
            ? (xmpp.IsReachable
                ? Loc.T("Epic Auth, Launcher и Fortnite API доступны · Отряд/друзья XMPP ({0}) · {1}. Матч/голосовой чат проверяется в игре.", xmpp.Detail, clientState)
                : Loc.T("Epic/Fortnite HTTPS доступны, но XMPP друзей/отряда не отвечает ({0}). Включите «Обход Fortnite» в Настройках.", xmpp.Detail))
            : Loc.T("Доступно {0} из {1} сервисов Epic/Fortnite · XMPP: {2}. Если провайдер режет Epic, включите «Обход Fortnite».", passed, Endpoints.Length, xmpp.Detail);

        return new FortniteDiagnosticsReport(allReachable, passed, Endpoints.Length, results, xmpp, launcherRunning, gameRunning, summary);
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

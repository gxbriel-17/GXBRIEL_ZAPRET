using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace GxbrielZapret.Services.Platform;

public enum ProxyProbeStage
{
    PortClosed,
    PortOpen,
    ProtocolMismatch,
    ProtocolVerified
}

public sealed record LocalProxyCandidate(string Name, string Url);

public sealed record LocalProxyProbeResult(
    string Name,
    string Url,
    ProxyProbeStage Stage,
    string Detail);

public static class AntigravityProxyManager
{
    private static readonly (string Name, string Host, int Port, string Scheme)[] KnownProxies =
    [
        ("Agy Unlock / Xray mixed (HTTP)", "127.0.0.1", 8000, "http"),
        ("Xray / v2rayN (HTTP)", "127.0.0.1", 10809, "http"),
        ("Xray / v2rayN (SOCKS5)", "127.0.0.1", 10808, "socks5"),
        ("Clash / Mihomo (HTTP)", "127.0.0.1", 7890, "http"),
        ("Clash Verge Rev (HTTP)", "127.0.0.1", 7897, "http"),
        ("NekoBox / NekoRay (HTTP)", "127.0.0.1", 2080, "http"),
        ("Shadowsocks (SOCKS5)", "127.0.0.1", 1080, "socks5"),
        ("Локальный HTTP прокси", "127.0.0.1", 8080, "http")
    ];

    public static IReadOnlyList<LocalProxyCandidate> DetectLocalProxies()
    {
        return ProbeLocalProxiesAsync().GetAwaiter().GetResult()
            .Where(r => r.Stage == ProxyProbeStage.ProtocolVerified)
            .Select(r => new LocalProxyCandidate(r.Name, r.Url))
            .ToArray();
    }

    public static async Task<IReadOnlyList<LocalProxyProbeResult>> ProbeLocalProxiesAsync(CancellationToken ct = default)
    {
        var tasks = KnownProxies.Select(c => ProbeEndpointAsync(c.Name, c.Host, c.Port, c.Scheme, ct));
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public static async Task<LocalProxyProbeResult> ProbeEndpointAsync(
        string name, string host, int port, string expectedScheme, CancellationToken ct = default)
    {
        string url = $"{expectedScheme}://{host}:{port}";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1000));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new LocalProxyProbeResult(name, url, ProxyProbeStage.PortClosed, "Порт закрыт");
        }

        try
        {
            using var stream = client.GetStream();
            if (string.Equals(expectedScheme, "socks5", StringComparison.OrdinalIgnoreCase))
            {
                // SOCKS5 greeting: version 5, 1 auth method, 0x00 (no auth)
                await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, deadline.Token).ConfigureAwait(false);
                var reply = new byte[2];
                int read = await stream.ReadAsync(reply, deadline.Token).ConfigureAwait(false);
                if (read >= 2 && reply[0] == 0x05 && reply[1] != 0xFF)
                    return new LocalProxyProbeResult(name, url, ProxyProbeStage.ProtocolVerified, "SOCKS5 handshake OK (модель не проверена)");
                return new LocalProxyProbeResult(name, url, ProxyProbeStage.ProtocolMismatch, "Порт открыт, но ответ не соответствует SOCKS5");
            }

            if (string.Equals(expectedScheme, "http", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(expectedScheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                byte[] probeReq = System.Text.Encoding.ASCII.GetBytes("CONNECT 127.0.0.1:0 HTTP/1.1\r\nHost: 127.0.0.1:0\r\n\r\n");
                await stream.WriteAsync(probeReq, deadline.Token).ConfigureAwait(false);
                var buf = new byte[64];
                int read = await stream.ReadAsync(buf, deadline.Token).ConfigureAwait(false);
                string head = read > 0 ? System.Text.Encoding.ASCII.GetString(buf, 0, read) : "";
                if (head.StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase))
                    return new LocalProxyProbeResult(name, url, ProxyProbeStage.ProtocolVerified, "HTTP CONNECT протокол подтверждён (модель не проверена)");
                return new LocalProxyProbeResult(name, url, ProxyProbeStage.ProtocolMismatch, "Порт открыт, но ответ не является HTTP CONNECT");
            }

            return new LocalProxyProbeResult(name, url, ProxyProbeStage.PortOpen, "Порт открыт, схема не распознана");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new LocalProxyProbeResult(name, url, ProxyProbeStage.PortOpen, "Порт открыт, но протокол прокси не ответил");
        }
    }

    public static async Task<(bool Success, string Message)> TestProxyAsync(string proxyUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(proxyUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "socks5"))
            return (false, "Некорректный протокол прокси. Поддерживаются http://, https:// и socks5://");
        try
        {
            string message = await AntigravityProxy.CheckAsync(proxyUrl, ct);
            return (message.StartsWith("HTTPS через прокси:", StringComparison.Ordinal), message);
        }
        catch (ArgumentException ex) { return (false, ex.Message); }
    }

    public static void SetUserEnvironmentProxy(string? proxyUrl)
    {
        Environment.SetEnvironmentVariable("AG_LS_PROXY", string.IsNullOrWhiteSpace(proxyUrl) ? null : proxyUrl.Trim(), EnvironmentVariableTarget.User);
    }

    public static string? GetUserEnvironmentProxy()
    {
        return Environment.GetEnvironmentVariable("AG_LS_PROXY", EnvironmentVariableTarget.User);
    }
}

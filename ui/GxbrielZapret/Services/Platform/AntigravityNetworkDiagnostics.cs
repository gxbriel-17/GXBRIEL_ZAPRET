using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace GxbrielZapret.Services.Platform;

public sealed record AntigravityNetworkProbeResult(
    DateTime TimestampUtc,
    string Host,
    string Dns,
    AntigravityFamilyProbe IPv4,
    AntigravityFamilyProbe IPv6,
    string Http,
    int? HttpStatus,
    string TransportNote);

public sealed record AntigravityFamilyProbe(string Family, bool AddressFound, bool TcpConnected, bool TlsVerified, string Code);

/// <summary>Unauthenticated, bounded reachability probes. Never changes routes or system network settings.</summary>
public static class AntigravityNetworkDiagnostics
{
    public const string ApiHost = "cloudaicompanion-pa.googleapis.com";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    public static Task<AntigravityNetworkProbeResult> RunDirectAsync(CancellationToken ct = default) =>
        RunAsync(ResolveHostAsync, ProbeFamilyAsync, ProbeHttpAsync, ct);

    internal static async Task<AntigravityNetworkProbeResult> RunAsync(
        Func<CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress[], string, CancellationToken, Task<AntigravityFamilyProbe>> probeFamily,
        Func<CancellationToken, Task<(string State, int? Status)>> probeHttp,
        CancellationToken ct = default)
    {
        IPAddress[] addresses;
        try { addresses = await resolve(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { addresses = []; }

        Task<AntigravityFamilyProbe> v4 = SafeFamilyAsync(probeFamily, addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray(), "IPv4", ct);
        Task<AntigravityFamilyProbe> v6 = SafeFamilyAsync(probeFamily, addresses.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6).ToArray(), "IPv6", ct);
        Task<(string State, int? Status)> http = SafeHttpAsync(probeHttp, ct);
        await Task.WhenAll(v4, v6, http).ConfigureAwait(false);
        var httpResult = await http.ConfigureAwait(false);
        return new(DateTime.UtcNow, ApiHost, addresses.Length > 0 ? "RESOLVED" : "DNS_FAILED", await v4.ConfigureAwait(false), await v6.ConfigureAwait(false), httpResult.State, httpResult.Status,
            "Direct unauthenticated transport probe only; it does not test eligibility, account access, model availability or the client route.");
    }

    private static async Task<IPAddress[]> ResolveHostAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ProbeTimeout);
        try { return await Dns.GetHostAddressesAsync(ApiHost, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return []; }
    }

    private static async Task<AntigravityFamilyProbe> SafeFamilyAsync(
        Func<IPAddress[], string, CancellationToken, Task<AntigravityFamilyProbe>> probe,
        IPAddress[] addresses, string family, CancellationToken ct)
    {
        try { return await probe(addresses, family, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return new(family, addresses.Length > 0, false, false, "PROBE_FAILED"); }
    }

    private static async Task<(string State, int? Status)> SafeHttpAsync(
        Func<CancellationToken, Task<(string State, int? Status)>> probe, CancellationToken ct)
    {
        try { return await probe(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return ("HTTP_FAILED", null); }
    }

    private static async Task<AntigravityFamilyProbe> ProbeFamilyAsync(IPAddress[] addresses, string family, CancellationToken ct)
    {
        if (addresses.Length == 0) return new(family, false, false, false, "NO_ADDRESS");
        foreach (IPAddress address in addresses.Take(4))
        {
            ct.ThrowIfCancellationRequested();
            using var tcpDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tcpDeadline.CancelAfter(ProbeTimeout);
            using var client = new TcpClient(address.AddressFamily);
            try { await client.ConnectAsync(address, 443, tcpDeadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { continue; }
            using var tlsDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tlsDeadline.CancelAfter(ProbeTimeout);
            try
            {
                using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = ApiHost, EnabledSslProtocols = SslProtocols.None }, tlsDeadline.Token).ConfigureAwait(false);
                return new(family, true, true, tls.IsAuthenticated, tls.IsAuthenticated ? "TLS_VERIFIED" : "TLS_NOT_VERIFIED");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return new(family, true, true, false, "TLS_FAILED"); }
        }
        return new(family, true, false, false, "TCP_FAILED");
    }

    private static async Task<(string State, int? Status)> ProbeHttpAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler);
        try
        {
            using var response = await client.GetAsync("https://" + ApiHost + "/", HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            return ("HTTP_RESPONSE", (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return ("HTTP_TIMEOUT", null); }
        catch (HttpRequestException) { return ("HTTP_FAILED", null); }
    }
}

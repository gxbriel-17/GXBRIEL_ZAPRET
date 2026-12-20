using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace GxbrielZapret.Services.Network;

public sealed record DnsProbeResult(
    string ResolverName, string Domain, long LatencyMs, bool Succeeded,
    IReadOnlyList<string> Addresses, string? Error = null);

public static class NetworkToolsDiagnosticsService
{
    private static readonly HttpClient DohHttp = new() { Timeout = TimeSpan.FromSeconds(6) };

    internal static bool IsValidHost(string host) =>
        host.Length <= 253 && Uri.CheckHostName(host) == UriHostNameType.Dns &&
        !host.Contains('/') && !host.Contains(':');

    internal static string[] ConfiguredServers() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().DnsAddresses).Select(a => a.ToString()).Distinct().ToArray();

    public static async Task<IReadOnlyList<DnsProbeResult>> BenchmarkDnsVsDohAsync(string domain, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(domain)) return [];
        if (!IsValidHost(domain)) throw new ArgumentException("Invalid DNS hostname.", nameof(domain));
        ct.ThrowIfCancellationRequested();
        return await Task.WhenAll(
            ProbeSystemDnsAsync(domain, ct),
            ProbeDohJsonAsync("DoH Cloudflare", $"https://cloudflare-dns.com/dns-query?name={Uri.EscapeDataString(domain)}&type=A", domain, ct),
            ProbeDohJsonAsync("DoH Google", $"https://dns.google/resolve?name={Uri.EscapeDataString(domain)}&type=A", domain, ct)).ConfigureAwait(false);
    }

    public static async Task<DnsProbeResult> ProbeSystemDnsAsync(string domain, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(6000);
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(domain, AddressFamily.InterNetwork, deadline.Token).ConfigureAwait(false);
            return new("Системный DNS", domain, sw.ElapsedMilliseconds, addresses.Length > 0,
                addresses.Select(a => a.ToString()).Distinct().ToArray(), addresses.Length == 0 ? "Пустой ответ" : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return new("Системный DNS", domain, sw.ElapsedMilliseconds, false, [], "Таймаут"); }
        catch (SocketException ex)
        { return new("Системный DNS", domain, sw.ElapsedMilliseconds, false, [], ex.SocketErrorCode.ToString()); }
    }

    private static async Task<DnsProbeResult> ProbeDohJsonAsync(string name, string url, string domain, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
            using var resp = await DohHttp.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var ips = ParseDohJsonAddresses(json);
            return new(name, domain, sw.ElapsedMilliseconds, ips.Count > 0, ips, ips.Count == 0 ? "Нет A-записей" : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return new(name, domain, sw.ElapsedMilliseconds, false, [], "Таймаут"); }
        catch (HttpRequestException ex)
        { return new(name, domain, sw.ElapsedMilliseconds, false, [], ex.GetType().Name); }
    }

    public static IReadOnlyList<string> ParseDohJsonAddresses(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Answer", out var answer)
                || answer.ValueKind != JsonValueKind.Array) return [];
            return answer.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("type", out var type) && type.TryGetInt32(out int n) && n == 1 &&
                item.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String &&
                IPAddress.TryParse(data.GetString(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                .Select(item => item.GetProperty("data").GetString()!).Distinct().ToArray();
        }
        catch (JsonException) { return []; }
    }

    public static string FormatDnsBenchmarkReport(IReadOnlyList<DnsProbeResult> results)
    {
        if (results.Count == 0) return "Нет результатов DNS/DoH.";
        return string.Join(Environment.NewLine, results.Select(r => r.Succeeded
            ? $"{r.ResolverName}: {r.LatencyMs} мс → {string.Join(", ", r.Addresses)}"
            : $"{r.ResolverName}: ОШИБКА ({r.LatencyMs} мс) — {r.Error}"));
    }
}

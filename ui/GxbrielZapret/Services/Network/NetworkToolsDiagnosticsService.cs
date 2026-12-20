using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace GxbrielZapret.Services.Network;

public sealed record DnsProbeResult(
    string ResolverName,
    string Domain,
    long LatencyMs,
    bool Succeeded,
    IReadOnlyList<string> Addresses,
    string? Error = null);

public static class NetworkToolsDiagnosticsService
{
    private static readonly HttpClient DohHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    public static async Task<IReadOnlyList<DnsProbeResult>> BenchmarkDnsVsDohAsync(
        string domain,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return [];

        var results = new List<DnsProbeResult>(3)
        {
            await ProbeSystemDnsAsync(domain, ct).ConfigureAwait(false),
            await ProbeDohJsonAsync("DoH Cloudflare (1.1.1.1)", $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(domain)}&type=A", domain, ct).ConfigureAwait(false),
            await ProbeDohJsonAsync("DoH Google (dns.google)", $"https://dns.google/resolve?name={Uri.EscapeDataString(domain)}&type=A", domain, ct).ConfigureAwait(false)
        };
        return results;
    }

    public static async Task<DnsProbeResult> ProbeSystemDnsAsync(string domain, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);
            var addrs = await Dns.GetHostAddressesAsync(domain, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return new DnsProbeResult(
                "Системный DNS",
                domain,
                sw.ElapsedMilliseconds,
                addrs.Length > 0,
                addrs.Select(a => a.ToString()).Distinct().ToArray(),
                addrs.Length == 0 ? "Пустой ответ" : null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsProbeResult("Системный DNS", domain, sw.ElapsedMilliseconds, false, [], ex.Message);
        }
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
            sw.Stop();

            var ips = ParseDohJsonAddresses(json);
            return new DnsProbeResult(name, domain, sw.ElapsedMilliseconds, ips.Count > 0, ips, ips.Count == 0 ? "Нет A-записей" : null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsProbeResult(name, domain, sw.ElapsedMilliseconds, false, [], ex.Message);
        }
    }

    public static IReadOnlyList<string> ParseDohJsonAddresses(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Answer", out var answer) || answer.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<string>();
            foreach (var item in answer.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                    item.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                {
                    string? ip = data.GetString();
                    if (!string.IsNullOrWhiteSpace(ip))
                        list.Add(ip);
                }
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public static string FormatDnsBenchmarkReport(IReadOnlyList<DnsProbeResult> results)
    {
        if (results.Count == 0)
            return "Нет результатов DNS/DoH.";

        return string.Join(Environment.NewLine, results.Select(r =>
            r.Succeeded
                ? $"{r.ResolverName}: {r.LatencyMs} мс → {string.Join(", ", r.Addresses)}"
                : $"{r.ResolverName}: ОШИБКА ({r.LatencyMs} мс) — {r.Error}"));
    }
}

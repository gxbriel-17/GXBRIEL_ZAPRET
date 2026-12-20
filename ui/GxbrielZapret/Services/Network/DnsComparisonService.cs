using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace GxbrielZapret.Services.Network;

internal sealed record DnsMeasurement(string Source, long? ElapsedMs, int AddressCount, string? Error);

internal static class DnsComparisonService
{
    internal static bool IsValidHost(string host) =>
        host.Length <= 253 && Uri.CheckHostName(host) == UriHostNameType.Dns &&
        !host.Contains('/') && !host.Contains(':');

    internal static string[] ConfiguredServers() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .Select(a => a.ToString()).Distinct().ToArray();

    internal static async Task<IReadOnlyList<DnsMeasurement>> CompareAsync(string host, CancellationToken ct)
    {
        if (!IsValidHost(host)) throw new ArgumentException("Invalid DNS hostname.", nameof(host));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        async Task<DnsMeasurement> Measure(string source, Func<CancellationToken, Task<int>> query)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                int count = await query(deadline.Token).ConfigureAwait(false);
                return new(source, watch.ElapsedMilliseconds, count, count == 0 ? "No addresses" : null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { return new(source, null, 0, "Timeout"); }
            catch (Exception ex) when (ex is HttpRequestException or System.Net.Sockets.SocketException or JsonException)
            { return new(source, null, 0, ex.GetType().Name); }
        }
        async Task<int> Doh(string endpoint, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "?name=" + Uri.EscapeDataString(host) + "&type=A");
            request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (!json.RootElement.TryGetProperty("Answer", out var answer) || answer.ValueKind != JsonValueKind.Array) return 0;
            return answer.EnumerateArray().Count(a => a.TryGetProperty("type", out var type) &&
                type.TryGetInt32(out int value) && value == 1);
        }
        return await Task.WhenAll(
            Measure("Windows DNS", async token => (await Dns.GetHostAddressesAsync(host,
                System.Net.Sockets.AddressFamily.InterNetwork, token).ConfigureAwait(false)).Length),
            Measure("Cloudflare DoH", token => Doh("https://cloudflare-dns.com/dns-query", token)),
            Measure("Google DoH", token => Doh("https://dns.google/resolve", token))).ConfigureAwait(false);
    }
}


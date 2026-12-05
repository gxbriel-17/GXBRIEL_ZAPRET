using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GxbrielZapret.Services.Network;

/// <summary>Bounded, anonymous player fallback. Only a signed URL is cached, in memory, within a scan.
/// Every candidate must still download fresh media bytes. No cookies, account data or JS execution.
/// Player contexts follow the public YoutubeExplode 6.6.2 protocol documentation/source.</summary>
internal sealed class YouTubeMediaSession
{
    private readonly HashSet<string> _rejected = new(StringComparer.Ordinal);
    private Uri? _stream;
    private string? _userAgent;
    private DateTime _until;
    public Uri? CachedStream => DateTime.UtcNow < _until && _stream is not null && !_rejected.Contains(_stream.AbsoluteUri) ? _stream : null;
    public string? CachedUserAgent => CachedStream is not null ? _userAgent : null;
    public void Clear() { _stream = null; _userAgent = null; _until = default; }
    public void Reject(Uri stream)
    {
        if (_rejected.Count < 16) _rejected.Add(stream.AbsoluteUri);
        if (_stream == stream || string.Equals(_stream?.AbsoluteUri, stream.AbsoluteUri, StringComparison.Ordinal))
            Clear();
    }
    public void Remember(Uri stream, string? userAgent = null)
    {
        if (!ApplicationFlowProbe.IsVideoHost(stream)) return;
        _stream = stream;
        _userAgent = userAgent;
        _until = DateTime.UtcNow.AddMinutes(10);
        if (ApplicationFlowProbe.ParseQuery(stream.Query).TryGetValue("expire", out string? expiry) && long.TryParse(expiry, out long seconds))
        {
            try { _until = new[] { _until, DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.AddSeconds(-30) }.Min(); }
            catch (ArgumentOutOfRangeException) { Clear(); }
        }
    }

    internal async Task<Uri?> ResolveAsync(HttpClient client, string page, CancellationToken ct, int startContextIndex = 0, string videoId = "M7lc1UVf-VE")
    {
        var resolved = await ResolveWithAgentAsync(client, page, ct, startContextIndex, videoId).ConfigureAwait(false);
        return resolved.Stream;
    }

    internal async Task<(Uri? Stream, string? UserAgent)> ResolveWithAgentAsync(
        HttpClient client, string page, CancellationToken ct, int startContextIndex = 0, string videoId = "M7lc1UVf-VE")
    {
        var match = Regex.Match(page, "[\"']VISITOR_DATA[\"']\\s*:\\s*\"(?<v>[^\"]{1,2048})\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        string? visitor = match.Success ? JsonSerializer.Deserialize<string>("\"" + match.Groups["v"].Value + "\"") : null;
        if (visitor is null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/sw.js_data");
            request.Headers.TryAddWithoutValidation("User-Agent", "com.google.android.apps.youtube.vr.oculus/1.60.19 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                string json = await YouTubeApplicationProbe.ReadBoundedAsync(response.Content, 1024 * 1024, true, ct).ConfigureAwait(false);
                if (json.StartsWith(")]}'", StringComparison.Ordinal)) json = json[4..];
                using var document = JsonDocument.Parse(json);
                try { visitor = document.RootElement[0][2][0][0][13].GetString(); }
                catch (Exception ex) when (ex is InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException) { }
            }
        }
        if (string.IsNullOrWhiteSpace(visitor) || visitor.Length > 2048) return (null, null);
        // Two public player contexts at most per resolution; prefers ANDROID_VR (less PO-token friction) then ANDROID.
        string[] contextClients = { "ANDROID_VR", "ANDROID" };
        for (int idx = Math.Clamp(startContextIndex, 0, contextClients.Length); idx < contextClients.Length; idx++)
        {
            bool vr = contextClients[idx] == "ANDROID_VR";
            ct.ThrowIfCancellationRequested();
            var context = new Dictionary<string, object>
            {
                ["clientName"] = contextClients[idx],
                ["clientVersion"] = vr ? "1.60.19" : "21.26.364",
                ["visitorData"] = visitor,
                ["hl"] = "en",
                ["gl"] = "US",
                ["utcOffsetMinutes"] = 0,
                ["osName"] = "Android",
                ["osVersion"] = vr ? "12L" : "11",
                ["androidSdkVersion"] = vr ? 32 : 30
            };
            if (vr)
            {
                context["deviceMake"] = "Oculus";
                context["deviceModel"] = "Quest 3";
            }

            string ua = vr
                ? "com.google.android.apps.youtube.vr.oculus/1.60.19 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip"
                : "com.google.android.youtube/21.26.364 (Linux; U; Android 11) gzip";

            using var request = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { videoId, context = new { client = context } }), Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("User-Agent", ua);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) continue;
            string json = await YouTubeApplicationProbe.ReadBoundedAsync(response.Content, 4 * 1024 * 1024, true, ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var stream = ApplicationFlowProbe.FindVideoUrl(document.RootElement);
            if (stream is not null && !_rejected.Contains(stream.AbsoluteUri))
                return (stream, ua);
        }
        return (null, null);
    }
}

namespace GxbrielZapret.Services.Strategies;

public enum YouTubeWsMode
{
    Disabled,
    WsFake,
    WsDisorder,
    WsDisorder2
}

/// <summary>
/// Manages isolated YouTube WS (googlevideo.com) desync profile modes
/// aligned with Flowseal zapret-discord-youtube (disabled, ws-fake, ws-disorder, ws-disorder2).
/// </summary>
public static class YouTubeWsProfileService
{
    public static YouTubeWsMode ParseMode(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "ws-fake" => YouTubeWsMode.WsFake,
        "ws-disorder" => YouTubeWsMode.WsDisorder,
        "ws-disorder2" => YouTubeWsMode.WsDisorder2,
        _ => YouTubeWsMode.Disabled
    };

    public static string ToModeString(YouTubeWsMode mode) => mode switch
    {
        YouTubeWsMode.WsFake => "ws-fake",
        YouTubeWsMode.WsDisorder => "ws-disorder",
        YouTubeWsMode.WsDisorder2 => "ws-disorder2",
        _ => "disabled"
    };

    public static IReadOnlyList<string> BuildIsolatedFilterArgs(YouTubeWsMode mode, string fakeBlobName = "tls_google")
    {
        if (mode == YouTubeWsMode.Disabled)
            return [];

        string desync = mode switch
        {
            YouTubeWsMode.WsFake => $"--lua-desync=fake:blob={fakeBlobName}:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=6",
            YouTubeWsMode.WsDisorder => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
            YouTubeWsMode.WsDisorder2 => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(desync))
            return [];

        return
        [
            "--new",
            "--filter-tcp=443",
            "--filter-l7=tls",
            "--hostlist-domains=googlevideo.com",
            "--hostlist-exclude-domains=redirector.googlevideo.com",
            "--out-range=-d10",
            "--payload=tls_client_hello",
            desync
        ];
    }
}

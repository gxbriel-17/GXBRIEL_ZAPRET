namespace GxbrielZapret.Models;

/// <summary>Legacy web-only strategy scope retained for persisted settings and probe APIs.</summary>
public enum AutoScope { Both, Discord, YouTube, SelectedServices }

public static class AutoScopeExt
{
    public static string Title(this AutoScope s) => s switch
    {
        AutoScope.Discord => "Discord",
        AutoScope.YouTube => "YouTube",
        AutoScope.SelectedServices => "выбранные сервисы",
        _ => "Discord + YouTube",
    };

    /// <summary>Endpoints used to score every candidate. Strategies are never split by service.</summary>
    public static string[] GoalHosts(this AutoScope s)
    {
        // Mirror Flowseal's blockcheck targets so a passing candidate here means the same thing the
        // community calls "working": Discord Main/Gateway/CDN/Updates, YouTube Web/Short/Image/Redirect.
        // challenges.cloudflare.com = the Cloudflare Turnstile bot-challenge Discord's LOGIN loads.
        // It's in the discord hostlist, so it's probed WITH each candidate's Discord desync — a
        // candidate that doesn't pass it (TLS ok, request resets) really won't let you log in, so
        // scoring it here makes the pick reflect "login actually works", not just "the site opens".
        string[] discord = { "discord.com", "gateway.discord.gg", "cdn.discordapp.com",
                             "updates.discord.com", "challenges.cloudflare.com" };
        string[] youtube = { "www.youtube.com", "youtu.be", "i.ytimg.com", "redirector.googlevideo.com" };
        return s switch
        {
            AutoScope.SelectedServices => [],
            AutoScope.Discord => discord,
            AutoScope.YouTube => youtube,
            _ => discord.Concat(youtube).ToArray()
        };
    }
}

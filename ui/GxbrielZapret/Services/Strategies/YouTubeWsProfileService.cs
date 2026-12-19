using System.IO;
using System.Text.RegularExpressions;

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

    public static IReadOnlyList<string> BuildIsolatedFilterArgs(YouTubeWsMode mode, string fakeBlobName = "gx_yt_zero")
    {
        if (mode == YouTubeWsMode.Disabled)
            return [];

        string desync = mode switch
        {
            YouTubeWsMode.WsFake => $"--lua-desync=fake:blob={fakeBlobName}:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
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
            "--out-range=-d10",
            "--payload=tls_client_hello",
            .. desync.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        ];
    }

    /// <summary>
    /// Adds the compatible Flowseal action sequence ahead of an explicitly scoped
    /// YouTube TLS block. The pinned runtime lacks the upstream retry/fixer functions.
    /// Other service blocks remain unchanged.
    /// </summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> args, YouTubeWsMode mode)
    {
        if (mode is not (YouTubeWsMode.WsFake or YouTubeWsMode.WsDisorder or YouTubeWsMode.WsDisorder2)) return args;
        var result = new List<string>();
        var block = new List<string>();
        bool inserted = false;
        void Flush()
        {
            int filter = block.FindIndex(a => a.StartsWith("--filter-tcp=443", StringComparison.Ordinal));
            bool youtube = block.Any(a => a.Equals("{HOSTLIST:youtube}", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--hostlist-domains=googlevideo.com", StringComparison.OrdinalIgnoreCase));
            if (!inserted && filter >= 0 && youtube && block.Contains("--filter-l7=tls"))
            {
                result.AddRange(block.Take(filter));
                result.AddRange(BuildIsolatedFilterArgs(mode).Skip(1));
                result.Add("--new");
                result.AddRange(block.Skip(filter));
                inserted = true;
            }
            else result.AddRange(block);
            block.Clear();
        }
        foreach (var arg in args)
        {
            if (arg == "--new") { Flush(); result.Add(arg); }
            else block.Add(arg);
        }
        Flush();
        return result;
    }


    /// <summary>Checks the loaded Lua after the engine's pinned hashes have been verified.</summary>
    public static void EnsureCompatible(IReadOnlyList<string> args, string engineRoot)
    {
        if (!args.Contains("--blob=gx_yt_zero:0x00000000") ||
            !args.Contains("--hostlist-domains=googlevideo.com")) return;
        bool fake = args.Any(a => a.StartsWith("--lua-desync=fake:blob=gx_yt_zero:", StringComparison.Ordinal));
        bool disorder = args.Any(a => a.StartsWith("--lua-desync=multidisorder:", StringComparison.Ordinal));
        if (!fake && !disorder) return;
        string lua = File.ReadAllText(Path.Combine(engineRoot, "lua", "zapret-antidpi.lua"));
        if (!HasFunction(lua, "multidisorder") || fake && !HasFunction(lua, "fake"))
            throw new InvalidOperationException("YouTube WS: required Lua functions are unavailable in this engine.");
    }

    internal static bool HasFunction(string lua, string name) =>
        Regex.IsMatch(lua, @"(?m)^\s*function\s+" + Regex.Escape(name) + @"\s*\(");

}

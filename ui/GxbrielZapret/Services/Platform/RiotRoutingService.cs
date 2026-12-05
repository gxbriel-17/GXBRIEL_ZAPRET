using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GxbrielZapret.Services.Platform;

/// <summary>
/// Manages hosts-based routing optimization for Blitz desktop and Let's Encrypt CRL endpoints.
/// Riot Games and League of Legends domains are intentionally excluded from hosts overrides
/// to allow Atlas OS / native DNS resolution without pinned or unconfirmed edge IP overrides.
/// </summary>
public static class RiotRoutingService
{
    public const string HeaderTag = "# GXBRIEL_ZAPRET - Game Routing Fix (Riot & Blitz)";
    public const string FooterTag = "# END GXBRIEL_ZAPRET - Game Routing Fix";
    public const string ChatDohHeaderTag = "# GXBRIEL_ZAPRET - Riot XMPP Chat DoH Fix";
    public const string ChatDohFooterTag = "# END GXBRIEL_ZAPRET - Riot XMPP Chat DoH Fix";
    public static readonly string[] RegionalChatDomains =
    {
        "euw1.chat.si.riotgames.com",
        "ru1.chat.si.riotgames.com",
        "eun1.chat.si.riotgames.com",
        "tr1.chat.si.riotgames.com",
        "na2.chat.si.riotgames.com"
    };
    public static readonly string[] LegacyHeaders =
    {
        "# GXBRIEL_ZAPRET - Game Routing Fix (Riot, Blitz & Splice)",
        "# GXBRIEL_ZAPRET - Game Routing Fix (Riot & Blitz)",
        "# GXBRIEL_ZAPRET - Riot Games Cloudflare Fix",
        "# GXBRIEL_ZAPRET - Riot clientconfig route (verified HTTPS)",
        "# GXBRIEL_ZAPRET - Riot clientconfig route",
        ChatDohHeaderTag
    };
    public static readonly string[] LegacyFooters =
    {
        "# END GXBRIEL_ZAPRET - Riot Games Fix",
        "# END GXBRIEL_ZAPRET - Riot clientconfig route",
        ChatDohFooterTag
    };

    public static readonly (string Ip, string Domain)[] Mappings =
    {
        // Blitz Desktop App
        ("185.111.111.155", "blitz.gg"),
        ("185.111.111.155", "blitzapp.gg"),
        ("185.111.111.155", "blitz-desktop.blitz.gg"),
        ("185.111.111.155", "blitz-desktop.b-cdn.net"),
        ("185.111.111.155", "blitz-cdn.blitz.gg"),
        ("185.111.111.155", "blitz-main.blitz.gg"),
        ("185.111.111.155", "blitz-deltas.blitz.gg"),
        ("185.111.111.155", "blitz-datalake-server.b-cdn.net"),
        ("185.111.111.155", "blitz-cdn-images.b-cdn.net"),
        ("185.111.111.155", "blitz-cdn-plain.b-cdn.net"),
        ("185.111.111.155", "blitz-data-api.b-cdn.net"),

        // Let's Encrypt Certificate Revocation Lists (fixes Steam, Discord & Web PKI when local DNS/VPN sinkholes lencr.org)
        ("8.47.69.5", "yr2.c.lencr.org"),
        ("8.47.69.5", "r3.c.lencr.org"),
        ("8.47.69.5", "r10.c.lencr.org"),
        ("8.47.69.5", "r11.c.lencr.org"),
        ("8.47.69.5", "e1.c.lencr.org"),
        ("8.47.69.5", "e5.c.lencr.org"),
        ("8.47.69.5", "e6.c.lencr.org"),
        ("23.32.25.249", "x1.c.lencr.org")
    };

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern int DnsFlushResolverCache();

    private static string HostsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    public static string BackupHosts(string? hostsPath = null)
    {
        try
        {
            string path = hostsPath ?? HostsPath;
            if (!File.Exists(path)) return "";
            string bakPath = path + ".bak-gxbriel";
            File.Copy(path, bakPath, overwrite: true);
            return bakPath;
        }
        catch { return ""; }
    }

    public static bool RollbackHosts(string? hostsPath = null, bool flushDns = true)
    {
        try
        {
            string path = hostsPath ?? HostsPath;
            string bakPath = path + ".bak-gxbriel";
            if (!File.Exists(bakPath)) return RemoveHostsFix(hostsPath, flushDns);
            File.Copy(bakPath, path, overwrite: true);
            if (flushDns) FlushDns();
            return true;
        }
        catch { return false; }
    }

    public static bool ApplyHostsFix(string? hostsPath = null, bool flushDns = true, bool ensureVanguard = false)
    {
        try
        {
            if (ensureVanguard && hostsPath == null)
            {
                EnsureVanguardService();
            }

            string path = hostsPath ?? HostsPath;
            if (!File.Exists(path)) return false;

            BackupHosts(path);

            string content = File.ReadAllText(path, Encoding.UTF8);
            if (content.Contains(HeaderTag, StringComparison.OrdinalIgnoreCase) &&
                content.Contains("blitz-desktop.blitz.gg", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("yr2.c.lencr.org", StringComparison.OrdinalIgnoreCase) &&
                !content.Contains("clientconfig.rpg.riotgames.com", StringComparison.OrdinalIgnoreCase) &&
                !content.Contains("riotgames.com", StringComparison.OrdinalIgnoreCase) &&
                !content.Contains("pvp.net", StringComparison.OrdinalIgnoreCase) &&
                !content.Contains("api.splice.com", StringComparison.OrdinalIgnoreCase))
            {
                if (flushDns) FlushDns();
                return true;
            }

            // Clean up any legacy or partial block first
            RemoveHostsFix(path, flushDns: false);

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine(HeaderTag);
            foreach (var (ip, domain) in Mappings)
            {
                sb.AppendLine($"{ip,-16} {domain}");
            }
            sb.AppendLine(FooterTag);

            File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            if (flushDns) FlushDns();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) EnsureVanguardService()
    {
        try
        {
            string vgcPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Riot Vanguard", "vgc.exe");
            if (!File.Exists(vgcPath)) return (false, "Служба Riot Vanguard (vgc.exe) не найдена на этом ПК.");

            var psiConfig = new ProcessStartInfo("sc.exe", "config vgc start= auto")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            var pConfig = Process.Start(psiConfig);
            pConfig?.WaitForExit(3000);

            var psiStart = new ProcessStartInfo("sc.exe", "start vgc")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            var pStart = Process.Start(psiStart);
            pStart?.WaitForExit(3000);

            return (true, "Служба Riot Vanguard переведена в автозапуск и активирована.");
        }
        catch (Exception ex)
        {
            return (false, "Ошибка запуска службы Vanguard: " + ex.Message);
        }
    }

    public static bool RemoveHostsFix(string? hostsPath = null, bool flushDns = true)
    {
        try
        {
            string path = hostsPath ?? HostsPath;
            if (!File.Exists(path)) return false;

            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            var filtered = new List<string>();
            bool inBlock = false;
            bool changed = false;
            int blockLineCount = 0;

            foreach (var line in lines)
            {
                string trimmed = line.Trim();
                bool isHeader = trimmed.Equals(HeaderTag, StringComparison.OrdinalIgnoreCase) ||
                    Array.Exists(LegacyHeaders, h => trimmed.Equals(h, StringComparison.OrdinalIgnoreCase));
                if (isHeader)
                {
                    inBlock = true;
                    blockLineCount = 0;
                    changed = true;
                    continue;
                }
                bool isFooter = trimmed.Equals(FooterTag, StringComparison.OrdinalIgnoreCase) ||
                    Array.Exists(LegacyFooters, f => trimmed.Equals(f, StringComparison.OrdinalIgnoreCase));
                if (isFooter)
                {
                    inBlock = false;
                    changed = true;
                    continue;
                }
                if (inBlock)
                {
                    blockLineCount++;
                    if (blockLineCount > 150)
                    {
                        inBlock = false;
                        filtered.Add(line);
                    }
                    else
                    {
                        changed = true;
                    }
                    continue;
                }

                // GXB-143: purge old rogue Riot IP-pins if left outside the blocks
                if (trimmed.Contains("clientconfig.rpg.riotgames.com", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("entitlements.auth.riotgames.com", StringComparison.OrdinalIgnoreCase) ||
                    (trimmed.Contains("104.16.120.50", StringComparison.OrdinalIgnoreCase) && trimmed.Contains("riot", StringComparison.OrdinalIgnoreCase)))
                {
                    changed = true;
                    continue;
                }

                filtered.Add(line);
            }

            if (!changed) return true;

            File.WriteAllLines(path, filtered, Encoding.UTF8);
            if (flushDns) FlushDns();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Dynamically resolves Riot XMPP chat hosts via DoH and writes a dedicated hosts block
    /// only when OS/Smart-DNS poisons *.chat.si.riotgames.com (breaking TCP 5223 friends list).
    /// Never writes static hardcoded Riot CDN IPs.
    /// </summary>
    public static async Task<(bool Success, int PinnedCount, string Message)> ApplySmartDnsChatFixAsync(
        string? hostsPath = null, bool flushDns = true, CancellationToken ct = default)
    {
        try
        {
            string path = hostsPath ?? HostsPath;
            if (!File.Exists(path)) return (false, 0, "Системный файл hosts не найден.");

            BackupHosts(path);

            using var doh = new GxbrielZapret.Services.Network.DohResolver();
            var entries = new List<(string Ip, string Domain)>();
            foreach (string domain in RegionalChatDomains)
            {
                ct.ThrowIfCancellationRequested();
                var ips = await doh.ResolveAsync(domain, ct).ConfigureAwait(false);
                if (ips.Length > 0 && System.Net.IPAddress.TryParse(ips[0], out var parsed) &&
                    parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    entries.Add((ips[0], domain));
                }
            }

            if (entries.Count == 0)
                return (false, 0, "DoH не смог определить реальные IP для *.chat.si.riotgames.com.");

            RemoveChatDohBlockOnly(path);

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine(ChatDohHeaderTag);
            foreach (var (ip, domain) in entries)
                sb.AppendLine($"{ip,-16} {domain}");
            sb.AppendLine(ChatDohFooterTag);

            File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            if (flushDns) FlushDns();
            return (true, entries.Count, $"DoH-маршрут друзей LoL (XMPP 5223) записан для {entries.Count} регионов ({entries[0].Ip}).");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (false, 0, "Не удалось записать DoH-маршрут чата LoL в hosts (нужны права администратора): " + ex.Message);
        }
    }

    private static void RemoveChatDohBlockOnly(string path)
    {
        if (!File.Exists(path)) return;
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        var filtered = new List<string>(lines.Length);
        bool inBlock = false;
        bool changed = false;
        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.Equals(ChatDohHeaderTag, StringComparison.OrdinalIgnoreCase))
            {
                inBlock = true; changed = true; continue;
            }
            if (trimmed.Equals(ChatDohFooterTag, StringComparison.OrdinalIgnoreCase))
            {
                inBlock = false; changed = true; continue;
            }
            if (inBlock) { changed = true; continue; }
            filtered.Add(line);
        }
        if (changed) File.WriteAllLines(path, filtered, Encoding.UTF8);
    }

    public static void FlushDns()
    {
        try
        {
            DnsFlushResolverCache();
        }
        catch { }
    }
}

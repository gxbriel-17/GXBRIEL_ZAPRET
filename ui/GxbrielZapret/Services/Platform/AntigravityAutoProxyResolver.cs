using Microsoft.Win32;

namespace GxbrielZapret.Services.Platform;

/// <summary>
/// Choose an existing user-controlled proxy for a newly launched Antigravity process.
/// Inspired by the auto/on/off workflow in agy-unlock-mini; no third-party source copied.
/// Does not modify executables, account eligibility, system proxy, or OAuth state.
/// </summary>
internal static class AntigravityAutoProxyResolver
{
    internal sealed record Selection(string? ProxyUrl, string Source)
    {
        internal bool HasProxy => ProxyUrl is not null;
    }

    internal static Selection Pick(
        string? savedProxy,
        string? inheritedProxy,
        string? windowsProxy,
        IReadOnlyList<LocalProxyCandidate> verifiedLocal)
    {
        foreach (var candidate in new[]
        {
            (Url: savedProxy, Source: "Настроенный прокси GX"),
            (Url: inheritedProxy, Source: "Прокси окружения пользователя"),
            (Url: windowsProxy, Source: "Системный прокси Windows")
        })
        {
            if (TryNormalize(candidate.Url, out string? normalized))
                return new(normalized, candidate.Source);
        }
        // Prefer Agy Unlock's documented default Xray mixed listener only if GX's
        // HTTP CONNECT probe confirms the port really speaks proxy protocol.
        var chosen = verifiedLocal.FirstOrDefault(p =>
                         p.Url.Equals("http://127.0.0.1:8000", StringComparison.OrdinalIgnoreCase))
                     ?? verifiedLocal.FirstOrDefault();
        return chosen is null
            ? new(null, "Авто: доступный прокси не обнаружен")
            : new(chosen.Url, "Авто: " + chosen.Name);
    }

    internal static async Task<Selection> ResolveAsync(CancellationToken ct = default)
    {
        string? inherited = AntigravityProxy.Read() ??
                            Environment.GetEnvironmentVariable("HTTPS_PROXY") ??
                            Environment.GetEnvironmentVariable("https_proxy");
        string? windows = ReadWindowsProxy();
        var preselection = Pick(null, inherited, windows, []);
        if (preselection.HasProxy) return preselection;

        // All probes are bound to localhost and do not modify Windows or any client files.
        var probes = await AntigravityProxyManager.ProbeLocalProxiesAsync(ct).ConfigureAwait(false);
        LocalProxyCandidate[] verified = probes.Where(p => p.Stage == ProxyProbeStage.ProtocolVerified)
            .Select(p => new LocalProxyCandidate(p.Name, p.Url)).ToArray();
        return Pick(null, null, null, verified);
    }

    internal static string? ReadWindowsProxy()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: false);
            if (key?.GetValue("ProxyEnable") is not int enabled || enabled == 0)
                return null;
            string? server = key.GetValue("ProxyServer") as string;
            return ParseWindowsServer(server);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
                                   or IOException or ArgumentException)
        {
            return null;
        }
    }

    internal static string? ParseWindowsServer(string? server)
    {
        if (string.IsNullOrWhiteSpace(server)) return null;
        string input = server.Trim();
        if (!input.Contains('=', StringComparison.Ordinal))
            return TryNormalize(WithScheme(input, "http"), out string? value) ? value : null;

        var entries = input.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string preferred in new[] { "https", "http", "socks" })
        {
            string? match = entries.FirstOrDefault(entry =>
                entry.StartsWith(preferred + "=", StringComparison.OrdinalIgnoreCase));
            if (match is null) continue;
            string raw = match[(preferred.Length + 1)..].Trim();
            if (TryNormalize(WithScheme(raw, preferred == "socks" ? "socks5" : "http"), out string? result))
                return result;
        }
        return null;
    }

    private static string WithScheme(string raw, string scheme) =>
        raw.Contains("://", StringComparison.Ordinal) ? raw : scheme + "://" + raw;

    private static bool TryNormalize(string? candidate, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        try
        {
            Uri uri = AntigravityProxy.Parse(candidate);
            // A URL may contain proxy credentials. Keep them in the child environment,
            // but never put URL details in the public Source/diagnostic string.
            normalized = uri.AbsoluteUri;
            return true;
        }
        catch (ArgumentException) { return false; }
    }
}

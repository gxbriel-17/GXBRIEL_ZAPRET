using System.Collections.Concurrent;
using System.Text;

namespace GxbrielZapret.Services.Telegram;

public enum EndpointProvenance
{
    EmbeddedCatalog,
    UserConfigured,
    DynamicRefresh
}

public enum EndpointTrustState
{
    Trusted,
    Unverified,
    Blocked
}

public sealed record TelegramEndpointEntry(
    string Domain,
    EndpointProvenance Provenance,
    EndpointTrustState TrustState,
    DateTimeOffset AddedAtUtc,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? LastVerifiedUtc = null,
    bool IsLastKnownGood = false)
{
    public bool IsExpired(DateTimeOffset now) =>
        ExpiresAtUtc.HasValue && now >= ExpiresAtUtc.Value;

    public bool IsUsable(DateTimeOffset now) =>
        TrustState == EndpointTrustState.Trusted && !IsExpired(now);
}

/// <summary>
/// Single source of truth for Telegram fronting endpoints with provenance, expiry,
/// trust validation, and last-known-good fallback (no silent trust for arbitrary fronts).
/// </summary>
public sealed class TelegramEndpointCatalog
{
    private const string Suffix = ".co.uk";

    private static readonly string[] EncodedFronts =
    {
        "virkgj.com", "vmmzovy.com", "mkuosckvso.com", "zaewayzmplad.com", "twdmbzcm.com",
        "awzwsldi.com", "clngqrflngqin.com", "tjacxbqtj.com", "bxaxtxmrw.com", "dmohrsgmohcrwb.com",
        "vwbmtmoi.com", "khgrre.com", "ulihssf.com", "tmhqsdqmfpmk.com", "xwuwoqbm.com",
        "orgcnunpj.com", "zhkuldz.com", "zypoljnslxa.com", "efabnxaowuzs.com", "zaftuzsftqdq.com",
    };

    public static IReadOnlyList<string> DefaultFronts { get; } = EncodedFronts.Select(Decode).ToArray();

    private readonly ConcurrentDictionary<string, TelegramEndpointEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public TelegramEndpointCatalog(DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        foreach (string domain in DefaultFronts)
        {
            _entries[domain] = new TelegramEndpointEntry(
                domain,
                EndpointProvenance.EmbeddedCatalog,
                EndpointTrustState.Trusted,
                ts,
                IsLastKnownGood: true);
        }
    }

    public IReadOnlyList<TelegramEndpointEntry> GetUsableEntries(DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        return _entries.Values
            .Where(e => e.IsUsable(ts))
            .OrderByDescending(e => e.IsLastKnownGood)
            .ThenBy(e => e.Provenance)
            .ThenBy(e => e.Domain, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<TelegramEndpointEntry> GetAllEntries() =>
        _entries.Values.OrderBy(e => e.Domain, StringComparer.OrdinalIgnoreCase).ToArray();

    public bool TryAddUserEndpoint(string? domain, bool explicitlyTrusted, DateTimeOffset? now = null)
    {
        if (!IsValidHost(domain)) return false;
        string normalized = domain!.Trim().ToLowerInvariant();
        var ts = now ?? DateTimeOffset.UtcNow;
        _entries[normalized] = new TelegramEndpointEntry(
            normalized,
            EndpointProvenance.UserConfigured,
            explicitlyTrusted ? EndpointTrustState.Trusted : EndpointTrustState.Unverified,
            ts);
        return explicitlyTrusted;
    }

    /// <summary>
    /// Applies a dynamic catalog refresh only when signature/trust validation succeeds.
    /// Rejects untrusted refreshes and preserves last-known-good entries.
    /// </summary>
    public bool TryRefreshDynamicCatalog(
        IEnumerable<string> candidateDomains,
        bool hasValidSignature,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        if (!hasValidSignature || expiresAtUtc <= ts)
            return false;

        var valid = candidateDomains
            .Where(IsValidHost)
            .Select(d => d.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (valid.Length == 0)
            return false;

        foreach (string domain in valid)
        {
            _entries.AddOrUpdate(
                domain,
                _ => new TelegramEndpointEntry(domain, EndpointProvenance.DynamicRefresh, EndpointTrustState.Trusted, ts, expiresAtUtc),
                (_, existing) => existing.TrustState == EndpointTrustState.Blocked
                    ? existing
                    : existing with
                    {
                        Provenance = EndpointProvenance.DynamicRefresh,
                        TrustState = EndpointTrustState.Trusted,
                        ExpiresAtUtc = expiresAtUtc
                    });
        }
        return true;
    }

    public void MarkVerified(string domain, DateTimeOffset? now = null)
    {
        if (!_entries.TryGetValue(domain, out var entry)) return;
        if (entry.TrustState == EndpointTrustState.Blocked) return;
        _entries[domain] = entry with
        {
            TrustState = EndpointTrustState.Trusted,
            LastVerifiedUtc = now ?? DateTimeOffset.UtcNow,
            IsLastKnownGood = true
        };
    }

    public void MarkBlocked(string domain)
    {
        if (!_entries.TryGetValue(domain, out var entry)) return;
        _entries[domain] = entry with { TrustState = EndpointTrustState.Blocked, IsLastKnownGood = false };
    }

    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string trimmed = host.Trim();
        if (trimmed.Length > 253 || trimmed.Contains(' ') || trimmed.Contains('/') || trimmed.Contains(':'))
            return false;
        return Uri.CheckHostName(trimmed) == UriHostNameType.Dns && trimmed.Contains('.');
    }

    private static string Decode(string s)
    {
        if (!s.EndsWith(".com", StringComparison.Ordinal)) return s;
        string p = s[..^4];
        int n = p.Count(char.IsLetter);
        var sb = new StringBuilder(p.Length);
        foreach (char c in p)
        {
            if (char.IsLetter(c))
            {
                int b = c > '`' ? 97 : 65;
                sb.Append((char)(((c - b - n) % 26 + 26) % 26 + b));
            }
            else sb.Append(c);
        }
        return sb.ToString() + Suffix;
    }
}

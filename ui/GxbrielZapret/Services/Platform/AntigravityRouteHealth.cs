using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace GxbrielZapret.Services.Platform;

internal enum RouteOutcomeKind
{
    Unknown,
    ModelResponseVerified,
    RegionDenied,
    TlsFail,
    Timeout,
    AuthOrQuota
}

internal sealed record RouteHealthRecord(
    string RouteId,
    string NetworkFingerprint,
    RouteOutcomeKind Outcome,
    DateTime TimestampUtc,
    DateTime CooldownUntilUtc,
    int ConsecutiveFailures);

/// <summary>
/// Tracks per-route, per-network model & transport outcomes for Antigravity routing (GXB-191).
/// Never promotes TLS_PASS + REGION_DENIED to verified; guards against stale out-of-order log events.
/// </summary>
internal sealed class AntigravityRouteHealth
{
    private readonly ConcurrentDictionary<string, RouteHealthRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _verifiedTtl;
    private readonly TimeSpan _baseCooldown;
    private readonly TimeSpan _maxCooldown;

    internal AntigravityRouteHealth(
        TimeSpan? verifiedTtl = null,
        TimeSpan? baseCooldown = null,
        TimeSpan? maxCooldown = null)
    {
        _verifiedTtl = verifiedTtl ?? TimeSpan.FromMinutes(30);
        _baseCooldown = baseCooldown ?? TimeSpan.FromSeconds(30);
        _maxCooldown = maxCooldown ?? TimeSpan.FromMinutes(10);
    }

    private static string Key(string routeId, string networkFingerprint) => $"{networkFingerprint}::{routeId}";

    internal void RecordOutcome(string routeId, string networkFingerprint, RouteOutcomeKind outcome, DateTime? eventUtc = null)
    {
        if (string.IsNullOrWhiteSpace(routeId)) return;
        string net = string.IsNullOrWhiteSpace(networkFingerprint) ? "default" : networkFingerprint;
        DateTime now = eventUtc ?? DateTime.UtcNow;
        string key = Key(routeId, net);

        _records.AddOrUpdate(
            key,
            _ => BuildRecord(routeId, net, outcome, now, existing: null),
            (_, existing) =>
            {
                // Guard against stale/out-of-order log events overwriting a fresher verified state.
                if (now < existing.TimestampUtc && existing.Outcome == RouteOutcomeKind.ModelResponseVerified)
                    return existing;
                return BuildRecord(routeId, net, outcome, now, existing);
            });
    }

    private RouteHealthRecord BuildRecord(string routeId, string net, RouteOutcomeKind outcome, DateTime now, RouteHealthRecord? existing)
    {
        if (outcome == RouteOutcomeKind.ModelResponseVerified)
            return new RouteHealthRecord(routeId, net, outcome, now, DateTime.MinValue, 0);

        if (outcome is RouteOutcomeKind.RegionDenied or RouteOutcomeKind.TlsFail or RouteOutcomeKind.Timeout)
        {
            int failures = (existing?.ConsecutiveFailures ?? 0) + 1;
            double multiplier = Math.Pow(2, Math.Min(failures - 1, 5));
            var cooldown = TimeSpan.FromMilliseconds(Math.Min(_baseCooldown.TotalMilliseconds * multiplier, _maxCooldown.TotalMilliseconds));
            return new RouteHealthRecord(routeId, net, outcome, now, now + cooldown, failures);
        }

        // AuthOrQuota: do not poison the route itself with a transport cooldown.
        return new RouteHealthRecord(routeId, net, outcome, now, DateTime.MinValue, existing?.ConsecutiveFailures ?? 0);
    }

    internal RouteHealthRecord? GetRecord(string routeId, string networkFingerprint)
    {
        string net = string.IsNullOrWhiteSpace(networkFingerprint) ? "default" : networkFingerprint;
        return _records.TryGetValue(Key(routeId, net), out var rec) ? rec : null;
    }

    internal bool IsVerified(string routeId, string networkFingerprint, DateTime? utcNow = null)
    {
        var rec = GetRecord(routeId, networkFingerprint);
        if (rec is null || rec.Outcome != RouteOutcomeKind.ModelResponseVerified) return false;
        return (utcNow ?? DateTime.UtcNow) - rec.TimestampUtc <= _verifiedTtl;
    }

    internal string? SelectPreferredRoute(IReadOnlyList<string> routeIds, string networkFingerprint, DateTime? utcNow = null)
    {
        if (routeIds.Count == 0) return null;
        DateTime now = utcNow ?? DateTime.UtcNow;

        // 1. Prefer a fresh model-verified route on the current network.
        foreach (string id in routeIds)
        {
            if (IsVerified(id, networkFingerprint, now))
                return id;
        }

        // 2. Otherwise pick the first route not currently in cooldown.
        foreach (string id in routeIds)
        {
            var rec = GetRecord(id, networkFingerprint);
            if (rec is null || rec.CooldownUntilUtc <= now)
                return id;
        }

        // 3. Bounded fallback: pick the route whose cooldown expires earliest.
        return routeIds
            .OrderBy(id => GetRecord(id, networkFingerprint)?.CooldownUntilUtc ?? DateTime.MinValue)
            .First();
    }
}

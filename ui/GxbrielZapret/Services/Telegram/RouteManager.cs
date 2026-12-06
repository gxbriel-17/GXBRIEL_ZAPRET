using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GxbrielZapret.Localization;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Services.Telegram;

/// <summary>
/// Status of an upstream Telegram routing endpoint.
/// </summary>
public enum RouteState
{
    Unknown,
    Healthy,
    Degraded,
    Cooldown,
    Dead
}

/// <summary>
/// Tracks runtime performance, health scoring, and failover state for a single Telegram route.
/// </summary>
public sealed class RouteItem
{
    public string Key { get; }
    public string DisplayName { get; }
    public bool IsDirect { get; }
    public string BaseDomain { get; }

    public RouteState State { get; internal set; } = RouteState.Unknown;
    public double HealthScore { get; internal set; } = 50.0;
    public long LatencyMs { get; internal set; }
    public long TimeToFirstDataMs { get; internal set; }
    public int ConsecutiveFailures { get; internal set; }
    public int ConsecutiveSuccesses { get; internal set; }
    public int Http429Count { get; internal set; }
    public long CooldownUntilTick { get; internal set; }

    public long TotalBytesIn { get; internal set; }
    public long TotalBytesOut { get; internal set; }
    public int RelayedSessions { get; internal set; }
    public int FailedSessions { get; internal set; }

    public DateTime LastUsedUtc { get; internal set; } = DateTime.MinValue;
    public DateTime LastSuccessUtc { get; internal set; } = DateTime.MinValue;
    public DateTime LastFailureUtc { get; internal set; } = DateTime.MinValue;

    public RouteItem(string key, string displayName, bool isDirect, string baseDomain)
    {
        Key = key;
        DisplayName = displayName;
        IsDirect = isDirect;
        BaseDomain = baseDomain;
    }

    public bool IsCooling => Environment.TickCount64 < CooldownUntilTick;
    public bool IsVerified => ConsecutiveSuccesses > 0 && TotalBytesIn > 0;

    public void RefreshState()
    {
        if (IsCooling)
        {
            State = RouteState.Cooldown;
        }
        else if (ConsecutiveFailures >= 3)
        {
            State = RouteState.Dead;
        }
        else if (ConsecutiveFailures > 0 || (ConsecutiveSuccesses > 0 && (HealthScore < 50.0 || LatencyMs > 800)))
        {
            State = RouteState.Degraded;
        }
        else if (ConsecutiveSuccesses > 0)
        {
            State = RouteState.Healthy;
        }
        else
        {
            State = RouteState.Unknown;
        }
    }
}

/// <summary>
/// Intelligent route balancer and failover manager for Telegram MTProto-over-WSS proxies.
/// Manages parallel candidate probing, adaptive health scoring, 429 exponential backoff,
/// hysteresis, and separate optimization for CHAT vs MEDIA traffic lanes.
/// </summary>
public sealed class RouteManager
{
    private const string Suffix = ".co.uk";
    public const string DirectKey = "direct";

    private static readonly string[] EncodedFronts =
    {
        "virkgj.com", "vmmzovy.com", "mkuosckvso.com", "zaewayzmplad.com", "twdmbzcm.com",
        "awzwsldi.com", "clngqrflngqin.com", "tjacxbqtj.com", "bxaxtxmrw.com", "dmohrsgmohcrwb.com",
        "vwbmtmoi.com", "khgrre.com", "ulihssf.com", "tmhqsdqmfpmk.com", "xwuwoqbm.com",
        "orgcnunpj.com", "zhkuldz.com", "zypoljnslxa.com", "efabnxaowuzs.com", "zaftuzsftqdq.com",
    };

    private readonly List<string> _baseDomains;
    private readonly ConcurrentDictionary<string, RouteItem> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _stickyRoute = new(StringComparer.OrdinalIgnoreCase); // "dc|lane" -> routeKey
    private readonly ConcurrentDictionary<string, (int Successes, int Failures, long CooldownUntilTick)> _laneHealth = new(StringComparer.OrdinalIgnoreCase);
    private int _mediaRoundRobin;
    private int _routeSwitchCount;

    public int RouteSwitchCount => Volatile.Read(ref _routeSwitchCount);
    public IReadOnlyList<string> AllBaseDomains => _baseDomains;

    public RouteManager()
    {
        _baseDomains = EncodedFronts.Select(Decode).ToList();

        // Seed Direct route as Unknown until verified by a real network relay
        _routes[DirectKey] = new RouteItem(DirectKey, "Direct DC (149.154.167.220)", isDirect: true, baseDomain: "web.telegram.org")
        {
            HealthScore = 60.0
        };

        // Seed Cloudflare front routes as Unknown until verified
        foreach (string domain in _baseDomains)
        {
            _routes[domain] = new RouteItem(domain, $"CF Worker ({domain})", isDirect: false, baseDomain: domain)
            {
                HealthScore = 50.0
            };
        }
    }

    public IReadOnlyCollection<RouteItem> GetAllRoutes() => _routes.Values.ToList();

    public RouteItem GetOrCreateRoute(string key)
    {
        return _routes.GetOrAdd(key, k => new RouteItem(k, k, isDirect: k == DirectKey, baseDomain: k));
    }

    /// <summary>
    /// Gets ranked candidate routes for a given DC and lane.
    /// CHAT lane prefers Direct route when healthy, falling back to top Cloudflare fronts.
    /// MEDIA lane prefers healthy Cloudflare fronts spread across workers, falling back to Direct.
    /// </summary>
    public IEnumerable<RouteItem> GetCandidates(int dc, bool isMedia, Func<int, string, bool, bool>? isRouteCooling = null)
    {
        string laneKey = isMedia ? "m" : "c";
        var direct = _routes[DirectKey];
        direct.RefreshState();
        bool directExternalCooling = isRouteCooling?.Invoke(dc, RouteManager.DirectKey, isMedia) == true;
        bool directActive = !directExternalCooling && direct.State is RouteState.Healthy or RouteState.Unknown or RouteState.Degraded;

        var fronts = _baseDomains
            .Select(d => _routes[d])
            .ToList();

        foreach (var f in fronts) f.RefreshState();
        bool IsFrontCooling(RouteItem f) => f.State is RouteState.Cooldown or RouteState.Dead ||
            IsLaneCooling(f.Key, dc, isMedia) ||
            (isRouteCooling?.Invoke(dc, f.BaseDomain, isMedia) == true);

        static int TierRank(RouteItem r) => r.State switch
        {
            RouteState.Healthy => 0,
            RouteState.Unknown => 1,
            RouteState.Degraded => 2,
            _ => 3
        };

        // 1. CHAT Lane
        if (!isMedia)
        {
            // If direct is not cooling/dead, try it first for CHAT
            if (directActive && !IsLaneCooling(DirectKey, dc, isMedia))
            {
                yield return direct;
            }

            // Next: verified Healthy routes first, then Unknown, then Degraded (excluding cooled routes)
            string sticky = _stickyRoute.GetOrAdd($"{dc}|{laneKey}", _ => fronts[Random.Shared.Next(fronts.Count)].Key);
            var rankedFronts = fronts
                .Where(f => !IsFrontCooling(f))
                .OrderBy(TierRank)
                .ThenByDescending(f => f.Key == sticky ? f.HealthScore + 15.0 : f.HealthScore)
                .ToList();

            foreach (var f in rankedFronts) yield return f;

            // Direct as fallback if it was in cooldown
            if (!directActive)
            {
                yield return direct;
            }

            // Cooldown/dead fronts last (so complete blackout still has retry candidates)
            foreach (var f in fronts.Where(IsFrontCooling).OrderByDescending(f => f.HealthScore))
            {
                yield return f;
            }
        }
        // 2. MEDIA Lane
        else
        {
            var availableFronts = fronts
                .Where(f => !IsFrontCooling(f))
                .OrderBy(TierRank)
                .ThenByDescending(f => f.HealthScore)
                .ToList();

            var verifiedFronts = availableFronts.Where(f => f.State == RouteState.Healthy).ToList();
            if (verifiedFronts.Count > 0)
            {
                int startVerified = (int)((uint)Interlocked.Increment(ref _mediaRoundRobin) % (uint)verifiedFronts.Count);
                for (int i = 0; i < verifiedFronts.Count; i++)
                {
                    yield return verifiedFronts[(startVerified + i) % verifiedFronts.Count];
                }
            }

            var unverifiedFronts = availableFronts.Where(f => f.State != RouteState.Healthy).ToList();
            if (unverifiedFronts.Count > 0)
            {
                int startUnverified = (int)((uint)Interlocked.Increment(ref _mediaRoundRobin) % (uint)unverifiedFronts.Count);
                for (int i = 0; i < unverifiedFronts.Count; i++)
                {
                    yield return unverifiedFronts[(startUnverified + i) % unverifiedFronts.Count];
                }
            }

            // Direct route as fallback for media
            yield return direct;

            // Cooldown fronts if everything else failed
            foreach (var f in fronts.Where(IsFrontCooling).OrderByDescending(f => f.HealthScore))
            {
                yield return f;
            }
        }
    }

    /// <summary>
    /// Executes fast parallel probing of top candidates to find the fastest reachable upstream.
    /// </summary>
    public async Task<RouteItem?> ProbeBestRouteAsync(int dc, bool isMedia, DohResolver doh, TimeSpan timeout, CancellationToken ct)
    {
        var candidates = GetCandidates(dc, isMedia).Take(4).ToList();
        var tasks = candidates.Select(async route =>
        {
            try
            {
                long start = Environment.TickCount64;
                if (route.IsDirect)
                {
                    if (!TgProxyProto.DcRedirects.TryGetValue(dc, out string? ip)) return (route, ok: false, latency: 9999);
                    string domain = $"kws{dc}.web.telegram.org";
                    var r = await TgWebSocket.ConnectAsync(ip, domain, timeout, sni: domain, ct: ct);
                    if (r.Ok)
                    {
                        bool relayOk = await TgProxyProto.ProbeRelayAsync(r.Ws!, dc, ct);
                        await r.Ws!.CloseAsync();
                        if (relayOk)
                        {
                            long lat = Environment.TickCount64 - start;
                            return (route, ok: true, latency: lat);
                        }
                    }
                }
                else
                {
                    string domain = $"kws{dc}.{route.BaseDomain}";
                    string[] ips = await doh.ResolveAsync(domain, ct);
                    string host = ips.Length > 0 ? ips[0] : (await TryOsResolveAsync(domain, ct) ?? "");
                    if (string.IsNullOrEmpty(host)) return (route, ok: false, latency: 9999);

                    var r = await TgWebSocket.ConnectAsync(host, domain, timeout, sni: domain, ct: ct);
                    if (r.Ok)
                    {
                        bool relayOk = await TgProxyProto.ProbeRelayAsync(r.Ws!, dc, ct);
                        await r.Ws!.CloseAsync();
                        if (relayOk)
                        {
                            long lat = Environment.TickCount64 - start;
                            return (route, ok: true, latency: lat);
                        }
                    }
                }
            }
            catch { /* probe timeout or connection error */ }
            return (route, ok: false, latency: 9999);
        });

        var results = await Task.WhenAll(tasks);
        var winner = results.Where(r => r.ok).OrderBy(r => r.latency).FirstOrDefault();

        if (winner.ok && winner.route != null)
        {
            RecordSuccess(winner.route.Key, winner.latency, winner.latency + 50, 0, 0);
            return winner.route;
        }

        return null;
    }

    public void RecordSuccess(string routeKey, long latencyMs, long ttfbMs, long bytesIn, long bytesOut)
    {
        if (!_routes.TryGetValue(routeKey, out var route)) return;

        lock (route)
        {
            route.ConsecutiveSuccesses++;
            route.ConsecutiveFailures = 0;
            route.LastSuccessUtc = DateTime.UtcNow;
            route.LastUsedUtc = DateTime.UtcNow;
            route.RelayedSessions++;
            route.TotalBytesIn += bytesIn;
            route.TotalBytesOut += bytesOut;

            if (latencyMs > 0)
            {
                route.LatencyMs = route.LatencyMs <= 0 ? latencyMs : (long)(route.LatencyMs * 0.7 + latencyMs * 0.3);
            }
            if (ttfbMs > 0)
            {
                route.TimeToFirstDataMs = route.TimeToFirstDataMs <= 0 ? ttfbMs : (long)(route.TimeToFirstDataMs * 0.7 + ttfbMs * 0.3);
            }

            // Recover health score meaningfully after verified relay (starts from 85+ when previously Unknown)
            route.HealthScore = Math.Min(100.0, Math.Max(85.0, route.HealthScore + 10.0));
            route.CooldownUntilTick = 0;
            route.RefreshState();
        }
    }

    public void RecordFailure(string routeKey, string reason, int httpStatus = 0)
    {
        if (!_routes.TryGetValue(routeKey, out var route)) return;

        lock (route)
        {
            route.ConsecutiveFailures++;
            route.ConsecutiveSuccesses = 0;
            route.LastFailureUtc = DateTime.UtcNow;
            route.FailedSessions++;

            // Handle HTTP 429 rate limit with exponential backoff
            if (httpStatus == 429)
            {
                route.Http429Count++;
                int backoffSec = Math.Min(300, 30 * (1 << Math.Min(4, route.Http429Count - 1)));
                route.CooldownUntilTick = Environment.TickCount64 + (backoffSec * 1000L);
                route.HealthScore = Math.Max(10.0, route.HealthScore - 20.0);
            }
            // Dead front (no data response within 10s)
            else if (reason == "DeadFront")
            {
                route.CooldownUntilTick = Environment.TickCount64 + 45_000L;
                route.HealthScore = Math.Max(10.0, route.HealthScore - 30.0);
            }
            // Flaky death (connection dropped immediately < 6s)
            else if (reason == "FlakyDeath")
            {
                route.CooldownUntilTick = Environment.TickCount64 + 20_000L;
                route.HealthScore = Math.Max(15.0, route.HealthScore - 15.0);
            }
            // Connect timeout / TLS failure
            else
            {
                route.CooldownUntilTick = Environment.TickCount64 + (route.IsDirect ? 60_000L : 30_000L);
                route.HealthScore = Math.Max(10.0, route.HealthScore - 20.0);
            }

            route.RefreshState();
            Interlocked.Increment(ref _routeSwitchCount);
        }
    }

    private static async Task<string?> TryOsResolveAsync(string host, CancellationToken ct)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct);
            foreach (var a in addrs)
                if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
            return addrs.Length > 0 ? addrs[0].ToString() : null;
        }
        catch { return null; }
    }

    private static string LaneKey(string key, int dc, bool isMedia) => $"{dc}|{(isMedia ? 'm' : 'c')}|{key}";

    public void RecordLaneSuccess(string key, int dc, bool isMedia)
    {
        string lk = LaneKey(key, dc, isMedia);
        _laneHealth.AddOrUpdate(lk, _ => (1, 0, 0), (_, cur) => (cur.Successes + 1, 0, 0));
    }

    public void RecordLaneFailure(string key, int dc, bool isMedia, bool isHttp429 = false)
    {
        string lk = LaneKey(key, dc, isMedia);
        _laneHealth.AddOrUpdate(
            lk,
            _ => (0, 1, Environment.TickCount64 + (isHttp429 ? 45_000L : 20_000L)),
            (_, cur) =>
            {
                int fails = cur.Failures + 1;
                long cooldownMs = isHttp429 ? Math.Min(300_000L, 45_000L * fails) : Math.Min(180_000L, 15_000L * fails);
                return (cur.Successes, fails, Environment.TickCount64 + cooldownMs);
            });
    }

    public bool IsLaneCooling(string key, int dc, bool isMedia)
    {
        return _laneHealth.TryGetValue(LaneKey(key, dc, isMedia), out var entry) &&
               Environment.TickCount64 < entry.CooldownUntilTick;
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

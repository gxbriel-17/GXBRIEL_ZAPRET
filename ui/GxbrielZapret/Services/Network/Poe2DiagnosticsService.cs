using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace GxbrielZapret.Services.Network;

public sealed record Poe2TcpConnection(string ProcessName, string RemoteAddress, int RemotePort, TcpState State);

public sealed record Poe2ProbeSample(bool Success, long LatencyMs, string Detail);

public sealed record Poe2DiagnosticsReport(
    bool GameRunning,
    IReadOnlyList<Poe2TcpConnection> Connections,
    IReadOnlyList<string> InstanceAddresses,
    IReadOnlyList<Poe2ProbeSample> Samples,
    string? TraceRoute,
    string Summary,
    DateTimeOffset Timestamp)
{
    public int Sent => Samples.Count;
    public int Received => Samples.Count(s => s.Success);
    public int Lost => Sent - Received;
    public double LossPercent => Sent == 0 ? 0 : Lost * 100d / Sent;
    public double? AverageLatencyMs => Received == 0 ? null : Samples.Where(s => s.Success).Average(s => s.LatencyMs);
}

/// <summary>
/// Opt-in diagnostics for Path of Exile 2. It observes the local TCP table and
/// probes the actual remote endpoints. It does not change routes or packet flow.
/// </summary>
public sealed class Poe2DiagnosticsService
{
    public const string GroupName = "Path of Exile 2";
    public static readonly string[] ProcessNames = ["PathOfExileSteam", "PathOfExile", "PathOfExile_x64"];
    private readonly Func<IReadOnlyList<Poe2TcpConnection>> _connections;
    private readonly Func<string, CancellationToken, Task<(bool ok, long ms)>> _ping;

    public Poe2DiagnosticsService()
        : this(FindConnections, NetProbe.PingAsync) { }

    internal Poe2DiagnosticsService(
        Func<IReadOnlyList<Poe2TcpConnection>> connections,
        Func<string, CancellationToken, Task<(bool ok, long ms)>> ping)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _ping = ping ?? throw new ArgumentNullException(nameof(ping));
    }

    public static bool IsPoe2ProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var normalized = Path.GetFileNameWithoutExtension(name.Trim());
        return ProcessNames.Any(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<Poe2TcpConnection> FindConnections()
    {
        var result = new List<Poe2TcpConnection>();
        IPGlobalProperties props;
        try { props = IPGlobalProperties.GetIPGlobalProperties(); }
        catch { return result; }
        foreach (var connection in props.GetActiveTcpConnections())
        {
            if (connection.RemoteEndPoint.Port <= 0 || connection.State is TcpState.Listen or TcpState.Closed) continue;
            // The system TCP table has no process owner. We retain endpoints and
            // label them as observed system connections for honest diagnostics.
            result.Add(new Poe2TcpConnection("system-tcp-table", connection.RemoteEndPoint.Address.ToString(), connection.RemoteEndPoint.Port, connection.State));
        }
        return result;
    }

    public async Task<Poe2DiagnosticsReport> CheckAsync(int samples = 5, CancellationToken ct = default)
    {
        samples = Math.Clamp(samples, 1, 20);
        var connections = _connections();
        var addresses = connections.Select(c => c.RemoteAddress)
            .Where(address => IPAddress.TryParse(address, out _))
            .Where(address => !IPAddress.IsLoopback(IPAddress.Parse(address)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var gameRunning = IsGameRunning();
        var target = addresses.FirstOrDefault();
        var probes = new List<Poe2ProbeSample>();
        if (target is not null)
        {
            for (var i = 0; i < samples; i++)
            {
                ct.ThrowIfCancellationRequested();
                (bool ok, long ms) = await _ping(target, ct).ConfigureAwait(false);
                probes.Add(new Poe2ProbeSample(ok, ms, ok ? "ICMP OK" : "ICMP timeout"));
            }
        }
        var summary = BuildSummary(gameRunning, connections.Count, target, probes);
        return new Poe2DiagnosticsReport(gameRunning, connections, addresses, probes, null, summary, DateTimeOffset.UtcNow);
    }

    internal static string BuildSummary(bool gameRunning, int connectionCount, string? target, IReadOnlyList<Poe2ProbeSample> probes)
    {
        if (!gameRunning && connectionCount == 0) return "PoE 2 не запущен или игровые соединения ещё не обнаружены.";
        if (target is null) return $"Обнаружено соединений: {connectionCount}, IP игрового инстанса не определён.";
        var received = probes.Count(p => p.Success);
        var loss = probes.Count == 0 ? 0 : (probes.Count - received) * 100d / probes.Count;
        var avg = received == 0 ? "нет ответа" : $"{probes.Where(p => p.Success).Average(p => p.LatencyMs):F0} мс";
        return $"Инстанс {target}: {avg}, потери {loss:F0}%, соединений {connectionCount}. Это диагностика маршрута, причина лага требует сравнения замеров.";
    }

    private static bool IsGameRunning()
    {
        try { return ProcessNames.Any(name => Process.GetProcessesByName(name).Length > 0); }
        catch { return false; }
    }
}

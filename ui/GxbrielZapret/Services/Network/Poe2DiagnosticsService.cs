using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GxbrielZapret.Services.Network;

public enum Poe2ProbableCause
{
    Unknown,
    Healthy,
    LocalDnsProxyConflict,
    AuthPortBlocked,
    TransitOrServerSpike,
    ServerOrRouteUnreachable
}

public sealed record Poe2EndpointSample(
    string RemoteAddress,
    int RemotePort,
    string State,
    bool IsAuthPort,
    bool IsInstancePort);

public sealed record Poe2LogEvent(
    DateTimeOffset? Timestamp,
    string Kind,
    string TargetHostOrIp,
    int? Port,
    string RawLine);

public sealed record Poe2ProbeSample(
    DateTimeOffset Timestamp,
    string TargetAddress,
    int TargetPort,
    long LatencyMs,
    bool Succeeded,
    bool IsSpike,
    string? Error = null);

public sealed record Poe2HopSample(
    int Hop,
    string Address,
    long? LatencyMs,
    bool TimedOut);

public sealed record Poe2DiagnosticsReport(
    bool GameRunning,
    IReadOnlyList<int> GamePids,
    IReadOnlyList<Poe2EndpointSample> ActiveConnections,
    Poe2LogEvent? LastLogEvent,
    string? DetectedInstanceAddress,
    int? DetectedInstancePort,
    IReadOnlyList<Poe2ProbeSample> Samples,
    long? MinLatencyMs,
    long? AvgLatencyMs,
    long? MaxLatencyMs,
    int SpikeCount,
    int CriticalSpikeCount,
    bool HasLocalDnsProxy,
    bool ZapretRunning,
    Poe2ProbableCause ProbableCause,
    string Summary);

/// <summary>
/// Diagnostics profile for Path of Exile 2:
/// detects active game processes and instance endpoints, parses Client.txt,
/// measures TCP RTT spikes (including 2000-5000 ms stalls), and identifies probable causes.
/// </summary>
public sealed partial class Poe2DiagnosticsService
{
    public const int AuthPort = 21261;
    public const int SpikeThresholdMs = 500;
    public const int CriticalSpikeThresholdMs = 2000;

    private static readonly string[] GameProcessNames =
    [
        "PathOfExileSteam",
        "PathOfExile",
        "PathOfExile_x64",
        "PathOfExile2",
        "PathOfExile2Steam",
        "PathOfExile2_x64"
    ];

    [GeneratedRegex(@"^(\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}:\d{2})\s+.*Async connecting to\s+([^\s:]+):(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthConnectRegex();

    [GeneratedRegex(@"^(\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}:\d{2})\s+.*Connecting to instance server at\s+([^\s:]+):(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex InstanceConnectRegex();

    [GeneratedRegex(@"^(\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}:\d{2})\s+.*(?:Ошибка подключения к серверу авторизации|Failed to connect to instance|Abnormal disconnection)", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionErrorRegex();

    public static IReadOnlyList<int> DetectGamePids()
    {
        var pids = new List<int>();
        foreach (string name in GameProcessNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    using (proc)
                    {
                        pids.Add(proc.Id);
                    }
                }
            }
            catch
            {
                // Ignore inaccessible processes.
            }
        }
        return pids;
    }

    public static IReadOnlyList<Poe2LogEvent> ParseClientLogLines(IEnumerable<string> lines)
    {
        var events = new List<Poe2LogEvent>();
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var instanceMatch = InstanceConnectRegex().Match(line);
            if (instanceMatch.Success)
            {
                events.Add(new Poe2LogEvent(
                    ParseLogTimestamp(instanceMatch.Groups[1].Value),
                    "InstanceConnect",
                    instanceMatch.Groups[2].Value,
                    int.TryParse(instanceMatch.Groups[3].Value, out int p) ? p : null,
                    line));
                continue;
            }

            var authMatch = AuthConnectRegex().Match(line);
            if (authMatch.Success)
            {
                events.Add(new Poe2LogEvent(
                    ParseLogTimestamp(authMatch.Groups[1].Value),
                    "AuthConnect",
                    authMatch.Groups[2].Value,
                    int.TryParse(authMatch.Groups[3].Value, out int p) ? p : null,
                    line));
                continue;
            }

            var errMatch = ConnectionErrorRegex().Match(line);
            if (errMatch.Success)
            {
                events.Add(new Poe2LogEvent(
                    ParseLogTimestamp(errMatch.Groups[1].Value),
                    "ConnectionError",
                    string.Empty,
                    null,
                    line));
            }
        }
        return events;
    }

    public static IReadOnlyList<Poe2LogEvent> ReadRecentClientLogEvents(string clientLogPath, int tailLines = 200)
    {
        if (string.IsNullOrWhiteSpace(clientLogPath) || !File.Exists(clientLogPath))
            return [];

        try
        {
            using var fs = new FileStream(clientLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            var queue = new Queue<string>(tailLines);
            while (sr.ReadLine() is { } line)
            {
                if (queue.Count == tailLines)
                    queue.Dequeue();
                queue.Enqueue(line);
            }
            return ParseClientLogLines(queue);
        }
        catch
        {
            return [];
        }
    }

    public static bool HasLocalLoopbackDnsProxy()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                var props = nic.GetIPProperties();
                foreach (var dns in props.DnsAddresses)
                {
                    if (dns.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string ip = dns.ToString();
                        if (ip.StartsWith("127.", StringComparison.Ordinal))
                            return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore network interface enumeration errors.
        }
        return false;
    }

    public static async Task<Poe2ProbeSample> ProbeTcpLatencyAsync(
        string hostOrIp,
        int port,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var client = new TcpClient();
            await client.ConnectAsync(hostOrIp, port, cts.Token).ConfigureAwait(false);
            sw.Stop();
            long ms = sw.ElapsedMilliseconds;
            return new Poe2ProbeSample(
                DateTimeOffset.UtcNow,
                hostOrIp,
                port,
                ms,
                Succeeded: true,
                IsSpike: ms >= SpikeThresholdMs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            sw.Stop();
            return new Poe2ProbeSample(
                DateTimeOffset.UtcNow,
                hostOrIp,
                port,
                sw.ElapsedMilliseconds,
                Succeeded: false,
                IsSpike: false,
                Error: ex.Message);
        }
    }

    public static Poe2ProbableCause AnalyzeCause(
        IReadOnlyList<Poe2ProbeSample> samples,
        bool hasLocalDnsProxy,
        bool authStuckSynSent)
    {
        if (hasLocalDnsProxy && authStuckSynSent)
            return Poe2ProbableCause.LocalDnsProxyConflict;

        if (authStuckSynSent)
            return Poe2ProbableCause.AuthPortBlocked;

        if (samples.Count == 0)
            return hasLocalDnsProxy ? Poe2ProbableCause.LocalDnsProxyConflict : Poe2ProbableCause.Unknown;

        bool anyFailed = samples.Any(s => !s.Succeeded);
        bool allFailed = samples.All(s => !s.Succeeded);
        if (allFailed)
            return Poe2ProbableCause.ServerOrRouteUnreachable;

        bool hasCriticalSpike = samples.Any(s => s.LatencyMs >= CriticalSpikeThresholdMs || !s.Succeeded);
        if (hasCriticalSpike || anyFailed || samples.Any(s => s.IsSpike))
            return Poe2ProbableCause.TransitOrServerSpike;

        return Poe2ProbableCause.Healthy;
    }

    public static string BuildSummary(
        Poe2ProbableCause cause,
        long? avgLatencyMs,
        long? maxLatencyMs,
        int spikeCount,
        int criticalSpikeCount)
    {
        return cause switch
        {
            Poe2ProbableCause.LocalDnsProxyConflict =>
                "Обнаружен локальный DNS-прокси (127.x.x.x) и зависание подключения к порту авторизации 21261 (SynSent). Вероятно, прокси подменяет DNS для доменов PoE 2, но не пропускает игровой порт.",
            Poe2ProbableCause.AuthPortBlocked =>
                "Подключение к серверу авторизации PoE 2 (порт 21261) зависает в SynSent. Возможна блокировка порта провайдером, фаерволом или маршрутом.",
            Poe2ProbableCause.ServerOrRouteUnreachable =>
                "Сервер инстанса/авторизации PoE 2 не отвечает на TCP-подключения.",
            Poe2ProbableCause.TransitOrServerSpike =>
                $"Зафиксированы скачки задержки (спайков >= {SpikeThresholdMs} мс: {spikeCount}, критических >= {CriticalSpikeThresholdMs} мс: {criticalSpikeCount}, макс: {maxLatencyMs} мс, среднее: {avgLatencyMs} мс). Проблема вероятнее всего на участке транзита или на стороне сервера GGG.",
            Poe2ProbableCause.Healthy =>
                $"Соединение с PoE 2 стабильно (среднее: {avgLatencyMs} мс, макс: {maxLatencyMs} мс).",
            _ =>
                "Недостаточно данных для определения причины. Запустите PoE 2 или укажите адрес инстанса для замера."
        };
    }

    private static DateTimeOffset? ParseLogTimestamp(string raw)
    {
        return DateTimeOffset.TryParseExact(
            raw,
            "yyyy/MM/dd HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var dt)
            ? dt
            : null;
    }

    public static async Task<IReadOnlyList<Poe2HopSample>> TraceHopsAsync(
        string hostOrIp,
        int maxHops = 12,
        int timeoutMs = 1000,
        CancellationToken ct = default)
    {
        var hops = new List<Poe2HopSample>(maxHops);
        using var ping = new Ping();
        byte[] buffer = new byte[32];

        for (int ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var options = new PingOptions(ttl, dontFragment: true);
            try
            {
                var reply = await ping.SendPingAsync(hostOrIp, timeoutMs, buffer, options).WaitAsync(ct).ConfigureAwait(false);
                if (reply.Status is IPStatus.Success or IPStatus.TtlExpired)
                {
                    hops.Add(new Poe2HopSample(ttl, reply.Address?.ToString() ?? "*", reply.RoundtripTime, false));
                    if (reply.Status == IPStatus.Success)
                        break;
                }
                else
                {
                    hops.Add(new Poe2HopSample(ttl, "*", null, true));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                hops.Add(new Poe2HopSample(ttl, "*", null, true));
            }
        }

        return hops;
    }

    public static string FormatTraceSummary(IReadOnlyList<Poe2HopSample> hops)
    {
        if (hops.Count == 0) return "Трассировка не дала результатов.";
        var parts = hops.Select(h => h.TimedOut ? $"{h.Hop}:*" : $"{h.Hop}:{h.Address}({h.LatencyMs}мс)");
        return string.Join(" → ", parts);
    }
}

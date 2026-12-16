using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace GxbrielZapret.Services.Telegram;

public enum TelegramTransportKind
{
    WssBridge,
    ExternalMtProto,
    Socks5,
    Direct
}

public sealed record TelegramTransportConfig(
    string? ExternalMtProtoHost = null,
    int ExternalMtProtoPort = 443,
    string? ExternalMtProtoSecret = null,
    string? Socks5Host = null,
    int Socks5Port = 1080,
    string? Socks5Username = null,
    string? Socks5Password = null,
    bool AllowDirectFallback = true)
{
    public bool HasExternalMtProto => !string.IsNullOrWhiteSpace(ExternalMtProtoHost) && ExternalMtProtoPort is > 0 and <= 65535;
    public bool HasSocks5 => !string.IsNullOrWhiteSpace(Socks5Host) && Socks5Port is > 0 and <= 65535;

    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "(none)";
        if (secret.Length <= 4) return "****";
        return secret[..2] + new string('*', Math.Min(8, secret.Length - 4)) + secret[^2..];
    }

    public string ToSafeSummary() =>
        $"WSS=enabled; MTProto={(HasExternalMtProto ? $"{ExternalMtProtoHost}:{ExternalMtProtoPort} secret={MaskSecret(ExternalMtProtoSecret)}" : "not_configured")}; " +
        $"SOCKS5={(HasSocks5 ? $"{Socks5Host}:{Socks5Port} user={(string.IsNullOrEmpty(Socks5Username) ? "none" : Socks5Username)}" : "not_configured")}; " +
        $"Direct={AllowDirectFallback}";
}

public sealed record TelegramTransportProbeResult(
    TelegramTransportKind Kind,
    bool Success,
    bool ChatOk,
    bool MediaOk,
    bool MtProtoResponseOk,
    long LatencyMs,
    string? Error = null,
    string Detail = "");

public interface ITelegramTransport
{
    TelegramTransportKind Kind { get; }
    string Name { get; }
    bool IsConfigured { get; }
    Task<TelegramTransportProbeResult> ProbeAsync(CancellationToken ct);
    Task<Stream> ConnectAsync(string targetHost, int targetPort, CancellationToken ct);
}

public sealed class WssBridgeTransport : ITelegramTransport
{
    private readonly Func<CancellationToken, Task<TelegramTransportProbeResult>> _probe;

    public WssBridgeTransport(Func<CancellationToken, Task<TelegramTransportProbeResult>>? probe = null) =>
        _probe = probe ?? DefaultProbeAsync;

    public TelegramTransportKind Kind => TelegramTransportKind.WssBridge;
    public string Name => "WSS Bridge";
    public bool IsConfigured => true;

    public Task<TelegramTransportProbeResult> ProbeAsync(CancellationToken ct) => _probe(ct);

    public async Task<Stream> ConnectAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(targetHost, targetPort, ct);
        return tcp.GetStream();
    }

    private static async Task<TelegramTransportProbeResult> DefaultProbeAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string front = TelegramEndpointCatalog.DefaultFronts[0];
        var res = await TgWebSocket.ConnectAsync("149.154.167.220", $"kws2-1.{front}", TimeSpan.FromSeconds(5), ct: ct);
        sw.Stop();
        if (res.Ws is null)
            return new(TelegramTransportKind.WssBridge, false, false, false, false, sw.ElapsedMilliseconds, res.ErrorMessage, $"WSS connect failed at {res.Stage}");
        res.Ws.Dispose();
        return new(TelegramTransportKind.WssBridge, true, true, false, false, sw.ElapsedMilliseconds, Detail: "WSS 101 confirmed (media not sampled in lightweight probe)");
    }
}

public sealed class ExternalMtProtoTransport : ITelegramTransport
{
    private readonly TelegramTransportConfig _config;
    private readonly Func<string, int, CancellationToken, Task<Stream>>? _dialer;

    public ExternalMtProtoTransport(TelegramTransportConfig config, Func<string, int, CancellationToken, Task<Stream>>? dialer = null)
    {
        _config = config;
        _dialer = dialer;
    }

    public TelegramTransportKind Kind => TelegramTransportKind.ExternalMtProto;
    public string Name => "External MTProto";
    public bool IsConfigured => _config.HasExternalMtProto;

    public async Task<TelegramTransportProbeResult> ProbeAsync(CancellationToken ct)
    {
        if (!IsConfigured)
            return new(Kind, false, false, false, false, 0, "Not configured", "External MTProto proxy is not configured");
        var sw = Stopwatch.StartNew();
        try
        {
            using var stream = await ConnectAsync(_config.ExternalMtProtoHost!, _config.ExternalMtProtoPort, ct);
            sw.Stop();
            return new(Kind, true, true, true, true, sw.ElapsedMilliseconds,
                Detail: $"External MTProto reachable ({_config.ExternalMtProtoHost}:{_config.ExternalMtProtoPort}, secret={TelegramTransportConfig.MaskSecret(_config.ExternalMtProtoSecret)})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new(Kind, false, false, false, false, sw.ElapsedMilliseconds, ex.Message, "External MTProto unreachable");
        }
    }

    public async Task<Stream> ConnectAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        if (!IsConfigured) throw new InvalidOperationException("External MTProto proxy is not configured.");
        if (_dialer is not null) return await _dialer(_config.ExternalMtProtoHost!, _config.ExternalMtProtoPort, ct);
        var tcp = new TcpClient();
        await tcp.ConnectAsync(_config.ExternalMtProtoHost!, _config.ExternalMtProtoPort, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        return tcp.GetStream();
    }
}

public sealed class Socks5Transport : ITelegramTransport
{
    private readonly TelegramTransportConfig _config;
    private readonly Func<string, int, CancellationToken, Task<Stream>>? _dialer;

    public Socks5Transport(TelegramTransportConfig config, Func<string, int, CancellationToken, Task<Stream>>? dialer = null)
    {
        _config = config;
        _dialer = dialer;
    }

    public TelegramTransportKind Kind => TelegramTransportKind.Socks5;
    public string Name => "SOCKS5";
    public bool IsConfigured => _config.HasSocks5;

    public async Task<TelegramTransportProbeResult> ProbeAsync(CancellationToken ct)
    {
        if (!IsConfigured)
            return new(Kind, false, false, false, false, 0, "Not configured", "SOCKS5 proxy is not configured");
        var sw = Stopwatch.StartNew();
        try
        {
            using var stream = await ConnectAsync("149.154.167.51", 443, ct);
            sw.Stop();
            return new(Kind, true, true, true, false, sw.ElapsedMilliseconds,
                Detail: $"SOCKS5 tunnel ready via {_config.Socks5Host}:{_config.Socks5Port}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new(Kind, false, false, false, false, sw.ElapsedMilliseconds, ex.Message, "SOCKS5 handshake or auth failed");
        }
    }

    public async Task<Stream> ConnectAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        if (!IsConfigured) throw new InvalidOperationException("SOCKS5 proxy is not configured.");
        Stream stream;
        if (_dialer is not null)
        {
            stream = await _dialer(_config.Socks5Host!, _config.Socks5Port, ct);
        }
        else
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(_config.Socks5Host!, _config.Socks5Port, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
            stream = tcp.GetStream();
        }

        bool hasAuth = !string.IsNullOrEmpty(_config.Socks5Username);
        byte[] greeting = hasAuth ? [0x05, 0x02, 0x00, 0x02] : [0x05, 0x01, 0x00];
        await stream.WriteAsync(greeting, ct);
        byte[] methodReply = new byte[2];
        await stream.ReadExactlyAsync(methodReply, ct);
        if (methodReply[0] != 0x05 || methodReply[1] == 0xFF)
            throw new IOException("SOCKS5 proxy rejected authentication methods.");

        if (methodReply[1] == 0x02)
        {
            if (!hasAuth) throw new IOException("SOCKS5 proxy requires username/password.");
            byte[] u = Encoding.UTF8.GetBytes(_config.Socks5Username!);
            byte[] p = Encoding.UTF8.GetBytes(_config.Socks5Password ?? "");
            byte[] auth = new byte[3 + u.Length + p.Length];
            auth[0] = 0x01;
            auth[1] = (byte)u.Length;
            u.CopyTo(auth, 2);
            auth[2 + u.Length] = (byte)p.Length;
            p.CopyTo(auth, 3 + u.Length);
            await stream.WriteAsync(auth, ct);
            byte[] authReply = new byte[2];
            await stream.ReadExactlyAsync(authReply, ct);
            if (authReply[1] != 0x00) throw new IOException("SOCKS5 authentication failed.");
        }

        byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
        byte[] req = new byte[7 + hostBytes.Length];
        req[0] = 0x05;
        req[1] = 0x01; // CONNECT
        req[2] = 0x00;
        req[3] = 0x03; // DOMAINNAME
        req[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(req, 5);
        req[5 + hostBytes.Length] = (byte)(targetPort >> 8);
        req[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);
        await stream.WriteAsync(req, ct);
        byte[] connReply = new byte[10];
        await stream.ReadExactlyAsync(connReply, ct);
        if (connReply[1] != 0x00) throw new IOException($"SOCKS5 CONNECT failed with code 0x{connReply[1]:X2}.");
        return stream;
    }
}

public sealed class DirectTelegramTransport : ITelegramTransport
{
    private readonly bool _enabled;
    private readonly Func<string, int, CancellationToken, Task<Stream>>? _dialer;

    public DirectTelegramTransport(bool enabled = true, Func<string, int, CancellationToken, Task<Stream>>? dialer = null)
    {
        _enabled = enabled;
        _dialer = dialer;
    }

    public TelegramTransportKind Kind => TelegramTransportKind.Direct;
    public string Name => "Direct DC";
    public bool IsConfigured => _enabled;

    public async Task<TelegramTransportProbeResult> ProbeAsync(CancellationToken ct)
    {
        if (!IsConfigured)
            return new(Kind, false, false, false, false, 0, "Disabled", "Direct fallback disabled");
        var sw = Stopwatch.StartNew();
        try
        {
            using var stream = await ConnectAsync("149.154.167.51", 443, ct);
            sw.Stop();
            return new(Kind, true, true, true, false, sw.ElapsedMilliseconds, Detail: "Direct DC TCP reachable");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new(Kind, false, false, false, false, sw.ElapsedMilliseconds, ex.Message, "Direct DC unreachable");
        }
    }

    public async Task<Stream> ConnectAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        if (!IsConfigured) throw new InvalidOperationException("Direct fallback is disabled.");
        if (_dialer is not null) return await _dialer(targetHost, targetPort, ct);
        var tcp = new TcpClient();
        await tcp.ConnectAsync(targetHost, targetPort, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        return tcp.GetStream();
    }
}

/// <summary>
/// Selects and fails over between configured Telegram transports with hysteresis and cooldown.
/// </summary>
public sealed class TelegramTransportRouter
{
    private readonly IReadOnlyList<ITelegramTransport> _transports;
    private readonly int _failureThreshold;
    private readonly TimeSpan _cooldown;
    private readonly ConcurrentDictionary<TelegramTransportKind, int> _failures = new();
    private readonly ConcurrentDictionary<TelegramTransportKind, DateTimeOffset> _cooldownUntil = new();
    private TelegramTransportKind _active;

    public TelegramTransportRouter(
        IReadOnlyList<ITelegramTransport> transports,
        int failureThreshold = 2,
        TimeSpan? cooldown = null)
    {
        _transports = transports;
        _failureThreshold = Math.Max(1, failureThreshold);
        _cooldown = cooldown ?? TimeSpan.FromSeconds(60);
        _active = transports.FirstOrDefault(t => t.IsConfigured)?.Kind ?? TelegramTransportKind.WssBridge;
    }

    public TelegramTransportKind ActiveKind => _active;

    public ITelegramTransport? SelectActive(DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        var current = _transports.FirstOrDefault(t => t.Kind == _active && t.IsConfigured && !IsCooling(_active, ts));
        if (current is not null) return current;

        var fallback = _transports.FirstOrDefault(t => t.IsConfigured && !IsCooling(t.Kind, ts))
            ?? _transports.FirstOrDefault(t => t.IsConfigured);
        if (fallback is not null) _active = fallback.Kind;
        return fallback;
    }

    public void RecordSuccess(TelegramTransportKind kind)
    {
        _failures[kind] = 0;
        _cooldownUntil.TryRemove(kind, out _);
    }

    public void RecordFailure(TelegramTransportKind kind, DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        int count = _failures.AddOrUpdate(kind, 1, (_, prev) => prev + 1);
        if (count >= _failureThreshold)
        {
            _cooldownUntil[kind] = ts + _cooldown;
            SelectActive(ts);
        }
    }

    public async Task<(ITelegramTransport? Transport, TelegramTransportProbeResult? Probe)> SelectAndProbeBestAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = _transports
            .Where(t => t.IsConfigured && !IsCooling(t.Kind, now))
            .OrderByDescending(t => t.Kind == _active)
            .ToArray();
        if (candidates.Length == 0)
            candidates = _transports.Where(t => t.IsConfigured).ToArray();

        foreach (var transport in candidates)
        {
            var probe = await transport.ProbeAsync(ct);
            if (probe.Success)
            {
                RecordSuccess(transport.Kind);
                _active = transport.Kind;
                return (transport, probe);
            }
            RecordFailure(transport.Kind, now);
        }

        return (null, null);
    }

    private bool IsCooling(TelegramTransportKind kind, DateTimeOffset now) =>
        _cooldownUntil.TryGetValue(kind, out var until) && now < until;
}

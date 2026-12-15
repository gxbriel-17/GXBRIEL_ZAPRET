using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityNetworkDiagnosticsTests
{
    [Fact]
    public async Task DnsFailureDoesNotStopIndependentFamilyAndHttpResults()
    {
        var result = await AntigravityNetworkDiagnostics.RunAsync(
            _ => Task.FromException<IPAddress[]>(new SocketException()),
            (addresses, family, _) => Task.FromResult(new AntigravityFamilyProbe(family, addresses.Length > 0, false, false, "NO_ADDRESS")),
            _ => Task.FromResult<(string, int?)>(("HTTP_TIMEOUT", null)));

        Assert.Equal("DNS_FAILED", result.Dns);
        Assert.Equal("NO_ADDRESS", result.IPv4.Code);
        Assert.Equal("NO_ADDRESS", result.IPv6.Code);
        Assert.Equal("HTTP_TIMEOUT", result.Http);
    }

    [Fact]
    public async Task Ipv4FailureAndHttp403RemainSeparateFromSuccessfulIpv6Transport()
    {
        IPAddress[] addresses = [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")];
        var result = await AntigravityNetworkDiagnostics.RunAsync(
            _ => Task.FromResult(addresses),
            (_, family, _) => family == "IPv4"
                ? Task.FromException<AntigravityFamilyProbe>(new SocketException())
                : Task.FromResult(new AntigravityFamilyProbe("IPv6", true, true, true, "TLS_VERIFIED")),
            _ => Task.FromResult<(string, int?)>(("HTTP_RESPONSE", 403)));

        Assert.Equal("RESOLVED", result.Dns);
        Assert.Equal("PROBE_FAILED", result.IPv4.Code);
        Assert.True(result.IPv6.TlsVerified);
        Assert.Equal("HTTP_RESPONSE", result.Http);
        Assert.Equal(403, result.HttpStatus);
        Assert.Contains("does not test eligibility", result.TransportNote);
    }

    [Fact]
    public async Task TcpTimeoutAndTlsFailureAreReportedSeparatelyPerFamily()
    {
        IPAddress[] addresses = [IPAddress.Parse("192.0.2.9"), IPAddress.Parse("2001:db8::9")];
        var result = await AntigravityNetworkDiagnostics.RunAsync(
            _ => Task.FromResult(addresses),
            (_, family, _) => family == "IPv4"
                ? Task.FromResult(new AntigravityFamilyProbe(family, true, false, false, "TCP_TIMEOUT"))
                : Task.FromResult(new AntigravityFamilyProbe(family, true, true, false, "TLS_FAILED")),
            _ => Task.FromResult<(string, int?)>(("HTTP_TIMEOUT", null)));

        Assert.Equal("TCP_TIMEOUT", result.IPv4.Code);
        Assert.Equal("TLS_FAILED", result.IPv6.Code);
        Assert.False(result.IPv4.TcpConnected);
        Assert.True(result.IPv6.TcpConnected);
        Assert.False(result.IPv6.TlsVerified);
        Assert.Equal("HTTP_TIMEOUT", result.Http);
    }

    [Fact]
    public async Task HttpFailureDoesNotEraseSuccessfulFamilyProbes()
    {
        IPAddress[] addresses = [IPAddress.Parse("192.0.2.11"), IPAddress.Parse("2001:db8::11")];
        var result = await AntigravityNetworkDiagnostics.RunAsync(
            _ => Task.FromResult(addresses),
            (_, family, _) => Task.FromResult(new AntigravityFamilyProbe(family, true, true, true, "TLS_VERIFIED")),
            _ => Task.FromException<(string, int?)>(new HttpRequestException("fixture failure")));

        Assert.True(result.IPv4.TlsVerified);
        Assert.True(result.IPv6.TlsVerified);
        Assert.Equal("HTTP_FAILED", result.Http);
        Assert.Null(result.HttpStatus);
    }
    [Fact]
    public async Task CancellationPropagatesInsteadOfReturningTransportSuccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AntigravityNetworkDiagnostics.RunAsync(
            _ => Task.FromCanceled<IPAddress[]>(cancellation.Token),
            (_, family, _) => Task.FromResult(new AntigravityFamilyProbe(family, false, false, false, "NO_ADDRESS")),
            _ => Task.FromResult<(string, int?)>(("HTTP_FAILED", null)), cancellation.Token));
    }
}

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

    [Fact]
    public void DoctorKeepsDnsFamilyTlsAndHttpEvidenceInIndependentSteps()
    {
        var steps = AntigravityDoctorService.BuildDirectNetworkSteps(new AntigravityNetworkProbeResult(
            DateTime.UnixEpoch, AntigravityNetworkDiagnostics.ApiHost, "DNS_FAILED",
            new("IPv4", true, true, false, "TLS_FAILED"),
            new("IPv6", true, true, true, "TLS_VERIFIED"),
            "HTTP_RESPONSE", 403,
            "Direct transport only."));
        var dns = Assert.Single(steps, step => step.Step == "Network · DNS");
        var ipv4 = Assert.Single(steps, step => step.Step == "Network · IPv4");
        var ipv6 = Assert.Single(steps, step => step.Step == "Network · IPv6");
        var http = Assert.Single(steps, step => step.Step == "Network · HTTP");

        Assert.Equal(DoctorStepStatus.Failed, dns.Status);
        Assert.Equal(DoctorStepStatus.Failed, ipv4.Status);
        Assert.Equal(DoctorStepStatus.Ok, ipv6.Status);
        Assert.Equal(DoctorStepStatus.Ok, http.Status);
        Assert.Equal("HTTP_RESPONSE_403", http.Code);
        Assert.Contains("только HTTP-транспорт", http.Detail);
        Assert.Contains("не подтверждает eligibility", http.NextAction);
    }

    [Fact]
    public void HttpResponseDoesNotPromoteFailedAddressFamiliesToSuccess()
    {
        var steps = AntigravityDoctorService.BuildDirectNetworkSteps(new AntigravityNetworkProbeResult(
            DateTime.UnixEpoch, AntigravityNetworkDiagnostics.ApiHost, "RESOLVED",
            new("IPv4", true, false, false, "TCP_FAILED"),
            new("IPv6", true, false, false, "TCP_FAILED"),
            "HTTP_RESPONSE", 200,
            "Direct transport only."));

        Assert.Equal(DoctorStepStatus.Failed, Assert.Single(steps, s => s.Step == "Network · IPv4").Status);
        Assert.Equal(DoctorStepStatus.Failed, Assert.Single(steps, s => s.Step == "Network · IPv6").Status);
        Assert.Equal(DoctorStepStatus.Ok, Assert.Single(steps, s => s.Step == "Network · HTTP").Status);
    }

    [Fact]
    public void MissingFamilyAddressIsUnverifiedAndGlobalProbeFailureKeepsEachStageVisible()
    {
        var result = new AntigravityNetworkProbeResult(DateTime.UnixEpoch, AntigravityNetworkDiagnostics.ApiHost,
            "DNS_FAILED", new("IPv4", false, false, false, "NO_ADDRESS"),
            new("IPv6", false, false, false, "NO_ADDRESS"), "HTTP_FAILED", null, "Direct transport only.");
        var steps = AntigravityDoctorService.BuildDirectNetworkSteps(result);
        Assert.Equal(DoctorStepStatus.Unverified, Assert.Single(steps, s => s.Step == "Network · IPv4").Status);
        Assert.Equal(DoctorStepStatus.Unverified, Assert.Single(steps, s => s.Step == "Network · IPv6").Status);
        Assert.Equal(4, AntigravityDoctorService.BuildDirectNetworkFailureSteps().Count);
    }
}

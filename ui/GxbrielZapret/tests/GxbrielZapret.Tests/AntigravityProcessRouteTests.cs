using System.Buffers.Binary;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityProcessRouteTests
{
    [Fact]
    public void WindowsRouteLookupReturnsInterfaceForPublicAddress()
    {
        uint? index = AntigravityProcessRouteDiagnostics.ResolveRouteInterfaceIndex(System.Net.IPAddress.Parse("8.8.8.8"));
        Assert.True(index is > 0, "Windows should resolve the configured route for a public IPv4 destination.");
    }
    [Fact]
    public void WindowsRouteLookupReturnsInterfaceForPublicIpv6Address()
    {
        uint? index = AntigravityProcessRouteDiagnostics.ResolveRouteInterfaceIndex(System.Net.IPAddress.Parse("2001:4860:4860::8888"));
        Assert.True(index is > 0, "Windows should resolve the configured IPv6 route for a public destination.");
    }
    [Fact]
    public void ParsesEstablishedIpv4OwnerPidRow()
    {
        byte[] row = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(row, 5);
        System.Net.IPAddress.Parse("8.8.8.8").GetAddressBytes().CopyTo(row, 12);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(16), 443);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(20), 1234);

        Assert.True(AntigravityProcessRouteDiagnostics.TryParseTcp4Row(row, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(1234, parsed.ProcessId);
        Assert.Equal(System.Net.IPAddress.Parse("8.8.8.8"), parsed.RemoteAddress);
        Assert.Equal((ushort)443, parsed.RemotePort);
    }

    [Fact]
    public void ParsesEstablishedIpv6OwnerPidRowAndRejectsNonEstablishedRows()
    {
        byte[] row = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(row, 5);
        System.Net.IPAddress.Parse("2001:4860:4860::8888").GetAddressBytes().CopyTo(row, 28);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(48), 443);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(52), 5678);

        Assert.True(AntigravityProcessRouteDiagnostics.TryParseTcp6Row(row, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(5678, parsed.ProcessId);
        Assert.Equal(System.Net.IPAddress.Parse("2001:4860:4860::8888"), parsed.RemoteAddress);
        Assert.Equal((ushort)443, parsed.RemotePort);

        BinaryPrimitives.WriteUInt32LittleEndian(row, 4);
        Assert.False(AntigravityProcessRouteDiagnostics.TryParseTcp6Row(row, out _));
    }
    [Fact]
    public void VerifiedProcessRouteDoesNotClaimModelAccess()
    {
        var evidence = new AntigravityProcessRouteEvidence("PROCESS_ROUTE_VERIFIED", 3, 5,
            new Dictionary<string, int> { ["AmneziaVPN"] = 5 });
        DoctorStepResult step = AntigravityDoctorService.BuildProcessRouteStep(evidence);
        Assert.Equal(DoctorStepStatus.Ok, step.Status);
        Assert.Equal("PROCESS_ROUTE_VERIFIED", step.Code);
        Assert.Contains("AmneziaVPN (5)", step.Detail);
        Assert.Contains("ответ модели не проверя", step.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoActiveProcessConnectionIsNotReportedAsRouteSuccess()
    {
        var evidence = new AntigravityProcessRouteEvidence("NO_ACTIVE_WEB", 1, 0, new Dictionary<string, int>());
        DoctorStepResult step = AntigravityDoctorService.BuildProcessRouteStep(evidence);
        Assert.Equal(DoctorStepStatus.Unverified, step.Status);
        Assert.Equal("NO_ACTIVE_WEB", step.Code);
        Assert.NotEqual(DoctorStepStatus.Ok, step.Status);
    }
}

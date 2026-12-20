using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class WindowsNetworkToolsTests
{
    [Theory]
    [InlineData("example.com", true)]
    [InlineData("sub.example.com", true)]
    [InlineData("https://example.com", false)]
    [InlineData("example.com/path", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("", false)]
    public void DnsHostValidationRejectsUrlsAndAddresses(string host, bool valid) =>
        Assert.Equal(valid, NetworkToolsDiagnosticsService.IsValidHost(host));

    [Fact]
    public async Task DnsComparisonHonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NetworkToolsDiagnosticsService.BenchmarkDnsVsDohAsync("example.com", cts.Token));
    }

    [Fact]
    public void ParsesUdp4AndTcp6OwnerRows()
    {
        byte[] udp = [127, 0, 0, 1, 0x35, 0, 0, 0, 42, 0, 0, 0];
        var u = WindowsConnectionSnapshot.ParseRow(udp, false, false);
        Assert.Equal("127.0.0.1:13568", u.Local);
        Assert.Equal(42, u.ProcessId);
        Assert.Equal("UDP4", u.Protocol);
        byte[] tcp = new byte[56];
        tcp[15] = 1; tcp[39] = 2;
        tcp[20] = 0x01; tcp[21] = 0xbb;
        tcp[48] = 5; tcp[52] = 17;
        var t = WindowsConnectionSnapshot.ParseRow(tcp, true, true);
        Assert.Equal("[::1]:443", t.Local);
        Assert.Equal("[::2]:0", t.Remote);
        Assert.Equal("Established", t.State);
        Assert.Equal(17, t.ProcessId);
    }

    [Fact]
    public void SupportExportRemovesSecretsAddressesAndPaths()
    {
        string result = SupportBundleService.SanitizeLogLine(
            @"Authorization: Bearer abc123 token=private https://example.org/?secret=x 192.168.1.2 C:\Users\alice\file.txt");
        Assert.DoesNotContain("abc123", result);
        Assert.DoesNotContain("private", result);
        Assert.DoesNotContain("secret=x", result);
        Assert.DoesNotContain("192.168.1.2", result);
        Assert.DoesNotContain(@"C:\Users\alice", result);
    }

    [Fact]
    public void WindowsSnapshotCanBeReadWithoutChangingNetwork()
    {
        if (!OperatingSystem.IsWindows()) return;
        var snapshot = WindowsConnectionSnapshot.Read();
        Assert.Contains(snapshot.Rows, r => r.Protocol == "TCP4");
        Assert.All(snapshot.Rows, r => Assert.True(r.ProcessId >= 0));
    }
}

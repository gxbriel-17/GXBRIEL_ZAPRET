using GxbrielZapret.Services.Network;
using Xunit;
using Xunit.Abstractions;

namespace GxbrielZapret.Tests;

public sealed class DnsComparisonLiveTests(ITestOutputHelper output)
{
    [LiveNetworkFact]
    public async Task ComparePublicExampleDomain()
    {
        var results = await DnsComparisonService.CompareAsync("example.com", CancellationToken.None);
        foreach (var result in results)
            output.WriteLine($"{result.Source}: {result.ElapsedMs?.ToString() ?? "—"} ms, {result.AddressCount} A records, {result.Error ?? "OK"}");
        Assert.Equal(3, results.Count);
        Assert.Contains(results, result => result.Error == null && result.AddressCount > 0);
    }
}

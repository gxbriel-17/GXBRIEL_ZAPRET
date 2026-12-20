using GxbrielZapret.Services.Network;
using Xunit;
using Xunit.Abstractions;

namespace GxbrielZapret.Tests;

public sealed class DnsComparisonLiveTests(ITestOutputHelper output)
{
    [LiveNetworkFact]
    public async Task ComparePublicExampleDomain()
    {
        var results = await NetworkToolsDiagnosticsService.BenchmarkDnsVsDohAsync("example.com", CancellationToken.None);
        foreach (var result in results)
            output.WriteLine($"{result.ResolverName}: {result.LatencyMs.ToString()} ms, {result.Addresses.Count} A records, {result.Error ?? "OK"}");
        Assert.Equal(3, results.Count);
        Assert.Contains(results, result => result.Succeeded && result.Addresses.Count > 0);
    }
}

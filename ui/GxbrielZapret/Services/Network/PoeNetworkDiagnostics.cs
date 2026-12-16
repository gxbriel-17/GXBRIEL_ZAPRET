using System.Diagnostics;
using System.IO;

namespace GxbrielZapret.Services.Network;

internal static class PoeNetworkDiagnostics
{
    public static async Task<IReadOnlyList<string>> RunIfRunningAsync(CancellationToken ct)
    {
        var report = new List<string>();
        foreach (string name in new[] { "PathOfExile2", "PathOfExile2Steam", "PathOfExile2_x64" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    string? folder;
                    try { folder = Path.GetDirectoryName(process.MainModule?.FileName); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    { continue; }
                    if (folder is null) continue;
                    var endpoint = PoeInstanceEndpoint.ReadLatest(Path.Combine(folder, "logs", "Client.txt"));
                    if (endpoint is null) continue;
                    report.Add($"Instance {endpoint}; ICMP only, game TCP is not measured.");
                    var samples = await RouteMonitor.MeasureAsync(endpoint.Address, 10, ct);
                    var replies = samples.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
                    report.Add($"ICMP replies {replies.Length}/{samples.Count}; " +
                        (replies.Length == 0 ? "latency unavailable" : $"min/avg/max {replies.Min()}/{replies.Average():F1}/{replies.Max()} ms"));
                    var hops = await RouteMonitor.TraceAsync(endpoint.Address, ct);
                    foreach (var hop in hops)
                        report.Add($"{hop.Hop}: {hop.Address?.ToString() ?? "*"} {hop.LatencyMs?.ToString() ?? "-"} ms ({hop.Status})");
                    report.Add("ICMP timeouts can be caused by filtering; intermediate hops do not establish game packet loss.");
                    return report;
                }
            }
        }
        return report;
    }
}

using System.Diagnostics;
using System.IO;

namespace GxbrielZapret.Services.Network;

internal static class PoeNetworkDiagnostics
{
    public static async Task<IReadOnlyList<string>> RunIfRunningAsync(CancellationToken ct)
    {
        var report = new List<string>();
        try
        {
            foreach (var tcp in TcpConnectionMonitor.Snapshot().Take(200))
            {
                string processName;
                try { using var owner = Process.GetProcessById(tcp.ProcessId); processName = owner.ProcessName; }
                catch (ArgumentException) { processName = "exited"; }
                catch (InvalidOperationException) { processName = "unavailable"; }
                report.Add($"TCP IPv4 {processName} PID {tcp.ProcessId}: {tcp.Local} -> {tcp.Remote} {tcp.State}");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        { report.Add("TCP inventory unavailable: " + ex.Message); }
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
                    var hops = await RouteMonitor.MonitorAsync(endpoint.Address, 3, ct);
                    foreach (var group in hops.GroupBy(h => (h.Hop, Address: h.Address?.ToString() ?? "*")).OrderBy(g => g.Key.Hop))
                    {
                        var times = group.Where(h => h.LatencyMs.HasValue).Select(h => h.LatencyMs!.Value).ToArray();
                        report.Add($"{group.Key.Hop}: {group.Key.Address} replies {times.Length}/{group.Count()} " +
                            (times.Length == 0 ? "latency unavailable" : $"avg {times.Average():F1} max {times.Max()} ms"));
                    }
                    report.Add("ICMP timeouts can be caused by filtering; intermediate hops do not establish game packet loss.");
                    return report;
                }
            }
        }
        return report;
    }
}

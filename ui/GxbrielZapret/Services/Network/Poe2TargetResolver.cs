using System.IO;
using System.Diagnostics;
using System.Net;

namespace GxbrielZapret.Services.Network;

internal sealed record Poe2Target(string Host, int Port, string Source, bool IsInstance);

internal static class Poe2TargetResolver
{
    internal static Poe2Target Select(IReadOnlyList<IPEndPoint> logInstances,
        IReadOnlyList<IPEndPoint> established, string fallbackHost)
    {
        var matching = logInstances.LastOrDefault(log => established.Any(connection => connection.Equals(log)));
        if (matching is not null) return new(matching.Address.ToString(), matching.Port, "Client.txt + TCP", true);
        if (logInstances.LastOrDefault() is { } latest)
            return new(latest.Address.ToString(), latest.Port, "Client.txt (connection unconfirmed)", true);
        return new(fallbackHost, Poe2DiagnosticsService.AuthPort, "login gateway", false);
    }

    internal static Poe2Target Resolve(IReadOnlyList<int> pids)
    {
        var logs = new List<IPEndPoint>();
        foreach (int pid in pids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                var folder = Path.GetDirectoryName(process.MainModule?.FileName);
                if (folder is not null && PoeInstanceEndpoint.ReadLatest(Path.Combine(folder, "logs", "Client.txt")) is { } endpoint)
                    logs.Add(endpoint);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException) { }
        }
        IReadOnlyList<IPEndPoint> connections;
        try
        {
            connections = TcpConnectionMonitor.Snapshot().Where(c => pids.Contains(c.ProcessId) && c.State == "Established")
                .Select(c => c.Remote).ToArray();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { connections = []; }
        return Select(logs, connections, "sto.login.pathofexile2.com");
    }
}


using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using GxbrielZapret.Services.Strategies;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class ProbeProgressTests
{
    [Fact]
    public async Task WaitingProducesHeartbeatsAndDisposalStopsThem()
    {
        var reports = new ConcurrentQueue<string>();
        var progress = new ProbeProgress(reports.Enqueue);
        progress.Stage("Видеоданные YouTube · замер 2/3", 25);
        progress.Update("Ожидание первых данных");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        bool HeartbeatSeen() => reports.Any(text =>
        {
            if (!text.Contains("Ожидание первых данных", StringComparison.Ordinal)) return false;
            var match = Regex.Match(text, @" · (?<elapsed>\d+) с · до тайм-аута (?<remaining>\d+) с");
            return match.Success && int.TryParse(match.Groups["elapsed"].Value, out int elapsed) && elapsed > 0 &&
                   int.TryParse(match.Groups["remaining"].Value, out int remaining) && elapsed + remaining == 25;
        });
        while (DateTime.UtcNow < deadline && !HeartbeatSeen())
        {
            await Task.Delay(100);
        }
        Assert.True(HeartbeatSeen(), "Expected a timed heartbeat with a consistent remaining budget.");
        progress.Dispose();
        int count = reports.Count;
        await Task.Delay(1100);
        Assert.Equal(count, reports.Count);
    }
}

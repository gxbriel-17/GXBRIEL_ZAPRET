using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityUpdateMonitorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gx-ag-monitor-" + Guid.NewGuid().ToString("N"));
    private readonly string _component;
    private int _scans;
    private const string Original = "let a=(resetIsTierGCPTos(),this.account.isGoogleInternal);";
    private const string LegacyModified = "let a=(resetIsTierGCPTos(),true);";
    private string StateDirectory => Path.Combine(_root, "checkpoint");

    public AntigravityUpdateMonitorTests()
    {
        Directory.CreateDirectory(_root);
        _component = Path.Combine(_root, "resources", "app", "out", "main.js");
        Directory.CreateDirectory(Path.GetDirectoryName(_component)!);
        File.WriteAllText(_component, LegacyModified);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private AntigravityUpdateMonitor Monitor() => new(StateDirectory,
        async (root, ct) => { _scans++; return await AntigravityPatcherService.GetStatusAsync(ct, root); });

    [Fact]
    public async Task UpdatesWaitForStableFilesThenReportWithoutWritingEvenWithLegacyAutoPatchFlag()
    {
        var monitor = Monitor();
        var initial = await monitor.CheckAsync(_root, autoPatch: true);
        Assert.False(initial!.Notify);
        Assert.Equal("LegacyModified", initial.Status!.Ide.State);
        string before = (await AntigravityPatcherService.GetStatusAsync(root: _root)).Ide.Path!;
        string originalHash = GxbrielZapret.Services.Platform.AntigravityPatchEngine.Hash(before);

        File.WriteAllText(_component, Original);
        string updatedHash = GxbrielZapret.Services.Platform.AntigravityPatchEngine.Hash(_component);
        Assert.True((await monitor.CheckAsync(_root, autoPatch: true))!.Pending);
        var changed = await monitor.CheckAsync(_root, autoPatch: true);
        Assert.True(changed!.Notify);
        Assert.Equal("Unpatched", changed.Status!.Ide.State);
        Assert.False(changed.Status.Ide.CanPatch);
        Assert.Contains("только проверенное правило установщика Hub", changed.Message);
        Assert.Null(await monitor.CheckAsync(_root, autoPatch: true));
        Assert.NotEqual(originalHash, updatedHash);
        Assert.Equal(updatedHash, GxbrielZapret.Services.Platform.AntigravityPatchEngine.Hash(_component));
        Assert.Equal(2, _scans);
    }

    [Fact]
    public async Task UnknownUpdateIsReportedAndNeverWritten()
    {
        var monitor = Monitor();
        await monitor.CheckAsync(_root);
        File.WriteAllText(_component, "unknown upstream version");
        Assert.True((await monitor.CheckAsync(_root))!.Pending);
        var result = await monitor.CheckAsync(_root, autoPatch: true);
        Assert.True(result!.Notify);
        Assert.Equal("Unknown", result.Status!.Ide.State);
        Assert.False(result.Status.Ide.CanPatch);
        Assert.Contains("неизвестная версия", result.Message);
        Assert.Equal("unknown upstream version", File.ReadAllText(_component));
    }

    [Fact]
    public async Task IdlePollingDoesNotRescanOrWrite()
    {
        var monitor = Monitor();
        await monitor.CheckAsync(_root);
        string saved = File.ReadAllText(Directory.GetFiles(StateDirectory).Single());
        for (int i = 0; i < 10; i++) Assert.Null(await monitor.CheckAsync(_root));
        Assert.Equal(1, _scans);
        Assert.Equal(saved, File.ReadAllText(Directory.GetFiles(StateDirectory).Single()));
        Assert.Equal(LegacyModified, File.ReadAllText(_component));
    }

    [Fact]
    public async Task ChangedFilesDuringInspectionCannotCommitStaleStatus()
    {
        var monitor = new AntigravityUpdateMonitor(StateDirectory, async (root, ct) =>
        {
            var result = await AntigravityPatcherService.GetStatusAsync(ct, root);
            File.WriteAllText(_component, Original);
            return result;
        });
        var result = await monitor.CheckAsync(_root, force: true);
        Assert.True(result!.Pending);
        Assert.Null(result.Status);
        Assert.Equal(Original, File.ReadAllText(_component));
    }

    [Fact]
    public async Task CancellationLeavesCheckpointAndTargetUntouched()
    {
        var monitor = Monitor();
        await monitor.CheckAsync(_root);
        string file = Directory.GetFiles(StateDirectory).Single();
        string before = File.ReadAllText(file);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.CheckAsync(_root, cts.Token));
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(LegacyModified, File.ReadAllText(_component));
    }

    [Fact]
    public async Task ConcurrentPollsShareOneInspection()
    {
        var monitor = Monitor();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => monitor.CheckAsync(_root)));
        Assert.Single(results, r => r is not null);
        Assert.Equal(1, _scans);
    }
}

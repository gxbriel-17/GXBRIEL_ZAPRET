using GxbrielZapret.Models;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Strategies;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class ProductReliabilityRegressionTests
{
    [Theory]
    [InlineData(BaselineCheckStatus.NetworkOffline, false)]
    [InlineData(BaselineCheckStatus.NotNeeded, false)]
    [InlineData(BaselineCheckStatus.BypassNeeded, true)]
    [InlineData(BaselineCheckStatus.Inconclusive, true)]
    [InlineData(BaselineCheckStatus.Unavailable, true)]
    public void FastPickOnlySkipsStrategyScanWhenOfflineOrAlreadyWorking(BaselineCheckStatus status, bool expected)
    {
        Assert.Equal(expected, MainViewModel.ShouldContinueFastPickAfterBaseline(status));
    }

    [Fact]
    public async Task RepeatedClicksCannotRunTheSameCommandTwice()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;
        var command = new RelayCommand(async () => { runs++; await release.Task; });
        var first = command.ExecuteAsync();
        Assert.True(command.IsExecuting);
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync();
        Assert.Equal(1, runs);
        release.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(command.CanExecute(null));
        await command.ExecuteAsync();
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task DisabledCommandsAreIgnoredEvenWhenInvokedDirectly()
    {
        int runs = 0;
        var command = new RelayCommand(() => runs++, () => false);
        command.Execute(null);
        await command.ExecuteAsync();
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task FailedCommandsCanBeRetried()
    {
        var command = new RelayCommand((Func<Task>)(() => Task.FromException(new InvalidOperationException("test"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
        Assert.False(command.IsExecuting);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task OldProbeCannotRestoreGreenStateAfterReset()
    {
        var release = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new ServiceHealthMonitor(_ => release.Task, _ => release.Task);
        var probe = monitor.ProbeAllAsync(CancellationToken.None);
        Assert.Equal(ServiceHealthState.Checking, monitor.GetSnapshot().Discord);
        monitor.SetTelegramState(ServiceHealthState.Working);
        monitor.Reset();
        long resetRevision = monitor.GetSnapshot().Revision;
        release.SetResult((true, "old success"));
        await probe.WaitAsync(TimeSpan.FromSeconds(2));
        var snapshot = monitor.GetSnapshot();
        Assert.Equal(resetRevision, snapshot.Revision);
        Assert.Equal(ServiceHealthState.NotChecked, snapshot.Discord);
        Assert.Equal(ServiceHealthState.NotChecked, snapshot.YouTube);
        Assert.Equal(ServiceHealthState.Working, snapshot.Telegram);
        Assert.Equal(default, snapshot.Timestamp);
    }

    [Fact]
    public async Task ResetCancelsInFlightNetworkRequests()
    {
        CancellationToken captured = default;
        async Task<(bool, string)> Probe(CancellationToken ct)
        {
            captured = ct;
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return (true, "unreachable");
        }
        using var monitor = new ServiceHealthMonitor(Probe, Probe);
        var probe = monitor.ProbeAllAsync(CancellationToken.None);
        monitor.Reset();
        await probe.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(captured.IsCancellationRequested);
        Assert.False(monitor.GetSnapshot().IsFullyHealthy);
    }

    [Fact]
    public async Task CancellationLeavesNoForeverCheckingState()
    {
        async Task<(bool, string)> Probe(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return (true, "unreachable");
        }
        using var monitor = new ServiceHealthMonitor(Probe, Probe);
        using var cancellation = new CancellationTokenSource();
        var probe = monitor.ProbeAllAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(ServiceHealthState.NotChecked, monitor.GetSnapshot().Discord);
    }

    [Fact]
    public async Task DisposeDoesNotRaceWithSemaphoreRelease()
    {
        var release = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new ServiceHealthMonitor(_ => release.Task, _ => release.Task);
        var probe = monitor.ProbeAllAsync(CancellationToken.None);
        monitor.Dispose();
        release.SetResult((true, "late result"));
        await probe.WaitAsync(TimeSpan.FromSeconds(2));
        monitor.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.ProbeAllAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ProbeExceptionIsInconclusiveAndCanBeRetried()
    {
        bool fail = true;
        Task<(bool, string)> Probe(CancellationToken _) => fail
            ? Task.FromException<(bool, string)>(new InvalidOperationException("network failure"))
            : Task.FromResult((true, "HTTPS success"));
        using var monitor = new ServiceHealthMonitor(Probe, Probe);
        var failed = await monitor.ProbeAllAsync(CancellationToken.None);
        Assert.Equal(ServiceHealthState.Inconclusive, failed.Discord);
        Assert.Contains("network failure", failed.DiscordDetails);
        fail = false;
        var recovered = await monitor.ProbeAllAsync(CancellationToken.None);
        Assert.True(recovered.IsFullyHealthy);
        Assert.NotEqual(default, recovered.Timestamp);
        Assert.True(recovered.Revision > failed.Revision);
    }

    [Fact]
    public void WatchdogUsesOnlyTheSelectedServices()
    {
        var snapshot = new ServiceHealthSnapshot(ServiceHealthState.Failed, ServiceHealthState.Working,
            ServiceHealthState.NotChecked, DateTime.UtcNow);
        Assert.True(snapshot.IsHealthyFor(AutoScope.YouTube));
        Assert.False(snapshot.IsHealthyFor(AutoScope.Discord));
        Assert.False(snapshot.IsHealthyFor(AutoScope.Both));
    }

    [Fact]
    public void StartingTheSameWatchdogTwiceKeepsItRunning()
    {
        using var monitor = new ServiceHealthMonitor();
        monitor.StartWatchdog(AutoScope.YouTube);
        monitor.StartWatchdog(AutoScope.YouTube);
        Assert.True(monitor.IsWatchdogRunning);
        monitor.StopWatchdog();
        Assert.False(monitor.IsWatchdogRunning);
    }

    [Fact]
    public async Task WatchdogOnlySignalsAfterTwoConfirmedFailedCycles()
    {
        using var monitor = new ServiceHealthMonitor(
            _ => Task.FromResult((false, "blocked")),
            _ => Task.FromResult((false, "blocked")));
        int degraded = 0;
        monitor.HealthDegraded += () => degraded++;

        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(0, degraded);
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(1, degraded);
    }

    [Fact]
    public async Task WatchdogRecoveryResetsFailureCountAndInconclusiveDoesNotRotate()
    {
        int outcome = 0;
        Task<(bool, string)> Probe(CancellationToken _) => outcome switch
        {
            0 => Task.FromResult((false, "blocked")),
            1 => Task.FromResult((true, "recovered")),
            _ => Task.FromException<(bool, string)>(new InvalidOperationException("probe inconclusive"))
        };
        using var monitor = new ServiceHealthMonitor(Probe, Probe);
        int degraded = 0;
        monitor.HealthDegraded += () => degraded++;

        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        outcome = 1;
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        outcome = 2;
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(0, degraded);

        outcome = 0;
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(1, degraded);
    }

    [Fact]
    public async Task WatchdogIgnoresFailuresOutsideSelectedScope()
    {
        using var monitor = new ServiceHealthMonitor(
            _ => Task.FromResult((false, "Discord blocked")),
            _ => Task.FromResult((true, "YouTube working")));
        int degraded = 0;
        monitor.HealthDegraded += () => degraded++;

        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        await monitor.RunWatchdogCycleAsync(AutoScope.YouTube, CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(0, degraded);
    }

    [Fact]
    public void WatchdogRotationSkipsCurrentAndRecentlyFailedStrategies()
    {
        var targets = AutoScope.YouTube.GoalHosts();
        Preset Work(string id, string fingerprint) => new()
        {
            ReferenceId = id,
            Fingerprint = fingerprint,
            Status = "WORK",
            ProbeResults = targets.ToDictionary(target => target, _ => true, StringComparer.OrdinalIgnoreCase)
        };

        var first = Work("GX-B01", "first");
        var second = Work("GX-C16", "second");
        var third = Work("GX-C15", "third");
        var candidates = new[] { third, second, first };
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Same(first, MainViewModel.SelectWatchdogFallback(candidates, targets, "current", failed));
        failed.Add(first.Fingerprint);
        var next = MainViewModel.SelectWatchdogFallback(candidates, targets, "current", failed);
        Assert.NotNull(next);
        Assert.NotSame(first, next);
        failed.Add(next.Fingerprint);
        var last = MainViewModel.SelectWatchdogFallback(candidates, targets, "current", failed);
        Assert.NotNull(last);
        Assert.NotSame(first, last);
        Assert.NotSame(next, last);
        failed.Add(last.Fingerprint);
        Assert.Null(MainViewModel.SelectWatchdogFallback(candidates, targets, "current", failed));
    }

    [Fact]
    public void WatchdogAcceleratesConfirmationDelayAfterFirstFailure()
    {
        Assert.Equal(60, ServiceHealthMonitor.GetNextWatchdogDelaySeconds(0));
        Assert.Equal(15, ServiceHealthMonitor.GetNextWatchdogDelaySeconds(1));
        Assert.Equal(15, ServiceHealthMonitor.GetNextWatchdogDelaySeconds(2));
    }

    [Fact]
    public void WatchdogRotationPrefersFastestWorkStrategyForSelectedScope()
    {
        var targets = AutoScope.Both.GoalHosts();
        Preset WorkWithSpeed(string id, string fp, double? mbps, long latency) => new()
        {
            ReferenceId = id,
            Fingerprint = fp,
            Status = "WORK",
            VerifiedVideoMbps = mbps,
            LatencyMs = latency,
            ProbeResults = targets.ToDictionary(target => target, _ => true, StringComparer.OrdinalIgnoreCase)
        };

        var slower = WorkWithSpeed("GX-B01", "fp-slow", 8.5, 420);
        var faster = WorkWithSpeed("GX-C16", "fp-fast", 72.4, 210);
        var medium = WorkWithSpeed("GX-C15", "fp-med", 35.0, 180);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Same(faster, MainViewModel.SelectWatchdogFallback(
            new[] { slower, medium, faster }, targets, "current", failed, AutoScope.Both));
    }

    [Fact]
    public void ShouldTriggerAutoRescan_RespectsOnlineStateAutoHealAndCooldown()
    {
        var now = DateTime.UtcNow;
        var cooldown = TimeSpan.FromMinutes(15);

        Assert.True(MainViewModel.ShouldTriggerAutoRescan(true, true, now, now - TimeSpan.FromMinutes(20), cooldown));
        Assert.False(MainViewModel.ShouldTriggerAutoRescan(false, true, now, now - TimeSpan.FromMinutes(20), cooldown));
        Assert.False(MainViewModel.ShouldTriggerAutoRescan(true, false, now, now - TimeSpan.FromMinutes(20), cooldown));
        Assert.False(MainViewModel.ShouldTriggerAutoRescan(true, true, now, now - TimeSpan.FromMinutes(5), cooldown));
    }

    [Fact]
    public void PrimaryToggle_TriggersAutoSelectWhenNoWorkExists_AndSkipsWhenWorkExists()
    {
        var untestedBuiltIn = new Preset { Name = "untested", IsBuiltIn = true, Status = "UNTESTED" };
        var workPreset = new Preset { Name = "verified", IsBuiltIn = true, Status = "WORK" };
        var userPreset = new Preset { Name = "custom", IsBuiltIn = false, Status = "UNTESTED" };

        Assert.True(MainViewModel.ShouldStartAutoSelectOnPrimaryToggle(isSimpleMode: true, bestWork: null, selectedPreset: untestedBuiltIn));
        Assert.True(MainViewModel.ShouldStartAutoSelectOnPrimaryToggle(isSimpleMode: true, bestWork: null, selectedPreset: null));
        Assert.False(MainViewModel.ShouldStartAutoSelectOnPrimaryToggle(isSimpleMode: true, bestWork: workPreset, selectedPreset: untestedBuiltIn));
        Assert.False(MainViewModel.ShouldStartAutoSelectOnPrimaryToggle(isSimpleMode: false, bestWork: null, selectedPreset: userPreset));
        Assert.True(MainViewModel.ShouldStartAutoSelectOnPrimaryToggle(isSimpleMode: false, bestWork: null, selectedPreset: untestedBuiltIn));
    }

    [Fact]
    public void PrimaryToggle_CancelsAnActiveStrategyScan()
    {
        Assert.True(MainViewModel.ShouldCancelAutoSelectOnPrimaryToggle(isAutoSelecting: true));
        Assert.False(MainViewModel.ShouldCancelAutoSelectOnPrimaryToggle(isAutoSelecting: false));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void PrimaryToggle_RechecksCachedWorkBeforeStarting(bool isRunning, bool isCurrentWork, bool expected) =>
        Assert.Equal(expected, MainViewModel.ShouldVerifyCachedWorkBeforeStart(isRunning, isCurrentWork));

    [Fact]
    public void ActiveGameMatchDetection_ProtectsLoLValorantAndFortniteMatchesOnly()
    {
        Assert.True(RiotDiagnosticsService.IsActiveGameProcessName("League of Legends.exe"));
        Assert.True(RiotDiagnosticsService.IsActiveGameProcessName("League of Legends"));
        Assert.True(RiotDiagnosticsService.IsActiveGameProcessName("VALORANT-Win64-Shipping.exe"));
        Assert.True(RiotDiagnosticsService.IsActiveGameProcessName("FortniteClient-Win64-Shipping.exe"));

        Assert.False(RiotDiagnosticsService.IsActiveGameProcessName("LeagueClientUx.exe"));
        Assert.False(RiotDiagnosticsService.IsActiveGameProcessName("RiotClientServices.exe"));
        Assert.False(RiotDiagnosticsService.IsActiveGameProcessName("EpicGamesLauncher.exe"));

        Assert.True(MainViewModel.ShouldDeferWatchdogForActiveGame(true));
        Assert.False(MainViewModel.ShouldDeferWatchdogForActiveGame(false));
    }
}

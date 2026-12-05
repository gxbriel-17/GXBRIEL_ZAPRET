using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Platform;
using Xunit;
using System.Diagnostics;
using System.Reflection;

namespace GxbrielZapret.Tests;

public sealed class EngineCoreReliabilityTests
{
    [Theory]
    [InlineData("windivert initialized. capture is started.", true)]
    [InlineData("CAPTURE IS STARTED", true)]
    [InlineData("windivert initialized", false)]
    [InlineData("JIT: initialized", false)]
    [InlineData("ready", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyExplicitCaptureMessageConfirmsReadiness(string? line, bool expected) =>
        Assert.Equal(expected, EngineReadinessSignal.IsCaptureReady(line));

    [Fact]
    public async Task SilentLivingProcessTimesOutWithoutConfirmation()
    {
        var signal = new EngineReadinessSignal();
        Assert.False(await signal.WaitAsync(TimeSpan.FromMilliseconds(15), CancellationToken.None));
        Assert.False(signal.Confirmed);
        signal.ObserveExit();
        signal.ObserveExit();
        signal.ObserveOutput("capture is started");
        Assert.False(signal.Confirmed);
    }

    [Fact]
    public async Task LateExitAndOutputCallbacksAfterSuccessfulStartupAreSafe()
    {
        var signal = new EngineReadinessSignal();
        signal.ObserveOutput("capture is started");
        Assert.True(signal.Wait(100));
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
        await Task.Run(() => { signal.ObserveExit(); signal.ObserveOutput("capture is started"); signal.ObserveExit(); });
        Assert.True(signal.Confirmed);
    }

    [Fact]
    public async Task ReadinessWaitIsCancelable()
    {
        var signal = new EngineReadinessSignal();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signal.WaitAsync(TimeSpan.FromSeconds(1), cancel.Token));
        Assert.False(signal.Confirmed);
    }

    [Theory]
    [InlineData(@"C:\ProgramData\GXBRIEL_ZAPRET\runtime\winws2.exe", true)]
    [InlineData(@"C:\ProgramData\GXBRIEL_ZAPRET\runtime\winws.exe", true)]
    [InlineData(@"c:\programdata\gx briel\winws2.exe", false)]
    [InlineData(@"C:\ProgramData\GXBRIEL_ZAPRET\runtime-other\winws2.exe", false)]
    [InlineData(@"C:\ProgramData\GXBRIEL_ZAPRET\runtime\other\winws2.exe", false)]
    [InlineData(@"C:\Flowseal\winws2.exe", false)]
    [InlineData(@"C:\ProgramData\GXBRIEL_ZAPRET\runtime\goodbyedpi.exe", false)]
    [InlineData(null, false)]
    public void OwnershipRequiresExactExecutableInsideKnownRuntime(string? path, bool expected) =>
        Assert.Equal(expected, EngineProcessOwnership.IsManagedPath(path, [@"C:\ProgramData\GXBRIEL_ZAPRET\runtime"]));

    [Fact]
    public async Task ConflictCheckNeverClaimsCleanOrStopsForeignTasks()
    {
        int ownCleanup = 0;
        var cleanup = new BypassCleanupService(() => ownCleanup++, () => ["foreign winws2 PID 123"]);
        var result = await cleanup.StopAndVerifyCleanAsync(CancellationToken.None);
        Assert.Equal(1, ownCleanup);
        Assert.False(result.Clean);
        Assert.Single(result.Remaining);
        Assert.Contains("вручную", result.Message);
        Assert.False(BypassCleanupService.CanStopScheduledTask("Flowseal"));
        Assert.False(BypassCleanupService.CanStopScheduledTask("GXBRIEL_ZAPRET Autostart"));
    }

    [Fact]
    public async Task CancellationBeforeCleanupDoesNotTouchProcesses()
    {
        var cleanup = new BypassCleanupService(() => throw new InvalidOperationException("must not run"), () => []);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cleanup.StopAndVerifyCleanAsync(cancel.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProbeExceptionDoesNotOverwriteTheOtherServicesResult(bool discordFails)
    {
        Task<(bool? ok, string details)> Good(CancellationToken _) => Task.FromResult<(bool?, string)>((true, "verified flow"));
        Task<(bool? ok, string details)> Broken(CancellationToken _) => throw new InvalidOperationException("parser failed");
        using var monitor = new ServiceHealthMonitor(discordFails ? Broken : Good, discordFails ? Good : Broken);
        var result = await monitor.ProbeAllAsync(CancellationToken.None);
        Assert.Equal(ServiceHealthState.Working, discordFails ? result.YouTube : result.Discord);
        Assert.Equal(ServiceHealthState.Inconclusive, discordFails ? result.Discord : result.YouTube);
        Assert.False(result.IsConclusiveFor(AutoScope.Both));
        Assert.True(result.IsHealthyFor(discordFails ? AutoScope.YouTube : AutoScope.Discord));
    }

    [Fact]
    public async Task ConfirmedNetworkFailureIsStillFailureRatherThanUnknown()
    {
        using var monitor = new ServiceHealthMonitor(
            _ => Task.FromResult<(bool?, string)>((false, "connection refused")),
            _ => Task.FromResult<(bool?, string)>((true, "video sample read")));
        var result = await monitor.ProbeAllAsync(CancellationToken.None);
        Assert.Equal(ServiceHealthState.Failed, result.Discord);
        Assert.Equal(ServiceHealthState.Working, result.YouTube);
        Assert.True(result.IsConclusiveFor(AutoScope.Both));
    }

    [Fact]
    public void DisposedEngineCannotBeStartedAgain()
    {
        var engine = new EngineService(); engine.Dispose(); engine.Dispose();
        Assert.Throws<ObjectDisposedException>(() => engine.Start(new Preset(), null));
        Assert.Equal(EngineState.Stopped, engine.State);
    }

    [Fact]
    public async Task ActualChildExitAfterReadyWaitDoesNotAccessDisposedHandles()
    {
        var signal = new EngineReadinessSignal();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "/D", "/C", "echo capture is started & ping -n 2 127.0.0.1 >nul" }
            },
            EnableRaisingEvents = true
        };
        process.OutputDataReceived += (_, e) => signal.ObserveOutput(e.Data);
        process.Exited += (_, _) => signal.ObserveExit();
        try
        {
            process.Start(); process.BeginOutputReadLine();
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            signal.ObserveExit();
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    [Fact]
    public void LateExitForOldProcessCannotClearNewProcessState()
    {
        using var engine = new EngineService();
        using var oldProcess = new Process();
        using var newerProcess = new Process();
        var field = typeof(EngineService).GetField("_proc", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var finalize = typeof(EngineService).GetMethod("FinalizeStoppedProcess", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            field.SetValue(engine, newerProcess);
            finalize.Invoke(engine, [oldProcess]);
            Assert.Same(newerProcess, field.GetValue(engine));
        }
        finally { field.SetValue(engine, null); }
    }

    [Fact]
    public void GameFilter_BuildArguments_IsolatesSensitiveGameTraffic()
    {
        var preset = new Preset { Name = "test", Args = new() { "{WF_TCP}", "{WF_UDP}" } };

        // 1. When GameFilter is OFF: narrow web ports only
        var defaultArgs = EngineService.BuildArguments(preset, null, gameFilter: false, leagueTcp2099Bypass: false, forLaunch: false);
        Assert.Contains("--wf-tcp-out=80,443,2053,2083,2087,2096,8443", defaultArgs);
        Assert.Contains("--wf-udp-out=443,19294-19344,50000-50100", defaultArgs);
        Assert.DoesNotContain("443-65535", string.Join(" ", defaultArgs));
        Assert.DoesNotContain("2099", string.Join(" ", defaultArgs));

        // 2. When GameFilter is ON without leagueTcp2099Bypass: captures high ports but EXCLUDES 2099, excludes 5222-5223
        var gameFilterArgs = EngineService.BuildArguments(preset, null, gameFilter: true, leagueTcp2099Bypass: false, forLaunch: false);
        string joined = string.Join(" ", gameFilterArgs);
        Assert.DoesNotContain("443-65535", joined); // no blind whole-range capture
        Assert.Contains("1024-2098,2100-5221,5224-65535", joined); // 2099 and 5222-5223 excluded
        Assert.DoesNotContain(",2099,", joined);
        Assert.DoesNotContain(",5222,", joined);
        Assert.DoesNotContain(",5223,", joined);

        // 3. When GameFilter is ON with leagueTcp2099Bypass: 2099 is captured, but 5222-5223 still excluded
        var lolArgs = EngineService.BuildArguments(preset, null, gameFilter: true, leagueTcp2099Bypass: true, forLaunch: false);
        string lolJoined = string.Join(" ", lolArgs);
        Assert.Contains("2099", lolJoined);
        Assert.Contains("1024-5221,5224-65535", lolJoined);
        Assert.DoesNotContain(",5222,", lolJoined);
        Assert.DoesNotContain(",5223,", lolJoined);
    }
}

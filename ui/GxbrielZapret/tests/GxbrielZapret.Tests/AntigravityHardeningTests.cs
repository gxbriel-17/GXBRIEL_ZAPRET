using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityHardeningTests
{
    [Fact]
    public void DoctorMarksAutomaticFirstInstallAsProvisionalWhenMultipleInstallsNeedSelection()
    {
        var status = new AntigravityStatusResult
        {
            SelectionRequired = true,
            ApplicationVersion = "2.40.0.0",
            Installations = ["C:\\Apps\\Antigravity", "D:\\Portable\\Antigravity"],
            LanguageServer = new AntigravityComponentStatus
            {
                Key = "LanguageServer", Name = "Antigravity · Language Server",
                Path = "C:\\Apps\\Antigravity\\resources\\bin\\language_server.exe",
                Version = null, Architecture = "x64", State = "Unpatched"
            }
        };

        var step = AntigravityDoctorService.BuildInstallationStep(status);

        Assert.Equal(DoctorStepStatus.Warning, step.Status);
        Assert.Equal("MULTIPLE_INSTALLATIONS", step.Code);
        Assert.Contains("результаты не относятся ко всем установкам", step.Detail);
        Assert.Contains("Выберите конкретную установку", step.NextAction);
    }

    [Fact]
    public void DoctorDoesNotAskForSelectionWhenTargetWasExplicitlyChosen()
    {
        var status = new AntigravityStatusResult
        {
            SelectionRequired = false,
            Installations = ["C:\\Apps\\Antigravity", "D:\\Portable\\Antigravity"]
        };

        var step = AntigravityDoctorService.BuildInstallationStep(status);

        Assert.Equal(DoctorStepStatus.Unverified, step.Status);
        Assert.Equal("NOT_DETECTED", step.Code);
        Assert.Empty(step.NextAction);
    }

    [Fact]
    public void DoctorReportsArchitectureDifferenceWithoutCallingItIncompatible()
    {
        var status = new AntigravityStatusResult
        {
            ApplicationVersion = "2.40.0.0",
            ApplicationArchitecture = "x64",
            LanguageServer = new AntigravityComponentStatus
            {
                Key = "LanguageServer", Name = "Antigravity · Language Server",
                Path = "C:\\Apps\\Antigravity\\language_server.exe",
                Version = "unknown", Architecture = "ARM64", State = "Unknown"
            }
        };

        var step = AntigravityDoctorService.BuildInstallationStep(status);

        Assert.Equal(DoctorStepStatus.Warning, step.Status);
        Assert.Equal("ARCHITECTURE_DIFFERENCE_UNVERIFIED", step.Code);
        Assert.Contains("x64", step.Detail);
        Assert.Contains("ARM64", step.Detail);
        Assert.Contains("влияние на совместимость не подтверждено", step.Detail);
        Assert.DoesNotContain("несовместим", step.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DoctorKeepsInstallationAndProcessInspectionFailuresExplicitAndIndependent()
    {
        var install = AntigravityDoctorService.BuildInstallationStep(new AntigravityStatusResult(), inspectionFailed: true);
        var processes = AntigravityDoctorService.BuildProcessStep(
            () => throw new IOException("fixture"), "Proxy state is independent.");

        Assert.Equal("INSTALLATION_CHECK_FAILED", install.Code);
        Assert.Equal(DoctorStepStatus.Warning, install.Status);
        Assert.DoesNotContain("NOT_DETECTED", install.Code);
        Assert.Equal("PROCESS_CHECK_FAILED", processes.Code);
        Assert.Equal(DoctorStepStatus.Warning, processes.Status);
        Assert.Contains("Другие этапы диагностики продолжаются", processes.Detail);
    }

    [Fact]
    public void DoctorDoesNotPresentFirstCandidateBackupStateAsWholeInstallIntegrity()
    {
        var status = new AntigravityStatusResult
        {
            SelectionRequired = true,
            Installations = ["C:\\Apps\\Antigravity", "D:\\Portable\\Antigravity"],
            LanguageServer = new AntigravityComponentStatus
            {
                Key = "LanguageServer", Path = "C:\\Apps\\Antigravity\\language_server.exe",
                State = "LegacyModified", HasBackup = true
            }
        };

        var step = AntigravityDoctorService.BuildPatchIntegrityStep(status);

        Assert.Equal(DoctorStepStatus.Warning, step.Status);
        Assert.Equal("TARGET_SELECTION_REQUIRED", step.Code);
        Assert.Contains("первого автоматически найденного каталога", step.Detail);
        Assert.Contains("остальных установок", step.Detail);
        Assert.Contains("Выберите целевую установку", step.NextAction);
    }

    [Fact]
    public void DoctorWarnsForCorruptBackupInsteadOfReportingItAsAbsent()
    {
        var status = new AntigravityStatusResult
        {
            LanguageServer = new AntigravityComponentStatus
            {
                Key = "LanguageServer", Path = "C:\\Apps\\Antigravity\\language_server.exe",
                State = "LegacyModified", BackupState = AntigravityBackupState.Invalid
            }
        };

        var step = AntigravityDoctorService.BuildPatchIntegrityStep(status);

        Assert.Equal(DoctorStepStatus.Warning, step.Status);
        Assert.Contains("backup=Invalid", step.Detail);
        Assert.Contains("Повреждённую", step.NextAction);
    }

    [Fact]
    public void WindowsProxySnapshotReportsPacAndWinHttpWithoutClaimingEffectiveRoute()
    {
        var step = AntigravityWindowsProxyDiagnostics.BuildStep(
            winInetAvailable: true,
            winInetEnabled: false,
            winInetAddressConfigured: false,
            new WindowsProxySnapshot(
                CurrentUserConfigAvailable: true,
                AutoDetectEnabled: true,
                PacUrlConfigured: true,
                CurrentUserProxyConfigured: true,
                WinHttpDefaultConfigAvailable: true,
                WinHttpDefaultProxyConfigured: true));

        Assert.Equal(DoctorStepStatus.Unverified, step.Status);
        Assert.Equal("PROXY_CONFIGURATION_SNAPSHOT", step.Code);
        Assert.Contains("PAC=configured", step.Detail);
        Assert.Contains("auto-detect=on", step.Detail);
        Assert.Contains("WinHTTP default: proxy=configured", step.Detail);
        Assert.Contains("не подтверждает эффективный маршрут Antigravity", step.Detail);
        Assert.DoesNotContain("://", step.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsProxySnapshotFailureIsWarningAndStillAvoidsRouteClaims()
    {
        var step = AntigravityWindowsProxyDiagnostics.BuildStep(
            winInetAvailable: false,
            winInetEnabled: false,
            winInetAddressConfigured: false,
            new WindowsProxySnapshot(false, false, false, false, false, false));

        Assert.Equal(DoctorStepStatus.Warning, step.Status);
        Assert.Equal("PROXY_CONFIGURATION_UNAVAILABLE", step.Code);
        Assert.Contains("эффективный маршрут не проверен", step.NextAction);
    }

    [Fact]
    public async Task ProxyProbe_DistinguishesHttpSocks5AndNonProxyListeners_Gxb189()
    {
        // 1. Real loopback HTTP CONNECT listener
        using var httpListener = new TcpListener(IPAddress.Loopback, 0);
        httpListener.Start();
        int httpPort = ((IPEndPoint)httpListener.LocalEndpoint).Port;
        var httpAccept = Task.Run(async () =>
        {
            using var client = await httpListener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buf = new byte[256];
            _ = await stream.ReadAsync(buf);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n"));
        });

        var httpResult = await AntigravityProxyManager.ProbeEndpointAsync("HTTP Test", "127.0.0.1", httpPort, "http");
        await httpAccept;
        Assert.Equal(ProxyProbeStage.ProtocolVerified, httpResult.Stage);

        // 2. Real loopback SOCKS5 listener
        using var socksListener = new TcpListener(IPAddress.Loopback, 0);
        socksListener.Start();
        int socksPort = ((IPEndPoint)socksListener.LocalEndpoint).Port;
        var socksAccept = Task.Run(async () =>
        {
            using var client = await socksListener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buf = new byte[16];
            _ = await stream.ReadAsync(buf);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 });
        });

        var socksResult = await AntigravityProxyManager.ProbeEndpointAsync("SOCKS5 Test", "127.0.0.1", socksPort, "socks5");
        await socksAccept;
        Assert.Equal(ProxyProbeStage.ProtocolVerified, socksResult.Stage);

        // 3. Non-proxy TCP listener returning garbage
        using var noiseListener = new TcpListener(IPAddress.Loopback, 0);
        noiseListener.Start();
        int noisePort = ((IPEndPoint)noiseListener.LocalEndpoint).Port;
        var noiseAccept = Task.Run(async () =>
        {
            using var client = await noiseListener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buf = new byte[64];
            _ = await stream.ReadAsync(buf);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH\r\n"));
        });

        var noiseResult = await AntigravityProxyManager.ProbeEndpointAsync("SSH Noise", "127.0.0.1", noisePort, "http");
        await noiseAccept;
        Assert.Equal(ProxyProbeStage.ProtocolMismatch, noiseResult.Stage);
    }

    [Fact]
    public void ServerDiagnostic_FindsFreshestLogAcrossAppIdeCliAndDetectsStale_Gxb188()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ag_diag_{Guid.NewGuid():N}");
        try
        {
            string appLog = Path.Combine(tempRoot, "Antigravity", "logs", "language_server.log");
            string ideLog = Path.Combine(tempRoot, "Antigravity IDE", "logs", "language_server.1.log");
            Directory.CreateDirectory(Path.GetDirectoryName(appLog)!);
            Directory.CreateDirectory(Path.GetDirectoryName(ideLog)!);

            File.WriteAllText(appLog, "old ok");
            File.SetLastWriteTimeUtc(appLog, DateTime.UtcNow.AddHours(-2));

            File.WriteAllText(ideLog, "FAILED_PRECONDITION: User location is not supported (400)");
            File.SetLastWriteTimeUtc(ideLog, DateTime.UtcNow.AddMinutes(-2));

            var candidates = AntigravityServerDiagnostic.ResolveLogCandidates(tempRoot, tempRoot, tempRoot);
            string? freshest = AntigravityServerDiagnostic.FindFreshestLog(candidates);
            Assert.Equal(ideLog, freshest);

            string diag = AntigravityServerDiagnostic.Read(tempRoot, DateTime.UtcNow, tempRoot, tempRoot);
            Assert.Contains("RegionNotSupported", diag, StringComparison.OrdinalIgnoreCase);

            // Stale log (> 30 min) must not report active region denial
            DateTime staleNow = DateTime.UtcNow.AddHours(2);
            string staleDiag = AntigravityServerDiagnostic.Read(tempRoot, staleNow, tempRoot, tempRoot);
            Assert.Contains("NOT_TESTED", staleDiag, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task LauncherVerification_ReturnsLaunchRequestedWhenProcessAbsent_Gxb187()
    {
        var result = await AntigravityLauncher.VerifyLaunchedProcessAsync(
            @"C:\NonExistent\AntigravityNonExistentTestProcess.exe",
            expectProxy: true,
            TimeSpan.FromMilliseconds(200));
        Assert.Equal(AntigravityLaunchStage.LaunchRequested, result.Stage);
        Assert.Null(result.TargetPid);
    }

    [Fact]
    public void PatcherAggregateState_NeverReportsEligibilityMutationAsSuccess_Gxb190()
    {
        var allPatched = new[]
        {
            new AntigravityComponentStatus { Key = "LanguageServer", Path = "a", State = "Patched" },
            new AntigravityComponentStatus { Key = "Ide", Path = "b", State = "Patched" }
        };
        Assert.Equal("LEGACY_MODIFIED", AntigravityPatcherService.ComputeAggregateState(allPatched));

        var partial = new[]
        {
            new AntigravityComponentStatus { Key = "LanguageServer", Path = "a", State = "Patched" },
            new AntigravityComponentStatus { Key = "Ide", Path = "b", State = "Unknown" }
        };
        Assert.Equal("PARTIAL", AntigravityPatcherService.ComputeAggregateState(partial));

        var unknown = new[]
        {
            new AntigravityComponentStatus { Key = "Ide", Path = "b", State = "Unknown" }
        };
        Assert.Equal("UNKNOWN", AntigravityPatcherService.ComputeAggregateState(unknown));

        var notReq = new[]
        {
            new AntigravityComponentStatus { Key = "LanguageServer", State = "NotRequired" }
        };
        Assert.Equal("NOT_REQUIRED", AntigravityPatcherService.ComputeAggregateState(notReq));
    }

    [Fact]
    public void RouteHealth_RespectsModelVerificationTtlCooldownAndStaleEvents_Gxb191()
    {
        var health = new AntigravityRouteHealth(
            verifiedTtl: TimeSpan.FromMinutes(10),
            baseCooldown: TimeSpan.FromSeconds(30),
            maxCooldown: TimeSpan.FromMinutes(5));
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        string[] routes = ["r1", "r2", "r3"];

        // r1 fails with region denied -> cooldown; r2 verified -> preferred
        health.RecordOutcome("r1", "netA", RouteOutcomeKind.RegionDenied, t0);
        health.RecordOutcome("r2", "netA", RouteOutcomeKind.ModelResponseVerified, t0.AddSeconds(5));
        Assert.False(health.IsVerified("r1", "netA", t0.AddSeconds(6)));
        Assert.True(health.IsVerified("r2", "netA", t0.AddSeconds(6)));
        Assert.Equal("r2", health.SelectPreferredRoute(routes, "netA", t0.AddSeconds(6)));

        // Stale out-of-order failure must NOT overwrite newer ModelResponseVerified
        health.RecordOutcome("r2", "netA", RouteOutcomeKind.RegionDenied, t0.AddSeconds(1));
        Assert.True(health.IsVerified("r2", "netA", t0.AddSeconds(6)));

        // Network change requires fresh verification (netB is unverified)
        Assert.False(health.IsVerified("r2", "netB", t0.AddSeconds(6)));

        // TTL expiry
        Assert.False(health.IsVerified("r2", "netA", t0.AddMinutes(15)));
    }

    [Fact]
    public void SmartDns_TryUpdateProviders_ValidatesAndRollsBackOnInvalidInput_Gxb192()
    {
        try
        {
            var initial = AntigravitySmartDns.Providers;
            Assert.False(AntigravitySmartDns.TryUpdateProviders(Array.Empty<(string, string)>()));
            Assert.False(AntigravitySmartDns.TryUpdateProviders(new[] { ("Bad", "http://insecure.example/dns-query") }));
            Assert.Equal(initial, AntigravitySmartDns.Providers);

            Assert.True(AntigravitySmartDns.TryUpdateProviders(new[] { ("CustomDoH", "https://dns.example/dns-query") }));
            Assert.Single(AntigravitySmartDns.Providers);
        }
        finally
        {
            AntigravitySmartDns.ResetDefaultProviders();
        }
    }

    [Fact]
    public async Task DoctorAndRepair_AreReadOnlyOnUnknownInstallations_Gxb193_Gxb194()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ag_doc_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "resources", "app", "out"));
            File.WriteAllBytes(Path.Combine(tempRoot, "Antigravity IDE.exe"), new byte[] { 1, 2, 3 });
            string mainJs = Path.Combine(tempRoot, "resources", "app", "out", "main.js");
            byte[] original = Encoding.UTF8.GetBytes("console.log('unknown signature');");
            File.WriteAllBytes(mainJs, original);

            var doctor = await AntigravityDoctorService.RunAsync(tempRoot);
            Assert.False(doctor.ModelVerified);
            Assert.NotEmpty(doctor.Steps);
            string summary = doctor.ExportRedactedSummary();
            Assert.Contains("Antigravity Doctor", summary);

            var repair = await AntigravityRepairService.RecheckAndRepairAsync(tempRoot);
            Assert.Equal(RepairOutcome.UnsupportedNoWrite, repair.Outcome);
            Assert.Equal(original, File.ReadAllBytes(mainJs));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }
}

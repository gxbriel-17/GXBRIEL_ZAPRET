using System.Diagnostics;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GxbrielZapret.Services.Platform;
using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityActionTests : IDisposable
{
    [Fact]
    public void AppAndIdeAreSeparateProductsWhileDuplicateAppsRequireSelection()
    {
        Write("app/Antigravity.exe");
        Write("ide/Antigravity IDE.exe");
        string server = Write("app/resources/bin/language_server.exe");
        string app = Path.Combine(_root, "app"), ide = Path.Combine(_root, "ide");
        Assert.False(AntigravityDiscovery.RequiresSelection([ide, app]));
        Assert.Equal(server, AntigravityDiscovery.Find(null, [ide, app])["LanguageServer"]);
        Write("second-app/Antigravity.exe");
        Assert.True(AntigravityDiscovery.RequiresSelection([app, ide, Path.Combine(_root, "second-app")]));
    }

    [Fact]
    public void ProcessCloseTreeIncludesOnlyDescendantsOfTheSelectedInstallationProcesses()
    {
        var parentByPid = new Dictionary<int, int>
        {
            [20] = 10, [30] = 20, // selected Electron process and its helper
            [40] = 80,           // unrelated application
            [50] = 99            // unrelated process tree
        };

        var tree = AntigravityProcesses.GetDescendantPids([10], parentByPid);

        Assert.Contains(20, tree);
        Assert.Contains(30, tree);
        Assert.DoesNotContain(40, tree);
        Assert.DoesNotContain(50, tree);
    }

    [Fact]
    public async Task ForceCloseStopsSelectedInstallParentAndHelperButLeavesOtherInstallRunning()
    {
        string testOutput = AppContext.BaseDirectory;
        string configuration = new DirectoryInfo(testOutput).Parent!.Name;
        string testsDirectory = new DirectoryInfo(testOutput).Parent!.Parent!.Parent!.Parent!.FullName;
        string workerDir = Path.Combine(testsDirectory, "AntigravityCrashWorker", "bin", configuration, "net10.0-windows", "win-x64");
        string workerExe = Path.Combine(workerDir, "GxbrielZapret.CrashWorker.exe");
        Assert.True(File.Exists(workerExe), $"Crash worker was not built: {workerExe}");

        string install = Path.Combine(_root, "selected-install");
        string otherInstall = Path.Combine(_root, "other-install");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(otherInstall);
        CopyWorkerAs(workerDir, install, "Antigravity");
        CopyWorkerAs(workerDir, install, "helper");
        CopyWorkerAs(workerDir, otherInstall, "language_server");

        using var parent = Process.Start(WorkerStart(Path.Combine(install, "Antigravity.exe"), "process-tree",
            Path.Combine(install, "helper.exe"), Path.Combine(_root, "child.pid")))
            ?? throw new InvalidOperationException("Could not start fixture install process.");
        using var unrelated = Process.Start(WorkerStart(Path.Combine(otherInstall, "language_server.exe"), "wait"))
            ?? throw new InvalidOperationException("Could not start unrelated fixture process.");
        try
        {
            var launchCheck = await AntigravityLauncher.VerifyLaunchedProcessAsync(
                Path.Combine(install, "Antigravity.exe"), expectProxy: true, TimeSpan.FromSeconds(2),
                preLaunchProcessIds: new HashSet<int>());
            Assert.Equal(AntigravityLaunchStage.ProxyConfigured, launchCheck.Stage);
            Assert.Equal(parent.Id, launchCheck.TargetPid);
            Assert.False(launchCheck.PreExistingProcessDetected);

            string marker = Path.Combine(_root, "child.pid");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(marker) && !parent.HasExited) await Task.Delay(25, deadline.Token);
            Assert.True(File.Exists(marker), $"The fixture parent did not start its helper (exited={parent.HasExited}, code={(parent.HasExited ? parent.ExitCode : -1)}; helperExists={File.Exists(Path.Combine(install, "helper.exe"))}).");
            int childPid = int.Parse(File.ReadAllText(marker), System.Globalization.CultureInfo.InvariantCulture);
            using var child = Process.GetProcessById(childPid);
            Assert.Equal(Path.Combine(install, "helper.exe"), child.MainModule!.FileName);

            var remaining = await AntigravityProcesses.TerminateAsync(install, deadline.Token);

            Assert.Empty(remaining);
            await parent.WaitForExitAsync(deadline.Token);
            await child.WaitForExitAsync(deadline.Token);
            Assert.False(unrelated.HasExited);
        }
        finally
        {
            if (!parent.HasExited) parent.Kill(entireProcessTree: true);
            if (!unrelated.HasExited) unrelated.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task LauncherVerificationUsesPreLaunchSnapshotAndExactExecutablePath()
    {
        using var current = Process.GetCurrentProcess();
        string currentExecutable = current.MainModule!.FileName!;
        var preLaunch = AntigravityLauncher.CaptureInstallationProcessIds(currentExecutable);
        Assert.Contains(current.Id, preLaunch);

        var result = await AntigravityLauncher.VerifyLaunchedProcessAsync(
            currentExecutable, expectProxy: true, TimeSpan.FromSeconds(1), preLaunchProcessIds: preLaunch);

        Assert.Equal(AntigravityLaunchStage.AppRunning, result.Stage);
        Assert.Equal(current.Id, result.TargetPid);
        Assert.True(result.PreExistingProcessDetected);
        Assert.False(result.ProxyConfiguredForLaunch);
    }

    private static void CopyWorkerAs(string sourceDirectory, string destinationDirectory, string baseName)
    {
        string appHost = Path.Combine(sourceDirectory, "GxbrielZapret.CrashWorker.exe");
        File.Copy(appHost, Path.Combine(destinationDirectory, baseName + ".exe"), overwrite: true);
        foreach (string source in Directory.EnumerateFiles(sourceDirectory))
        {
            File.Copy(source, Path.Combine(destinationDirectory, Path.GetFileName(source)), overwrite: true);
        }
    }

    private static ProcessStartInfo WorkerStart(string path, params string[] args)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaunchNeverInheritsRemovedGoDebugFlag(bool direct)
    {
        string exe = Write("launch-env/Antigravity.exe");
        string? previous = Environment.GetEnvironmentVariable("GODEBUG");
        try
        {
            Environment.SetEnvironmentVariable("GODEBUG", "tlsmlkem=0,tlskyber=0,http2debug=1");
            var info = AntigravityLauncher.BuildStartInfo(exe, direct);
            Assert.False(info.UseShellExecute);
            Assert.Equal("tlsmlkem=0,http2debug=1", info.Environment["GODEBUG"]);
            Assert.Equal("tlsmlkem=0,tlskyber=0,http2debug=1", Environment.GetEnvironmentVariable("GODEBUG"));
        }
        finally { Environment.SetEnvironmentVariable("GODEBUG", previous); }
    }
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gx-ag-actions-" + Guid.NewGuid().ToString("N"));
    public AntigravityActionTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private string Write(string name) { string path = Path.GetFullPath(Path.Combine(_root, name)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "fixture"); return path; }

    [Theory]
    [InlineData("NotChecked", false, false, false)]
    [InlineData("NotFound", false, false, false)]
    [InlineData("Patched", false, false, false)]
    [InlineData("Patched", true, false, true)]
    [InlineData("Unpatched", false, false, false)]
    [InlineData("Partial", false, false, false)]
    [InlineData("Unknown", false, false, false)]
    [InlineData("Error", true, false, false)]
    [InlineData("ExternalPatch", false, false, false)]
    [InlineData("ExternalPartial", false, false, false)]
    public void EveryComponentStateExplainsItsAvailableActions(string state, bool backup, bool patch, bool restore)
    {
        var component = new AntigravityComponentStatus { State = state, HasBackup = backup, Path = state is "NotFound" or "NotChecked" ? null : "C:\\fixture\\main.js" };
        Assert.Equal(patch, component.CanPatch);
        Assert.Equal(restore, component.CanRestore);
        Assert.False(string.IsNullOrWhiteSpace(component.PatchReason));
        Assert.False(string.IsNullOrWhiteSpace(component.RestoreReason));
        Assert.False(string.IsNullOrWhiteSpace(component.ActionExplanation));
        Assert.DoesNotContain("разблокирован", component.StateDisplay);
        if (state is "ExternalPatch" or "ExternalPartial") Assert.Equal("Другой патч", component.PatchLabel);
    }

    [Fact]
    public void RestoreAllRequiresAnExplicitInstallationWhenDiscoveryIsAmbiguous()
    {
        Assert.True(AntigravityPatcherService.RequiresExplicitRestoreTarget("All", selectionRequired: true));
        Assert.False(AntigravityPatcherService.RequiresExplicitRestoreTarget("All", selectionRequired: false));
        Assert.False(AntigravityPatcherService.RequiresExplicitRestoreTarget("Agy", selectionRequired: true));
        Assert.False(AntigravityPatcherService.RequiresExplicitRestoreTarget("VsCode", selectionRequired: true));
    }

    [Fact]
    public void AlreadyPatchedAndNoBackupClearlyExplainsWhyBothActionsAreUnavailable()
    {
        var component = new AntigravityComponentStatus { State = "Patched", Path = Write("main.js") };
        Assert.Equal("Только диагностика", component.PatchLabel);
        Assert.Contains("Нет проверенной резервной копии", component.RestoreReason);
        Assert.False(component.CanPatch);
        Assert.False(component.CanRestore);
    }

    [Fact]
    public void InvalidBackupIsExplicitlyUnrestorable()
    {
        var component = new AntigravityComponentStatus
        {
            State = "LegacyModified",
            BackupState = AntigravityBackupState.Invalid,
            Path = Write("modified.js")
        };

        Assert.False(component.CanRestore);
        Assert.Contains("не прошла проверку", component.RestoreReason);
    }

    [Fact]
    public void OnlyKnownHubUpdaterRuleCanBeAppliedAndItDoesNotClaimModelAccess()
    {
        var component = new AntigravityComponentStatus { Key = "VsCode", State = "Unpatched", PatchRule = "hub-installer-1.11-v1", Path = Write("extension.js") };
        Assert.True(component.CanPatch);
        var patched = new AntigravityComponentStatus { Key = "VsCode", State = "Patched", PatchRule = "hub-installer-1.11-v1", Path = Write("patched.js") };
        Assert.True(patched.IsPatched);
        Assert.Contains("model access not tested", patched.StateDisplay);
        Assert.Contains("не проверены", patched.PatchReason);
        var other = new AntigravityComponentStatus { Key = "LanguageServer", State = "Unpatched", PatchRule = "authresult-schema-v1", Path = Write("server.exe") };
        Assert.False(other.CanPatch);
    }

    [Fact]
    public void NotCheckedIsNotReportedAsMissing()
    {
        var result = MainViewModel.UncheckedPatcherStatus();
        Assert.All(result.Components, c => Assert.Equal("NotChecked", c.State));
        Assert.All(result.Components, c => Assert.Equal("Не проверен", c.PatchLabel));
    }

    [Fact]
    public void AutomaticDiscoveryDoesNotBorrowMainJsFromAnotherInstallation()
    {
        Write("desktop/Antigravity.exe");
        string server = Write("desktop/resources/bin/language_server.exe");
        Write("old-ide/Antigravity IDE.exe");
        string oldJs = Write("old-ide/resources/app/out/main.js");
        string oldServer = Write("old-ide/resources/app/extensions/antigravity/bin/language_server_windows_x64.exe");
        var found = AntigravityDiscovery.Find(null, [Path.Combine(_root, "desktop"), Path.Combine(_root, "old-ide")]);
        Assert.Equal(server, found["LanguageServer"]);
        Assert.False(found.ContainsKey("Ide"));
        var explicitOldIde = AntigravityDiscovery.Find(Path.Combine(_root, "old-ide"));
        Assert.Equal(oldJs, explicitOldIde["Ide"]);
        Assert.Equal(oldServer, explicitOldIde["LanguageServer"]);
    }

    [Fact]
    public void BundledHubExtensionBelongsToSelectedInstallation()
    {
        Write("desktop/Antigravity.exe");
        Write("hub/Antigravity IDE.exe");
        string extension = Write("hub/resources/app/extensions/agy/vscode/extension.js");
        string other = Write("other/extension.js");
        var installations = AntigravityDiscovery.FindInstallations([Path.Combine(_root, "desktop"), Path.Combine(_root, "hub"), Path.Combine(_root, "desktop")]);
        Assert.Equal(2, installations.Count);
        var desktop = AntigravityDiscovery.Find(null, [Path.Combine(_root, "desktop"), Path.Combine(_root, "hub"), Path.Combine(_root, "other")]);
        Assert.Equal(other, desktop["VsCode"]);
        string cli = Write("shared-cli/agy.exe");
        var hub = AntigravityDiscovery.Find(Path.Combine(_root, "hub"), sharedCliRoot: Path.Combine(_root, "shared-cli"));
        Assert.Equal(extension, hub["VsCode"]);
        Assert.Equal(cli, hub["Agy"]);
        Assert.False(hub.ContainsKey("LanguageServer"));
    }

    [Fact]
    public void LauncherPrefersCurrentDesktopInstallationAndManualScopeNeverFallsBack()
    {
        Write("server/Antigravity.exe");
        string ide = Write("ide/Antigravity IDE.exe");
        var components = new[]
        {
            new AntigravityComponentStatus { Key = "LanguageServer", Path = Write("server/resources/bin/language_server.exe") },
            new AntigravityComponentStatus { Key = "Ide", Path = Write("ide/resources/app/out/main.js") }
        };
        Assert.Equal(Path.Combine(_root, "server", "Antigravity.exe"), MainViewModel.ResolvePatcherLauncher(null, components));
        Assert.Equal(ide, MainViewModel.ResolvePatcherLauncher(Path.Combine(_root, "ide"), components));
        Assert.Equal(ide, MainViewModel.ResolvePatcherLauncher(null, components.Where(c => c.Key == "Ide")));
        Assert.Null(MainViewModel.ResolvePatcherLauncher(Path.Combine(_root, "missing"), components));
        Assert.Null(MainViewModel.ResolvePatcherLauncher("bad\0path", components));
        Assert.Equal(Path.Combine(_root, "server", "Antigravity.exe"), MainViewModel.ResolvePatcherLauncher(Path.Combine(_root, "server"), components));
    }

    [Fact]
    public void ProcessOwnershipRejectsUnknownPathsSiblingPrefixesAndUnrelatedLanguageServers()
    {
        Write("install/Antigravity.exe");
        string component = Write("install/resources/bin/language_server.exe");
        Assert.True(AntigravityProcesses.BelongsTo(Path.Combine(_root, "install", "Antigravity.exe"), [component]));
        Assert.True(AntigravityProcesses.BelongsTo(component, [component]));
        Assert.False(AntigravityProcesses.BelongsTo(null, [component]));
        Assert.False(AntigravityProcesses.BelongsTo(Path.Combine(_root, "install-other", "language_server.exe"), [component]));
        Assert.False(AntigravityProcesses.BelongsTo("C:\\unrelated\\language_server.exe", [component]));
    }

    [Fact]
    public void StandaloneComponentDoesNotAuthorizeClosingTheEntireParentDirectory()
    {
        string component = Write("standalone/agy.exe");
        Assert.True(AntigravityProcesses.BelongsTo(component, [component]));
        Assert.False(AntigravityProcesses.BelongsTo(Path.Combine(_root, "standalone", "language_server.exe"), [component]));
    }

    [Fact]
    public void ProxyDiagnosticSeparatesSavedAndInheritedSettingsAndRedactsSecrets()
    {
        string diagnostic = AntigravityProxyDiagnostic.Describe("http://alice:secret@127.0.0.1:53129/private?token=abc", "http://localhost:8080", null);
        Assert.Contains("localhost:8080", diagnostic);
        Assert.Contains("различаются", diagnostic);
        Assert.DoesNotContain("alice", diagnostic);
        Assert.DoesNotContain("secret", diagnostic);
        Assert.DoesNotContain("private", diagnostic);
        Assert.DoesNotContain("abc", diagnostic);
        Assert.Contains("не задан", AntigravityProxyDiagnostic.Describe(null, null, null));
        Assert.Contains("неподдерживаемый", AntigravityProxyDiagnostic.Describe("socks5://secret", null, null));
        Assert.Contains("localhost:8080", AntigravityProxyDiagnostic.Describe(null, null, "http://localhost:8080"));
    }

    [Fact]
    public void DirectLaunchStripsOnlyChildProxyAndUsesDurableOutputHandles()
    {
        string exe = Write("space & percent%/Antigravity.exe");
        string? previous = Environment.GetEnvironmentVariable("AG_LS_PROXY");
        try
        {
            Environment.SetEnvironmentVariable("AG_LS_PROXY", "http://127.0.0.1:53129");
            var direct = AntigravityLauncher.BuildStartInfo(exe, true);
            Assert.False(direct.UseShellExecute);
            Assert.True(direct.CreateNoWindow);
            Assert.False(direct.Environment.ContainsKey("AG_LS_PROXY"));
            Assert.Equal(exe, direct.Environment["GX_ANTIGRAVITY_EXECUTABLE"]);
            Assert.DoesNotContain(exe, direct.Arguments);
            Assert.Contains("1>NUL 2>NUL", direct.Arguments);
            Assert.Equal("http://127.0.0.1:53129", Environment.GetEnvironmentVariable("AG_LS_PROXY"));
            var inherited = AntigravityLauncher.BuildStartInfo(exe, false);
            Assert.False(inherited.UseShellExecute);
            Assert.Equal("http://127.0.0.1:53129", inherited.Environment["AG_LS_PROXY"]);
        }
        finally { Environment.SetEnvironmentVariable("AG_LS_PROXY", previous); }
    }

    [Fact]
    public async Task DirectLaunchRunsQuotedFixtureAndSurvivesLauncherDisposal()
    {
        string script = Write("spaces & percent%/child.cmd");
        File.WriteAllText(script, "@echo off\r\necho %AG_LS_PROXY%>\"%~dp0child-env.txt\"\r\necho done>\"%~dp0finished.txt\"\r\n");
        using var child = System.Diagnostics.Process.Start(AntigravityLauncher.BuildStartInfo(script, true));
        Assert.NotNull(child);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await child.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, child.ExitCode);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(script)!, "finished.txt")));
        Assert.DoesNotContain("53129", File.ReadAllText(Path.Combine(Path.GetDirectoryName(script)!, "child-env.txt")));
    }

    [Fact]
    public async Task IdeModeMarksLanguageServerNotRequiredAndNamesComponentsAccurately()
    {
        string ideRoot = Path.Combine(_root, "ide-install");
        Directory.CreateDirectory(ideRoot);
        File.WriteAllText(Path.Combine(ideRoot, "Antigravity IDE.exe"), "fixture");
        Write("ide-install/resources/app/out/main.js");
        Write("ide-install/resources/app/extensions/agy/vscode/extension.js");

        var status = await AntigravityPatcherService.GetStatusAsync(default, ideRoot);
        Assert.Equal("NotRequired", status.LanguageServer.State);
        Assert.Equal("Не требуется", status.LanguageServer.PatchLabel);
        Assert.Equal("Antigravity IDE · Language Server", status.LanguageServer.Name);
        Assert.Contains("agy --hub", status.LanguageServer.Details);
        Assert.Equal("Antigravity IDE · main.js", status.Ide.Name);
        Assert.Equal("Antigravity IDE · расширение agy", status.VsCode.Name);
        Assert.Equal("Antigravity IDE · CLI (agy)", status.Agy.Name);
    }

    [Fact]
    public async Task DesktopModeNamesAppAsarClearly()
    {
        string desktopRoot = Path.Combine(_root, "desktop-install");
        Directory.CreateDirectory(desktopRoot);
        File.WriteAllText(Path.Combine(desktopRoot, "Antigravity.exe"), "fixture");
        Write("desktop-install/resources/bin/language_server.exe");
        WriteAsarFixture("desktop-install/resources/app.asar", _root);

        var status = await AntigravityPatcherService.GetStatusAsync(default, desktopRoot);
        Assert.Equal("Antigravity · Language Server", status.LanguageServer.Name);
        Assert.Equal("Antigravity · app.asar", status.Ide.Name);
        Assert.Equal("2.40.0", status.Ide.Version);
        Assert.Equal("Расширение VS Code", status.VsCode.Name);
        Assert.Equal("Antigravity CLI · agy", status.Agy.Name);
    }

    [Fact]
    public async Task PackedAsarRemainsUnsupportedButVerifiedBackupCanBeRestored()
    {
        string installRoot = Path.Combine(_root, "packed-restore-install");
        Directory.CreateDirectory(installRoot);
        File.WriteAllText(Path.Combine(installRoot, "Antigravity.exe"), "fixture");
        string path = WriteAsarFixture("packed-restore-install/resources/app.asar", _root);
        byte[] original = "official-asar-fixture"u8.ToArray();
        byte[] modified = "modified-asar-fixture"u8.ToArray();
        File.WriteAllBytes(path, modified);

        string? previousRoot = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        string backupRoot = Path.Combine(_root, "packed-restore-backups");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            string originalHash = Convert.ToHexString(SHA256.HashData(original));
            string modifiedHash = Convert.ToHexString(SHA256.HashData(modified));
            string identity = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
            string store = Path.Combine(backupRoot, "antigravity", "backups", identity);
            Directory.CreateDirectory(store);
            File.WriteAllBytes(Path.Combine(store, originalHash + ".bin"), original);
            File.WriteAllText(Path.Combine(store, "current.json"), JsonSerializer.Serialize(new
            {
                Version = 1,
                Target = Path.GetFullPath(path),
                OriginalHash = originalHash,
                PatchedHash = modifiedHash,
                Component = "Ide"
            }));

            var before = await AntigravityPatcherService.GetStatusAsync(root: installRoot);
            Assert.Equal("PackedUnsupported", before.Ide.State);
            Assert.Equal(AntigravityBackupState.Valid, before.Ide.BackupState);
            Assert.True(before.Ide.CanRestore);

            var restored = await AntigravityRepairService.RestoreExactAsync(installRoot, target: "Ide");

            Assert.Equal(RepairOutcome.RestoredExact, restored.Outcome);
            Assert.Contains("изменено: 1", restored.Message);
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.Equal("PackedUnsupported", restored.Status.Ide.State);
            Assert.Equal(AntigravityBackupState.Restored, restored.Status.Ide.BackupState);
            Assert.Contains("PackedUnsupported", restored.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task RestoreAllDoesNotClaimSuccessWhenPackedAsarHasNoVerifiedBackup()
    {
        string installRoot = Path.Combine(_root, "packed-no-backup-install");
        Directory.CreateDirectory(installRoot);
        File.WriteAllText(Path.Combine(installRoot, "Antigravity.exe"), "fixture");
        string path = WriteAsarFixture("packed-no-backup-install/resources/app.asar", _root);
        byte[] contents = "uninspected-asar-fixture"u8.ToArray();
        File.WriteAllBytes(path, contents);
        string originalHash = Convert.ToHexString(SHA256.HashData(contents));

        var restored = await AntigravityPatcherService.RestoreAsync(root: installRoot);

        Assert.False(restored.Succeeded);
        Assert.Equal(0, restored.ChangedCount);
        Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
        Assert.Contains("Операция выполнена не полностью", restored.Summary);
        Assert.Contains(restored.Logs, line => line.Contains("полнота Restore All не подтверждена", StringComparison.Ordinal));
        Assert.Equal("PackedUnsupported", restored.Ide.State);
    }

    private static string WriteAsarFixture(string relative, string root)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] package = "{\"version\":\"2.40.0\"}"u8.ToArray();
        byte[] json = Encoding.UTF8.GetBytes($"{{\"files\":{{\"package.json\":{{\"size\":{package.Length},\"offset\":\"0\"}}}}}}");
        int aligned = (json.Length + 3) & ~3;
        byte[] pickle = new byte[8 + aligned];
        BinaryPrimitives.WriteUInt32LittleEndian(pickle.AsSpan(0, 4), (uint)(pickle.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(pickle.AsSpan(4, 4), (uint)json.Length);
        json.CopyTo(pickle.AsSpan(8));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Span<byte> prefix = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix[..4], 4);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix[4..], (uint)pickle.Length);
        stream.Write(prefix); stream.Write(pickle); stream.Write(package);
        return path;
    }
    [Fact]
    public void HubInstallerExtensionSelectsGeminiBinAgyEvenIfOtherCliExistsFirst()
    {
        string ideRoot = Path.Combine(_root, "ide-with-cli");
        Directory.CreateDirectory(ideRoot);
        File.WriteAllText(Path.Combine(ideRoot, "Antigravity IDE.exe"), "fixture");
        Write("ide-with-cli/resources/app/extensions/agy/vscode/extension.js");

        string strayAgyDir = Path.Combine(_root, "stray-agy", "bin");
        Directory.CreateDirectory(strayAgyDir);
        string strayCli = Path.Combine(strayAgyDir, "agy.exe");
        File.WriteAllText(strayCli, "stray");

        string geminiDir = Path.Combine(_root, "gemini-bin");
        Directory.CreateDirectory(geminiDir);
        string targetCli = Path.Combine(geminiDir, "agy.exe");
        File.WriteAllText(targetCli, "target");

        var found = AntigravityDiscovery.Find(manualRoot: ideRoot, searchRoots: new[] { strayAgyDir }, sharedCliRoot: geminiDir);
        Assert.True(found.ContainsKey("Agy"));
        Assert.Equal(Path.GetFullPath(targetCli), found["Agy"]);
    }

    [Fact]
    public void LauncherInjectsCustomProxyWhenConfigured()
    {
        string exe = Write("custom-proxy-env/Antigravity.exe");
        var info = AntigravityLauncher.BuildStartInfo(exe, directConnection: false, customProxy: "http://127.0.0.1:10809");
        Assert.Equal("http://127.0.0.1:10809", info.Environment["AG_LS_PROXY"]);
        Assert.Equal("http://127.0.0.1:10809", info.Environment["HTTPS_PROXY"]);
        Assert.Equal("http://127.0.0.1:10809", info.Environment["HTTP_PROXY"]);
        Assert.Equal("http://127.0.0.1:10809", info.Environment["ALL_PROXY"]);
    }

    [Theory]
    [InlineData("http://127.0.0.1:7890")]
    [InlineData("socks5://127.0.0.1:10808")]
    [InlineData("https://proxy.example.com:8443")]
    public void AntigravityProxyParseSupportsSocks5AndHttp(string proxy)
    {
        var uri = AntigravityProxy.Parse(proxy);
        Assert.NotNull(uri);
        Assert.Equal(proxy, uri.OriginalString);
    }

    [Fact]
    public async Task ProxyTesterRejectsInvalidProtocols()
    {
        var (ok, msg) = await AntigravityProxyManager.TestProxyAsync("ftp://127.0.0.1:21");
        Assert.False(ok);
        Assert.Contains("Некорректный протокол", msg);
    }
}

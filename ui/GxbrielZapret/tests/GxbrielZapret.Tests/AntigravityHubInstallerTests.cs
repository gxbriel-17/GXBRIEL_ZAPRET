using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityHubInstallerTests
{
    [Fact]
    public void MissingHubBackendIsRequiredAndCannotBeReplacedByAPatch()
    {
        var cli = new AntigravityComponentStatus { Key = "Agy", RequiredForIde = true };
        Assert.False(cli.CanPatch);
        Assert.Contains("требуется CLI", cli.PatchReason);
        Assert.DoesNotContain("не обязателен", cli.PatchReason);
    }

    private static string Source => "Va.checkBinaryVersion=Ib;Va.acquireInstalledBinaryPath=Oc;" +
        AntigravityHubInstaller.Validation + ";" + AntigravityHubInstaller.Acquisition;

    [Fact]
    public void HubInstallerBackupAndRestoreRoundTrip()
    {
        string? audit = Environment.GetEnvironmentVariable("GX_AG_HUB_AUDIT_SOURCE");
        string source = string.IsNullOrWhiteSpace(audit) ? Source : System.IO.File.ReadAllText(audit);
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-roundtrip-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, source, new UTF8Encoding(false));
            string hash = AntigravityPatchEngine.Hash(path);
            Assert.Equal(AntigravityBackupState.Missing, AntigravityPatchEngine.GetBackupState(path, "VsCode"));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Equal(AntigravityBackupState.Valid, AntigravityPatchEngine.GetBackupState(path, "VsCode"));
            Assert.NotEqual(hash, AntigravityPatchEngine.Hash(path));
            using (var patched = System.IO.File.OpenRead(path)) Assert.Equal("Patched", AntigravityPatchEngine.Analyze(patched, "VsCode").State);
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(hash, AntigravityPatchEngine.Hash(path));
            Assert.Equal(AntigravityBackupState.Restored, AntigravityPatchEngine.GetBackupState(path, "VsCode"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CorruptBackupIsDistinguishedFromMissingAndCannotAuthorizeRestore()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-corrupt-backup-state-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            string backupRoot = System.IO.Path.Combine(directory, "backups");
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);

            string patchedHash = AntigravityPatchEngine.Hash(path);
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));
            string backupDirectory = System.IO.Path.Combine(backupRoot, "antigravity", "backups", identity);
            string manifestPath = System.IO.Path.Combine(backupDirectory, "current.json");
            using var manifest = JsonDocument.Parse(System.IO.File.ReadAllText(manifestPath));
            string originalHash = manifest.RootElement.GetProperty("OriginalHash").GetString()!;
            System.IO.File.WriteAllText(System.IO.Path.Combine(backupDirectory, originalHash + ".bin"), "corrupt");

            Assert.Equal(AntigravityBackupState.Invalid, AntigravityPatchEngine.GetBackupState(path, "VsCode"));
            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));

            var inspected = await AntigravityPatcherService.GetStatusAsync(root: directory);
            Assert.Equal(AntigravityBackupState.Invalid, inspected.VsCode.BackupState);
            Assert.False(inspected.VsCode.HasBackup);
            Assert.False(inspected.VsCode.CanRestore);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RestoredTargetDoesNotHideCorruptBackupBlob()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-restored-corrupt-backup-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            string backupRoot = System.IO.Path.Combine(directory, "backups");
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            string originalHash = AntigravityPatchEngine.Hash(path);
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            AntigravityPatchEngine.Restore(path, "VsCode", default);

            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));
            string backupDirectory = System.IO.Path.Combine(backupRoot, "antigravity", "backups", identity);
            System.IO.File.WriteAllText(System.IO.Path.Combine(backupDirectory, originalHash + ".bin"), "corrupt");

            bool targetMatchesOriginal;
            Assert.Equal(AntigravityBackupState.Invalid, AntigravityPatchEngine.InspectBackup(path, "VsCode", out targetMatchesOriginal));
            Assert.True(targetMatchesOriginal);
            var inspected = await AntigravityPatcherService.GetStatusAsync(root: directory);
            Assert.Equal(AntigravityBackupState.Invalid, inspected.VsCode.BackupState);
            Assert.False(inspected.VsCode.HasBackup);
            Assert.True(inspected.VsCode.TargetMatchesSavedOriginal);
            Assert.Contains("SHA-256", inspected.VsCode.RestoreReason);

            var repeatedRestore = await AntigravityPatcherService.RestoreAsync("VsCode", root: directory);
            Assert.True(repeatedRestore.Succeeded);
            Assert.Equal(0, repeatedRestore.ChangedCount);
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.Equal(AntigravityBackupState.Invalid, repeatedRestore.VsCode.BackupState);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RestoreAllReportsPartialWhenAnUnknownComponentHasNoVerifiedBackup()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-restore-all-unknown-component-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string extension = System.IO.Path.Combine(directory, "extension.js");
        string languageServer = System.IO.Path.Combine(directory, "language_server.exe");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(extension, Source, new UTF8Encoding(false));
            string originalHash = AntigravityPatchEngine.Hash(extension);
            AntigravityPatchEngine.Apply(extension, "VsCode", default);
            System.IO.File.Copy(typeof(AntigravityHubInstallerTests).Assembly.Location, languageServer);

            var before = await AntigravityPatcherService.GetStatusAsync(root: directory);
            Assert.Equal("Unknown", before.LanguageServer.State);
            Assert.True(before.VsCode.CanRestore);

            var restored = await AntigravityPatcherService.RestoreAsync(root: directory);

            Assert.False(restored.Succeeded);
            Assert.Equal(1, restored.ChangedCount);
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(extension));
            Assert.Equal("Unknown", restored.LanguageServer.State);
            Assert.Contains(restored.Logs, line => line.Contains("полнота восстановления не подтверждена", StringComparison.Ordinal));
            Assert.Contains("не полностью", restored.Summary);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("malformed-json")]
    [InlineData("oversized-manifest")]
    [InlineData("unsupported-version")]
    [InlineData("wrong-component")]
    [InlineData("wrong-target")]
    public void InvalidBackupManifestNeverAuthorizesRestore(string mutation)
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-invalid-manifest-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            string backupRoot = System.IO.Path.Combine(directory, "backups");
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));
            string manifestPath = System.IO.Path.Combine(backupRoot, "antigravity", "backups", identity, "current.json");

            if (mutation == "malformed-json")
                System.IO.File.WriteAllText(manifestPath, "{");
            else if (mutation == "oversized-manifest")
                System.IO.File.WriteAllText(manifestPath, new string('x', 8193));
            else
            {
                JsonObject manifest = JsonNode.Parse(System.IO.File.ReadAllText(manifestPath))!.AsObject();
                if (mutation == "unsupported-version") manifest["Version"] = 2;
                if (mutation == "wrong-component") manifest["Component"] = "Ide";
                if (mutation == "wrong-target") manifest["Target"] = System.IO.Path.Combine(directory, "other.js");
                System.IO.File.WriteAllText(manifestPath, manifest.ToJsonString());
            }

            Assert.Equal(AntigravityBackupState.Invalid, AntigravityPatchEngine.GetBackupState(path, "VsCode"));
            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Throws<InvalidOperationException>(() => AntigravityPatchEngine.Restore(path, "VsCode", default));
            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ApplyRepairsInterruptedOrCorruptContentAddressedBackupAtomically()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-backup-repair-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            string backupRoot = System.IO.Path.Combine(directory, "backups");
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            byte[] original = new UTF8Encoding(false).GetBytes(Source);
            System.IO.File.WriteAllBytes(path, original);
            string originalHash = AntigravityPatchEngine.Hash(path);
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));
            string backupDirectory = System.IO.Path.Combine(backupRoot, "antigravity", "backups", identity);
            System.IO.Directory.CreateDirectory(backupDirectory);
            string backup = System.IO.Path.Combine(backupDirectory, originalHash + ".bin");
            System.IO.File.WriteAllText(backup, "partial backup from interrupted write");

            AntigravityPatchEngine.Apply(path, "VsCode", default);

            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Equal(original, System.IO.File.ReadAllBytes(backup));
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(original, System.IO.File.ReadAllBytes(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task KillingApplyAfterManifestCommitLeavesOriginalAndRetryRestoresConsistentState()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-crash-apply-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string appData = System.IO.Path.Combine(directory, "backups");
        byte[] original = new UTF8Encoding(false).GetBytes(Source);
        System.IO.File.WriteAllBytes(path, original);
        string originalHash = AntigravityPatchEngine.Hash(path);
        string backup = BackupPath(path, appData, originalHash);
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", appData);
        try
        {
            await KillCrashWorkerAtCheckpoint("apply", path, "Apply.ManifestCommitted", directory, appData);

            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.Equal(original, System.IO.File.ReadAllBytes(backup));
            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Single(System.IO.Directory.GetFiles(directory, "extension.js.gx-*.tmp"));

            AntigravityPatchEngine.Apply(path, "VsCode", default);
            Assert.Empty(System.IO.Directory.GetFiles(directory, "extension.js.gx-*.tmp"));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.Empty(System.IO.Directory.GetFiles(directory, "extension.js.gx-*.tmp"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task KillingApplyAfterAtomicReplaceLeavesValidBackupAndAllowsExactRestore()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-crash-apply-replace-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string appData = System.IO.Path.Combine(directory, "backups");
        byte[] original = new UTF8Encoding(false).GetBytes(Source);
        System.IO.File.WriteAllBytes(path, original);
        string originalHash = AntigravityPatchEngine.Hash(path);
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", appData);
        try
        {
            await KillCrashWorkerAtCheckpoint("apply", path, "Apply.TargetReplaced", directory, appData);

            using (var patched = System.IO.File.OpenRead(path))
                Assert.Equal("Patched", AntigravityPatchEngine.Analyze(patched, "VsCode").State);
            Assert.Equal(original, System.IO.File.ReadAllBytes(BackupPath(path, appData, originalHash)));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            using (AntigravityPatchEngine.AcquireOperationLock(path, default)) { }
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task KillingRestoreAfterAtomicReplaceLeavesVerifiedOriginalAndReleasesLock()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-crash-restore-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string appData = System.IO.Path.Combine(directory, "backups");
        byte[] original = new UTF8Encoding(false).GetBytes(Source);
        System.IO.File.WriteAllBytes(path, original);
        string originalHash = AntigravityPatchEngine.Hash(path);
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", appData);
        try
        {
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            await KillCrashWorkerAtCheckpoint("restore", path, "Restore.TargetReplaced", directory, appData);

            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            using (AntigravityPatchEngine.AcquireOperationLock(path, default)) { }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task KillingRestoreBeforeReplaceLeavesPatchedTargetAndRetryCleansOrphanTemp()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-crash-restore-temp-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string appData = System.IO.Path.Combine(directory, "backups");
        byte[] original = new UTF8Encoding(false).GetBytes(Source);
        System.IO.File.WriteAllBytes(path, original);
        string originalHash = AntigravityPatchEngine.Hash(path);
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", appData);
        try
        {
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);
            await KillCrashWorkerAtCheckpoint("restore", path, "Restore.TempReady", directory, appData);

            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Single(System.IO.Directory.GetFiles(directory, "extension.js.gx-*.tmp"));

            AntigravityPatchEngine.Restore(path, "VsCode", default);

            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
            Assert.Empty(System.IO.Directory.GetFiles(directory, "extension.js.gx-*.tmp"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    private static string BackupPath(string target, string appData, string originalHash)
    {
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(target).ToUpperInvariant())));
        return System.IO.Path.Combine(appData, "antigravity", "backups", identity, originalHash + ".bin");
    }

    private static async Task KillCrashWorkerAtCheckpoint(string operation, string target, string checkpoint, string directory, string appData)
    {
        var testOutput = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        string configuration = testOutput.Parent!.Name;
        string testsDirectory = testOutput.Parent!.Parent!.Parent!.Parent!.FullName;
        string worker = System.IO.Path.Combine(testsDirectory, "AntigravityCrashWorker", "bin", configuration,
            "net10.0-windows", "win-x64", "GxbrielZapret.CrashWorker.exe");
        Assert.True(System.IO.File.Exists(worker), $"Crash worker was not built: {worker}");
        string marker = System.IO.Path.Combine(directory, "checkpoint.txt");
        var start = new ProcessStartInfo(worker)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(operation);
        start.ArgumentList.Add(target);
        start.ArgumentList.Add(checkpoint);
        start.ArgumentList.Add(marker);
        start.Environment["GXBRIEL_ZAPRET_APPDATA_ROOT"] = appData;

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start Antigravity crash worker.");
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!System.IO.File.Exists(marker) && !child.HasExited && DateTime.UtcNow < deadline)
                await Task.Delay(25);
            Assert.True(System.IO.File.Exists(marker),
                $"Crash worker exited or timed out before {checkpoint} (exit: {(child.HasExited ? child.ExitCode.ToString() : "running")}).");

            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
        }
    }

    [Fact]
    public void RestoreCancellationLeavesCurrentPatchedFileAndBackupAvailable()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-cancel-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);
            using var cancellation = new System.Threading.CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsAny<System.OperationCanceledException>(() => AntigravityPatchEngine.Restore(path, "VsCode", cancellation.Token));
            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ConcurrentUpdateBeforeRestoreReplaceIsRejectedWithoutOverwritingNewFile()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-update-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string updated = System.IO.File.ReadAllText(path) + "\n// vendor update";
            System.IO.File.WriteAllText(path, updated, new UTF8Encoding(false));
            string updatedHash = AntigravityPatchEngine.Hash(path);

            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Throws<System.InvalidOperationException>(() => AntigravityPatchEngine.Restore(path, "VsCode", default));
            Assert.Equal(updatedHash, AntigravityPatchEngine.Hash(path));
            Assert.Equal(updated, System.IO.File.ReadAllText(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RestoreReplaceFailureLeavesPatchedTargetAndVerifiedBackup()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-replace-failure-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);

            // Windows cannot atomically replace a file while another handle denies delete sharing.
            using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                Assert.ThrowsAny<System.IO.IOException>(() => AntigravityPatchEngine.Restore(path, "VsCode", default));

            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Empty(System.IO.Directory.EnumerateFiles(directory, "*.gx-*.tmp", System.IO.SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RestoreCancellationWhileAnotherOperationOwnsTheLockPreservesTarget()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-lock-cancel-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);

            using (AntigravityPatchEngine.AcquireOperationLock(path, default))
            using (var cancellation = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
                Assert.ThrowsAny<System.OperationCanceledException>(() => AntigravityPatchEngine.Restore(path, "VsCode", cancellation.Token));

            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(Source, System.IO.File.ReadAllText(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task OperationLockSerializesAgainstAnotherProcessAndReleasesAfterExit()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-process-lock-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        Process? child = null;
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            System.IO.File.WriteAllText(path, Source, new UTF8Encoding(false));
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            string patchedHash = AntigravityPatchEngine.Hash(path);

            string powershell = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            Assert.True(System.IO.File.Exists(powershell), "Windows PowerShell is required for the cross-process lock test.");
            var start = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("$s=[System.IO.File]::Open($env:GXBRIEL_OPERATION_LOCK_PATH,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None); [Console]::Out.WriteLine('LOCKED'); [Console]::Out.Flush(); Start-Sleep -Seconds 30; $s.Dispose()");
            start.Environment["GXBRIEL_OPERATION_LOCK_PATH"] = AntigravityPatchEngine.GetOperationLockPath(path);
            child = Process.Start(start) ?? throw new InvalidOperationException("Could not start lock-holder process.");

            string? ready = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("LOCKED", ready);
            using (var cancellation = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
                Assert.ThrowsAny<System.OperationCanceledException>(() => AntigravityPatchEngine.AcquireOperationLock(path, cancellation.Token));

            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using (AntigravityPatchEngine.AcquireOperationLock(path, default)) { }

            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(Source, System.IO.File.ReadAllText(path));
        }
        finally
        {
            if (child is { HasExited: false })
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            child?.Dispose();
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void InterruptedApplyAfterManifestCommitCanRetryWithoutDamagingInstall()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-interrupted-apply-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "extension.js");
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            string backupRoot = System.IO.Path.Combine(directory, "backups");
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", backupRoot);
            byte[] original = new UTF8Encoding(false).GetBytes(Source);
            System.IO.File.WriteAllBytes(path, original);
            string originalHash = AntigravityPatchEngine.Hash(path);
            byte[] patched = AntigravityPatchEngine.AnalyzeText(Source, "VsCode").Text!;
            string patchedHash = Convert.ToHexString(SHA256.HashData(patched));
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));
            string backupDirectory = System.IO.Path.Combine(backupRoot, "antigravity", "backups", identity);
            System.IO.Directory.CreateDirectory(backupDirectory);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(backupDirectory, originalHash + ".bin"), original);
            System.IO.File.WriteAllText(System.IO.Path.Combine(backupDirectory, "current.json"), JsonSerializer.Serialize(
                new { Version = 1, Target = System.IO.Path.GetFullPath(path), OriginalHash = originalHash, PatchedHash = patchedHash, Component = "VsCode" }));

            // This is the durable state after the manifest move but before File.Replace.
            Assert.False(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));

            AntigravityPatchEngine.Apply(path, "VsCode", default);

            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.Equal(patchedHash, AntigravityPatchEngine.Hash(path));
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(original, System.IO.File.ReadAllBytes(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void KnownHubInstallerIsPatchedIdempotentlyBeforeNetworkAcquisition()
    {
        var plan = AntigravityPatchEngine.AnalyzeText(Source, "VsCode");
        Assert.Equal("Unpatched", plan.State);
        Assert.Equal("hub-installer-1.11-v1", plan.RuleId);
        string patched = Encoding.UTF8.GetString(plan.Text!);
        Assert.Contains(AntigravityHubInstaller.Guard + AntigravityHubInstaller.Acquisition, patched);
        var checkedPlan = AntigravityPatchEngine.AnalyzeText(patched, "VsCode");
        Assert.Equal("Patched", checkedPlan.State);
        Assert.Null(checkedPlan.Text);
        Assert.Equal(Source, patched.Replace(AntigravityHubInstaller.Guard, ""));
    }

    [Fact]
    public async Task RecheckAndRepairAppliesOnlyValidatedHubRuleAndVerifiesBackup()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-repair-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(directory, "resources", "app", "extensions", "agy", "vscode"));
        string component = System.IO.Path.Combine(directory, "resources", "app", "extensions", "agy", "vscode", "extension.js");
        System.IO.File.WriteAllText(component, Source, new UTF8Encoding(false));
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            var report = await AntigravityRepairService.RecheckAndRepairAsync(directory);
            Assert.Equal(RepairOutcome.RepairedAndVerified, report.Outcome);
            Assert.True(report.Status.VsCode.IsPatched);
            Assert.True(report.Status.VsCode.HasBackup);
            Assert.Contains("не проверены", report.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RestoreExactRunsFreshInstallationInspectionAndReportsItsScope()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gx-hub-restore-report-" + Guid.NewGuid().ToString("N"));
        string extensionDirectory = System.IO.Path.Combine(directory, "resources", "app", "extensions", "agy", "vscode");
        System.IO.Directory.CreateDirectory(extensionDirectory);
        string component = System.IO.Path.Combine(extensionDirectory, "extension.js");
        System.IO.File.WriteAllText(component, Source, new UTF8Encoding(false));
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        try
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", System.IO.Path.Combine(directory, "backups"));
            var applied = await AntigravityPatcherService.PatchAsync("VsCode", root: directory);
            Assert.True(applied.Succeeded, applied.Summary);
            Assert.True(applied.VsCode.IsPatched);

            var report = await AntigravityRepairService.RestoreExactAsync(directory, target: "VsCode");

            Assert.Equal(RepairOutcome.RestoredExact, report.Outcome);
            Assert.Equal("Unpatched", report.Status.VsCode.State);
            Assert.Equal(Source, System.IO.File.ReadAllText(component));
            Assert.Contains("Повторно проверены компоненты", report.Message);
            Assert.Contains("Общая совместимость установки этим не подтверждена", report.Message);

            var repeated = await AntigravityRepairService.RestoreExactAsync(directory);
            Assert.Equal(RepairOutcome.AlreadyRestored, repeated.Outcome);
            Assert.Equal(0, repeated.Status.ChangedCount);
            Assert.Contains("Файл уже совпадает", repeated.Message);
            Assert.Equal(Source, System.IO.File.ReadAllText(component));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("renamed")]
    [InlineData("missing-export")]
    [InlineData("minimum-version-changed")]
    [InlineData("stray-marker")]
    public void ChangedOrMixedHubInstallerIsNeverWritten(string change)
    {
        string source = change switch
        {
            "duplicate" => Source + AntigravityHubInstaller.Acquisition,
            "renamed" => Source.Replace("existingBinaryValid:nb", "existingBinaryValid:other"),
            "missing-export" => Source.Replace("Va.checkBinaryVersion=Ib;", ""),
            "minimum-version-changed" => Source.Replace("MIN_AGY_VERSION", "MINIMUM_AGY_VERSION"),
            _ => Source + "/* GXBRIEL_AG_VALIDATED_HUB_BINARY_V1 */"
        };
        var plan = AntigravityPatchEngine.AnalyzeText(source, "VsCode");
        Assert.Equal("Unknown", plan.State);
        Assert.Null(plan.Text);
        Assert.Empty(plan.Changes);
    }
}

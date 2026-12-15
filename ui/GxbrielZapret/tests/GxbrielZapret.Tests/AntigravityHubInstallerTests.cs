using System.Text;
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
            AntigravityPatchEngine.Apply(path, "VsCode", default);
            Assert.True(AntigravityPatchEngine.CanRestore(path, "VsCode"));
            Assert.NotEqual(hash, AntigravityPatchEngine.Hash(path));
            using (var patched = System.IO.File.OpenRead(path)) Assert.Equal("Patched", AntigravityPatchEngine.Analyze(patched, "VsCode").State);
            AntigravityPatchEngine.Restore(path, "VsCode", default);
            Assert.Equal(hash, AntigravityPatchEngine.Hash(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            System.IO.Directory.Delete(directory, true);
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

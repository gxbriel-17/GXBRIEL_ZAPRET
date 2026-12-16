using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityPatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gx-ag-readonly-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
    private const string OriginalIde = "let a=(resetIsTierGCPTos(),this.account.isGoogleInternal);";
    private const string ModifiedIde = "let a=(resetIsTierGCPTos(),true);";

    public AntigravityPatcherTests()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", Path.Combine(_root, "data"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", _previous);
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Write(string relative, string value)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task EligibilityPatcherSignaturesAreReadOnlyAndNotReportedAsSuccess()
    {
        string path = Write("resources/app/out/main.js", OriginalIde);
        string before = AntigravityPatchEngine.Hash(path);
        var plan = AntigravityPatchEngine.AnalyzeText(OriginalIde, "Ide");
        Assert.Equal("Unpatched", plan.State);
        Assert.Empty(plan.Changes);
        Assert.Null(plan.Text);

        Assert.Throws<InvalidOperationException>(() => AntigravityPatchEngine.Apply(path, "Ide", default));
        var result = await AntigravityPatcherService.PatchAsync("Ide", root: _root);
        Assert.False(result.Succeeded);
        Assert.Equal(0, result.ChangedCount);
        Assert.Equal(before, AntigravityPatchEngine.Hash(path));
        Assert.False(result.Ide.CanPatch);
        Assert.False(result.Ide.IsPatched);
    }

    [Fact]
    public async Task PatchAllReportsPartialWhenHubRuleAppliesButOtherFoundComponentsAreReadOnly()
    {
        Write("Antigravity.exe", "fixture");
        string ide = "let a=(resetIsTierGCPTos(),this.account.isGoogleInternal);";
        Write("resources/app/out/main.js", ide);
        string hubSource = "Va.checkBinaryVersion=Ib;Va.acquireInstalledBinaryPath=Oc;" +
            AntigravityHubInstaller.Validation + ";" + AntigravityHubInstaller.Acquisition;
        string hub = Write("resources/app/extensions/agy/vscode/extension.js", hubSource);

        var result = await AntigravityPatcherService.PatchAsync("All", root: _root);

        Assert.False(result.Succeeded);
        Assert.Equal(1, result.ChangedCount);
        Assert.Equal("Unpatched", result.Ide.State);
        Assert.True(result.VsCode.IsPatched);
        Assert.Contains(result.Logs, line => line.Contains("main.js: пропущен", StringComparison.Ordinal));
        Assert.Contains("GXBRIEL_AG_VALIDATED_HUB_BINARY_V1", File.ReadAllText(hub), StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyEligibilityMutationIsDetectedWithoutGreenSuccess()
    {
        var plan = AntigravityPatchEngine.AnalyzeText(ModifiedIde, "Ide");
        Assert.Equal("LegacyModified", plan.State);
        Assert.Empty(plan.Changes);
        Assert.Null(plan.Text);
        var status = new AntigravityComponentStatus { Key = "Ide", Name = "IDE", State = plan.State, Path = Write("modified.js", ModifiedIde) };
        Assert.False(status.IsPatched);
        Assert.False(status.CanPatch);
        Assert.Contains("не подтверждён", status.StateDisplay);
    }

    [Fact]
    public void NativeComponentRequiresEveryMatchingSchemaAndRemainsReadOnly()
    {
        var region = new AntigravityPatchPlan("Unpatched", "region schema", []);
        var codeAssist = new AntigravityPatchPlan("Unpatched", "code assist schema", []);
        var languageServer = AntigravityPatchEngine.AnalyzeNativeSchemas("LanguageServer", region, null);
        var partialCli = AntigravityPatchEngine.AnalyzeNativeSchemas("Agy", region, null);
        var completeCli = AntigravityPatchEngine.AnalyzeNativeSchemas("Agy", region, codeAssist);
        var legacyCli = AntigravityPatchEngine.AnalyzeNativeSchemas("Agy", region,
            new AntigravityPatchPlan("LegacyModified", "old rename", []));

        Assert.Equal("Unpatched", languageServer.State);
        Assert.Equal("Unknown", partialCli.State);
        Assert.Equal("Unpatched", completeCli.State);
        Assert.Equal("LegacyModified", legacyCli.State);
        Assert.All(new[] { languageServer, partialCli, completeCli, legacyCli }, plan => Assert.Empty(plan.Changes));
        Assert.DoesNotContain(new[] { languageServer, partialCli, completeCli, legacyCli }, plan => plan.Text is not null);
    }

    [Fact]
    public async Task LegacyBackupRestoresExactBytesAndIsVerifiedAfterAtomicReplace()
    {
        string path = Write("resources/app/out/main.js", ModifiedIde);
        byte[] original = Encoding.UTF8.GetBytes(OriginalIde);
        string originalHash = Convert.ToHexString(SHA256.HashData(original));
        string patchedHash = AntigravityPatchEngine.Hash(path);
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        string backupDir = Path.Combine(AppPaths.AppDataRoot, "antigravity", "backups", identity);
        Directory.CreateDirectory(backupDir);
        File.WriteAllBytes(Path.Combine(backupDir, originalHash + ".bin"), original);
        File.WriteAllText(Path.Combine(backupDir, "current.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Target = Path.GetFullPath(path),
            OriginalHash = originalHash,
            PatchedHash = patchedHash,
            Component = "Ide"
        }));

        Assert.True(AntigravityPatchEngine.CanRestore(path, "Ide"));
        var unknownVersion = new AntigravityComponentStatus { Key = "Ide", Path = path, State = "Unknown", HasBackup = true };
        Assert.True(unknownVersion.CanRestore);
        Assert.False(unknownVersion.CanPatch);
        AntigravityPatchEngine.Restore(path, "Ide", default);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(originalHash, AntigravityPatchEngine.Hash(path));
        Assert.False(AntigravityPatchEngine.CanRestore(path, "Ide"));
    }

    [Fact]
    public void WrongHashAndVersionBackupCannotOverwriteCurrentInstallation()
    {
        string path = Write("main.js", ModifiedIde);
        string current = AntigravityPatchEngine.Hash(path);
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        string backupDir = Path.Combine(AppPaths.AppDataRoot, "antigravity", "backups", identity);
        Directory.CreateDirectory(backupDir);
        byte[] bogus = Encoding.UTF8.GetBytes("wrong version");
        string bogusHash = Convert.ToHexString(SHA256.HashData(bogus));
        File.WriteAllBytes(Path.Combine(backupDir, bogusHash + ".bin"), bogus);
        File.WriteAllText(Path.Combine(backupDir, "current.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Target = Path.GetFullPath(path),
            OriginalHash = bogusHash,
            PatchedHash = new string('0', 64),
            Component = "Ide"
        }));
        Assert.False(AntigravityPatchEngine.CanRestore(path, "Ide"));
        Assert.Throws<InvalidOperationException>(() => AntigravityPatchEngine.Restore(path, "Ide", default));
        Assert.Equal(current, AntigravityPatchEngine.Hash(path));
    }

    [Fact]
    public async Task MonitorNeverWritesAfterUpdateEvenWhenLegacyAutoPatchSettingIsTrue()
    {
        string path = Write("main.js", OriginalIde);
        string before = AntigravityPatchEngine.Hash(path);
        var monitor = new AntigravityUpdateMonitor(Path.Combine(_root, "monitor"));
        var result = await monitor.CheckAsync(_root, force: true, autoPatch: true);
        Assert.NotNull(result);
        Assert.Equal(before, AntigravityPatchEngine.Hash(path));
        Assert.DoesNotContain(result!.Status!.Components, c => c.IsPatched);
    }
}

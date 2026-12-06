using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GxbrielZapret.Services.Platform;

public enum RepairOutcome
{
    AlreadyHealthy,
    RepairedAndVerified,
    UnsupportedNoWrite,
    ProcessesRunning,
    RestoredExact,
    Failed
}

public sealed record AntigravityRepairReport(
    RepairOutcome Outcome,
    AntigravityStatusResult Status,
    string Message);

/// <summary>
/// Post-update compatibility recheck, safe repair, and exact restore for Antigravity (GXB-194).
/// Enforces NO-WRITE on unknown signatures and post-write verification.
/// </summary>
public static class AntigravityRepairService
{
    public static async Task<AntigravityRepairReport> RecheckAndRepairAsync(
        string? installationRoot = null,
        CancellationToken ct = default)
    {
        var status = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);

        if (status.PatchAggregateState is "ALL_PATCHED" or "NOT_REQUIRED")
        {
            return new AntigravityRepairReport(
                RepairOutcome.AlreadyHealthy,
                status,
                "Совместимость подтверждена: все компоненты уже пропатчены или не требуют патча.");
        }

        var found = status.Components.Where(c => c.IsFound).ToArray();
        if (found.Length == 0 || found.All(c => c.State is "Unknown" or "PackedUnsupported" or "ExternalPatch" or "ExternalPartial"))
        {
            return new AntigravityRepairReport(
                RepairOutcome.UnsupportedNoWrite,
                status,
                "Неизвестная или внешне изменённая версия Antigravity — запись запрещена (NO WRITE).");
        }

        if (AntigravityPatcherService.GetRunningProcessNames(installationRoot).Count > 0)
        {
            return new AntigravityRepairReport(
                RepairOutcome.ProcessesRunning,
                status,
                "Закройте Antigravity перед восстановлением патча.");
        }

        var patched = await AntigravityPatcherService.PatchAsync("All", ct, installationRoot).ConfigureAwait(false);
        if (patched.Succeeded && patched.PatchAggregateState is "ALL_PATCHED" or "PARTIAL")
        {
            return new AntigravityRepairReport(
                RepairOutcome.RepairedAndVerified,
                patched,
                $"Патч восстановлен и проверен ({patched.PatchAggregateState}, изменено: {patched.ChangedCount}).");
        }

        return new AntigravityRepairReport(
            RepairOutcome.Failed,
            patched,
            patched.Summary);
    }

    public static async Task<AntigravityRepairReport> RestoreExactAsync(
        string? installationRoot = null,
        CancellationToken ct = default)
    {
        if (AntigravityPatcherService.GetRunningProcessNames(installationRoot).Count > 0)
        {
            var current = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);
            return new AntigravityRepairReport(
                RepairOutcome.ProcessesRunning,
                current,
                "Закройте Antigravity перед точным откатом файлов.");
        }

        var restored = await AntigravityPatcherService.RestoreAsync("All", ct, installationRoot).ConfigureAwait(false);
        return new AntigravityRepairReport(
            restored.Succeeded ? RepairOutcome.RestoredExact : RepairOutcome.Failed,
            restored,
            restored.Succeeded
                ? $"Исходные файлы восстановлены по резервной копии (изменено: {restored.ChangedCount})."
                : restored.Summary);
    }
}

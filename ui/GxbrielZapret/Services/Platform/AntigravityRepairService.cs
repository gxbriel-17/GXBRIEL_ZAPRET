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
    AlreadyRestored,
    RestoredExact,
    RestoredUnverified,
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

        if (status.PatchAggregateState == "NOT_REQUIRED")
        {
            return new AntigravityRepairReport(
                RepairOutcome.AlreadyHealthy,
                status,
                "Обнаруженная установка не содержит компонентов, требующих отдельной проверки.");
        }

        // The one known repairable compatibility rule is the validated Hub installer path.
        // It skips redundant acquisition only after the bundled minimum-version check succeeds;
        // it does not alter auth, eligibility, or server responses.
        if (!status.SelectionRequired && status.VsCode.CanPatch)
        {
            if (AntigravityPatcherService.GetRunningProcessNames(installationRoot).Count > 0)
                return new AntigravityRepairReport(RepairOutcome.ProcessesRunning, status,
                    "Закройте Antigravity перед применением проверенного правила установщика Hub.");
            var applied = await AntigravityPatcherService.PatchAsync("VsCode", ct, installationRoot).ConfigureAwait(false);
            var verified = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);
            if (applied.Succeeded && verified.VsCode.IsPatched && verified.VsCode.HasBackup)
                return new AntigravityRepairReport(RepairOutcome.RepairedAndVerified, verified,
                    "Проверенное локальное правило Hub записано и повторно проверено с точной резервной копией. Eligibility и ответ модели не проверены.");
            return new AntigravityRepairReport(RepairOutcome.Failed, verified,
                "Проверенное правило Hub не прошло post-write проверку; используйте только точное восстановление, если оно доступно.");
        }

        var found = status.Components.Where(c => c.IsFound).ToArray();
        if (found.Length == 0 || found.All(c => c.State is "Unknown" or "PackedUnsupported" or "ExternalPatch" or "ExternalPartial"))
        {
            return new AntigravityRepairReport(
                RepairOutcome.UnsupportedNoWrite,
                status,
                "Автоматическое изменение отключено. Для прежней или неизвестной версии проверьте допустимость компонентов в официальном установщике; если найдена валидная копия GX, выполните точное восстановление.");
        }

        if (AntigravityPatcherService.GetRunningProcessNames(installationRoot).Count > 0)
        {
            return new AntigravityRepairReport(
                RepairOutcome.ProcessesRunning,
                status,
                "Закройте Antigravity перед восстановлением резервной копии.");
        }

        return new AntigravityRepairReport(
            RepairOutcome.UnsupportedNoWrite,
            status,
            "Патчи, меняющие поведение Antigravity, не применяются. Проверка завершена без записи; при необходимости используйте точное восстановление или официальный установщик.");
    }

    public static async Task<AntigravityRepairReport> RestoreExactAsync(
        string? installationRoot = null,
        CancellationToken ct = default,
        string target = "All")
    {
        if (AntigravityPatcherService.GetRunningProcessNames(installationRoot).Count > 0)
        {
            var current = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);
            return new AntigravityRepairReport(
                RepairOutcome.ProcessesRunning,
                current,
                "Закройте Antigravity перед точным откатом файлов.");
        }

        var restored = await AntigravityPatcherService.RestoreAsync(target, ct, installationRoot).ConfigureAwait(false);
        if (!restored.Succeeded && (restored.ChangedCount > 0 || restored.Components.Any(c => c.CanRestore) || !restored.Components.Any(c => c.IsFound)))
        {
            return new AntigravityRepairReport(RepairOutcome.Failed, restored, restored.Summary);
        }

        // RestoreAsync verifies each replaced file against the saved original hash. Run a fresh
        // installation scan as a separate recovery-report stage so the report does not confuse
        // per-file rollback success with whole-install compatibility or health.
        AntigravityStatusResult postRestore;
        try
        {
            postRestore = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new AntigravityRepairReport(RepairOutcome.RestoredUnverified, restored,
                $"Файлы восстановлены по SHA-256, но повторная проверка установки завершилась ошибкой: {ex.Message}");
        }

        if (!postRestore.Succeeded || postRestore.Components.Any(c => c.IsFound && c.State == "Error"))
        {
            return new AntigravityRepairReport(RepairOutcome.RestoredUnverified, postRestore,
                $"Файлы восстановлены по SHA-256, но повторная проверка установки не завершилась успешно: {postRestore.Summary}");
        }

        string componentStates = string.Join("; ", postRestore.Components.Where(c => c.IsFound)
            .Select(c => $"{c.Name}: {c.State}"));
        bool alreadyRestored = restored.ChangedCount == 0;
        return new AntigravityRepairReport(
            alreadyRestored ? RepairOutcome.AlreadyRestored : RepairOutcome.RestoredExact,
            postRestore,
            $"{(alreadyRestored ? "Файл уже совпадает" : "Точная копия восстановлена")} с SHA-256 сохранённого исходника (изменено: {restored.ChangedCount}). Повторно проверены компоненты: {componentStates}. Общая совместимость установки этим не подтверждена.");
    }
}

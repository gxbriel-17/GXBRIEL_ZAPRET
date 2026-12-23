using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using GxbrielZapret.Localization;

namespace GxbrielZapret.Services.Platform;

public sealed class AntigravityComponentStatus
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public string State { get; set; } = "NotFound";
    public string? Version { get; set; }
    public string? Architecture { get; set; }
    public bool HasBackup { get; set; }
    public AntigravityBackupState BackupState { get; set; } = AntigravityBackupState.Missing;
    public bool TargetMatchesSavedOriginal { get; set; }
    public string Details { get; set; } = "";
    public string PatchRule { get; set; } = "";
    public string OperationError { get; set; } = "";
    public AntigravityAsarInspection? AsarInspection { get; set; }
    public bool RequiredForIde { get; set; }
    public bool IsFound => !string.IsNullOrWhiteSpace(Path);
    public bool IsStandaloneCli => Key == "Agy" && IsFound && AntigravityDiscovery.InstallRootFor(Path!) is null;
    public bool IsPatched => (Key == "VsCode" && PatchRule == "hub-installer-1.11-v1" && State == "Patched") ||
                             (Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1" && State == "Patched");
    public bool CanPatch => ((Key == "VsCode" && PatchRule == "hub-installer-1.11-v1") ||
                             (Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1")) &&
                            IsFound && (State is "Unpatched" or "Partial");
    // A valid manifest is bound to the exact current target hash and path, so it can authorize
    // restoration even when the current component version/signature is otherwise unknown.
    public bool CanRestore => IsFound && HasBackup && State is not ("Error" or "NotChecked" or "NotFound");
    public string PatchLabel => Loc.T(State == "NotChecked" ? "Не проверен" : State is "PackedCompanion" or "NotRequired" ? "Не требуется" : State == "PackedUnsupported" ? "Не поддерживается" : State is "ExternalPatch" or "ExternalPartial" ? "Другой патч" : State == "LegacyModified" ? "Устаревшее изменение" : IsPatched ? "Патч применён" : CanPatch ? "Готов к патчу" : !IsFound ? "Недоступен" : "Только диагностика");
    public string PatchReason => Loc.T(State switch
    {
        "NotChecked" => "Сначала проверьте файлы компонента.",
        "NotRequired" => "Для Antigravity IDE отдельный Language Server не требуется: его роль выполняет фоновый сервис agy --hub.",
        "NotFound" when Key == "Agy" && RequiredForIde => "Для этой IDE требуется CLI agy.exe. Первая загрузка выполняется установщиком Antigravity и требует доступа к серверу обновлений; патч не создаёт отсутствующий CLI.",
        "NotFound" when Key is "Agy" or "VsCode" => "Дополнительный компонент не найден. Для запуска IDE он не обязателен.",
        "NotFound" => "Компонент не установлен или не найден в выбранном каталоге.",
        "Patched" when Key == "VsCode" && PatchRule == "hub-installer-1.11-v1" => "Подтверждено локальное правило установщика Hub. Доступ аккаунта или ответ модели не проверены.",
        "Patched" when Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1" => "Патч проверки допуска (ineligible -> inexigible) применён; исходный файл сохранён в SHA-256 копии.",
        "Unpatched" when Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1" => "Найдено поле ineligible; компонент готов к патчу inexigible (как в Antigravity Unlocker).",
        "Partial" when Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1" => "Обнаружено смешанное состояние ineligible/inexigible; можно допатчить оставшиеся вхождения.",
        "Patched" or "LegacyModified" => "Обнаружено изменение старым патчером. Оно не подтверждает доступ и не будет повторно применено.",
        "Unknown" => "Версия не поддерживается: запись запрещена до проверки сигнатуры.",
        "ExternalPatch" or "ExternalPartial" => "Обнаружен другой способ патча. Накладывать патч GX поверх него нельзя.",
        "PackedUnsupported" when AsarInspection is not null => "Интерфейс упакован в app.asar; совместимое локальное изменение для этой версии не подтверждено. ASAR проверен только для чтения. Проверка не подтверждает доступ аккаунта или ответ модели.",
        "PackedUnsupported" => "Интерфейс упакован в app.asar. Совместимый патч интерфейса для этой сборки отсутствует. Патч Language Server не подтверждает доступность аккаунта в регионе.",
        "PackedCompanion" => "Для распознанной схемы правило применяется к Language Server. Архив app.asar отдельно не изменяется. Вход и ответ модели не проверены.",
        "Error" => "Проверка завершилась ошибкой. Повторите её перед изменением файлов.",
        _ => "Изменение доступно только для проверенного правила установщика Hub; eligibility и серверные ответы не изменяются."
    });
    public string RestoreReason => Loc.T(State == "NotChecked" ? "Сначала проверьте файлы компонента." :
        !IsFound ? "Компонент не найден: восстанавливать нечего." :
        State == "Error" ? "Проверка завершилась ошибкой. Повторите её перед изменением файлов." :
        BackupState == AntigravityBackupState.Invalid ? "Резервная копия найдена, но не прошла проверку пути или SHA-256. Автоматическое восстановление отключено." :
        BackupState == AntigravityBackupState.Unavailable ? "Не удалось проверить резервную копию из-за ошибки доступа к файлам." :
        TargetMatchesSavedOriginal ? "Текущий файл совпадает с сохранённым исходником; восстановление не требуется." :
        CanRestore ? "Восстановить копию, привязанную к текущему пути и SHA-256 файла. Версия установки не проверена." :
        IsPatched ? "Нет исходной копии GX для этого патча. Для восстановления используйте официальный установщик Antigravity." :
        "Нет проверенной резервной копии для текущего пути и SHA-256 файла.");
    public string ActionExplanation => !string.IsNullOrWhiteSpace(OperationError) ? "Операция не выполнена: " + OperationError :
        !IsFound || State is "Unknown" or "Error" or "NotChecked" or "ExternalPatch" or "ExternalPartial" ? PatchReason :
        State == "LegacyModified" && HasBackup ? Loc.T("Обнаружена проверенная копия GX: доступно точное восстановление.") : PatchReason;
    public string StateDisplay => State switch
    {
        "NotRequired" => "Не требуется (agy --hub)",
        "PackedUnsupported" => "Упакованный интерфейс · патч не поддерживается",
        "PackedCompanion" => "Основной файл · правило применяется к Language Server",
        "Patched" when Key == "VsCode" && PatchRule == "hub-installer-1.11-v1" => "Hub installer rule · model access not tested",
        "Patched" when Key is "LanguageServer" or "Agy" && PatchRule == "inexigible-v1" => Loc.T("Патч применён (inexigible)"),
        "Patched" or "LegacyModified" => Loc.T("Обнаружено прежнее изменение · доступ не подтверждён"), "Unpatched" => Loc.T("Исходное состояние"),
        "Partial" => Loc.T("Частичный патч"), "Unknown" => Loc.T("Неизвестная версия"),
        "ExternalPatch" => "Альтернативный патч", "ExternalPartial" => "Альтернативный / смешанный патч",
        "Error" => Loc.T("Ошибка проверки"), "NotChecked" => Loc.T("Не проверен"), _ => Loc.T("Не найден")
    };
    public string StateColor => State switch { "NotRequired" => "#75BB9F", "Patched" when IsPatched => "#75BB9F", "Unpatched" => "#A4A0AD", "LegacyModified" or "Partial" => "#C5B76B", "Error" => "#E594A1", _ => "#A4A0AD" };
    public string StateBadgeBg => "#202024";
}

public sealed class AntigravityStatusResult
{
    public AntigravityComponentStatus LanguageServer { get; set; } = new() { Key = "LanguageServer", Name = "Antigravity · Language Server" };
    public AntigravityComponentStatus Ide { get; set; } = new() { Key = "Ide", Name = "Antigravity IDE · main.js" };
    public AntigravityComponentStatus VsCode { get; set; } = new() { Key = "VsCode", Name = "Расширение VS Code" };
    public AntigravityComponentStatus Agy { get; set; } = new() { Key = "Agy", Name = "Antigravity CLI · agy" };
    public List<string> Logs { get; set; } = [];
    public string Timestamp { get; set; } = "";
    public bool Succeeded { get; set; }
    public int ChangedCount { get; set; }
    public string Summary { get; set; } = "";
    public string ProxyDiagnostic { get; set; } = "";
    public string ServerDiagnostic { get; set; } = "";
    public bool SelectionRequired { get; set; }
    public string? InstallationRoot { get; set; }
    public string? ApplicationVersion { get; set; }
    public IReadOnlyList<string> Installations { get; set; } = [];
    public string PatchAggregateState { get; set; } = "UNKNOWN";
    public string? ApplicationArchitecture { get; set; }
    public IReadOnlyList<AntigravityComponentStatus> Components => [LanguageServer, Ide, VsCode, Agy];
}

public static class AntigravityPatcherService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static bool RequiresExplicitRestoreTarget(string target, bool selectionRequired) =>
        target == "All" && selectionRequired;

    public static Task<AntigravityStatusResult> GetStatusAsync(CancellationToken ct = default, string? root = null) => ExecuteAsync("Status", "All", root, ct);
    public static async Task<AntigravityStatusResult> PatchAsync(string target = "All", CancellationToken ct = default, string? root = null)
    {
        if (target is not ("All" or "VsCode" or "LanguageServer" or "Agy"))
        {
            var denied = await GetStatusAsync(ct, root).ConfigureAwait(false);
            denied.Succeeded = false;
            denied.Summary = "Изменение IDE main.js отключено: используйте Language Server, CLI agy или расширение VS Code.";
            return denied;
        }
        var status = await GetStatusAsync(ct, root).ConfigureAwait(false);
        if (!status.VsCode.CanPatch && !status.VsCode.IsPatched && target == "VsCode")
        {
            status.Succeeded = false;
            status.Summary = "Установщик Hub не совпадает с проверенной версией. NO WRITE; компоненты не изменены.";
            return status;
        }
        return await ExecuteAsync("Patch", target, root, ct).ConfigureAwait(false);
    }
    public static Task<AntigravityStatusResult> RestoreAsync(string target = "All", CancellationToken ct = default, string? root = null) => ExecuteAsync("Restore", target, root, ct);

    private static async Task<AntigravityStatusResult> ExecuteAsync(string action, string target, string? root, CancellationToken ct)
    {
        if (target is not ("All" or "LanguageServer" or "Ide" or "VsCode" or "Agy")) throw new ArgumentException("Неизвестный компонент.", nameof(target));
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var result = new AntigravityStatusResult { Timestamp = DateTime.UtcNow.ToString("O") };
                result.ProxyDiagnostic = AntigravityProxyDiagnostic.Read();
                result.ServerDiagnostic = AntigravityServerDiagnostic.Read();
                result.Logs.Add(result.ProxyDiagnostic);
                var paths = AntigravityDiscovery.Find(root);
                result.Installations = AntigravityDiscovery.FindInstallations();
                result.SelectionRequired = string.IsNullOrWhiteSpace(root) && AntigravityDiscovery.RequiresSelection(result.Installations);
                result.InstallationRoot = paths.Where(p => p.Key is "LanguageServer" or "Ide" or "VsCode")
                    .Select(p => AntigravityDiscovery.InstallRootFor(p.Value)).FirstOrDefault(p => p is not null);
                if (result.InstallationRoot is not null)
                {
                    string? appExe = new[] { "Antigravity.exe", "Antigravity IDE.exe" }.Select(n => Path.Combine(result.InstallationRoot, n)).FirstOrDefault(File.Exists);
                    result.ApplicationVersion = appExe is null ? null : ReadFileVersion(appExe);
                    result.ApplicationArchitecture = appExe is null ? null : ReadPeArchitecture(appExe);
                }
                result.Agy.RequiredForIde = result.InstallationRoot is not null &&
                    File.Exists(Path.Combine(result.InstallationRoot, "resources/app/extensions/agy/vscode/extension.js"));
                bool isIdeInstallation = result.InstallationRoot is not null &&
                    (File.Exists(Path.Combine(result.InstallationRoot, "Antigravity IDE.exe")) ||
                     File.Exists(Path.Combine(result.InstallationRoot, "resources/app/extensions/agy/vscode/extension.js")));
                if (isIdeInstallation)
                {
                    result.Ide.Name = "Antigravity IDE · main.js";
                    result.VsCode.Name = "Antigravity IDE · расширение agy";
                    result.Agy.Name = "Antigravity IDE · CLI (agy)";
                    if (!paths.ContainsKey("LanguageServer"))
                    {
                        result.LanguageServer.Name = "Antigravity IDE · Language Server";
                        result.LanguageServer.State = "NotRequired";
                        result.LanguageServer.Details = result.LanguageServer.PatchReason;
                    }
                }
                else
                {
                    result.LanguageServer.Name = "Antigravity · Language Server";
                    result.Ide.Name = (paths.TryGetValue("Ide", out var ip) && Path.GetExtension(ip).Equals(".asar", StringComparison.OrdinalIgnoreCase))
                        ? "Antigravity · app.asar" : "Antigravity · main.js";
                    result.VsCode.Name = "Расширение VS Code";
                    result.Agy.Name = "Antigravity CLI · agy";
                }
                bool failed = false;
                int matched = 0;
                bool ambiguousBulkRestore = action == "Restore" && RequiresExplicitRestoreTarget(target, result.SelectionRequired);
                if (ambiguousBulkRestore)
                {
                    failed = true;
                    result.Logs.Add("Restore All остановлен: найдено несколько установок; выберите конкретный каталог. Файлы не изменены.");
                }
                foreach (var component in result.Components)
                {
                    ct.ThrowIfCancellationRequested();
                    component.Path = paths.GetValueOrDefault(component.Key);
                    if (component.Key == "VsCode" && component.Path is not null && AntigravityDiscovery.InstallRootFor(component.Path) is not null)
                        component.Name = "Antigravity IDE · расширение agy";
                    bool selected = target == "All" || target == component.Key;
                    if (component.Path is null)
                    {
                        if (component.State != "NotRequired") component.Details = component.PatchReason;
                        if (action != "Status" && target == component.Key && component.State != "NotRequired") failed = true;
                        if (action == "Patch" && target == "All" && component.RequiredForIde)
                        {
                            failed = true;
                            result.Logs.Add(component.Name + ": обязательный компонент не найден; установка проверена не полностью.");
                        }
                        continue;
                    }
                    try
                    {
                        bool targetMatchesSavedOriginal;
                        string? install = AntigravityDiscovery.InstallRootFor(component.Path);
                        component.Version = ReadComponentVersion(component.Key, component.Path, result.ApplicationVersion);
                        component.Architecture = ReadComponentArchitecture(component.Key, component.Path);
                        if (component.Key == "Ide" && Path.GetExtension(component.Path).Equals(".asar", StringComparison.OrdinalIgnoreCase))
                        {
                            component.State = "PackedUnsupported";
                            string? inspectionFailure = null;
                            try
                            {
                                string? executable = install is null ? null : new[] { "Antigravity.exe", "Antigravity IDE.exe" }
                                    .Select(name => Path.Combine(install, name)).FirstOrDefault(File.Exists);
                                component.AsarInspection = AntigravityAsarService.Inspect(component.Path, executable, ct);
                                component.Version = component.AsarInspection.PackageVersion ?? component.Version;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or OverflowException)
                            {
                                inspectionFailure = "ASAR не удалось безопасно проверить: " + ex.Message;
                                result.Logs.Add(component.Name + ": " + inspectionFailure);
                            }
                            component.Details = component.AsarInspection?.DisplaySummary ?? component.PatchReason;
                            if (component.AsarInspection is null && inspectionFailure is not null)
                                component.Details += " " + inspectionFailure;
                            component.BackupState = AntigravityPatchEngine.InspectBackup(component.Path, component.Key, out targetMatchesSavedOriginal);
                            component.TargetMatchesSavedOriginal = targetMatchesSavedOriginal;
                            component.HasBackup = component.BackupState == AntigravityBackupState.Valid;
                            result.Logs.Add(component.Name + ": " + component.Details);
                            bool canOperate = selected && !ambiguousBulkRestore && (!result.SelectionRequired || target == "Agy" && component.IsStandaloneCli);
                            if (action == "Restore" && canOperate)
                            {
                                if (component.HasBackup)
                                {
                                    matched++;
                                    EnsureNotRunning(component.Path);
                                    AntigravityPatchEngine.Restore(component.Path, component.Key, ct);
                                    component.BackupState = AntigravityPatchEngine.InspectBackup(component.Path, component.Key, out targetMatchesSavedOriginal);
                                    component.TargetMatchesSavedOriginal = targetMatchesSavedOriginal;
                                    component.HasBackup = component.BackupState == AntigravityBackupState.Valid;
                                    result.ChangedCount++;
                                    result.Logs.Add(component.Name + ": восстановлен точный исходный хэш из проверенной копии; app.asar остаётся неподдерживаемым для анализа и изменения.");
                                }
                                else if (component.TargetMatchesSavedOriginal)
                                {
                                    matched++;
                                    result.Logs.Add(component.Name + ": текущий хэш уже совпадает с OriginalHash; файл не изменён. Состояние app.asar не анализировалось.");
                                }
                                else if (target == component.Key)
                                {
                                    failed = true;
                                    matched++;
                                    result.Logs.Add(component.Name + ": нет проверенной копии; app.asar не изменён.");
                                }
                                else if (target == "All")
                                {
                                    failed = true;
                                    result.Logs.Add(component.Name + ": app.asar не анализировался и проверенной копии нет; полнота Restore All не подтверждена.");
                                }
                            }
                            else if (action != "Status" && target == component.Key) { failed = true; matched++; }
                            continue;
                        }
                        using (var file = File.OpenRead(component.Path)) SetPlan(component, AntigravityPatchEngine.Analyze(file, component.Key));
                        component.BackupState = AntigravityPatchEngine.InspectBackup(component.Path, component.Key, out targetMatchesSavedOriginal);
                        component.TargetMatchesSavedOriginal = targetMatchesSavedOriginal;
                        component.HasBackup = component.BackupState == AntigravityBackupState.Valid;
                        if (component.IsPatched && !component.HasBackup) component.Details += " Нет проверенной копии GX для отката.";
                        if (ambiguousBulkRestore) continue;
                        if (action == "Status" || !selected || result.SelectionRequired && !(target == "Agy" && component.IsStandaloneCli)) continue;
                        if (action == "Restore" && target == "All" && !component.HasBackup)
                        {
                            if (component.TargetMatchesSavedOriginal)
                            {
                                matched++;
                                result.Logs.Add(component.Name + ": текущий файл совпадает с OriginalHash в manifest; файл не изменён.");
                                continue;
                            }
                            if (component.State is "Patched" or "LegacyModified" or "Partial" or "ExternalPatch" or "ExternalPartial" or "Unknown" or "Error" or "PackedUnsupported")
                            {
                                failed = true;
                                result.Logs.Add(component.Name + ": состояние изменено или не удалось проверить без валидной резервной копии; полнота восстановления не подтверждена.");
                            }
                            continue;
                        }
                        if (action == "Patch" && target == "All" && !component.CanPatch && !component.IsPatched)
                        {
                            failed = true;
                            result.Logs.Add(component.Name + ": пропущен — " + component.Details);
                            continue;
                        }
                        matched++;
                        bool needed = action == "Patch" ? !component.IsPatched : component.HasBackup;
                        if (!needed)
                        {
                            if (action == "Restore" && component.TargetMatchesSavedOriginal)
                                result.Logs.Add(component.Name + ": текущий файл совпадает с OriginalHash в manifest; файл не изменён.");
                            else if (action == "Restore") { failed = true; result.Logs.Add(component.Name + ": нет проверенной копии для отката."); }
                            continue;
                        }
                        EnsureNotRunning(component.Path);
                        if (action == "Patch") AntigravityPatchEngine.Apply(component.Path, component.Key, ct);
                        else AntigravityPatchEngine.Restore(component.Path, component.Key, ct);
                        using (var check = File.OpenRead(component.Path)) SetPlan(component, AntigravityPatchEngine.Analyze(check, component.Key));
                        component.BackupState = AntigravityPatchEngine.InspectBackup(component.Path, component.Key, out targetMatchesSavedOriginal);
                        component.TargetMatchesSavedOriginal = targetMatchesSavedOriginal;
                        component.HasBackup = component.BackupState == AntigravityBackupState.Valid;
                        if (action == "Patch" && !component.IsPatched) throw new IOException("Сигнатура после записи не подтверждена.");
                        result.ChangedCount++;
                        result.Logs.Add(component.Name + (action == "Patch" ? ": патч записан и проверен." : ": исходный хэш восстановлен."));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or BadImageFormatException or ArgumentException or TimeoutException)
                    {
                        if (action != "Status" && selected) RecordOperationFailure(component, ex.Message);
                        else
                        {
                            component.State = "Error";
                            component.HasBackup = false;
                            component.BackupState = AntigravityBackupState.Unavailable;
                            component.Details = ex.Message;
                        }
                        result.Logs.Add(component.Name + ": " + ex.Message);
                        failed |= selected || action == "Status";
                    }
                }
                result.PatchAggregateState = ComputeAggregateState(result.Components);
                result.Succeeded = !failed && (action == "Status" || matched > 0);
                result.Summary = action == "Status" ? $"Найдено компонентов: {result.Components.Count(c => c.IsFound)} [{result.PatchAggregateState}]. Ответ модели не проверен." :
                    failed ? $"Операция выполнена не полностью [{result.PatchAggregateState}]. Изменено файлов: {result.ChangedCount}. Подробности в журнале." :
                    matched == 0 ? "Подходящих компонентов не найдено. Файлы не изменены." :
                    $"Проверено компонентов: {matched} [{result.PatchAggregateState}]. Изменено файлов: {result.ChangedCount}. Ответ модели не проверен.";
                result.Summary += " " + result.ProxyDiagnostic;
                if (result.InstallationRoot is not null) result.Summary += " Проверяется установка: " + result.InstallationRoot + ".";
                if (result.Agy.RequiredForIde && !result.Agy.IsFound) result.Summary += " " + result.Agy.PatchReason;
                if (result.SelectionRequired)
                    result.Summary = "Найдено несколько установок Antigravity. Для компонентов IDE выберите нужный каталог кнопкой папки. " +
                        "Отдельный CLI можно патчить независимо. Установки: " + string.Join("; ", result.Installations) + ". " + result.Summary;
                if (result.Ide.State == "PackedUnsupported")
                    result.Summary += " Интерфейс app.asar: только чтение; совместимое изменение не поддерживается. Региональная доступность аккаунта не подтверждена; патча Language Server может быть недостаточно.";
                return result;
            }, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    private static void SetPlan(AntigravityComponentStatus component, AntigravityPatchPlan plan) { component.State = plan.State; component.Details = plan.Details; component.PatchRule = plan.RuleId; }

    private static string? ReadComponentVersion(string key, string path, string? applicationVersion)
    {
        if (key is "LanguageServer" or "Agy") return ReadFileVersion(path);
        if (key == "VsCode")
        {
            string package = Path.Combine(Path.GetDirectoryName(path)!, "package.json");
            try
            {
                if (File.Exists(package) && new FileInfo(package).Length <= 1024 * 1024)
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(package));
                    return document.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;
                }
            }
            catch (Exception) { }
            return null;
        }
        return applicationVersion is null ? null : "bundled with app " + applicationVersion;
    }

    private static string? ReadFileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string? version = !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion : info.FileVersion;
            return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        }
        catch (Exception) { return null; }
    }

    private static string? ReadComponentArchitecture(string key, string path)
    {
        if (key is not ("LanguageServer" or "Agy")) return key is "Ide" or "VsCode" ? "JavaScript / bundle" : null;
        return ReadPeArchitecture(path);
    }

    private static string ReadPeArchitecture(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            return pe.PEHeaders.CoffHeader.Machine switch
            {
                Machine.Amd64 => "x64",
                Machine.Arm64 => "ARM64",
                Machine.I386 => "x86",
                _ => "unknown PE"
            };
        }
        catch (Exception) { return "unknown"; }
    }

    internal static void RecordOperationFailure(AntigravityComponentStatus component, string message)
    {
        component.OperationError = message;
        // Reinspect after any failed mutation: preserve only facts verified against the current file.
        try
        {
            using var file = File.OpenRead(component.Path!);
            SetPlan(component, AntigravityPatchEngine.Analyze(file, component.Key));
            component.BackupState = AntigravityPatchEngine.InspectBackup(component.Path!, component.Key, out bool targetMatchesSavedOriginal);
            component.TargetMatchesSavedOriginal = targetMatchesSavedOriginal;
            component.HasBackup = component.BackupState == AntigravityBackupState.Valid;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or BadImageFormatException or ArgumentException)
        {
            component.State = "Error";
            component.HasBackup = false;
            component.BackupState = AntigravityBackupState.Unavailable;
            component.Details = "Не удалось повторно проверить файл: " + ex.Message;
        }
    }

    private static void EnsureNotRunning(string path)
    {
        string? install = AntigravityDiscovery.InstallRootFor(path);
        if (install is null && Path.GetExtension(path).Equals(".js", StringComparison.OrdinalIgnoreCase)) return;
        string[] names = install is null ? [Path.GetFileNameWithoutExtension(path)] : ["Antigravity", "Antigravity IDE", "language_server", "agy", "webm_encoder"];
        foreach (string name in names)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    string? executable;
                    try { executable = process.MainModule?.FileName; }
                    catch { throw new IOException("Закройте Antigravity перед изменением файлов. Процессы автоматически не завершаются."); }
                    if (executable is null) continue;
                    bool exact = string.Equals(executable, path, StringComparison.OrdinalIgnoreCase);
                    if (exact || install is not null && executable.StartsWith(install + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Закройте Antigravity перед изменением файлов. Несохранённая работа не прерывалась.");
                }
            }
        }
    }

    public static IReadOnlyList<string> GetRunningProcessNames(string? root = null)
        => AntigravityProcesses.Describe(root);

    public static Task<IReadOnlyList<string>> RequestCloseProcessesAsync(string? root = null, CancellationToken ct = default)
        => AntigravityProcesses.RequestCloseAsync(root, ct);

    internal static string ComputeAggregateState(IReadOnlyList<AntigravityComponentStatus> components)
    {
        var found = components.Where(c => c.IsFound || c.State is "NotRequired" or "PackedCompanion").ToArray();
        if (found.Length == 0 || found.All(c => c.State is "Unknown" or "NotFound"))
            return "UNKNOWN";
        if (found.All(c => c.State == "NotRequired"))
            return "NOT_REQUIRED";
        if (found.All(c => c.State is "NotRequired" or "PackedCompanion" || c.IsPatched))
            return found.Any(c => c.IsPatched) ? "LOCAL_RULES_VERIFIED" : "NOT_REQUIRED";
        if (found.All(c => c.State is "NotRequired" or "PackedCompanion" ||
            c.State == "Unpatched" && c.PatchRule == "eligibility-read-only-v1" ||
            c.State == "PackedUnsupported" && c.AsarInspection is not null))
            return "READ_ONLY_DIAGNOSTIC";
        bool legacyModified = found.Any(c => c.State is "LegacyModified" or "Partial" or "ExternalPatch" or "ExternalPartial" || c.State == "Patched" && !c.IsPatched);
        bool ambiguous = found.Any(c => c.State is "Unknown" or "PackedUnsupported" or "Error" or "Partial" or "Unpatched");
        if (ambiguous) return legacyModified ? "PARTIAL" : "UNKNOWN";
        if (legacyModified) return "LEGACY_MODIFIED";
        if (found.Any(c => c.State == "Patched")) return "LOCAL_RULES_VERIFIED";
        if (found.Any(c => c.State == "Unpatched")) return "ORIGINAL_READ_ONLY";
        if (found.Any(c => c.State is "ExternalPatch" or "ExternalPartial")) return "LEGACY_MODIFIED";
        return "UNKNOWN";
    }
}

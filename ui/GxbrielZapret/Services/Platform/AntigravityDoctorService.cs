using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GxbrielZapret.Services.Platform;

public enum DoctorStepStatus
{
    Ok,
    Warning,
    Failed,
    Unverified
}

public sealed record DoctorStepResult(
    string Step,
    DoctorStepStatus Status,
    string Code,
    string Detail,
    string NextAction);

public sealed record AntigravityDoctorReport(
    DateTime TimestampUtc,
    IReadOnlyList<DoctorStepResult> Steps,
    bool TransportOk,
    bool ModelVerified,
    EligibilityEvidence? Eligibility = null,
    string GxVersion = "unknown")
{
    public string ExportRedactedSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Antigravity Doctor ({TimestampUtc:yyyy-MM-dd HH:mm:ss}Z)");
        sb.AppendLine($"GXBRIEL: {AntigravityReportSanitizer.Sanitize(GxVersion)}");
        sb.AppendLine($"Transport: {(TransportOk ? "OK" : "NOT_VERIFIED")} | Model: {(ModelVerified ? "VERIFIED" : "UNVERIFIED")}");
        if (Eligibility is not null)
            sb.AppendLine($"Eligibility: {Eligibility.Category} | {AntigravityReportSanitizer.Sanitize(Eligibility.Code)} | {Eligibility.Confidence} | {AntigravityReportSanitizer.Sanitize(Eligibility.Source)} | {Eligibility.ObservedAtUtc:O}");
        foreach (var step in Steps)
        {
            sb.AppendLine($"- [{step.Status}] {AntigravityReportSanitizer.Sanitize(step.Step)} ({AntigravityReportSanitizer.Sanitize(step.Code)}): {AntigravityReportSanitizer.Sanitize(step.Detail)}");
            if (!string.IsNullOrWhiteSpace(step.NextAction))
                sb.AppendLine($"  -> {AntigravityReportSanitizer.Sanitize(step.NextAction)}");
        }
        return sb.ToString();
    }
}

internal static class AntigravityReportSanitizer
{
    private static readonly Regex Secret = new("(?i)(\\\"?(?:authorization|cookie|set-cookie|access[_-]?token|refresh[_-]?token|id[_-]?token|password|secret|account[_-]?id|user[_-]?id)\\\"?)\\s*[:=]\\s*(?:\\\"[^\\\"]*\\\"|'[^']*'|[^\\s,;}\\]]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Bearer = new("(?i)\\bBearer\\s+[A-Za-z0-9._~+/-]+=*", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Email = new("\\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\\.[A-Z]{2,}\\b", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex WindowsPath = new("(?i)\\b[A-Z]:\\\\(?:[^\\s<>:\"|?*]+\\\\)*[^\\s<>:\"|?*]*", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex UrlCredentials = new("(?i)(https?://)[^/@\\s:]+:[^/@\\s]+@", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static string Sanitize(string value)
    {
        try
        {
            value = Bearer.Replace(value, "Bearer [REDACTED]");
            value = Secret.Replace(value, "$1=[REDACTED]");
            value = UrlCredentials.Replace(value, "$1[REDACTED]@");
            value = Email.Replace(value, "[EMAIL]");
            return WindowsPath.Replace(value, "[PATH]");
        }
        catch (RegexMatchTimeoutException) { return "[REDACTED: diagnostic data could not be safely sanitized]"; }
    }
}

/// <summary>
/// Read-only end-to-end diagnostic pipeline for Antigravity (GXB-193).
/// Never mutates binaries, system DNS, or hosts, and never logs tokens/prompts/PII.
/// </summary>
public static class AntigravityDoctorService
{
    internal static IReadOnlyList<DoctorStepResult> BuildDirectNetworkSteps(AntigravityNetworkProbeResult network)
    {
        var steps = new List<DoctorStepResult>
        {
            new("Network · DNS", network.Dns == "RESOLVED" ? DoctorStepStatus.Ok : DoctorStepStatus.Failed,
                network.Dns, $"DNS {network.Host}: {network.Dns}.",
                network.Dns == "RESOLVED" ? "" : "Проверьте разрешение домена отдельно от TCP/TLS и eligibility."),
            BuildAddressFamilyStep(network.IPv4),
            BuildAddressFamilyStep(network.IPv6)
        };

        bool httpResponded = network.Http == "HTTP_RESPONSE" && network.HttpStatus.HasValue;
        steps.Add(new DoctorStepResult("Network · HTTP", httpResponded ? DoctorStepStatus.Ok : DoctorStepStatus.Failed,
            httpResponded ? $"HTTP_RESPONSE_{network.HttpStatus}" : network.Http,
            httpResponded
                ? $"Получен анонимный HTTP-ответ {network.HttpStatus} от {network.Host}; это подтверждает только HTTP-транспорт."
                : $"HTTP-проверка {network.Host}: {network.Http}; код ответа не получен.",
            httpResponded
                ? "HTTP-ответ не подтверждает eligibility, аккаунт или доступность модели."
                : "Проверьте HTTP-доступность отдельно от DNS, IPv4/IPv6 и eligibility."));
        return steps;
    }

    internal static IReadOnlyList<DoctorStepResult> BuildDirectNetworkFailureSteps() =>
    [
        new("Network · DNS", DoctorStepStatus.Warning, "PROBE_FAILED", "DNS-проверка не вернула результат; другие этапы Doctor продолжаются.", "Повторите DNS-проверку отдельно."),
        new("Network · IPv4", DoctorStepStatus.Warning, "PROBE_FAILED", "IPv4-проверка не вернула результат; другие этапы Doctor продолжаются.", "Повторите IPv4-проверку отдельно."),
        new("Network · IPv6", DoctorStepStatus.Warning, "PROBE_FAILED", "IPv6-проверка не вернула результат; другие этапы Doctor продолжаются.", "Повторите IPv6-проверку отдельно."),
        new("Network · HTTP", DoctorStepStatus.Warning, "PROBE_FAILED", "HTTP-проверка не вернула результат; другие этапы Doctor продолжаются.", "Повторите HTTP-проверку отдельно.")
    ];

    private static DoctorStepResult BuildAddressFamilyStep(AntigravityFamilyProbe family)
    {
        DoctorStepStatus status = family.Code switch
        {
            "TLS_VERIFIED" => DoctorStepStatus.Ok,
            "NO_ADDRESS" => DoctorStepStatus.Unverified,
            _ => DoctorStepStatus.Failed
        };
        string action = family.Code switch
        {
            "TLS_VERIFIED" => "",
            "NO_ADDRESS" => "Для этой адресной семьи не получен DNS-адрес; результат этой семьи не проверен.",
            _ => $"Проверьте {family.Family} маршрут и доступ к {AntigravityNetworkDiagnostics.ApiHost}:443 отдельно."
        };
        return new DoctorStepResult("Network · " + family.Family, status, family.Code,
            $"Адрес найден: {family.AddressFound}; TCP: {family.TcpConnected}; TLS: {family.TlsVerified}.", action);
    }

    internal static DoctorStepResult BuildInstallationStep(AntigravityStatusResult patchStatus, bool inspectionFailed = false)
    {
        bool multiple = patchStatus.SelectionRequired;
        var languageServer = patchStatus.LanguageServer;
        bool architectureDiffers = patchStatus.ApplicationArchitecture is "x64" or "x86" or "ARM64" &&
            languageServer.IsFound && languageServer.Architecture is "x64" or "x86" or "ARM64" &&
            !string.Equals(patchStatus.ApplicationArchitecture, languageServer.Architecture, StringComparison.Ordinal);
        string components = string.Join(", ", patchStatus.Components.Where(c => c.IsFound)
            .Select(c => c.Name + "=" + (c.Version ?? "unknown") + "/" + (c.Architecture ?? "unknown") + "/" + c.State));
        string detail = $"Версия приложения: {patchStatus.ApplicationVersion ?? "unknown"}; архитектура приложения: {patchStatus.ApplicationArchitecture ?? "unknown"}; компоненты: {components}; " +
            $"найдено компонентов: {patchStatus.Components.Count(c => c.IsFound)}; каталогов: {patchStatus.Installations.Count}. " +
            "Подтверждённой матрицы совместимости для этих выпусков нет.";
        if (architectureDiffers)
            detail += $" Архитектуры приложения ({patchStatus.ApplicationArchitecture}) и Language Server ({languageServer.Architecture}) различаются; влияние на совместимость не подтверждено.";
        if (multiple)
            detail += " Автоматически выбран первый каталог; результаты не относятся ко всем установкам и не подтверждают выбранную пользователем целевую установку.";

        if (inspectionFailed)
            return new DoctorStepResult("Установка", DoctorStepStatus.Warning, "INSTALLATION_CHECK_FAILED",
                "Не удалось проверить файлы установки. Их отсутствие и совместимость неизвестны.",
                "Повторите проверку каталога установки; при ошибке используйте официальный установщик.");

        return new DoctorStepResult(
            "Установка",
            multiple || architectureDiffers || patchStatus.Components.Any(c => c.State is "Error" or "Unknown" or "PackedUnsupported")
                ? DoctorStepStatus.Warning : DoctorStepStatus.Unverified,
            multiple ? "MULTIPLE_INSTALLATIONS" : architectureDiffers ? "ARCHITECTURE_DIFFERENCE_UNVERIFIED" : patchStatus.Components.Any(c => c.IsFound) ? "VERSION_MATRIX_NOT_VERIFIED" : "NOT_DETECTED",
            detail,
            multiple ? "Выберите конкретную установку и повторите Health Check." : architectureDiffers ? "Проверьте поддерживаемую Google комбинацию сборок; переустановка из официального источника предпочтительна при сбоях." : "");
    }

    internal static DoctorStepResult BuildProcessStep(Func<IReadOnlyList<string>> readProcesses, string proxyDiagnostic)
    {
        try
        {
            var running = readProcesses();
            return new DoctorStepResult("Процесс и окружение", DoctorStepStatus.Unverified,
                running.Count > 0 ? "APP_RUNNING" : "APP_NOT_RUNNING",
                running.Count > 0 ? $"Запущено процессов: {running.Count}. {proxyDiagnostic}" :
                    $"Целевой процесс не запущен. {proxyDiagnostic}",
                running.Count > 0 ? "После смены прокси перезапустите Antigravity для применения переменных окружения." :
                    "Запустите Antigravity через GX для передачи маршрута.");
        }
        catch (Exception)
        {
            return new DoctorStepResult("Процесс и окружение", DoctorStepStatus.Warning, "PROCESS_CHECK_FAILED",
                "Не удалось определить состояние процессов Antigravity. Другие этапы диагностики продолжаются.",
                "Повторите проверку процессов отдельно.");
        }
    }

    internal static DoctorStepResult BuildProcessRouteStep(AntigravityProcessRouteEvidence evidence)
    {
        DoctorStepStatus status = evidence.Verified ? DoctorStepStatus.Ok :
            evidence.Code is "ROUTE_TABLE_UNAVAILABLE" or "INSTALLATION_NOT_FOUND" ? DoctorStepStatus.Warning : DoctorStepStatus.Unverified;
        string next = evidence.Code switch
        {
            "MULTIPLE_INSTALLATIONS" => "Выберите установку Antigravity в патчере и повторите Health Check.",
            "APP_NOT_RUNNING" => "Запустите Antigravity через GX и повторите Health Check.",
            "NO_ACTIVE_WEB" => "Откройте Antigravity и повторите проверку во время сетевого запроса.",
            "PROCESS_ROUTE_PARTIAL" => "Повторите проверку при активном соединении; часть маршрутов Windows не удалось разрешить.",
            "ROUTE_TABLE_UNAVAILABLE" => "Проверьте права чтения сетевой таблицы Windows и повторите проверку.",
            _ => ""
        };
        return new DoctorStepResult("Маршрут клиентского процесса", status, evidence.Code, evidence.Summary, next);
    }

    internal static DoctorStepResult BuildPatchIntegrityStep(AntigravityStatusResult patchStatus, bool inspectionFailed = false)
    {
        if (inspectionFailed)
            return new DoctorStepResult("Patch integrity", DoctorStepStatus.Warning, "PATCH_INTEGRITY_NOT_CHECKED",
                "Состояние файлов и резервных копий неизвестно: проверка установки не завершилась.",
                "Целостность резервных копий не подтверждена; используйте официальный установщик для восстановления.");

        if (patchStatus.SelectionRequired)
            return new DoctorStepResult("Patch integrity", DoctorStepStatus.Warning, "TARGET_SELECTION_REQUIRED",
                "Показаны только компоненты первого автоматически найденного каталога; состояние остальных установок и их резервных копий не проверено.",
                "Выберите целевую установку и повторите Health Check.");

        return new DoctorStepResult(
            "Patch integrity",
            patchStatus.Components.Any(c => c.State is "LegacyModified" or "Partial" or "Error" ||
                c.BackupState is AntigravityBackupState.Invalid or AntigravityBackupState.Unavailable)
                ? DoctorStepStatus.Warning : DoctorStepStatus.Unverified,
            patchStatus.PatchAggregateState,
            string.Join("; ", patchStatus.Components.Where(c => c.IsFound).Select(c => $"{c.Name}: {c.State}, backup={c.BackupState}")),
            patchStatus.Components.Any(c => c.BackupState is AntigravityBackupState.Invalid or AntigravityBackupState.Unavailable)
                ? "Повреждённую или недоступную резервную копию автоматически не применять; восстановление выполняется только из копии с точным SHA-256."
                : patchStatus.Components.Any(c => c.CanRestore)
                ? "Можно восстановить точную проверенную резервную копию соответствующего файла."
                : "Целостность резервных копий не подтверждена; используйте официальный установщик для восстановления.");
    }

    public static async Task<AntigravityDoctorReport> RunAsync(
        string? installationRoot = null,
        string? configuredProxy = null,
        CancellationToken ct = default)
    {
        var steps = new List<DoctorStepResult>();

        // 1. Installation discovery and compatibility
        AntigravityStatusResult patchStatus;
        bool installationInspectionFailed = false;
        try { patchStatus = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            patchStatus = new AntigravityStatusResult { PatchAggregateState = "UNKNOWN", Summary = "Installation inspection failed." };
            installationInspectionFailed = true;
        }
        steps.Add(BuildInstallationStep(patchStatus, installationInspectionFailed));

        AntigravityNetworkProbeResult? directNetwork = null;
        try
        {
            directNetwork = await AntigravityNetworkDiagnostics.RunDirectAsync(ct).ConfigureAwait(false);
            steps.AddRange(BuildDirectNetworkSteps(directNetwork));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            steps.AddRange(BuildDirectNetworkFailureSteps());
        }

        // 2. Patch integrity is a separate stage; local signatures never imply service access.
        steps.Add(BuildPatchIntegrityStep(patchStatus, installationInspectionFailed));

        // 2. Running processes & proxy inheritance
        string proxyDiag = AntigravityProxyDiagnostic.Read();
        steps.Add(BuildProcessStep(() => AntigravityPatcherService.GetRunningProcessNames(installationRoot), proxyDiag));
        try
        {
            AntigravityProcessRouteEvidence processRoute = await Task.Run(
                () => AntigravityProcessRouteDiagnostics.Inspect(installationRoot), ct).ConfigureAwait(false);
            steps.Add(BuildProcessRouteStep(processRoute));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            steps.Add(new DoctorStepResult("Маршрут клиентского процесса", DoctorStepStatus.Warning,
                "PROCESS_ROUTE_CHECK_FAILED", "Не удалось определить маршрут активных соединений Antigravity.",
                "Повторите проверку маршрута после запуска Antigravity."));
        }

        steps.Add(ReadWindowsProxySetting());

        // 3. Proxy protocol check (if configured)
        if (!string.IsNullOrWhiteSpace(configuredProxy) && Uri.TryCreate(configuredProxy.Trim(), UriKind.Absolute, out var proxyUri))
        {
            try
            {
                var probe = await AntigravityProxyManager.ProbeEndpointAsync(
                    "Configured Proxy", proxyUri.Host, proxyUri.Port, proxyUri.Scheme, ct).ConfigureAwait(false);
                var proxyStepStatus = probe.Stage == ProxyProbeStage.ProtocolVerified ? DoctorStepStatus.Ok : DoctorStepStatus.Failed;
                steps.Add(new DoctorStepResult(
                    "Протокол прокси", proxyStepStatus, probe.Stage.ToString().ToUpperInvariant(), probe.Detail,
                    proxyStepStatus == DoctorStepStatus.Failed ? "Проверьте порт и тип протокола (HTTP CONNECT / SOCKS5) локального прокси." : ""));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                steps.Add(new DoctorStepResult("Протокол прокси", DoctorStepStatus.Warning, "PROXY_PROBE_FAILED",
                    "Проверка протокола прокси завершилась ошибкой. Остальные этапы продолжаются.", "Повторите проверку прокси отдельно."));
            }
        }
        else
        {
            steps.Add(new DoctorStepResult(
                "Протокол прокси",
                DoctorStepStatus.Unverified,
                "NO_PROXY_CONFIGURED",
                "Внешний прокси не задан.",
                ""));
        }

        // 4. Google TLS/HTTPS reachability
        bool transportOk = directNetwork is not null && (directNetwork.IPv4.TlsVerified || directNetwork.IPv6.TlsVerified);
        if (!string.IsNullOrWhiteSpace(configuredProxy))
        {
            try
            {
                var (ok, msg) = await AntigravityProxyManager.TestProxyAsync(configuredProxy, ct).ConfigureAwait(false);
                transportOk = ok;
                steps.Add(new DoctorStepResult("Google API TLS/HTTPS", ok ? DoctorStepStatus.Ok : DoctorStepStatus.Failed,
                    ok ? "GOOGLE_TLS_OK" : "GOOGLE_TLS_FAIL", msg,
                    ok ? "" : "Проверьте маршрут/VPN/SmartDNS до cloudaicompanion-pa.googleapis.com."));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                transportOk = false;
                steps.Add(new DoctorStepResult("Google API TLS/HTTPS", DoctorStepStatus.Warning, "GOOGLE_PROXY_TEST_FAILED",
                    "Проверка HTTPS через прокси завершилась ошибкой. Eligibility и остальные проверки продолжаются.",
                    "Повторите проверку прокси отдельно."));
            }
        }
        else
        {
            steps.Add(new DoctorStepResult(
                "Google API TLS/HTTPS",
                DoctorStepStatus.Unverified,
                "PROXY_NOT_CONFIGURED",
                "Прокси не настроен. Прямая проверка показана в отдельном этапе.",
                ""));
        }

        // 5. Server log / model verification (honest: TLS != Model)
        EligibilityEvidence evidence;
        try { evidence = AntigravityServerDiagnostic.ReadEvidence(); }
        catch (Exception)
        {
            evidence = new(EligibilityCategory.NotTested, "none", "Official client log unavailable", DateTime.UtcNow,
                "ELIGIBILITY_NOT_TESTED", "Не удалось прочитать журнал. Проверьте eligibility в официальном интерфейсе.", false);
        }
        steps.Add(new DoctorStepResult(
            "Google Eligibility",
            evidence.Category is EligibilityCategory.RegionNotSupported or EligibilityCategory.AccountIneligible or EligibilityCategory.ValidationRequired ? DoctorStepStatus.Failed : DoctorStepStatus.Unverified,
            evidence.Category.ToString().ToUpperInvariant(),
            AntigravityServerDiagnostic.Describe(evidence),
            evidence.SafeAction));

        steps.Add(new DoctorStepResult("Model availability", DoctorStepStatus.Unverified, "NOT_TESTED",
            "Реальный ответ модели не тестировался. OAuth и транспорт не доказывают доступ к генерации.",
            "Проверьте короткий запрос самостоятельно в официальном интерфейсе Antigravity."));

        string gxVersion = typeof(AntigravityDoctorService).Assembly.GetName().Version?.ToString() ?? "unknown";
        return new AntigravityDoctorReport(DateTime.UtcNow, steps, transportOk, ModelVerified: false, evidence, gxVersion);
    }

    internal static DoctorStepResult ReadWindowsProxySetting() => AntigravityWindowsProxyDiagnostics.Read();
}

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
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

internal sealed record WindowsProxySnapshot(
    bool CurrentUserConfigAvailable,
    bool AutoDetectEnabled,
    bool PacUrlConfigured,
    bool CurrentUserProxyConfigured,
    bool WinHttpDefaultConfigAvailable,
    bool WinHttpDefaultProxyConfigured);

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
    internal static DoctorStepResult BuildInstallationStep(AntigravityStatusResult patchStatus, bool inspectionFailed = false)
    {
        bool multiple = patchStatus.SelectionRequired;
        string components = string.Join(", ", patchStatus.Components.Where(c => c.IsFound)
            .Select(c => c.Name + "=" + (c.Version ?? "unknown") + "/" + (c.Architecture ?? "unknown") + "/" + c.State));
        string detail = $"Версия приложения: {patchStatus.ApplicationVersion ?? "unknown"}; компоненты: {components}; " +
            $"найдено компонентов: {patchStatus.Components.Count(c => c.IsFound)}; каталогов: {patchStatus.Installations.Count}. " +
            "Подтверждённой матрицы совместимости для этих выпусков нет.";
        if (multiple)
            detail += " Автоматически выбран первый каталог; результаты не относятся ко всем установкам и не подтверждают выбранную пользователем целевую установку.";

        if (inspectionFailed)
            return new DoctorStepResult("Установка", DoctorStepStatus.Warning, "INSTALLATION_CHECK_FAILED",
                "Не удалось проверить файлы установки. Их отсутствие и совместимость неизвестны.",
                "Повторите проверку каталога установки; при ошибке используйте официальный установщик.");

        return new DoctorStepResult(
            "Установка",
            multiple || patchStatus.Components.Any(c => c.State is "Error" or "Unknown" or "PackedUnsupported")
                ? DoctorStepStatus.Warning : DoctorStepStatus.Unverified,
            multiple ? "MULTIPLE_INSTALLATIONS" : patchStatus.Components.Any(c => c.IsFound) ? "VERSION_MATRIX_NOT_VERIFIED" : "NOT_DETECTED",
            detail,
            multiple ? "Выберите конкретную установку и повторите Health Check." : "");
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
            patchStatus.Components.Any(c => c.State is "LegacyModified" or "Partial" or "Error")
                ? DoctorStepStatus.Warning : DoctorStepStatus.Unverified,
            patchStatus.PatchAggregateState,
            string.Join("; ", patchStatus.Components.Where(c => c.IsFound).Select(c => $"{c.Name}: {c.State}, backup={(c.HasBackup ? "valid" : "none")}")),
            patchStatus.Components.Any(c => c.CanRestore)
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
            bool anyTls = directNetwork.IPv4.TlsVerified || directNetwork.IPv6.TlsVerified;
            bool httpResponded = directNetwork.Http == "HTTP_RESPONSE" && directNetwork.HttpStatus.HasValue;
            var directStatus = httpResponded ? DoctorStepStatus.Ok : anyTls || directNetwork.Dns == "RESOLVED" ? DoctorStepStatus.Warning : DoctorStepStatus.Failed;
            steps.Add(new DoctorStepResult("Network · direct",
                directStatus,
                $"DNS={directNetwork.Dns}; IPv4={directNetwork.IPv4.Code}; IPv6={directNetwork.IPv6.Code}; HTTP={directNetwork.Http}{(directNetwork.HttpStatus is null ? "" : "/" + directNetwork.HttpStatus)}",
                directNetwork.TransportNote,
                httpResponded ? "Получен анонимный HTTP-ответ. Он подтверждает только транспорт, не доступ аккаунта или генерацию модели." :
                    "Транспортный этап не завершён полностью; HTTP, IPv4 и IPv6 показаны раздельно."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            steps.Add(new DoctorStepResult("Network · direct", DoctorStepStatus.Warning, "PROBE_FAILED",
                "Прямая сетевая проверка завершилась ошибкой. Остальные этапы диагностики продолжаются.", "Повторите проверку сети отдельно."));
        }

        // 2. Patch integrity is a separate stage; local signatures never imply service access.
        steps.Add(BuildPatchIntegrityStep(patchStatus, installationInspectionFailed));

        // 2. Running processes & proxy inheritance
        string proxyDiag = AntigravityProxyDiagnostic.Read();
        steps.Add(BuildProcessStep(() => AntigravityPatcherService.GetRunningProcessNames(installationRoot), proxyDiag));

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

    internal static DoctorStepResult ReadWindowsProxySetting()
    {
        bool winInetAvailable = false;
        bool enabled = false;
        bool addressConfigured = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: false);
            enabled = Convert.ToInt32(key?.GetValue("ProxyEnable", 0) ?? 0) == 1;
            string? configured = key?.GetValue("ProxyServer") as string;
            addressConfigured = !string.IsNullOrWhiteSpace(configured);
            winInetAvailable = key is not null;
        }
        catch (Exception)
        {
            // Continue with independent WinHTTP configuration sources.
        }

        return BuildWindowsProxyStep(winInetAvailable, enabled, addressConfigured, ReadWinHttpProxySnapshot());
    }

    internal static DoctorStepResult BuildWindowsProxyStep(
        bool winInetAvailable,
        bool winInetEnabled,
        bool winInetAddressConfigured,
        WindowsProxySnapshot winHttp)
    {
        string winInet = !winInetAvailable ? "WinINET: недоступен для чтения" :
            winInetEnabled && winInetAddressConfigured ? "WinINET: прокси включён" :
            winInetEnabled ? "WinINET: прокси включён, адрес не прочитан" : "WinINET: пользовательский прокси выключен или не задан";
        string currentUser = !winHttp.CurrentUserConfigAvailable ? "WinHTTP текущего пользователя: настройки недоступны" :
            $"WinHTTP текущего пользователя: auto-detect={(winHttp.AutoDetectEnabled ? "on" : "off")}, PAC={(winHttp.PacUrlConfigured ? "configured" : "not configured")}, proxy={(winHttp.CurrentUserProxyConfigured ? "configured" : "not configured")}";
        string machine = !winHttp.WinHttpDefaultConfigAvailable ? "WinHTTP default: настройки недоступны" :
            $"WinHTTP default: proxy={(winHttp.WinHttpDefaultProxyConfigured ? "configured" : "not configured")}";
        bool anyAvailable = winInetAvailable || winHttp.CurrentUserConfigAvailable || winHttp.WinHttpDefaultConfigAvailable;
        return new("Windows proxy configuration", anyAvailable ? DoctorStepStatus.Unverified : DoctorStepStatus.Warning,
            anyAvailable ? "PROXY_CONFIGURATION_SNAPSHOT" : "PROXY_CONFIGURATION_UNAVAILABLE",
            $"{winInet}; {currentUser}; {machine}. Адреса скрыты. Это только снимок настроек, он не подтверждает эффективный маршрут Antigravity.",
            anyAvailable ? "Сверьте это с настройками Antigravity; проверка не меняет сетевые параметры." : "Настройки прокси не удалось прочитать; эффективный маршрут не проверен.");
    }

    private static WindowsProxySnapshot ReadWinHttpProxySnapshot()
    {
        bool currentAvailable = false;
        bool autoDetect = false;
        bool pacConfigured = false;
        bool currentProxy = false;
        WinHttpCurrentUserIeProxyConfig current = default;
        try
        {
            currentAvailable = WinHttpGetIEProxyConfigForCurrentUser(out current);
            if (currentAvailable)
            {
                autoDetect = current.AutoDetect;
                pacConfigured = current.AutoConfigUrl != IntPtr.Zero;
                currentProxy = current.Proxy != IntPtr.Zero;
            }
        }
        catch (Exception) { }
        finally
        {
            FreeGlobal(current.AutoConfigUrl);
            FreeGlobal(current.Proxy);
            FreeGlobal(current.ProxyBypass);
        }

        bool defaultAvailable = false;
        bool defaultProxy = false;
        WinHttpProxyInfo configured = default;
        try
        {
            defaultAvailable = WinHttpGetDefaultProxyConfiguration(out configured);
            if (defaultAvailable) defaultProxy = configured.AccessType == 3 || configured.Proxy != IntPtr.Zero;
        }
        catch (Exception) { }
        finally
        {
            FreeGlobal(configured.Proxy);
            FreeGlobal(configured.ProxyBypass);
        }
        return new(currentAvailable, autoDetect, pacConfigured, currentProxy, defaultAvailable, defaultProxy);
    }

    private static void FreeGlobal(IntPtr memory)
    {
        if (memory == IntPtr.Zero) return;
        try { _ = GlobalFree(memory); }
        catch (Exception) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinHttpCurrentUserIeProxyConfig
    {
        [MarshalAs(UnmanagedType.Bool)] public bool AutoDetect;
        public IntPtr AutoConfigUrl;
        public IntPtr Proxy;
        public IntPtr ProxyBypass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinHttpProxyInfo
    {
        public uint AccessType;
        public IntPtr Proxy;
        public IntPtr ProxyBypass;
    }

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out WinHttpCurrentUserIeProxyConfig config);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetDefaultProxyConfiguration(out WinHttpProxyInfo proxyInfo);

    [DllImport("kernel32.dll", EntryPoint = "GlobalFree")]
    private static extern IntPtr GlobalFree(IntPtr memory);
}

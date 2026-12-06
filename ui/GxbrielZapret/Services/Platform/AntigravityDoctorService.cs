using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
    bool ModelVerified)
{
    public string ExportRedactedSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Antigravity Doctor ({TimestampUtc:yyyy-MM-dd HH:mm:ss}Z)");
        sb.AppendLine($"Transport: {(TransportOk ? "OK" : "NOT_VERIFIED")} | Model: {(ModelVerified ? "VERIFIED" : "UNVERIFIED")}");
        foreach (var step in Steps)
        {
            sb.AppendLine($"- [{step.Status}] {step.Step} ({step.Code}): {step.Detail}");
            if (!string.IsNullOrWhiteSpace(step.NextAction))
                sb.AppendLine($"  -> {step.NextAction}");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Read-only end-to-end diagnostic pipeline for Antigravity (GXB-193).
/// Never mutates binaries, system DNS, or hosts, and never logs tokens/prompts/PII.
/// </summary>
public static class AntigravityDoctorService
{
    public static async Task<AntigravityDoctorReport> RunAsync(
        string? installationRoot = null,
        string? configuredProxy = null,
        CancellationToken ct = default)
    {
        var steps = new List<DoctorStepResult>();

        // 1. Installation & Patch Signatures
        var patchStatus = await AntigravityPatcherService.GetStatusAsync(ct, installationRoot).ConfigureAwait(false);
        var patchStepStatus = patchStatus.PatchAggregateState switch
        {
            "ALL_PATCHED" or "NOT_REQUIRED" => DoctorStepStatus.Ok,
            "PARTIAL" => DoctorStepStatus.Warning,
            _ => DoctorStepStatus.Warning
        };
        steps.Add(new DoctorStepResult(
            "Установка и патч",
            patchStepStatus,
            patchStatus.PatchAggregateState,
            $"Состояние: {patchStatus.PatchAggregateState}, компонентов: {patchStatus.Components.Count(c => c.IsFound)}",
            patchStatus.PatchAggregateState == "UNKNOWN" ? "Не записывайте неизвестные файлы; при необходимости обновите матрицу или используйте Direct/Proxy." : ""));

        // 2. Running processes & proxy inheritance
        var running = AntigravityPatcherService.GetRunningProcessNames(installationRoot);
        string proxyDiag = AntigravityProxyDiagnostic.Read();
        steps.Add(new DoctorStepResult(
            "Процесс и окружение",
            running.Count > 0 ? DoctorStepStatus.Ok : DoctorStepStatus.Unverified,
            running.Count > 0 ? "APP_RUNNING" : "APP_NOT_RUNNING",
            running.Count > 0
                ? $"Запущено процессов: {running.Count}. {proxyDiag}"
                : $"Целевой процесс не запущен. {proxyDiag}",
            running.Count > 0 ? "После смены прокси перезапустите Antigravity для применения переменных окружения." : "Запустите Antigravity через GX для передачи маршрута."));

        // 3. Proxy protocol check (if configured)
        if (!string.IsNullOrWhiteSpace(configuredProxy) && Uri.TryCreate(configuredProxy.Trim(), UriKind.Absolute, out var proxyUri))
        {
            var probe = await AntigravityProxyManager.ProbeEndpointAsync(
                "Configured Proxy", proxyUri.Host, proxyUri.Port, proxyUri.Scheme, ct).ConfigureAwait(false);
            var proxyStepStatus = probe.Stage == ProxyProbeStage.ProtocolVerified ? DoctorStepStatus.Ok : DoctorStepStatus.Failed;
            steps.Add(new DoctorStepResult(
                "Протокол прокси",
                proxyStepStatus,
                probe.Stage.ToString().ToUpperInvariant(),
                probe.Detail,
                proxyStepStatus == DoctorStepStatus.Failed ? "Проверьте порт и тип протокола (HTTP CONNECT / SOCKS5) локального прокси." : ""));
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
        bool transportOk = false;
        if (!string.IsNullOrWhiteSpace(configuredProxy))
        {
            var (ok, msg) = await AntigravityProxyManager.TestProxyAsync(configuredProxy, ct).ConfigureAwait(false);
            transportOk = ok;
            steps.Add(new DoctorStepResult(
                "Google API TLS/HTTPS",
                ok ? DoctorStepStatus.Ok : DoctorStepStatus.Failed,
                ok ? "GOOGLE_TLS_OK" : "GOOGLE_TLS_FAIL",
                msg,
                ok ? "" : "Проверьте маршрут/VPN/SmartDNS до cloudaicompanion-pa.googleapis.com."));
        }
        else
        {
            steps.Add(new DoctorStepResult(
                "Google API TLS/HTTPS",
                DoctorStepStatus.Unverified,
                "DIRECT_NOT_PROBED",
                "Транспорт через прокси не проверялся (прямой режим).",
                ""));
        }

        // 5. Server log / model verification (honest: TLS != Model)
        string serverDiag = AntigravityServerDiagnostic.Read();
        bool regionDenied = serverDiag.Contains("отказ по местоположению", StringComparison.OrdinalIgnoreCase);
        steps.Add(new DoctorStepResult(
            "Ответ модели",
            regionDenied ? DoctorStepStatus.Failed : DoctorStepStatus.Unverified,
            regionDenied ? "REGION_DENIED" : "MODEL_UNVERIFIED",
            serverDiag,
            regionDenied ? "Сервер отклонил регион — смените маршрут/прокси и перезапустите Antigravity." : "Выполните короткий запрос в самом Antigravity для подтверждения ответа модели."));

        return new AntigravityDoctorReport(DateTime.UtcNow, steps, transportOk, ModelVerified: false);
    }
}

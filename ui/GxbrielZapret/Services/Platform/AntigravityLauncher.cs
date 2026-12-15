using System.Diagnostics;
using System.IO;

namespace GxbrielZapret.Services.Platform;

internal enum AntigravityLaunchStage
{
    LaunchRequested,
    AppRunning,
    ProxyConfigured,
    ProcessPathUnverified,
    GoogleTransport,
    ModelResponseVerified,
    LaunchFailed
}

internal sealed record AntigravityLaunchVerification(
    AntigravityLaunchStage Stage,
    int? TargetPid,
    bool ProxyConfiguredForLaunch,
    bool PreExistingProcessDetected,
    string Summary);

internal static class AntigravityLauncher
{
    internal static async Task<AntigravityLaunchVerification> VerifyLaunchedProcessAsync(
        string executable, bool expectProxy, TimeSpan timeout, CancellationToken ct = default,
        IReadOnlySet<int>? preLaunchProcessIds = null)
    {
        string fullExecutable = Path.GetFullPath(executable);
        string procName = Path.GetFileNameWithoutExtension(fullExecutable);
        bool hadExisting = preLaunchProcessIds?.Count > 0;
        bool pathUnverified = false;
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var process in Process.GetProcessesByName(procName))
            {
                using (process)
                {
                    string? processPath;
                    try { processPath = process.MainModule?.FileName; }
                    catch (System.ComponentModel.Win32Exception) { pathUnverified = true; continue; }
                    catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { continue; }
                    if (processPath is null) { pathUnverified = true; continue; }
                    try { if (!Path.GetFullPath(processPath).Equals(fullExecutable, StringComparison.OrdinalIgnoreCase)) continue; }
                    catch (ArgumentException) { pathUnverified = true; continue; }
                    bool existed = preLaunchProcessIds?.Contains(process.Id) == true;
                    if (existed)
                        return new AntigravityLaunchVerification(AntigravityLaunchStage.AppRunning, process.Id, false, true,
                            $"Процесс выбранной установки {procName} (PID {process.Id}) работал до запуска. Для гарантированного применения нового окружения сначала закройте его.");
                    return new AntigravityLaunchVerification(
                        expectProxy ? AntigravityLaunchStage.ProxyConfigured : AntigravityLaunchStage.AppRunning,
                        process.Id,
                        expectProxy,
                        hadExisting,
                        expectProxy
                            ? $"Новый процесс выбранной установки {procName} (PID {process.Id}) запущен; прокси задан в окружении запуска. Реальный маршрут и ответ модели ещё не проверены."
                            : $"Новый процесс выбранной установки {procName} (PID {process.Id}) запущен напрямую. Реальный маршрут и ответ модели ещё не проверены.");
                }
            }
            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        return new AntigravityLaunchVerification(
            pathUnverified ? AntigravityLaunchStage.ProcessPathUnverified : AntigravityLaunchStage.LaunchRequested,
            null,
            false,
            hadExisting,
            pathUnverified
                ? $"Команда запуска {procName} отправлена, но Windows не разрешила проверить путь запущенного процесса. Его принадлежность выбранной установке не подтверждена."
                : $"Команда запуска {procName} отправлена, но новый процесс выбранной установки не появился за {timeout.TotalSeconds:0.#} с.");
    }

    internal static IReadOnlySet<int> CaptureInstallationProcessIds(string executable)
    {
        string fullExecutable = Path.GetFullPath(executable);
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fullExecutable)))
            using (process)
                try
                {
                    if (Path.GetFullPath(process.MainModule?.FileName ?? "").Equals(fullExecutable, StringComparison.OrdinalIgnoreCase))
                        ids.Add(process.Id);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException) { }
        return ids;
    }
    internal static ProcessStartInfo BuildStartInfo(string executable, bool directConnection, string? customProxy = null, bool selectiveHttps = false)
    {
        string path = Path.GetFullPath(executable);
        if (!File.Exists(path)) throw new FileNotFoundException("Antigravity не найден.", path);
        // Use a fixed command and an environment-carried path. Durable NUL handles prevent Electron
        // console EPIPE when GX exits. No temporary shell script or inherited output pipe is needed.
        if (path.IndexOfAny(['"', '\r', '\n']) >= 0) throw new ArgumentException("Недопустимый путь запуска.");
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path),
            Arguments = "/d /v:off /s /c \"\"%GX_ANTIGRAVITY_EXECUTABLE%\" 1>NUL 2>NUL\""
        };
        info.Environment["GX_ANTIGRAVITY_EXECUTABLE"] = path;
        bool configuredProxy = false;
        if (!directConnection && !string.IsNullOrWhiteSpace(customProxy))
        {
            string proxy = customProxy.Trim();
            AntigravityProxy.Parse(proxy);
            configuredProxy = true;
            info.Environment["AG_LS_PROXY"] = proxy;
            info.Environment["HTTPS_PROXY"] = proxy;
            if (!selectiveHttps)
            {
                info.Environment["HTTP_PROXY"] = proxy;
                info.Environment["ALL_PROXY"] = proxy;
            }
        }
        else if (directConnection)
        {
            info.Environment.Remove("AG_LS_PROXY");
            info.Environment.Remove("HTTPS_PROXY");
            info.Environment.Remove("HTTP_PROXY");
            info.Environment.Remove("ALL_PROXY");
        }
        else if (AntigravityProxy.Read() is { } proxy)
        {
            AntigravityProxy.Parse(proxy);
            configuredProxy = true;
            info.Environment["AG_LS_PROXY"] = proxy;
            info.Environment["HTTPS_PROXY"] = proxy;
            info.Environment["HTTP_PROXY"] = proxy;
            info.Environment["ALL_PROXY"] = proxy;
        }
        // Stock Go builds read HTTPS_PROXY; an alternative patched build may read AG_LS_PROXY.
        // Keep both in the child only, and prevent an inherited NO_PROXY=* from bypassing this choice.
        if (configuredProxy)
        {
            info.Environment.Remove("NO_PROXY");
            info.Environment.Remove("no_proxy");
        }
        if (info.Environment.TryGetValue("GODEBUG", out string? goDebug) && goDebug is not null)
        {
            string cleaned = string.Join(',', goDebug.Split(',').Where(part =>
                !part.Split('=', 2)[0].Trim().Equals("tlskyber", StringComparison.Ordinal)));
            if (cleaned.Length == 0) info.Environment.Remove("GODEBUG");
            else info.Environment["GODEBUG"] = cleaned;
        }
        return info;
    }
}

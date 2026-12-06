using System.Diagnostics;
using System.IO;

namespace GxbrielZapret.Services.Platform;

internal enum AntigravityLaunchStage
{
    LaunchRequested,
    AppRunning,
    ProxyInherited,
    GoogleTransport,
    ModelResponseVerified,
    LaunchFailed
}

internal sealed record AntigravityLaunchVerification(
    AntigravityLaunchStage Stage,
    int? TargetPid,
    bool ProxyInherited,
    bool PreExistingProcessDetected,
    string Summary);

internal static class AntigravityLauncher
{
    internal static async Task<AntigravityLaunchVerification> VerifyLaunchedProcessAsync(
        string executable, bool expectProxy, TimeSpan timeout, CancellationToken ct = default)
    {
        string procName = Path.GetFileNameWithoutExtension(executable);
        bool hadExisting = HasRunningProcess(procName);
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var pid = TryGetFirstProcessId(procName);
            if (pid is not null)
            {
                if (hadExisting)
                {
                    return new AntigravityLaunchVerification(
                        AntigravityLaunchStage.AppRunning,
                        pid,
                        false,
                        true,
                        $"Процесс {procName} (PID {pid}) уже был запущен ранее — закройте старый экземпляр для гарантированного наследования маршрута.");
                }

                return new AntigravityLaunchVerification(
                    expectProxy ? AntigravityLaunchStage.ProxyInherited : AntigravityLaunchStage.AppRunning,
                    pid,
                    expectProxy,
                    false,
                    expectProxy
                        ? $"Процесс {procName} запущен (PID {pid}), переменные прокси переданы. Ответ модели ещё не проверен."
                        : $"Процесс {procName} запущен (PID {pid}) напрямую. Ответ модели ещё не проверен.");
            }
            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        return new AntigravityLaunchVerification(
            AntigravityLaunchStage.LaunchRequested,
            null,
            false,
            hadExisting,
            $"Команда запуска {procName} отправлена, но процесс не появился за {timeout.TotalSeconds:0.#} с.");
    }

    private static bool HasRunningProcess(string processName)
    {
        try { return Process.GetProcessesByName(processName).Length > 0; }
        catch { return false; }
    }

    private static int? TryGetFirstProcessId(string processName)
    {
        try
        {
            var procs = Process.GetProcessesByName(processName);
            if (procs.Length == 0) return null;
            int id = procs[0].Id;
            foreach (var p in procs) p.Dispose();
            return id;
        }
        catch { return null; }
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

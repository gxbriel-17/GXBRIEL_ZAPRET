using System.IO;
using System.Text;

namespace GxbrielZapret.Services.Platform;

internal static class AntigravityServerDiagnostic
{
    private static readonly TimeSpan FreshnessWindow = TimeSpan.FromMinutes(30);

    internal static IReadOnlyList<string> ResolveLogCandidates(string? appDataOverride = null, string? localAppDataOverride = null, string? userProfileOverride = null)
    {
        string appData = appDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var candidates = new List<string>
        {
            Path.Combine(appData, "Antigravity", "logs", "language_server.log"),
            Path.Combine(appData, "Antigravity IDE", "logs", "language_server.log"),
            Path.Combine(localAppData, "agy", "logs", "language_server.log"),
            Path.Combine(userProfile, ".gemini", "antigravity", "logs", "language_server.log")
        };

        foreach (string dir in new[]
        {
            Path.Combine(appData, "Antigravity", "logs"),
            Path.Combine(appData, "Antigravity IDE", "logs"),
            Path.Combine(localAppData, "agy", "logs"),
            Path.Combine(userProfile, ".gemini", "antigravity", "logs")
        })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.EnumerateFiles(dir, "language_server*.log", SearchOption.AllDirectories))
                {
                    if (!candidates.Contains(file, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(file);
                }
            }
            catch { }
        }

        return candidates;
    }

    internal static string? FindFreshestLog(IReadOnlyList<string> candidates)
    {
        string? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (string path in candidates)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var writeTime = File.GetLastWriteTimeUtc(path);
                if (writeTime > bestTime)
                {
                    bestTime = writeTime;
                    best = path;
                }
            }
            catch { }
        }
        return best;
    }

    internal static string Read(string? appDataOverride = null, DateTime? utcNow = null)
    {
        string? file = FindFreshestLog(ResolveLogCandidates(appDataOverride));
        if (file is null) return "Ответ модели не проверен: журнал Antigravity App/IDE/CLI не найден.";
        try
        {
            var age = (utcNow ?? DateTime.UtcNow) - File.GetLastWriteTimeUtc(file);
            if (age > FreshnessWindow)
                return "Ответ модели не проверен: найденный журнал Antigravity устарел (старее 30 мин).";
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(0, stream.Length - 262144);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Describe(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return "Ответ модели не проверен: журнал Antigravity недоступен."; }
    }

    internal static string Describe(string text)
    {
        // Only fixed messages leave this method: never disclose prompts, tokens or raw logs.
        var region = text.LastIndexOf("User location is not supported", StringComparison.OrdinalIgnoreCase);
        region = Math.Max(region, text.LastIndexOf("LOCATION_NOT_ELIGIBLE", StringComparison.OrdinalIgnoreCase));
        region = Math.Max(region, text.LastIndexOf("Your location is not eligible", StringComparison.OrdinalIgnoreCase));
        if (region >= 0)
            return "В журнале Antigravity App найден серверный отказ по местоположению (HTTP 400/403). Локальный патч не подтверждает доступ к модели и не отменяет проверку на сервере. Повторное применение патча не устранит этот отказ. Проверьте разрешённый для сервиса маршрут подключения; после изменения маршрута перезапустите App и проверьте ответ модели. Это запись журнала, текущий ответ модели не проверен.";
        return "Ответ модели не проверен. Серверный отказ по местоположению в просмотренной части журнала не найден.";
    }
}

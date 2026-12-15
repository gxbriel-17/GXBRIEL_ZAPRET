using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace GxbrielZapret.Services.Platform;

public enum EligibilityCategory
{
    AccountIneligible, ValidationRequired, RegionNotSupported, AgeVerificationRequired,
    AccountTypeUnsupported, QuotaExceeded, RateLimited, AuthenticationFailed,
    ServiceUnavailable, NetworkError, EligibilityUnknown, NotTested
}

public sealed record EligibilityEvidence(
    EligibilityCategory Category,
    string Confidence,
    string Source,
    DateTime ObservedAtUtc,
    string Code,
    string SafeAction,
    bool IsFresh);

internal static class AntigravityServerDiagnostic
{
    private static readonly TimeSpan FreshnessWindow = TimeSpan.FromMinutes(30);
    private static readonly Regex LogTimestamp = new("(?<ts>\\d{4}-\\d{2}-\\d{2}[T ]\\d{2}:\\d{2}:\\d{2}(?:\\.\\d+)?(?:Z|[+-]\\d{2}:?\\d{2})?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex AuthInvalid = new("GetAuthStatus.{0,160}[\\\"']?valid[\\\"']?\\s*[=:]\\s*[\\\"']?false|[\\\"']?valid[\\\"']?\\s*[=:]\\s*[\\\"']?false.{0,160}GetAuthStatus", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex HttpCode = new("\\bHTTP(?:/\\d(?:\\.\\d)?)?\\s*(?:status\\s*)?[:=]?\\s*(400|401|403|429|500|502|503)\\b|[\\\"']?status_code[\\\"']?\\s*[=:]\\s*[\\\"']?(400|401|403|429|500|502|503)\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    internal static IReadOnlyList<string> ResolveLogCandidates(string? appDataOverride = null, string? localAppDataOverride = null, string? userProfileOverride = null)
    {
        string appData = appDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new[] { Path.Combine(appData, "Antigravity", "logs"), Path.Combine(appData, "Antigravity IDE", "logs"), Path.Combine(localAppData, "agy", "logs"), Path.Combine(userProfile, ".gemini", "antigravity", "logs") };
        var result = new List<string>();
        foreach (string dir in dirs)
        {
            try { if (Directory.Exists(dir)) result.AddRange(Directory.EnumerateFiles(dir, "language_server*.log", SearchOption.AllDirectories)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? FindFreshestLog(IReadOnlyList<string> candidates)
    {
        string? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (string path in candidates)
        {
            try { if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > bestTime) { bestTime = File.GetLastWriteTimeUtc(path); best = path; } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return best;
    }

    internal static EligibilityEvidence ReadEvidence(
        string? appDataOverride = null,
        DateTime? utcNow = null,
        string? localAppDataOverride = null,
        string? userProfileOverride = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        string? file = FindFreshestLog(ResolveLogCandidates(appDataOverride, localAppDataOverride, userProfileOverride));
        if (file is null) return Classify(string.Empty, "Official client log", now, false);
        try
        {
            DateTime written = File.GetLastWriteTimeUtc(file);
            bool fresh = now - written <= FreshnessWindow && written <= now.AddMinutes(2);
            if (!fresh) return Classify(string.Empty, "Official client log (stale)", written, false);
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(0, stream.Length - 262144);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Classify(reader.ReadToEnd(), "Official Antigravity language_server log", written, true, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return Classify(string.Empty, "Official client log unavailable", now, false); }
    }

    internal static string Read(
        string? appDataOverride = null,
        DateTime? utcNow = null,
        string? localAppDataOverride = null,
        string? userProfileOverride = null) =>
        Describe(ReadEvidence(appDataOverride, utcNow, localAppDataOverride, userProfileOverride));

    internal static string Describe(string text) => Describe(Classify(text, "Official client log", DateTime.UtcNow, true));

    internal static EligibilityEvidence Classify(string text, string source, DateTime observedAtUtc, bool fresh = true, DateTime? referenceUtc = null)
    {
        if (!fresh) return Evidence(EligibilityCategory.NotTested, "none", source, observedAtUtc, "NOT_TESTED_STALE_OR_MISSING", "Запустите Antigravity и повторите проверку по свежему журналу.", false);
        DateTime reference = referenceUtc ?? observedAtUtc;
        // Scan newest records first so an older denial cannot override newer evidence.
        foreach (string line in text.Split('\n').Reverse())
        {
            string s = line.Length > 8192 ? line[^8192..] : line;
            DateTime eventAt = ParseLineTimestamp(s) ?? observedAtUtc;
            if (reference - eventAt > FreshnessWindow || eventAt > reference.AddMinutes(2)) continue;
            EligibilityEvidence? item = ClassifyLine(s, source, eventAt);
            if (item is not null) return item;
        }
        return Evidence(EligibilityCategory.EligibilityUnknown, "none", source, observedAtUtc, "NO_ELIGIBILITY_EVIDENCE", "Проверьте доступ в официальном клиенте; сеть и OAuth сами по себе не подтверждают доступ к модели.", true);
    }

    private static DateTime? ParseLineTimestamp(string line)
    {
        var match = LogTimestamp.Match(line);
        if (!match.Success || !DateTimeOffset.TryParse(match.Groups["ts"].Value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed)) return null;
        return parsed.UtcDateTime;
    }

    private static EligibilityEvidence? ClassifyLine(string s, string source, DateTime at)
    {
        if (s.Contains("VALIDATION_REQUIRED", StringComparison.OrdinalIgnoreCase) || s.Contains("Verify your account to continue", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.ValidationRequired, "direct", source, at, "VALIDATION_REQUIRED", "Завершите проверку аккаунта через официальный интерфейс Google.");
        if (s.Contains("AGE_VERIFICATION_REQUIRED", StringComparison.OrdinalIgnoreCase) || s.Contains("age verification", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.AgeVerificationRequired, "direct", source, at, "AGE_VERIFICATION_REQUIRED", "Проверьте возрастные требования в официальном аккаунте Google.");
        if (s.Contains("ACCOUNT_TYPE_UNSUPPORTED", StringComparison.OrdinalIgnoreCase) || s.Contains("account type is not supported", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.AccountTypeUnsupported, "direct", source, at, "ACCOUNT_TYPE_UNSUPPORTED", "Проверьте требования к типу аккаунта в официальной документации сервиса.");
        if (s.Contains("LOCATION_NOT_ELIGIBLE", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("User location is not supported", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Your location is not eligible", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("not currently available in your location", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.RegionNotSupported, "direct", source, at, "LOCATION_NOT_ELIGIBLE", "серверный отказ по региону подтверждён. Проверьте официальную доступность и обратитесь в поддержку; смена DNS/TLS не подтверждает eligibility.");
        if (s.Contains("ACCOUNT_INELIGIBLE", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Your current account is not eligible for Antigravity", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(s, "failure_kind.{0,40}ineligible", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            return Evidence(EligibilityCategory.AccountIneligible, "direct", source, at, "ACCOUNT_INELIGIBLE", "Проверьте eligibility аккаунта в официальном клиенте или обратитесь в поддержку.");
        if (AuthInvalid.IsMatch(s)) return Evidence(EligibilityCategory.AuthenticationFailed, "direct", source, at, "AUTH_STATUS_INVALID", "Войдите заново через официальный клиент; токены не извлекаются и не проверяются отдельно.");
        if (s.Contains("ineligible", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.EligibilityUnknown, "low", source, at, "GENERIC_INELIGIBLE", "Обнаружено слово ineligible, но конкретная причина сервером не подтверждена.");
        if (s.Contains("quota exceeded", StringComparison.OrdinalIgnoreCase) || s.Contains("QUOTA_EXCEEDED", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.QuotaExceeded, "direct", source, at, "QUOTA_EXCEEDED", "Проверьте квоту и повторите позже согласно официальным ограничениям.");
        if (s.Contains("rate limit", StringComparison.OrdinalIgnoreCase) || s.Contains("RATE_LIMITED", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.RateLimited, "direct", source, at, "RATE_LIMITED", "Снизьте частоту запросов и повторите позже.");
        if (s.Contains("UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase) || s.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) || s.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.AuthenticationFailed, "high", source, at, "AUTHENTICATION_FAILED", "Проверьте вход через официальный интерфейс.");
        if (s.Contains("HTTP 429", StringComparison.OrdinalIgnoreCase)) return Evidence(EligibilityCategory.RateLimited, "high", source, at, "HTTP_429", "Сервис ограничил частоту запросов; повторите позже.");
        if (s.Contains("HTTP 503", StringComparison.OrdinalIgnoreCase) || s.Contains("HTTP 502", StringComparison.OrdinalIgnoreCase) || s.Contains("HTTP 500", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.ServiceUnavailable, "high", source, at, "SERVICE_UNAVAILABLE", "Сервис временно недоступен; повторите позже.");
        if (HttpCode.IsMatch(s)) return Evidence(EligibilityCategory.EligibilityUnknown, "medium", source, at, "HTTP_ERROR_UNCLASSIFIED", "Получен HTTP-отказ без подтверждённой причины eligibility. Не делайте вывод по одному коду.");
        if (s.Contains("DNS", StringComparison.OrdinalIgnoreCase) && (s.Contains("failed", StringComparison.OrdinalIgnoreCase) || s.Contains("error", StringComparison.OrdinalIgnoreCase)) || s.Contains("connection timed out", StringComparison.OrdinalIgnoreCase) || s.Contains("TLS handshake", StringComparison.OrdinalIgnoreCase))
            return Evidence(EligibilityCategory.NetworkError, "medium", source, at, "NETWORK_ERROR", "Проверьте локальное DNS/TCP/TLS-соединение отдельно от eligibility.");
        return null;
    }

    private static EligibilityEvidence Evidence(EligibilityCategory category, string confidence, string source, DateTime at, string code, string action, bool fresh = true) =>
        new(category, confidence, source, at, code, action, fresh);

    internal static string Describe(EligibilityEvidence evidence) =>
        $"Eligibility: {evidence.Category} ({evidence.Code}, confidence={evidence.Confidence}, source={evidence.Source}, observed={evidence.ObservedAtUtc:O}, fresh={evidence.IsFresh}). {evidence.SafeAction} Model access is not tested (доступ к модели не проверен).";
}

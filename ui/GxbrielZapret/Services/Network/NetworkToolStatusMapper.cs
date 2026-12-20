namespace GxbrielZapret.Services.Network;

public enum NetworkToolStatus
{
    NotChecked,
    Working,
    Error,
    InsufficientData
}

public static class NetworkToolStatusMapper
{
    public static string ToDisplayText(NetworkToolStatus status) => status switch
    {
        NetworkToolStatus.Working => "Работает",
        NetworkToolStatus.Error => "Ошибка",
        NetworkToolStatus.InsufficientData => "Недостаточно данных",
        _ => "Не проверено"
    };

    public static NetworkToolStatus FromProbeResult(int totalSamples, int succeededSamples, bool hasError)
    {
        if (hasError && succeededSamples == 0)
            return NetworkToolStatus.Error;
        if (totalSamples == 0)
            return NetworkToolStatus.NotChecked;
        if (totalSamples < 2)
            return NetworkToolStatus.InsufficientData;
        return succeededSamples > 0 ? NetworkToolStatus.Working : NetworkToolStatus.Error;
    }

    public static string SanitizeReportText(string rawReport)
    {
        if (string.IsNullOrEmpty(rawReport))
            return string.Empty;

        string sanitized = rawReport;
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
            sanitized = sanitized.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

        return GxbrielZapret.Services.Infrastructure.SupportBundleService.SanitizeLogLine(sanitized);
    }
}

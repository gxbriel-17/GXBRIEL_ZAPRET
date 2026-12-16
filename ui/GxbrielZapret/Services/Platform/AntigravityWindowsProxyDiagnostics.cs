using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GxbrielZapret.Services.Platform;

internal sealed record WindowsProxySnapshot(
    bool CurrentUserConfigAvailable,
    bool AutoDetectEnabled,
    bool PacUrlConfigured,
    bool CurrentUserProxyConfigured,
    bool WinHttpDefaultConfigAvailable,
    bool WinHttpDefaultProxyConfigured);

/// <summary>Read-only Windows proxy configuration snapshot; never resolves or changes the app route.</summary>
internal static class AntigravityWindowsProxyDiagnostics
{
    internal static DoctorStepResult Read()
    {
        bool winInetAvailable = false;
        bool enabled = false;
        bool addressConfigured = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: false);
            enabled = Convert.ToInt32(key?.GetValue("ProxyEnable", 0) ?? 0) == 1;
            addressConfigured = !string.IsNullOrWhiteSpace(key?.GetValue("ProxyServer") as string);
            winInetAvailable = key is not null;
        }
        catch (Exception)
        {
            // Continue with independent WinHTTP configuration sources.
        }

        return BuildStep(winInetAvailable, enabled, addressConfigured, ReadWinHttpProxySnapshot());
    }

    internal static DoctorStepResult BuildStep(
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

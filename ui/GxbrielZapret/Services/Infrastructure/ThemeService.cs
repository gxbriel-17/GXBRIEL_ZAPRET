using System.Windows;
using Microsoft.Win32;

namespace GxbrielZapret.Services.Infrastructure;

public static class ThemeService
{
    private static string _mode = "system";
    private static ResourceDictionary? _light;
    private static bool _subscribed;

    public static string Normalize(string? mode) => mode is "light" or "dark" ? mode : "system";

    public static void Apply(string? mode)
    {
        _mode = Normalize(mode);
        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => Apply(_mode));
            return;
        }

        if (!_subscribed)
        {
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            app.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            _subscribed = true;
        }

        bool light = _mode == "light" || (_mode == "system" && WindowsUsesLightTheme());
        var dictionaries = app.Resources.MergedDictionaries;
        if (light && _light is null)
        {
            _light = new ResourceDictionary
            {
                Source = new Uri("/GXBRIEL_ZAPRET;component/Themes/Light.xaml", UriKind.Relative)
            };
            dictionaries.Add(_light);
        }
        else if (!light && _light is not null)
        {
            dictionaries.Remove(_light);
            _light = null;
        }
    }

    private static bool WindowsUsesLightTheme()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is int value && value != 0;
        }
        catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_mode == "system" && Application.Current is { } app)
            app.Dispatcher.BeginInvoke(() => Apply(_mode));
    }
}

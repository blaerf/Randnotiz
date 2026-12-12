using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Helles oder dunkles Design (ab 0.21.0). Tauscht das Farbset in den App-Ressourcen aus; alle Oberflächen holen ihre Farben
/// mit DynamicResource und ändern sich sofort. Selbst gezeichnete Teile (Werkzeugrad, Ziehbild) hören auf <see cref="Changed"/>.
/// Das Blatt bleibt in beiden Designs weiß wie Papier; was darauf liegt (Lineal, Griffe, Lasso-Rahmen), behält die hellen Farben.</summary>
public static class ThemeManager
{
    private static readonly Uri LightColors = new("/Randnotiz;component/Themes/Light.xaml", UriKind.Relative);
    private static readonly Uri DarkColors = new("/Randnotiz;component/Themes/Dark.xaml", UriKind.Relative);

    private static AppTheme _setting = AppTheme.System;
    private static bool _listening;

    /// <summary>Gerade gilt das dunkle Farbset.</summary>
    public static bool IsDark { get; private set; }

    public static event Action? Changed;

    /// <summary>Wendet die Einstellung an. Bei „wie Windows“ folgt die App auch späteren Änderungen in Windows.</summary>
    public static void Apply(AppTheme setting)
    {
        _setting = setting;
        if (setting == AppTheme.System && !_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnWindowsChanged;
        }
        Use(setting switch { AppTheme.Dark => true, AppTheme.Light => false, _ => WindowsUsesDark() });
    }

    /// <summary>Farbe aus dem gerade gültigen Farbset, für selbst gezeichnete Teile.</summary>
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    private static void Use(bool dark)
    {
        var resources = Application.Current.Resources.MergedDictionaries;
        var colors = new ResourceDictionary { Source = dark ? DarkColors : LightColors };
        // Das Farbset steht an erster Stelle (App.xaml), danach Theme.xaml mit den Stilen.
        if (resources.Count > 0 && resources[0].Source is { } source && (source == LightColors || source == DarkColors))
        {
            if (IsDark == dark && resources[0].Source == colors.Source) return;
            resources[0] = colors;
        }
        else resources.Insert(0, colors);
        IsDark = dark;
        foreach (Window window in Application.Current.Windows) ColorTitleBar(window);
        Changed?.Invoke();
    }

    /// <summary>Titelleiste von Windows passend zum Design (Windows 11; ältere Versionen ignorieren es).</summary>
    public static void ColorTitleBar(Window window)
    {
        if (new WindowInteropHelper(window).Handle == IntPtr.Zero) return;
        TitleBar.SetColors(window, (SolidColorBrush)Brush("Frame"), (SolidColorBrush)Brush("Ink"), IsDark);
    }

    private static void OnWindowsChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _setting != AppTheme.System) return;
        Application.Current?.Dispatcher.BeginInvoke(() => { if (_setting == AppTheme.System) Use(WindowsUsesDark()); });
    }

    /// <summary>Windows-Einstellung „Standard-App-Modus“: 0 heißt dunkel. Fehlt der Eintrag (ältere Windows, Wine), gilt hell.</summary>
    private static bool WindowsUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }
}

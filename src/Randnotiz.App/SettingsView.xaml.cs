using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Einstellungen: Bedienung (ab 0.20.0), Design (ab 0.21.0), Sicherung und Wiederherstellung, Version der laufenden App.</summary>
public partial class SettingsView : UserControl
{
    private readonly ToolSettings _tools;

    public event Action? BackRequested, BackupRequested, RestoreRequested;

    public SettingsView(ToolSettings tools)
    {
        InitializeComponent();
        _tools = tools;
        (tools.UseWheel ? WheelChoice : ToolbarChoice).IsChecked = true;
        ShowToolChoiceHint();
        (tools.Theme switch { AppTheme.Light => LightChoice, AppTheme.Dark => DarkChoice, _ => SystemChoice }).IsChecked = true;
        var version = Running;
        VersionText.Text = version.ToString();
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() switch { "arm64" => "ARM64", var other => other };
        BuildText.Text = version.Commit is { } commit ? $"Build {commit} · {architecture}" : architecture;
    }

    /// <summary>Die Version, die der Build in dieses Programm geschrieben hat (aus Directory.Build.props, mit Commit).</summary>
    public static AppVersion Running => AppVersion.Parse(
        typeof(SettingsView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "unbekannt");

    /// <summary>Werkzeugleiste oder Werkzeugrad; gilt ab der nächsten geöffneten Notiz (Einstellungen erreicht man nur aus der Übersicht).</summary>
    private void OnToolChoice(object s, RoutedEventArgs e)
    {
        if (_tools is null) return; // während InitializeComponent
        _tools.SetUseWheel(WheelChoice.IsChecked == true);
        ShowToolChoiceHint();
    }

    /// <summary>Design (ab 0.21.0); gilt sofort für die ganze App.</summary>
    private void OnThemeChoice(object s, RoutedEventArgs e)
    {
        if (_tools is null) return; // während InitializeComponent
        var theme = LightChoice.IsChecked == true ? AppTheme.Light : DarkChoice.IsChecked == true ? AppTheme.Dark : AppTheme.System;
        _tools.SetTheme(theme);
        ThemeManager.Apply(theme);
    }

    private void ShowToolChoiceHint()
        => ToolChoiceHint.Text = _tools.UseWheel
            ? "Keine Werkzeugleiste: Werkzeuge, Farben und Stärken im Rad. Es öffnet sich mit dem Knopf unten rechts oder wenn du den Stift lange aufsetzt."
            : "Werkzeuge in der Leiste unter dem Titel. Das Rad gibt es dann nur im Whiteboard Mode.";

    private void OnBack(object s, RoutedEventArgs e) => BackRequested?.Invoke();
    private void OnBackup(object s, RoutedEventArgs e) => BackupRequested?.Invoke();
    private void OnRestore(object s, RoutedEventArgs e) => RestoreRequested?.Invoke();
}

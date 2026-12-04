using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Einstellungen: Sicherung und Wiederherstellung, Version der laufenden App.</summary>
public partial class SettingsView : UserControl
{
    public event Action? BackRequested, BackupRequested, RestoreRequested;

    public SettingsView()
    {
        InitializeComponent();
        var version = Running;
        VersionText.Text = version.ToString();
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() switch { "arm64" => "ARM64", var other => other };
        BuildText.Text = version.Commit is { } commit ? $"Build {commit} · {architecture}" : architecture;
    }

    /// <summary>Die Version, die der Build in dieses Programm geschrieben hat (aus Directory.Build.props, mit Commit).</summary>
    public static AppVersion Running => AppVersion.Parse(
        typeof(SettingsView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "unbekannt");

    private void OnBack(object s, RoutedEventArgs e) => BackRequested?.Invoke();
    private void OnBackup(object s, RoutedEventArgs e) => BackupRequested?.Invoke();
    private void OnRestore(object s, RoutedEventArgs e) => RestoreRequested?.Invoke();
}

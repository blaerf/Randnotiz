using System.Windows;
using System.Windows.Controls;

namespace Randnotiz.App;

/// <summary>Einstellungen: Sicherung und Wiederherstellung.</summary>
public partial class SettingsView : UserControl
{
    public event Action? BackRequested, BackupRequested, RestoreRequested;

    public SettingsView() => InitializeComponent();

    private void OnBack(object s, RoutedEventArgs e) => BackRequested?.Invoke();
    private void OnBackup(object s, RoutedEventArgs e) => BackupRequested?.Invoke();
    private void OnRestore(object s, RoutedEventArgs e) => RestoreRequested?.Invoke();
}

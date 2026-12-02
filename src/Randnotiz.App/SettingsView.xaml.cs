using System.Windows;
using System.Windows.Controls;

namespace Randnotiz.App;

/// <summary>Einstellungen. Die Sicherung ist schon sichtbar, funktioniert aber noch nicht.</summary>
public partial class SettingsView : UserControl
{
    public event Action? BackRequested;

    public SettingsView() => InitializeComponent();

    private void OnBack(object s, RoutedEventArgs e) => BackRequested?.Invoke();
}

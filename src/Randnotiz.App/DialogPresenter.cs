using System.Windows;
using System.Windows.Controls;

namespace Randnotiz.App;

/// <summary>Zeigt immer nur einen Dialog und sperrt so lange alles dahinter.</summary>
public sealed class DialogPresenter(ContentControl host, UIElement behind)
{
    private bool _isOpen;

    /// <summary>Der offene Dialog, sonst null.</summary>
    public FrameworkElement? Open => host.Content as FrameworkElement;

    /// <summary>Wartet auf die Antwort. Der leere Wert heißt: abgebrochen oder schon ein anderer Dialog offen.</summary>
    public async Task<T?> ShowAsync<T>(LibraryDialog<T> dialog)
    {
        if (_isOpen) return default;
        _isOpen = true;
        host.Content = dialog;
        host.Visibility = Visibility.Visible;
        behind.IsEnabled = false;
        try { return await dialog.Result; }
        finally
        {
            _isOpen = false;
            host.Content = null;
            host.Visibility = Visibility.Collapsed;
            behind.IsEnabled = true;
        }
    }

    public Task TellAsync(string title, string text) => ShowAsync(new MessageDialog(title, text));

    public async Task<bool> AskAsync(string title, string text, string confirmLabel)
        => await ShowAsync(new MessageDialog(title, text, confirmLabel)) == MessageDialog.Confirmed;
}

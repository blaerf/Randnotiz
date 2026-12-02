using System.Windows;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

public partial class LibraryView : UserControl
{
    private sealed record Row(Guid Id, string Title, string Detail);

    public event Action? NewRequested, ImportRequested;
    public event Action<Guid>? OpenRequested;

    public LibraryView(IReadOnlyList<NoteSummary> notes)
    {
        InitializeComponent();
        Empty.Visibility = notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Notes.ItemsSource = notes.Select(n => new Row(n.Id, n.Title, n.Error is null
            ? $"{n.PageCount} {(n.PageCount == 1 ? "Seite" : "Seiten")}, geändert am {n.Modified.LocalDateTime:dd.MM.yyyy, HH:mm}"
            : "Nicht lesbar: " + n.Error)).ToList();
    }

    private void OnNew(object s, RoutedEventArgs e) => NewRequested?.Invoke();
    private void OnImport(object s, RoutedEventArgs e) => ImportRequested?.Invoke();
    private void OnOpen(object s, RoutedEventArgs e) => OpenRequested?.Invoke(((Row)((FrameworkElement)s).DataContext).Id);
}

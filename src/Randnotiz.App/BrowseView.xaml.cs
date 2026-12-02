using System.Windows;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Alles außerhalb des Editors: links die Leiste, rechts die Übersicht oder die Einstellungen.</summary>
public partial class BrowseView : UserControl
{
    private const double OpenPaneWidth = 300, ClosedPaneWidth = 76;
    /// <summary>Schmalere Fenster klappen die Leiste von selbst ein.</summary>
    private const double NarrowWindow = 900;

    private readonly SettingsView _settings = new();
    private RadioButton _lastNotesItem;

    public LibraryView Library { get; }

    public BrowseView(NoteStore store)
    {
        InitializeComponent();
        Library = new LibraryView(store);
        _settings.BackRequested += ShowNotes;
        _lastNotesItem = AllItem;
        AllItem.IsChecked = true;
    }

    /// <summary>Zeigt die Übersicht mit dem zuletzt gewählten Bereich.</summary>
    public void ShowNotes() => _lastNotesItem.IsChecked = true;

    private void ShowLibrary(RadioButton item, LibraryFilter filter)
    {
        _lastNotesItem = item;
        Library.Filter = filter;
        Section.Content = Library;
    }

    private void SetPaneOpen(bool open)
    {
        Pane.Width = open ? OpenPaneWidth : ClosedPaneWidth;
        Folders.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSizeChanged(object s, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < NarrowWindow;
        var wasNarrow = e.PreviousSize.Width < NarrowWindow;
        var isFirstLayout = e.PreviousSize.Width == 0;
        if (isFirstLayout || isNarrow != wasNarrow) SetPaneOpen(!isNarrow);
    }

    private void OnTogglePane(object s, RoutedEventArgs e) => SetPaneOpen(Pane.Width != OpenPaneWidth);
    private void OnAll(object s, RoutedEventArgs e) => ShowLibrary(AllItem, LibraryFilter.All);
    private void OnRecent(object s, RoutedEventArgs e) => ShowLibrary(RecentItem, LibraryFilter.Recent);
    private void OnSettings(object s, RoutedEventArgs e) => Section.Content = _settings;
}

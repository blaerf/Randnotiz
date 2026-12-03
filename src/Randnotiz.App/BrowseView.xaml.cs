using System.Windows;
using System.Windows.Automation;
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
    private readonly FolderStore _folders;
    private RadioButton _lastNotesItem;

    public LibraryView Library { get; }
    public LibraryActions Actions { get; }
    public DialogPresenter Dialogs { get; }

    public event Action? BackupRequested, RestoreRequested;

    public BrowseView(NoteStore store, FolderStore folders)
    {
        InitializeComponent();
        _folders = folders;
        Library = new LibraryView(store, folders);
        Dialogs = new DialogPresenter(DialogHost, Main);
        Actions = new LibraryActions(store, folders, Dialogs);
        Actions.Changed += Reload;
        Library.FolderOpened += OpenFolder;
        Library.FolderMenuRequested += async id => await Actions.FolderMenuAsync(id);
        Library.NoteMenuRequested += async note => await Actions.NoteMenuAsync(note);
        ShowFolderTree();
        _settings.BackRequested += ShowNotes;
        _settings.BackupRequested += () => BackupRequested?.Invoke();
        _settings.RestoreRequested += () => RestoreRequested?.Invoke();
        _lastNotesItem = AllItem;
        AllItem.IsChecked = true;
    }

    /// <summary>Zeigt die Übersicht mit dem zuletzt gewählten Bereich.</summary>
    public void ShowNotes() => _lastNotesItem.IsChecked = true;

    /// <summary>Liest Ordner und Notizen neu ein.</summary>
    public void Reload()
    {
        ShowFolderTree();
        Library.Reload();
    }

    public void OpenFolder(Guid id)
    {
        Library.ClearSearch();
        if (FindFolderItem(id) is { } item) item.IsChecked = true;
    }

    private RadioButton? FindFolderItem(Guid id) => FolderTree.Children.OfType<RadioButton>().FirstOrDefault(i => (Guid)i.DataContext == id);

    /// <summary>Baut die Ordnerliste neu auf. Wurde der geöffnete Ordner gelöscht, erscheint der Ordner darüber.</summary>
    private void ShowFolderTree()
    {
        var open = Library.Scope.FolderId;
        FolderTree.Children.Clear();
        foreach (var (folder, depth) in _folders.Tree()) FolderTree.Children.Add(CreateFolderItem(folder, depth));
        if (_folders.Error is not null)
            FolderTree.Children.Add(new TextBlock { Text = "Ordner nicht lesbar. Alle Notizen sind noch da.", FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(26, 4, 12, 4) });
        if (open is not { } openId) return;

        var item = FindFolderItem(openId)
            ?? (Library.OpenFolderParent is { } parent ? FindFolderItem(parent) : null)
            ?? AllItem;
        // Ohne die Auswahl über die Einstellungen zu legen: Dort bleibt sie nur vorgemerkt.
        _lastNotesItem = item;
        if (Section.Content == Library) item.IsChecked = true;
    }

    private RadioButton CreateFolderItem(NoteFolder folder, int depth)
    {
        var item = new RadioButton
        {
            Style = (Style)FindResource("NavItem"), GroupName = "Nav", Tag = FindResource("IconFolder"), DataContext = folder.Id,
            Content = new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis },
            Margin = new Thickness(8 + FolderIndent.Of(depth), 1, 8, 1),
            ToolTip = folder.Name,
        };
        AutomationProperties.SetName(item, "Ordner " + folder.Name);
        item.Checked += (_, _) => ShowLibrary(item, LibraryScope.Folder(folder.Id));
        item.Click += OnNavClick;
        return item;
    }

    private void ShowLibrary(RadioButton item, LibraryScope scope)
    {
        _lastNotesItem = item;
        Library.Scope = scope;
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
    private void OnAll(object s, RoutedEventArgs e) => ShowLibrary(AllItem, LibraryScope.All);
    private void OnRecent(object s, RoutedEventArgs e) => ShowLibrary(RecentItem, LibraryScope.Recent);
    // Wer einen Bereich antippt, will ihn sehen und nicht die Treffer einer alten Suche.
    private void OnNavClick(object s, RoutedEventArgs e) => Library.ClearSearch();

    private async void OnNewFolder(object s, RoutedEventArgs e) => await Actions.CreateFolderAsync(null);
    private void OnSettings(object s, RoutedEventArgs e) => Section.Content = _settings;
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Alles außerhalb des Editors: links die Leiste, rechts die Übersicht oder die Einstellungen.</summary>
public partial class BrowseView : UserControl
{
    private const double OpenPaneWidth = 320, ClosedPaneWidth = 56;
    /// <summary>Schmalere Fenster klappen die Leiste von selbst ein.</summary>
    private const double NarrowWindow = 900;

    private readonly SettingsView _settings;
    private readonly FolderStore _folders;
    private readonly Trash _trash;
    private RadioButton _lastNotesItem;

    public LibraryView Library { get; }
    public TrashView TrashView { get; }
    public LibraryActions Actions { get; }
    public DialogPresenter Dialogs { get; }

    /// <summary>Notizen und Ordner ziehen (ab 0.18.0).</summary>
    public HoldDrag Drag { get; }

    public event Action? BackupRequested, RestoreRequested;

    public BrowseView(NoteStore store, FolderStore folders, Trash trash, ToolSettings tools)
    {
        InitializeComponent();
        _settings = new SettingsView(tools);
        _folders = folders;
        _trash = trash;
        Library = new LibraryView(store, folders);
        TrashView = new TrashView(trash);
        Dialogs = new DialogPresenter(DialogHost, Main);
        Actions = new LibraryActions(store, folders, trash, Dialogs, () => Library.StopLoadingAsync());
        Actions.Changed += Reload;
        Actions.Notice += Library.ShowNotice;
        Library.FolderOpened += OpenFolder;
        Library.FolderMenuRequested += async id => await Actions.FolderMenuAsync(id);
        Library.NoteMenuRequested += async note => await Actions.NoteMenuAsync(note);
        Library.TrashRequested += async notes => await Actions.TrashNotesAsync(notes);
        ShowFolderTree();
        Drag = new HoldDrag(Main, PickToDrag, AimDrop, DropDragged, () => [PaneScroller, Library.Scroller]);
        _settings.BackRequested += ShowNotes;
        _settings.BackupRequested += () => BackupRequested?.Invoke();
        _settings.RestoreRequested += () => RestoreRequested?.Invoke();
        _lastNotesItem = AllItem;
        AllItem.IsChecked = true;
    }

    /// <summary>Zeigt die Übersicht mit dem zuletzt gewählten Bereich.</summary>
    public void ShowNotes() => _lastNotesItem.IsChecked = true;

    /// <summary>Zeigt den Papierkorb.</summary>
    public void ShowTrash() => TrashNav.IsChecked = true;

    public bool IsShowingTrash => Section.Content == TrashView;

    /// <summary>Liest Ordner, Notizen und Papierkorb neu ein.</summary>
    public void Reload()
    {
        ShowFolderTree();
        Library.Reload();
        var count = _trash.List().Count;
        TrashCount.Text = count == 0 ? "" : count.ToString();
        AutomationProperties.SetName(TrashNav, count == 0 ? "Papierkorb, leer" : $"Papierkorb, {count} Einträge");
        if (IsShowingTrash) TrashView.Reload();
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
        var counts = _folders.NoteCounts();
        foreach (var (folder, depth) in _folders.Tree())
            FolderTree.Children.Add(CreateFolderItem(folder, depth, counts.GetValueOrDefault(folder.Id)));
        if (_folders.Error is not null)
            FolderTree.Children.Add(new TextBlock { Text = "Notizbücher nicht lesbar. Alle Notizen sind noch da.", FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 4, 12, 4) });
        if (open is not { } openId) return;

        var item = FindFolderItem(openId)
            ?? (Library.OpenFolderParent is { } parent ? FindFolderItem(parent) : null)
            ?? AllItem;
        // Ohne die Auswahl über die Einstellungen zu legen: Dort bleibt sie nur vorgemerkt.
        _lastNotesItem = item;
        if (Section.Content == Library) item.IsChecked = true;
    }

    /// <summary>Ein Notizbuch in der Leiste: Name links, rechtsbündig die Zahl seiner Notizen (ab 0.22.0).
    /// Gezählt werden nur die Notizen direkt darin, wie sie die Übersicht beim Öffnen zeigt.</summary>
    private RadioButton CreateFolderItem(NoteFolder folder, int depth, int noteCount)
    {
        var count = new TextBlock { Text = noteCount.ToString(), Style = (Style)FindResource("SmallText"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(count, Dock.Right);
        var row = new DockPanel();
        row.Children.Add(count);
        row.Children.Add(new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        var item = new RadioButton
        {
            Style = (Style)FindResource("NavItem"), GroupName = "Nav", Tag = FindResource("IconNotebook"), DataContext = folder.Id,
            Content = row,
            Margin = new Thickness(4 + FolderIndent.Of(depth), 2, 4, 2),
            ToolTip = folder.Name,
        };
        AutomationProperties.SetName(item, "Notizbuch " + folder.Name);
        AutomationProperties.SetItemStatus(item, noteCount == 1 ? "1 Notiz" : $"{noteCount} Notizen");
        item.Checked += (_, _) => ShowLibrary(item, LibraryScope.Folder(folder.Id));
        item.Click += OnNavClick;
        return item;
    }

    // --- Ziehen (ab 0.18.0): Notizen in Ordner, Ordner in Ordner; „Alle Notizen“ heißt: ohne Ordner bzw. oberste Ebene ---

    private sealed record DraggedNotes(IReadOnlyList<NoteSummary> Notes);
    private sealed record DraggedFolder(Guid Id);

    /// <summary>Ein Ordner in der Leiste oder als Unterordner-Knopf in der Übersicht.</summary>
    private Guid? FolderOf(DependencyObject element)
        => element is RadioButton { DataContext: Guid id } item && item.Parent == FolderTree ? id : Library.SubfolderOf(element);

    private bool ShowsLibrary => Section.Content == Library;

    private DragItem? PickToDrag(Point at)
    {
        if (_folders.Error is not null) return null; // eine unlesbare Ordnerdatei wird nicht überschrieben
        if (HoldDrag.FindAt(Main, at, e => FolderOf(e) is not null ? (FrameworkElement)e : null) is { } folderElement
            && FolderOf(folderElement) is { } folderId && _folders.Find(folderId) is not null)
            return new DragItem(new DraggedFolder(folderId), folderElement);
        if (!ShowsLibrary || HoldDrag.FindAt(Main, at, Library.NotesToDrag) is not { } notes
            || HoldDrag.FindAt(Main, at, Library.NoteContainerOf) is not { } card) return null;
        return new DragItem(new DraggedNotes(notes), card, notes.Count);
    }

    private DropSpot? AimDrop(object payload, Point at)
    {
        FrameworkElement? element;
        Guid? target;
        if (HoldDrag.FindAt(Main, at, e => e == AllItem ? AllItem : null) is not null) (element, target) = (AllItem, null);
        else
        {
            target = HoldDrag.FindValueAt(Main, at, FolderOf);
            element = target is null ? null : HoldDrag.FindAt(Main, at, e => FolderOf(e) is not null ? (FrameworkElement)e : null);
        }
        if (element is null || !CanDrop(payload, target)) return null;
        return new DropSpot(target is { } id ? id : TopLevel, HoldDrag.BoundsIn(Main, element), IsGap: false);
    }

    /// <summary>Kennzeichen für „Alle Notizen“ als Ziel (ein Ziel darf nicht null sein).</summary>
    private static readonly object TopLevel = new();

    /// <summary>Nur Ziele, die etwas ändern: nicht der jetzige Ort, kein Ordner in sich selbst oder seine Unterordner.</summary>
    private bool CanDrop(object payload, Guid? target) => payload switch
    {
        DraggedNotes dragged => dragged.Notes.Any(n => _folders.FolderOf(n.Id) != target),
        DraggedFolder dragged => _folders.Find(dragged.Id)?.ParentId != target && dragged.Id != target && _folders.CanMove(dragged.Id, target),
        _ => false,
    };

    private async void DropDragged(object payload, object target)
    {
        var folderId = target is Guid id ? id : (Guid?)null;
        if (payload is DraggedNotes notes) await Actions.MoveNotesAsync(notes.Notes, folderId);
        if (payload is DraggedFolder folder) await Actions.MoveFolderAsync(folder.Id, folderId);
    }

    private void ShowLibrary(RadioButton item, LibraryScope scope)
    {
        _lastNotesItem = item;
        Library.HideNotice();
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

    private void OnTrash(object s, RoutedEventArgs e)
    {
        Library.StopLoading();
        TrashView.HideResult();
        TrashView.Reload();
        Section.Content = TrashView;
    }
}

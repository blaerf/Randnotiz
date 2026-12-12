using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Was die Übersicht ohne Suche zeigt: alle Notizen, die letzten oder einen Ordner.</summary>
public sealed record LibraryScope(bool OnlyRecent, Guid? FolderId)
{
    public static readonly LibraryScope All = new(false, null);
    public static readonly LibraryScope Recent = new(true, null);
    public static LibraryScope Folder(Guid id) => new(false, id);
}

/// <summary>Übersicht der Notizen und Unterordner mit Titelsuche über alle Notizen, als Kacheln oder als Liste.</summary>
public partial class LibraryView : UserControl
{
    private const double MinCardWidth = 280;
    private const int PreviewWidth = 400, PreviewRows = 240;
    private static readonly TimeSpan RecentSpan = TimeSpan.FromDays(7);

    public static readonly DependencyProperty CardColumnsProperty =
        DependencyProperty.Register(nameof(CardColumns), typeof(int), typeof(LibraryView), new PropertyMetadata(2));

    /// <summary>Eine Notiz in der Anzeige. Die Vorschau wird nachgereicht.</summary>
    private sealed class Entry(NoteSummary note, string folderPath) : INotifyPropertyChanged
    {
        private BitmapSource? _preview;
        private bool _isSelecting, _isSelected;

        public event PropertyChangedEventHandler? PropertyChanged;
        public NoteSummary Note { get; } = note;
        public string Title => Note.Title;
        public string OpenName => _isSelecting ? $"{Title}, {(_isSelected ? "ausgewählt" : "nicht ausgewählt")}" : Title;
        public string MenuName => "Notiz verwalten: " + Title;
        public string Date { get; } = NoteDate.Format(note.Modified.LocalDateTime, DateTime.Now);
        public string Detail { get; } = DescribePages(note) + (folderPath.Length > 0 ? " · " + folderPath : "");

        private static string DescribePages(NoteSummary note) => note.Error is { } error
            ? "Nicht lesbar: " + error
            : $"{note.PageCount} {(note.PageCount == 1 ? "Seite" : "Seiten")}";

        /// <summary>Beschädigte Notizen lassen sich nicht exportieren und darum nicht auswählen.</summary>
        public bool CanSelect => Note.Error is null;
        public bool IsUsable => !_isSelecting || CanSelect;
        public bool IsSelected => _isSelected;
        public Visibility NormalVisibility => _isSelecting ? Visibility.Hidden : Visibility.Visible;
        public Visibility MarkVisibility => _isSelecting && CanSelect ? Visibility.Visible : Visibility.Collapsed;

        public void ShowSelection(bool isSelecting, bool isSelected)
        {
            (_isSelecting, _isSelected) = (isSelecting, isSelected);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); // alle Eigenschaften
        }

        public BitmapSource? Preview
        {
            get => _preview;
            set
            {
                _preview = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
            }
        }
    }

    private readonly NoteStore _store;
    private List<Entry> _entries = [];
    private readonly FolderStore _folders;
    /// <summary>Gewählte Notizen in der Reihenfolge, in der sie angetippt wurden. Gilt über alle Ordner hinweg.</summary>
    private readonly List<Guid> _selected = [];
    private bool _isSelecting;
    private LibraryScope _scope = LibraryScope.All;
    private CancellationTokenSource _previewLoading = new();
    private Task _previewTask = Task.CompletedTask;

    public event Action? NewRequested, ImportRequested;
    public event Action<Guid>? OpenRequested, FolderOpened, FolderMenuRequested;
    public event Action<NoteSummary>? NoteMenuRequested;
    public event Action<IReadOnlyList<NoteSummary>>? ExportRequested;

    /// <summary>Die ausgewählten Notizen sollen in den Papierkorb (ab 0.15.0).</summary>
    public event Action<IReadOnlyList<NoteSummary>>? TrashRequested;

    public int CardColumns
    {
        get => (int)GetValue(CardColumnsProperty);
        set => SetValue(CardColumnsProperty, value);
    }

    public LibraryScope Scope
    {
        get => _scope;
        set
        {
            _scope = value;
            OpenFolderParent = _folders.Find(value.FolderId)?.ParentId;
            ShowEntries();
        }
    }

    /// <summary>Der Ordner über dem geöffneten, auch wenn der geöffnete inzwischen gelöscht ist.</summary>
    public Guid? OpenFolderParent { get; private set; }

    public LibraryView(NoteStore store, FolderStore folders)
    {
        InitializeComponent();
        _store = store;
        _folders = folders;
        ApplyViewChoice();
        ShowEntries();
    }

    /// <summary>Liest die Notizliste neu ein. Vorschaubilder unveränderter Notizen bleiben erhalten.</summary>
    public void Reload()
    {
        var known = _entries.Where(e => e.Preview is not null).ToDictionary(e => (e.Note.Id, e.Note.Modified), e => e.Preview);
        _entries = [.. _store.List().Select(n => new Entry(n, _folders.PathOf(_folders.FolderOf(n.Id))) { Preview = known.GetValueOrDefault((n.Id, n.Modified)) })];
        _selected.RemoveAll(id => !_entries.Any(e => e.Note.Id == id && e.CanSelect));
        ShowEntries();
        _previewTask = LoadPreviewsAsync(_previewTask);
    }

    /// <summary>Beendet das Laden der Vorschaubilder, solange die Übersicht nicht zu sehen ist.</summary>
    public void StopLoading() => _previewLoading.Cancel();

    /// <summary>Wie StopLoading, wartet aber, bis keine Notiz mehr gelesen wird.</summary>
    public Task StopLoadingAsync()
    {
        StopLoading();
        return _previewTask;
    }

    private void ShowEntries()
    {
        var search = SearchBox.Text.Trim();
        var isSearching = search.Length > 0;
        // Die Suche geht immer durch alle Notizen, egal welcher Ordner offen ist.
        var visible = _entries
            .Where(e => isSearching ? e.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) : IsInScope(e.Note))
            .ToList();
        var folder = isSearching ? null : _folders.Find(_scope.FolderId);

        Notes.ItemsSource = visible;
        Heading.Text = isSearching ? "Suche in allen Notizen" : folder?.Name ?? (_scope.OnlyRecent ? "Zuletzt verwendet" : "Alle Notizen");
        ParentPath.Text = _folders.PathOf(folder?.ParentId);
        ParentPath.Visibility = ParentPath.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderMenuButton.Visibility = folder is null ? Visibility.Collapsed : Visibility.Visible;
        ShowSubfolders(folder);
        Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = EmptyText(search, folder);
        ShowSelection();
    }

    private List<Entry> VisibleSelectable => [.. ((IEnumerable<Entry>)Notes.ItemsSource).Where(e => e.CanSelect)];

    private void ShowSelection()
    {
        NormalBar.Visibility = _isSelecting ? Visibility.Collapsed : Visibility.Visible;
        SelectBar.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
        var selected = _selected.ToHashSet();
        foreach (var entry in _entries) entry.ShowSelection(_isSelecting, selected.Contains(entry.Note.Id));
        if (!_isSelecting) return;

        var visible = VisibleSelectable;
        var hiddenCount = _selected.Count - visible.Count(e => e.IsSelected);
        ExportSelectionButton.IsEnabled = _selected.Count > 0;
        TrashSelectionButton.IsEnabled = _selected.Count > 0;
        ExportSelectionButton.Content = _selected.Count switch { 0 => "Als PDF exportieren", 1 => "1 Notiz als PDF", _ => $"{_selected.Count} Notizen als PDF" };
        SelectAllButton.IsEnabled = visible.Count > 0;
        SelectAllButton.Content = AllVisibleSelected(visible) ? "Alle hier abwählen" : "Alle hier auswählen";
        HiddenSelection.Text = hiddenCount == 0 ? "" : $"davon {hiddenCount} hier nicht zu sehen";
    }

    private static bool AllVisibleSelected(List<Entry> visible) => visible.Count > 0 && visible.All(e => e.IsSelected);

    /// <summary>Beendet die Auswahl und vergisst sie.</summary>
    public void StopSelecting()
    {
        _isSelecting = false;
        _selected.Clear();
        ShowSelection();
    }

    private void OnStartSelecting(object s, RoutedEventArgs e)
    {
        _isSelecting = true;
        ShowSelection();
    }

    private void OnStopSelecting(object s, RoutedEventArgs e) => StopSelecting();

    private void OnSelectAll(object s, RoutedEventArgs e)
    {
        var visible = VisibleSelectable;
        var ids = visible.Select(entry => entry.Note.Id).ToList();
        if (AllVisibleSelected(visible)) _selected.RemoveAll(ids.Contains);
        else _selected.AddRange(ids.Except(_selected).ToList());
        ShowSelection();
    }

    private void OnExportSelection(object s, RoutedEventArgs e)
    {
        var notes = _entries.ToDictionary(entry => entry.Note.Id, entry => entry.Note);
        ExportRequested?.Invoke([.. _selected.Select(id => notes[id])]);
    }

    private void OnTrashSelection(object s, RoutedEventArgs e)
    {
        var notes = _entries.ToDictionary(entry => entry.Note.Id, entry => entry.Note);
        TrashRequested?.Invoke([.. _selected.Select(id => notes[id])]);
    }

    private bool IsInScope(NoteSummary note)
    {
        if (_scope.FolderId is { } folder) return _folders.FolderOf(note.Id) == folder;
        return !_scope.OnlyRecent || note.Modified >= DateTimeOffset.Now - RecentSpan;
    }

    private void ShowSubfolders(NoteFolder? folder)
    {
        Subfolders.Children.Clear();
        if (folder is null) return;
        foreach (var child in _folders.Children(folder.Id))
        {
            var button = new Button
            {
                Style = (Style)FindResource("CardButton"), Tag = FindResource("IconNotebook"), MaxWidth = 340,
                Content = new TextBlock { Text = child.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270 },
            };
            button.DataContext = child.Id; // für das Ziehen (ab 0.18.0)
            AutomationProperties.SetName(button, "Notizbuch darin " + child.Name);
            button.Click += (_, _) => FolderOpened?.Invoke(child.Id);
            Subfolders.Children.Add(button);
        }
    }

    // --- Ziehen (ab 0.18.0, siehe LibraryDrag) ---

    /// <summary>Die Rollfläche mit Unterordnern und Notizen.</summary>
    public ScrollViewer Scroller => NotesScroller;

    /// <summary>Notizen, die mit dem Eintrag zum Element gezogen werden: im Auswahlmodus alle gewählten, wenn er dazugehört,
    /// sonst nur er. Null, wenn das Element zu keiner Notiz gehört.</summary>
    public IReadOnlyList<NoteSummary>? NotesToDrag(DependencyObject element)
    {
        if (element is not FrameworkElement { DataContext: Entry entry }) return null;
        if (!_isSelecting || !entry.IsSelected) return [entry.Note];
        var notes = _entries.ToDictionary(e => e.Note.Id, e => e.Note);
        return [.. _selected.Select(id => notes[id])];
    }

    /// <summary>Die ganze Karte bzw. Zeile der Notiz, zu der das Element gehört (für die Miniatur beim Ziehen).</summary>
    public FrameworkElement? NoteContainerOf(DependencyObject element) => Notes.ContainerFromElement(element) as FrameworkElement;

    /// <summary>Kennung des Unterordners, zu dessen Knopf das Element gehört.</summary>
    public Guid? SubfolderOf(DependencyObject element)
        => element is Button { DataContext: Guid id } button && button.Parent == Subfolders ? id : null;

    private string EmptyText(string search, NoteFolder? folder)
    {
        if (_entries.Count == 0) return "Noch keine Notizen. Tippe oben auf „Neue Notiz“.";
        if (search.Length > 0) return "Kein Titel passt zu dieser Suche.";
        if (folder is not null) return "In diesem Notizbuch liegen keine Notizen.";
        return "In den letzten 7 Tagen wurde keine Notiz bearbeitet.";
    }

    private async Task LoadPreviewsAsync(Task earlier)
    {
        _previewLoading.Cancel();
        _previewLoading = new CancellationTokenSource();
        var stop = _previewLoading.Token;
        await earlier;
        using var renderer = new BackgroundRenderer(_store);
        foreach (var entry in _entries.Where(e => e.Preview is null && e.Note.Error is null).ToList())
        {
            if (stop.IsCancellationRequested) return;
            try
            {
                var preview = await Task.Run(() => RenderPreview(renderer, entry.Note.Id));
                if (!stop.IsCancellationRequested) entry.Preview = preview;
            }
            catch
            {
                // Ohne Vorschau bleibt die Kachel leer; beim Öffnen meldet die App den Fehler.
            }
        }
    }

    /// <summary>Nur der obere Teil der ersten Seite ist in der Kachel zu sehen.</summary>
    private BitmapSource? RenderPreview(BackgroundRenderer renderer, Guid id)
    {
        if (_store.LoadFirstPage(id) is not { } page) return null;
        return Bitmaps.Create(PageThumbnail.Render(renderer, id, page, PreviewWidth), PreviewRows);
    }

    private void ApplyViewChoice()
    {
        var isGrid = GridChoice.IsChecked == true;
        Notes.ItemsPanel = (ItemsPanelTemplate)FindResource(isGrid ? "CardPanel" : "RowPanel");
        Notes.ItemTemplate = (DataTemplate)FindResource(isGrid ? "CardTemplate" : "RowTemplate");
    }

    private void OnViewChanged(object s, RoutedEventArgs e)
    {
        if (Notes is not null) ApplyViewChoice(); // während InitializeComponent gibt es Notes noch nicht
    }

    private void OnSearch(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchButton.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowEntries();
    }

    public void ClearSearch() => SearchBox.Clear();

    public void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticeBar.Visibility = Visibility.Visible;
    }

    public void HideNotice() => NoticeBar.Visibility = Visibility.Collapsed;

    private void OnHideNotice(object s, RoutedEventArgs e) => HideNotice();

    private void OnClearSearch(object s, RoutedEventArgs e) => ClearSearch();

    private void OnFolderMenu(object s, RoutedEventArgs e)
    {
        if (_scope.FolderId is { } id) FolderMenuRequested?.Invoke(id);
    }

    private void OnNoteMenu(object s, RoutedEventArgs e) => NoteMenuRequested?.Invoke(((Entry)((FrameworkElement)s).DataContext).Note);

    private void OnNew(object s, RoutedEventArgs e)
    {
        SearchBox.Clear(); // sonst wäre die neue Notiz nachher ausgeblendet
        NewRequested?.Invoke();
    }

    private void OnImport(object s, RoutedEventArgs e)
    {
        SearchBox.Clear();
        ImportRequested?.Invoke();
    }

    private void OnNotesSize(object s, SizeChangedEventArgs e) => CardColumns = Math.Max(1, (int)(e.NewSize.Width / MinCardWidth));
    /// <summary>Antippen öffnet die Notiz oder wählt sie während der Auswahl an und ab.</summary>
    private void OnOpen(object s, RoutedEventArgs e)
    {
        var id = ((Entry)((FrameworkElement)s).DataContext).Note.Id;
        if (!_isSelecting)
        {
            OpenRequested?.Invoke(id);
            return;
        }
        if (!_selected.Remove(id)) _selected.Add(id);
        ShowSelection();
    }
}

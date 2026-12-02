using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

public enum LibraryFilter { All, Recent }

/// <summary>Übersicht der Notizen mit Titelsuche, als Kacheln oder als Liste.</summary>
public partial class LibraryView : UserControl
{
    private const double MinCardWidth = 340;
    private const int PreviewWidth = 400, PreviewRows = 240;
    private static readonly TimeSpan RecentSpan = TimeSpan.FromDays(7);

    public static readonly DependencyProperty CardColumnsProperty =
        DependencyProperty.Register(nameof(CardColumns), typeof(int), typeof(LibraryView), new PropertyMetadata(2));

    /// <summary>Eine Notiz in der Anzeige. Die Vorschau wird nachgereicht.</summary>
    private sealed class Entry(NoteSummary note) : INotifyPropertyChanged
    {
        private BitmapSource? _preview;

        public event PropertyChangedEventHandler? PropertyChanged;
        public NoteSummary Note { get; } = note;
        public string Title => Note.Title;
        public string Date { get; } = NoteDate.Format(note.Modified.LocalDateTime, DateTime.Now);
        public string Detail { get; } = note.Error is { } error
            ? "Nicht lesbar: " + error
            : $"{note.PageCount} {(note.PageCount == 1 ? "Seite" : "Seiten")}";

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
    private LibraryFilter _filter;
    private CancellationTokenSource _previewLoading = new();

    public event Action? NewRequested, ImportRequested;
    public event Action<Guid>? OpenRequested;

    public int CardColumns
    {
        get => (int)GetValue(CardColumnsProperty);
        set => SetValue(CardColumnsProperty, value);
    }

    public LibraryFilter Filter
    {
        get => _filter;
        set { _filter = value; ShowEntries(); }
    }

    public LibraryView(NoteStore store)
    {
        InitializeComponent();
        _store = store;
        ApplyViewChoice();
        ShowEntries();
    }

    /// <summary>Liest die Notizliste neu ein. Vorschaubilder unveränderter Notizen bleiben erhalten.</summary>
    public void Reload()
    {
        var known = _entries.Where(e => e.Preview is not null).ToDictionary(e => (e.Note.Id, e.Note.Modified), e => e.Preview);
        _entries = [.. _store.List().Select(n => new Entry(n) { Preview = known.GetValueOrDefault((n.Id, n.Modified)) })];
        ShowEntries();
        _ = LoadPreviewsAsync();
    }

    /// <summary>Beendet das Laden der Vorschaubilder, solange die Übersicht nicht zu sehen ist.</summary>
    public void StopLoading() => _previewLoading.Cancel();

    private void ShowEntries()
    {
        var search = SearchBox.Text.Trim();
        var oldest = DateTimeOffset.Now - RecentSpan;
        var visible = _entries
            .Where(e => _filter == LibraryFilter.All || e.Note.Modified >= oldest)
            .Where(e => e.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .ToList();

        Notes.ItemsSource = visible;
        Heading.Text = _filter == LibraryFilter.All ? "Alle Notizen" : "Zuletzt verwendet";
        Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = EmptyText(search);
    }

    private string EmptyText(string search)
    {
        if (_entries.Count == 0) return "Noch keine Notizen. Tippe oben auf „Neue Notiz“.";
        if (search.Length > 0) return "Kein Titel passt zu dieser Suche.";
        return "In den letzten 7 Tagen wurde keine Notiz bearbeitet.";
    }

    private async Task LoadPreviewsAsync()
    {
        _previewLoading.Cancel();
        _previewLoading = new CancellationTokenSource();
        var stop = _previewLoading.Token;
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
        ShowEntries();
    }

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
    private void OnOpen(object s, RoutedEventArgs e) => OpenRequested?.Invoke(((Entry)((FrameworkElement)s).DataContext).Note.Id);
}

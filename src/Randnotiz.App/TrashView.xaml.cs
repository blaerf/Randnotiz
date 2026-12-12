using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Der Papierkorb: alle gelöschten Notizen und Seiten, die zuletzt gelöschten oben.
/// Die Rückfragen beim Wiederherstellen und Löschen stellt TrashFlow.</summary>
public partial class TrashView : UserControl
{
    private const int PreviewPixels = 240; // doppelte Anzeigebreite, scharf bei 200 %
    private const double PreviewWidth = 120, PreviewHeight = 150;

    private readonly Trash _trash;
    private readonly Dictionary<Guid, Image> _previews = [];
    /// <summary>Namen der Knöpfe dieser Liste; über FindName erreichbar (Bedienungshilfen, Selbsttest).</summary>
    private readonly List<string> _names = [];
    private CancellationTokenSource _loading = new();
    private Task _loadTask = Task.CompletedTask;

    public event Action<TrashItem>? RestoreRequested, DeleteRequested;
    public event Action<IReadOnlyList<TrashItem>>? EmptyRequested;

    /// <summary>Die angezeigten Einträge, in der angezeigten Reihenfolge.</summary>
    public IReadOnlyList<TrashItem> Items { get; private set; } = [];

    public TrashView(Trash trash)
    {
        InitializeComponent();
        _trash = trash;
    }

    /// <summary>Liest den Papierkorb neu ein.</summary>
    public void Reload()
    {
        StopLoading();
        Items = _trash.List();
        Entries.Children.Clear();
        _previews.Clear();
        foreach (var name in _names) UnregisterName(name);
        _names.Clear();
        foreach (var item in Items) Entries.Children.Add(CreateRow(item));
        EmptyText.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyButton.IsEnabled = Items.Count > 0;
        _loadTask = LoadPreviewsAsync(_loadTask);
    }

    public void ShowResult(string text)
    {
        ResultText.Text = text;
        ResultBar.Visibility = Visibility.Visible;
    }

    public void HideResult() => ResultBar.Visibility = Visibility.Collapsed;

    public void StopLoading() => _loading.Cancel();

    /// <summary>Wartet, bis keine Vorschau mehr aus dem Papierkorb liest. Unter Windows ließe sich ein Eintrag sonst nicht verschieben.</summary>
    public Task StopLoadingAsync()
    {
        StopLoading();
        return _loadTask;
    }

    // --- Anzeige eines Eintrags ---

    /// <summary>Was ein Eintrag ist, in Worten: Überschrift, Art, Löschzeitpunkt, Herkunft. Auch für Rückfragen.</summary>
    public static string TitleOf(TrashItem item) => item.Entry switch
    {
        null => "Beschädigter Eintrag",
        { Kind: TrashKind.Note } e => $"„{e.NoteTitle}“",
        var e => $"Seite {e.PageNumber} aus „{e.NoteTitle}“",
    };

    public static string KindOf(TrashItem item) => item.Entry switch
    {
        null => "Unbekannt",
        { Kind: TrashKind.Note } e => e.PageCount == 1 ? "Ganze Notiz · 1 Seite" : $"Ganze Notiz · {e.PageCount} Seiten",
        _ => "Einzelne Seite",
    };

    public static string DeletedText(TrashEntry entry)
    {
        var d = entry.Deleted.LocalDateTime;
        return $"Gelöscht am {d:dd.MM.yyyy} um {d:HH:mm} Uhr";
    }

    private string OriginOf(TrashEntry entry)
    {
        var folder = entry.FolderPath.Length > 0 ? $"Notizbuch „{entry.FolderPath}“" : "ohne Notizbuch";
        if (entry.Kind == TrashKind.Note) return "Lag " + (entry.FolderPath.Length > 0 ? $"im {folder}" : "ohne Notizbuch unter „Alle Notizen“");
        var where = $"War Seite {entry.PageNumber} von {entry.PageCount}";
        if (_trash.Store.Exists(entry.NoteId)) return where + ". Die Notiz ist noch da.";
        return where + (_trash.HasNote(entry.NoteId) ? ". Die Notiz liegt auch im Papierkorb." : ". Die Notiz gibt es nicht mehr.");
    }

    private FrameworkElement CreateRow(TrashItem item)
    {
        var name = item.Id.ToString("N");
        var title = TitleOf(item);

        var preview = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
        _previews[item.Id] = preview;
        var previewFrame = new Border
        {
            Width = PreviewWidth, Height = PreviewHeight, Margin = new Thickness(0, 0, 16, 0), Background = Brushes.White,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = preview,
        };
        previewFrame.SetResourceReference(Border.BorderBrushProperty, "CardStroke");

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(KindTag(item));
        text.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) });
        if (item.Entry is { } entry)
        {
            text.Children.Add(new TextBlock { Text = DeletedText(entry), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = OriginOf(entry), Style = (Style)FindResource("SmallText"), TextWrapping = TextWrapping.Wrap });
        }
        else text.Children.Add(new TextBlock { Text = "Nicht lesbar: " + item.Error, Style = (Style)FindResource("SmallText"), TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (item.Entry is not null)
        {
            var restore = new Button { Name = "Restore" + name, Style = (Style)FindResource("Primary"), Tag = FindResource("IconUndo"), Content = "Wiederherstellen", MinWidth = 240 };
            AutomationProperties.SetName(restore, "Wiederherstellen: " + title);
            restore.Click += (_, _) => RestoreRequested?.Invoke(item);
            Register(restore);
            buttons.Children.Add(restore);
        }
        var delete = new Button { Name = "Delete" + name, Tag = FindResource("IconDelete"), Content = "Endgültig löschen", MinWidth = 240 };
        AutomationProperties.SetName(delete, "Endgültig löschen: " + title);
        delete.Click += (_, _) => DeleteRequested?.Invoke(item);
        Register(delete);
        buttons.Children.Add(delete);

        var row = new DockPanel();
        DockPanel.SetDock(previewFrame, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(previewFrame);
        row.Children.Add(buttons);
        row.Children.Add(text);
        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16), Margin = new Thickness(8, 4, 8, 4), Child = row, Name = "Entry" + name };
        AutomationProperties.SetName(card, $"{KindOf(item)}: {title}");
        return card;
    }

    private void Register(FrameworkElement element)
    {
        RegisterName(element.Name, element);
        _names.Add(element.Name);
    }

    /// <summary>Kleines Schild: ganze Notiz oder einzelne Seite, mit Symbol.</summary>
    private FrameworkElement KindTag(TrashItem item)
    {
        var icon = new Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(item.Entry?.Kind == TrashKind.Page ? "IconPaper" : "IconNote"), Margin = new Thickness(0, 0, 4, 0) };
        var label = new TextBlock { Text = KindOf(item), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedInk");
        var badge = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } },
        };
        badge.SetResourceReference(Border.BackgroundProperty, "InfoBack");
        return badge;
    }

    private async Task LoadPreviewsAsync(Task earlier)
    {
        _loading = new CancellationTokenSource();
        var stop = _loading.Token;
        await earlier;
        foreach (var item in Items.Where(i => i.Entry is not null).ToList())
        {
            if (stop.IsCancellationRequested) return;
            try
            {
                var bitmap = await Task.Run(() => Render(item));
                if (!stop.IsCancellationRequested && bitmap is not null && _previews.TryGetValue(item.Id, out var image)) image.Source = bitmap;
            }
            catch
            {
                // Ohne Vorschau bleibt das Feld weiß; beim Wiederherstellen meldet die App einen Fehler.
            }
        }
    }

    private BitmapSource? Render(TrashItem item)
    {
        if (_trash.LoadFirstPage(item) is not { } page) return null;
        using var renderer = new BackgroundRenderer(_trash.ContentOf(item.Id));
        return Bitmaps.Create(PageThumbnail.Render(renderer, item.Entry!.NoteId, page, PreviewPixels));
    }

    private void OnEmpty(object s, RoutedEventArgs e) => EmptyRequested?.Invoke(Items);
    private void OnHideResult(object s, RoutedEventArgs e) => HideResult();
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Auswahl einzelner oder aller Seiten einer PDF, mit Vorschau.</summary>
public partial class PagePicker : UserControl
{
    private const double TileWidth = 212; // mit Abstand
    private const double ScrollBarWidth = 32;
    private const int PreviewWidth = 352, PreviewHeight = 448; // doppelte Anzeigegröße, für scharfe Bilder bei 200 %

    private readonly ImportFile _file;
    private readonly List<PickItem> _items;
    private readonly Queue<PickItem> _waiting = new();
    private readonly TaskCompletionSource<IReadOnlyList<int>?> _result = new();
    private int _columns;
    private bool _drawing;

    /// <summary>Gewählte Seiten in der Reihenfolge der PDF, oder null nach „Abbrechen“.</summary>
    public Task<IReadOnlyList<int>?> Result => _result.Task;
    public IReadOnlyList<PickItem> Items => _items;

    public PagePicker(ImportFile file, string hint)
    {
        InitializeComponent();
        _file = file;
        Hint.Text = hint;
        _items = [.. Enumerable.Range(0, file.PageSizes.Count).Select(i => new PickItem(i))];
        foreach (var item in _items)
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PickItem.IsSelected)) ShowSelection(); };
        ShowSelection();
        Focusable = true;
        FocusVisualStyle = null;
        Loaded += (_, _) => Focus(); // damit Esc ankommt
    }

    public void Cancel() => _result.TrySetResult(null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        Cancel();
        e.Handled = true;
    }

    private bool AllSelected => _items.All(i => i.IsSelected);

    private void ShowSelection()
    {
        var count = _items.Count(i => i.IsSelected);
        ConfirmButton.IsEnabled = count > 0;
        ConfirmButton.Content = count switch { 0 => "Seiten einfügen", 1 => "1 Seite einfügen", _ => $"{count} Seiten einfügen" };
        ToggleAllButton.Content = AllSelected ? "Auswahl aufheben" : "Alle auswählen";
    }

    private void OnToggleAll(object s, RoutedEventArgs e)
    {
        var select = !AllSelected;
        foreach (var item in _items) item.IsSelected = select;
    }

    private void OnCancel(object s, RoutedEventArgs e) => Cancel();

    private void OnConfirm(object s, RoutedEventArgs e)
        => _result.TrySetResult([.. _items.Where(i => i.IsSelected).Select(i => i.PageIndex)]);

    /// <summary>Zeilen statt WrapPanel: So entstehen auch bei großen PDFs nur die sichtbaren Kacheln.</summary>
    private void OnRowsSize(object s, SizeChangedEventArgs e)
    {
        var columns = Math.Max(1, (int)((Rows.ActualWidth - ScrollBarWidth) / TileWidth));
        if (columns == _columns) return;
        _columns = columns;
        Rows.ItemsSource = _items.Chunk(columns).ToList();
    }

    private void OnPreviewLoaded(object s, RoutedEventArgs e) => RequestPreview(s);
    private void OnPreviewItemChanged(object s, DependencyPropertyChangedEventArgs e) => RequestPreview(s);

    private void RequestPreview(object image)
    {
        if (((FrameworkElement)image).DataContext is not PickItem item || item.IsRequested) return;
        item.IsRequested = true;
        _waiting.Enqueue(item);
        DrawPreviews();
    }

    private async void DrawPreviews()
    {
        if (_drawing) return;
        _drawing = true;
        while (!Result.IsCompleted && _waiting.TryDequeue(out var item))
        {
            try { item.Preview = await Task.Run(() => Bitmaps.Create(_file.RenderPreview(item.PageIndex, PreviewWidth, PreviewHeight))); }
            catch { /* Ohne Vorschau bleibt die Kachel leer, die Seite ist trotzdem wählbar. */ }
        }
        _drawing = false;
    }
}

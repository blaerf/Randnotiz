using System.Windows.Threading;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeichnet Seitenvorschauen nacheinander im Hintergrund, damit das Schreiben flüssig bleibt.</summary>
internal sealed class PagePreviews : IDisposable
{
    private const int PixelWidth = 208; // doppelte Anzeigebreite, für scharfe Bilder bei 200 %
    private readonly Guid _noteId;
    private readonly BackgroundRenderer _renderer;
    private readonly List<PageItem> _waiting = [];
    private readonly DispatcherTimer _afterChange;
    private bool _running, _disposed;

    public PagePreviews(NoteStore store, Guid noteId)
    {
        _noteId = noteId;
        _renderer = new BackgroundRenderer(store);
        // Nach einem Strich kurz warten, sonst würde bei jedem Strich neu gezeichnet.
        _afterChange = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _afterChange.Tick += (_, _) => { _afterChange.Stop(); Start(); };
    }

    /// <summary>Vorschau zeichnen, falls sie fehlt oder veraltet ist.</summary>
    public void Request(PageItem item)
    {
        if (!item.IsOutdated) return;
        Enqueue(item);
        Start();
    }

    /// <summary>Die Seite wurde beschrieben: Vorschau nach einer kurzen Pause erneuern.</summary>
    public void PageChanged(PageItem item)
    {
        item.IsOutdated = true;
        Enqueue(item);
        _afterChange.Stop();
        _afterChange.Start();
    }

    private void Enqueue(PageItem item)
    {
        if (!_waiting.Contains(item)) _waiting.Add(item);
    }

    private async void Start()
    {
        if (_running) return;
        _running = true;
        try
        {
            while (!_disposed && _waiting.Count > 0)
            {
                var item = _waiting[0];
                _waiting.RemoveAt(0);
                item.IsOutdated = false; // Änderungen ab jetzt setzen es wieder
                await DrawAsync(item);
            }
        }
        finally
        {
            _running = false;
            if (_disposed) _renderer.Dispose();
        }
    }

    private async Task DrawAsync(PageItem item)
    {
        try
        {
            var bitmap = await Task.Run(() => Bitmaps.Create(PageThumbnail.Render(_renderer, _noteId, item.Page, PixelWidth)));
            if (!_disposed) item.Preview = bitmap;
        }
        catch
        {
            // Ohne Vorschau bleibt das Feld leer; die große Ansicht meldet den Fehler.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _afterChange.Stop();
        _waiting.Clear();
        if (!_running) _renderer.Dispose(); // sonst gibt ihn die laufende Schleife frei
    }
}

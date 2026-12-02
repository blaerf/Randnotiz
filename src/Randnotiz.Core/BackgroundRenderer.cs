using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Fertiges Bild, 4 Bytes je Pixel (BGRA), deckend.</summary>
public sealed record RenderedPage(int Width, int Height, byte[] Bgra)
{
    public int Stride => Width * 4;
}

/// <summary>Zeichnet die Vorlage einer Seite. Das zuletzt benutzte PDF bleibt geöffnet.</summary>
public sealed class BackgroundRenderer(NoteStore store) : IDisposable
{
    private const double MaxSide = 5000;
    private string? _openPath;
    private Pdfium.Document? _open;

    /// <summary>scale: Pixel je Seiteneinheit.</summary>
    public RenderedPage? Render(Guid noteId, NotePage page, double scale)
        => page.Background is { } background ? Render(noteId, background, page.Width, page.Height, scale) : null;

    /// <summary>Zeichnet eine Vorlage in der Größe width × height (Seiteneinheiten).</summary>
    public RenderedPage Render(Guid noteId, PageBackground source, double width, double height, double scale)
    {
        scale = Math.Min(scale, MaxSide / Math.Max(width, height));
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        var path = store.AssetPath(noteId, source.Asset);
        return source.Kind == BackgroundKind.Pdf ? RenderPdf(path, source.PageIndex, w, h) : RenderImage(path, w, h);
    }

    private RenderedPage RenderPdf(string path, int index, int w, int h)
    {
        lock (Pdfium.Gate)
        {
            if (_openPath != path)
            {
                Close();
                _open = new Pdfium.Document(File.ReadAllBytes(path));
                _openPath = path;
            }
            return RenderPdfPage(_open!, index, w, h);
        }
    }

    /// <summary>Nur unter Pdfium.Gate aufrufen.</summary>
    internal static unsafe RenderedPage RenderPdfPage(Pdfium.Document document, int index, int w, int h)
    {
        var buffer = new byte[w * h * 4];
        var page = Pdfium.FPDF_LoadPage(document.Handle, index);
        if (page == 0) throw new RandnotizException($"Seite {index + 1} der PDF kann nicht gelesen werden.");
        fixed (byte* p = buffer)
        {
            const int bgra = 4, withAnnotations = 1;
            var bmp = Pdfium.FPDFBitmap_CreateEx(w, h, bgra, p, w * 4);
            Pdfium.FPDFBitmap_FillRect(bmp, 0, 0, w, h, new(0xFFFFFFFF));
            Pdfium.FPDF_RenderPageBitmap(bmp, page, 0, 0, w, h, 0, withAnnotations);
            Pdfium.FPDFBitmap_Destroy(bmp);
        }
        Pdfium.FPDF_ClosePage(page);
        return new(w, h, buffer);
    }

    private static RenderedPage RenderImage(string path, int w, int h)
    {
        using var src = SKBitmap.Decode(path) ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        using var image = SKImage.FromBitmap(src);
        using var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(dst))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        return new(w, h, dst.Bytes);
    }

    private void Close()
    {
        _open?.Dispose();
        (_open, _openPath) = (null, null);
    }

    public void Dispose() { lock (Pdfium.Gate) Close(); }
}

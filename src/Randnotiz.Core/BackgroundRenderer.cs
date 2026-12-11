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
        => Render(noteId, source, width, height, scale, ObjectCrop.Full);

    /// <summary>Zeichnet den Ausschnitt crop einer Vorlage in der Größe width × height (Seiteneinheiten).
    /// Ausschnitte gibt es nur bei Bildern; sie werden auf ganze Bildpunkte gerundet wie im PDF-Export.</summary>
    public RenderedPage Render(Guid noteId, PageBackground source, double width, double height, double scale, ObjectCrop crop)
    {
        scale = Math.Min(scale, MaxSide / Math.Max(width, height));
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        var path = store.AssetPath(noteId, source.Asset);
        return source.Kind == BackgroundKind.Pdf ? RenderPdf(path, source.PageIndex, w, h) : RenderImage(path, w, h, crop);
    }

    /// <summary>Größe eines Bildes in Bildpunkten, ohne es ganz zu lesen.</summary>
    public (int Width, int Height) ImageSize(Guid noteId, PageBackground source)
    {
        using var codec = SKCodec.Create(store.AssetPath(noteId, source.Asset)) ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        return (codec.Info.Width, codec.Info.Height);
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

    private static RenderedPage RenderImage(string path, int w, int h, ObjectCrop crop)
    {
        using var decoded = SKBitmap.Decode(path) ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        // Nur den Ausschnitt weitergeben: So mischt die Glättung am Rand nichts von ausgeblendeten Bildpunkten hinein.
        using var part = Part(decoded, crop);
        using var image = SKImage.FromBitmap(part ?? decoded);
        using var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(dst))
        {
            // Durchsichtige Stellen bleiben durchsichtig (ab 0.15.0); darunter liegt das Blatt mit seinem Muster.
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        return new(w, h, dst.Bytes);
    }

    /// <summary>Der Ausschnitt als eigenes Bild; null beim ganzen Bild. Das gelesene Bild bleibt unverändert.</summary>
    internal static SKBitmap? Part(SKBitmap image, ObjectCrop crop)
    {
        var area = ImageCropping.PixelArea(crop, image.Width, image.Height);
        if (area == (0, 0, image.Width, image.Height)) return null;
        var part = new SKBitmap();
        if (!image.ExtractSubset(part, SKRectI.Create(area.X, area.Y, area.Width, area.Height)))
        {
            part.Dispose();
            throw new RandnotizException("Der Bildausschnitt kann nicht gelesen werden.");
        }
        return part;
    }

    private void Close()
    {
        _open?.Dispose();
        (_open, _openPath) = (null, null);
    }

    public void Dispose() { lock (Pdfium.Gate) Close(); }
}

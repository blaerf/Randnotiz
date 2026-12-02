using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Eine abgelegte PDF-Seite oder Grafik mit ihrer Größe in Seiteneinheiten.</summary>
public sealed record ImportedPage(PageBackground Source, double Width, double Height);

/// <summary>Eine vollständig geprüfte Datei vor dem Import. Erst Store legt etwas in der Notiz ab.</summary>
public sealed class ImportFile : IDisposable
{
    private const long MaxPixels = 100_000_000;

    private readonly BackgroundKind _kind;
    private readonly byte[] _data;
    private readonly string _extension;
    private readonly Pdfium.Document? _pdf;

    /// <summary>Größen der Seiten; eine Grafik hat genau eine.</summary>
    public IReadOnlyList<(double Width, double Height)> PageSizes { get; }

    private ImportFile(BackgroundKind kind, byte[] data, string extension, Pdfium.Document? pdf, IReadOnlyList<(double, double)> pageSizes)
        => (_kind, _data, _extension, _pdf, PageSizes) = (kind, data, extension, pdf, pageSizes);

    public static ImportFile Open(string path)
    {
        var data = File.ReadAllBytes(path);
        // Der Inhalt entscheidet, nicht die Endung.
        var head = data.AsSpan(0, Math.Min(1024, data.Length));
        return head.IndexOf("%PDF-"u8) >= 0 ? OpenPdf(data) : OpenImage(data);
    }

    /// <summary>Vorschau einer PDF-Seite, so groß wie möglich innerhalb von maxWidth × maxHeight Pixeln.</summary>
    public RenderedPage RenderPreview(int pageIndex, int maxWidth, int maxHeight)
    {
        var (width, height) = PageSizes[pageIndex];
        var scale = Math.Min(maxWidth / width, maxHeight / height);
        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        lock (Pdfium.Gate)
        {
            if (_pdf is null || _pdf.Handle == 0) throw new RandnotizException("Für diese Datei gibt es keine Vorschau.");
            return BackgroundRenderer.RenderPdfPage(_pdf, pageIndex, pixelWidth, pixelHeight);
        }
    }

    /// <summary>Legt die Datei in der Notiz ab und liefert die gewählten Seiten.</summary>
    public IReadOnlyList<ImportedPage> Store(NoteStore store, Guid noteId, IEnumerable<int> pageIndices)
    {
        var asset = store.AddAsset(noteId, _data, _extension);
        return [.. pageIndices.Select(i => new ImportedPage(new PageBackground(_kind, asset, i), PageSizes[i].Width, PageSizes[i].Height))];
    }

    public void Dispose() { lock (Pdfium.Gate) _pdf?.Dispose(); }

    private static ImportFile OpenPdf(byte[] data)
    {
        lock (Pdfium.Gate)
        {
            var pdf = new Pdfium.Document(data);
            try { return new ImportFile(BackgroundKind.Pdf, data, ".pdf", pdf, ReadPageSizes(pdf)); }
            catch
            {
                pdf.Dispose();
                throw;
            }
        }
    }

    private static List<(double Width, double Height)> ReadPageSizes(Pdfium.Document pdf)
    {
        var sizes = new List<(double Width, double Height)>();
        var count = Pdfium.FPDF_GetPageCount(pdf.Handle);
        for (var i = 0; i < count; i++)
        {
            var page = Pdfium.FPDF_LoadPage(pdf.Handle, i);
            if (page == 0) throw new RandnotizException($"Seite {i + 1} der PDF kann nicht gelesen werden.");
            var size = (Width: Pdfium.FPDF_GetPageWidthF(page) * 96.0 / 72, Height: Pdfium.FPDF_GetPageHeightF(page) * 96.0 / 72);
            Pdfium.FPDF_ClosePage(page);
            if (!(size.Width > 0 && size.Height > 0)) throw new RandnotizException($"Seite {i + 1} der PDF hat keine Größe.");
            sizes.Add(size);
        }
        if (sizes.Count == 0) throw new RandnotizException("Die PDF enthält keine Seiten.");
        return sizes;
    }

    private static ImportFile OpenImage(byte[] data)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData)
            ?? throw new RandnotizException("Dieses Dateiformat wird nicht unterstützt. Möglich sind PDF, PNG, JPEG, BMP, GIF und WebP.");
        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels)
            throw new RandnotizException("Die Grafik ist zu groß (mehr als 100 Megapixel).");

        using var raw = SKBitmap.Decode(codec)
            ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        var isJpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        var extension = isJpeg ? ".jpg" : ".png";
        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft && (isJpeg || codec.EncodedFormat == SKEncodedImageFormat.Png))
            return new ImportFile(BackgroundKind.Image, data, extension, null, [FitToA4(raw.Width, raw.Height)]);

        // Kamerafotos aufrecht drehen, andere Formate als PNG ablegen.
        using var upright = Orient(raw, origin);
        using var image = SKImage.FromBitmap(upright);
        using var encoded = isJpeg ? image.Encode(SKEncodedImageFormat.Jpeg, 95) : image.Encode(SKEncodedImageFormat.Png, 100);
        return new ImportFile(BackgroundKind.Image, encoded.ToArray(), extension, null, [FitToA4(upright.Width, upright.Height)]);
    }

    /// <summary>In eine A4-Fläche (hoch oder quer) einpassen, Seitenverhältnis bleibt.</summary>
    private static (double Width, double Height) FitToA4(int width, int height)
    {
        var (boxWidth, boxHeight) = width > height ? (NotePage.A4Height, NotePage.A4Width) : (NotePage.A4Width, NotePage.A4Height);
        var scale = Math.Min(boxWidth / width, boxHeight / height);
        return (width * scale, height * scale);
    }

    private static SKBitmap Orient(SKBitmap src, SKEncodedOrigin o)
    {
        float w = src.Width, h = src.Height;
        var swap = o >= SKEncodedOrigin.LeftTop;
        var dst = new SKBitmap(swap ? src.Height : src.Width, swap ? src.Width : src.Height);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        // x' = ScaleX*x + SkewX*y + TransX ; y' = SkewY*x + ScaleY*y + TransY
        canvas.SetMatrix(o switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        });
        canvas.DrawBitmap(src, 0, 0, SKSamplingOptions.Default);
        return dst;
    }
}

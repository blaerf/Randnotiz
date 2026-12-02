using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Macht aus einer PDF oder Grafik neue Notizseiten.</summary>
public static class Importer
{
    public static readonly string[] Extensions = [".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];
    private const long MaxPixels = 100_000_000;

    /// <summary>Prüft die Datei vollständig, bevor eine Vorlage gespeichert wird.</summary>
    public static IReadOnlyList<NotePage> Import(NoteStore store, Guid noteId, string path)
    {
        var data = File.ReadAllBytes(path);
        // Der Inhalt entscheidet, nicht die Endung.
        var head = data.AsSpan(0, Math.Min(1024, data.Length));
        return head.IndexOf("%PDF-"u8) >= 0 ? ImportPdf(store, noteId, data) : ImportImage(store, noteId, data);
    }

    /// <summary>Erstellt eine neue Notiz aus einer Datei und speichert sie.</summary>
    public static Note ImportAsNote(NoteStore store, string path)
    {
        var note = new Note { Title = Path.GetFileNameWithoutExtension(path) };
        note.Pages.AddRange(Import(store, note.Id, path));
        store.Save(note);
        return note;
    }

    private static List<NotePage> ImportPdf(NoteStore store, Guid noteId, byte[] data)
    {
        var sizes = new List<(double W, double H)>();
        lock (Pdfium.Gate)
        {
            using var doc = new Pdfium.Document(data);
            var count = Pdfium.FPDF_GetPageCount(doc.Handle);
            for (var i = 0; i < count; i++)
            {
                var page = Pdfium.FPDF_LoadPage(doc.Handle, i);
                if (page == 0) throw new RandnotizException($"Seite {i + 1} der PDF kann nicht gelesen werden.");
                sizes.Add((Pdfium.FPDF_GetPageWidthF(page) * 96.0 / 72, Pdfium.FPDF_GetPageHeightF(page) * 96.0 / 72));
                Pdfium.FPDF_ClosePage(page);
            }
        }
        if (sizes.Count == 0) throw new RandnotizException("Die PDF enthält keine Seiten.");
        var asset = store.AddAsset(noteId, data, ".pdf");
        return [.. sizes.Select((s, i) => new NotePage
        {
            Width = s.W, Height = s.H, Background = new(BackgroundKind.Pdf, asset, i),
        })];
    }

    private static List<NotePage> ImportImage(NoteStore store, Guid noteId, byte[] data)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData)
            ?? throw new RandnotizException("Dieses Dateiformat wird nicht unterstützt. Möglich sind PDF, PNG, JPEG, BMP, GIF und WebP.");
        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels)
            throw new RandnotizException("Die Grafik ist zu groß (mehr als 100 Megapixel).");

        using var raw = SKBitmap.Decode(codec)
            ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        var isJpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        var origin = codec.EncodedOrigin;
        int w, h;
        string asset;
        if (origin == SKEncodedOrigin.TopLeft && (isJpeg || codec.EncodedFormat == SKEncodedImageFormat.Png))
        {
            (w, h) = (raw.Width, raw.Height);
            asset = store.AddAsset(noteId, data, isJpeg ? ".jpg" : ".png");
        }
        else
        {
            // Kamerafotos aufrecht drehen, andere Formate als PNG ablegen.
            using var upright = Orient(raw, origin);
            (w, h) = (upright.Width, upright.Height);
            using var image = SKImage.FromBitmap(upright);
            using var encoded = isJpeg ? image.Encode(SKEncodedImageFormat.Jpeg, 95) : image.Encode(SKEncodedImageFormat.Png, 100);
            asset = store.AddAsset(noteId, encoded.ToArray(), isJpeg ? ".jpg" : ".png");
        }

        // In eine A4-Fläche (hoch oder quer) einpassen, Seitenverhältnis bleibt.
        var (boxW, boxH) = w > h ? (NotePage.A4Height, NotePage.A4Width) : (NotePage.A4Width, NotePage.A4Height);
        var scale = Math.Min(boxW / w, boxH / h);
        return [new NotePage { Width = w * scale, Height = h * scale, Background = new(BackgroundKind.Image, asset, 0) }];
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

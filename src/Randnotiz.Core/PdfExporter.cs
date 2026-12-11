using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Schreibt Notizen als PDF. PDF-Vorlagen und PDF-Objekte bleiben Vektor/Text, Striche werden Vektorflächen.</summary>
public static unsafe class PdfExporter
{
    private const double ToPoints = 72.0 / 96;

    /// <param name="withPaper">false: Seiten ohne Papiermuster ausgeben. Die Notiz selbst bleibt unverändert.</param>
    public static void Export(NoteStore store, Note note, string path, bool withPaper = true)
        => ExportFile.Write(path, Build(store, [note], CancellationToken.None, withPaper), overwrite: true);

    /// <summary>Baut eine PDF aus allen Notizen in der angegebenen Reihenfolge.</summary>
    internal static byte[] Build(NoteStore store, IReadOnlyList<Note> notes, CancellationToken stop, bool withPaper = true)
    {
        lock (Pdfium.Gate) return BuildLocked(store, notes, stop, withPaper);
    }

    private static byte[] BuildLocked(NoteStore store, IReadOnlyList<Note> notes, CancellationToken stop, bool withPaper)
    {
        Pdfium.EnsureReady();
        var doc = Pdfium.FPDF_CreateNewDocument();
        // Vorlagen heißen nach ihrem Inhalt, gleiche Namen in mehreren Notizen sind also dieselbe Datei.
        var sources = new Dictionary<string, Pdfium.Document>();
        var objectWriters = new List<PdfObjectWriter>();
        try
        {
            var pageCount = 0;
            foreach (var note in notes)
            {
                stop.ThrowIfCancellationRequested();
                var objects = new PdfObjectWriter(store, note.Id, doc);
                objectWriters.Add(objects);
                AddPages(store, note, doc, pageCount, sources, withPaper);
                for (var i = 0; i < note.Pages.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    DrawContent(doc, pageCount + i, note.Pages[i], objects);
                }
                pageCount += note.Pages.Count;
            }
            if (Pdfium.FPDF_GetPageCount(doc) != pageCount || pageCount == 0) throw new RandnotizException("Die PDF konnte nicht vollständig erstellt werden.");
            return Save(doc);
        }
        finally
        {
            foreach (var objects in objectWriters) objects.Dispose();
            Pdfium.FPDF_CloseDocument(doc);
            foreach (var s in sources.Values) s.Dispose();
        }
    }

    /// <summary>Fügt die Vorlagen und leeren Seiten einer Notiz ab firstIndex an.</summary>
    private static void AddPages(NoteStore store, Note note, nint doc, int firstIndex, Dictionary<string, Pdfium.Document> sources, bool withPaper)
    {
        for (var i = 0; i < note.Pages.Count;)
        {
            var bg = note.Pages[i].Background;
            if (bg?.Kind != BackgroundKind.Pdf)
            {
                AddPlainPage(store, note, doc, note.Pages[i], firstIndex + i, withPaper);
                i++;
                continue;
            }
            // Aufeinanderfolgende Seiten derselben PDF gemeinsam übernehmen: Schriften nur einmal.
            var indices = new List<int>();
            var start = i;
            for (; i < note.Pages.Count && note.Pages[i].Background is { Kind: BackgroundKind.Pdf } b && b.Asset == bg.Asset; i++)
                indices.Add(b.PageIndex);
            if (!sources.TryGetValue(bg.Asset, out var src))
                sources[bg.Asset] = src = new(File.ReadAllBytes(store.AssetPath(note.Id, bg.Asset)));
            fixed (int* p = indices.ToArray())
                Check(Pdfium.FPDF_ImportPagesByIndex(doc, src.Handle, p, new((uint)indices.Count), firstIndex + start));
        }
    }

    private static void AddPlainPage(NoteStore store, Note note, nint doc, NotePage model, int index, bool withPaper)
    {
        double w = model.Width * ToPoints, h = model.Height * ToPoints;
        var page = Pdfium.FPDFPage_New(doc, index, w, h);
        Check(page);
        try
        {
            if (model.Background is not { } bg)
            {
                // Das Muster kommt zuerst auf die Seite und liegt damit unter Objekten und Handschrift.
                if (withPaper && DrawPaper(page, model)) Check(Pdfium.FPDFPage_GenerateContent(page));
                return;
            }
            var img = Pdfium.FPDFPageObj_NewImageObj(doc);
            LoadImage(page, img, store.AssetPath(note.Id, bg.Asset));
            var m = new Pdfium.Matrix { A = (float)w, D = (float)h };
            Check(Pdfium.FPDFPageObj_SetMatrix(img, &m));
            Pdfium.FPDFPage_InsertObject(page, img);
            Check(Pdfium.FPDFPage_GenerateContent(page));
        }
        finally { Pdfium.FPDF_ClosePage(page); }
    }

    /// <summary>Zeichnet das Papiermuster als Vektorflächen: alle Linien ein Pfad, alle Punkte ein Pfad.
    /// Liefert false, wenn die Seite kein Muster hat.</summary>
    private static bool DrawPaper(nint page, NotePage model)
    {
        var paper = PaperDrawing.For(model);
        if (paper.Lines.Count == 0 && paper.Dots.Count == 0) return false;
        // Neue Seiten haben keine Drehung: y zeigt in der PDF nach oben.
        var height = model.Height;
        (float, float) Map((double X, double Y) p) => ((float)(p.X * ToPoints), (float)((height - p.Y) * ToPoints));
        IEnumerable<(double X, double Y)[]> rects = paper.Lines.Select(r => new[]
            { (r.X, r.Y), (r.X + r.Width, r.Y), (r.X + r.Width, r.Y + r.Height), (r.X, r.Y + r.Height) });
        FillPolygons(page, rects, PaperDrawing.LineArgb, Map);
        FillPolygons(page, paper.Dots.Select(d => PaperDrawing.DotPolygon(d)), PaperDrawing.DotArgb, Map);
        return true;
    }

    /// <summary>Füllt alle Vielecke als einen Pfad (Füllregel „nonzero“) in einer Farbe.</summary>
    private static void FillPolygons(nint page, IEnumerable<(double X, double Y)[]> polygons, uint argb, Func<(double X, double Y), (float X, float Y)> map)
    {
        nint path = 0;
        foreach (var polygon in polygons)
        {
            var (x, y) = map(polygon[0]);
            if (path == 0) path = Pdfium.FPDFPageObj_CreateNewPath(x, y);
            else Pdfium.FPDFPath_MoveTo(path, x, y);
            foreach (var pt in polygon.AsSpan(1))
            {
                (x, y) = map(pt);
                Pdfium.FPDFPath_LineTo(path, x, y);
            }
            Pdfium.FPDFPath_Close(path);
        }
        if (path == 0) return;
        const int nonZero = 2;
        Check(Pdfium.FPDFPath_SetDrawMode(path, nonZero, 0));
        Check(Pdfium.FPDFPageObj_SetFillColor(path, argb >> 16 & 255, argb >> 8 & 255, argb & 255, argb >> 24));
        Pdfium.FPDFPage_InsertObject(page, path);
    }

    /// <summary>Lädt ein Bild in ein Bildobjekt. Ein JPEG ohne Ausschnitt geht unverändert hinein. Ein Ausschnitt wird aus den
    /// gelesenen Bildpunkten genommen und verlustfrei eingebettet; das JPEG wird dabei nicht noch einmal verlustbehaftet gespeichert.</summary>
    internal static void LoadImage(nint page, nint img, string file, ObjectCrop? crop = null)
    {
        if (file.EndsWith(".jpg", StringComparison.Ordinal) && (crop ?? ObjectCrop.Full) == ObjectCrop.Full)
        {
            var data = File.ReadAllBytes(file);
            fixed (byte* p = data)
            {
                var access = new Pdfium.FileAccess { Length = new((uint)data.Length), GetBlock = &ReadBlock, Param = p };
                Check(Pdfium.FPDFImageObj_LoadJpegFileInline(&page, 1, img, &access));
            }
            return;
        }
        using var decoded = SKBitmap.Decode(file) ?? throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        using var part = BackgroundRenderer.Part(decoded, crop ?? ObjectCrop.Full);
        var src = part ?? decoded;
        // Durchsichtigkeit bleibt erhalten wie in der Anzeige (ab 0.15.0); Pdfium legt dafür eine Maske an.
        // Pdfium erwartet nicht vormultiplizierte Farben.
        using var plain = new SKBitmap(new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var pixels = src.PeekPixels())
            if (pixels is null || !pixels.ReadPixels(plain.Info, plain.GetPixels(), plain.RowBytes))
                throw new RandnotizException("Die Grafik kann nicht gelesen werden.");
        const int bgra = 4;
        var bmp = Pdfium.FPDFBitmap_CreateEx(plain.Width, plain.Height, bgra, (byte*)plain.GetPixels(), plain.RowBytes);
        Check(bmp);
        try { Check(Pdfium.FPDFImageObj_SetBitmap(&page, 1, img, bmp)); }
        finally { Pdfium.FPDFBitmap_Destroy(bmp); }
    }

    /// <summary>Zeichnet Objekte und darüber die Striche auf die fertige Vorlage.</summary>
    private static void DrawContent(nint doc, int index, NotePage model, PdfObjectWriter objects)
    {
        if (model.Strokes.IsEmpty && model.Objects.IsEmpty) return;
        var page = Pdfium.FPDF_LoadPage(doc, index);
        Check(page);
        try
        {
            if (HasVisibleAnnotations(page))
            {
                // Vorhandene Anmerkungen liegen sonst über Objekten und Handschrift.
                Check(Pdfium.FPDFPage_Flatten(page, 0));
                Pdfium.FPDF_ClosePage(page);
                page = Pdfium.FPDF_LoadPage(doc, index);
                Check(page);
            }

            // Abbildung Anzeige → PDF-Koordinaten; berücksichtigt Drehung und Beschnitt der Vorlage.
            const int s = 100_000;
            Pdfium.FPDF_DeviceToPage(page, 0, 0, s, s, 0, 0, 0, out var ox, out var oy);
            Pdfium.FPDF_DeviceToPage(page, 0, 0, s, s, 0, s, 0, out var xx, out var xy);
            Pdfium.FPDF_DeviceToPage(page, 0, 0, s, s, 0, 0, s, out var yx, out var yy);
            (float X, float Y) Map((double X, double Y) p)
            {
                double u = p.X / model.Width, v = p.Y / model.Height;
                return ((float)(ox + u * (xx - ox) + v * (yx - ox)), (float)(oy + u * (xy - oy) + v * (yy - oy)));
            }

            foreach (var pageObject in model.Objects) objects.Draw(page, pageObject, Map);
            foreach (var layer in InkTools.DrawingLayers(model.Strokes)) FillPolygons(page, layer.Polygons(), layer.Argb, Map);
            Check(Pdfium.FPDFPage_GenerateContent(page));
        }
        finally { if (page != 0) Pdfium.FPDF_ClosePage(page); }
    }

    internal static bool HasVisibleAnnotations(nint page)
    {
        const int link = 2, popup = 16;
        var count = Pdfium.FPDFPage_GetAnnotCount(page);
        for (var i = 0; i < count; i++)
        {
            var annot = Pdfium.FPDFPage_GetAnnot(page, i);
            if (annot == 0) continue;
            var type = Pdfium.FPDFAnnot_GetSubtype(annot);
            Pdfium.FPDFPage_CloseAnnot(annot);
            if (type != link && type != popup) return true;
        }
        return false;
    }

    private static byte[] Save(nint doc)
    {
        using var stream = new MemoryStream();
        var handle = GCHandle.Alloc(stream);
        try
        {
            var writer = new Pdfium.FileWrite { Version = 1, WriteBlock = &WriteBlock, Target = GCHandle.ToIntPtr(handle) };
            Check(Pdfium.FPDF_SaveAsCopy(doc, &writer, new(0)));
        }
        finally { handle.Free(); }
        return stream.ToArray();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadBlock(void* param, CULong pos, byte* buffer, CULong size)
    {
        NativeMemory.Copy((byte*)param + pos.Value, buffer, size.Value);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(Pdfium.FileWrite* self, void* data, CULong size)
    {
        try
        {
            ((MemoryStream)GCHandle.FromIntPtr(self->Target).Target!).Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
            return 1;
        }
        catch { return 0; }
    }

    internal static void Check(nint ok)
    {
        if (ok == 0) throw new RandnotizException("Die PDF konnte nicht erstellt werden.");
    }
}

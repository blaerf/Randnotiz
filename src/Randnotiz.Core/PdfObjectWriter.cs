namespace Randnotiz.Core;

/// <summary>Zeichnet platzierte Objekte in die exportierte PDF. Nur unter Pdfium.Gate benutzen.</summary>
internal sealed unsafe class PdfObjectWriter(NoteStore store, Guid noteId, nint target) : IDisposable
{
    /// <summary>Rechnet eine Stelle auf dem Notizblatt in PDF-Koordinaten um.</summary>
    public delegate (float X, float Y) ToPdf((double X, double Y) position);

    /// <summary>Eine übernommene PDF-Seite. PDFium hat sie schon aufrecht gedreht und beschnitten;
    /// sie reicht von (0,0) bis (Width, Height).</summary>
    private sealed record PdfSource(nint XObject, float Width, float Height);

    // Eigene Dokumente: Das Einbetten von Anmerkungen verändert sie, Seitenvorlagen bleiben davon unberührt.
    private readonly Dictionary<string, Pdfium.Document> _documents = [];
    private readonly Dictionary<PageBackground, PdfSource> _pdfSources = [];

    public void Draw(nint page, PageObject pageObject, ToPdf toPdf)
    {
        var placement = UnitSquareTo(pageObject.Bounds, pageObject.Rotation, toPdf);
        if (pageObject.Source.Kind == BackgroundKind.Pdf) DrawPdf(page, pageObject.Source, placement);
        else DrawImage(page, pageObject.Source, pageObject.Visible, placement);
    }

    /// <summary>Ein zugeschnittenes Bild kommt nur mit seinem Ausschnitt in die PDF; ausgeblendete Bildpunkte stehen nicht darin.</summary>
    private void DrawImage(nint page, PageBackground source, ObjectCrop crop, Pdfium.Matrix placement)
    {
        var image = Pdfium.FPDFPageObj_NewImageObj(target);
        PdfExporter.LoadImage(page, image, store.AssetPath(noteId, source.Asset), crop);
        PdfExporter.Check(Pdfium.FPDFPageObj_SetMatrix(image, &placement));
        Pdfium.FPDFPage_InsertObject(page, image);
    }

    private void DrawPdf(nint page, PageBackground source, Pdfium.Matrix placement)
    {
        if (!_pdfSources.TryGetValue(source, out var pdf))
            _pdfSources[source] = pdf = LoadPdfSource(source);

        DrawWhiteArea(page, placement);
        var form = Pdfium.FPDF_NewFormObjectFromXObject(pdf.XObject);
        PdfExporter.Check(form);
        var matrix = new Pdfium.Matrix
        {
            A = placement.A / pdf.Width, B = placement.B / pdf.Width,
            C = placement.C / pdf.Height, D = placement.D / pdf.Height,
            E = placement.E, F = placement.F,
        };
        PdfExporter.Check(Pdfium.FPDFPageObj_SetMatrix(form, &matrix));
        Pdfium.FPDFPage_InsertObject(page, form);
    }

    /// <summary>PDF-Seiten haben oft keinen eigenen Hintergrund; auf dem Blatt erscheinen sie auf Weiß.</summary>
    private static void DrawWhiteArea(nint page, Pdfium.Matrix placement)
    {
        var path = Pdfium.FPDFPageObj_CreateNewPath(0, 0);
        Pdfium.FPDFPath_LineTo(path, 1, 0);
        Pdfium.FPDFPath_LineTo(path, 1, 1);
        Pdfium.FPDFPath_LineTo(path, 0, 1);
        Pdfium.FPDFPath_Close(path);
        const int nonZero = 2;
        PdfExporter.Check(Pdfium.FPDFPath_SetDrawMode(path, nonZero, 0));
        PdfExporter.Check(Pdfium.FPDFPageObj_SetFillColor(path, 255, 255, 255, 255));
        PdfExporter.Check(Pdfium.FPDFPageObj_SetMatrix(path, &placement));
        Pdfium.FPDFPage_InsertObject(page, path);
    }

    private PdfSource LoadPdfSource(PageBackground source)
    {
        if (!_documents.TryGetValue(source.Asset, out var document))
            _documents[source.Asset] = document = new(File.ReadAllBytes(store.AssetPath(noteId, source.Asset)));

        var page = Pdfium.FPDF_LoadPage(document.Handle, source.PageIndex);
        PdfExporter.Check(page);
        try
        {
            if (PdfExporter.HasVisibleAnnotations(page))
            {
                // Anmerkungen gehören sonst nicht zum übernommenen Inhalt.
                PdfExporter.Check(Pdfium.FPDFPage_Flatten(page, 0));
                Pdfium.FPDF_ClosePage(page);
                page = Pdfium.FPDF_LoadPage(document.Handle, source.PageIndex);
                PdfExporter.Check(page);
            }
            var xObject = Pdfium.FPDF_NewXObjectFromPage(target, document.Handle, source.PageIndex);
            PdfExporter.Check(xObject);
            return new PdfSource(xObject, Pdfium.FPDF_GetPageWidthF(page), Pdfium.FPDF_GetPageHeightF(page));
        }
        finally { if (page != 0) Pdfium.FPDF_ClosePage(page); }
    }

    /// <summary>Gedreht wird um die Mitte von bounds; die Ecken sind die des ungedrehten Objekts.</summary>
    private static Pdfium.Matrix UnitSquareTo(ObjectBounds bounds, double rotation, ToPdf toPdf) => FromCorners(
        toPdf(ObjectGeometry.ToPage(bounds, rotation, bounds.X, bounds.Bottom)),
        toPdf(ObjectGeometry.ToPage(bounds, rotation, bounds.Right, bounds.Bottom)),
        toPdf(ObjectGeometry.ToPage(bounds, rotation, bounds.X, bounds.Y)));

    /// <summary>In PDF zeigt y nach oben: (0,0) ist unten links, (1,0) unten rechts, (0,1) oben links.</summary>
    private static Pdfium.Matrix FromCorners((float X, float Y) bottomLeft, (float X, float Y) bottomRight, (float X, float Y) topLeft) => new()
    {
        A = bottomRight.X - bottomLeft.X, B = bottomRight.Y - bottomLeft.Y,
        C = topLeft.X - bottomLeft.X, D = topLeft.Y - bottomLeft.Y,
        E = bottomLeft.X, F = bottomLeft.Y,
    };

    public void Dispose()
    {
        foreach (var source in _pdfSources.Values) Pdfium.FPDF_CloseXObject(source.XObject);
        foreach (var document in _documents.Values) document.Dispose();
    }
}

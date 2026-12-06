using System.Text.Json;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Testnotizen für Kerntests und Selbsttest (wird dort mitkompiliert).</summary>
public static class TestNotes
{
    /// <summary>Gemischte Notiz wie im Auftrag: PDF-Seite, linierte Seite mit allen Werkzeugen, Bildseite,
    /// karierte Seite mit PDF- und Bildobjekt, kleine gepunktete Seite, leere Seite.</summary>
    public static Note Mixed(TempStore t) => Mixed(t.Store, t.Dir);

    /// <summary>Wie Mixed(TempStore), für einen beliebigen Notizordner; Quelldateien landen in sourceDir.</summary>
    public static Note Mixed(NoteStore store, string sourceDir)
    {
        string Write(string name, byte[] data)
        {
            var path = Path.Combine(sourceDir, name);
            File.WriteAllBytes(path, data);
            return path;
        }
        var note = Importer.ImportAsNote(store, Write("skript.pdf", Pdf()));
        note.Title = "Gemischt";
        var editor = new NoteEditor(note);
        // Nur die erste PDF-Seite behalten wir als PDF-Seite; die übrigen sind für diesen Test nicht nötig.
        while (note.Pages.Count > 1) note.Pages.RemoveAt(1);
        var lined = NotePage.Blank(new PaperPattern(PaperKind.Lined, LineSpacingMm: 7));
        var picture = Importer.Import(store, note.Id, Write("foto.png", Image(300, 400, SKEncodedImageFormat.Png))).Single();
        var grid = NotePage.Blank(new PaperPattern(PaperKind.Grid, GridSpacingMm: 4));
        var small = new NotePage { Width = 400, Height = 600 };
        editor.InsertPages(1, [lined, picture, grid, small, new NotePage()]);
        editor.SetPaper(small, new PaperPattern(PaperKind.Dots, DotSpacingMm: 6.5));

        editor.AddStroke(note.Pages[0], Line(200, 560, 700, 560));
        editor.AddStrokes(lined,
        [
            Line(100, 100, 600, 100),
            Line(100, 200, 600, 200, 3, 0xB4545D66) with { Kind = InkKind.Pencil },
            Line(100, 300, 600, 300, 5, 0xFF0B47D9) with { Kind = InkKind.Fountain },
            Line(100, 400, 600, 400, 18, 0x66FFDD00) with { Kind = InkKind.Highlighter },
        ]);
        editor.AddStroke(picture, Line(30, 200, 270, 200));
        using (var file = ImportFile.Open(Write("objekt.pdf", TextPdf("Objekt"))))
        {
            var source = file.Store(store, note.Id, [0]).Single().Source;
            editor.AddObjects(grid, [PageObject.Create(source, new(50, 600, 300, 200))]);
        }
        using (var file = ImportFile.Open(Write("bild.png", Image(80, 40, SKEncodedImageFormat.Png))))
        {
            var source = file.Store(store, note.Id, [0]).Single().Source;
            editor.AddObjects(grid, [PageObject.Create(source, new(400, 600, 160, 80))]);
        }
        editor.AddStroke(grid, Line(50, 300, 700, 300));
        store.Save(note);
        return note;
    }

    /// <summary>Alles, was eine Seite ausmacht, ohne Ids.</summary>
    public static string Content(NotePage page) => JsonSerializer.Serialize(new
    {
        page.Width, page.Height, page.Background, page.Paper,
        Objects = page.Objects.Select(o => new { o.Source, o.Bounds, o.Rotation, o.Crop }),
        Strokes = page.Strokes.Select(s => new { s.Argb, s.Width, s.Kind, Points = s.Points.Select(p => new[] { p.X, p.Y, p.Pressure }) }),
    });
}

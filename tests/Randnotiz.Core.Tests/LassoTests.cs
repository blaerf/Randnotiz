using System.Text.Json;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Lasso, Verschieben, Kopieren und Einfügen von Handschrift (ab 0.9.0).</summary>
public class LassoTests
{
    private const uint Yellow40 = 0x66FFDD00, Green40 = 0x6600CC66;

    private static InkStroke Stroke(InkKind kind, float x0, float y0, float x1, float y1, float width, uint argb)
        => InkStroke.Create(argb, width, Enumerable.Range(0, 31).Select(i =>
            new InkPoint(x0 + (x1 - x0) * i / 30, y0 + (y1 - y0) * i / 30 + 6 * MathF.Sin(i / 3f), (i % 11) / 10f)), kind);

    /// <summary>Rechteckiges Lasso, im Uhrzeigersinn.</summary>
    private static (double X, double Y)[] Box(double x0, double y0, double x1, double y1) => [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];

    private static InkStroke[] FourTools(float y) =>
    [
        Stroke(InkKind.Pen, 100, y, 200, y + 20, 2, 0xFF0B47D9),
        Stroke(InkKind.Pencil, 100, y + 40, 200, y + 60, 1.1f, 0xBF000000),
        Stroke(InkKind.Fountain, 100, y + 80, 200, y + 100, 3.8f, 0x80E5383B),
        Stroke(InkKind.Highlighter, 100, y + 120, 200, y + 120, 18.9f, Yellow40),
    ];

    private static void AssertSameExceptPosition(InkStroke before, InkStroke after, double dx, double dy)
    {
        Assert.Equal((before.Kind, before.Argb, before.Width), (after.Kind, after.Argb, after.Width));
        Assert.Equal(before.Points.Length, after.Points.Length);
        foreach (var (p, q) in before.Points.Zip(after.Points))
        {
            Assert.Equal(p.Pressure, q.Pressure);
            Assert.InRange(q.X - (p.X + dx), -1e-3, 1e-3); // float: Abweichung höchstens in der letzten Stelle
            Assert.InRange(q.Y - (p.Y + dy), -1e-3, 1e-3);
        }
    }

    // --- Auswahl ---

    [Fact]
    public void Lasso_takes_only_fully_enclosed_strokes_of_every_tool()
    {
        var inside = FourTools(100);
        var cut = Stroke(InkKind.Pen, 150, 300, 400, 300, 2, 0xFF000000);      // ragt rechts hinaus
        var outside = Stroke(InkKind.Highlighter, 500, 100, 600, 100, 18, Yellow40);
        var all = inside.Append(cut).Append(outside).ToArray();

        var chosen = InkSelection.Enclosed(all, Box(50, 50, 300, 350));

        Assert.Equal(inside, chosen);
        Assert.Empty(InkSelection.Enclosed(all, Box(700, 700, 800, 800)));      // leer
        Assert.Empty(InkSelection.Enclosed(all, [(0, 0), (900, 900)]));        // keine Fläche
        // Zwei getrennte Gruppen in einem Lasso, das um beide herum geht
        var second = Stroke(InkKind.Pencil, 520, 600, 600, 640, 1, 0xFF000000);
        Assert.Equal(inside.Append(second), InkSelection.Enclosed([.. all, second], [(50, 50), (300, 50), (300, 500), (650, 500), (650, 700), (50, 700)]));
    }

    [Fact]
    public void Centre_line_may_lie_up_to_one_stroke_width_outside_the_lasso()
    {
        // Textmarker 40 breit: Die Mittellinie darf bis 40 außerhalb liegen (Entscheidung 11.12., alle Werkzeuge)
        var marker = Stroke(InkKind.Highlighter, 100, 100, 300, 100, 40, Yellow40);
        Assert.Single(InkSelection.Enclosed([marker], Box(95, 90, 305, 110)));
        Assert.Single(InkSelection.Enclosed([marker], Box(135, 90, 265, 110)));  // Enden ragen 35 hinaus
        Assert.Empty(InkSelection.Enclosed([marker], Box(145, 90, 305, 110)));   // erster Punkt 45 außen
        // Gleiches für einen dünnen Stift: Spielraum nur seine Breite
        var pen = Stroke(InkKind.Pen, 100, 100, 300, 100, 2, 0xFF000000);
        Assert.Single(InkSelection.Enclosed([pen], Box(99, 80, 301, 120)));
        Assert.Empty(InkSelection.Enclosed([pen], Box(105, 80, 305, 120)));
        // Lasso nur neben dem Strich, ohne ihn zu umschließen: nichts gewählt
        Assert.Empty(InkSelection.Enclosed([marker], Box(100, 120, 300, 160)));
    }

    [Fact]
    public void Concave_and_self_crossing_lasso()
    {
        // U-Form: Ein Strich in der Öffnung des U ist nicht umschlossen
        (double, double)[] u = [(0, 0), (300, 0), (300, 300), (200, 300), (200, 100), (100, 100), (100, 300), (0, 300)];
        var inArm = Line(20, 50, 80, 250);
        var inGap = Line(120, 150, 180, 250);
        Assert.Equal([inArm], InkSelection.Enclosed([inArm, inGap], u));
    }

    // --- Verschieben ---

    [Fact]
    public void Moving_keeps_every_property_and_is_one_undo_step()
    {
        var note = new Note { Pages = { new NotePage() } };
        var page = note.Pages[0];
        var editor = new NoteEditor(note);
        var group = FourTools(100);
        var other = Line(400, 600, 500, 700);
        foreach (var s in group.Append(other)) editor.AddStroke(page, s);
        var objects = page.Objects;
        var before = page.Strokes;

        editor.BeginMove(page, [.. group.Select(s => s.Id)]);
        editor.Move(10, 5);
        editor.Move(80, 33.5);
        editor.Move(123.25, 210.5);
        editor.EndMove();

        Assert.Equal(before.Length, page.Strokes.Length);
        for (var i = 0; i < group.Length; i++)
        {
            Assert.Equal(group[i].Id, page.Strokes[i].Id);
            AssertSameExceptPosition(group[i], page.Strokes[i], 123.25, 210.5);
        }
        Assert.Same(other, page.Strokes[^1]);
        Assert.Equal(objects, page.Objects);
        Assert.Equal(PaperPattern.Plain, page.Paper);

        Assert.Same(page, editor.Undo());
        Assert.Equal(before, page.Strokes); // dieselben Striche wie vorher, keine Rundung
        Assert.Same(page, editor.Undo());     // der Schritt davor ist das Schreiben von „other“
        Assert.Equal(before.Length - 1, page.Strokes.Length);
    }

    [Fact]
    public void Moving_back_to_the_start_changes_nothing_and_adds_no_undo_step()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        editor.AddStroke(page, Line(100, 100, 200, 200));
        var before = page.Strokes;
        editor.BeginMove(page, [before[0].Id]);
        editor.Move(50, 50);
        editor.Move(0, 0);
        editor.EndMove();
        Assert.Equal(before, page.Strokes);
        editor.Undo();
        Assert.Empty(page.Strokes); // der einzige Schritt war das Schreiben
    }

    [Fact]
    public void Moving_stops_at_the_page_edge()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        var stroke = Line(100, 100, 200, 150, 10);
        editor.AddStroke(page, stroke);
        var bounds = InkSelection.Bounds([stroke])!.Value;

        editor.BeginMove(page, [stroke.Id]);
        var applied = editor.Move(-500, 5000);
        editor.EndMove();

        Assert.Equal((-bounds.X, page.Height - bounds.Bottom), applied);
        var after = InkSelection.Bounds(page.Strokes)!.Value;
        Assert.Equal(0, after.X, 3);
        Assert.Equal(page.Height, after.Bottom, 3);
        AssertSameExceptPosition(stroke, page.Strokes[0], applied.Dx, applied.Dy);
    }

    [Fact]
    public void A_stroke_already_over_the_edge_may_not_move_further_out_but_back_in()
    {
        var bounds = new ObjectBounds(-5, 10, 100, 50); // ragt links 5 über
        Assert.Equal((0, 0), InkSelection.KeepOnPage(bounds, -20, 0, 800, 1100));
        Assert.Equal((30, 0), InkSelection.KeepOnPage(bounds, 30, 0, 800, 1100));
    }

    // --- Kopieren und Einfügen ---

    [Fact]
    public void Pasted_copy_is_independent_centred_and_one_undo_step()
    {
        var note = new Note { Pages = { new NotePage(), new NotePage() } };
        var editor = new NoteEditor(note);
        var (source, target) = (note.Pages[0], note.Pages[1]);
        var group = FourTools(100);
        foreach (var s in group) editor.AddStroke(source, s);
        var clipboard = new InkClipboard();
        clipboard.Copy(group);
        var groupBounds = InkSelection.Bounds(group)!.Value;

        var first = clipboard.PlaceOn(target, 400, 500)!.Value;
        editor.AddStrokes(target, first);
        var second = clipboard.PlaceOn(target, 400, 500)!.Value;
        editor.AddStrokes(target, second);

        Assert.Equal(8, target.Strokes.Length);
        Assert.Equal(12, target.Strokes.Select(s => s.Id).Concat(group.Select(s => s.Id)).Distinct().Count());
        var placed = InkSelection.Bounds(first)!.Value;
        Assert.Equal(400, placed.X + placed.Width / 2, 3);
        Assert.Equal(500, placed.Y + placed.Height / 2, 3);
        for (var i = 0; i < group.Length; i++)
            AssertSameExceptPosition(group[i], first[i], placed.X - groupBounds.X, placed.Y - groupBounds.Y);

        // Kopie radieren: Original bleibt dasselbe
        editor.BeginErase(target);
        Assert.True(editor.Erase(new(400, 300, .5f), new(400, 700, .5f), 9));
        editor.EndErase();
        Assert.Equal(group, source.Strokes);

        // Rückgängig: Radieren, dann jeweils die ganze eingefügte Gruppe
        editor.Undo();
        Assert.Equal(8, target.Strokes.Length);
        editor.Undo();
        Assert.Equal(first, target.Strokes);
        editor.Undo();
        Assert.Empty(target.Strokes);
        Assert.Equal(group, source.Strokes);
    }

    [Fact]
    public void Paste_stays_on_the_page_and_shrinks_a_copy_larger_than_the_page()
    {
        var a4 = new NotePage();
        var clipboard = new InkClipboard();
        Assert.Null(clipboard.PlaceOn(a4, 100, 100)); // nichts kopiert
        var wide = Line(20, 300, 700, 320, 6);
        clipboard.Copy([wide]);

        var corner = clipboard.PlaceOn(a4, 0, 0)!.Value; // Mitte wäre oben links: nach innen gerückt
        var b = InkSelection.Bounds(corner)!.Value;
        Assert.Equal((0, 0), (Math.Round(b.X, 3), Math.Round(b.Y, 3)));

        var small = new NotePage { Width = 400, Height = 300 }; // wie eine kleine importierte Bildseite
        Assert.False(clipboard.FitsOn(small));
        // Zu groß: verkleinert eingefügt, Strichbreite schrumpft mit, ganz auf der Seite (Entscheidung 11.12.)
        var shrunk = clipboard.PlaceOn(small, 200, 150)!.Value.Single();
        var s = InkSelection.Bounds([shrunk])!.Value;
        Assert.True(s.X >= 0 && s.Y >= 0 && s.Right <= small.Width && s.Bottom <= small.Height);
        Assert.InRange(s.Width, small.Width * 0.99, small.Width);
        Assert.InRange(shrunk.Width / wide.Width, s.Width / InkSelection.Bounds([wide])!.Value.Width * 0.99, s.Width / InkSelection.Bounds([wide])!.Value.Width * 1.01);
        Assert.Equal(wide.Points.Select(p => p.Pressure), shrunk.Points.Select(p => p.Pressure));
        Assert.True(clipboard.FitsOn(a4));
    }

    [Fact]
    public void Clipboard_is_not_changed_by_later_edits_of_the_original()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        var stroke = Line(100, 100, 300, 100, 4);
        editor.AddStroke(page, stroke);
        var clipboard = new InkClipboard();
        clipboard.Copy(page.Strokes);
        editor.BeginErase(page);
        editor.Erase(new(200, 0, .5f), new(200, 200, .5f), 9);
        editor.EndErase();
        editor.BeginMove(page, [.. page.Strokes.Select(s => s.Id)]);
        editor.Move(100, 100);
        editor.EndMove();

        var pasted = clipboard.PlaceOn(page, 400, 600)!.Value.Single();
        AssertSameExceptPosition(stroke, pasted, pasted.Points[0].X - stroke.Points[0].X, pasted.Points[0].Y - stroke.Points[0].Y);
    }

    // --- Speichern, andere Notizen, importierte Seiten ---

    [Fact]
    public void Moved_and_pasted_strokes_survive_reopening_in_another_note_without_format_change()
    {
        using var t = new TempStore();
        var source = new Note { Title = "Quelle", Pages = { new NotePage() } };
        var sourceEditor = new NoteEditor(source);
        var pens = new[] { Line(100, 100, 200, 120, 3, 0xFF000000, .2f), Line(100, 150, 200, 170, 3, 0x80E5383B, .9f) };
        foreach (var s in pens) sourceEditor.AddStroke(source.Pages[0], s);
        sourceEditor.BeginMove(source.Pages[0], [pens[0].Id]);
        sourceEditor.Move(50, 60);
        sourceEditor.EndMove();
        t.Store.Save(source);
        var clipboard = new InkClipboard();
        clipboard.Copy(source.Pages[0].Strokes);

        // Ziel: importierte PDF-Notiz, Seite 2 ist kleiner als A4
        var target = Importer.ImportAsNote(t.Store, t.Write("Skript.pdf", Pdf()));
        var targetEditor = new NoteEditor(target);
        var pasted = clipboard.PlaceOn(target.Pages[1], 300, 200)!.Value;
        targetEditor.AddStrokes(target.Pages[1], pasted);
        t.Store.Save(target);

        var reopenedSource = new NoteStore(t.Store.Root).Load(source.Id).Pages[0].Strokes;
        var reopenedTarget = new NoteStore(t.Store.Root).Load(target.Id).Pages[1].Strokes;
        Assert.Equal(source.Pages[0].Strokes.Select(Describe), reopenedSource.Select(Describe));
        Assert.Equal(pasted.Select(Describe), reopenedTarget.Select(Describe));
        Assert.Equal(target.Pages[1].Background, new NoteStore(t.Store.Root).Load(target.Id).Pages[1].Background);
        // Nur Stift: Strichdatei bleibt Version 1, wie 0.6.1 bis 0.8.0 sie schreiben
        var inkFile = Path.Combine(t.Store.Root, target.Id.ToString("N"), "ink", target.Pages[1].Id.ToString("N") + ".json");
        Assert.Equal(1, JsonDocument.Parse(File.ReadAllText(inkFile)).RootElement.GetProperty("schema").GetInt32());
    }

    private static string Describe(InkStroke s)
        => $"{s.Id} {s.Kind} {s.Argb:X8} {s.Width} " + string.Join(';', s.Points.Select(p => $"{p.X},{p.Y},{p.Pressure}"));

    [Fact]
    public void Backup_and_restore_keep_moved_and_pasted_strokes()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Gesichert", Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        foreach (var s in FourTools(100)) editor.AddStroke(note.Pages[0], s);
        editor.BeginMove(note.Pages[0], [note.Pages[0].Strokes[3].Id]);
        editor.Move(200, 300);
        editor.EndMove();
        var clipboard = new InkClipboard();
        clipboard.Copy(note.Pages[0].Strokes);
        editor.AddStrokes(note.Pages[0], clipboard.PlaceOn(note.Pages[0], 400, 800)!.Value);
        t.Store.Save(note);
        var backup = Path.Combine(t.Dir, "s.randnotiz");
        BackupWriter.Write(t.Store, new FolderStore(t.Store), backup);

        using var target = new TempStore();
        using (var session = RestoreSession.Open(target.Store, new FolderStore(target.Store), backup)) session.Apply(new Dictionary<Guid, bool>());
        Assert.Equal(note.Pages[0].Strokes.Select(Describe), target.Store.Load(note.Id).Pages[0].Strokes.Select(Describe));
    }

    // --- Textmarker: Blatt, Vorschau, PDF ---

    [Fact]
    public void Moved_and_pasted_highlighters_of_one_colour_never_darken_in_pdf_and_preview()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Markiert", Pages = { new NotePage() } };
        var page = note.Pages[0];
        var editor = new NoteEditor(note);
        var yellowA = InkStroke.Create(Yellow40, 30, [new(100, 100, .5f), new(400, 100, .5f)], InkKind.Highlighter);
        var yellowB = InkStroke.Create(Yellow40, 30, [new(100, 300, .5f), new(400, 300, .5f)], InkKind.Highlighter);
        var green = InkStroke.Create(Green40, 30, [new(500, 100, .5f), new(700, 100, .5f)], InkKind.Highlighter);
        foreach (var s in new[] { yellowA, yellowB, green }) editor.AddStroke(page, s);

        // Gelb B über Gelb A schieben, Grün über Gelb A schieben
        editor.BeginMove(page, [yellowB.Id]);
        editor.Move(100, -200);
        editor.EndMove();
        editor.BeginMove(page, [green.Id]);
        editor.Move(-420, 0);
        editor.EndMove();
        // Gelb A kopieren und quer über sich selbst einfügen (Mitte 250,100), dann die Kopie teilweise radieren
        var clipboard = new InkClipboard();
        clipboard.Copy([page.Strokes[0]]);
        editor.AddStrokes(page, clipboard.PlaceOn(page, 300, 100)!.Value);
        editor.BeginErase(page);
        editor.Erase(new(420, 50, .5f), new(420, 150, .5f), 9);
        editor.EndErase();
        // Eine Kopie weiter unten zum Rückgängigmachen
        editor.AddStrokes(page, clipboard.PlaceOn(page, 250, 600)!.Value);
        editor.Undo();
        t.Store.Save(note);

        var file = Path.Combine(t.Dir, "markiert.pdf");
        PdfExporter.Export(t.Store, note, file);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_DIR") is { } keep) File.Copy(file, Path.Combine(keep, "lasso-textmarker.pdf"), true);
        var exported = Importer.ImportAsNote(t.Store, file);
        using var r = new BackgroundRenderer(t.Store);
        var pdf = r.Render(exported.Id, exported.Pages[0], 1)!;
        var preview = PageThumbnail.Render(r, note.Id, t.Store.Load(note.Id).Pages[0], (int)Math.Round(page.Width));

        (string What, double X, double Y, (int, int, int) Color)[] expected =
        [
            ("verschobenes Gelb allein", 480, 100, (255, 241, 153)),
            ("Gelb, verschobenes Gelb und Kopie bleiben gleich hell", 300, 100, (255, 241, 153)),
            ("Gelb, verschobenes Gelb und Kopie bleiben gleich hell (2)", 380, 100, (255, 241, 153)),
            ("Reste nach Radieren von Kopie und Gelb bleiben gleich hell", 440, 100, (255, 241, 153)),
            ("verschobenes Grün über Gelb mischt sich", 150, 100, (153, 226, 133)),
            ("alter Platz von Gelb B ist leer", 250, 300, (255, 255, 255)),
            ("alter Platz von Grün ist leer", 650, 100, (255, 255, 255)),
            ("rückgängig gemachte Kopie fehlt", 250, 600, (255, 255, 255)),
        ];
        foreach (var (what, x, y, color) in expected)
        {
            Assert.True(Near(color, At(pdf, x / page.Width, y / page.Height)), $"PDF: {what}: {At(pdf, x / page.Width, y / page.Height)}");
            Assert.True(Near(color, At(preview, x / page.Width, y / page.Height)), $"Vorschau: {what}: {At(preview, x / page.Width, y / page.Height)}");
        }
    }

    [Fact]
    public void Lasso_on_a_page_with_objects_and_paper_moves_only_ink()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Gemischt", Pages = { new NotePage() } };
        var page = note.Pages[0];
        var editor = new NoteEditor(note);
        editor.SetPaper(page, new PaperPattern(PaperKind.Grid, 5));
        using (var picture = ImportFile.Open(t.Write("Foto.png", Image(80, 40, SKEncodedImageFormat.Png))))
            editor.AddObjects(page, [PageObject.Create(picture.Store(t.Store, note.Id, [0]).Single().Source, new(100, 100, 300, 150))]);
        var onPicture = Line(150, 150, 350, 200, 4);
        editor.AddStroke(page, onPicture);
        var objects = page.Objects;

        // Lasso um Bild und Strich: nur der Strich
        var chosen = InkSelection.Enclosed(page.Strokes, Box(50, 50, 450, 300));
        Assert.Equal([onPicture], chosen);
        editor.BeginMove(page, [.. chosen.Select(s => s.Id)]);
        editor.Move(0, 400);
        editor.EndMove();
        Assert.Equal(objects, page.Objects);
        Assert.Equal(new PaperPattern(PaperKind.Grid, 5), page.Paper);
        editor.Undo();
        Assert.Same(onPicture, Assert.Single(page.Strokes));
        Assert.Equal(objects, page.Objects);
    }
}

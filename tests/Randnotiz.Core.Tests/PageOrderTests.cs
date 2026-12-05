using System.Text.Json;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Seiten umsortieren und duplizieren (ab 0.10.0): Inhalt, Unabhängigkeit, Undo, Speichern, Sicherung und Export.</summary>
public class PageOrderTests
{
    // Orange statt Blau: Die Bildvorlage ist rechts blau.
    private const uint Green = 0xFF00A000, Orange = 0xFFEE7D23;
    private static readonly (int, int, int) PurpleRgb = (128, 0, 128), GreenRgb = (0, 160, 0), OrangeRgb = (238, 125, 35);

    /// <summary>Notiz mit n leeren Seiten; jede hat eine eigene Breite, daran erkennt man sie wieder.</summary>
    private static (NoteEditor Editor, List<NotePage> Pages) Numbered(int count)
    {
        var note = new Note { Title = "Zahlen", Pages = [.. Enumerable.Range(1, count).Select(i => new NotePage { Width = 100 * i, Height = 500 })] };
        return (new NoteEditor(note), [.. note.Pages]);
    }

    private static string Order(NoteEditor editor) => string.Join(' ', editor.Note.Pages.Select(p => p.Width / 100));

    /// <summary>Gemischte Notiz wie im Auftrag: PDF-Seite, linierte Seite mit allen Werkzeugen, Bildseite,
    /// karierte Seite mit PDF- und Bildobjekt, kleine gepunktete Seite, leere Seite.</summary>
    private static Note Mixed(TempStore t)
    {
        var note = Importer.ImportAsNote(t.Store, t.Write("skript.pdf", Pdf()));
        note.Title = "Gemischt";
        var editor = new NoteEditor(note);
        // Nur die erste PDF-Seite behalten wir als PDF-Seite; die übrigen sind für diesen Test nicht nötig.
        while (note.Pages.Count > 1) note.Pages.RemoveAt(1);
        var lined = NotePage.Blank(new PaperPattern(PaperKind.Lined, LineSpacingMm: 7));
        var picture = Importer.Import(t.Store, note.Id, t.Write("foto.png", Image(300, 400, SKEncodedImageFormat.Png))).Single();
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
        using (var file = ImportFile.Open(t.Write("objekt.pdf", TextPdf("Objekt"))))
        {
            var source = file.Store(t.Store, note.Id, [0]).Single().Source;
            editor.AddObjects(grid, [PageObject.Create(source, new(50, 600, 300, 200))]);
        }
        using (var file = ImportFile.Open(t.Write("bild.png", Image(80, 40, SKEncodedImageFormat.Png))))
        {
            var source = file.Store(t.Store, note.Id, [0]).Single().Source;
            editor.AddObjects(grid, [PageObject.Create(source, new(400, 600, 160, 80))]);
        }
        editor.AddStroke(grid, Line(50, 300, 700, 300));
        t.Store.Save(note);
        return note;
    }

    /// <summary>Alles, was eine Seite ausmacht, ohne Ids.</summary>
    private static string Content(NotePage page) => JsonSerializer.Serialize(new
    {
        page.Width, page.Height, page.Background, page.Paper,
        Objects = page.Objects.Select(o => new { o.Source, o.Bounds }),
        Strokes = page.Strokes.Select(s => new { s.Argb, s.Width, s.Kind, Points = s.Points.Select(p => new[] { p.X, p.Y, p.Pressure }) }),
    });

    // --- Umsortieren ---

    [Fact]
    public void Every_move_button_puts_the_page_where_expected()
    {
        var (ed, pages) = Numbered(5);
        Assert.True(ed.MovePage(pages[2], 0));          // Anfang
        Assert.Equal("3 1 2 4 5", Order(ed));
        Assert.True(ed.MovePage(pages[2], 1));          // Runter
        Assert.Equal("1 3 2 4 5", Order(ed));
        Assert.True(ed.MovePage(pages[2], 4));          // Ende
        Assert.Equal("1 2 4 5 3", Order(ed));
        Assert.True(ed.MovePage(pages[2], 3));          // Hoch
        Assert.Equal("1 2 4 3 5", Order(ed));
        Assert.True(ed.MovePage(pages[0], 1));          // wiederholt mit einer anderen Seite
        Assert.True(ed.MovePage(pages[0], 2));
        Assert.Equal("2 4 1 3 5", Order(ed));
        // Jeder Knopfdruck ist genau ein Rückgängig-Schritt.
        for (var i = 0; i < 6; i++) ed.Undo();
        Assert.Equal("1 2 3 4 5", Order(ed));
        Assert.False(ed.CanUndo);
    }

    [Fact]
    public void Moves_at_the_edge_change_nothing_and_add_no_undo_step()
    {
        var (ed, pages) = Numbered(3);
        var saved = 0;
        ed.Changed += _ => saved++;
        Assert.False(ed.MovePage(pages[0], -1));        // Hoch auf der ersten Seite
        Assert.False(ed.MovePage(pages[0], 0));         // Anfang auf der ersten Seite
        Assert.False(ed.MovePage(pages[2], 3));         // Runter auf der letzten Seite
        Assert.False(ed.MovePage(pages[2], 2));         // Ende auf der letzten Seite
        Assert.Equal("1 2 3", Order(ed));
        Assert.False(ed.CanUndo);
        Assert.Equal(0, saved);

        var (single, only) = Numbered(1);
        Assert.False(single.MovePage(only[0], 0));
        Assert.False(single.MovePage(only[0], 1));
        Assert.False(single.CanUndo);
    }

    [Fact]
    public void Moving_keeps_every_page_whole()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var before = note.Pages.Select(p => (p.Id, Content(p))).ToList();
        var ed = new NoteEditor(note);
        ed.MovePage(note.Pages[0], 5);
        ed.MovePage(note.Pages[3], 0);
        ed.MovePage(note.Pages[2], 3);
        Assert.Equal(before.OrderBy(b => b.Id), note.Pages.Select(p => (p.Id, Content(p))).OrderBy(b => b.Id));
    }

    [Fact]
    public void Undoing_a_move_keeps_pages_added_later_in_place()
    {
        var (ed, pages) = Numbered(3);
        ed.MovePage(pages[2], 0);                       // 3 1 2
        ed.InsertPages(3, [new NotePage { Width = 900, Height = 500 }]); // Leere Seite ist kein Undo-Schritt
        Assert.Equal("3 1 2 9", Order(ed));
        Assert.Same(pages[2], ed.Undo());
        Assert.Equal("1 2 3 9", Order(ed));
    }

    [Fact]
    public void Undo_after_moves_still_changes_the_right_page()
    {
        var (ed, pages) = Numbered(3);
        ed.AddStroke(pages[0], Line(10, 10, 50, 50));
        ed.MovePage(pages[0], 2);
        ed.AddStroke(pages[1], Line(10, 10, 50, 50));
        ed.MovePage(pages[1], 2);
        Assert.Equal("3 1 2", Order(ed));
        Assert.Same(pages[1], ed.Undo());               // Umsortieren
        Assert.Equal("2 3 1", Order(ed));
        Assert.Same(pages[1], ed.Undo());               // Strich auf Seite 2, die jetzt vorn steht
        Assert.Empty(pages[1].Strokes);
        Assert.Single(pages[0].Strokes);
        ed.Undo();
        Assert.Same(pages[0], ed.Undo());
        Assert.Empty(pages[0].Strokes);
        Assert.Equal("1 2 3", Order(ed));
    }

    [Fact]
    public void Moving_finishes_an_open_gesture_first()
    {
        var (ed, pages) = Numbered(2);
        ed.AddStroke(pages[0], Line(0, 50, 90, 50));
        ed.BeginErase(pages[0]);
        Assert.True(ed.Erase(new(40, 0, 0), new(40, 100, 0), 5));
        ed.MovePage(pages[0], 1);                       // ohne EndErase
        Assert.Equal(2, pages[0].Strokes.Length);
        ed.Undo();                                      // Umsortieren
        Assert.Equal("1 2", Order(ed));
        ed.Undo();                                      // Radieren
        Assert.Single(pages[0].Strokes);
    }

    // --- Duplizieren ---

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Duplicate_puts_a_complete_copy_right_behind(int index)
    {
        var (ed, pages) = Numbered(5);
        ed.AddStroke(pages[index], Line(10, 10, 80, 80));
        var copy = ed.DuplicatePage(pages[index]);
        Assert.Equal(6, ed.Note.Pages.Count);
        Assert.Same(copy, ed.Note.Pages[index + 1]);
        Assert.Same(pages[index], ed.Note.Pages[index]);
        Assert.Equal(Content(pages[index]), Content(copy));
    }

    [Fact]
    public void Copies_of_a_mixed_note_keep_everything_but_share_no_ids()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var ed = new NoteEditor(note);
        foreach (var original in note.Pages.ToList())
        {
            var copy = ed.DuplicatePage(original);
            Assert.Equal(Content(original), Content(copy));
            Assert.NotEqual(original.Id, copy.Id);
            Assert.Empty(original.Strokes.Select(s => s.Id).Intersect(copy.Strokes.Select(s => s.Id)));
            Assert.Empty(original.Objects.Select(o => o.Id).Intersect(copy.Objects.Select(o => o.Id)));
        }
        Assert.Equal(12, note.Pages.Count);
        Assert.Equal(note.Pages.Count, note.Pages.Select(p => p.Id).Distinct().Count());
        for (var i = 0; i < 12; i += 2) Assert.Equal(Content(note.Pages[i]), Content(note.Pages[i + 1]));
    }

    [Fact]
    public void Duplicating_again_and_again_keeps_each_copy_behind_its_original()
    {
        var (ed, pages) = Numbered(3);
        var first = ed.DuplicatePage(pages[1]);
        var second = ed.DuplicatePage(pages[1]);
        var ofCopy = ed.DuplicatePage(second);
        Assert.Equal([pages[0], pages[1], second, ofCopy, first, pages[2]], ed.Note.Pages);
        Assert.Same(second, ed.Undo());
        Assert.Same(pages[1], ed.Undo());
        Assert.Same(pages[1], ed.Undo());
        Assert.Equal(pages, ed.Note.Pages);
    }

    [Fact]
    public void Original_and_copy_can_be_edited_independently()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var ed = new NoteEditor(note);
        var lined = note.Pages[1];
        var grid = note.Pages[3];
        var linedCopy = ed.DuplicatePage(lined);
        var gridCopy = ed.DuplicatePage(grid);
        var linedBefore = Content(lined);
        var gridCopyBefore = Content(gridCopy);

        // Kopie bearbeiten: schreiben, radieren, Lasso verschieben, Papier ändern
        ed.AddStroke(linedCopy, Line(100, 700, 600, 700, argb: Green));
        ed.BeginErase(linedCopy);
        ed.Erase(new(350, 0, 0), new(350, 1000, 0), 20);
        ed.EndErase();
        ed.BeginMove(linedCopy, [linedCopy.Strokes[0].Id]);
        ed.Move(30, 40);
        ed.EndMove();
        ed.SetPaper(linedCopy, linedCopy.Paper.WithSpacing(10) with { Kind = PaperKind.Grid });
        Assert.Equal(linedBefore, Content(lined));

        // Original bearbeiten: Objekte verschieben, skalieren, löschen
        ed.SetObjectBounds(grid, grid.Objects[0].Id, new(10, 10, 150, 100));
        ed.SetObjectBounds(grid, grid.Objects[1].Id, new(400, 700, 320, 160));
        ed.RemoveObject(grid, grid.Objects[0].Id);
        ed.SetPaper(grid, grid.Paper.WithSpacing(9));
        ed.AddStroke(grid, Line(50, 900, 700, 900, argb: Orange));
        Assert.Equal(gridCopyBefore, Content(gridCopy));
        Assert.Equal(2, gridCopy.Objects.Length);

        // Undo betrifft jeweils nur die Seite, auf der geändert wurde.
        while (ed.CanUndo) ed.Undo();
        Assert.Equal(6, note.Pages.Count);
        Assert.Equal(linedBefore, Content(lined));
    }

    [Fact]
    public void Undoing_a_duplicate_removes_only_the_copy()
    {
        var (ed, pages) = Numbered(3);
        ed.AddStroke(pages[1], Line(10, 10, 80, 80));
        var copy = ed.DuplicatePage(pages[1]);
        var changed = new List<NotePage?>();
        ed.Changed += changed.Add;
        Assert.Same(pages[1], ed.Undo());
        Assert.Equal(pages, ed.Note.Pages);
        Assert.Single(pages[1].Strokes);
        Assert.DoesNotContain(copy, ed.Note.Pages);
        Assert.Equal([null], changed);
    }

    [Fact]
    public void Mixed_sequence_of_duplicate_edit_move_and_undo_stays_on_the_right_pages()
    {
        var (ed, pages) = Numbered(4);
        ed.AddStroke(pages[1], Line(10, 10, 80, 80));               // 1
        var copy = ed.DuplicatePage(pages[1]);                      // 2: 1 2 2' 3 4
        ed.AddStroke(copy, Line(10, 200, 80, 200, argb: Green));    // 3
        ed.MovePage(copy, 0);                                       // 4: 2' 1 2 3 4
        ed.AddStroke(pages[1], Line(10, 300, 80, 300, argb: Orange)); // 5
        ed.MovePage(pages[3], 1);                                   // 6: 2' 4 1 2 3
        var copyOfCopy = ed.DuplicatePage(copy);                    // 7: 2' 2'' 4 1 2 3
        ed.AddStroke(pages[0], Line(10, 400, 80, 400));             // 8
        Assert.Equal([copy, copyOfCopy, pages[3], pages[0], pages[1], pages[2]], ed.Note.Pages);
        Assert.Equal(2, copyOfCopy.Strokes.Length);

        Assert.Same(pages[0], ed.Undo());                           // 8
        Assert.Empty(pages[0].Strokes);
        Assert.Same(copy, ed.Undo());                               // 7
        Assert.Equal([copy, pages[3], pages[0], pages[1], pages[2]], ed.Note.Pages);
        Assert.Same(pages[3], ed.Undo());                           // 6
        Assert.Same(pages[1], ed.Undo());                           // 5
        Assert.Single(pages[1].Strokes);
        Assert.Equal(2, copy.Strokes.Length);
        Assert.Same(copy, ed.Undo());                               // 4
        Assert.Equal([pages[0], pages[1], copy, pages[2], pages[3]], ed.Note.Pages);
        Assert.Same(copy, ed.Undo());                               // 3
        Assert.Single(copy.Strokes);
        Assert.Same(pages[1], ed.Undo());                           // 2
        Assert.Equal(pages, ed.Note.Pages);
        Assert.Single(pages[1].Strokes);
        ed.Undo();                                                  // 1
        Assert.False(ed.CanUndo);
        Assert.All(pages, p => Assert.Empty(p.Strokes));
    }

    [Fact]
    public void Duplicating_finishes_an_open_move_first()
    {
        var (ed, pages) = Numbered(2);
        ed.AddStroke(pages[0], Line(10, 50, 60, 50));
        ed.BeginMove(pages[0], [pages[0].Strokes[0].Id]);
        ed.Move(0, 100);
        var copy = ed.DuplicatePage(pages[0]);          // ohne EndMove
        Assert.Equal(150, copy.Strokes[0].Points[0].Y, 3);
        ed.Undo();                                      // Duplizieren
        ed.Undo();                                      // Verschieben
        Assert.Equal(50, pages[0].Strokes[0].Points[0].Y, 3);
    }

    // --- Speichern ---

    [Fact]
    public async Task Order_and_copies_survive_saving_and_reopening()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        var copy = ed.DuplicatePage(note.Pages[3]);
        ed.MovePage(copy, 0);
        ed.MovePage(note.Pages[1], 6);
        ed.DuplicatePage(note.Pages[2]);
        await saver.SaveAsync();
        Assert.False(saver.IsDirty);

        var loaded = new NoteStore(t.Store.Root).Load(note.Id); // wie nach einem Neustart
        Assert.Equal(note.Pages.Select(p => p.Id), loaded.Pages.Select(p => p.Id));
        Assert.Equal(note.Pages.Select(Content), loaded.Pages.Select(Content));
    }

    [Fact]
    public async Task Notes_without_paper_or_objects_keep_file_version_1()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Alt", Pages = { new NotePage() } };
        var ed = new NoteEditor(note);
        ed.AddStroke(note.Pages[0], Line(10, 10, 90, 90));
        t.Store.Save(note);
        var saver = new AutoSaver(t.Store, ed);
        ed.MovePage(ed.DuplicatePage(note.Pages[0]), 0);
        await saver.SaveAsync();
        var dir = Path.Combine(t.Store.Root, note.Id.ToString("N"));
        Assert.Equal(1, JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "note.json"))).RootElement.GetProperty("schema").GetInt32());
        foreach (var page in note.Pages)
            Assert.Equal(1, JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "ink", page.Id.ToString("N") + ".json"))).RootElement.GetProperty("schema").GetInt32());
    }

    [Fact]
    public async Task A_failed_save_never_leaves_half_a_copy()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var dir = Path.Combine(t.Store.Root, note.Id.ToString("N"));
        var noteBefore = File.ReadAllBytes(Path.Combine(dir, "note.json"));
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        var copy = ed.DuplicatePage(note.Pages[1]);
        ed.MovePage(copy, 0);

        // note.json lässt sich nicht schreiben: Die Strichdatei der Kopie darf entstehen, note.json bleibt wie vorher.
        var blocker = Directory.CreateDirectory(Path.Combine(dir, "note.json.tmp"));
        await Assert.ThrowsAnyAsync<Exception>(saver.SaveAsync);
        Assert.Equal(noteBefore, File.ReadAllBytes(Path.Combine(dir, "note.json")));
        Assert.Equal(6, t.Store.Load(note.Id).Pages.Count);
        Assert.True(saver.IsDirty);

        // Beim nächsten Versuch kommt alles vollständig an.
        blocker.Delete();
        await saver.SaveAsync();
        var loaded = t.Store.Load(note.Id);
        Assert.Equal(note.Pages.Select(p => p.Id), loaded.Pages.Select(p => p.Id));
        Assert.Equal(Content(note.Pages[2]), Content(loaded.Pages[0]));
    }

    [Fact]
    public async Task A_failed_ink_write_keeps_the_old_note_readable()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var dir = Path.Combine(t.Store.Root, note.Id.ToString("N"));
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        var copy = ed.DuplicatePage(note.Pages[3]);
        var blocker = Directory.CreateDirectory(Path.Combine(dir, "ink", copy.Id.ToString("N") + ".json.tmp"));
        await Assert.ThrowsAnyAsync<Exception>(saver.SaveAsync);
        Assert.Equal(6, t.Store.Load(note.Id).Pages.Count);
        blocker.Delete();
        await saver.SaveAsync();
        Assert.Equal(Content(copy), Content(t.Store.Load(note.Id).Pages[4]));
    }

    [Fact]
    public async Task Undone_duplicate_is_gone_after_reopening()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var ids = note.Pages.Select(p => p.Id).ToList();
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        ed.DuplicatePage(note.Pages[0]);
        await saver.SaveAsync();
        ed.Undo();
        await saver.SaveAsync();
        Assert.Equal(ids, t.Store.Load(note.Id).Pages.Select(p => p.Id));
    }

    [Fact]
    public void Backup_and_restore_keep_order_and_copies()
    {
        using var t = new TempStore();
        var note = Mixed(t);
        var ed = new NoteEditor(note);
        var copy = ed.DuplicatePage(note.Pages[0]);
        ed.AddStroke(copy, Line(200, 800, 700, 800, argb: Green));
        ed.MovePage(copy, 6);
        ed.DuplicatePage(note.Pages[3]);
        t.Store.Save(note);
        var expected = note.Pages.Select(p => (p.Id, Content(p))).ToList();
        var backup = Path.Combine(t.Dir, "sicherung.randnotiz");
        BackupWriter.Write(t.Store, new FolderStore(t.Store), backup);

        using var target = new TempStore();
        using (var session = RestoreSession.Open(target.Store, new FolderStore(target.Store), backup))
            session.Apply(new Dictionary<Guid, bool>());
        var restored = target.Store.Load(note.Id);
        Assert.Equal(expected, restored.Pages.Select(p => (p.Id, Content(p))));
    }

    // --- Export ---

    /// <summary>PDF-Seite, Bildseite und karierte Seite mit Objekten, je mit Kopie; Original und Kopie bekommen danach
    /// verschiedene Striche. Dazu eine umsortierte Seite. So fällt auf, wenn Original und Kopie in der PDF etwas teilen.</summary>
    private static Note ForExport(TempStore t)
    {
        var note = Mixed(t);
        var ed = new NoteEditor(note);
        foreach (var index in new[] { 3, 2, 0 })
        {
            var original = note.Pages[index];
            var copy = ed.DuplicatePage(original);
            ed.AddStroke(original, Line((float)original.Width * .3f, (float)original.Height * .7f, (float)original.Width * .9f, (float)original.Height * .7f, argb: Orange));
            ed.AddStroke(copy, Line((float)copy.Width * .3f, (float)copy.Height * .3f, (float)copy.Width * .9f, (float)copy.Height * .3f, argb: Green));
        }
        ed.MovePage(note.Pages[^2], 0); // die kleine gepunktete Seite nach vorn
        t.Store.Save(note);
        return note;
    }

    /// <summary>Prüft Seitengrößen und je Original/Kopie die eigenen Striche, Vorlage und Objekte.</summary>
    private static void AssertExported(TempStore t, Note note, string pdf, int firstPage = 0)
    {
        var exported = Importer.ImportAsNote(t.Store, pdf);
        var pages = exported.Pages.Skip(firstPage).Take(note.Pages.Count).ToList();
        Assert.Equal(note.Pages.Select(p => (Math.Round(p.Width), Math.Round(p.Height))), pages.Select(p => (Math.Round(p.Width), Math.Round(p.Height))));
        using var r = new BackgroundRenderer(t.Store);
        for (var i = 0; i < note.Pages.Count; i++)
        {
            var model = note.Pages[i];
            var img = r.Render(exported.Id, pages[i], 1)!;
            var hasOrange = model.Strokes.Any(s => s.Argb == Orange);
            var hasGreen = model.Strokes.Any(s => s.Argb == Green);
            Assert.True(Near(OrangeRgb, At(img, .6, .7)) == hasOrange, $"Oranger Strich auf Seite {i + 1}");
            Assert.True(Near(GreenRgb, At(img, .6, .3)) == hasGreen, $"Grüner Strich auf Seite {i + 1}");
            if (model.Background is { Kind: BackgroundKind.Pdf })
            {
                Assert.True(Near((255, 0, 0), At(img, .02, .02)), $"PDF-Vorlage auf Seite {i + 1}");
                Assert.True(Near(PurpleRgb, At(img, (200 + 450) / model.Width, 560 / model.Height)), $"Strich der Vorlage auf Seite {i + 1}");
            }
            if (model.Background is { Kind: BackgroundKind.Image })
                Assert.True(Near((255, 0, 0), At(img, .1, .9)) && Near((0, 0, 255), At(img, .9, .9)), $"Bildvorlage auf Seite {i + 1}");
            if (model.Objects.Length == 2)
                Assert.True(Near((0, 0, 255), At(img, 540 / model.Width, 640 / model.Height)), $"Bildobjekt auf Seite {i + 1}");
        }
    }

    [Fact]
    public void Single_export_has_the_new_order_and_complete_copies()
    {
        using var t = new TempStore();
        var note = ForExport(t);
        Assert.Equal(9, note.Pages.Count);
        foreach (var withPaper in new[] { true, false })
        {
            var file = Path.Combine(t.Dir, $"einzeln-{withPaper}.pdf");
            PdfExporter.Export(t.Store, note, file, withPaper);
            if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_DIR") is { } keep) File.Copy(file, Path.Combine(keep, Path.GetFileName(file)), true);
            AssertExported(t, note, file);
        }
    }

    [Fact]
    public void Both_multi_note_exports_have_the_new_order_and_complete_copies()
    {
        using var t = new TempStore();
        var note = ForExport(t);
        var other = new Note { Title = "Davor", Pages = { new NotePage { Width = 300, Height = 300 } } };
        t.Store.Save(other);
        var summaries = t.Store.List();
        var mine = summaries.Single(s => s.Id == note.Id);
        var before = summaries.Single(s => s.Id == other.Id);
        var folder = Directory.CreateDirectory(Path.Combine(t.Dir, "Ziel")).FullName;
        foreach (var withPaper in new[] { true, false })
        {
            var together = Path.Combine(folder, $"gemeinsam-{withPaper}.pdf");
            Assert.Equal([together], NoteExport.Together(t.Store, [before, mine], together, true, default, withPaper).Created);
            AssertExported(t, note, together, firstPage: 1);

            var separate = Directory.CreateDirectory(Path.Combine(folder, withPaper.ToString())).FullName;
            var targets = NoteExport.Plan([mine, before], separate, true);
            var result = NoteExport.Separately(t.Store, targets, _ => { }, default, withPaper);
            Assert.Equal(2, result.Created.Count);
            AssertExported(t, note, result.Created[0]);
            if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_DIR") is { } keep)
            {
                File.Copy(together, Path.Combine(keep, Path.GetFileName(together)), true);
                File.Copy(result.Created[0], Path.Combine(keep, $"je-notiz-{withPaper}.pdf"), true);
            }
        }
    }
}

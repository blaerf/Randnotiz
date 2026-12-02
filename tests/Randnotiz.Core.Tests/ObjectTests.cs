using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Platzierte Bilder und PDF-Seiten: bearbeiten, speichern, importieren, exportieren.</summary>
public class ObjectTests
{
    private static readonly PageBackground AnySource = new(BackgroundKind.Image, "x.png", 0);

    private static (NoteEditor, NotePage, PageObject First, PageObject Second) WithTwoObjects()
    {
        var page = new NotePage();
        var editor = new NoteEditor(new Note { Pages = { page } });
        var first = PageObject.Create(AnySource, new(100, 100, 200, 100));
        var second = PageObject.Create(AnySource, new(400, 400, 100, 100));
        editor.AddStroke(page, Line(0, 0, 300, 300));
        editor.AddObjects(page, [first, second]);
        return (editor, page, first, second);
    }

    [Fact]
    public void Changing_one_object_leaves_strokes_and_other_objects_alone()
    {
        var (editor, page, first, second) = WithTwoObjects();
        var strokes = page.Strokes;

        editor.SetObjectBounds(page, first.Id, new(0, 0, 400, 200));
        Assert.Equal(new(0, 0, 400, 200), page.Objects[0].Bounds);
        Assert.Same(second, page.Objects[1]);
        Assert.Equal(strokes, page.Strokes);

        editor.RemoveObject(page, first.Id);
        Assert.Same(second, Assert.Single(page.Objects));
        Assert.Equal(strokes, page.Strokes);
    }

    [Fact]
    public void Object_changes_can_be_undone_one_by_one_between_strokes()
    {
        var (editor, page, first, second) = WithTwoObjects();
        editor.SetObjectBounds(page, first.Id, new(0, 0, 400, 200));
        editor.AddStroke(page, Line(5, 5, 50, 50));
        editor.RemoveObject(page, second.Id);

        editor.Undo();
        Assert.Equal([first.Id, second.Id], page.Objects.Select(o => o.Id));
        Assert.Equal(2, page.Strokes.Length);
        editor.Undo();
        Assert.Single(page.Strokes);
        Assert.Equal(400, page.Objects[0].Bounds.Width);
        editor.Undo();
        Assert.Equal(first.Bounds, page.Objects[0].Bounds);
        editor.Undo();
        Assert.Empty(page.Objects);
        Assert.Single(page.Strokes);
    }

    [Fact]
    public void Unchanged_bounds_add_no_undo_step()
    {
        var (editor, page, first, _) = WithTwoObjects();
        editor.SetObjectBounds(page, first.Id, first.Bounds);
        editor.Undo();
        Assert.Empty(page.Objects);
    }

    [Fact]
    public void Undo_after_erasing_keeps_objects()
    {
        var (editor, page, first, _) = WithTwoObjects();
        editor.SetObjectBounds(page, first.Id, new(0, 0, 400, 200));
        editor.BeginErase(page);
        editor.Erase(new(0, 0, 0), new(300, 300, 0), 10);
        editor.EndErase();
        Assert.Empty(page.Strokes);
        editor.Undo();
        Assert.Single(page.Strokes);
        Assert.Equal(400, page.Objects[0].Bounds.Width);
    }

    [Theory]
    [InlineData(ObjectCorner.TopLeft, -50, -25)]
    [InlineData(ObjectCorner.TopRight, 50, -25)]
    [InlineData(ObjectCorner.BottomLeft, -50, 25)]
    [InlineData(ObjectCorner.BottomRight, 50, 25)]
    public void Resizing_keeps_aspect_and_opposite_corner(ObjectCorner corner, double dx, double dy)
    {
        var start = new ObjectBounds(300, 300, 200, 100);
        var result = ObjectGeometry.Resize(start, corner, dx, dy, new NotePage());
        Assert.Equal(250, result.Width, 6);
        Assert.Equal(125, result.Height, 6);
        var left = corner is ObjectCorner.TopLeft or ObjectCorner.BottomLeft;
        var top = corner is ObjectCorner.TopLeft or ObjectCorner.TopRight;
        Assert.Equal(left ? start.Right : start.X, left ? result.Right : result.X, 6);
        Assert.Equal(top ? start.Bottom : start.Y, top ? result.Bottom : result.Y, 6);
    }

    [Fact]
    public void Objects_stay_on_the_page_and_stay_graspable()
    {
        var page = new NotePage();
        var start = new ObjectBounds(300, 300, 200, 100);
        Assert.Equal(new(0, page.Height - 100, 200, 100), ObjectGeometry.Move(start, -9999, 9999, page));
        var largest = ObjectGeometry.Resize(start, ObjectCorner.BottomRight, 9999, 9999, page);
        Assert.Equal(page.Width, largest.Right, 6);
        Assert.Equal(2, largest.Width / largest.Height, 6);
        var smallest = ObjectGeometry.Resize(start, ObjectCorner.BottomRight, -9999, -9999, page);
        Assert.Equal(ObjectGeometry.MinSide, smallest.Width, 6);
    }

    [Fact]
    public void Handles_are_found_even_on_full_page_and_tiny_objects()
    {
        var page = new NotePage();
        var full = new ObjectBounds(0, 0, page.Width, page.Height);
        Assert.Equal(ObjectCorner.BottomRight, ObjectGeometry.FindHandle(full, page.Width - 5, page.Height - 5, 14, 26, page));
        Assert.Null(ObjectGeometry.FindHandle(full, 400, 400, 14, 26, page));
        var tiny = new ObjectBounds(300, 300, 40, 40);
        Assert.Null(ObjectGeometry.FindHandle(tiny, 320, 320, 14, 26, page));
        Assert.Equal(ObjectCorner.TopLeft, ObjectGeometry.FindHandle(tiny, 298, 298, 14, 26, page));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(100)]
    public void New_objects_do_not_overlap_and_keep_their_aspect(int count)
    {
        var page = new NotePage();
        var sizes = Enumerable.Range(0, count).Select(i => (100.0, i % 2 == 0 ? 141.0 : 60.0)).ToList();
        var placed = ObjectGeometry.Arrange(sizes, new(0, 0, page.Width, page.Height));
        for (var i = 0; i < count; i++)
        {
            var a = placed[i];
            Assert.True(a.X >= 0 && a.Y >= 0 && a.Right <= page.Width && a.Bottom <= page.Height);
            Assert.Equal(sizes[i].Item1 / sizes[i].Item2, a.Width / a.Height, 6);
            Assert.DoesNotContain(placed.Skip(i + 1), b => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom);
        }
    }

    [Fact]
    public void Selected_pdf_pages_become_separate_objects_in_one_undo_step()
    {
        using var t = new TempStore();
        var note = NewNote();
        t.Store.Save(note);
        using var file = ImportFile.Open(t.Write("a.pdf", Pdf()));
        Assert.Equal(4, file.PageSizes.Count);
        Assert.True(Near((0, 255, 0), At(file.RenderPreview(1, 100, 100), .95, .02)));

        var objects = Place(t.Store, note, file, [1, 3]);
        new NoteEditor(note).AddObjects(note.Pages[0], objects);
        Assert.Equal([1, 3], note.Pages[0].Objects.Select(o => o.Source.PageIndex));
        Assert.Equal(1.5, objects[0].Bounds.Width / objects[0].Bounds.Height, 2);
    }

    [Fact]
    public async Task Autosave_keeps_objects_and_does_not_touch_ink()
    {
        using var t = new TempStore();
        var note = NewNote();
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        editor.AddStroke(page, Line(0, 0, 100, 100));
        t.Store.Save(note);
        var inkFile = Directory.GetFiles(Path.Combine(t.Store.Root, note.Id.ToString("N"), "ink")).Single();
        var inkBefore = File.ReadAllBytes(inkFile);

        var saver = new AutoSaver(t.Store, editor);
        using var file = ImportFile.Open(t.Write("a.pdf", Pdf()));
        editor.AddObjects(page, Place(t.Store, note, file, [0, 2]));
        editor.SetObjectBounds(page, page.Objects[1].Id, new(12.5, 34.25, 100, 200));
        await saver.SaveAsync();

        var again = new NoteStore(t.Store.Root).Load(note.Id).Pages[0];
        Assert.Equal(page.Objects.ToArray(), again.Objects.ToArray());
        Assert.Equal(inkBefore, File.ReadAllBytes(inkFile));

        // Werden alle Objekte gelöscht, kann auch eine ältere Version die Notiz wieder lesen.
        foreach (var o in page.Objects) editor.RemoveObject(page, o.Id);
        await saver.SaveAsync();
        Assert.Contains("\"schema\":1", NoteJson(t, note));
    }

    /// <summary>Wörtlich so hat Version 0.2.1 gespeichert.</summary>
    [Fact]
    public void Notes_from_0_2_1_stay_readable()
    {
        using var t = new TempStore();
        var id = Guid.NewGuid();
        var page = Guid.NewGuid();
        var dir = Path.Combine(t.Store.Root, id.ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "ink"));
        File.WriteAllText(Path.Combine(dir, "note.json"), $$"""
            {"schema":1,"id":"{{id}}","title":"Alt","created":"2026-12-02T19:00:00+01:00","modified":"2026-12-02T19:00:00+01:00","pages":[{"id":"{{page}}","width":793.7,"height":1122.5,"background":null}]}
            """);
        File.WriteAllText(Path.Combine(dir, "ink", page.ToString("N") + ".json"),
            $$"""{"schema":1,"strokes":[{"id":"{{Guid.NewGuid()}}","argb":4278190080,"width":2,"points":[1,2,0.5,3,4,0.5]}]}""");

        var note = t.Store.Load(id);
        Assert.Empty(note.Pages[0].Objects);
        Assert.Equal(2, Assert.Single(note.Pages[0].Strokes).Points.Length);
        t.Store.Save(note);
        Assert.Contains("\"schema\":1", NoteJson(t, note));
        Assert.DoesNotContain("objects", NoteJson(t, note));
    }

    [Fact]
    public void Missing_object_file_is_an_error_and_not_an_empty_page()
    {
        using var t = new TempStore();
        var note = NewNote();
        using var file = ImportFile.Open(t.Write("a.pdf", Pdf()));
        new NoteEditor(note).AddObjects(note.Pages[0], Place(t.Store, note, file, [0]));
        t.Store.Save(note);
        Assert.Contains("\"schema\":2", NoteJson(t, note));
        File.Delete(t.Store.AssetPath(note.Id, note.Pages[0].Objects[0].Source.Asset));
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
    }

    /// <summary>Vorschau und Export müssen auf jeder Art Blatt dieselben Farben zeigen.</summary>
    [Fact]
    public void Export_matches_the_page_for_every_source_and_page_kind()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("blatt.pdf", Pdf())); // gedreht, beschnitten, mit Anmerkung
        var editor = new NoteEditor(note);
        editor.InsertPages(0, [new NotePage()]);
        editor.InsertPages(0, Importer.Import(t.Store, note.Id, t.Write("blatt.jpg", Image(400, 300, SKEncodedImageFormat.Jpeg))));
        using var pdf = ImportFile.Open(t.Write("objekte.pdf", Pdf()));
        using var jpg = ImportFile.Open(t.Write("o.jpg", Image(400, 200, SKEncodedImageFormat.Jpeg)));
        using var png = ImportFile.Open(t.Write("o.png", TransparentPng()));
        foreach (var page in note.Pages)
        {
            List<ImportedPage> sources = [.. pdf.Store(t.Store, note.Id, [0, 1, 2, 3]), .. jpg.Store(t.Store, note.Id, [0]), .. png.Store(t.Store, note.Id, [0])];
            var bounds = ObjectGeometry.Arrange([.. sources.Select(s => (s.Width, s.Height))], new(0, 0, page.Width, page.Height));
            editor.AddObjects(page, [.. sources.Select((s, i) => PageObject.Create(s.Source, bounds[i]))]);
            // Ein Strich quer über die Objekte muss oben liegen.
            editor.AddStroke(page, Line((float)page.Width * .05f, (float)page.Height * .25f, (float)page.Width * .95f, (float)page.Height * .25f));
        }

        var file = Path.Combine(t.Dir, "export.pdf");
        PdfExporter.Export(t.Store, note, file);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_OBJECTS") is { } keep) File.Copy(file, keep, true);

        var exported = Importer.ImportAsNote(t.Store, file);
        using var renderer = new BackgroundRenderer(t.Store);
        const int width = 600;
        for (var i = 0; i < note.Pages.Count; i++)
        {
            var onPage = PageThumbnail.Render(renderer, note.Id, note.Pages[i], width);
            var inExport = PageThumbnail.Render(renderer, exported.Id, exported.Pages[i], width);
            Assert.True(Near((128, 0, 128), At(inExport, .5, .25)), $"Strich liegt nicht oben auf Seite {i + 1}");
            var different = 0;
            for (var y = 0; y < onPage.Height; y++)
                for (var x = 0; x < width; x++)
                {
                    double u = (x + .5) / width, v = (y + .5) / onPage.Height;
                    if (!Near(At(onPage, u, v), At(inExport, u, v))) different++;
                }
            // Nur Kanten dürfen durch Kantenglättung abweichen.
            Assert.True(different < width * onPage.Height * 0.02, $"Seite {i + 1}: {different} abweichende Pixel");
        }
    }

    private static Note NewNote() => new() { Title = "x", Pages = { new NotePage() } };

    private static string NoteJson(TempStore t, Note note) => File.ReadAllText(Path.Combine(t.Store.Root, note.Id.ToString("N"), "note.json"));

    private static List<PageObject> Place(NoteStore store, Note note, ImportFile file, int[] pages)
    {
        var page = note.Pages[0];
        var sources = file.Store(store, note.Id, pages);
        var bounds = ObjectGeometry.Arrange([.. sources.Select(s => (s.Width, s.Height))], new(0, 0, page.Width, page.Height));
        return [.. sources.Select((s, i) => PageObject.Create(s.Source, bounds[i]))];
    }

    private static byte[] TransparentPng()
    {
        using var bitmap = new SKBitmap(100, 100);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawRect(20, 20, 60, 60, new SKPaint { Color = SKColors.Green });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

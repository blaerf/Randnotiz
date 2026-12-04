using System.Text;
using System.Text.Json;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Bleistift, Füller und Textmarker (ab 0.7.0): Speichern, Kompatibilität, Darstellung im Export.</summary>
public class ToolTests
{
    private const uint Yellow40 = 0x66FFDD00; // Textmarker-Startwert: Gelb mit 40 % Deckkraft
    private const uint Green40 = 0x6600CC66;

    private static InkStroke Line(InkKind kind, float x0, float y0, float x1, float y1, float width, uint argb, float pressure = 0.5f)
        => TestFiles.Line(x0, y0, x1, y1, width, argb, pressure) with { Kind = kind };

    private static string InkFile(NoteStore store, Note note, int page)
        => Path.Combine(store.Root, note.Id.ToString("N"), "ink", note.Pages[page].Id.ToString("N") + ".json");

    private static int SchemaOf(string json) => JsonDocument.Parse(json).RootElement.GetProperty("schema").GetInt32();

    // --- Speichern ---

    [Fact]
    public void Every_property_of_new_strokes_survives_reopening()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Werkzeuge", Pages = { new NotePage(), new NotePage() } };
        var editor = new NoteEditor(note);
        InkStroke[] strokes =
        [
            Line(InkKind.Pencil, 10, 10, 200, 40, 1.1f, 0xBF000000, .2f),
            Line(InkKind.Fountain, 10, 50, 200, 90, 3.8f, 0xFF0B47D9, .9f),
            Line(InkKind.Highlighter, 10, 100, 200, 100, 18.9f, Yellow40),
            Line(InkKind.Pen, 10, 120, 200, 160, 1.9f, 0x80E5383B, .7f),
        ];
        foreach (var s in strokes) editor.AddStroke(note.Pages[0], s);
        editor.AddStroke(note.Pages[1], TestFiles.Line(0, 0, 50, 50));
        t.Store.Save(note);

        var loaded = new NoteStore(t.Store.Root).Load(note.Id);
        Assert.Equal(strokes.Length, loaded.Pages[0].Strokes.Length);
        foreach (var (before, after) in strokes.Zip(loaded.Pages[0].Strokes))
        {
            Assert.Equal((before.Id, before.Kind, before.Argb, before.Width), (after.Id, after.Kind, after.Argb, after.Width));
            Assert.Equal(before.Points.ToArray(), after.Points.ToArray());
        }
        Assert.Equal(2, SchemaOf(File.ReadAllText(InkFile(t.Store, note, 0))));
        // Eine Seite nur mit dem Stift bleibt im alten Format, das 0.6.1 noch lesen kann.
        Assert.Equal(1, SchemaOf(File.ReadAllText(InkFile(t.Store, note, 1))));
        Assert.DoesNotContain("kind", File.ReadAllText(InkFile(t.Store, note, 1)));
    }

    [Fact]
    public void Ink_file_from_0_6_1_loads_as_pen_and_is_written_back_byte_for_byte()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Alt", Pages = { new NotePage() } };
        t.Store.Save(note);
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        // Genau so schreibt 0.6.1 eine Strichdatei.
        var old = $$"""{"schema":1,"strokes":[{"id":"{{id}}","argb":4278190080,"width":1.8897638,"points":[10,20,0.25,30,40,0.75]}]}""";
        File.WriteAllText(InkFile(t.Store, note, 0), old, new UTF8Encoding(false));

        var loaded = t.Store.Load(note.Id);
        var stroke = Assert.Single(loaded.Pages[0].Strokes);
        Assert.Equal(InkKind.Pen, stroke.Kind);
        Assert.Equal(0xFF000000, stroke.Argb);
        t.Store.Save(loaded);
        Assert.Equal(old, File.ReadAllText(InkFile(t.Store, note, 0)));
    }

    [Theory]
    [InlineData("""{"schema":3,"strokes":[]}""")]
    [InlineData("""{"schema":2,"strokes":[{"id":"0f8fad5b-d9cb-469f-a165-70867728950e","argb":1,"width":1,"points":[1,2,0.5],"kind":"Brush"}]}""")]
    [InlineData("""{"schema":2,"strokes":[{"id":"0f8fad5b-d9cb-469f-a165-70867728950e","argb":1,"width":1,"points":[1,2,0.5],"kind":17}]}""")]
    public void Unknown_ink_versions_and_kinds_are_refused_and_left_untouched(string json)
    {
        using var t = new TempStore();
        var note = new Note { Title = "Neu", Pages = { new NotePage() } };
        t.Store.Save(note);
        File.WriteAllText(InkFile(t.Store, note, 0), json);
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        Assert.Equal(json, File.ReadAllText(InkFile(t.Store, note, 0)));
    }

    // --- Bearbeiten ---

    [Fact]
    public void Erased_pieces_keep_kind_color_opacity_and_width()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        var marker = Line(InkKind.Highlighter, 0, 100, 400, 100, 18.9f, Yellow40);
        editor.AddStroke(page, marker);
        editor.BeginErase(page);
        Assert.True(editor.Erase(new(200, 0, .5f), new(200, 300, .5f), 9));
        editor.EndErase();
        Assert.Equal(2, page.Strokes.Length);
        Assert.All(page.Strokes, s => Assert.Equal((InkKind.Highlighter, Yellow40, 18.9f), (s.Kind, s.Argb, s.Width)));
        Assert.All(page.Strokes, s => Assert.NotEqual(marker.Id, s.Id));
        editor.Undo();
        Assert.Same(marker, Assert.Single(page.Strokes));
    }

    // --- Form und Druck ---

    [Fact]
    public void Pressure_curves_differ_by_tool_and_meet_at_medium_pressure()
    {
        foreach (var kind in Enum.GetValues<InkKind>()) Assert.Equal(0.5f, InkTools.EffectivePressure(kind, 0.5f), 4);
        float Factor(InkKind kind, float p) => InkStroke.Factor(new(0, 0, InkTools.EffectivePressure(kind, p)));
        Assert.Equal((0.25f, 1.75f), (Factor(InkKind.Pen, 0), Factor(InkKind.Pen, 1)));
        Assert.Equal(0.7f, Factor(InkKind.Pencil, 0), 4);
        Assert.Equal(1.3f, Factor(InkKind.Pencil, 1), 4);
        Assert.Equal(0.5f, Factor(InkKind.Fountain, 0), 4);
        Assert.Equal(1.5f, Factor(InkKind.Highlighter, 1), 4);
    }

    /// <summary>Höhe der Fläche, die ein Strich an einer Stelle bedeckt (quer zur Schreibrichtung gemessen).</summary>
    private static double CoveredAcross(InkStroke stroke, bool horizontal)
    {
        var all = StrokeOutline.Polygons(stroke).SelectMany(p => p).ToList();
        return horizontal ? all.Max(p => p.Y) - all.Min(p => p.Y) : all.Max(p => p.X) - all.Min(p => p.X);
    }

    [Fact]
    public void Flat_tips_depend_on_writing_direction()
    {
        const float w = 20;
        // Textmarker: senkrechter Keil, waagerecht breit, senkrecht schmal.
        Assert.Equal(w, CoveredAcross(Line(InkKind.Highlighter, 0, 0, 300, 0, w, Yellow40), true), 2);
        Assert.Equal(w * 0.3, CoveredAcross(Line(InkKind.Highlighter, 0, 0, 0, 300, w, Yellow40), false), 2);
        // Füller: Feder um 45° gedreht; entlang „/“ dünn, entlang „\“ breit.
        var thin = Line(InkKind.Fountain, 0, 300, 300, 0, w, 0xFF000000);
        var thick = Line(InkKind.Fountain, 0, 0, 300, 300, w, 0xFF000000);
        static double Across(InkStroke s, double dx, double dy)
        {
            var len = Math.Sqrt(dx * dx + dy * dy);
            var d = StrokeOutline.Polygons(s).SelectMany(p => p).Select(p => (p.X * -dy + p.Y * dx) / len).ToList();
            return d.Max() - d.Min();
        }
        Assert.Equal(w * 0.2, Across(thin, 1, -1), 2);
        Assert.Equal(w, Across(thick, 1, 1), 2);
        // Stift und Bleistift bleiben rund.
        Assert.Equal(w, CoveredAcross(Line(InkKind.Pencil, 0, 0, 0, 300, w, 0xFF000000), false), 1);
    }

    [Fact]
    public void Old_pen_strokes_keep_their_outline()
    {
        // Der Umriss des Stifts ist seit 0.1 gleich; neue Werkzeuge dürfen ihn nicht verändern.
        var stroke = TestFiles.Line(10, 10, 50, 30, 6, 0xFF000000, .3f);
        var polygons = StrokeOutline.Polygons(stroke).ToList();
        Assert.Equal(21 + 20, polygons.Count);
        Assert.Equal(6 * (0.25 + 1.5 * .3) / 2, polygons[0].Max(p => p.X) - 10, 4);
    }

    [Fact]
    public void Highlighters_of_one_color_share_a_layer_below_the_other_ink()
    {
        var a = TestFiles.Line(0, 0, 1, 1);
        var m1 = Line(InkKind.Highlighter, 0, 0, 1, 1, 10, Yellow40);
        var b = Line(InkKind.Fountain, 0, 0, 1, 1, 3, 0xFF000000);
        var green = Line(InkKind.Highlighter, 0, 0, 1, 1, 10, Green40);
        var m2 = Line(InkKind.Highlighter, 0, 0, 1, 1, 10, Yellow40);
        var layers = InkTools.DrawingLayers([a, m1, b, green, m2]).ToList();
        Assert.Equal([Yellow40, Green40, a.Argb, b.Argb], layers.Select(l => l.Argb));
        Assert.Equal([[m1, m2], [green], [a], [b]], layers.Select(l => l.Strokes.ToArray()));
    }

    // --- Export und Vorschau ---

    [Fact]
    public void Pdf_and_preview_show_opacity_overlap_and_highlighter_below_text_like_the_page()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("Skript.pdf", Pdf()));
        var page = note.Pages[0]; // rotes Quadrat oben links (bis 133 Einheiten)
        var editor = new NoteEditor(note);
        using (var picture = ImportFile.Open(t.Write("Foto.png", Image(80, 40, SkiaSharp.SKEncodedImageFormat.Png))))
        {
            var placed = picture.Store(t.Store, note.Id, [0]).Single(); // links rot, rechts blau
            editor.AddObjects(page, [PageObject.Create(placed.Source, new(520, 150, 200, 100))]);
        }
        editor.AddStroke(page, Line(InkKind.Highlighter, 500, 200, 750, 200, 30, Yellow40));          // über dem Bild
        editor.AddStroke(page, TestFiles.Line(300, 200, 300, 400, 6, 0xFF000000));                     // schwarzer Stift
        editor.AddStroke(page, Line(InkKind.Highlighter, 20, 60, 500, 60, 30, Yellow40));            // über Rot und Weiß
        editor.AddStroke(page, Line(InkKind.Highlighter, 200, 300, 500, 300, 30, Yellow40));         // über dem Stift, später geschrieben
        editor.AddStroke(page, Line(InkKind.Highlighter, 450, 250, 450, 500, 30, Yellow40));         // kreuzt den vorigen
        editor.AddStroke(page, Line(InkKind.Pencil, 100, 700, 600, 700, 20, 0x80000000));            // halbe Deckkraft
        editor.AddStroke(page, Line(InkKind.Highlighter, 400, 450, 600, 450, 30, Green40));          // andere Farbe kreuzt Gelb
        // Hin und zurück in einem Zug, dann quer durchradiert: Die beiden Reste überdecken sich.
        editor.AddStroke(page, InkStroke.Create(Yellow40, 30,
            [new(100, 800, .5f), new(250, 800, .5f), new(400, 800, .5f), new(250, 806, .5f), new(100, 810, .5f)], InkKind.Highlighter));
        editor.BeginErase(page);
        Assert.True(editor.Erase(new(330, 760, .5f), new(330, 850, .5f), 9));
        editor.EndErase();
        Assert.True(page.Strokes.Count(s => s.Points.Any(p => p.Y >= 800)) >= 2);
        t.Store.Save(note);

        var file = Path.Combine(t.Dir, "export.pdf");
        PdfExporter.Export(t.Store, note, file);
        // Mehrfach-Export: dieselbe Notiz nach einer anderen; ihre erste Seite muss gleich aussehen.
        var other = new Note { Title = "Davor", Pages = { new NotePage() } };
        t.Store.Save(other);
        var together = Path.Combine(t.Dir, "gemeinsam.pdf");
        var summaries = t.Store.List();
        Assert.Equal([together], NoteExport.Together(t.Store, [summaries.Single(n => n.Id == other.Id), summaries.Single(n => n.Id == note.Id)], together, false, default).Created);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_DIR") is { } keep)
        {
            File.Copy(file, Path.Combine(keep, "werkzeuge-einzeln.pdf"), true);
            File.Copy(together, Path.Combine(keep, "werkzeuge-gemeinsam.pdf"), true);
        }
        var exported = Importer.ImportAsNote(t.Store, file);
        var exportedTogether = Importer.ImportAsNote(t.Store, together);
        Assert.Equal(1 + note.Pages.Count, exportedTogether.Pages.Count);
        using var r = new BackgroundRenderer(t.Store);
        var pdf = r.Render(exported.Id, exported.Pages[0], 1)!;
        var pdfTogether = r.Render(exportedTogether.Id, exportedTogether.Pages[1], 1)!;
        var preview = PageThumbnail.Render(r, note.Id, t.Store.Load(note.Id).Pages[0], (int)Math.Round(page.Width));

        (string What, double X, double Y, (int, int, int) Color)[] expected =
        [
            ("Textmarker auf Rot", 60, 60, (255, 88, 0)),
            ("Textmarker auf Weiß", 300, 60, (255, 241, 153)),
            ("Stift bleibt über dem später geschriebenen Textmarker", 300, 300, (0, 0, 0)),
            ("zwei gelbe Textmarker übereinander bleiben gleich hell", 450, 300, (255, 241, 153)),
            ("Reste eines radierten Textmarkers bleiben gleich hell", 200, 805, (255, 241, 153)),
            ("grüner Textmarker über gelbem mischt sich", 450, 450, (153, 226, 133)),
            ("grüner Textmarker auf Weiß", 550, 450, (153, 235, 194)),
            ("Bleistift mit halber Deckkraft", 300, 700, (127, 127, 127)),
            ("Papier bleibt weiß", 300, 900, (255, 255, 255)),
            ("Textmarker auf rotem Bildteil", 570, 200, (255, 88, 0)),
            ("Textmarker auf blauem Bildteil", 670, 200, (102, 88, 153)),
            ("Bild ohne Textmarker", 670, 235, (0, 0, 255)),
        ];
        foreach (var (what, x, y, color) in expected)
        {
            Assert.True(Near(color, At(pdf, x / page.Width, y / page.Height)), $"PDF: {what}: {At(pdf, x / page.Width, y / page.Height)}");
            Assert.True(Near(color, At(pdfTogether, x / page.Width, y / page.Height)), $"gemeinsame PDF: {what}");
            Assert.True(Near(color, At(preview, x / page.Width, y / page.Height)), $"Vorschau: {what}: {At(preview, x / page.Width, y / page.Height)}");
        }
    }

    // --- Sicherung ---

    [Fact]
    public void Backup_version_rises_only_with_new_tools_and_restores_everything()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var note = new Note { Title = "Markiert", Pages = { new NotePage() } };
        new NoteEditor(note).AddStroke(note.Pages[0], TestFiles.Line(0, 0, 90, 90));
        t.Store.Save(note);
        var plain = Path.Combine(t.Dir, "alt.randnotiz");
        BackupWriter.Write(t.Store, folders, plain);
        Assert.Equal(1, ManifestSchema(plain));

        var marker = Line(InkKind.Highlighter, 0, 50, 300, 50, 18, Yellow40);
        var reopened = t.Store.Load(note.Id);
        new NoteEditor(reopened).AddStroke(reopened.Pages[0], marker);
        t.Store.Save(reopened);
        var marked = Path.Combine(t.Dir, "neu.randnotiz");
        BackupWriter.Write(t.Store, folders, marked);
        Assert.Equal(2, ManifestSchema(marked));

        using var target = new TempStore();
        var targetFolders = new FolderStore(target.Store);
        using (var session = RestoreSession.Open(target.Store, targetFolders, marked)) session.Apply(new Dictionary<Guid, bool>());
        var restored = target.Store.Load(note.Id).Pages[0].Strokes;
        Assert.Equal(2, restored.Length);
        Assert.Equal((marker.Id, InkKind.Highlighter, Yellow40, marker.Width), (restored[1].Id, restored[1].Kind, restored[1].Argb, restored[1].Width));
        Assert.Equal(marker.Points.ToArray(), restored[1].Points.ToArray());
    }

    private static int ManifestSchema(string backup)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(backup);
        using var manifest = zip.GetEntry("manifest.json")!.Open();
        return JsonDocument.Parse(manifest).RootElement.GetProperty("schema").GetInt32();
    }

    // --- Einstellungen ---

    [Fact]
    public void Settings_are_kept_per_tool_and_after_restart()
    {
        using var t = new TempStore();
        var path = Path.Combine(t.Dir, "werkzeuge.json");
        var tools = new ToolSettings(path);
        Assert.Equal(InkKind.Pen, tools.Current);
        Assert.Equal(ToolSettings.Ranges[InkKind.Highlighter].Default, tools[InkKind.Highlighter]);
        tools.Set(InkKind.Pencil, new(0x5B3CC4, 0.8, 60, false));
        tools.Set(InkKind.Fountain, new(0xE5383B, 2.4, 90, true));
        tools.Choose(InkKind.Fountain);

        var again = new ToolSettings(path);
        Assert.Equal(InkKind.Fountain, again.Current);
        Assert.Equal(new ToolSetting(0x5B3CC4, 0.8, 60, false), again[InkKind.Pencil]);
        Assert.Equal(new ToolSetting(0xE5383B, 2.4, 90, true), again[InkKind.Fountain]);
        Assert.Equal(ToolSettings.Ranges[InkKind.Pen].Default, again[InkKind.Pen]);
        Assert.Equal(0x99E5383Bu, (again[InkKind.Fountain] with { Opacity = 60 }).Argb);
    }

    [Fact]
    public void Broken_or_odd_settings_fall_back_to_safe_values()
    {
        using var t = new TempStore();
        var path = t.Write("werkzeuge.json", "{ kaputt"u8.ToArray());
        Assert.Equal(ToolSettings.Ranges[InkKind.Pen].Default, new ToolSettings(path)[InkKind.Pen]);

        File.WriteAllText(path, """{"schema":1,"current":"Highlighter","tools":{"Pen":{"rgb":4294967295,"widthMm":99,"opacity":0,"pressure":true}}}""");
        var tools = new ToolSettings(path);
        Assert.Equal(InkKind.Highlighter, tools.Current);
        Assert.Equal(new ToolSetting(0xFFFFFF, 5, ToolSettings.MinOpacity, true), tools[InkKind.Pen]);
    }
}

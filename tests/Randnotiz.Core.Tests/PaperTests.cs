using System.Text.Json;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class PaperTests
{
    private const double UnitsPerMm = 96 / 25.4;
    private static readonly (int, int, int) White = (255, 255, 255), Purple = (128, 0, 128);
    private static readonly (int, int, int) LineColor = Rgb(PaperDrawing.LineArgb), DotColor = Rgb(PaperDrawing.DotArgb);

    private static (int, int, int) Rgb(uint argb) => ((int)(argb >> 16 & 255), (int)(argb >> 8 & 255), (int)(argb & 255));
    private static bool Exact((int R, int G, int B) a, (int R, int G, int B) b)
        => Math.Abs(a.R - b.R) <= 6 && Math.Abs(a.G - b.G) <= 6 && Math.Abs(a.B - b.B) <= 6;
    private static int SchemaOf(string json) => JsonDocument.Parse(json).RootElement.GetProperty("schema").GetInt32();
    private static string NoteFile(NoteStore store, Note note) => Path.Combine(store.Root, note.Id.ToString("N"), "note.json");

    // --- Werte ---

    [Fact]
    public void Start_values_limits_and_steps()
    {
        var plain = PaperPattern.Plain;
        Assert.Equal((PaperKind.None, 8.0, 5.0, 5.0), (plain.Kind, plain.LineSpacingMm, plain.GridSpacingMm, plain.DotSpacingMm));
        var lined = plain with { Kind = PaperKind.Lined };
        Assert.Equal(8, lined.SpacingMm);
        Assert.Equal(5, (plain with { Kind = PaperKind.Grid }).SpacingMm);
        Assert.Equal(5, (plain with { Kind = PaperKind.Dots }).SpacingMm);

        Assert.Equal(2, lined.WithSpacing(2).SpacingMm);
        Assert.Equal(20, lined.WithSpacing(20).SpacingMm);
        Assert.Equal(2, lined.WithSpacing(1.5).SpacingMm);
        Assert.Equal(20, lined.WithSpacing(20.5).SpacingMm);
        Assert.Equal(7.5, lined.WithSpacing(7.3).SpacingMm);
        Assert.Equal(12.5, lined.WithSpacing(12.5).SpacingMm);
        // Alle 37 Stufen von 2 bis 20 mm sind möglich.
        var steps = Enumerable.Range(0, 37).Select(i => 2 + i * 0.5).ToList();
        Assert.All(steps, mm => Assert.Equal(mm, lined.WithSpacing(mm).SpacingMm));
        Assert.All(steps, mm => Assert.True(lined.WithSpacing(mm).IsValid));
        Assert.False((lined with { LineSpacingMm = 7.3 }).IsValid);
        Assert.False((lined with { GridSpacingMm = 1.5 }).IsValid);
        Assert.False((lined with { DotSpacingMm = 20.5 }).IsValid);

        // Jede Musterart behält ihren eigenen Abstand.
        var mixed = lined.WithSpacing(12) with { Kind = PaperKind.Grid };
        mixed = mixed.WithSpacing(7) with { Kind = PaperKind.Lined };
        Assert.Equal((12.0, 7.0, 5.0), (mixed.LineSpacingMm, mixed.GridSpacingMm, mixed.DotSpacingMm));
        Assert.Equal(PaperPattern.Plain, PaperPattern.Plain.WithSpacing(12)); // „ohne“ hat keinen Abstand
    }

    [Theory]
    [InlineData(PaperKind.Lined, 8)]
    [InlineData(PaperKind.Lined, 2)]
    [InlineData(PaperKind.Lined, 20)]
    [InlineData(PaperKind.Grid, 5)]
    [InlineData(PaperKind.Grid, 2)]
    [InlineData(PaperKind.Grid, 20)]
    [InlineData(PaperKind.Dots, 5)]
    [InlineData(PaperKind.Dots, 12.5)]
    public void Spacing_is_measured_on_the_page(PaperKind kind, double mm)
    {
        var page = new NotePage();
        var drawing = PaperDrawing.For(new PaperPattern(kind).WithSpacing(mm), page.Width, page.Height);
        var step = mm * UnitsPerMm;
        var horizontal = drawing.Lines.Where(r => r.Width > r.Height).Select(r => r.Y + r.Height / 2).ToList();
        var vertical = drawing.Lines.Where(r => r.Height > r.Width).Select(r => r.X + r.Width / 2).ToList();
        var ys = kind == PaperKind.Dots ? drawing.Dots.Select(d => d.Y).Distinct().ToList() : horizontal;
        var xs = kind == PaperKind.Dots ? drawing.Dots.Select(d => d.X).Distinct().ToList() : vertical;

        // A4 ist 297 mm hoch: so viele Abstände passen hinein, der Rest verteilt sich gleich auf oben und unten.
        Assert.InRange(ys.Count, (int)(297 / mm) - 1, (int)(297 / mm) + 1); // ohne Linie auf der Kante
        AssertEvenlySpaced(ys, step, page.Height);
        if (kind == PaperKind.Lined)
        {
            Assert.Empty(vertical);
            Assert.Empty(drawing.Dots);
            Assert.All(drawing.Lines, r => Assert.Equal((0, page.Width), (r.X, r.Width)));
        }
        else
        {
            Assert.InRange(xs.Count, (int)(210 / mm) - 1, (int)(210 / mm) + 1);
            AssertEvenlySpaced(xs, step, page.Width);
        }
        if (kind == PaperKind.Dots) Assert.Empty(drawing.Lines);
        else Assert.All(drawing.Lines, r => Assert.Equal(PaperDrawing.LineWidth, Math.Min(r.Width, r.Height), 6));
    }

    private static void AssertEvenlySpaced(List<double> positions, double step, double length)
    {
        Assert.NotEmpty(positions);
        for (var i = 1; i < positions.Count; i++) Assert.Equal(step, positions[i] - positions[i - 1], 6);
        Assert.Equal(positions[0], length - positions[^1], 6);
        Assert.InRange(positions[0], 0.0001, step);
    }

    [Fact]
    public void Plain_and_imported_pages_draw_nothing()
    {
        Assert.Same(PaperDrawing.Empty, PaperDrawing.For(new NotePage()));
        var imported = new NotePage { Background = new(BackgroundKind.Pdf, "x.pdf", 0) };
        new NoteEditor(new Note { Pages = { imported } }).SetPaper(imported, new PaperPattern(PaperKind.Lined));
        Assert.Equal(PaperPattern.Plain, imported.Paper);
        Assert.Same(PaperDrawing.Empty, PaperDrawing.For(imported));
    }

    // --- Bearbeiten ---

    [Fact]
    public void Changing_paper_leaves_strokes_and_objects_untouched_and_is_saved()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Papier", Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        editor.AddStroke(page, Line(10, 10, 300, 200));
        using (var file = ImportFile.Open(t.Write("Foto.png", Image(80, 40, SKEncodedImageFormat.Png))))
            editor.AddObjects(page, [PageObject.Create(file.Store(t.Store, note.Id, [0]).Single().Source, new(20, 30, 160, 80))]);
        var (strokes, objects) = (page.Strokes, page.Objects);
        var changes = 0;
        editor.Changed += p => { if (p == page) changes++; };

        foreach (var paper in new[]
        {
            new PaperPattern(PaperKind.Lined), new PaperPattern(PaperKind.Lined).WithSpacing(14.5), new PaperPattern(PaperKind.Grid).WithSpacing(2),
            new PaperPattern(PaperKind.Dots).WithSpacing(20), PaperPattern.Plain,
        })
        {
            editor.SetPaper(page, paper);
            Assert.Equal(paper, page.Paper);
            // Dieselben Arrays: kein Strich und kein Objekt wurde angefasst.
            Assert.True(strokes == page.Strokes && objects == page.Objects);
        }
        Assert.Equal(5, changes);
        editor.SetPaper(page, PaperPattern.Plain); // gleiche Werte sind keine Änderung
        Assert.Equal(5, changes);

        // Rückgängig betrifft weiter nur Geschriebenes und Objekte, nicht das Papier.
        editor.SetPaper(page, new PaperPattern(PaperKind.Grid));
        editor.Undo();
        Assert.Equal(PaperKind.Grid, page.Paper.Kind);
        Assert.Empty(page.Objects);
        Assert.Equal(strokes, page.Strokes);
    }

    [Fact]
    public void New_blank_page_takes_paper_of_current_page_others_stay()
    {
        var note = new Note { Pages = { new NotePage(), new NotePage() } };
        var editor = new NoteEditor(note);
        var lined = new PaperPattern(PaperKind.Lined).WithSpacing(11.5);
        editor.SetPaper(note.Pages[0], lined);
        editor.InsertPages(1, [NotePage.Blank(note.Pages[0].Paper)]);
        Assert.Equal([lined, lined, PaperPattern.Plain], note.Pages.Select(p => p.Paper));
        // Eine spätere Änderung der neuen Seite betrifft die Vorlage nicht.
        editor.SetPaper(note.Pages[1], lined.WithSpacing(3));
        Assert.Equal(11.5, note.Pages[0].Paper.SpacingMm);
        Assert.Equal(3, note.Pages[1].Paper.SpacingMm);
    }

    // --- Speichern ---

    [Fact]
    public void Paper_is_saved_per_page_and_survives_reopening()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("Skript.pdf", Pdf()));
        var editor = new NoteEditor(note);
        editor.InsertPages(0, [new NotePage(), new NotePage(), new NotePage()]);
        var papers = new[]
        {
            new PaperPattern(PaperKind.Lined).WithSpacing(6.5),
            new PaperPattern(PaperKind.Grid).WithSpacing(20) with { LineSpacingMm = 12 },
            new PaperPattern(PaperKind.Dots).WithSpacing(2),
        };
        for (var i = 0; i < 3; i++) editor.SetPaper(note.Pages[i], papers[i]);
        t.Store.Save(note);
        Assert.Equal(3, SchemaOf(File.ReadAllText(NoteFile(t.Store, note))));

        var again = new NoteStore(t.Store.Root).Load(note.Id);
        Assert.Equal([.. papers, .. Enumerable.Repeat(PaperPattern.Plain, 4)], again.Pages.Select(p => p.Paper));
        Assert.True(Assert.Single(new NoteStore(t.Store.Root).List()).HasPaper);
    }

    [Fact]
    public void Notes_without_paper_keep_their_old_file_version_and_bytes()
    {
        using var t = new TempStore();
        var note = new Note { Title = "Alt", Pages = { new NotePage() } };
        new NoteEditor(note).AddStroke(note.Pages[0], Line(1, 1, 50, 50));
        t.Store.Save(note);
        var before = File.ReadAllBytes(NoteFile(t.Store, note));
        Assert.Equal(1, SchemaOf(File.ReadAllText(NoteFile(t.Store, note))));
        Assert.DoesNotContain("paper", File.ReadAllText(NoteFile(t.Store, note)));

        var loaded = t.Store.Load(note.Id);
        Assert.Equal(PaperPattern.Plain, loaded.Pages[0].Paper);
        Assert.False(Assert.Single(t.Store.List()).HasPaper);
        t.Store.Save(loaded);
        Assert.Equal(before, File.ReadAllBytes(NoteFile(t.Store, note)));

        // Muster an und wieder aus: die Datei hat wieder die alte Version.
        var editor = new NoteEditor(loaded);
        editor.SetPaper(loaded.Pages[0], new PaperPattern(PaperKind.Dots));
        t.Store.Save(loaded);
        Assert.Equal(3, SchemaOf(File.ReadAllText(NoteFile(t.Store, note))));
        editor.SetPaper(loaded.Pages[0], PaperPattern.Plain);
        t.Store.Save(loaded);
        Assert.Equal(1, SchemaOf(File.ReadAllText(NoteFile(t.Store, note)))); // nur das Änderungsdatum ist neu
        Assert.DoesNotContain("paper", File.ReadAllText(NoteFile(t.Store, note)));
    }

    [Theory]
    [InlineData("""{"kind":"Lined","lineSpacingMm":7.3,"gridSpacingMm":5,"dotSpacingMm":5}""")]
    [InlineData("""{"kind":"Lined","lineSpacingMm":1.5,"gridSpacingMm":5,"dotSpacingMm":5}""")]
    [InlineData("""{"kind":"Grid","lineSpacingMm":8,"gridSpacingMm":25,"dotSpacingMm":5}""")]
    [InlineData("""{"kind":"Wavy","lineSpacingMm":8,"gridSpacingMm":5,"dotSpacingMm":5}""")]
    public void Invalid_paper_is_rejected_and_files_stay(string paper)
    {
        using var t = new TempStore();
        var note = new Note { Title = "x", Pages = { new NotePage() } };
        new NoteEditor(note).SetPaper(note.Pages[0], new PaperPattern(PaperKind.Lined));
        t.Store.Save(note);
        var file = NoteFile(t.Store, note);
        var json = File.ReadAllText(file);
        var start = json.IndexOf("\"paper\":", StringComparison.Ordinal) + "\"paper\":".Length;
        var end = json.IndexOf('}', start) + 1;
        File.WriteAllText(file, json[..start] + paper + json[end..]);
        var damaged = File.ReadAllBytes(file);
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        Assert.Equal(damaged, File.ReadAllBytes(file));
    }

    [Fact]
    public void Newer_note_version_is_rejected()
    {
        using var t = new TempStore();
        var note = new Note { Title = "x", Pages = { new NotePage() } };
        t.Store.Save(note);
        var file = NoteFile(t.Store, note);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"schema\":1", "\"schema\":5"));
        var e = Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        Assert.Contains("Unbekannte Dateiversion 5", e.Message);
    }

    // --- Sicherung ---

    private static int BackupSchemaOf(string backup)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(backup);
        using var manifest = zip.GetEntry("manifest.json")!.Open();
        return JsonDocument.Parse(manifest).RootElement.GetProperty("schema").GetInt32();
    }

    [Fact]
    public void Backup_and_restore_keep_paper_and_mark_the_backup_as_newer()
    {
        using var source = new TempStore();
        var plain = new Note { Title = "Ohne", Pages = { new NotePage() } };
        source.Store.Save(plain);
        var folders = new FolderStore(source.Store);
        var oldStyle = Path.Combine(source.Dir, "ohne.randnotiz");
        BackupWriter.Write(source.Store, folders, oldStyle);
        Assert.Equal(1, BackupSchemaOf(oldStyle));

        var papers = new[] { new PaperPattern(PaperKind.Lined).WithSpacing(9.5), new PaperPattern(PaperKind.Dots).WithSpacing(3), PaperPattern.Plain };
        var note = new Note { Title = "Mit", Pages = { NotePage.Blank(papers[0]), NotePage.Blank(papers[1]), NotePage.Blank(papers[2]) } };
        source.Store.Save(note);
        var backup = Path.Combine(source.Dir, "mit.randnotiz");
        BackupWriter.Write(source.Store, folders, backup);
        Assert.Equal(BackupFormat.SchemaWithPaper, BackupSchemaOf(backup));

        using var target = new TempStore();
        using (var session = RestoreSession.Open(target.Store, new FolderStore(target.Store), backup))
            session.Apply(new Dictionary<Guid, bool>());
        var restored = new NoteStore(target.Store.Root).Load(note.Id);
        Assert.Equal(papers, restored.Pages.Select(p => p.Paper));
        Assert.Equal(File.ReadAllBytes(NoteFile(source.Store, note)), File.ReadAllBytes(NoteFile(target.Store, note)));
    }

    // --- Import ---

    [Fact]
    public void Imported_pages_start_without_paper_and_placing_keeps_it()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("Skript.pdf", Pdf()));
        Assert.All(note.Pages, p => Assert.Equal(PaperPattern.Plain, p.Paper));
        var editor = new NoteEditor(note);
        var blank = NotePage.Blank(new PaperPattern(PaperKind.Grid));
        editor.InsertPages(0, [blank]);
        editor.InsertPages(1, Importer.Import(t.Store, note.Id, t.Write("Foto.jpg", Image(400, 300, SKEncodedImageFormat.Jpeg))));
        Assert.Equal(PaperPattern.Plain, note.Pages[1].Paper);
        using var file = ImportFile.Open(t.Write("b.png", Image(80, 40, SKEncodedImageFormat.Png)));
        editor.AddObjects(blank, [PageObject.Create(file.Store(t.Store, note.Id, [0]).Single().Source, new(20, 30, 160, 80))]);
        Assert.Equal(PaperKind.Grid, blank.Paper.Kind);
    }

    // --- Zeichnen ---

    [Fact]
    public void Thumbnail_draws_paper_under_objects_and_ink()
    {
        using var t = new TempStore();
        var page = NotePage.Blank(new PaperPattern(PaperKind.Lined).WithSpacing(20));
        var note = new Note { Pages = { page } };
        var editor = new NoteEditor(note);
        var y = PaperDrawing.For(page).Lines[3].Y + PaperDrawing.LineWidth / 2;
        using (var file = ImportFile.Open(t.Write("Foto.png", Image(80, 40, SKEncodedImageFormat.Png))))
            editor.AddObjects(page, [PageObject.Create(file.Store(t.Store, note.Id, [0]).Single().Source, new(400, y - 40, 200, 100))]);
        editor.AddStroke(page, Line(100, (float)y, 300, (float)y, width: 10));
        using var renderer = new BackgroundRenderer(t.Store);
        var img = PageThumbnail.Render(renderer, note.Id, page, 794 * 2);
        double U(double x) => x / page.Width;
        double V(double v) => v / page.Height;
        Assert.True(Exact(LineColor, At(img, U(50), V(y))), "Linie fehlt");
        Assert.True(Exact(White, At(img, U(50), V(y + 30))), "zwischen den Linien weiß");
        Assert.True(Near(Purple, At(img, U(200), V(y))), "Strich liegt über der Linie");
        Assert.False(Exact(LineColor, At(img, U(500), V(y))), "Objekt verdeckt die Linie");
    }

    /// <summary>Exportiert mit und ohne Muster und prüft die Farben der wieder eingelesenen PDF.</summary>
    [Fact]
    public void Pdf_export_with_and_without_paper_keeps_note_unchanged()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("Skript.pdf", Pdf()));
        var editor = new NoteEditor(note);
        var lined = NotePage.Blank(new PaperPattern(PaperKind.Lined).WithSpacing(10));
        var grid = NotePage.Blank(new PaperPattern(PaperKind.Grid).WithSpacing(10));
        var dots = NotePage.Blank(new PaperPattern(PaperKind.Dots).WithSpacing(10));
        editor.InsertPages(0, [lined, grid, dots]);
        foreach (var p in note.Pages) editor.AddStroke(p, Line((float)p.Width * .3f, (float)p.Height * .5f, (float)p.Width * .9f, (float)p.Height * .5f));
        t.Store.Save(note);
        var saved = Directory.EnumerateFiles(Path.Combine(t.Store.Root, note.Id.ToString("N")), "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, File.ReadAllBytes);

        var with = Path.Combine(t.Dir, "mit.pdf");
        var without = Path.Combine(t.Dir, "ohne.pdf");
        PdfExporter.Export(t.Store, note, with);
        PdfExporter.Export(t.Store, note, without, withPaper: false);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_PAPER") is { } keep)
        {
            File.Copy(with, Path.Combine(keep, "mit.pdf"), true);
            File.Copy(without, Path.Combine(keep, "ohne.pdf"), true);
        }
        Assert.Equal(saved, saved.Keys.ToDictionary(f => f, File.ReadAllBytes));
        Assert.Equal([PaperKind.Lined, PaperKind.Grid, PaperKind.Dots], note.Pages.Take(3).Select(p => p.Paper.Kind));

        var a = Importer.ImportAsNote(t.Store, with);
        var b = Importer.ImportAsNote(t.Store, without);
        using var r = new BackgroundRenderer(t.Store);
        const double scale = 4; // Linien sind 0,25 mm breit: fein genug rendern
        for (var i = 0; i < 3; i++)
        {
            var page = note.Pages[i];
            var paper = PaperDrawing.For(page);
            var withImg = r.Render(a.Id, a.Pages[i], scale)!;
            var withoutImg = r.Render(b.Id, b.Pages[i], scale)!;
            (double U, double V) probe;
            (int, int, int) color;
            if (paper.Dots.Count > 0) { var d = paper.Dots[40]; probe = (d.X, d.Y); color = DotColor; }
            else { var line = paper.Lines[5]; probe = (page.Width * .1, line.Y + line.Height / 2); color = LineColor; }
            Assert.True(Exact(color, At(withImg, probe.U / page.Width, probe.V / page.Height)), $"Muster fehlt auf Seite {i + 1}");
            Assert.True(Exact(White, At(withoutImg, probe.U / page.Width, probe.V / page.Height)), $"Muster trotz „ohne“ auf Seite {i + 1}");
            Assert.True(Near(Purple, At(withImg, .5, .5)) && Near(Purple, At(withoutImg, .5, .5)), $"Strich fehlt auf Seite {i + 1}");
            // Zwischen den Linien bleibt das Papier weiß.
            var gap = paper.Dots.Count > 0 ? (paper.Dots[40].X + 5 * UnitsPerMm, paper.Dots[40].Y) : (page.Width * .1 + 0.5, paper.Lines[5].Y + 5 * UnitsPerMm);
            if (i != 1) Assert.True(Exact(White, At(withImg, gap.Item1 / page.Width, gap.Item2 / page.Height)), $"Fläche nicht weiß auf Seite {i + 1}");
        }
        // Die importierte PDF-Seite ist mit und ohne Muster gleich.
        Assert.True(Near((255, 0, 0), At(r.Render(a.Id, a.Pages[3], 1)!, .02, .02)));
        Assert.True(Near((255, 0, 0), At(r.Render(b.Id, b.Pages[3], 1)!, .02, .02)));
    }

    [Fact]
    public void Several_notes_export_with_and_without_paper()
    {
        using var t = new TempStore();
        var first = new Note { Title = "Liniert", Pages = { NotePage.Blank(new PaperPattern(PaperKind.Lined)) } };
        var second = new Note { Title = "Leer", Pages = { new NotePage() } };
        t.Store.Save(first);
        t.Store.Save(second);
        var summaries = t.Store.List().OrderBy(n => n.Title).ToList();
        Assert.Equal([false, true], summaries.Select(s => s.HasPaper));

        foreach (var withPaper in new[] { true, false })
        {
            var together = Path.Combine(t.Dir, $"gemeinsam-{withPaper}.pdf");
            Assert.Single(NoteExport.Together(t.Store, summaries, together, false, CancellationToken.None, withPaper).Created);
            var folder = Directory.CreateDirectory(Path.Combine(t.Dir, $"einzeln-{withPaper}")).FullName;
            var result = NoteExport.Separately(t.Store, NoteExport.Plan(summaries, folder, false), _ => { }, CancellationToken.None, withPaper);
            Assert.Equal(2, result.Created.Count);

            using var r = new BackgroundRenderer(t.Store);
            var y = PaperDrawing.For(first.Pages[0]).Lines[5];
            var (u, v) = (.1, (y.Y + y.Height / 2) / first.Pages[0].Height);
            var fromTogether = Importer.ImportAsNote(t.Store, together);
            var fromSeparate = Importer.ImportAsNote(t.Store, result.Created.Single(f => f.EndsWith("Liniert.pdf")));
            var expected = withPaper ? LineColor : White;
            Assert.True(Exact(expected, At(r.Render(fromTogether.Id, fromTogether.Pages[1], 4)!, u, v)), $"gemeinsam, Muster {withPaper}");
            Assert.True(Exact(expected, At(r.Render(fromSeparate.Id, fromSeparate.Pages[0], 4)!, u, v)), $"einzeln, Muster {withPaper}");
            Assert.True(Exact(White, At(r.Render(fromTogether.Id, fromTogether.Pages[0], 4)!, u, v)), "Notiz ohne Muster bleibt weiß");
        }
        Assert.Equal(PaperKind.Lined, t.Store.Load(first.Id).Pages[0].Paper.Kind);
    }

    // --- Version ---

    [Theory]
    [InlineData("0.8.0+53cc0e05ab63d995660afd64f8b2094c07b60548", "0.8.0", "53cc0e0", "Version 0.8.0")]
    [InlineData("0.8.0", "0.8.0", null, "Version 0.8.0")]
    [InlineData("0.6.0-rc1+abc", "0.6.0-rc1", "abc", "Version 0.6.0-rc1")]
    public void App_version_is_read_from_build_information(string informational, string number, string? commit, string shown)
    {
        var version = AppVersion.Parse(informational);
        Assert.Equal((number, commit, shown), (version.Number, version.Commit, version.ToString()));
    }

    [Fact]
    public void Build_writes_the_version_from_directory_build_props()
    {
        var props = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../Directory.Build.props"));
        var expected = System.Text.RegularExpressions.Regex.Match(props, "<Version>(.*)</Version>").Groups[1].Value;
        var informational = typeof(AppVersion).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.Equal(expected, AppVersion.Parse(informational).Number);
    }
}

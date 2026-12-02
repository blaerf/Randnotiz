using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class PdfTests
{
    private static readonly (int, int, int) Purple = (128, 0, 128), White = (255, 255, 255);

    [Fact]
    public void Import_keeps_page_order_size_rotation_and_crop()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        Assert.Equal([595, 600, 300, 300], note.Pages.Select(p => (int)Math.Round(p.Width * .75)));
        Assert.Equal([842, 400, 600, 300], note.Pages.Select(p => (int)Math.Round(p.Height * .75)));
        using var r = new BackgroundRenderer(t.Store);
        Assert.True(Near((255, 0, 0), At(r.Render(note.Id, note.Pages[0], 1)!, .02, .02)));
        // Um 90° gedreht: Markierung oben links liegt jetzt oben rechts.
        Assert.True(Near((0, 255, 0), At(r.Render(note.Id, note.Pages[1], 1)!, .95, .02)));
        Assert.True(Near((0, 0, 255), At(r.Render(note.Id, note.Pages[2], 1)!, .02, .02)));
    }

    /// <summary>Exportiert, importiert das Ergebnis wieder und vergleicht Farben an bekannten Stellen.</summary>
    [Fact]
    public void Export_shows_background_and_ink_on_every_page_kind()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        var ed = new NoteEditor(note);
        ed.InsertPages(1, [new NotePage()]);
        ed.InsertPages(5, Importer.Import(t.Store, note.Id, t.Write("b.jpg", Image(400, 300, SKEncodedImageFormat.Jpeg))));
        ed.InsertPages(6, Importer.Import(t.Store, note.Id, t.Write("c.png", Image(300, 400, SKEncodedImageFormat.Png))));
        foreach (var p in note.Pages)
            ed.AddStroke(p, Line((float)p.Width * .3f, (float)p.Height * .5f, (float)p.Width * .9f, (float)p.Height * .5f));

        var file = Path.Combine(t.Dir, "export.pdf");
        PdfExporter.Export(t.Store, note, file);
        Assert.Empty(Directory.GetFiles(t.Dir, "*.tmp"));
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP") is { } keep) File.Copy(file, keep, true);

        var exported = Importer.ImportAsNote(t.Store, file);
        Assert.Equal(note.Pages.Select(p => (int)Math.Round(p.Width)), exported.Pages.Select(p => (int)Math.Round(p.Width)));
        using var r = new BackgroundRenderer(t.Store);
        for (var i = 0; i < note.Pages.Count; i++)
        {
            var img = r.Render(exported.Id, exported.Pages[i], 1)!;
            Assert.True(Near(Purple, At(img, .5, .5)), $"Strich fehlt auf Seite {i + 1}");
            Assert.False(Near(Purple, At(img, .5, .6)), $"Strich falsch auf Seite {i + 1}");
        }
        (int Page, double U, double V, (int, int, int) Color)[] marks =
        [
            (0, .02, .02, (255, 0, 0)), (1, .02, .02, White), (2, .95, .02, (0, 255, 0)), (3, .02, .02, (0, 0, 255)),
            (4, .5, .4, (255, 255, 0)), (5, .1, .1, (255, 0, 0)), (5, .9, .9, (0, 0, 255)), (6, .1, .1, (255, 0, 0)), (6, .9, .9, (0, 0, 255)),
        ];
        foreach (var (page, u, v, color) in marks)
            Assert.True(Near(color, At(r.Render(exported.Id, exported.Pages[page], 1)!, u, v)), $"Vorlage falsch auf Seite {page + 1}");
    }

    [Theory]
    [InlineData(1, 200, 100, .1, .5)]
    [InlineData(2, 200, 100, .9, .5)]
    [InlineData(3, 200, 100, .9, .5)]
    [InlineData(4, 200, 100, .1, .5)]
    [InlineData(5, 100, 200, .5, .1)]
    [InlineData(6, 100, 200, .5, .1)]
    [InlineData(7, 100, 200, .5, .9)]
    [InlineData(8, 100, 200, .5, .9)]
    public void Photos_are_turned_upright(byte orientation, int w, int h, double redU, double redV)
    {
        using var t = new TempStore();
        var path = t.Write("f.jpg", WithExif(Image(200, 100, SKEncodedImageFormat.Jpeg), orientation));
        var note = Importer.ImportAsNote(t.Store, path);
        Assert.Equal((double)w / h, note.Pages[0].Width / note.Pages[0].Height, 2);
        using var r = new BackgroundRenderer(t.Store);
        var img = r.Render(note.Id, note.Pages[0], .5)!;
        Assert.True(Near((255, 0, 0), At(img, redU, redV)));
        Assert.True(Near((0, 0, 255), At(img, 1 - redU, 1 - redV)));
    }

    [Theory]
    [InlineData("kein Bild")]
    [InlineData("%PDF-1.7 kaputt")]
    public void Unreadable_files_leave_no_note(string text)
    {
        using var t = new TempStore();
        var path = t.Write("x.pdf", System.Text.Encoding.UTF8.GetBytes(text));
        Assert.Throws<RandnotizException>(() => Importer.ImportAsNote(t.Store, path));
        Assert.Empty(t.Store.List());
        Assert.False(Directory.Exists(t.Store.Root));
    }
}

using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class PreviewTests
{
    [Fact]
    public void Thumbnail_shows_background_and_strokes()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        var page = note.Pages[0];
        new NoteEditor(note).AddStroke(page, InkStroke.Create(0xFF0000FF, 40, [new(100, 600, .5f), new(700, 600, .5f)]));
        using var renderer = new BackgroundRenderer(t.Store);

        var preview = PageThumbnail.Render(renderer, note.Id, page, 120);

        Assert.Equal(120, preview.Width);
        Assert.Equal(170, preview.Height);
        Assert.True(Near((255, 0, 0), At(preview, .02, .02)));
        Assert.True(Near((0, 0, 255), At(preview, .5, 600 / page.Height)));
        Assert.True(Near((255, 255, 255), At(preview, .5, .9)));
    }

    [Fact]
    public void First_page_can_be_loaded_alone()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        new NoteEditor(note).AddStroke(note.Pages[0], Line(0, 0, 9, 9));
        t.Store.Save(note);

        var first = t.Store.LoadFirstPage(note.Id)!;

        Assert.Equal(note.Pages[0].Id, first.Id);
        Assert.Single(first.Strokes);
    }

    [Theory]
    [InlineData("2026-12-02T10:24", "Heute, 10:24")]
    [InlineData("2026-12-01T16:37", "Gestern, 16:37")]
    [InlineData("2026-01-23T08:05", "23. Jan., 08:05")]
    [InlineData("2025-03-21T09:30", "21. März 2025, 09:30")]
    public void Date_is_short(string date, string expected)
        => Assert.Equal(expected, NoteDate.Format(DateTime.Parse(date), DateTime.Parse("2026-12-02T18:00")));
}

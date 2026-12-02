using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class StoreTests
{
    [Fact]
    public async Task Autosave_and_reopen_keeps_everything()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("Skript ä.pdf", Pdf()));
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        var stroke = InkStroke.Create(0xFF123456, 3.25f, [new(1.1f, 2.2f, .1f), new(3.3f, 4.4f, .9f)]);
        ed.AddStroke(note.Pages[2], stroke);
        ed.InsertPages(1, [new NotePage()]);
        ed.Rename("Neuer Titel");
        Assert.True(saver.IsDirty);
        await saver.SaveAsync();
        Assert.False(saver.IsDirty);

        var again = new NoteStore(t.Store.Root).Load(note.Id);
        Assert.Equal("Neuer Titel", again.Title);
        Assert.Equal(5, again.Pages.Count);
        Assert.Null(again.Pages[1].Background);
        Assert.Equal([0, 1, 2, 3], again.Pages.Where(p => p.Background != null).Select(p => p.Background!.PageIndex));
        var loaded = Assert.Single(again.Pages[3].Strokes);
        Assert.Equal((stroke.Id, stroke.Argb, stroke.Width), (loaded.Id, loaded.Argb, loaded.Width));
        Assert.Equal(stroke.Points.ToArray(), loaded.Points.ToArray());
        Assert.Equal("Neuer Titel", Assert.Single(t.Store.List()).Title);
    }

    [Fact]
    public async Task Failed_save_stays_dirty_and_can_be_retried()
    {
        using var t = new TempStore();
        var note = new Note { Title = "x", Pages = { new NotePage() } };
        t.Store.Save(note);
        var ed = new NoteEditor(note);
        var saver = new AutoSaver(t.Store, ed);
        ed.AddStroke(note.Pages[0], Line(0, 0, 9, 9));
        var blocker = Directory.CreateDirectory(Path.Combine(t.Store.Root, note.Id.ToString("N"), "note.json.tmp"));
        await Assert.ThrowsAnyAsync<Exception>(saver.SaveAsync);
        Assert.True(saver.IsDirty);
        blocker.Delete();
        await saver.SaveAsync();
        Assert.Single(t.Store.Load(note.Id).Pages[0].Strokes);
    }

    [Fact]
    public void Damaged_note_is_listed_and_not_opened_as_empty()
    {
        using var t = new TempStore();
        var note = new Note { Title = "x", Pages = { new NotePage() } };
        t.Store.Save(note);
        var ink = Directory.GetFiles(Path.Combine(t.Store.Root, note.Id.ToString("N"), "ink")).Single();
        File.WriteAllText(ink, "{kaputt");
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        File.Delete(ink);
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        File.WriteAllText(Path.Combine(t.Store.Root, note.Id.ToString("N"), "note.json"), "x");
        Assert.NotNull(Assert.Single(t.Store.List()).Error);
    }
}

using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class FolderTests
{
    private static Note SavedNote(TempStore t, string title)
    {
        var note = new Note { Title = title, Pages = { new NotePage() } };
        t.Store.Save(note);
        return note;
    }

    /// <summary>Wie nach einem Neustart: neu von der Platte gelesen.</summary>
    private static FolderStore Restart(TempStore t) => new(new NoteStore(t.Store.Root));

    private static string FileOf(TempStore t) => Path.Combine(t.Store.Root, "folders.json");

    [Fact]
    public void Note_counts_cover_only_direct_notes_that_still_exist()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var study = folders.Create("Studium", null);
        var math = folders.Create("Mathe", study.Id);
        var empty = folders.Create("Leer", null);
        var a = SavedNote(t, "a");
        var b = SavedNote(t, "b");
        var c = SavedNote(t, "c");
        SavedNote(t, "ohne Notizbuch");
        folders.MoveNote(a.Id, study.Id);
        folders.MoveNote(b.Id, math.Id);
        folders.MoveNote(c.Id, math.Id);
        Directory.Delete(Path.Combine(t.Store.Root, c.Id.ToString("N")), recursive: true); // wie im Papierkorb

        var counts = folders.NoteCounts();
        Assert.Equal(1, counts[study.Id]);
        Assert.Equal(1, counts[math.Id]);
        Assert.False(counts.ContainsKey(empty.Id));
    }

    [Fact]
    public void Structure_and_notes_survive_a_restart()
    {
        using var t = new TempStore();
        var note = SavedNote(t, "a");
        var folders = new FolderStore(t.Store);
        var study = folders.Create(" Studium ", null);
        var math = folders.Create("Mathe", study.Id);
        folders.Create("Archiv", null);
        folders.MoveNote(note.Id, math.Id);

        var again = Restart(t);
        Assert.Null(again.Error);
        Assert.Equal([("Archiv", 0), ("Studium", 0), ("Mathe", 1)], again.Tree().Select(x => (x.Folder.Name, x.Depth)));
        Assert.Equal("Studium › Mathe", again.PathOf(again.FolderOf(note.Id)));

        again.MoveNote(note.Id, null);
        Assert.Null(Restart(t).FolderOf(note.Id));
        Assert.Single(t.Store.List());
    }

    [Fact]
    public void Moving_and_renaming_a_folder_keeps_its_content()
    {
        using var t = new TempStore();
        var note = SavedNote(t, "a");
        var folders = new FolderStore(t.Store);
        var study = folders.Create("Studium", null);
        var math = folders.Create("Mathe", study.Id);
        var archive = folders.Create("Archiv", null);
        folders.MoveNote(note.Id, math.Id);

        folders.Move(study.Id, archive.Id);
        folders.Rename(study.Id, "Uni");

        var again = Restart(t);
        Assert.Equal("Archiv › Uni › Mathe", again.PathOf(again.FolderOf(note.Id)));
        again.Move(study.Id, null);
        Assert.Equal("Uni › Mathe", Restart(t).PathOf(math.Id));
    }

    [Fact]
    public void A_folder_cannot_move_into_itself_or_below()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var a = folders.Create("A", null);
        var b = folders.Create("B", a.Id);
        var c = folders.Create("C", b.Id);
        var before = File.ReadAllBytes(FileOf(t));
        foreach (var target in new[] { a.Id, b.Id, c.Id })
        {
            Assert.False(folders.CanMove(a.Id, target));
            Assert.Throws<RandnotizException>(() => folders.Move(a.Id, target));
        }
        Assert.Throws<RandnotizException>(() => folders.Move(a.Id, Guid.NewGuid()));
        Assert.Equal(before, File.ReadAllBytes(FileOf(t)));
        Assert.True(folders.CanMove(c.Id, a.Id));
    }

    [Fact]
    public void Only_empty_folders_can_be_deleted()
    {
        using var t = new TempStore();
        var note = SavedNote(t, "a");
        var folders = new FolderStore(t.Store);
        var outer = folders.Create("Außen", null);
        var inner = folders.Create("Innen", outer.Id);
        folders.MoveNote(note.Id, inner.Id);
        Assert.Throws<RandnotizException>(() => folders.Delete(outer.Id));
        Assert.Throws<RandnotizException>(() => folders.Delete(inner.Id));
        Assert.Equal(2, Restart(t).Tree().Count);

        folders.MoveNote(note.Id, null);
        Assert.Throws<RandnotizException>(() => folders.Delete(outer.Id));
        folders.Delete(inner.Id);
        folders.Delete(outer.Id);
        Assert.Empty(Restart(t).Tree());
        Assert.Single(t.Store.List());
    }

    [Fact]
    public void A_damaged_note_also_keeps_its_folder_from_being_deleted()
    {
        using var t = new TempStore();
        var note = SavedNote(t, "a");
        var folders = new FolderStore(t.Store);
        var folder = folders.Create("A", null);
        folders.MoveNote(note.Id, folder.Id);
        File.WriteAllText(Path.Combine(t.Store.Root, note.Id.ToString("N"), "note.json"), "x");
        Assert.Throws<RandnotizException>(() => folders.Delete(folder.Id));
    }

    [Fact]
    public void Names_must_be_filled_and_unique_within_one_folder()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var a = folders.Create("A", null);
        var b = folders.Create("B", null);
        var nested = folders.Create("a", b.Id); // woanders erlaubt
        Assert.Throws<RandnotizException>(() => folders.Create("a", null));
        Assert.Throws<RandnotizException>(() => folders.Rename(b.Id, "A"));
        Assert.Throws<RandnotizException>(() => folders.Move(nested.Id, null));
        Assert.Throws<RandnotizException>(() => folders.Rename(a.Id, "  "));
        Assert.Throws<RandnotizException>(() => folders.Create(new string('x', 101), null));
        folders.Rename(a.Id, "a"); // nur andere Schreibweise
        Assert.Equal(["a", "B", "a"], folders.Tree().Select(x => x.Folder.Name));
    }

    [Theory]
    [InlineData("{kaputt")]
    [InlineData("""{"schema":9,"folders":[],"notes":{}}""")]
    [InlineData("""{"schema":1,"folders":[null],"notes":{}}""")]
    [InlineData("""{"schema":1,"folders":[{"id":"11111111-1111-1111-1111-111111111111","name":"A","parentId":"11111111-1111-1111-1111-111111111111"}],"notes":{}}""")]
    [InlineData("""{"schema":1,"folders":[{"id":"11111111-1111-1111-1111-111111111111","name":"A","parentId":"21111111-1111-1111-1111-111111111111"}],"notes":{}}""")]
    public void A_damaged_folder_file_is_reported_and_never_overwritten(string content)
    {
        using var t = new TempStore();
        SavedNote(t, "a");
        File.WriteAllText(FileOf(t), content);
        var folders = new FolderStore(t.Store);
        Assert.NotNull(folders.Error);
        Assert.Throws<RandnotizException>(() => folders.Create("B", null));
        Assert.Equal(content, File.ReadAllText(FileOf(t)));
        Assert.Single(t.Store.List());
    }

    [Fact]
    public void A_failed_write_changes_nothing()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var a = folders.Create("A", null);
        var blocker = Directory.CreateDirectory(FileOf(t) + ".tmp");
        Assert.Throws<RandnotizException>(() => folders.Rename(a.Id, "B"));
        Assert.Equal("A", folders.Find(a.Id)!.Name);
        blocker.Delete();
        folders.Rename(a.Id, "B");
        Assert.Equal("B", Restart(t).Find(a.Id)!.Name);
    }

    /// <summary>PDF, Objekte und Striche bleiben beim Umbenennen und Verschieben Byte für Byte gleich.</summary>
    [Fact]
    public async Task Renaming_and_moving_a_note_keeps_its_content()
    {
        using var t = new TempStore();
        var note = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        var editor = new NoteEditor(note);
        editor.AddStroke(note.Pages[0], Line(0, 0, 100, 100));
        editor.AddObjects(note.Pages[1], [PageObject.Create(note.Pages[2].Background!, new(10, 20, 30, 40))]);
        t.Store.Save(note);
        var before = Files(t, note);

        var folders = new FolderStore(t.Store);
        folders.MoveNote(note.Id, folders.Create("A", null).Id);
        Assert.Equal(before, Files(t, note));

        t.Store.Rename(note.Id, "  Neuer Titel ");
        var after = Files(t, note);
        Assert.Equal(before.Where(f => !f.Key.EndsWith("note.json")), after.Where(f => !f.Key.EndsWith("note.json")));
        var loaded = new NoteStore(t.Store.Root).Load(note.Id);
        Assert.Equal("Neuer Titel", loaded.Title);
        Assert.Equal(note.Pages.Select(p => p.Id), loaded.Pages.Select(p => p.Id));
        Assert.Equal(note.Pages[1].Objects.ToArray(), loaded.Pages[1].Objects.ToArray());
        Assert.Throws<RandnotizException>(() => t.Store.Rename(note.Id, " "));

        // Danach lässt sich die Notiz normal weiterbearbeiten und speichern.
        var next = new NoteEditor(loaded);
        var saver = new AutoSaver(t.Store, next);
        next.AddStroke(loaded.Pages[0], Line(5, 5, 50, 50));
        await saver.SaveAsync();
        Assert.Equal(("Neuer Titel", 2), (t.Store.Load(note.Id).Title, t.Store.Load(note.Id).Pages[0].Strokes.Length));
        Assert.Equal("A", folders.PathOf(folders.FolderOf(note.Id)));
    }

    private static SortedDictionary<string, string> Files(TempStore t, Note note)
        => new(Directory.GetFiles(Path.Combine(t.Store.Root, note.Id.ToString("N")), "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f))));
}

using System.IO.Compression;
using System.Text.Json;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Papierkorb (ab 0.12.0): Löschen, Wiederherstellen, endgültiges Löschen, Neustart, Unterbrechungen, Rückgängig und Sicherung.</summary>
public class TrashTests
{
    /// <summary>Sammlung mit der gemischten Notiz (alle Werkzeuge, PDF/Bild, Objekte, Muster, Seitengrößen) in einem Ordner.</summary>
    private sealed class Setup : IDisposable
    {
        public TempStore Temp { get; } = new();
        public NoteStore Store => Temp.Store;
        public FolderStore Folders { get; private set; }
        public Trash Trash { get; private set; }
        public Note Mixed { get; }
        public NoteFolder Folder { get; }

        public Setup()
        {
            Mixed = TestNotes.Mixed(Temp);
            Folders = new FolderStore(Store);
            Folder = Folders.Create("Studium", null);
            Folders.MoveNote(Mixed.Id, Folder.Id);
            Trash = new Trash(Store);
        }

        /// <summary>Wie ein vollständiger Neustart: alles neu von der Platte, vorher Aufräumen nach Abstürzen.</summary>
        public void Restart()
        {
            var store = new NoteStore(Store.Root);
            Trash.Recover(store);
            Folders = new FolderStore(store);
            Trash = new Trash(store);
        }

        public NoteStore FreshStore => new(Store.Root);

        public TrashEntry TrashPage(int index)
        {
            var note = Store.Load(Mixed.Id);
            var page = note.Pages[index];
            var replacement = note.Pages.Count == 1 ? NotePage.Blank(page.Background is null ? page.Paper : PaperPattern.Plain) : null;
            return Trash.TrashPage(note, page, Folders, replacement);
        }

        public void Dispose() => Temp.Dispose();
    }

    private static string Contents(Note note) => string.Join("\n", note.Pages.Select(TestNotes.Content));

    private static Dictionary<string, string> Files(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), f => BackupFormat.HashOf(File.ReadAllBytes(f)));

    // --- Ganze Notiz ---

    [Fact]
    public void Trashed_note_leaves_the_collection_and_comes_back_complete_after_restart()
    {
        using var s = new Setup();
        var before = Files(Path.Combine(s.Store.Root, s.Mixed.Id.ToString("N")));
        var content = Contents(s.Store.Load(s.Mixed.Id));

        var entry = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Assert.Empty(s.Store.List());                              // nicht mehr in Übersicht, Suche, Export
        Assert.False(s.Store.Exists(s.Mixed.Id));
        Assert.Equal((TrashKind.Note, "Gemischt", 6, "Studium"), (entry.Kind, entry.NoteTitle, entry.PageCount, entry.FolderPath));

        s.Restart();
        var item = Assert.Single(s.Trash.List());
        Assert.Equal(entry, item.Entry);
        Assert.Equal(TrashSituation.Ready, s.Trash.Check(item.Id));
        var result = s.Trash.Restore(item.Id, TrashRestoreMode.InPlace, s.Folders);

        Assert.Equal((s.Mixed.Id, false), (result.NoteId, result.FolderMissing));
        Assert.Empty(s.Trash.List());
        Assert.Equal(before, Files(Path.Combine(s.Store.Root, s.Mixed.Id.ToString("N")))); // Byte für Byte
        s.Restart();
        Assert.Equal(content, Contents(s.FreshStore.Load(s.Mixed.Id)));
        Assert.Equal(s.Folder.Id, s.Folders.FolderOf(s.Mixed.Id));
    }

    [Fact]
    public void Restored_note_follows_its_renamed_and_moved_folder_and_falls_back_when_it_is_gone()
    {
        using var s = new Setup();
        var other = s.Folders.Create("Archiv", null);
        s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        s.Folders.Rename(s.Folder.Id, "Uni");
        s.Folders.Move(s.Folder.Id, other.Id);
        var first = s.Trash.Restore(s.Trash.List()[0].Id, TrashRestoreMode.InPlace, s.Folders);
        Assert.False(first.FolderMissing);
        Assert.Equal("Archiv › Uni", s.Folders.PathOf(s.Folders.FolderOf(s.Mixed.Id)));

        s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Assert.True(s.Folders.IsEmpty(s.Folder.Id));               // eine gelöschte Notiz hält den Ordner nicht fest
        s.Folders.Delete(s.Folder.Id);
        var second = s.Trash.Restore(s.Trash.List()[0].Id, TrashRestoreMode.InPlace, s.Folders);
        Assert.True(second.FolderMissing);
        s.Restart();
        Assert.Null(s.Folders.FolderOf(s.Mixed.Id));               // „Alle Notizen“
        Assert.Single(s.FreshStore.List());
    }

    [Fact]
    public void Renamed_note_keeps_its_identity_and_same_title_is_not_the_same_note()
    {
        using var s = new Setup();
        s.Store.Rename(s.Mixed.Id, "Neuer Titel");
        var twin = new Note { Title = "Neuer Titel", Pages = { new NotePage() } };
        s.Store.Save(twin);
        var entry = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Assert.Equal(s.Mixed.Id, entry.NoteId);
        Assert.Equal(TrashSituation.Ready, s.Trash.Check(entry.Id)); // der gleichnamige Zwilling stört nicht
        s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);
        Assert.Equal(2, s.Store.List().Count);
        Assert.Equal(6, s.Store.Load(s.Mixed.Id).Pages.Count);
    }

    // --- Einzelne Seiten ---

    [Fact]
    public void Every_kind_of_page_comes_back_complete_at_its_place_after_restart()
    {
        for (var index = 0; index < 6; index++)
        {
            using var s = new Setup();
            var original = s.Store.Load(s.Mixed.Id);
            var expected = TestNotes.Content(original.Pages[index]);
            var pageId = original.Pages[index].Id;

            var entry = s.TrashPage(index);
            var after = s.FreshStore.Load(s.Mixed.Id);
            Assert.Equal(5, after.Pages.Count);
            Assert.DoesNotContain(after.Pages, p => p.Id == pageId);
            Assert.False(File.Exists(s.Store.InkPath(s.Mixed.Id, pageId)));   // nichts Gelöschtes bleibt in der aktiven Notiz
            Assert.Equal(index + 1, entry.PageNumber);

            s.Restart();
            var item = Assert.Single(s.Trash.List());
            Assert.Equal(TrashSituation.Ready, s.Trash.Check(item.Id));
            var result = s.Trash.Restore(item.Id, TrashRestoreMode.InPlace, s.Folders);
            Assert.Equal(index + 1, result.PageNumber);

            s.Restart();
            var restored = s.FreshStore.Load(s.Mixed.Id);
            Assert.Equal(Contents(original), Contents(restored));
            Assert.Equal(original.Pages.Select(p => p.Id), restored.Pages.Select(p => p.Id));
            Assert.Equal(original.Pages[index].Strokes.Select(x => x.Id), restored.Pages[index].Strokes.Select(x => x.Id));
            Assert.Equal(expected, TestNotes.Content(restored.Pages[index]));
            Assert.Empty(s.Trash.List());
        }
    }

    [Fact]
    public void Restored_page_is_individually_editable_and_exportable()
    {
        using var s = new Setup();
        var entry = s.TrashPage(1);
        s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);
        var note = s.FreshStore.Load(s.Mixed.Id);
        var editor = new NoteEditor(note);
        editor.BeginErase(note.Pages[1]);
        Assert.True(editor.Erase(new(350, 90, 1), new(350, 110, 1), 10));
        editor.EndErase();
        editor.AddStroke(note.Pages[1], Line(100, 500, 600, 500));
        s.Store.Save(note);
        Assert.Equal(6, s.FreshStore.Load(s.Mixed.Id).Pages[1].Strokes.Length);
        var pdf = Path.Combine(s.Temp.Dir, "export.pdf");
        PdfExporter.Export(s.Store, note, pdf);
        using var check = ImportFile.Open(pdf);
        Assert.Equal(6, check.PageSizes.Count);
    }

    [Fact]
    public void Position_rule_follows_the_old_neighbours()
    {
        var pages = Enumerable.Range(0, 5).Select(_ => new NotePage()).ToList();
        TrashEntry Entry(int number, NotePage? previous, NotePage? next)
            => new() { Kind = TrashKind.Page, PageId = Guid.NewGuid(), PageNumber = number, PreviousPageId = previous?.Id, NextPageId = next?.Id };

        Assert.Equal(3, Trash.InsertIndex(Entry(2, pages[2], pages[0]), pages));   // hinter die alte Vorgängerin, auch wenn umsortiert
        Assert.Equal(1, Trash.InsertIndex(Entry(4, new NotePage(), pages[1]), pages)); // Vorgängerin weg: vor die alte Nachfolgerin
        Assert.Equal(3, Trash.InsertIndex(Entry(4, new NotePage(), new NotePage()), pages)); // beide weg: alte Nummer
        Assert.Equal(5, Trash.InsertIndex(Entry(9, null, null), pages));            // höchstens ans Ende
        Assert.Equal(4, Trash.InsertIndex(Entry(1, null, pages[4]), pages));       // erste Seite: vor die alte Nachfolgerin
    }

    [Fact]
    public void Page_goes_back_between_its_neighbours_after_reordering_renaming_and_moving_the_note()
    {
        using var s = new Setup();
        var original = s.Store.Load(s.Mixed.Id);
        var (previous, deleted, next) = (original.Pages[2].Id, original.Pages[3].Id, original.Pages[4].Id);
        var entry = s.TrashPage(3);

        var note = s.Store.Load(s.Mixed.Id);
        var editor = new NoteEditor(note);
        editor.MovePage(note.Pages.First(p => p.Id == previous), 0);
        editor.MovePage(note.Pages.First(p => p.Id == next), 4);
        editor.Rename("Umbenannt");
        s.Store.Save(note);
        s.Folders.MoveNote(s.Mixed.Id, null);

        s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);
        var ids = s.FreshStore.Load(s.Mixed.Id).Pages.Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf(previous) + 1, ids.IndexOf(deleted));
        Assert.Equal("Umbenannt", s.FreshStore.Load(s.Mixed.Id).Title);
        Assert.Null(s.Folders.FolderOf(s.Mixed.Id));                // eine Seite verschiebt die Notiz nicht
    }

    [Fact]
    public void Last_page_leaves_an_empty_page_and_the_untouched_one_goes_away_on_restore()
    {
        using var s = new Setup();
        var note = new Note { Title = "Eine Seite", Pages = { NotePage.Blank(new PaperPattern(PaperKind.Lined)) } };
        new NoteEditor(note).AddStroke(note.Pages[0], Line(10, 10, 300, 300));
        s.Store.Save(note);
        var page = note.Pages[0];
        var replacement = NotePage.Blank(page.Paper);

        var entry = s.Trash.TrashPage(note, page, s.Folders, replacement);
        var after = s.FreshStore.Load(note.Id);
        var empty = Assert.Single(after.Pages);
        Assert.Equal((replacement.Id, 0, PaperKind.Lined), (empty.Id, empty.Strokes.Length, empty.Paper.Kind));
        Assert.Contains(s.Store.List(), n => n.Id == note.Id);       // die Notiz bleibt

        s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);
        var restored = Assert.Single(s.FreshStore.Load(note.Id).Pages);
        Assert.Equal(page.Id, restored.Id);
        Assert.False(File.Exists(s.Store.InkPath(note.Id, replacement.Id)));
    }

    [Fact]
    public void Written_on_or_changed_replacement_page_is_kept()
    {
        foreach (var change in new Action<NoteEditor, NotePage>[]
                 {
                     (e, p) => e.AddStroke(p, Line(10, 10, 50, 50)),
                     (e, p) => e.SetPaper(p, new PaperPattern(PaperKind.Grid)),
                 })
        {
            using var s = new Setup();
            var note = new Note { Title = "Eine Seite", Pages = { new NotePage() } };
            s.Store.Save(note);
            var page = note.Pages[0];
            var replacement = NotePage.Blank(page.Paper);
            var entry = s.Trash.TrashPage(note, page, s.Folders, replacement);

            var current = s.Store.Load(note.Id);
            change(new NoteEditor(current), current.Pages[0]);
            s.Store.Save(current);
            s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);
            Assert.Equal([page.Id, replacement.Id], s.FreshStore.Load(note.Id).Pages.Select(p => p.Id));
        }
    }

    [Fact]
    public void Page_of_a_missing_note_becomes_a_new_note_and_page_of_a_trashed_note_asks()
    {
        using var s = new Setup();
        var page = s.TrashPage(2);
        var note = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Assert.Equal(TrashSituation.NoteInTrash, s.Trash.Check(page.Id));

        s.Trash.Delete(note.Id);
        Assert.Equal(TrashSituation.NoteMissing, s.Trash.Check(page.Id));
        Assert.Throws<InvalidOperationException>(() => s.Trash.Restore(page.Id, TrashRestoreMode.InPlace, s.Folders));
        var result = s.Trash.Restore(page.Id, TrashRestoreMode.AsNewNote, s.Folders);

        var created = s.FreshStore.Load(result.NoteId);
        Assert.NotEqual(s.Mixed.Id, created.Id);
        Assert.Equal("Gemischt", created.Title);
        Assert.Equal(TestNotes.Content(s.Mixed.Pages[2]), TestNotes.Content(Assert.Single(created.Pages)));
        Assert.Equal(s.Folder.Id, s.Folders.FolderOf(created.Id));  // Ordner der alten Notiz
        using var renderer = new BackgroundRenderer(s.Store);
        Assert.NotNull(renderer.Render(created.Id, created.Pages[0], .2));
    }

    [Fact]
    public void Active_same_identity_is_only_restored_as_independent_copy()
    {
        using var s = new Setup();
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        var pageEntry = s.TrashPage(1);
        var restoredId = s.Mixed.Pages[1].Id;
        using (var session = RestoreSession.Open(s.Store, s.Folders, backup)) // ersetzt die Notiz durch die Fassung mit der Seite
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => true));
        Assert.Equal(TrashSituation.ActiveExists, s.Trash.Check(pageEntry.Id));
        var before = Contents(s.FreshStore.Load(s.Mixed.Id));

        var copy = s.Trash.Restore(pageEntry.Id, TrashRestoreMode.AsCopy, s.Folders);
        var note = s.FreshStore.Load(s.Mixed.Id);
        Assert.Equal(7, note.Pages.Count);
        Assert.NotEqual(restoredId, copy.PageId);
        Assert.Equal(TestNotes.Content(note.Pages[1]), TestNotes.Content(note.Pages.Single(p => p.Id == copy.PageId)));
        Assert.Contains(note.Pages, p => p.Id == restoredId);       // die aktive Seite ist unverändert da
        Assert.Equal(before, Contents(new Note { Pages = [.. note.Pages.Where(p => p.Id != copy.PageId)] }));

        var noteEntry = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        using (var session = RestoreSession.Open(s.Store, s.Folders, backup))
            session.Apply(session.TrashedNotes.ToDictionary(c => c.Current.Id, _ => true));
        Assert.Equal(TrashSituation.ActiveExists, s.Trash.Check(noteEntry.Id));
        var noteCopy = s.Trash.Restore(noteEntry.Id, TrashRestoreMode.AsCopy, s.Folders);
        Assert.NotEqual(s.Mixed.Id, noteCopy.NoteId);
        Assert.Equal(2, s.Store.List().Count);
        var a = s.FreshStore.Load(s.Mixed.Id);
        var b = s.FreshStore.Load(noteCopy.NoteId);
        Assert.Empty(a.Pages.Select(p => p.Id).Intersect(b.Pages.Select(p => p.Id)));
        Assert.Empty(a.Pages.SelectMany(p => p.Strokes).Select(x => x.Id).Intersect(b.Pages.SelectMany(p => p.Strokes).Select(x => x.Id)));
    }

    // --- Kopien und gemeinsame Vorlagen ---

    [Fact]
    public void Duplicated_pages_and_shared_sources_stay_independent_through_trash_and_final_delete()
    {
        using var s = new Setup();
        var note = s.Store.Load(s.Mixed.Id);
        var editor = new NoteEditor(note);
        var copy = editor.DuplicatePage(note.Pages[0]);              // PDF-Vorlage gemeinsam
        var gridCopy = editor.DuplicatePage(note.Pages[4]);          // Objekte mit gemeinsamen Vorlagen (Seite 4 ist jetzt die karierte)
        editor.AddStroke(copy, Line(20, 20, 400, 20));
        s.Store.Save(note);
        var pdfAsset = note.Pages[0].Background!.Asset;
        var copyContent = TestNotes.Content(copy);

        var original = s.Trash.TrashPage(note, note.Pages[0], s.Folders, null);
        note = s.FreshStore.Load(s.Mixed.Id);
        var copyEntry = s.Trash.TrashPage(note, note.Pages.First(p => p.Id == copy.Id), s.Folders, null);
        note = s.FreshStore.Load(s.Mixed.Id);
        var gridEntry = s.Trash.TrashPage(note, note.Pages.First(p => p.Id == gridCopy.Id), s.Folders, null);

        s.Trash.Delete(original.Id);                                // endgültig: nur dieser Eintrag
        Assert.True(File.Exists(s.Store.AssetPath(s.Mixed.Id, pdfAsset)));
        var restored = s.Trash.Restore(copyEntry.Id, TrashRestoreMode.InPlace, s.Folders);
        s.Trash.Delete(gridEntry.Id);

        note = s.FreshStore.Load(s.Mixed.Id);
        Assert.Equal(copyContent, TestNotes.Content(note.Pages.First(p => p.Id == restored.PageId)));
        using var renderer = new BackgroundRenderer(s.Store);
        foreach (var page in note.Pages)
        {
            Assert.All(page.Objects, o => Assert.True(File.Exists(s.Store.AssetPath(note.Id, o.Source.Asset))));
            if (page.Background is not null) Assert.NotNull(renderer.Render(note.Id, page, .2));
        }
        Assert.Equal(6, note.Pages.Count);
        Assert.Empty(s.Trash.List());
    }

    [Fact]
    public void Shared_source_file_is_not_stored_twice_where_links_work()
    {
        using var s = new Setup();
        var pdf = s.Store.Load(s.Mixed.Id).Pages[0].Background!.Asset;
        var entry = s.TrashPage(0);
        var inTrash = s.Trash.ContentOf(entry.Id).AssetPath(s.Mixed.Id, pdf);
        Assert.Equal(File.ReadAllBytes(s.Store.AssetPath(s.Mixed.Id, pdf)), File.ReadAllBytes(inTrash));
        if (!OperatingSystem.IsWindows()) Assert.Equal(2, LinkCount(inTrash));
    }

    private static int LinkCount(string path)
    {
        using var stat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("stat", ["-c", "%h", path]) { RedirectStandardOutput = true })!;
        var output = stat.StandardOutput.ReadToEnd();
        stat.WaitForExit();
        return int.Parse(output.Trim());
    }

    // --- Endgültig löschen ---

    [Fact]
    public void Final_delete_touches_only_the_confirmed_entries()
    {
        using var s = new Setup();
        var other = new Note { Title = "Andere", Pages = { new NotePage(), new NotePage() } };
        s.Store.Save(other);
        var a = s.TrashPage(1);
        var b = s.Trash.TrashPage(other, other.Pages[0], s.Folders, null);
        var active = Files(s.Store.Root).Where(f => !f.Key.StartsWith(Trash.DirName)).ToDictionary();

        s.Trash.Delete(a.Id);
        Assert.Equal([b.Id], s.Trash.List().Select(i => i.Id));
        var c = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Assert.Equal(0, s.Trash.DeleteAll([b.Id]));                 // nur die bestätigten, c kam danach
        Assert.Equal([c.Id], s.Trash.List().Select(i => i.Id));
        Assert.Equal(active.Where(f => !f.Key.StartsWith(s.Mixed.Id.ToString("N"))), Files(s.Store.Root).Where(f => !f.Key.StartsWith(Trash.DirName)));
        Assert.Equal(0, s.Trash.DeleteAll([.. s.Trash.List().Select(i => i.Id)]));
        s.Restart();
        Assert.Empty(s.Trash.List());
        Assert.Single(s.FreshStore.List());
    }

    // --- Unterbrechungen ---

    [Fact]
    public void Interrupted_page_removal_keeps_the_page_and_drops_the_entry()
    {
        using var s = new Setup();
        var entry = s.TrashPage(2);
        var dir = s.Trash.EntryDir(entry.Id);
        // Zustand kurz vor dem Austausch von note.json: Eintrag mit Markierung, Notiz noch mit der Seite.
        File.WriteAllText(Path.Combine(dir, "pending.json"), JsonSerializer.Serialize(new { action = "Remove", targetNote = s.Mixed.Id, targetPage = entry.PageId }));
        var full = s.Mixed;
        s.Store.Save(full);
        Assert.Empty(s.Trash.List());                               // in Arbeit: nicht zu sehen
        s.Restart();
        Assert.Empty(s.Trash.List());
        Assert.False(Directory.Exists(dir));
        Assert.Equal(6, s.FreshStore.Load(s.Mixed.Id).Pages.Count);
    }

    [Fact]
    public void Interrupted_page_removal_after_the_switch_keeps_the_entry()
    {
        using var s = new Setup();
        var entry = s.TrashPage(2);
        File.WriteAllText(Path.Combine(s.Trash.EntryDir(entry.Id), "pending.json"),
            JsonSerializer.Serialize(new { action = "Remove", targetNote = s.Mixed.Id, targetPage = entry.PageId }));
        s.Restart();
        Assert.Equal([entry.Id], s.Trash.List().Select(i => i.Id));
        Assert.Equal(5, s.FreshStore.Load(s.Mixed.Id).Pages.Count);
    }

    [Fact]
    public void Interrupted_restore_is_finished_or_undone_by_the_note_state()
    {
        using var s = new Setup();
        var entry = s.TrashPage(2);
        var marker = Path.Combine(s.Trash.EntryDir(entry.Id), "pending.json");
        File.WriteAllText(marker, JsonSerializer.Serialize(new { action = "Restore", targetNote = s.Mixed.Id, targetPage = entry.PageId }));
        s.Restart();                                                // note.json ohne die Seite: Eintrag bleibt
        Assert.Equal([entry.Id], s.Trash.List().Select(i => i.Id));

        File.WriteAllText(marker, JsonSerializer.Serialize(new { action = "Restore", targetNote = s.Mixed.Id, targetPage = entry.PageId }));
        s.Store.Save(s.Mixed);                                      // note.json schon mit der Seite
        s.Restart();
        Assert.Empty(s.Trash.List());
        Assert.Equal(6, s.FreshStore.Load(s.Mixed.Id).Pages.Count);
    }

    [Fact]
    public void Empty_shell_of_a_whole_note_is_removed_and_never_shown()
    {
        using var s = new Setup();
        var entry = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
        Directory.Move(Path.Combine(s.Trash.EntryDir(entry.Id), s.Mixed.Id.ToString("N")), Path.Combine(s.Store.Root, s.Mixed.Id.ToString("N")));
        Assert.Empty(s.Trash.List());
        s.Restart();
        Assert.False(Directory.Exists(s.Trash.EntryDir(entry.Id)));
        Assert.Single(s.FreshStore.List());
    }

    [Fact]
    public void Failed_write_leaves_note_and_trash_unchanged()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // Schreibschutz per Dateirechten
        using var s = new Setup();
        var noteDir = Path.Combine(s.Store.Root, s.Mixed.Id.ToString("N"));
        var before = Files(noteDir);
        File.SetUnixFileMode(noteDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var e = Assert.Throws<RandnotizException>(() => s.TrashPage(1));
            Assert.Contains("bleibt in der Notiz", e.Message);
            Assert.Empty(s.Trash.List());
            Assert.Equal(before, Files(noteDir));

            // Ganze Notiz: Umbenennen scheitert am schreibgeschützten Notizordner (Elternordner).
            File.SetUnixFileMode(s.Store.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Throws<RandnotizException>(() => s.Trash.TrashNote(s.Mixed.Id, s.Folders));
        }
        finally
        {
            File.SetUnixFileMode(s.Store.Root, (UnixFileMode)0b111_000_000);
            File.SetUnixFileMode(noteDir, (UnixFileMode)0b111_000_000);
        }
        Assert.Equal(before, Files(noteDir));
        s.Restart();
        Assert.Empty(s.Trash.List());
        Assert.Equal(6, s.FreshStore.Load(s.Mixed.Id).Pages.Count);
    }

    [Fact]
    public void Failed_restore_keeps_the_entry_and_the_note()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var s = new Setup();
        var entry = s.TrashPage(1);
        var noteDir = Path.Combine(s.Store.Root, s.Mixed.Id.ToString("N"));
        var before = Files(noteDir);
        File.SetUnixFileMode(noteDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var e = Assert.Throws<RandnotizException>(() => s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders));
            Assert.Contains("bleibt im Papierkorb", e.Message);
        }
        finally { File.SetUnixFileMode(noteDir, (UnixFileMode)0b111_000_000); }
        Assert.Equal(before, Files(noteDir));
        Assert.Equal([entry.Id], s.Trash.List().Select(i => i.Id));
        s.Restart();
        Assert.Equal([entry.Id], s.Trash.List().Select(i => i.Id));
        s.Trash.Restore(entry.Id, TrashRestoreMode.InPlace, s.Folders);  // der nächste Versuch klappt
        Assert.Equal(6, s.FreshStore.Load(s.Mixed.Id).Pages.Count);
    }

    // --- Rückgängig ---

    [Fact]
    public void Undo_never_touches_or_revives_a_trashed_page()
    {
        using var s = new Setup();
        var note = s.Store.Load(s.Mixed.Id);
        var editor = new NoteEditor(note);
        var (a, b, c) = (note.Pages[1], note.Pages[2], note.Pages[3]);
        editor.AddStroke(a, Line(10, 900, 300, 900));
        editor.AddStroke(b, Line(10, 900, 300, 900));
        var copy = editor.DuplicatePage(b);
        editor.MovePage(c, 0);                                      // c stand hinter b bzw. jetzt hinter der Kopie
        editor.AddStroke(copy, Line(10, 950, 300, 950));
        s.Store.Save(note);
        var countBefore = note.Pages.Count;

        s.Trash.TrashPage(note, copy, s.Folders, null);
        editor.RemoveTrashedPage(copy, null);
        Assert.DoesNotContain(copy, note.Pages);

        // Übrig: Strich auf a, Strich auf b, Umsortieren von c. Kopieren und der Strich auf der Kopie entfallen.
        Assert.Equal(c, editor.Undo());
        Assert.Equal([a.Id, b.Id, c.Id], note.Pages.Skip(1).Take(3).Select(p => p.Id));
        Assert.Equal(b, editor.Undo());
        Assert.Equal(a, editor.Undo());
        Assert.Null(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.Equal(countBefore - 1, note.Pages.Count);
        Assert.DoesNotContain(note.Pages, p => p.Id == copy.Id);
    }

    [Fact]
    public void Undo_of_an_unfinished_stroke_goes_to_the_trash_with_the_page()
    {
        using var s = new Setup();
        var note = s.Store.Load(s.Mixed.Id);
        var editor = new NoteEditor(note);
        var page = note.Pages[5];
        editor.AddStroke(page, Line(10, 10, 200, 10));               // „letzter Strich“ vor dem Löschen
        s.Store.Save(note);
        var entry = s.Trash.TrashPage(note, page, s.Folders, null);
        editor.RemoveTrashedPage(page, null);
        Assert.False(editor.CanUndo);
        var inTrash = s.Trash.ContentOf(entry.Id).Load(s.Mixed.Id).Pages.Single();
        Assert.Single(inTrash.Strokes);
    }

    // --- Sicherung ---

    [Fact]
    public void Backup_carries_the_trash_back_into_the_trash_without_duplicates()
    {
        using var s = new Setup();
        var other = new Note { Title = "Zweite", Pages = { new NotePage() } };
        s.Store.Save(other);
        var page = s.TrashPage(3);
        var note = s.Trash.TrashNote(other.Id, s.Folders);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        using (var zip = ZipFile.OpenRead(backup))
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith($"trash/{page.Id:N}/{s.Mixed.Id:N}/assets/"));

        // In eine leere Sammlung
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var existing = new Note { Title = "Hier schon", Pages = { new NotePage() } };
        t.Store.Save(existing);
        var ownPage = new Trash(t.Store).TrashPage(existing, existing.Pages[0], folders, new NotePage());
        for (var round = 0; round < 2; round++)
        {
            using var session = RestoreSession.Open(t.Store, folders, backup);
            Assert.Equal(round == 0 ? (2, 0) : (0, 2), (session.NewTrashEntries, session.SameTrashEntries));
            session.Apply(session.Conflicts.Concat(session.TrashedNotes).ToDictionary(c => c.Current.Id, _ => false));
        }
        var trash = new Trash(new NoteStore(t.Store.Root));
        Assert.Equal(3, trash.List().Count);                         // eigener Eintrag bleibt, keine Doppel
        Assert.Contains(trash.List(), i => i.Id == ownPage.Id);
        Assert.Equal(["Gemischt", "Hier schon"], new NoteStore(t.Store.Root).List().Select(n => n.Title).Order()); // aktive Notiz aus der Sicherung + eigene
        Assert.Equal(TrashSituation.Ready, trash.Check(page.Id));     // die aktive Fassung der Sicherung hat die Seite nicht
    }

    [Fact]
    public void Trash_entries_never_change_active_notes_and_keep_their_folder()
    {
        using var s = new Setup();
        var page = s.TrashPage(3);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);

        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var local = folders.Create("Studium", null);                // gleicher Weg, andere Kennung
        using (var session = RestoreSession.Open(t.Store, folders, backup))
            session.Apply(new Dictionary<Guid, bool>());
        var trash = new Trash(new NoteStore(t.Store.Root));
        var entry = Assert.Single(trash.List()).Entry!;
        Assert.Equal(local.Id, entry.FolderId);                      // Ordner der Sicherung -> Ordner hier
        var active = Files(Path.Combine(t.Store.Root, s.Mixed.Id.ToString("N")));
        Assert.Equal(TrashSituation.Ready, trash.Check(page.Id));
        Assert.Equal(5, new NoteStore(t.Store.Root).Load(s.Mixed.Id).Pages.Count);
        Assert.Equal(active, Files(Path.Combine(t.Store.Root, s.Mixed.Id.ToString("N"))));
    }

    [Fact]
    public void Different_versions_of_the_same_page_are_both_kept()
    {
        using var s = new Setup();
        var first = s.TrashPage(1);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        s.Trash.Restore(first.Id, TrashRestoreMode.InPlace, s.Folders);
        var note = s.Store.Load(s.Mixed.Id);
        new NoteEditor(note).AddStroke(note.Pages[1], Line(5, 5, 50, 50));
        s.Store.Save(note);
        var second = s.TrashPage(1);

        using (var session = RestoreSession.Open(s.Store, s.Folders, backup))
        {
            Assert.Equal((1, 0), (session.NewTrashEntries, session.SameTrashEntries));
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => false));
        }
        var items = s.Trash.List();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.Id == second.Id);
        Assert.Contains(items, i => i.Id == first.Id);               // Kennung war wieder frei
        Assert.Equal([4, 5], items.Select(i => s.Trash.ContentOf(i.Id).Load(s.Mixed.Id).Pages[0].Strokes.Length).Order());
    }

    [Fact]
    public void Same_entry_id_with_other_content_gets_a_new_id()
    {
        using var s = new Setup();
        var entry = s.TrashPage(1);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        // Gleiche Eintragskennung, anderer Inhalt (künstlich)
        var content = s.Trash.ContentOf(entry.Id);
        var inTrash = content.Load(s.Mixed.Id);
        new NoteEditor(inTrash).AddStroke(inTrash.Pages[0], Line(1, 1, 30, 30));
        content.Save(inTrash);

        using (var session = RestoreSession.Open(s.Store, s.Folders, backup))
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => false));
        var items = s.Trash.List();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.Id == entry.Id);
        Assert.All(items, i => Assert.Equal(i.Id, i.Entry!.Id));
    }

    [Fact]
    public void Active_note_from_backup_that_is_trashed_here_is_asked_for()
    {
        foreach (var take in new[] { true, false })
        {
            using var s = new Setup();
            var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
            BackupWriter.Write(s.Store, s.Folders, backup);
            var entry = s.Trash.TrashNote(s.Mixed.Id, s.Folders);
            using (var session = RestoreSession.Open(s.Store, s.Folders, backup))
            {
                Assert.Empty(session.NewNotes);
                var asked = Assert.Single(session.TrashedNotes);
                Assert.True(asked.InTrash);
                Assert.Equal((s.Mixed.Id, "Gemischt", 6), (asked.Current.Id, asked.Current.Title, asked.Current.PageCount));
                Assert.Throws<InvalidOperationException>(() => session.Apply(new Dictionary<Guid, bool>()));
                session.Apply(new Dictionary<Guid, bool> { [s.Mixed.Id] = take });
            }
            Assert.Equal(take, s.FreshStore.Exists(s.Mixed.Id));
            Assert.Equal([entry.Id], s.Trash.List().Select(i => i.Id)); // der Eintrag bleibt in jedem Fall
            if (take) Assert.Equal(s.Folder.Id, new FolderStore(s.FreshStore).FolderOf(s.Mixed.Id));
        }
    }

    [Fact]
    public void Backup_without_trash_keeps_old_format_and_leaves_the_trash_alone()
    {
        using var s = new Setup();
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        Assert.Equal(BackupFormat.SchemaWithPaper, ReadSchema(backup)); // ohne Einträge: Version 3, für 0.8.0 bis 0.11.0 lesbar

        var entry = s.TrashPage(2);
        var trashFiles = Files(s.Trash.Dir);
        using (var session = RestoreSession.Open(s.Store, s.Folders, backup))
        {
            Assert.Equal((0, 0), (session.NewTrashEntries, session.SameTrashEntries));
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => true));
        }
        Assert.Equal(trashFiles, Files(s.Trash.Dir));
        Assert.Equal(TrashSituation.ActiveExists, s.Trash.Check(entry.Id)); // die alte Fassung hat die Seite wieder

        var withTrash = Path.Combine(s.Temp.Dir, "c.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, withTrash);
        Assert.Equal(BackupFormat.SchemaWithTrash, ReadSchema(withTrash));
    }

    [Fact]
    public void Interrupted_backup_restore_takes_the_new_trash_entries_back()
    {
        using var s = new Setup();
        s.TrashPage(2);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);

        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        using (var session = RestoreSession.Open(t.Store, folders, backup))
        {
            var steps = 0;
            session.Transaction.BeforeStep = () => { if (++steps == 5) throw new IOException("Datenträger voll"); };
            Assert.Throws<RandnotizException>(() => session.Apply(new Dictionary<Guid, bool>()));
        }
        Assert.Empty(new Trash(new NoteStore(t.Store.Root)).List());
        Assert.Empty(new NoteStore(t.Store.Root).List());
    }

    [Fact]
    public void Damaged_trash_entry_is_reported_and_left_out_of_the_backup()
    {
        using var s = new Setup();
        var entry = s.TrashPage(2);
        File.Delete(Directory.EnumerateFiles(Path.Combine(s.Trash.EntryDir(entry.Id), s.Mixed.Id.ToString("N"), "ink")).Single());
        var damaged = Assert.Single(BackupWriter.FindDamaged(s.Store));
        Assert.Equal(entry.Id, damaged.Id);
        Assert.StartsWith("Papierkorb:", damaged.Title);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup, new HashSet<Guid> { entry.Id });
        Assert.Equal(BackupFormat.SchemaWithPaper, ReadSchema(backup));
    }

    [Fact]
    public void Trash_files_outside_the_schema_are_rejected()
    {
        using var s = new Setup();
        s.TrashPage(2);
        var backup = Path.Combine(s.Temp.Dir, "b.randnotiz");
        BackupWriter.Write(s.Store, s.Folders, backup);
        Assert.Matches("^trash/[0-9a-f]{32}/entry\\.json$", "trash/" + new string('a', 32) + "/entry.json");
        Assert.Null(BackupFormat.TrashOf("trash/" + new string('a', 32) + "/../x/entry.json"));
        Assert.Null(BackupFormat.TrashOf("trash/" + new string('a', 32) + "/other.json"));
        Assert.NotNull(BackupFormat.TrashOf("trash/" + new string('a', 32) + "/" + new string('b', 32) + "/note.json"));
    }

    private static int ReadSchema(string backup)
    {
        using var zip = ZipFile.OpenRead(backup);
        using var stream = zip.GetEntry(BackupFormat.ManifestEntry)!.Open();
        return JsonDocument.Parse(stream).RootElement.GetProperty("schema").GetInt32();
    }
}

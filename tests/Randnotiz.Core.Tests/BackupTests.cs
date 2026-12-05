using System.IO.Compression;
using System.Text;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class BackupTests
{
    /// <summary>Eine Sammlung mit Ordnern, PDF, Bild, Objekten und Handschrift. Quelldateien werden danach gelöscht.</summary>
    private sealed class Collection : IDisposable
    {
        public TempStore Temp { get; } = new();
        public NoteStore Store => Temp.Store;
        public FolderStore Folders { get; private set; }
        public Note Rich { get; }
        public Note Plain { get; }

        public Collection()
        {
            Folders = new FolderStore(Store);
            var pdf = Temp.Write("Skript.pdf", Pdf());
            var picture = Temp.Write("Foto.png", Image(80, 40, SKEncodedImageFormat.Png));
            Rich = Importer.ImportAsNote(Store, pdf);
            using (var file = ImportFile.Open(picture))
            {
                var placed = file.Store(Store, Rich.Id, [0]).Single();
                var editor = new NoteEditor(Rich);
                editor.AddObjects(Rich.Pages[1], [PageObject.Create(placed.Source, new(20, 30, 160, 80))]);
                editor.AddStroke(Rich.Pages[0], Line(10, 10, 200, 200));
                editor.Rename("Analysis");
            }
            Store.Save(Rich);
            Plain = SaveNew(Store, "Einkauf");
            var study = Folders.Create("Studium", null);
            var math = Folders.Create("Mathe", study.Id);
            Folders.Create("Leer", study.Id);
            Folders.MoveNote(Rich.Id, math.Id);
            File.Delete(pdf);
            File.Delete(picture);
        }

        public string Backup(string name = "sicherung.randnotiz")
        {
            var path = Path.Combine(Temp.Dir, name);
            BackupWriter.Write(Store, Folders, path);
            return path;
        }

        public void Restore(string backup, bool replace = false)
        {
            using var session = RestoreSession.Open(Store, Folders, backup);
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => replace));
        }

        public void Restart() => Folders = new FolderStore(Store);
        public string Tree => string.Join(' ', Folders.Tree().Select(x => x.Folder.Name + x.Depth));
        public string PathOf(Guid note) => Folders.PathOf(Folders.FolderOf(note));
        public void Dispose() => Temp.Dispose();
    }

    private static Note SaveNew(NoteStore store, string title)
    {
        var note = new Note { Title = title, Pages = { new NotePage() } };
        store.Save(note);
        return note;
    }

    private static void ChangeOnDisk(NoteStore store, Guid id, string title)
    {
        var note = store.Load(id);
        var editor = new NoteEditor(note);
        editor.Rename(title);
        editor.AddStroke(note.Pages[0], Line(50, 50, 90, 400));
        store.Save(note);
    }

    /// <summary>Jede Datei unterhalb des Notizordners mit ihrem Inhalt.</summary>
    private static Dictionary<string, string> Files(NoteStore store) => !Directory.Exists(store.Root) ? [] :
        Directory.EnumerateFiles(store.Root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(store.Root, f), f => Convert.ToBase64String(File.ReadAllBytes(f)));

    private static (NoteStore Store, FolderStore Folders) Empty(TempStore t) => (t.Store, new FolderStore(t.Store));

    // --- Vollständigkeit ---

    [Fact]
    public void Empty_collection_gets_everything_back_byte_for_byte()
    {
        string backup;
        Dictionary<string, string> original;
        Guid rich;
        using var t = new TempStore();
        using (var source = new Collection())
        {
            original = Files(source.Store);
            rich = source.Rich.Id;
            backup = Path.Combine(t.Dir, "b.randnotiz");
            File.Copy(source.Backup(), backup);
        } // die ursprüngliche Sammlung gibt es nicht mehr

        var (store, folders) = Empty(t);
        using (var session = RestoreSession.Open(store, folders, backup))
        {
            Assert.Equal(2, session.NewNotes.Count);
            Assert.Empty(session.Conflicts);
            Assert.Equal(3, session.NewFolderCount);
            session.Apply(new Dictionary<Guid, bool>());
        }

        original.Remove("folders.json");
        var restored = Files(store);
        Assert.True(restored.Remove("folders.json"));
        Assert.Equal(original, restored);

        // Nach einem Neustart
        store = new NoteStore(store.Root);
        folders = new FolderStore(store);
        Assert.Equal([("Studium", 0), ("Leer", 1), ("Mathe", 1)], folders.Tree().Select(x => (x.Folder.Name, x.Depth)));
        Assert.Equal("Studium › Mathe", folders.PathOf(folders.FolderOf(rich)));

        // Striche bleiben bearbeitbar, Objekte beweglich, der Export geht
        var note = store.Load(rich);
        var editor = new NoteEditor(note);
        editor.BeginErase(note.Pages[0]);
        Assert.True(editor.Erase(new(100, 100, 1), new(101, 101, 1), 10));
        editor.EndErase();
        Assert.Equal(2, note.Pages[0].Strokes.Length);
        editor.SetObjectBounds(note.Pages[1], note.Pages[1].Objects[0].Id, new(40, 60, 80, 40));
        store.Save(note);
        Assert.Equal(40, store.Load(rich).Pages[1].Objects[0].Bounds.X);
        var export = Path.Combine(t.Dir, "export.pdf");
        PdfExporter.Export(store, note, export);
        var check = Importer.ImportAsNote(store, export);
        Assert.Equal(4, check.Pages.Count);
        using var renderer = new BackgroundRenderer(store);
        Assert.True(Near((255, 0, 0), At(renderer.Render(check.Id, check.Pages[0], 1)!, .02, .02)));
        Assert.True(Near((255, 0, 0), At(renderer.Render(check.Id, check.Pages[1], 1)!, 50 / note.Pages[1].Width, 80 / note.Pages[1].Height)));
    }

    [Fact]
    public void Empty_collection_can_be_backed_up()
    {
        using var t = new TempStore();
        var (store, folders) = Empty(t);
        var path = Path.Combine(t.Dir, "b");
        Assert.Equal(0, BackupWriter.Write(store, folders, path));
        using var session = RestoreSession.Open(store, folders, path);
        session.Apply(new Dictionary<Guid, bool>());
        Assert.Empty(Files(store));
    }

    [Fact]
    public void Unused_source_files_are_not_backed_up()
    {
        using var c = new Collection();
        c.Store.AddAsset(c.Plain.Id, [1, 2, 3], ".png");
        using var zip = ZipFile.OpenRead(c.Backup());
        Assert.Equal(2, zip.Entries.Count(e => e.FullName.Contains("/assets/")));
    }

    // --- Regeln ---

    [Fact]
    public void Filled_collection_keeps_its_own_notes_and_gets_the_missing_ones()
    {
        using var source = new Collection();
        using var target = new Collection();
        var before = Files(target.Store);
        target.Restore(source.Backup());

        Assert.Equal(4, target.Store.List().Count);
        Assert.Equal(2, target.Store.List().Count(n => n.Title == "Analysis")); // gleicher Titel, andere Notiz
        before.Remove("folders.json");
        var after = Files(target.Store);
        Assert.All(before, f => Assert.Equal(f.Value, after[f.Key]));
        target.Restart();
        Assert.Equal("Studium0 Leer1 Mathe1", target.Tree); // gleiche Wege werden wiederverwendet
        Assert.Equal("Studium › Mathe", target.PathOf(source.Rich.Id));
        Assert.Equal(target.Folders.FolderOf(target.Rich.Id), target.Folders.FolderOf(source.Rich.Id));
        Assert.Null(target.Folders.FolderOf(source.Plain.Id));
    }

    [Fact]
    public void Renamed_note_is_recognized_and_kept_unchanged()
    {
        using var c = new Collection();
        var backup = c.Backup();
        ChangeOnDisk(c.Store, c.Rich.Id, "Ganz anders");
        var before = Files(c.Store);

        using (var session = RestoreSession.Open(c.Store, c.Folders, backup))
        {
            Assert.Empty(session.NewNotes);
            var renamed = session.Conflicts.Single(x => x.Current.Id == c.Rich.Id);
            Assert.Equal(("Ganz anders", "Analysis"), (renamed.Current.Title, renamed.Backup.Title));
            Assert.True(renamed.Current.Modified > renamed.Backup.Modified);
            Assert.False(renamed.HasSameContent);
            Assert.True(session.Conflicts.Single(x => x.Current.Id == c.Plain.Id).HasSameContent);
            session.Apply(session.Conflicts.ToDictionary(x => x.Current.Id, _ => false));
        }
        Assert.Equal(before, Files(c.Store));
    }

    [Fact]
    public void Replacing_takes_the_backup_but_keeps_the_current_folder()
    {
        using var c = new Collection();
        var original = Files(c.Store);
        var backup = c.Backup();
        ChangeOnDisk(c.Store, c.Rich.Id, "Ganz anders");
        var archive = c.Folders.Create("Archiv", null);
        c.Folders.MoveNote(c.Rich.Id, archive.Id);
        var plainFolder = c.Folders.Create("Privat", null);
        c.Folders.MoveNote(c.Plain.Id, plainFolder.Id);
        var later = SaveNew(c.Store, "Später");

        c.Restore(backup, replace: true);
        c.Restart();
        var note = c.Store.Load(c.Rich.Id);
        Assert.Equal("Analysis", note.Title);
        Assert.Equal(c.Rich.Modified, note.Modified);
        Assert.Single(note.Pages[0].Strokes);
        var after = Files(c.Store);
        Assert.All(original.Where(f => f.Key != "folders.json"), f => Assert.Equal(f.Value, after[f.Key]));
        Assert.Equal("Archiv", c.PathOf(c.Rich.Id));
        Assert.Equal("Privat", c.PathOf(c.Plain.Id));
        Assert.Equal(3, c.Store.List().Count);
        Assert.Equal("Später", c.Store.Load(later.Id).Title);
    }

    [Fact]
    public void Each_note_follows_its_own_decision()
    {
        using var c = new Collection();
        var backup = c.Backup();
        ChangeOnDisk(c.Store, c.Rich.Id, "A neu");
        ChangeOnDisk(c.Store, c.Plain.Id, "B neu");
        using var session = RestoreSession.Open(c.Store, c.Folders, backup);
        Assert.Throws<InvalidOperationException>(() => session.Apply(new Dictionary<Guid, bool> { [c.Rich.Id] = true }));
        session.Apply(new Dictionary<Guid, bool> { [c.Rich.Id] = true, [c.Plain.Id] = false });
        Assert.Equal(["Analysis", "B neu"], c.Store.List().Select(n => n.Title).Order());
    }

    [Fact]
    public void Folders_moved_or_renamed_since_then_stay_and_missing_paths_are_added()
    {
        using var c = new Collection();
        var backup = c.Backup();
        var study = c.Folders.Children(null).Single();
        c.Folders.Rename(study.Id, "Uni");
        var empty = c.Folders.Children(study.Id).Single(f => f.Name == "Leer");
        c.Folders.Move(empty.Id, null);

        c.Restore(backup, replace: true);
        c.Restart();
        Assert.Equal("Leer0 Studium0 Leer1 Mathe1 Uni0 Mathe1", c.Tree);
        Assert.Equal("Uni › Mathe", c.PathOf(c.Rich.Id));
        Assert.Equal("Uni", c.Folders.Find(study.Id)!.Name);
    }

    [Fact]
    public void Folder_names_differing_only_in_case_are_reused()
    {
        using var c = new Collection();
        var backup = c.Backup();
        c.Folders.Rename(c.Folders.Children(null).Single().Id, "STUDIUM");
        c.Restore(backup);
        Assert.Equal("STUDIUM0 Leer1 Mathe1", c.Tree);
    }

    [Fact]
    public void New_note_gets_its_backup_folder_even_if_an_old_entry_exists()
    {
        using var c = new Collection();
        var backup = c.Backup();
        c.Folders.MoveNote(c.Rich.Id, c.Folders.Create("Alt", null).Id);
        Directory.Delete(Path.Combine(c.Store.Root, c.Rich.Id.ToString("N")), true);
        c.Restore(backup);
        Assert.Equal("Studium › Mathe", c.PathOf(c.Rich.Id));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Repeating_creates_no_copies(bool replace)
    {
        using var source = new Collection();
        using var target = new Collection();
        var backup = source.Backup();
        target.Restore(backup);
        var once = Files(target.Store);
        target.Restore(backup, replace);
        target.Restart();
        target.Restore(backup, replace);
        Assert.Equal(once, Files(target.Store));
    }

    [Fact]
    public void Damaged_current_note_can_be_replaced()
    {
        using var c = new Collection();
        var original = Files(c.Store);
        var backup = c.Backup();
        File.WriteAllText(Path.Combine(c.Store.Root, c.Plain.Id.ToString("N"), "note.json"), "kaputt");
        File.Delete(Path.Combine(c.Store.Root, c.Rich.Id.ToString("N"), "note.json"));
        using (var session = RestoreSession.Open(c.Store, c.Folders, backup))
            Assert.All(session.Conflicts, x => Assert.NotNull(x.Current.Error));
        c.Restore(backup, replace: true);
        Assert.Equal(original, Files(c.Store));
    }

    [Fact]
    public void Old_snapshot_cannot_overwrite_a_restored_note()
    {
        using var c = new Collection();
        var backup = c.Backup();
        var stale = c.Store.Load(c.Plain.Id);
        stale.Title = "veraltet";
        var snapshot = c.Store.Capture(stale, []);
        c.Restore(backup, replace: true);
        c.Store.Write(snapshot);
        Assert.Equal("Einkauf", c.Store.Load(c.Plain.Id).Title);
    }

    // --- Abbrechen, beschädigte Dateien, Fehler ---

    [Fact]
    public void Cancelling_changes_nothing()
    {
        using var source = new Collection();
        using var target = new Collection();
        var before = Files(target.Store);
        RestoreSession.Open(target.Store, target.Folders, source.Backup()).Dispose();
        Assert.Equal(before, Files(target.Store));
        Assert.False(Directory.Exists(target.Temp.Store.Root + "/.restore"));
    }

    private static void AssertRejected(Collection target, string file)
    {
        var before = Files(target.Store);
        var error = Assert.Throws<RandnotizException>(() => RestoreSession.Open(target.Store, target.Folders, file));
        Assert.DoesNotContain("Object reference", error.Message);
        Assert.Equal(before, Files(target.Store));
    }

    [Fact]
    public void Any_flipped_byte_or_cut_either_is_rejected_or_harmless()
    {
        using var source = new Collection();
        using var target = new Collection();
        var bytes = File.ReadAllBytes(source.Backup());
        var before = Files(target.Store);
        using var good = RestoreSession.Open(target.Store, target.Folders, target.Temp.Write("gut", bytes));
        var goodFiles = Files(new NoteStore(good.Transaction.IncomingDir));
        var rejected = 0;
        for (var i = 0; i < bytes.Length; i += 23)
        {
            var damaged = (byte[])bytes.Clone();
            damaged[i] ^= 0x41;
            try
            {
                using var session = RestoreSession.Open(target.Store, target.Folders, target.Temp.Write("kaputt", damaged));
                // Manche Bytes sind nur Beiwerk des ZIP, zum Beispiel Uhrzeiten. Dann muss der Inhalt stimmen.
                Assert.Equal(goodFiles, Files(new NoteStore(session.Transaction.IncomingDir)));
                Assert.Equal(good.NewFolderCount, session.NewFolderCount);
            }
            catch (RandnotizException) { rejected++; }
        }
        Assert.True(rejected > 100, $"{rejected} abgelehnt");
        foreach (var length in new[] { 0, 1, 100, bytes.Length / 2, bytes.Length - 1 })
            Assert.Throws<RandnotizException>(() => RestoreSession.Open(target.Store, target.Folders, target.Temp.Write("kurz", bytes[..length])));
        good.Dispose();
        Assert.Equal(before, Files(target.Store));
    }

    [Fact]
    public void Other_files_are_rejected()
    {
        using var target = new Collection();
        AssertRejected(target, target.Temp.Write("a.pdf", Pdf()));
        AssertRejected(target, Path.Combine(target.Temp.Dir, "gibt-es-nicht"));
        var zip = Path.Combine(target.Temp.Dir, "fremd.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("hallo.txt");
        AssertRejected(target, zip);
    }

    /// <summary>Baut die Sicherung um und hält dabei Verzeichnis und Prüfsummen gültig.</summary>
    private static string Forge(Collection source, Action<SortedDictionary<string, byte[]>> change, int schema = 1, string format = "Randnotiz-Sicherung")
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        using (var zip = ZipFile.OpenRead(source.Backup()))
            foreach (var entry in zip.Entries.Where(e => !e.FullName.StartsWith("manifest")))
            {
                using var stream = entry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                files[entry.FullName] = copy.ToArray();
            }
        change(files);
        var entries = files.Select(f => new BackupFormat.FileEntry(f.Key, f.Value.Length, BackupFormat.HashOf(f.Value))).ToList();
        var manifest = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new BackupFormat.Manifest(format, schema, "0.5.0", DateTimeOffset.Now, entries), BackupFormat.Json);
        files["manifest.json"] = manifest;
        files["manifest.sha256"] = Encoding.ASCII.GetBytes(BackupFormat.HashOf(manifest));
        var path = Path.Combine(source.Temp.Dir, "umgebaut");
        File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in files)
        {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(data);
        }
        return path;
    }

    [Fact]
    public void Incomplete_unknown_or_dangerous_backups_are_rejected()
    {
        using var source = new Collection();
        using var target = new Collection();
        var rich = $"notes/{source.Rich.Id:N}/";
        target.Restore(Forge(source, _ => { })); // das Umbauen selbst ist in Ordnung

        using var fresh = new Collection();
        AssertRejected(fresh, Forge(source, _ => { }, schema: BackupFormat.NewestSchema + 1));
        AssertRejected(fresh, Forge(source, _ => { }, schema: 0));
        AssertRejected(fresh, Forge(source, _ => { }, format: "Etwas anderes"));
        AssertRejected(fresh, Forge(source, f => f.Remove("folders.json")));
        AssertRejected(fresh, Forge(source, f => f["folders.json"] = "{}"u8.ToArray()));
        AssertRejected(fresh, Forge(source, f => f.Remove(rich + "note.json")));
        AssertRejected(fresh, Forge(source, f => f.Remove(f.Keys.First(k => k.StartsWith(rich + "ink/")))));
        AssertRejected(fresh, Forge(source, f => f.Remove(f.Keys.First(k => k.StartsWith(rich + "assets/")))));
        AssertRejected(fresh, Forge(source, f => f[f.Keys.First(k => k.StartsWith(rich + "assets/"))] = [1, 2, 3]));
        AssertRejected(fresh, Forge(source, f => f[rich + "ink/" + Guid.NewGuid().ToString("N") + ".json"] = "{}"u8.ToArray()));
        AssertRejected(fresh, Forge(source, f => f[rich + "note.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(f[rich + "note.json"]).Replace("\"schema\":2", "\"schema\":9"))));
        AssertRejected(fresh, Forge(source, f => f["../boese.txt"] = [1]));
        AssertRejected(fresh, Forge(source, f => f[rich + "../../boese.json"] = [1]));
        AssertRejected(fresh, Forge(source, f => f["notes\\boese.json"] = [1]));
        // Ganze Notiz fehlt, ist aber noch einem Ordner zugeordnet
        AssertRejected(fresh, Forge(source, f => { foreach (var k in f.Keys.Where(k => k.StartsWith(rich)).ToList()) f.Remove(k); }));
    }

    [Fact]
    public void Extra_or_missing_entries_are_rejected()
    {
        using var source = new Collection();
        using var target = new Collection();
        foreach (var mode in new[] { "extra", "fehlt", "doppelt" })
        {
            var path = source.Backup(mode);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                if (mode == "extra") zip.CreateEntry("x");
                if (mode == "fehlt") zip.Entries.First(e => e.FullName.Contains("/ink/")).Delete();
                if (mode == "doppelt") zip.CreateEntry("folders.json");
            }
            AssertRejected(target, path);
        }
    }

    [Fact]
    public void Failed_backup_leaves_the_old_backup_and_no_rest()
    {
        using var c = new Collection();
        var target = c.Temp.Write("b.randnotiz", "alt"u8.ToArray());
        File.Delete(Directory.EnumerateFiles(Path.Combine(c.Store.Root, c.Rich.Id.ToString("N"), "ink")).First());
        Assert.Throws<RandnotizException>(() => BackupWriter.Write(c.Store, c.Folders, target));
        Assert.Equal("alt", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(c.Temp.Dir, "*.tmp"));
        Assert.Throws<RandnotizException>(() => BackupWriter.Write(c.Store, c.Folders, Path.Combine(c.Temp.Dir, "fehlt", "b")));
    }

    [Fact]
    public void Damaged_notes_are_named_and_can_be_left_out()
    {
        using var c = new Collection();
        File.WriteAllText(Directory.EnumerateFiles(Path.Combine(c.Store.Root, c.Rich.Id.ToString("N"), "assets")).First(), "kaputt");
        var damaged = BackupWriter.FindDamaged(c.Store);
        Assert.Equal([c.Rich.Id], damaged.Select(d => d.Id));
        var path = Path.Combine(c.Temp.Dir, "b");
        Assert.Equal(1, BackupWriter.Write(c.Store, c.Folders, path, damaged.Select(d => d.Id).ToHashSet()));
        using var t = new TempStore();
        using var session = RestoreSession.Open(t.Store, new FolderStore(t.Store), path);
        Assert.Equal(["Einkauf"], session.NewNotes.Select(n => n.Title));
        Assert.Equal(3, session.NewFolderCount);
    }

    [Fact]
    public void Unreadable_folders_block_backup_and_restore()
    {
        using var c = new Collection();
        var backup = c.Backup();
        File.WriteAllText(Path.Combine(c.Store.Root, "folders.json"), "{kaputt");
        c.Restart();
        Assert.Throws<RandnotizException>(() => c.Backup("neu"));
        AssertRejected(c, backup);
    }

    /// <summary>Echter Schreibfehler: Das Betriebssystem erlaubt im Notizordner keine Änderung.</summary>
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Write_protected_folder_leaves_everything_unchanged()
    {
        if (OperatingSystem.IsWindows()) return;
        using var source = new Collection();
        source.Folders.Create("Neu", null);
        using var target = new Collection();
        target.Restore(source.Backup());
        var backup = target.Backup();
        ChangeOnDisk(target.Store, target.Rich.Id, "geändert");
        Directory.Delete(Path.Combine(target.Store.Root, source.Plain.Id.ToString("N")), true);
        target.Folders.Delete(target.Folders.Children(null).Single(f => f.Name == "Neu").Id);
        var before = Files(target.Store);
        using (var session = RestoreSession.Open(target.Store, target.Folders, backup))
        {
            File.SetUnixFileMode(target.Store.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var error = Assert.Throws<RandnotizException>(() => session.Apply(session.Conflicts.ToDictionary(x => x.Current.Id, _ => true)));
            File.SetUnixFileMode(target.Store.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Contains("unverändert", error.Message);
        }
        Assert.Equal(before, Files(target.Store));
        Assert.Equal("geändert", target.Store.Load(target.Rich.Id).Title);
        target.Restore(backup, replace: true); // danach klappt es
        Assert.Equal("Analysis", target.Store.Load(target.Rich.Id).Title);
        Assert.Equal(4, target.Store.List().Count);
    }

    /// <summary>Fehler oder Absturz vor jedem einzelnen Schritt: immer ganz der alte oder ganz der neue Stand.</summary>
    [Fact]
    public void Failure_or_crash_before_any_step_leaves_the_old_state()
    {
        for (var failAt = 1; ; failAt++)
        {
            using var c = new Collection();
            using var other = new Collection();
            other.Folders.Create("Neu", null);
            var moreNotes = other.Backup();
            c.Restore(moreNotes);
            var backup = c.Backup();
            Directory.Delete(Path.Combine(c.Store.Root, other.Rich.Id.ToString("N")), true);
            c.Folders.Delete(c.Folders.Children(null).Single(f => f.Name == "Neu").Id);
            ChangeOnDisk(c.Store, c.Rich.Id, "geändert");
            var before = Files(c.Store);

            // Fehler: die App läuft weiter und nimmt sofort zurück
            var steps = 0;
            void Fail() { if (++steps == failAt) throw new IOException("Datenträger voll"); }
            using (var session = RestoreSession.Open(c.Store, c.Folders, backup))
            {
                session.Transaction.BeforeStep = Fail;
                var decisions = session.Conflicts.ToDictionary(x => x.Current.Id, _ => true);
                if (Record.Exception(() => session.Apply(decisions)) is null)
                {
                    Assert.True(failAt > 8, "zu wenige Schritte geprüft");
                    Assert.Equal("Analysis", c.Store.Load(c.Rich.Id).Title);
                    return;
                }
                Assert.Equal(before, Files(c.Store).Where(f => !f.Key.StartsWith(".restore")).ToDictionary());
            }
            Assert.Equal(before, Files(c.Store));

            // Absturz: nichts wird zurückgenommen, erst der nächste Start räumt auf. Auch der darf abbrechen.
            steps = 0;
            var crashed = RestoreSession.Open(c.Store, c.Folders, backup);
            crashed.Transaction.BeforeStep = Fail;
            List<Guid> all = [.. crashed.NewNotes.Select(n => n.Id), .. crashed.Conflicts.Select(x => x.Current.Id)];
            Assert.Throws<IOException>(() => crashed.Transaction.Commit(all, c.Folders.Merge(File.ReadAllBytes(Path.Combine(other.Store.Root, "folders.json")), []).File));
            RestoreSession.RecoverAfterCrash(c.Store.Root);
            Assert.Equal(before, Files(c.Store));
            RestoreSession.RecoverAfterCrash(c.Store.Root);
            Assert.Equal(before, Files(c.Store));
        }
    }

    [Fact]
    public void Crash_before_the_decision_leaves_no_trace_after_the_next_start()
    {
        using var source = new Collection();
        using var target = new Collection();
        var before = Files(target.Store);
        RestoreSession.Open(target.Store, target.Folders, source.Backup());
        Assert.Equal(2, target.Store.List().Count); // der Arbeitsordner erscheint nicht als Notiz
        RestoreSession.RecoverAfterCrash(target.Store.Root);
        Assert.Equal(before, Files(target.Store));
    }

    /// <summary>Wirklich voller Datenträger. Läuft nur mit einem kleinen Laufwerk als TMPDIR und RANDNOTIZ_SMALL_DISK=1:
    /// unshare -rm sh -c 'mount -t tmpfs -o size=4m t /mnt; TMPDIR=/mnt RANDNOTIZ_SMALL_DISK=1 dotnet test … --filter Full_disk'</summary>
    [Fact]
    public void Full_disk_changes_nothing()
    {
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_SMALL_DISK") is null) return;
        using var c = new Collection();
        var backup = c.Backup();
        ChangeOnDisk(c.Store, c.Rich.Id, "geändert");
        var before = Files(c.Store);
        var oldBackup = File.ReadAllBytes(backup);
        var filler = Path.Combine(c.Temp.Dir, "voll");

        FillDisk(filler);
        Assert.Throws<RandnotizException>(() => c.Backup());
        Assert.Throws<RandnotizException>(() => RestoreSession.Open(c.Store, c.Folders, backup));
        File.Delete(filler);
        Assert.Equal(oldBackup, File.ReadAllBytes(backup));
        Assert.Equal(before, Files(c.Store));

        using (var session = RestoreSession.Open(c.Store, c.Folders, backup))
        {
            FillDisk(filler);
            Assert.Throws<RandnotizException>(() => session.Apply(session.Conflicts.ToDictionary(x => x.Current.Id, _ => true)));
            File.Delete(filler);
        }
        Assert.Equal(before, Files(c.Store));
    }

    private static void FillDisk(string path)
    {
        using var file = File.Create(path, bufferSize: 1);
        try { while (true) file.Write(new byte[4096]); }
        catch (IOException) { /* voll */ }
    }
}

namespace Randnotiz.Core;

/// <summary>Eine Notiz, die es jetzt und in der Sicherung gibt. Gleich heißt: dieselbe dauerhafte Kennung.
/// InTrash: Die Notiz gibt es hier nicht aktiv, sondern nur im Papierkorb (Current beschreibt den Eintrag dort).</summary>
public sealed record RestoreConflict(NoteSummary Current, NoteSummary Backup, bool HasSameContent, bool InTrash = false);

/// <summary>Eine vollständig geprüfte Sicherung vor der Übernahme.
/// Bis Apply bleibt die Sammlung unverändert; Dispose verwirft alles Vorbereitete.</summary>
public sealed class RestoreSession : IDisposable
{
    private readonly NoteStore _store;
    private readonly FolderStore _folders;
    private readonly NoteStore _incoming;
    private readonly byte[] _backupFolders;
    private readonly RestoreTransaction _transaction;
    /// <summary>Einträge, die in den Papierkorb kommen: Kennung in der Sicherung -> Kennung hier (neu, falls schon vergeben).</summary>
    private readonly Dictionary<Guid, Guid> _trashPlan = [];

    /// <summary>Notizen, die nur in der Sicherung stehen.</summary>
    public IReadOnlyList<NoteSummary> NewNotes { get; }
    public IReadOnlyList<RestoreConflict> Conflicts { get; }
    /// <summary>Aktive Notizen der Sicherung, die es hier nur im Papierkorb gibt. Für jede wird gefragt: übernehmen oder überspringen.</summary>
    public IReadOnlyList<RestoreConflict> TrashedNotes { get; }
    /// <summary>Papierkorbeinträge der Sicherung, die neu in den Papierkorb kommen.</summary>
    public int NewTrashEntries => _trashPlan.Count;
    /// <summary>Papierkorbeinträge der Sicherung, die gleich schon im Papierkorb liegen und übersprungen werden.</summary>
    public int SameTrashEntries { get; }
    public int NewFolderCount { get; }
    public DateTimeOffset Created { get; }

    /// <summary>Nur für Tests.</summary>
    internal RestoreTransaction Transaction => _transaction;

    private RestoreSession(NoteStore store, FolderStore folders, RestoreTransaction transaction, byte[] backupFolders, DateTimeOffset created)
    {
        (_store, _folders, _transaction, _backupFolders, Created) = (store, folders, transaction, backupFolders, created);
        _incoming = new NoteStore(transaction.IncomingDir);
        var current = store.List().ToDictionary(n => n.Id);
        var backup = _incoming.List();
        var trash = new Trash(store);
        var trashed = trash.List().Where(i => i.Entry is { Kind: TrashKind.Note }).GroupBy(i => i.Entry!.NoteId).ToDictionary(g => g.Key, g => g.First().Entry!);
        NewNotes = [.. backup.Where(n => !IsPresent(n.Id) && !trashed.ContainsKey(n.Id))];
        Conflicts = [.. backup.Where(n => IsPresent(n.Id)).Select(n => new RestoreConflict(
            current.GetValueOrDefault(n.Id) ?? new NoteSummary(n.Id, "Beschädigte Notiz", n.Modified, 0, "Die Notizdatei fehlt."), n, HasSameContent(n.Id)))];
        TrashedNotes = [.. backup.Where(n => !IsPresent(n.Id) && trashed.ContainsKey(n.Id)).Select(n => new RestoreConflict(
            new NoteSummary(n.Id, trashed[n.Id].NoteTitle, trashed[n.Id].Deleted, trashed[n.Id].PageCount, null), n, false, InTrash: true))];
        NewFolderCount = folders.CountNewFolders(backupFolders);
        SameTrashEntries = PlanTrash(trash);
    }

    /// <summary>Welche Papierkorbeinträge der Sicherung neu sind. Gleich ist ein Eintrag, wenn ein vorhandener dieselbe Notiz bzw. Seite
    /// mit denselben Dateien enthält. Abweichende Fassungen kommen beide in den Papierkorb (Entscheidung des Nutzers, 05.12.2026);
    /// eine schon vergebene Eintragskennung wird dabei durch eine neue ersetzt. Liefert die Zahl der übersprungenen.</summary>
    private int PlanTrash(Trash local)
    {
        var incoming = IncomingTrashEntries();
        if (incoming.Count == 0) return 0;
        var localItems = local.List().Where(i => i.Entry is not null).ToList();
        var localKeys = new Dictionary<(TrashKind, Guid, Guid?), List<string>>();
        var same = 0;
        foreach (var (backupId, entry, key) in incoming)
        {
            var identity = (entry.Kind, entry.NoteId, entry.PageId);
            if (!localKeys.TryGetValue(identity, out var keys))
            {
                keys = [];
                foreach (var item in localItems.Where(i => (i.Entry!.Kind, i.Entry.NoteId, i.Entry.PageId) == identity))
                {
                    try { keys.Add(local.ContentKey(item.Id)); }
                    catch (Exception e) when (e is RandnotizException or IOException or InvalidDataException or System.Text.Json.JsonException) { /* beschädigt: zählt nicht als gleich */ }
                }
                localKeys[identity] = keys;
            }
            if (keys.Contains(key))
            {
                same++;
                continue;
            }
            keys.Add(key); // zweimal derselbe Inhalt in der Sicherung: nur einmal übernehmen
            var taken = Directory.Exists(local.EntryDir(backupId)) || _trashPlan.ContainsValue(backupId);
            _trashPlan[backupId] = taken ? Guid.NewGuid() : backupId;
        }
        return same;
    }

    private string IncomingTrashEntryDir(Guid id) => Path.Combine(_transaction.IncomingTrashDir, id.ToString("N"));

    private List<(Guid Id, TrashEntry Entry, string Key)> IncomingTrashEntries()
    {
        var result = new List<(Guid, TrashEntry, string)>();
        if (!Directory.Exists(_transaction.IncomingTrashDir)) return result;
        foreach (var dir in Directory.EnumerateDirectories(_transaction.IncomingTrashDir))
        {
            var id = Guid.ParseExact(Path.GetFileName(dir), "N");
            var entry = Trash.ParseEntry(File.ReadAllBytes(Path.Combine(dir, Trash.EntryFile)));
            result.Add((id, entry, Trash.ContentKey(entry, new NoteStore(dir).ReadFiles(entry.NoteId))));
        }
        return [.. result.OrderBy(r => r.Item2.Deleted)];
    }

    /// <summary>Nimmt beim Programmstart eine abgebrochene Übernahme zurück. Vor dem ersten Lesen der Notizen aufrufen.</summary>
    public static void RecoverAfterCrash(string root)
    {
        try
        {
            var transaction = new RestoreTransaction(root);
            transaction.RollBack();
            transaction.CleanUp();
        }
        catch (Exception e)
        {
            throw new RandnotizException("Eine unterbrochene Wiederherstellung konnte nicht zurückgenommen werden. "
                + "Randnotiz wird deshalb nicht geöffnet. Bitte starte den Computer neu und versuche es noch einmal.\n" + e.Message, e);
        }
    }

    /// <summary>Prüft die ganze Sicherung und legt eine geprüfte Kopie bereit.</summary>
    public static RestoreSession Open(NoteStore store, FolderStore folders, string path)
    {
        if (folders.Error is { } error) throw new RandnotizException("Es wurde nichts wiederhergestellt.\n" + error);
        var transaction = new RestoreTransaction(store.Root);
        try
        {
            using var reader = BackupReader.Open(path);
            transaction.Prepare();
            Unpack(reader, transaction);
            var backupFolders = reader.Read(reader.Manifest.Files.First(f => f.Path == BackupFormat.FoldersEntry));
            CheckNotes(reader, transaction.IncomingDir, backupFolders);
            CheckTrash(reader, transaction.IncomingTrashDir);
            return new RestoreSession(store, folders, transaction, backupFolders, reader.Manifest.Created);
        }
        catch (Exception e)
        {
            transaction.CleanUp();
            if (e is RandnotizException) throw;
            var message = e is IOException or UnauthorizedAccessException
                ? "Die Sicherung konnte nicht gelesen oder vorbereitet werden. Deine Sammlung ist unverändert.\n" + e.Message
                : "Diese Datei ist keine vollständige Randnotiz-Sicherung oder sie ist beschädigt. Deine Sammlung ist unverändert.";
            throw new RandnotizException(message, e);
        }
    }

    /// <summary>Ergänzt die neuen Notizen, ersetzt die genannten und legt neue Papierkorbeinträge in den Papierkorb.
    /// Für jede vorhandene Notiz (Conflicts: true = ersetzen) und jede Notiz aus dem Papierkorb (TrashedNotes: true = übernehmen)
    /// muss entschieden sein. Papierkorbeinträge verändern nie aktive Notizen.</summary>
    public void Apply(IReadOnlyDictionary<Guid, bool> replaceById)
    {
        if (Conflicts.Concat(TrashedNotes).Any(c => !replaceById.ContainsKey(c.Current.Id))) throw new InvalidOperationException("Für eine Notiz fehlt die Entscheidung.");
        List<Guid> added = [.. NewNotes.Select(n => n.Id), .. TrashedNotes.Select(c => c.Current.Id).Where(id => replaceById[id])];
        List<Guid> notes = [.. added, .. Conflicts.Select(c => c.Current.Id).Where(id => replaceById[id])];
        try
        {
            var (newFolders, folderMap) = _folders.Merge(_backupFolders, added);
            var trashEntries = PrepareTrash(folderMap);
            _store.ReplaceOnDisk(notes, () => _transaction.Commit(notes, newFolders, trashEntries));
        }
        catch (Exception e)
        {
            TakeBack(e);
            throw new RandnotizException("Die Wiederherstellung ist fehlgeschlagen. Deine Sammlung ist unverändert.\n" + e.Message, e);
        }
        _folders.Reload();
    }

    public void Dispose() => _transaction.CleanUp();

    /// <summary>Gibt den neuen Einträgen ihre Kennung hier und den Ordner hier, der ihrem Ordner in der Sicherung entspricht.
    /// Nicht übernommene bleiben im Arbeitsordner und werden mit ihm gelöscht.</summary>
    private List<Guid> PrepareTrash(IReadOnlyDictionary<Guid, Guid> folderMap)
    {
        var result = new List<Guid>();
        foreach (var (backupId, localId) in _trashPlan)
        {
            var path = Path.Combine(IncomingTrashEntryDir(backupId), Trash.EntryFile);
            var entry = Trash.ParseEntry(File.ReadAllBytes(path));
            var folder = entry.FolderId is { } f && folderMap.TryGetValue(f, out var here) ? here : entry.FolderId;
            var changed = entry with { Id = localId, FolderId = folder };
            if (changed != entry) Trash.WriteJson(path, changed);
            if (localId != backupId) Directory.Move(IncomingTrashEntryDir(backupId), IncomingTrashEntryDir(localId));
            result.Add(localId);
        }
        return result;
    }

    private void TakeBack(Exception reason)
    {
        try { _transaction.RollBack(); }
        catch (Exception e) { throw new RestoreInterruptedException(reason.Message + "\n" + e.Message, e); }
    }

    /// <summary>Auch ein Notizordner ohne note.json zählt: Er könnte noch Handschrift enthalten.</summary>
    private bool IsPresent(Guid id) => Directory.Exists(_store.NoteDir(id));

    private bool HasSameContent(Guid id)
    {
        try { return Hashes(_store).SequenceEqual(Hashes(_incoming)); }
        catch (RandnotizException) { return false; }

        IEnumerable<(string, string)> Hashes(NoteStore store) => store.ReadFiles(id).Select(f => (f.Name, BackupFormat.HashOf(f.Data))).Order();
    }

    private static void Unpack(BackupReader reader, RestoreTransaction transaction)
    {
        foreach (var file in reader.Manifest.Files.Where(f => f.Path != BackupFormat.FoldersEntry))
        {
            // CheckEntries lässt hier nur Pfade innerhalb von notes/ und trash/ zu.
            var isTrash = BackupFormat.TrashOf(file.Path) is not null;
            var path = isTrash
                ? Path.Combine(transaction.IncomingTrashDir, file.Path[BackupFormat.TrashPrefix.Length..])
                : Path.Combine(transaction.IncomingDir, file.Path[BackupFormat.NotesPrefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NoteStore.AtomicWrite(path, reader.Read(file));
        }
    }

    /// <summary>Jede Notiz muss sich ganz lesen lassen und genau ihre Dateien mitbringen.</summary>
    private static void CheckNotes(BackupReader reader, string incomingDir, byte[] backupFolders)
    {
        var incoming = new NoteStore(incomingDir);
        var filesByNote = reader.Manifest.Files.Where(f => BackupFormat.NoteOf(f.Path) is not null).ToLookup(f => BackupFormat.NoteOf(f.Path)!.Value);
        foreach (var files in filesByNote)
        {
            var needed = ReadNames(incoming, files.Key).Select(name => $"{BackupFormat.NotesPrefix}{files.Key:N}/{name}");
            if (!needed.ToHashSet().SetEquals(files.Select(f => f.Path))) throw new InvalidDataException("Eine Notiz ist nicht vollständig");
        }
        if (FolderStore.AssignedNotes(backupFolders).Any(id => !filesByNote.Contains(id))) throw new InvalidDataException("Eine Notiz fehlt");
    }

    /// <summary>Jeder Papierkorbeintrag braucht eine gültige entry.json und genau die Dateien seines Inhalts; eine Seite genau eine Seite.</summary>
    private static void CheckTrash(BackupReader reader, string incomingTrashDir)
    {
        var filesByEntry = reader.Manifest.Files.Where(f => BackupFormat.TrashOf(f.Path) is not null).ToLookup(f => BackupFormat.TrashOf(f.Path)!.Value);
        foreach (var files in filesByEntry)
        {
            var dir = Path.Combine(incomingTrashDir, files.Key.ToString("N"));
            var entryPath = Path.Combine(dir, Trash.EntryFile);
            if (!File.Exists(entryPath)) throw new InvalidDataException("Ein Papierkorbeintrag ist nicht vollständig");
            var entry = Trash.ParseEntry(File.ReadAllBytes(entryPath));
            if (entry.Id != files.Key) throw new InvalidDataException("Ungültiger Papierkorbeintrag");
            var content = new NoteStore(dir);
            var prefix = $"{BackupFormat.TrashPrefix}{files.Key:N}/";
            var needed = ReadNames(content, entry.NoteId).Select(name => $"{prefix}{entry.NoteId:N}/{name}").Append(prefix + Trash.EntryFile);
            if (!needed.ToHashSet().SetEquals(files.Select(f => f.Path))) throw new InvalidDataException("Ein Papierkorbeintrag ist nicht vollständig");
            if (entry.Kind == TrashKind.Page && !content.PageIdsOf(entry.NoteId).SequenceEqual([entry.PageId!.Value]))
                throw new InvalidDataException("Ungültiger Papierkorbeintrag");
        }
    }

    private static IReadOnlyList<string> ReadNames(NoteStore incoming, Guid id)
    {
        try { return incoming.CheckedFiles(id); }
        catch (RandnotizException e) { throw new InvalidDataException(e.InnerException?.Message ?? e.Message, e); }
    }
}

/// <summary>Die Übernahme schlug fehl und ließ sich nicht sofort zurücknehmen. Die App muss jetzt beendet werden;
/// der nächste Start stellt den alten Stand wieder her.</summary>
public sealed class RestoreInterruptedException(string detail, Exception inner) : Exception(
    "Die Wiederherstellung wurde unterbrochen. Randnotiz wird jetzt beendet. Beim nächsten Start wird deine Sammlung auf den Stand davor zurückgesetzt.\n" + detail, inner);

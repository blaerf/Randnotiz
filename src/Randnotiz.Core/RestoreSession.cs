namespace Randnotiz.Core;

/// <summary>Eine Notiz, die es jetzt und in der Sicherung gibt. Gleich heißt: dieselbe dauerhafte Kennung.</summary>
public sealed record RestoreConflict(NoteSummary Current, NoteSummary Backup, bool HasSameContent);

/// <summary>Eine vollständig geprüfte Sicherung vor der Übernahme.
/// Bis Apply bleibt die Sammlung unverändert; Dispose verwirft alles Vorbereitete.</summary>
public sealed class RestoreSession : IDisposable
{
    private readonly NoteStore _store;
    private readonly FolderStore _folders;
    private readonly NoteStore _incoming;
    private readonly byte[] _backupFolders;
    private readonly RestoreTransaction _transaction;

    /// <summary>Notizen, die nur in der Sicherung stehen.</summary>
    public IReadOnlyList<NoteSummary> NewNotes { get; }
    public IReadOnlyList<RestoreConflict> Conflicts { get; }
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
        NewNotes = [.. backup.Where(n => !IsPresent(n.Id))];
        Conflicts = [.. backup.Where(n => IsPresent(n.Id)).Select(n => new RestoreConflict(
            current.GetValueOrDefault(n.Id) ?? new NoteSummary(n.Id, "Beschädigte Notiz", n.Modified, 0, "Die Notizdatei fehlt."), n, HasSameContent(n.Id)))];
        NewFolderCount = folders.CountNewFolders(backupFolders);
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
            Unpack(reader, transaction.IncomingDir);
            var backupFolders = reader.Read(reader.Manifest.Files.First(f => f.Path == BackupFormat.FoldersEntry));
            CheckNotes(reader, transaction.IncomingDir, backupFolders);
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

    /// <summary>Ergänzt die neuen Notizen und ersetzt die genannten. Für jede vorhandene Notiz muss entschieden sein.</summary>
    public void Apply(IReadOnlyDictionary<Guid, bool> replaceById)
    {
        if (Conflicts.Any(c => !replaceById.ContainsKey(c.Current.Id))) throw new InvalidOperationException("Für eine Notiz fehlt die Entscheidung.");
        List<Guid> notes = [.. NewNotes.Select(n => n.Id), .. Conflicts.Select(c => c.Current.Id).Where(id => replaceById[id])];
        try
        {
            _store.ReplaceOnDisk(notes, () => _transaction.Commit(notes, _folders.Merge(_backupFolders, [.. NewNotes.Select(n => n.Id)])));
        }
        catch (Exception e)
        {
            TakeBack(e);
            throw new RandnotizException("Die Wiederherstellung ist fehlgeschlagen. Deine Sammlung ist unverändert.\n" + e.Message, e);
        }
        _folders.Reload();
    }

    public void Dispose() => _transaction.CleanUp();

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

    private static void Unpack(BackupReader reader, string target)
    {
        foreach (var file in reader.Manifest.Files.Where(f => f.Path != BackupFormat.FoldersEntry))
        {
            // CheckEntries lässt hier nur Pfade innerhalb von notes/ zu.
            var path = Path.Combine(target, file.Path[BackupFormat.NotesPrefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NoteStore.AtomicWrite(path, reader.Read(file));
        }
    }

    /// <summary>Jede Notiz muss sich ganz lesen lassen und genau ihre Dateien mitbringen.</summary>
    private static void CheckNotes(BackupReader reader, string incomingDir, byte[] backupFolders)
    {
        var incoming = new NoteStore(incomingDir);
        var filesByNote = reader.Manifest.Files.Where(f => f.Path != BackupFormat.FoldersEntry).ToLookup(f => BackupFormat.NoteOf(f.Path)!.Value);
        foreach (var files in filesByNote)
        {
            var needed = ReadNames(incoming, files.Key).Select(name => $"{BackupFormat.NotesPrefix}{files.Key:N}/{name}");
            if (!needed.ToHashSet().SetEquals(files.Select(f => f.Path))) throw new InvalidDataException("Eine Notiz ist nicht vollständig");
        }
        if (FolderStore.AssignedNotes(backupFolders).Any(id => !filesByNote.Contains(id))) throw new InvalidDataException("Eine Notiz fehlt");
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

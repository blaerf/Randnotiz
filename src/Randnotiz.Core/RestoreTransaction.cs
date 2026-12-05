using System.Text.Json;

namespace Randnotiz.Core;

/// <summary>Tauscht Notizen und Ordnerdatei ganz oder gar nicht aus.
/// Solange journal.json existiert, gilt der alte Stand: RollBack stellt ihn wieder her, auch nach einem Absturz.
/// Das Löschen von journal.json ist der Moment, ab dem der neue Stand gilt.</summary>
internal sealed class RestoreTransaction(string root)
{
    /// <summary>Trash: neue Papierkorbeinträge (ab 0.12.0; in älteren Journalen fehlt das Feld). Sie haben immer neue Kennungen.</summary>
    private sealed record Journal(List<NoteMove> Notes, bool ReplacesFolders, bool HadFolders, List<Guid>? Trash = null);
    private sealed record NoteMove(Guid Id, bool HadPrevious);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);
    private const int MaxTries = 10;

    /// <summary>Nur für Tests: wird vor jedem Schritt aufgerufen und kann einen Fehler auslösen.</summary>
    internal Action? BeforeStep;

    /// <summary>Arbeitsordner auf demselben Laufwerk. Der Name ist keine Notizkennung, die Übersicht übergeht ihn.</summary>
    public string WorkDir { get; } = Path.Combine(root, ".restore");
    /// <summary>Hier liegen die geprüften Notizen aus der Sicherung.</summary>
    public string IncomingDir => Path.Combine(WorkDir, "incoming");
    /// <summary>Hier liegen die geprüften Papierkorbeinträge aus der Sicherung.</summary>
    public string IncomingTrashDir => Path.Combine(WorkDir, "trash");
    private string TrashDir => Path.Combine(root, Trash.DirName);
    private string PreviousDir => Path.Combine(WorkDir, "previous");
    private string IncomingFolders => Path.Combine(WorkDir, "folders.incoming.json");
    private string PreviousFolders => Path.Combine(WorkDir, "folders.previous.json");
    private string JournalPath => Path.Combine(WorkDir, "journal.json");
    private string FoldersPath => Path.Combine(root, "folders.json");

    private static string Child(string dir, Guid id) => Path.Combine(dir, id.ToString("N"));

    /// <summary>Beginnt mit einem leeren Arbeitsordner.</summary>
    public void Prepare()
    {
        RollBack();
        if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, recursive: true);
        Directory.CreateDirectory(IncomingDir);
        Directory.CreateDirectory(IncomingTrashDir);
        Directory.CreateDirectory(PreviousDir);
    }

    /// <summary>Übernimmt die genannten Notizen aus IncomingDir, die Papierkorbeinträge aus IncomingTrashDir und,
    /// wenn angegeben, die neue Ordnerdatei. Nach einer Ausnahme muss RollBack folgen.</summary>
    public void Commit(IReadOnlyList<Guid> notes, byte[]? newFolders, IReadOnlyList<Guid>? trashEntries = null)
    {
        var journal = new Journal([.. notes.Select(id => new NoteMove(id, Directory.Exists(Child(root, id))))], newFolders is not null, File.Exists(FoldersPath),
            [.. trashEntries ?? []]);
        if (newFolders is not null) Step(() => NoteStore.AtomicWrite(IncomingFolders, newFolders));
        if (journal.Trash is { Count: > 0 }) Step(() => Directory.CreateDirectory(TrashDir));
        Step(() => NoteStore.AtomicWrite(JournalPath, JsonSerializer.SerializeToUtf8Bytes(journal)));
        foreach (var note in journal.Notes)
        {
            if (note.HadPrevious) Step(() => Move(Child(root, note.Id), Child(PreviousDir, note.Id)));
            Step(() => Move(Child(IncomingDir, note.Id), Child(root, note.Id)));
        }
        foreach (var entry in journal.Trash ?? []) Step(() => Move(Child(IncomingTrashDir, entry), Child(TrashDir, entry)));
        if (journal.ReplacesFolders)
        {
            if (journal.HadFolders) Step(() => Move(FoldersPath, PreviousFolders));
            Step(() => Move(IncomingFolders, FoldersPath));
        }
        Step(() => File.Delete(JournalPath));
    }

    /// <summary>Nimmt eine angefangene Übernahme zurück. Verschiebt nur und braucht deshalb keinen freien Speicherplatz.
    /// Darf beliebig oft wiederholt werden, auch nach einem Abbruch mittendrin.</summary>
    public void RollBack()
    {
        if (!File.Exists(JournalPath)) return;
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(JournalPath)) ?? throw new InvalidDataException("Leeres Journal");
        foreach (var note in journal.Notes) Undo(note.HadPrevious, Child(root, note.Id), Child(IncomingDir, note.Id), Child(PreviousDir, note.Id));
        foreach (var entry in journal.Trash ?? []) Undo(false, Child(TrashDir, entry), Child(IncomingTrashDir, entry), "");
        if (journal.ReplacesFolders) Undo(journal.HadFolders, FoldersPath, IncomingFolders, PreviousFolders);
        File.Delete(JournalPath);
    }

    /// <summary>Räumt nach dem Erfolg oder einem Abbruch auf. Bleibt etwas liegen, stört es nicht.</summary>
    public void CleanUp()
    {
        if (File.Exists(JournalPath)) return; // wird noch für RollBack gebraucht
        try { if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* der nächste Start räumt auf */ }
    }

    private static void Undo(bool hadPrevious, string current, string incoming, string previous)
    {
        // Fehlt die neue Fassung im Arbeitsordner, liegt sie schon am Ziel.
        if (Path.Exists(current) && !Path.Exists(incoming)) Move(current, incoming);
        if (hadPrevious && Path.Exists(previous)) Move(previous, current);
    }

    private void Step(Action action)
    {
        BeforeStep?.Invoke();
        action();
    }

    /// <summary>Unter Windows sperren Virenscanner und Suche neue Dateien oft kurz. Dann hilft Warten.</summary>
    private static void Move(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to); // geht auch mit einer einzelnen Datei
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MaxTries && OperatingSystem.IsWindows())
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }
}

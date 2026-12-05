using System.Text.Json;
using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Was im Papierkorb liegt: eine ganze Notiz oder eine einzelne Seite.</summary>
public enum TrashKind { Note, Page }

/// <summary>Angaben zu einem Papierkorbeintrag, gespeichert in entry.json. Beschrieben in docs/papierkorb.md.</summary>
public sealed record TrashEntry
{
    public int Schema { get; init; } = Trash.EntrySchema;
    /// <summary>Kennung des Eintrags. Jedes Löschen bekommt eine neue, auch wenn dieselbe Notiz schon einmal gelöscht wurde.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    public TrashKind Kind { get; init; }
    public DateTimeOffset Deleted { get; init; } = DateTimeOffset.Now;
    /// <summary>Die Notiz (bei einer Seite: die Notiz, aus der sie kam).</summary>
    public Guid NoteId { get; init; }
    public string NoteTitle { get; init; } = "";
    /// <summary>Seiten der Notiz beim Löschen; bei einer Seite einschließlich dieser.</summary>
    public int PageCount { get; init; }
    /// <summary>Ordner der Notiz beim Löschen; null: kein Ordner.</summary>
    public Guid? FolderId { get; init; }
    /// <summary>Weg dieses Ordners beim Löschen, nur zur Anzeige.</summary>
    public string FolderPath { get; init; } = "";

    // Nur bei einer Seite:
    public Guid? PageId { get; init; }
    /// <summary>Stelle der Seite beim Löschen, ab 1.</summary>
    public int PageNumber { get; init; }
    public Guid? PreviousPageId { get; init; }
    public Guid? NextPageId { get; init; }
    /// <summary>War es die letzte Seite, bekam die Notiz diese leere Seite dafür.</summary>
    public Guid? ReplacementPageId { get; init; }
    public PaperPattern? ReplacementPaper { get; init; }
}

/// <summary>Ein Eintrag der Liste. Ist entry.json nicht lesbar, fehlt Entry und Error sagt warum.</summary>
public sealed record TrashItem(Guid Id, TrashEntry? Entry, string? Error);

public enum TrashSituation
{
    /// <summary>Kann an seinen alten Platz zurück.</summary>
    Ready,
    /// <summary>Eine aktive Notiz bzw. Seite mit derselben Kennung gibt es schon; nur als Kopie möglich.</summary>
    ActiveExists,
    /// <summary>Seite, deren Notiz selbst im Papierkorb liegt; nur als neue Notiz möglich.</summary>
    NoteInTrash,
    /// <summary>Seite, deren Notiz es nicht mehr gibt; wird eine neue Notiz.</summary>
    NoteMissing,
}

public enum TrashRestoreMode { InPlace, AsCopy, AsNewNote }

/// <summary>Wohin der Eintrag zurückkam. FolderMissing: Der ursprüngliche Ordner fehlt, die Notiz steht ohne Ordner.
/// FolderProblem: Die Zuordnung zum Ordner ließ sich nicht speichern.</summary>
public sealed record TrashRestoreResult(Guid NoteId, Guid? PageId, int PageNumber, bool FolderMissing, string? FolderProblem);

/// <summary>Der Papierkorb: Ordner „papierkorb“ neben den Notizen, je Eintrag ein Unterordner mit entry.json und dem Inhalt
/// als gewöhnlicher Notizordner. Die Übersicht übergeht ihn, weil sein Name keine Notizkennung ist.
/// Jeder Übergang hat genau einen Schritt, ab dem der neue Stand gilt (Umbenennen eines Ordners oder Austausch von note.json).
/// Davor gilt der alte Stand; Recover bringt nach einem Absturz alles in einen eindeutigen Zustand.</summary>
public sealed class Trash(NoteStore store)
{
    public const string DirName = "papierkorb";
    public const int EntrySchema = 1;
    internal const string EntryFile = "entry.json";
    private const string PendingFile = "pending.json";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);
    private const int MaxTries = 10;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    /// <summary>Ein angefangener Übergang. Remove: Seite wird gelöscht. Restore: Eintrag wird wiederhergestellt.
    /// Ob er schon gilt, zeigt der Zustand der Zielnotiz (TargetPage null: die Notiz selbst).</summary>
    private enum PendingAction { Remove, Restore }
    private sealed record Pending(PendingAction Action, Guid TargetNote, Guid? TargetPage);

    public NoteStore Store => store;
    public string Dir => Path.Combine(store.Root, DirName);
    /// <summary>Hier entsteht ein Eintrag oder eine Notiz, bevor sie mit einem Umbenennen an ihren Platz kommt.</summary>
    private string WorkDir => Path.Combine(Dir, ".arbeit");
    /// <summary>Endgültig gelöschte Einträge kommen erst hierher und werden dann gelöscht.</summary>
    private string GoneDir => Path.Combine(Dir, ".weg");
    internal string EntryDir(Guid id) => Path.Combine(Dir, id.ToString("N"));
    private string ContentDir(Guid id, Guid noteId) => Path.Combine(EntryDir(id), noteId.ToString("N"));
    private string PendingPath(Guid id) => Path.Combine(EntryDir(id), PendingFile);

    /// <summary>Der Inhalt eines Eintrags als Notizablage; die Notiz darin hat die Kennung Entry.NoteId.</summary>
    public NoteStore ContentOf(Guid id) => new(EntryDir(id));

    // --- Lesen ---

    /// <summary>Alle Einträge, die zuletzt gelöschten zuerst. Einträge mitten in einem Übergang fehlen.</summary>
    public IReadOnlyList<TrashItem> List()
    {
        if (!Directory.Exists(Dir)) return [];
        var items = new List<TrashItem>();
        foreach (var id in EntryIds())
        {
            if (File.Exists(PendingPath(id))) continue;
            try
            {
                var entry = ReadEntry(id);
                // Eine leere Hülle entsteht kurz beim Löschen und Wiederherstellen ganzer Notizen; der nächste Start räumt sie weg.
                if (Directory.Exists(ContentDir(id, entry.NoteId))) items.Add(new(id, entry, null));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                items.Add(new(id, null, e.Message));
            }
        }
        return [.. items.OrderByDescending(i => i.Entry?.Deleted ?? DateTimeOffset.MinValue)];
    }

    /// <summary>Liegt die Notiz selbst (nicht nur eine ihrer Seiten) im Papierkorb?</summary>
    public bool HasNote(Guid noteId) => List().Any(i => i.Entry is { Kind: TrashKind.Note } e && e.NoteId == noteId);

    /// <summary>Die Seite einer Seiten-Notiz bzw. die erste Seite einer Notiz, für die Vorschau.</summary>
    public NotePage? LoadFirstPage(TrashItem item) => item.Entry is { } e ? ContentOf(item.Id).LoadFirstPage(e.NoteId) : null;

    public static TrashEntry ParseEntry(byte[] data)
    {
        var entry = JsonSerializer.Deserialize<TrashEntry>(data, Json) ?? throw new InvalidDataException("Leerer Papierkorbeintrag");
        if (entry.Schema < 1 || entry.Schema > EntrySchema) throw new InvalidDataException($"Unbekannte Dateiversion {entry.Schema}");
        if (!Enum.IsDefined(entry.Kind) || entry.NoteTitle is null || entry.FolderPath is null || entry.Id == Guid.Empty || entry.NoteId == Guid.Empty)
            throw new InvalidDataException("Ungültiger Papierkorbeintrag");
        if (entry.Kind == TrashKind.Page && (entry.PageId is null || entry.PageNumber < 1)) throw new InvalidDataException("Ungültiger Papierkorbeintrag");
        if (entry.ReplacementPaper is { IsValid: false }) throw new InvalidDataException("Ungültiges Papiermuster");
        return entry;
    }

    internal TrashEntry ReadEntry(Guid id)
    {
        var entry = ParseEntry(File.ReadAllBytes(Path.Combine(EntryDir(id), EntryFile)));
        if (entry.Id != id) throw new InvalidDataException("Ungültiger Papierkorbeintrag");
        return entry;
    }

    private IEnumerable<Guid> EntryIds()
    {
        if (!Directory.Exists(Dir)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(Dir))
            if (Guid.TryParseExact(Path.GetFileName(dir), "N", out var id)) yield return id;
    }

    // --- In den Papierkorb ---

    /// <summary>Legt eine ganze Notiz in den Papierkorb. Sie darf nicht geöffnet sein.
    /// Der Notizordner wird nur umbenannt; Seiten, Striche, Objekte und Vorlagen bleiben Byte für Byte, wie sie sind.</summary>
    public TrashEntry TrashNote(Guid noteId, FolderStore folders)
    {
        if (!Directory.Exists(store.NoteDir(noteId))) throw new RandnotizException("Diese Notiz gibt es nicht mehr.");
        var (title, pageCount) = DescribeNote(noteId);
        var folder = folders.Find(folders.FolderOf(noteId));
        var entry = new TrashEntry
        {
            Kind = TrashKind.Note, NoteId = noteId, NoteTitle = title, PageCount = pageCount,
            FolderId = folder?.Id, FolderPath = folders.PathOf(folder?.Id),
        };
        try
        {
            var work = Path.Combine(WorkDir, entry.Id.ToString("N"));
            Directory.CreateDirectory(work);
            WriteJson(Path.Combine(work, EntryFile), entry);
            Move(work, EntryDir(entry.Id));
            // Ab hier gilt die Notiz als gelöscht.
            store.ReplaceOnDisk([noteId], () => Move(store.NoteDir(noteId), ContentDir(entry.Id, noteId)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDiscard(entry.Id);
            throw new RandnotizException("Die Notiz konnte nicht in den Papierkorb gelegt werden. Sie ist unverändert.\n" + e.Message, e);
        }
        return entry;
    }

    /// <summary>Legt eine Seite der geöffneten Notiz in den Papierkorb und speichert die Notiz ohne sie.
    /// Die Notiz im Speicher bleibt unverändert; danach muss der Editor die Seite entfernen (NoteEditor.RemoveTrashedPage).
    /// Vorher muss alles Offene gespeichert sein und darf bis danach nicht gespeichert werden.
    /// replacement: neue leere Seite, wenn es die letzte Seite ist.</summary>
    public TrashEntry TrashPage(Note note, NotePage page, FolderStore folders, NotePage? replacement)
    {
        var index = note.Pages.IndexOf(page);
        if (index < 0) throw new ArgumentException("Die Seite gehört nicht zu dieser Notiz.", nameof(page));
        if ((note.Pages.Count == 1) != (replacement is not null)) throw new ArgumentException("Nur die letzte Seite bekommt eine Ersatzseite.", nameof(replacement));
        var folder = folders.Find(folders.FolderOf(note.Id));
        var now = DateTimeOffset.Now;
        var entry = new TrashEntry
        {
            Kind = TrashKind.Page, Deleted = now, NoteId = note.Id, NoteTitle = note.Title, PageCount = note.Pages.Count,
            FolderId = folder?.Id, FolderPath = folders.PathOf(folder?.Id),
            PageId = page.Id, PageNumber = index + 1,
            PreviousPageId = index > 0 ? note.Pages[index - 1].Id : null,
            NextPageId = index < note.Pages.Count - 1 ? note.Pages[index + 1].Id : null,
            ReplacementPageId = replacement?.Id, ReplacementPaper = replacement?.Paper,
        };
        var work = Path.Combine(WorkDir, entry.Id.ToString("N"));
        try
        {
            // 1. Den Eintrag vollständig aufbauen und an seinen Platz stellen, noch als „angefangen“ markiert.
            var content = new NoteStore(work);
            content.Save(new Note { Id = note.Id, Title = note.Title, Created = note.Created, Modified = now, Pages = { page } });
            foreach (var asset in NoteStore.AssetsOf([page])) FileLinks.LinkOrCopy(store.AssetPath(note.Id, asset), content.AssetPath(note.Id, asset));
            WriteJson(Path.Combine(work, EntryFile), entry);
            WriteJson(Path.Combine(work, PendingFile), new Pending(PendingAction.Remove, note.Id, page.Id));
            Move(work, EntryDir(entry.Id));

            // 2. Die Notiz ohne die Seite speichern. Mit dem Austausch von note.json gilt die Seite als gelöscht.
            var pages = note.Pages.Where(p => p != page).ToList();
            if (replacement is not null) pages.Insert(0, replacement);
            var updated = new Note { Id = note.Id, Title = note.Title, Created = note.Created, Modified = now, Pages = pages };
            store.Write(store.Capture(updated, replacement is null ? [] : [replacement.Id]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(work);
            TryDiscard(entry.Id);
            if (replacement is not null) TryDeleteFile(store.InkPath(note.Id, replacement.Id)); // nie in note.json angekommen
            throw new RandnotizException("Die Seite konnte nicht in den Papierkorb gelegt werden. Sie bleibt in der Notiz.\n" + e.Message, e);
        }
        TryDeleteFile(PendingPath(entry.Id));
        // Die Strichdatei gehört nicht mehr zur Notiz; ihr Inhalt liegt im Papierkorb.
        TryDeleteFile(store.InkPath(note.Id, page.Id));
        return entry;
    }

    // --- Wiederherstellen ---

    /// <summary>Was beim Wiederherstellen dieses Eintrags gilt.</summary>
    public TrashSituation Check(Guid id)
    {
        var entry = ReadEntry(id);
        var noteIsActive = Directory.Exists(store.NoteDir(entry.NoteId));
        if (entry.Kind == TrashKind.Note) return noteIsActive ? TrashSituation.ActiveExists : TrashSituation.Ready;
        if (noteIsActive) return store.PageIdsOf(entry.NoteId).Contains(entry.PageId!.Value) ? TrashSituation.ActiveExists : TrashSituation.Ready;
        return HasNote(entry.NoteId) ? TrashSituation.NoteInTrash : TrashSituation.NoteMissing;
    }

    /// <summary>Die Wiederherstellungsart, die zur Lage passt.</summary>
    public static TrashRestoreMode ModeFor(TrashSituation situation) => situation switch
    {
        TrashSituation.Ready => TrashRestoreMode.InPlace,
        TrashSituation.ActiveExists => TrashRestoreMode.AsCopy,
        _ => TrashRestoreMode.AsNewNote,
    };

    /// <summary>Stellt den Eintrag wieder her und entfernt ihn aus dem Papierkorb. mode muss zu Check passen;
    /// die Rückfragen dazu stellt die Oberfläche vorher. Schlägt etwas fehl, bleibt der Eintrag im Papierkorb und die Notizen unverändert.</summary>
    public TrashRestoreResult Restore(Guid id, TrashRestoreMode mode, FolderStore folders)
    {
        if (File.Exists(PendingPath(id))) throw new RandnotizException("Dieser Eintrag wird gerade bearbeitet. Bitte Randnotiz neu starten.");
        var entry = ReadEntry(id);
        if (mode != ModeFor(Check(id))) throw new InvalidOperationException("Die Lage hat sich geändert. Bitte noch einmal versuchen.");
        var work = Path.Combine(WorkDir, Guid.NewGuid().ToString("N"));
        TrashRestoreResult result;
        try
        {
            result = entry.Kind == TrashKind.Note ? RestoreNote(id, entry, mode == TrashRestoreMode.AsCopy, work, folders) : RestorePage(id, entry, mode, work, folders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or RandnotizException)
        {
            TryDeleteDirectory(work);
            TrySettle(id);
            var what = entry.Kind == TrashKind.Note ? "Die Notiz" : "Die Seite";
            throw new RandnotizException($"{what} konnte nicht wiederhergestellt werden. Der Eintrag bleibt im Papierkorb.\n" + (e.InnerException?.Message ?? e.Message), e);
        }
        TryDiscard(id);
        return result;
    }

    private TrashRestoreResult RestoreNote(Guid id, TrashEntry entry, bool asCopy, string work, FolderStore folders)
    {
        var noteId = entry.NoteId;
        if (asCopy)
        {
            // Neue Kennungen für Notiz, Seiten, Striche und Objekte; die aktive Notiz bleibt unberührt.
            var original = ContentOf(id).Load(entry.NoteId);
            var copy = new Note { Title = original.Title, Created = original.Created, Modified = DateTimeOffset.Now };
            copy.Pages.AddRange(original.Pages.Select(p => p.Duplicate()));
            BuildNote(copy, ContentOf(id), entry.NoteId, work);
            noteId = copy.Id;
            WriteJson(PendingPath(id), new Pending(PendingAction.Restore, noteId, null));
            store.ReplaceOnDisk([noteId], () => Move(Path.Combine(work, noteId.ToString("N")), store.NoteDir(noteId)));
        }
        else
        {
            WriteJson(PendingPath(id), new Pending(PendingAction.Restore, noteId, null));
            store.ReplaceOnDisk([noteId], () => Move(ContentDir(id, noteId), store.NoteDir(noteId)));
        }
        var (missing, problem) = PlaceInFolder(noteId, entry.FolderId, folders);
        return new(noteId, null, 0, missing, problem);
    }

    private TrashRestoreResult RestorePage(Guid id, TrashEntry entry, TrashRestoreMode mode, string work, FolderStore folders)
    {
        var page = ContentOf(id).Load(entry.NoteId).Pages.Single();
        if (mode == TrashRestoreMode.AsCopy) page = page.Duplicate();

        if (mode == TrashRestoreMode.AsNewNote)
        {
            var note = new Note { Title = entry.NoteTitle, Pages = { page } };
            BuildNote(note, ContentOf(id), entry.NoteId, work);
            WriteJson(PendingPath(id), new Pending(PendingAction.Restore, note.Id, page.Id));
            store.ReplaceOnDisk([note.Id], () => Move(Path.Combine(work, note.Id.ToString("N")), store.NoteDir(note.Id)));
            var (missing, problem) = PlaceInFolder(note.Id, entry.FolderId, folders);
            return new(note.Id, page.Id, 1, missing, problem);
        }

        var target = store.Load(entry.NoteId);
        var pages = target.Pages;
        var replacement = UntouchedReplacement(entry, pages);
        if (replacement is not null) pages.Remove(replacement);
        var index = InsertIndex(entry, pages);
        pages.Insert(index, page);
        // Was hier neu entsteht, wird bei einem Fehler wieder entfernt; die Notiz bleibt so Datei für Datei, wie sie war.
        var added = NoteStore.AssetsOf([page]).Select(a => store.AssetPath(target.Id, a)).Append(store.InkPath(target.Id, page.Id)).Where(p => !File.Exists(p)).ToList();
        try
        {
            foreach (var asset in NoteStore.AssetsOf([page])) FileLinks.LinkOrCopy(ContentOf(id).AssetPath(entry.NoteId, asset), store.AssetPath(target.Id, asset));
            target.Modified = DateTimeOffset.Now;
            WriteJson(PendingPath(id), new Pending(PendingAction.Restore, target.Id, page.Id));
            // Mit dem Austausch von note.json ist die Seite wieder da.
            store.Write(store.Capture(target, [page.Id]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!store.PageIdsOf(target.Id).Contains(page.Id)) added.ForEach(TryDeleteFile);
            throw;
        }
        if (replacement is not null) TryDeleteFile(store.InkPath(target.Id, replacement.Id));
        return new(target.Id, page.Id, index + 1, false, null);
    }

    /// <summary>Regel für die Stelle: hinter die frühere Vorgängerin, sonst vor die frühere Nachfolgerin,
    /// sonst an die frühere Nummer (höchstens ans Ende). So bleibt die Nachbarschaft auch nach Umsortieren und Löschen anderer Seiten.</summary>
    internal static int InsertIndex(TrashEntry entry, List<NotePage> pages)
    {
        if (entry.PreviousPageId is { } previous && pages.FindIndex(p => p.Id == previous) is var before and >= 0) return before + 1;
        if (entry.NextPageId is { } next && pages.FindIndex(p => p.Id == next) is var after and >= 0) return after;
        return Math.Clamp(entry.PageNumber - 1, 0, pages.Count);
    }

    /// <summary>Die leere Ersatzseite, solange sie noch ganz unberührt ist: ohne Striche, Objekte und Vorlage, mit dem Papier von damals.
    /// Wurde darauf geschrieben oder das Papier geändert, bleibt sie.</summary>
    internal static NotePage? UntouchedReplacement(TrashEntry entry, List<NotePage> pages)
        => entry.ReplacementPageId is { } id && pages.FirstOrDefault(p => p.Id == id) is { } page
           && page.Strokes.IsEmpty && page.Objects.IsEmpty && page.Background is null && page.Paper == (entry.ReplacementPaper ?? PaperPattern.Plain)
            ? page : null;

    /// <summary>Schreibt eine Notiz in den Arbeitsordner und holt ihre Vorlagen aus dem Eintrag.</summary>
    private static void BuildNote(Note note, NoteStore source, Guid sourceNoteId, string work)
    {
        var target = new NoteStore(work);
        target.Save(note);
        foreach (var asset in NoteStore.AssetsOf(note.Pages)) FileLinks.LinkOrCopy(source.AssetPath(sourceNoteId, asset), target.AssetPath(note.Id, asset));
    }

    /// <summary>Zurück in den Ordner von damals, wenn es ihn noch gibt; sonst ohne Ordner.</summary>
    private static (bool Missing, string? Problem) PlaceInFolder(Guid noteId, Guid? folderId, FolderStore folders)
    {
        var target = folders.Find(folderId)?.Id;
        var missing = folderId is not null && target is null;
        if (folders.Error is not null || folders.FolderOf(noteId) == target) return (missing, null);
        try { folders.MoveNote(noteId, target); }
        catch (RandnotizException e) { return (missing, e.Message); }
        return (missing, null);
    }

    // --- Endgültig löschen ---

    /// <summary>Löscht einen Eintrag endgültig. Andere Einträge und aktive Notizen bleiben unberührt,
    /// auch wenn sie dieselben Vorlagen benutzen: Jeder hat seine eigene Datei bzw. seinen eigenen Verweis darauf.</summary>
    public void Delete(Guid id)
    {
        try { Discard(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RandnotizException("Der Eintrag konnte nicht gelöscht werden. Er bleibt im Papierkorb.\n" + e.Message, e);
        }
    }

    /// <summary>Löscht genau die genannten Einträge (die bestätigten). Liefert, wie viele nicht gelöscht werden konnten.</summary>
    public int DeleteAll(IReadOnlyCollection<Guid> ids)
    {
        var failed = 0;
        foreach (var id in ids)
        {
            try { Discard(id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        }
        return failed;
    }

    /// <summary>Erst umbenennen (sofort und ohne Platz), dann löschen. Ein halb gelöschter Eintrag erscheint so nie in der Liste.</summary>
    private void Discard(Guid id)
    {
        if (!Directory.Exists(EntryDir(id))) return;
        Directory.CreateDirectory(GoneDir);
        var gone = Path.Combine(GoneDir, Guid.NewGuid().ToString("N"));
        Move(EntryDir(id), gone);
        TryDeleteDirectory(gone);
    }

    private void TryDiscard(Guid id)
    {
        try { Discard(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Recover räumt beim nächsten Start auf */ }
    }

    // --- Nach einem Absturz ---

    /// <summary>Bringt den Papierkorb nach einer Unterbrechung in einen eindeutigen Zustand. Beim Start vor dem ersten Lesen der Notizen aufrufen.
    /// Bleibt ein Eintrag unklar (etwa weil seine Notiz nicht lesbar ist), bleibt er verborgen und unverändert.</summary>
    public static void Recover(NoteStore store)
    {
        var trash = new Trash(store);
        if (!Directory.Exists(trash.Dir)) return;
        TryDeleteDirectory(trash.WorkDir);
        TryDeleteDirectory(trash.GoneDir);
        List<Guid> ids;
        try { ids = [.. trash.EntryIds()]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // der Papierkorb bleibt dann leer angezeigt
        foreach (var id in ids)
        {
            try { trash.Settle(id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or RandnotizException)
            {
                /* bleibt, wie es ist */
            }
        }
    }

    /// <summary>Ein angefangener Übergang gilt, wenn die Zielnotiz schon im neuen Zustand ist; sonst gilt der alte.</summary>
    private void Settle(Guid id)
    {
        if (File.Exists(PendingPath(id)))
        {
            var pending = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(PendingPath(id)), Json) ?? throw new InvalidDataException("Leere Markierung");
            var pageIsActive = IsActive(pending.TargetNote, pending.TargetPage);
            var oldStateStays = pending.Action == PendingAction.Remove ? pageIsActive : !pageIsActive;
            if (oldStateStays && pending.Action == PendingAction.Remove) Discard(id);   // Seite ist noch in der Notiz
            else if (oldStateStays) File.Delete(PendingPath(id));                       // Eintrag bleibt im Papierkorb
            else if (pending.Action == PendingAction.Remove) File.Delete(PendingPath(id)); // Seite liegt im Papierkorb
            else Discard(id);                                                           // wiederhergestellt
            return;
        }
        var entry = ReadEntry(id);
        // Eine ganze Notiz ohne Inhalt: Das Löschen kam nicht bis zum Umbenennen, oder das Wiederherstellen ist fertig.
        if (entry.Kind == TrashKind.Note && !Directory.Exists(ContentDir(id, entry.NoteId))) Discard(id);
    }

    private void TrySettle(Guid id)
    {
        try { Settle(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or RandnotizException)
        {
            /* der nächste Start versucht es wieder */
        }
    }

    private bool IsActive(Guid noteId, Guid? pageId)
    {
        if (!Directory.Exists(store.NoteDir(noteId))) return false;
        return pageId is not { } page || store.PageIdsOf(noteId).Contains(page);
    }

    // --- Sicherung ---

    /// <summary>Alle Dateien eines Eintrags für die Sicherung, relativ zum Eintragsordner: entry.json und die benutzten Dateien des Inhalts.</summary>
    internal IReadOnlyList<(string Name, byte[] Data)> ReadFiles(Guid id)
    {
        var entry = ReadEntry(id);
        var files = new List<(string, byte[])> { (EntryFile, File.ReadAllBytes(Path.Combine(EntryDir(id), EntryFile))) };
        files.AddRange(ContentOf(id).ReadFiles(entry.NoteId).Select(f => ($"{entry.NoteId:N}/{f.Name}", f.Data)));
        return files;
    }

    /// <summary>Gleicher Inhalt heißt: gleiche Art, gleiche Notiz/Seite und gleiche Dateien. Bei einer Seite zählt nur die Seite selbst,
    /// nicht Titel und Datum der Notiz, aus der sie kam.</summary>
    internal static string ContentKey(TrashEntry entry, IEnumerable<(string Name, byte[] Data)> contentFiles)
    {
        var parts = new List<string> { entry.Kind.ToString(), entry.NoteId.ToString("N"), entry.PageId?.ToString("N") ?? "" };
        foreach (var (name, data) in contentFiles.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (name == "note.json" && entry.Kind == TrashKind.Page) parts.Add("page:" + BackupFormat.HashOf(PageRecord(data)));
            else parts.Add(name + ":" + BackupFormat.HashOf(data));
        }
        return string.Join('|', parts);
    }

    internal string ContentKey(Guid id)
    {
        var entry = ReadEntry(id);
        return ContentKey(entry, ContentOf(id).ReadFiles(entry.NoteId));
    }

    private static byte[] PageRecord(byte[] noteJson)
    {
        using var document = JsonDocument.Parse(noteJson);
        return JsonSerializer.SerializeToUtf8Bytes(document.RootElement.GetProperty("pages")[0]);
    }

    // --- Hilfen ---

    private (string Title, int PageCount) DescribeNote(Guid noteId)
    {
        try
        {
            var note = store.Load(noteId);
            return (note.Title, note.Pages.Count);
        }
        catch (RandnotizException) { return ("Beschädigte Notiz", 0); }
    }

    internal static void WriteJson<T>(string path, T value) => NoteStore.AtomicWrite(path, JsonSerializer.SerializeToUtf8Bytes(value, Json));

    /// <summary>Unter Windows sperren Virenscanner und Suche neue Dateien oft kurz. Dann hilft Warten.</summary>
    internal static void Move(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MaxTries && OperatingSystem.IsWindows())
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* der nächste Start räumt auf */ }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* stört nicht */ }
    }
}

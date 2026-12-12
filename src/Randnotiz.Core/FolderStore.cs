using System.Collections.Immutable;
using System.Text.Json;

namespace Randnotiz.Core;

/// <summary>Ein Ordner. Ohne ParentId liegt er auf der obersten Ebene.</summary>
public sealed record NoteFolder(Guid Id, string Name, Guid? ParentId);

/// <summary>Ordner und die Zuordnung der Notizen, gespeichert in folders.json neben den Notizen.
/// Die Notizen selbst werden dabei nie verändert. Jede Änderung ist sofort auf der Platte.</summary>
public sealed class FolderStore
{
    public const int MaxNameLength = 100;
    private const int Schema = 1;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private sealed record FoldersFile(int Schema, List<NoteFolder> Folders, Dictionary<Guid, Guid> Notes);

    /// <summary>Unveränderlicher Stand: alle Ordner und der Ordner je Notiz.</summary>
    private sealed record State(ImmutableDictionary<Guid, NoteFolder> Folders, ImmutableDictionary<Guid, Guid> Notes);

    private readonly NoteStore _notes;
    private static readonly State Empty = new(ImmutableDictionary<Guid, NoteFolder>.Empty, ImmutableDictionary<Guid, Guid>.Empty);
    private State _state = Empty;

    /// <summary>Gesetzt, wenn folders.json nicht lesbar ist. Dann bleibt die Datei unverändert und alles gesperrt.</summary>
    public string? Error { get; private set; }

    private string FilePath => Path.Combine(_notes.Root, "folders.json");

    public FolderStore(NoteStore notes)
    {
        _notes = notes;
        Reload();
    }

    /// <summary>Liest den Stand neu von der Platte.</summary>
    internal void Reload()
    {
        (_state, Error) = (Empty, null);
        if (!File.Exists(FilePath)) return;
        try { _state = Parse(File.ReadAllBytes(FilePath)); }
        catch (Exception e) { Error = "Die Notizbücher können nicht gelesen werden. Deine Notizen sind alle unter „Alle Notizen“.\n" + e.Message; }
    }

    public NoteFolder? Find(Guid? id) => id is { } known ? _state.Folders.GetValueOrDefault(known) : null;

    /// <summary>Der Ordner einer Notiz; null heißt: in keinem Ordner.</summary>
    public Guid? FolderOf(Guid noteId) => _state.Notes.TryGetValue(noteId, out var folder) ? folder : null;

    /// <summary>Direkte Unterordner nach Namen; null steht für die oberste Ebene.</summary>
    public IReadOnlyList<NoteFolder> Children(Guid? parentId)
        => [.. _state.Folders.Values.Where(f => f.ParentId == parentId).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Alle Ordner, jeder direkt gefolgt von seinen Unterordnern.</summary>
    public IReadOnlyList<(NoteFolder Folder, int Depth)> Tree()
    {
        var result = new List<(NoteFolder, int)>();
        AddChildren(null, 0);
        return result;

        void AddChildren(Guid? parentId, int depth)
        {
            foreach (var folder in Children(parentId))
            {
                result.Add((folder, depth));
                AddChildren(folder.Id, depth + 1);
            }
        }
    }

    /// <summary>Der Weg zum Ordner, zum Beispiel „Studium › Mathe“. Leer ohne Ordner.</summary>
    public string PathOf(Guid? id)
    {
        var names = new List<string>();
        for (var folder = Find(id); folder is not null; folder = Find(folder.ParentId)) names.Insert(0, folder.Name);
        return string.Join(" › ", names);
    }

    /// <summary>Wie viele Notizen direkt in einem Notizbuch liegen (ohne die der Unternotizbücher).
    /// Notizen im Papierkorb zählen nicht mit. Notizbücher ohne Notizen fehlen.</summary>
    public IReadOnlyDictionary<Guid, int> NoteCounts()
        => _state.Notes
            .Where(n => _state.Folders.ContainsKey(n.Value) && _notes.Exists(n.Key))
            .GroupBy(n => n.Value)
            .ToDictionary(group => group.Key, group => group.Count());

    public bool IsEmpty(Guid id) => Children(id).Count == 0 && !_state.Notes.Any(n => n.Value == id && _notes.Exists(n.Key));

    /// <summary>false für den Ordner selbst, seine Unterordner und unbekannte Ziele.</summary>
    public bool CanMove(Guid id, Guid? newParentId)
    {
        if (Find(id) is null) return false;
        if (newParentId is null) return true;
        if (Find(newParentId) is null) return false;
        for (var folder = Find(newParentId); folder is not null; folder = Find(folder.ParentId))
            if (folder.Id == id) return false;
        return true;
    }

    public NoteFolder Create(string name, Guid? parentId)
    {
        if (parentId is not null) Require(parentId.Value);
        var folder = new NoteFolder(Guid.NewGuid(), CleanName(name), parentId);
        CheckNameIsFree(folder);
        SaveFolder(folder);
        return folder;
    }

    public void Rename(Guid id, string name)
    {
        var folder = Require(id) with { Name = CleanName(name) };
        CheckNameIsFree(folder);
        SaveFolder(folder);
    }

    /// <summary>Verschiebt den Ordner mit allem, was darin liegt.</summary>
    public void Move(Guid id, Guid? newParentId)
    {
        var folder = Require(id);
        if (!CanMove(id, newParentId))
            throw new RandnotizException("Ein Notizbuch kann nicht in sich selbst oder in ein Notizbuch darin verschoben werden.");
        folder = folder with { ParentId = newParentId };
        CheckNameIsFree(folder);
        SaveFolder(folder);
    }

    public void Delete(Guid id)
    {
        Require(id);
        if (!IsEmpty(id))
            throw new RandnotizException("Das Notizbuch ist nicht leer. Verschiebe zuerst seine Notizen und die Notizbücher darin.");
        // Einträge von Notizen, die es nicht mehr gibt, verschwinden mit dem Ordner.
        Save(new State(_state.Folders.Remove(id), _state.Notes.RemoveRange(_state.Notes.Where(n => n.Value == id).Select(n => n.Key))));
    }

    public void MoveNote(Guid noteId, Guid? folderId)
    {
        if (folderId is { } target) Require(target);
        Save(_state with { Notes = folderId is { } id ? _state.Notes.SetItem(noteId, id) : _state.Notes.Remove(noteId) });
    }

    // --- Sicherung und Wiederherstellung ---

    /// <summary>Alle Ordner und die Zuordnung der genannten Notizen, im Format von folders.json.</summary>
    internal byte[] Serialize(IReadOnlyCollection<Guid> notes)
        => Serialize(_state with { Notes = _state.Notes.RemoveRange(_state.Notes.Keys.Except(notes)) });

    /// <summary>Notizen, die in dieser Ordnerdatei einem Ordner zugeordnet sind. Wirft bei einer ungültigen Datei.</summary>
    internal static IEnumerable<Guid> AssignedNotes(byte[] foldersFile) => Parse(foldersFile).Notes.Keys;

    internal int CountNewFolders(byte[] backup) => Merge(Parse(backup), []).State.Folders.Count - _state.Folders.Count;

    /// <summary>Der jetzige Stand, ergänzt um fehlende Ordner der Sicherung und die Plätze der neuen Notizen.
    /// Vorhandene Ordner und die Plätze vorhandener Notizen bleiben. File null heißt: nichts zu ändern.
    /// FolderMap ordnet jedem Ordner der Sicherung den Ordner zu, der ihm hier entspricht (für Papierkorbeinträge).</summary>
    internal (byte[]? File, IReadOnlyDictionary<Guid, Guid> FolderMap) Merge(byte[] backup, IReadOnlyCollection<Guid> newNotes)
    {
        var (merged, map) = Merge(Parse(backup), newNotes);
        return (merged == _state ? null : Serialize(merged), map);
    }

    private (State State, Dictionary<Guid, Guid> Map) Merge(State backup, IReadOnlyCollection<Guid> newNotes)
    {
        var folders = _state.Folders;
        var known = new Dictionary<Guid, Guid>(); // Ordner der Sicherung -> Ordner hier
        AddChildren(null);

        var notes = _state.Notes;
        foreach (var id in newNotes)
            notes = backup.Notes.TryGetValue(id, out var folder) ? notes.SetItem(id, known[folder]) : notes.Remove(id);
        return (folders == _state.Folders && notes == _state.Notes ? _state : new State(folders, notes), known);

        void AddChildren(Guid? backupParent)
        {
            Guid? parent = backupParent is { } id ? known[id] : null;
            foreach (var folder in backup.Folders.Values.Where(f => f.ParentId == backupParent).OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                var here = FindByName(parent, folder.Name) ?? Add(folder, parent);
                known[folder.Id] = here.Id;
                AddChildren(folder.Id);
            }
        }

        NoteFolder? FindByName(Guid? parent, string name)
        {
            // Wie beim Anlegen zählen Groß und Klein nicht; der genau gleiche Name geht aber vor.
            var siblings = folders.Values.Where(f => f.ParentId == parent && string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();
            return siblings.FirstOrDefault(f => f.Name == name) ?? siblings.FirstOrDefault();
        }

        NoteFolder Add(NoteFolder folder, Guid? parent)
        {
            // Die Kennung kann hier schon einem umbenannten oder verschobenen Ordner gehören.
            var added = new NoteFolder(folders.ContainsKey(folder.Id) ? Guid.NewGuid() : folder.Id, folder.Name, parent);
            folders = folders.Add(added.Id, added);
            return added;
        }
    }

    private NoteFolder Require(Guid id) => Find(id) ?? throw new RandnotizException("Dieses Notizbuch gibt es nicht mehr.");

    private static string CleanName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new RandnotizException("Bitte einen Namen eingeben.");
        if (name.Length > MaxNameLength) throw new RandnotizException($"Der Name darf höchstens {MaxNameLength} Zeichen lang sein.");
        return name;
    }

    private void CheckNameIsFree(NoteFolder folder)
    {
        var taken = Children(folder.ParentId).Any(f => f.Id != folder.Id && string.Equals(f.Name, folder.Name, StringComparison.CurrentCultureIgnoreCase));
        if (taken) throw new RandnotizException($"Dort gibt es schon ein Notizbuch „{folder.Name}“.");
    }

    private void SaveFolder(NoteFolder folder) => Save(_state with { Folders = _state.Folders.SetItem(folder.Id, folder) });

    /// <summary>Der neue Stand gilt erst, wenn er sicher geschrieben ist.</summary>
    private void Save(State state)
    {
        if (Error is not null) throw new RandnotizException(Error);
        try
        {
            Directory.CreateDirectory(_notes.Root);
            NoteStore.AtomicWrite(FilePath, Serialize(state));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RandnotizException("Die Notizbücher konnten nicht gespeichert werden. Es hat sich nichts geändert.\n" + e.Message, e);
        }
        _state = state;
    }

    private static byte[] Serialize(State state)
        => JsonSerializer.SerializeToUtf8Bytes(new FoldersFile(Schema, [.. state.Folders.Values], state.Notes.ToDictionary()), Json);

    private static State Parse(byte[] data)
    {
        var file = JsonSerializer.Deserialize<FoldersFile>(data, Json) ?? throw new InvalidDataException("Leere Notizbuchdatei");
        if (file.Schema != Schema) throw new InvalidDataException($"Unbekannte Dateiversion {file.Schema}");
        if (file.Folders is null || file.Notes is null || file.Folders.Any(f => string.IsNullOrWhiteSpace(f?.Name)))
            throw new InvalidDataException("Ungültige Notizbuchdatei");
        var folders = file.Folders.ToImmutableDictionary(f => f.Id);
        if (file.Notes.Values.Any(id => !folders.ContainsKey(id))) throw new InvalidDataException("Notizbuch fehlt");
        foreach (var folder in file.Folders) CheckReachesTop(folder, folders);
        return new State(folders, file.Notes.ToImmutableDictionary());
    }

    private static void CheckReachesTop(NoteFolder folder, ImmutableDictionary<Guid, NoteFolder> folders)
    {
        var steps = 0;
        for (var current = folder; current.ParentId is { } parent; steps++)
        {
            if (steps > folders.Count) throw new InvalidDataException("Notizbücher liegen ineinander");
            current = folders.GetValueOrDefault(parent) ?? throw new InvalidDataException("Notizbuch fehlt");
        }
    }
}

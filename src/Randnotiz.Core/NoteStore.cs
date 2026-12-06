using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Ein Ordner je Notiz:
/// note.json (Titel, Seiten, Objekte), ink/&lt;Seite&gt;.json (Striche), assets/&lt;sha256&gt;.&lt;ext&gt; (Vorlagen).</summary>
public sealed class NoteStore(string root)
{
    /// <summary>Strichdateien ohne Bleistift, Füller und Textmarker behalten Version 1 und bleiben Byte für Byte wie in 0.6.1.
    /// Version 2 hält ältere Programme davon ab, die Strichart unbemerkt wegzulassen (sie würden „kind“ überlesen).</summary>
    private const int PlainInkSchema = 1, InkWithKindsSchema = 2;
    /// <summary>Notizen ohne Objekte behalten Version 1. Version 2 hält ältere Programme davon ab,
    /// die Notiz zu öffnen und dabei die Objekte zu verlieren.</summary>
    /// <summary>Version 3, sobald eine Seite ein Papiermuster hat (ab 0.8.0). 0.7.1 würde das Feld „paper“ sonst überlesen
    /// und beim nächsten Speichern still verlieren; so meldet es „Unbekannte Dateiversion 3“ und lässt die Dateien in Ruhe.</summary>
    /// <summary>Version 4, sobald ein Bild gedreht oder zugeschnitten ist (ab 0.14.0). 0.13.x würde „rotation“ und „crop“ überlesen,
    /// das Bild ungedreht und ganz zeigen und beim nächsten Speichern beides still verlieren; so meldet es „Unbekannte Dateiversion 4“.</summary>
    private const int PlainNoteSchema = 1, NoteWithObjectsSchema = 2, NoteWithPaperSchema = 3, NoteWithImageEditsSchema = 4;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly Lock _writeLock = new();
    private readonly Dictionary<Guid, long> _written = [];
    private long _version;

    private sealed record NoteFile(int Schema, Guid Id, string Title, DateTimeOffset Created, DateTimeOffset Modified, List<PageFile> Pages);
    private sealed record PageFile(Guid Id, double Width, double Height, PageBackground? Background,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<PageObject>? Objects = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaperPattern? Paper = null);
    private sealed record InkFile(int Schema, List<StrokeFile> Strokes);
    private sealed record StrokeFile(Guid Id, uint Argb, float Width, float[] Points,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] InkKind Kind = InkKind.Pen);

    /// <summary>Unveränderliche Momentaufnahme; darf in einem anderen Thread geschrieben werden.</summary>
    public sealed class Snapshot
    {
        public required long Version { get; init; }
        public required Guid NoteId { get; init; }
        public required byte[] NoteJson { get; init; }
        public required List<(Guid PageId, System.Collections.Immutable.ImmutableArray<InkStroke> Strokes)> Ink { get; init; }
    }

    public string Root { get; } = root;
    internal string NoteDir(Guid id) => Path.Combine(Root, id.ToString("N"));
    public string AssetPath(Guid noteId, string asset) => Path.Combine(NoteDir(noteId), "assets", Path.GetFileName(asset));

    public IReadOnlyList<NoteSummary> List()
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<NoteSummary>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var file = Path.Combine(dir, "note.json");
            if (!Guid.TryParse(Path.GetFileName(dir), out var id) || !File.Exists(file)) continue;
            try
            {
                var n = ReadNoteFile(id);
                result.Add(new(id, n.Title, n.Modified, n.Pages.Count, null, n.Pages.Any(p => p.Paper is { Kind: not PaperKind.None } && p.Background is null)));
            }
            catch (Exception e)
            {
                result.Add(new(id, "Beschädigte Notiz", File.GetLastWriteTime(file), 0, e.Message));
            }
        }
        return [.. result.OrderByDescending(n => n.Modified)];
    }

    public Note Load(Guid id)
    {
        try
        {
            var f = ReadNoteFile(id);
            var note = new Note { Id = f.Id, Title = f.Title, Created = f.Created, Modified = f.Modified };
            note.Pages.AddRange(f.Pages.Select(p => ReadPage(id, p)));
            return note;
        }
        catch (Exception e) when (e is not RandnotizException)
        {
            throw new RandnotizException("Die Notiz kann nicht gelesen werden. Die Dateien bleiben unverändert.\n" + e.Message, e);
        }
    }

    /// <summary>Lädt nur die erste Seite, für die Vorschau in der Übersicht.</summary>
    public NotePage? LoadFirstPage(Guid id)
    {
        // Unter Windows würde eine gerade gelesene Datei das Speichern verhindern, daher gemeinsam sperren.
        lock (_writeLock)
        {
            return ReadNoteFile(id).Pages.FirstOrDefault() is { } first ? ReadPage(id, first) : null;
        }
    }

    public bool Exists(Guid id) => File.Exists(Path.Combine(NoteDir(id), "note.json"));

    /// <summary>Ändert nur den Titel in note.json. Seiten, Objekte und Striche bleiben, wie sie sind.
    /// Die Notiz darf dabei nicht im Editor geöffnet sein.</summary>
    public void Rename(Guid id, string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new RandnotizException("Bitte einen Namen eingeben.");
        if (title.Length > Note.MaxTitleLength) throw new RandnotizException($"Der Titel darf höchstens {Note.MaxTitleLength} Zeichen lang sein.");
        try
        {
            lock (_writeLock)
            {
                var file = ReadNoteFile(id);
                if (file.Title == title) return;
                file = file with { Title = title, Modified = DateTimeOffset.Now };
                AtomicWrite(Path.Combine(NoteDir(id), "note.json"), JsonSerializer.SerializeToUtf8Bytes(file, Json));
                // Eine ältere Momentaufnahme darf den neuen Titel nicht überschreiben.
                _written[id] = Interlocked.Increment(ref _version);
            }
        }
        catch (Exception e) when (e is not RandnotizException)
        {
            throw new RandnotizException("Die Notiz konnte nicht umbenannt werden.\n" + e.Message, e);
        }
    }

    public void Save(Note note) => Write(Capture(note, note.Pages.Select(p => p.Id)));

    public Snapshot Capture(Note note, IEnumerable<Guid> dirtyPages)
    {
        var dirty = dirtyPages.ToHashSet();
        var schema = NoteSchemaFor(note.Pages);
        var file = new NoteFile(schema, note.Id, note.Title, note.Created, note.Modified,
            [.. note.Pages.Select(ToFile)]);
        return new Snapshot
        {
            Version = Interlocked.Increment(ref _version),
            NoteId = note.Id,
            NoteJson = JsonSerializer.SerializeToUtf8Bytes(file, Json),
            Ink = [.. note.Pages.Where(p => dirty.Contains(p.Id)).Select(p => (p.Id, p.Strokes))],
        };
    }

    public void Write(Snapshot s)
    {
        lock (_writeLock)
        {
            // Eine ältere Momentaufnahme darf eine neuere nie überschreiben.
            if (_written.GetValueOrDefault(s.NoteId) > s.Version) return;
            Directory.CreateDirectory(Path.Combine(NoteDir(s.NoteId), "ink"));
            foreach (var (pageId, strokes) in s.Ink)
            {
                var ink = new InkFile(InkSchemaFor(strokes), [.. strokes.Select(ToFile)]);
                AtomicWrite(InkPath(s.NoteId, pageId), JsonSerializer.SerializeToUtf8Bytes(ink, Json));
            }
            AtomicWrite(Path.Combine(NoteDir(s.NoteId), "note.json"), s.NoteJson);
            _written[s.NoteId] = s.Version;
        }
    }

    /// <summary>Legt eine Vorlage ab und liefert ihren Namen.</summary>
    public string AddAsset(Guid noteId, byte[] data, string extension)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(data)) + extension;
        var path = AssetPath(noteId, name);
        lock (_writeLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) AtomicWrite(path, data);
        }
        return name;
    }

    /// <summary>Die Seitenkennungen in der gespeicherten note.json, ohne Striche zu lesen.</summary>
    internal IReadOnlyList<Guid> PageIdsOf(Guid id)
    {
        try
        {
            lock (_writeLock) return [.. ReadNoteFile(id).Pages.Select(p => p.Id)];
        }
        catch (Exception e) when (e is not RandnotizException)
        {
            throw new RandnotizException("Die Notiz kann nicht gelesen werden. Die Dateien bleiben unverändert.\n" + e.Message, e);
        }
    }

    /// <summary>Die Vorlagen (PDF, Bild), die diese Seiten als Hintergrund oder Objekt benutzen.</summary>
    internal static IEnumerable<string> AssetsOf(IEnumerable<NotePage> pages)
        => pages.SelectMany(p => p.Objects.Select(o => o.Source).Append(p.Background)).OfType<PageBackground>().Select(b => b.Asset).Distinct();

    /// <summary>Alle Dateien, die zu einer Notiz gehören, relativ zu ihrem Ordner.
    /// Wirft, wenn etwas fehlt oder nicht lesbar ist. Nicht mehr benutzte Vorlagen gehören nicht dazu.</summary>
    internal IReadOnlyList<string> CheckedFiles(Guid id) => [.. ReadFiles(id).Select(f => f.Name)];

    /// <summary>Wie CheckedFiles, mit Inhalt.</summary>
    internal IReadOnlyList<(string Name, byte[] Data)> ReadFiles(Guid id)
    {
        lock (_writeLock)
        {
            var note = Load(id);
            var assets = AssetsOf(note.Pages);
            var names = new List<string> { "note.json" };
            names.AddRange(note.Pages.Select(p => $"ink/{p.Id:N}.json"));
            names.AddRange(assets.Select(a => "assets/" + a));
            try { return [.. names.Select(name => (name, ReadFile(id, name)))]; }
            catch (Exception e) when (e is not RandnotizException)
            {
                throw new RandnotizException("Die Notiz kann nicht gelesen werden. Die Dateien bleiben unverändert.\n" + e.Message, e);
            }
        }
    }

    private byte[] ReadFile(Guid noteId, string name)
    {
        var data = File.ReadAllBytes(Path.Combine(NoteDir(noteId), name));
        // Vorlagen heißen wie ihre Prüfsumme, so fällt eine Beschädigung auf.
        var isAsset = name.StartsWith("assets/", StringComparison.Ordinal);
        if (isAsset && Path.GetFileNameWithoutExtension(name) != BackupFormat.HashOf(data)) throw new InvalidDataException("Vorlage beschädigt: " + name);
        return data;
    }

    /// <summary>Tauscht ganze Notizen auf der Platte aus. Vorher gemerkte Momentaufnahmen dieser Notizen sind danach ungültig.</summary>
    internal void ReplaceOnDisk(IReadOnlyList<Guid> ids, Action replace)
    {
        lock (_writeLock)
        {
            replace();
            foreach (var id in ids) _written[id] = Interlocked.Increment(ref _version);
        }
    }

    internal string InkPath(Guid noteId, Guid pageId) => Path.Combine(NoteDir(noteId), "ink", pageId.ToString("N") + ".json");

    private NoteFile ReadNoteFile(Guid id)
    {
        var f = JsonSerializer.Deserialize<NoteFile>(File.ReadAllBytes(Path.Combine(NoteDir(id), "note.json")), Json)
                ?? throw new InvalidDataException("Leere Notizdatei");
        CheckSchema(f.Schema, NoteWithImageEditsSchema);
        if (f.Id != id || f.Title is null || f.Pages is null) throw new InvalidDataException("Ungültige Notizdatei");
        return f;
    }

    private NotePage ReadPage(Guid noteId, PageFile page)
    {
        // Fehlt die Strichdatei, ist das ein Fehler: nie still mit leerer Seite überschreiben.
        var ink = JsonSerializer.Deserialize<InkFile>(File.ReadAllBytes(InkPath(noteId, page.Id)), Json)
                  ?? throw new InvalidDataException("Leere Strichdatei");
        CheckSchema(ink.Schema, InkWithKindsSchema);
        var objects = page.Objects ?? [];
        foreach (var pageObject in objects) CheckObject(pageObject);
        if (page.Paper is { IsValid: false }) throw new InvalidDataException("Ungültiges Papiermuster");
        if (page.Background is { } background) CheckAsset(noteId, background);
        foreach (var pageObject in objects) CheckAsset(noteId, pageObject.Source);
        return new NotePage
        {
            Id = page.Id, Width = page.Width, Height = page.Height, Background = page.Background,
            Objects = [.. objects],
            Paper = page.Paper ?? PaperPattern.Plain,
            Strokes = [.. ink.Strokes.Select(ToStroke)],
        };
    }

    /// <summary>Die kleinste Version, die alles in der Notiz kennt; so bleiben alte Notizen Byte für Byte, wie sie waren.</summary>
    internal static int NoteSchemaFor(IEnumerable<NotePage> pages)
    {
        var list = pages.ToList();
        if (list.Any(p => p.Objects.Any(o => o.IsEdited))) return NoteWithImageEditsSchema;
        if (list.Any(p => p.Paper != PaperPattern.Plain)) return NoteWithPaperSchema;
        return list.Any(p => p.Objects.Length > 0) ? NoteWithObjectsSchema : PlainNoteSchema;
    }

    internal static int InkSchemaFor(IEnumerable<InkStroke> strokes)
        => strokes.Any(s => s.Kind != InkKind.Pen) ? InkWithKindsSchema : PlainInkSchema;

    private static void CheckSchema(int schema, int newest)
    {
        if (schema < 1 || schema > newest) throw new InvalidDataException($"Unbekannte Dateiversion {schema}");
    }

    private static void CheckObject(PageObject? pageObject)
    {
        if (pageObject is not { Source.Asset: not null, Bounds: { Width: > 0, Height: > 0 } })
            throw new InvalidDataException("Ungültiges Objekt");
        if (!double.IsFinite(pageObject.Rotation) || pageObject.Rotation < 0 || pageObject.Rotation >= 360)
            throw new InvalidDataException("Ungültige Drehung");
        if (pageObject.Crop is { IsValid: false }) throw new InvalidDataException("Ungültiger Ausschnitt");
        if (pageObject.IsEdited && pageObject.Source.Kind != BackgroundKind.Image) throw new InvalidDataException("Ungültiges Objekt");
    }

    private void CheckAsset(Guid noteId, PageBackground source)
    {
        if (!File.Exists(AssetPath(noteId, source.Asset))) throw new FileNotFoundException("Vorlage fehlt: " + source.Asset);
    }

    private static PageFile ToFile(NotePage page)
        => new(page.Id, page.Width, page.Height, page.Background, page.Objects.IsEmpty ? null : [.. page.Objects],
            page.Paper == PaperPattern.Plain ? null : page.Paper);

    private static StrokeFile ToFile(InkStroke s)
    {
        var pts = new float[s.Points.Length * 3];
        for (var i = 0; i < s.Points.Length; i++)
            (pts[i * 3], pts[i * 3 + 1], pts[i * 3 + 2]) = (s.Points[i].X, s.Points[i].Y, s.Points[i].Pressure);
        return new(s.Id, s.Argb, s.Width, pts, s.Kind);
    }

    private static InkStroke ToStroke(StrokeFile f)
    {
        if (f.Points is null || f.Points.Length == 0 || f.Points.Length % 3 != 0) throw new InvalidDataException("Ungültiger Strich");
        if (!Enum.IsDefined(f.Kind)) throw new InvalidDataException("Unbekannte Strichart");
        return new(f.Id, f.Argb, f.Width,
            [.. f.Points.Chunk(3).Select(p => new InkPoint(p[0], p[1], Math.Clamp(p[2], 0, 1)))], f.Kind);
    }

    /// <summary>Schreibt vollständig in eine Nebendatei und tauscht sie dann aus.</summary>
    public static void AtomicWrite(string path, byte[] data)
    {
        var temp = path + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}

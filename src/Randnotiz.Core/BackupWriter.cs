using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Randnotiz.Core;

/// <summary>Schreibt die ganze Sammlung in eine Sicherungsdatei.</summary>
public static class BackupWriter
{
    /// <summary>Notizen und Papierkorbeinträge, die beschädigt sind und deshalb nicht gesichert werden können.
    /// Ein Papierkorbeintrag hat die Kennung des Eintrags und einen Titel, der mit „Papierkorb:“ beginnt.</summary>
    public static IReadOnlyList<NoteSummary> FindDamaged(NoteStore store)
    {
        var damaged = new List<NoteSummary>();
        foreach (var note in store.List())
        {
            try { store.CheckedFiles(note.Id); }
            catch (RandnotizException e) { damaged.Add(note with { Error = e.Message }); }
        }
        var trash = new Trash(store);
        foreach (var item in trash.List())
        {
            var title = "Papierkorb: " + (item.Entry?.NoteTitle ?? "unbekannter Eintrag");
            var deleted = item.Entry?.Deleted ?? DateTimeOffset.MinValue;
            if (item.Error is { } error)
            {
                damaged.Add(new(item.Id, title, deleted, 0, error));
                continue;
            }
            try { trash.ReadFiles(item.Id); }
            catch (Exception e) when (e is RandnotizException or IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                damaged.Add(new(item.Id, title, deleted, 0, e.Message));
            }
        }
        return damaged;
    }

    /// <summary>Sichert alle Notizen und Papierkorbeinträge außer den genannten und liefert die Zahl der Notizen.
    /// Erst eine vollständig geschriebene und geprüfte Datei ersetzt die Zieldatei.</summary>
    public static int Write(NoteStore store, FolderStore folders, string target, IReadOnlySet<Guid>? without = null)
    {
        if (folders.Error is { } error) throw new RandnotizException("Es wurde keine Sicherung erstellt.\n" + error);
        var notes = store.List().Select(n => n.Id).Where(id => without?.Contains(id) != true).ToList();
        var trash = new Trash(store);
        var entries = trash.List().Where(i => i.Error is null && without?.Contains(i.Id) != true).Select(i => i.Id).ToList();
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteArchive(store, folders, trash, temp, notes, entries);
            using (var check = BackupReader.Open(temp)) check.CheckFiles();
            File.Move(temp, target, overwrite: true);
            return notes.Count;
        }
        catch (Exception e) when (e is not RandnotizException)
        {
            throw new RandnotizException("Die Sicherung konnte nicht geschrieben werden. Deine Notizen sind unverändert.\n" + e.Message, e);
        }
        finally { TryDelete(temp); }
    }

    private static void WriteArchive(NoteStore store, FolderStore folders, Trash trash, string path, List<Guid> notes, List<Guid> trashEntries)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entries = new List<BackupFormat.FileEntry> { Add(archive, BackupFormat.FoldersEntry, folders.Serialize(notes)) };
            var schema = BackupFormat.PlainSchema;
            foreach (var id in notes)
                foreach (var (name, data) in store.ReadFiles(id))
                {
                    entries.Add(Add(archive, $"{BackupFormat.NotesPrefix}{id:N}/{name}", data));
                    schema = Math.Max(schema, SchemaFor(name, data));
                }
            // Papierkorbeinträge nur mit Version 4: Ältere Programme würden sie sonst als unbekannte Dateien ablehnen
            // oder, schlimmer, eine künftige Version könnte sie überlesen. Ohne Einträge bleibt die Sicherung für ältere Programme lesbar.
            foreach (var id in trashEntries)
            {
                schema = Math.Max(schema, BackupFormat.SchemaWithTrash);
                foreach (var (name, data) in trash.ReadFiles(id))
                {
                    entries.Add(Add(archive, $"{BackupFormat.TrashPrefix}{id:N}/{name}", data));
                    if (name.EndsWith("/note.json", StringComparison.Ordinal)) schema = Math.Max(schema, SchemaFor("note.json", data));
                }
            }
            var app = typeof(BackupWriter).Assembly.GetName().Version?.ToString(3) ?? "";
            var manifest = JsonSerializer.SerializeToUtf8Bytes(
                new BackupFormat.Manifest(BackupFormat.FormatName, schema, app, DateTimeOffset.Now, entries), BackupFormat.Json);
            Add(archive, BackupFormat.ManifestEntry, manifest);
            Add(archive, BackupFormat.ManifestHashEntry, Encoding.ASCII.GetBytes(BackupFormat.HashOf(manifest)));
        }
        file.Flush(flushToDisk: true);
    }

    /// <summary>Welche Sicherungsversion eine Datei der Notiz verlangt.</summary>
    private static int SchemaFor(string name, byte[] data)
    {
        if (name == "note.json")
            return SchemaOf(data) switch
            {
                >= 4 => BackupFormat.SchemaWithImageEdits,
                3 => BackupFormat.SchemaWithPaper,
                _ => BackupFormat.PlainSchema,
            };
        if (name.StartsWith("ink/", StringComparison.Ordinal)) return SchemaOf(data) > 1 ? BackupFormat.SchemaWithStrokeKinds : BackupFormat.PlainSchema;
        return BackupFormat.PlainSchema;
    }

    private static int SchemaOf(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("schema").GetInt32();
    }

    private static BackupFormat.FileEntry Add(ZipArchive archive, string path, byte[] data)
    {
        // PDFs und Bilder sind schon komprimiert.
        var level = path.EndsWith(".json", StringComparison.Ordinal) ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
        using var stream = archive.CreateEntry(path, level).Open();
        stream.Write(data);
        return new(path, data.LongLength, BackupFormat.HashOf(data));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* stört nicht, das Ziel ist unversehrt */ }
    }
}

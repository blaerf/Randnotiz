using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Randnotiz.Core;

/// <summary>Schreibt die ganze Sammlung in eine Sicherungsdatei.</summary>
public static class BackupWriter
{
    /// <summary>Notizen, die beschädigt sind und deshalb nicht gesichert werden können.</summary>
    public static IReadOnlyList<NoteSummary> FindDamaged(NoteStore store)
    {
        var damaged = new List<NoteSummary>();
        foreach (var note in store.List())
        {
            try { store.CheckedFiles(note.Id); }
            catch (RandnotizException e) { damaged.Add(note with { Error = e.Message }); }
        }
        return damaged;
    }

    /// <summary>Sichert alle Notizen außer den genannten und liefert deren Anzahl.
    /// Erst eine vollständig geschriebene und geprüfte Datei ersetzt die Zieldatei.</summary>
    public static int Write(NoteStore store, FolderStore folders, string target, IReadOnlySet<Guid>? without = null)
    {
        if (folders.Error is { } error) throw new RandnotizException("Es wurde keine Sicherung erstellt.\n" + error);
        var notes = store.List().Select(n => n.Id).Where(id => without?.Contains(id) != true).ToList();
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteArchive(store, folders, temp, notes);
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

    private static void WriteArchive(NoteStore store, FolderStore folders, string path, List<Guid> notes)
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
        if (name == "note.json") return SchemaOf(data) >= 3 ? BackupFormat.SchemaWithPaper : BackupFormat.PlainSchema;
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

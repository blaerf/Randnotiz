using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Randnotiz.Core;

/// <summary>Liest eine Sicherungsdatei und prüft dabei jede Datei gegen das Verzeichnis.</summary>
internal sealed class BackupReader : IDisposable
{
    private readonly ZipArchive _archive;

    public BackupFormat.Manifest Manifest { get; }

    private BackupReader(ZipArchive archive, BackupFormat.Manifest manifest) => (_archive, Manifest) = (archive, manifest);

    public static BackupReader Open(string path)
    {
        var archive = ZipFile.OpenRead(path);
        try
        {
            var manifest = ReadManifest(archive);
            CheckEntries(archive, manifest);
            return new BackupReader(archive, manifest);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>Der geprüfte Inhalt einer Datei.</summary>
    public byte[] Read(BackupFormat.FileEntry file)
    {
        var data = ReadEntry(_archive, file.Path, file.Size);
        if (data.LongLength != file.Size || BackupFormat.HashOf(data) != file.Sha256) throw new InvalidDataException("Beschädigt: " + file.Path);
        return data;
    }

    public void CheckFiles()
    {
        foreach (var file in Manifest.Files) Read(file);
    }

    public void Dispose() => _archive.Dispose();

    private static BackupFormat.Manifest ReadManifest(ZipArchive archive)
    {
        var data = ReadEntry(archive, BackupFormat.ManifestEntry, BackupFormat.MaxManifestSize);
        var hash = Encoding.ASCII.GetString(ReadEntry(archive, BackupFormat.ManifestHashEntry, 64));
        if (hash != BackupFormat.HashOf(data)) throw new InvalidDataException("Das Verzeichnis ist beschädigt");
        CheckVersion(data);
        return JsonSerializer.Deserialize<BackupFormat.Manifest>(data, BackupFormat.Json) is { Files: not null } manifest
            ? manifest
            : throw new InvalidDataException("Das Verzeichnis ist leer");
    }

    /// <summary>Zuerst nur Format und Version: Eine neuere Version darf ganz anders aufgebaut sein.</summary>
    private static void CheckVersion(byte[] manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        if (root.GetProperty("format").GetString() != BackupFormat.FormatName) throw new InvalidDataException("Das ist keine Randnotiz-Sicherung");
        var schema = root.GetProperty("schema").GetInt32();
        if (schema > BackupFormat.NewestSchema)
            throw new RandnotizException("Diese Sicherung stammt aus einer neueren Version von Randnotiz. Bitte zuerst Randnotiz aktualisieren.");
        if (schema < 1) throw new InvalidDataException($"Unbekannte Sicherungsversion {schema}");
    }

    /// <summary>Die Datei muss genau das enthalten, was im Verzeichnis steht.</summary>
    private static void CheckEntries(ZipArchive archive, BackupFormat.Manifest manifest)
    {
        foreach (var file in manifest.Files)
        {
            if (file is not { Path: not null, Sha256: not null, Size: >= 0 }) throw new InvalidDataException("Ungültiger Eintrag im Verzeichnis");
            if (file.Path != BackupFormat.FoldersEntry && BackupFormat.NoteOf(file.Path) is null && BackupFormat.TrashOf(file.Path) is null) throw new InvalidDataException("Unerwartete Datei: " + file.Path);
            if (BackupFormat.TrashOf(file.Path) is not null && manifest.Schema < BackupFormat.SchemaWithTrash) throw new InvalidDataException("Unerwartete Datei: " + file.Path);
        }
        List<string> expected = [.. manifest.Files.Select(f => f.Path), BackupFormat.ManifestEntry, BackupFormat.ManifestHashEntry];
        if (!expected.Contains(BackupFormat.FoldersEntry)) throw new InvalidDataException("Die Notizbücher fehlen");
        var actual = archive.Entries.Select(e => e.FullName);
        if (!expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Dateien fehlen oder sind überzählig");
        if (expected.Distinct().Count() != expected.Count) throw new InvalidDataException("Dateien sind doppelt");
    }

    private static byte[] ReadEntry(ZipArchive archive, string path, long maxSize)
    {
        var entry = archive.GetEntry(path) ?? throw new InvalidDataException("Es fehlt: " + path);
        if (entry.Length > maxSize) throw new InvalidDataException("Falsche Größe: " + path);
        using var stream = entry.Open();
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = stream.Read(buffer)) > 0;)
        {
            // Die Größenangabe im ZIP kann falsch sein.
            if (result.Length + read > maxSize) throw new InvalidDataException("Falsche Größe: " + path);
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }
}

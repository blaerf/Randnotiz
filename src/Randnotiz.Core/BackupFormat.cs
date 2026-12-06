using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Randnotiz.Core;

/// <summary>Aufbau einer Sicherungsdatei. Beschrieben in docs/sicherung.md.</summary>
internal static partial class BackupFormat
{
    /// <summary>Version 2, wenn eine Notiz Striche mit Strichart enthält (ab 0.7.0). Version 3, wenn eine Notiz ein Papiermuster
    /// hat (ab 0.8.0, Notizdatei Version 3). Version 4, wenn der Papierkorb Einträge hat (ab 0.12.0).
    /// Ältere Programme lehnen die Sicherung dann mit „stammt aus einer neueren Version“ ab,
    /// statt sie als beschädigt zu melden oder Muster bzw. den Papierkorb still zu verlieren. Sonst bleibt es bei Version 1.
    /// Version 5, wenn eine Notiz (auch im Papierkorb) ein gedrehtes oder zugeschnittenes Bild hat (ab 0.14.0, Notizdatei Version 4).</summary>
    public const int PlainSchema = 1, SchemaWithStrokeKinds = 2, SchemaWithPaper = 3, SchemaWithTrash = 4, SchemaWithImageEdits = 5,
        NewestSchema = SchemaWithImageEdits;
    public const string FormatName = "Randnotiz-Sicherung";
    public const string ManifestEntry = "manifest.json", ManifestHashEntry = "manifest.sha256", FoldersEntry = "folders.json";
    public const string NotesPrefix = "notes/", TrashPrefix = "trash/";
    /// <summary>Schützt vor absurd großen Angaben; echte Verzeichnisse sind viel kleiner.</summary>
    public const long MaxManifestSize = 100_000_000;

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public sealed record Manifest(string Format, int Schema, string App, DateTimeOffset Created, List<FileEntry> Files);

    /// <summary>Eine Datei der Sicherung. Größe und Prüfsumme müssen beim Wiederherstellen stimmen.</summary>
    public sealed record FileEntry(string Path, long Size, string Sha256);

    /// <summary>Erlaubte Pfade. Alles andere könnte aus dem Notizordner herausführen.</summary>
    [GeneratedRegex(@"^notes/(?<note>[0-9a-f]{32})/(note\.json|ink/[0-9a-f]{32}\.json|assets/[0-9a-f]{64}\.(pdf|png|jpg))\z")]
    private static partial Regex NotePath();

    /// <summary>Papierkorb: trash/&lt;Eintrag&gt;/entry.json und der Inhalt als Notizordner trash/&lt;Eintrag&gt;/&lt;Notiz&gt;/….</summary>
    [GeneratedRegex(@"^trash/(?<entry>[0-9a-f]{32})/(entry\.json|[0-9a-f]{32}/(note\.json|ink/[0-9a-f]{32}\.json|assets/[0-9a-f]{64}\.(pdf|png|jpg)))\z")]
    private static partial Regex TrashPath();

    /// <summary>Der Papierkorbeintrag, zu dem die Datei gehört; null für einen anderen Pfad.</summary>
    public static Guid? TrashOf(string path) => TrashPath().Match(path) is { Success: true } match ? Guid.ParseExact(match.Groups["entry"].Value, "N") : null;

    /// <summary>Die Notiz, zu der die Datei gehört; null für einen nicht erlaubten Pfad.</summary>
    public static Guid? NoteOf(string path) => NotePath().Match(path) is { Success: true } match ? Guid.ParseExact(match.Groups["note"].Value, "N") : null;

    public static string HashOf(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
}

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Randnotiz.Core;

/// <summary>Aufbau einer Sicherungsdatei. Beschrieben in docs/sicherung.md.</summary>
internal static partial class BackupFormat
{
    public const int Schema = 1;
    public const string FormatName = "Randnotiz-Sicherung";
    public const string ManifestEntry = "manifest.json", ManifestHashEntry = "manifest.sha256", FoldersEntry = "folders.json";
    public const string NotesPrefix = "notes/";
    /// <summary>Schützt vor absurd großen Angaben; echte Verzeichnisse sind viel kleiner.</summary>
    public const long MaxManifestSize = 100_000_000;

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public sealed record Manifest(string Format, int Schema, string App, DateTimeOffset Created, List<FileEntry> Files);

    /// <summary>Eine Datei der Sicherung. Größe und Prüfsumme müssen beim Wiederherstellen stimmen.</summary>
    public sealed record FileEntry(string Path, long Size, string Sha256);

    /// <summary>Erlaubte Pfade. Alles andere könnte aus dem Notizordner herausführen.</summary>
    [GeneratedRegex(@"^notes/(?<note>[0-9a-f]{32})/(note\.json|ink/[0-9a-f]{32}\.json|assets/[0-9a-f]{64}\.(pdf|png|jpg))\z")]
    private static partial Regex NotePath();

    /// <summary>Die Notiz, zu der die Datei gehört; null für einen nicht erlaubten Pfad.</summary>
    public static Guid? NoteOf(string path) => NotePath().Match(path) is { Success: true } match ? Guid.ParseExact(match.Groups["note"].Value, "N") : null;

    public static string HashOf(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
}

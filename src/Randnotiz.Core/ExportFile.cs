using System.Globalization;
using System.Text;

namespace Randnotiz.Core;

/// <summary>Dateinamen und sicheres Schreiben für exportierte PDFs.</summary>
public static class ExportFile
{
    public const string Extension = ".pdf";
    private const int MaxNameLength = 100;
    private const string ForbiddenCharacters = "<>:\"/\\|?*";
    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        .. "123456789¹²³".SelectMany(digit => new[] { "COM" + digit, "LPT" + digit }),
    ];

    /// <summary>Macht aus einem Titel einen unter Windows gültigen Dateinamen ohne Endung.</summary>
    public static string NameFor(string title)
    {
        var name = new StringBuilder();
        foreach (var rune in title.EnumerateRunes())
        {
            var isForbidden = Rune.IsControl(rune) || (rune.IsAscii && ForbiddenCharacters.Contains((char)rune.Value));
            var next = isForbidden ? "_" : rune.ToString();
            if (name.Length + next.Length > MaxNameLength) break;
            name.Append(next);
        }
        // Windows lässt Punkte und Leerzeichen am Ende weg.
        var result = name.ToString().Normalize().Trim().TrimEnd('.', ' ');
        if (result.Length == 0) return "Notiz";
        // Auch „CON.alt“ ist unter Windows gesperrt.
        var start = result.Split('.')[0].TrimEnd();
        return ReservedNames.Contains(start, StringComparer.OrdinalIgnoreCase) ? "_" + result : result;
    }

    /// <summary>Liefert je Titel einen eigenen Dateinamen mit Endung. Groß und Klein zählen nicht als Unterschied.</summary>
    public static IReadOnlyList<string> UniqueNames(IEnumerable<string> titles, Func<string, bool> isTaken)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var title in titles)
        {
            var name = NameFor(title);
            var candidate = name + Extension;
            for (var number = 2; used.Contains(candidate) || isTaken(candidate); number++)
                candidate = string.Create(CultureInfo.InvariantCulture, $"{name} ({number}){Extension}");
            used.Add(candidate);
            result.Add(candidate);
        }
        return result;
    }

    /// <summary>Schreibt zuerst eine Nebendatei und tauscht sie dann aus. Nach einem Fehler bleibt nichts Halbes zurück.</summary>
    public static void Write(string path, byte[] data, bool overwrite)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".randnotiz-{Guid.NewGuid():N}.tmp");
        try
        {
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(data);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RandnotizException(Describe(e, path, overwrite), e);
        }
    }

    private static string Describe(Exception e, string path, bool overwrite)
    {
        const int windowsDiskFull = unchecked((int)0x80070070), linuxDiskFull = 28;
        if (e is DirectoryNotFoundException) return "Der Zielordner ist nicht erreichbar.";
        if (e.HResult is windowsDiskFull or linuxDiskFull) return "Auf dem Ziel ist nicht genug Speicherplatz frei.";
        if (Directory.Exists(path)) return "Dort gibt es einen Ordner mit diesem Namen.";
        if (!overwrite && File.Exists(path)) return "Inzwischen gibt es dort eine Datei mit diesem Namen. Sie wurde nicht ersetzt.";
        if (File.Exists(path)) return "Die vorhandene Datei kann nicht ersetzt werden. Vielleicht ist sie in einem anderen Programm geöffnet oder schreibgeschützt.";
        return e is UnauthorizedAccessException ? "In diesen Ordner darf nicht geschrieben werden." : "Die Datei konnte nicht geschrieben werden.";
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Der eigentliche Fehler ist wichtiger; die Nebendatei ist nur Abfall.
        }
    }
}

using System.Runtime.InteropServices;

namespace Randnotiz.Core;

/// <summary>Legt Vorlagen (PDF, Bild) an einem zweiten Ort ab, ohne sie doppelt zu speichern.
/// Vorlagen heißen nach ihrer Prüfsumme und werden nie geändert; ein fester Verweis (Hardlink) ist deshalb sicher:
/// Löschen an einem Ort lässt die Datei am anderen unberührt. Wo das Laufwerk keine Verweise kann, wird kopiert.</summary>
internal static partial class FileLinks
{
    /// <summary>Legt target als Verweis auf source oder als vollständige Kopie an. Gibt es target schon, bleibt es,
    /// denn gleicher Name heißt gleicher Inhalt.</summary>
    public static void LinkOrCopy(string source, string target)
    {
        if (File.Exists(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".tmp";
        File.Delete(temp);
        if (!TryLink(source, temp))
        {
            NoteStore.AtomicWrite(target, File.ReadAllBytes(source));
            return;
        }
        File.Move(temp, target, overwrite: true);
    }

    private static bool TryLink(string source, string target)
    {
        try
        {
            return OperatingSystem.IsWindows() ? CreateHardLink(target, source, 0) : Link(source, target) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string newFileName, string existingFileName, nint securityAttributes);

    [LibraryImport("libc", EntryPoint = "link", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Link(string existing, string newName);
}

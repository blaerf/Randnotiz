namespace Randnotiz.Core;

/// <summary>Macht aus einer PDF oder Grafik neue Notizseiten.</summary>
public static class Importer
{
    public static readonly string[] Extensions = [".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    /// <summary>Prüft die Datei vollständig, bevor eine Vorlage gespeichert wird. Übernimmt alle Seiten.</summary>
    public static IReadOnlyList<NotePage> Import(NoteStore store, Guid noteId, string path)
    {
        using var file = ImportFile.Open(path);
        return Import(store, noteId, file, Enumerable.Range(0, file.PageSizes.Count));
    }

    /// <summary>Macht nur aus den gewählten Seiten neue Notizseiten.</summary>
    public static IReadOnlyList<NotePage> Import(NoteStore store, Guid noteId, ImportFile file, IEnumerable<int> pageIndices)
        => [.. file.Store(store, noteId, pageIndices).Select(page => new NotePage
        {
            Width = page.Width, Height = page.Height, Background = page.Source,
        })];

    /// <summary>Erstellt eine neue Notiz aus einer Datei und speichert sie.</summary>
    public static Note ImportAsNote(NoteStore store, string path)
    {
        var note = new Note { Title = Path.GetFileNameWithoutExtension(path) };
        note.Pages.AddRange(Import(store, note.Id, path));
        store.Save(note);
        return note;
    }
}

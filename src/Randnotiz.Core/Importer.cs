namespace Randnotiz.Core;

/// <summary>Macht aus einer PDF oder Grafik neue Notizseiten.</summary>
public static class Importer
{
    public static readonly string[] Extensions = [".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    /// <summary>Prüft die Datei vollständig, bevor eine Vorlage gespeichert wird.</summary>
    public static IReadOnlyList<NotePage> Import(NoteStore store, Guid noteId, string path)
    {
        using var file = ImportFile.Open(path);
        var allPages = Enumerable.Range(0, file.PageSizes.Count);
        return [.. file.Store(store, noteId, allPages).Select(page => new NotePage
        {
            Width = page.Width, Height = page.Height, Background = page.Source,
        })];
    }

    /// <summary>Erstellt eine neue Notiz aus einer Datei und speichert sie.</summary>
    public static Note ImportAsNote(NoteStore store, string path)
    {
        var note = new Note { Title = Path.GetFileNameWithoutExtension(path) };
        note.Pages.AddRange(Import(store, note.Id, path));
        store.Save(note);
        return note;
    }
}

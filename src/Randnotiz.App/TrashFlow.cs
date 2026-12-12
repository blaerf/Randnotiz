using System.IO;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Wiederherstellen und endgültiges Löschen im Papierkorb, mit allen Rückfragen.
/// Rückfragen für Sonderfälle nach den Entscheidungen des Nutzers vom 05.12.2026 (docs/papierkorb.md).</summary>
public sealed class TrashFlow(MainWindow window, Trash trash, FolderStore folders, BrowseView browse)
{
    private DialogPresenter Dialogs => browse.Dialogs;
    private TrashView View => browse.TrashView;

    public async Task RestoreAsync(TrashItem item)
    {
        if (item.Entry is not { } entry) return;
        var title = TrashView.TitleOf(item);
        TrashSituation situation;
        try { situation = trash.Check(item.Id); }
        catch (Exception e) when (e is RandnotizException or IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            await Dialogs.TellAsync("Nicht wiederhergestellt", e.Message);
            browse.Reload();
            return;
        }

        var isPage = entry.Kind == TrashKind.Page;
        switch (situation)
        {
            case TrashSituation.ActiveExists:
                var what = isPage ? $"Die Seite gibt es in „{entry.NoteTitle}“ schon" : $"Die Notiz „{entry.NoteTitle}“ gibt es schon";
                if (!await Dialogs.AskAsync(isPage ? "Diese Seite gibt es schon" : "Diese Notiz gibt es schon",
                        $"{what} (zum Beispiel aus einer Sicherung). Du kannst den Eintrag als unabhängige Kopie wiederherstellen; "
                        + "das Vorhandene bleibt unverändert. Bei „Abbrechen“ bleibt der Eintrag im Papierkorb.",
                        "Als Kopie wiederherstellen")) return;
                break;
            case TrashSituation.NoteInTrash:
                if (!await Dialogs.AskAsync("Die Notiz liegt auch im Papierkorb",
                        $"Die Seite stammt aus „{entry.NoteTitle}“, und diese Notiz liegt ebenfalls im Papierkorb.\n\n"
                        + "Wenn du zuerst die Notiz und danach die Seite wiederherstellst, kommt die Seite an ihre alte Stelle. "
                        + "Du kannst die Seite aber auch jetzt als eigene neue Notiz wiederherstellen.",
                        "Als neue Notiz wiederherstellen")) return;
                break;
        }

        await View.StopLoadingAsync();
        var mode = Trash.ModeFor(situation);
        var result = await window.RunBusyAsync("Wird wiederhergestellt …", () => trash.Restore(item.Id, mode, folders));
        browse.Reload();
        if (result is null) return;
        var message = Describe(entry, mode, result, title);
        if (result.FolderMissing || mode == TrashRestoreMode.AsNewNote || result.FolderProblem is not null)
            await Dialogs.TellAsync("Wiederhergestellt", message);
        View.ShowResult(message);
    }

    /// <summary>Wohin der Eintrag zurückkam, in einem Satz oder zwei.</summary>
    private string Describe(TrashEntry entry, TrashRestoreMode mode, TrashRestoreResult result, string title)
    {
        var folder = folders.PathOf(folders.FolderOf(result.NoteId));
        var where = folder.Length > 0 ? $"im Notizbuch „{folder}“" : "unter „Alle Notizen“";
        var text = (entry.Kind, mode) switch
        {
            (TrashKind.Note, TrashRestoreMode.InPlace) => $"„{entry.NoteTitle}“ ist wieder da, {where}.",
            (TrashKind.Note, _) => $"„{entry.NoteTitle}“ ist als Kopie wiederhergestellt, {where}.",
            (_, TrashRestoreMode.InPlace) => $"Die Seite ist wieder in „{entry.NoteTitle}“, als Seite {result.PageNumber}.",
            (_, TrashRestoreMode.AsCopy) => $"Die Seite ist als Kopie in „{entry.NoteTitle}“, als Seite {result.PageNumber}.",
            _ => $"Die Seite steht jetzt in einer neuen Notiz „{entry.NoteTitle}“, {where}.",
        };
        if (result.FolderMissing)
            text += $" Das Notizbuch „{entry.FolderPath}“ existiert nicht mehr, deshalb steht sie ohne Notizbuch unter „Alle Notizen“.";
        if (result.FolderProblem is { } problem) text += " Das Notizbuch konnte nicht gesetzt werden:\n" + problem;
        return text;
    }

    public async Task DeleteAsync(TrashItem item)
    {
        var title = TrashView.TitleOf(item);
        var when = item.Entry is { } entry ? $" ({TrashView.DeletedText(entry).Replace("Gelöscht", "gelöscht")})" : "";
        var what = item.Entry switch
        {
            null => "Der beschädigte Eintrag",
            { Kind: TrashKind.Page } => title,                       // „Seite 4 aus „Gemischt““
            _ => "Die ganze Notiz " + title,
        };
        if (!await Dialogs.AskAsync("Endgültig löschen?",
                $"{what}{when} wird endgültig gelöscht. Das lässt sich nicht rückgängig machen.\n\n"
                + "Alle anderen Notizen, Seiten und Einträge bleiben, wie sie sind. Sicherungsdateien werden nicht verändert.",
                "Endgültig löschen")) return;
        await View.StopLoadingAsync();
        var done = await window.RunBusyAsync("Wird gelöscht …", () => { trash.Delete(item.Id); return "ok"; });
        browse.Reload();
        if (done is not null) View.ShowResult($"{title} ist endgültig gelöscht.");
    }

    public async Task EmptyAsync(IReadOnlyList<TrashItem> shown)
    {
        if (shown.Count == 0) return;
        var notes = shown.Count(i => i.Entry?.Kind == TrashKind.Note);
        var pages = shown.Count(i => i.Entry?.Kind == TrashKind.Page);
        var damaged = shown.Count - notes - pages;
        var parts = new List<string>();
        if (notes > 0) parts.Add(notes == 1 ? "1 Notiz" : $"{notes} Notizen");
        if (pages > 0) parts.Add(pages == 1 ? "1 Seite" : $"{pages} Seiten");
        if (damaged > 0) parts.Add(damaged == 1 ? "1 beschädigter Eintrag" : $"{damaged} beschädigte Einträge");
        var all = shown.Count == 1 ? "Der Eintrag" : $"Alle {shown.Count} Einträge";
        if (!await Dialogs.AskAsync("Papierkorb leeren?",
                $"{all} im Papierkorb ({string.Join(", ", parts)}) werden endgültig gelöscht. Das lässt sich nicht rückgängig machen.\n\n"
                + "Deine übrigen Notizen bleiben, wie sie sind. Sicherungsdateien werden nicht verändert.",
                "Alle endgültig löschen")) return;
        await View.StopLoadingAsync();
        var ids = shown.Select(i => i.Id).ToList();
        var failed = await window.RunBusyAsync("Papierkorb wird geleert …", () => (object)trash.DeleteAll(ids));
        browse.Reload();
        if (failed is int count && count > 0)
            await Dialogs.TellAsync("Nicht alles gelöscht", $"{count} Einträge konnten nicht gelöscht werden und bleiben im Papierkorb.");
        else if (failed is not null) View.ShowResult("Der Papierkorb ist leer.");
    }
}

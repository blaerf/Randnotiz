using System.Windows;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Anlegen, Umbenennen, Verschieben und Löschen in der Übersicht. Verschoben wird ab 0.18.0 nur noch per Ziehen (LibraryDrag).</summary>
public sealed class LibraryActions(NoteStore notes, FolderStore folders, Trash trash, DialogPresenter dialogs, Func<Task> stopPreviews)
{
    /// <summary>Ordner oder Notizen haben sich geändert.</summary>
    public event Action? Changed;

    /// <summary>Eine Notiz liegt jetzt im Papierkorb; der Text sagt welche und wo sie zu finden ist.</summary>
    public event Action<string>? Notice;

    /// <summary>Der offene Dialog, sonst null.</summary>
    public FrameworkElement? OpenDialog => dialogs.Open;

    public async Task CreateFolderAsync(Guid? parentId)
    {
        if (await CheckUsableAsync() is false) return;
        var title = parentId is null ? "Neues Notizbuch" : $"Neues Notizbuch in „{folders.Find(parentId)?.Name}“";
        await ShowAsync(new NameDialog(title, "", FolderStore.MaxNameLength, "Anlegen", name => folders.Create(name, parentId)));
    }

    public async Task FolderMenuAsync(Guid id)
    {
        if (await CheckUsableAsync() is false || folders.Find(id) is not { } folder) return;
        var choice = await ShowAsync(new ActionDialog($"Notizbuch „{folder.Name}“",
        [
            new("NewSubfolder", "Neues Notizbuch darin", "IconPlus"),
            new("Rename", "Umbenennen", "IconPen"),
            new("Delete", "Löschen", "IconDelete"),
        ]));
        if (choice == "NewSubfolder") await CreateFolderAsync(id);
        if (choice == "Rename") await RenameFolderAsync(folder);
        if (choice == "Delete") await DeleteFolderAsync(folder);
    }

    public async Task NoteMenuAsync(NoteSummary note)
    {
        var choices = new List<ActionDialog.Choice>();
        if (note.Error is null) choices.Add(new("Rename", "Umbenennen", "IconPen"));
        choices.Add(new("Trash", "In den Papierkorb", "IconDelete"));
        var choice = await ShowAsync(new ActionDialog($"Notiz „{note.Title}“", choices));
        if (choice == "Rename")
            await ShowAsync(new NameDialog("Notiz umbenennen", note.Title, Note.MaxTitleLength, "Umbenennen", title => notes.Rename(note.Id, title)));
        if (choice == "Trash") await TrashNoteAsync(note);
    }

    /// <summary>Legt die Notiz ohne weitere Rückfrage in den Papierkorb: Sie lässt sich von dort vollständig zurückholen.
    /// Die Wahl im Menü ist schon ein eigener, bewusster Schritt.</summary>
    private async Task TrashNoteAsync(NoteSummary note)
    {
        // Unter Windows ließe sich der Notizordner nicht verschieben, solange die Vorschau daraus liest.
        await stopPreviews();
        var done = false;
        await ApplyAsync(() => { trash.TrashNote(note.Id, folders); done = true; });
        if (done) Notice?.Invoke($"„{note.Title}“ liegt jetzt im Papierkorb. Dort lässt sie sich wiederherstellen.");
    }

    /// <summary>Mehrere ausgewählte Notizen auf einmal in den Papierkorb (ab 0.15.0), wie einzeln ohne Rückfrage:
    /// Alles lässt sich von dort zurückholen. Scheitert eine, bleiben die übrigen davor im Papierkorb, der Rest unberührt.</summary>
    public async Task TrashNotesAsync(IReadOnlyList<NoteSummary> chosen)
    {
        if (chosen.Count == 0) return;
        await stopPreviews();
        var done = 0;
        await ApplyAsync(() =>
        {
            foreach (var note in chosen)
            {
                trash.TrashNote(note.Id, folders);
                done++;
            }
        });
        if (done == 1) Notice?.Invoke($"„{chosen[0].Title}“ liegt jetzt im Papierkorb. Dort lässt sie sich wiederherstellen.");
        else if (done > 1) Notice?.Invoke($"{done} Notizen liegen jetzt im Papierkorb. Dort lassen sie sich wiederherstellen.");
    }

    private Task RenameFolderAsync(NoteFolder folder)
        => ShowAsync(new NameDialog("Notizbuch umbenennen", folder.Name, FolderStore.MaxNameLength, "Umbenennen", name => folders.Rename(folder.Id, name)));

    /// <summary>Notizen in einen Ordner gezogen, ohne Ordner: zurück unter „Alle Notizen“ (ab 0.18.0). Ohne Rückfrage wie bisher,
    /// ein Hinweis sagt, wo sie jetzt liegen.</summary>
    public async Task MoveNotesAsync(IReadOnlyList<NoteSummary> chosen, Guid? folderId)
    {
        var moved = 0;
        await ApplyAsync(() =>
        {
            foreach (var note in chosen.Where(n => folders.FolderOf(n.Id) != folderId))
            {
                folders.MoveNote(note.Id, folderId);
                moved++;
            }
        });
        if (moved == 0) return;
        var place = folderId is null ? "in keinem Notizbuch mehr (unter „Alle Notizen“)" : $"in „{folders.Find(folderId)?.Name}“";
        Notice?.Invoke(moved == 1 && chosen.Count == 1 ? $"„{chosen[0].Title}“ liegt jetzt {place}." : $"{moved} Notizen liegen jetzt {place}.");
    }

    /// <summary>Einen Ordner samt Inhalt in einen anderen gezogen, ohne Ziel: auf die oberste Ebene (ab 0.18.0).</summary>
    public async Task MoveFolderAsync(Guid id, Guid? parentId)
    {
        if (folders.Find(id) is not { } folder || folder.ParentId == parentId || !folders.CanMove(id, parentId)) return;
        var done = false;
        await ApplyAsync(() => { folders.Move(id, parentId); done = true; });
        if (!done) return;
        Notice?.Invoke(parentId is null
            ? $"Das Notizbuch „{folder.Name}“ liegt jetzt auf der obersten Ebene."
            : $"Das Notizbuch „{folder.Name}“ liegt jetzt in „{folders.Find(parentId)?.Name}“.");
    }

    private async Task DeleteFolderAsync(NoteFolder folder)
    {
        if (!folders.IsEmpty(folder.Id))
        {
            await ShowAsync(new MessageDialog("Notizbuch ist nicht leer",
                $"„{folder.Name}“ enthält noch Notizen oder weitere Notizbücher. Verschiebe sie zuerst, dann lässt sich das Notizbuch löschen."));
            return;
        }
        var answer = await ShowAsync(new MessageDialog("Notizbuch löschen?", $"Das leere Notizbuch „{folder.Name}“ wird gelöscht.", "Löschen"));
        if (answer == MessageDialog.Confirmed) await ApplyAsync(() => folders.Delete(folder.Id));
    }

    /// <summary>Meldet eine unlesbare Ordnerdatei, statt sie zu überschreiben.</summary>
    private async Task<bool> CheckUsableAsync()
    {
        if (folders.Error is not { } error) return true;
        await ShowAsync(new MessageDialog("Notizbücher nicht verfügbar", error));
        return false;
    }

    private async Task ApplyAsync(Action change)
    {
        try { change(); }
        catch (RandnotizException e)
        {
            await ShowAsync(new MessageDialog("Das geht nicht", e.Message));
        }
        Changed?.Invoke();
    }

    private async Task<T?> ShowAsync<T>(LibraryDialog<T> dialog)
    {
        var result = await dialogs.ShowAsync(dialog);
        if (dialog is NameDialog) Changed?.Invoke();
        return result;
    }
}

using System.IO;
using System.Windows;
using Microsoft.Win32;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Ablauf von Sicherung und Wiederherstellung mit allen Rückfragen.</summary>
public sealed class BackupFlow(MainWindow window, NoteStore store, FolderStore folders, BrowseView browse)
{
    private const string Extension = ".randnotiz";
    private const string Filter = "Randnotiz-Sicherung|*" + Extension;

    private DialogPresenter Dialogs => browse.Dialogs;

    public async Task BackupAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Sicherung speichern", Filter = Filter, DefaultExt = Extension, AddExtension = true,
            FileName = $"Randnotiz-Sicherung {DateTime.Now:yyyy-MM-dd HH-mm}",
        };
        if (dialog.ShowDialog(window) == true) await BackupToAsync(dialog.FileName);
    }

    public async Task RestoreAsync()
    {
        var dialog = new OpenFileDialog { Title = "Sicherung öffnen", Filter = Filter + "|Alle Dateien|*.*" };
        if (dialog.ShowDialog(window) == true) await RestoreFromAsync(dialog.FileName);
    }

    /// <summary>Speichert zuerst alles Offene und schreibt dann die Sicherung.</summary>
    public async Task BackupToAsync(string path)
    {
        if (!await window.CloseEditorAsync()) return;
        const string failed = "Keine Sicherung erstellt";
        if (await RunAsync("Notizen werden geprüft …", failed, () => BackupWriter.FindDamaged(store)) is not { } damaged) return;
        if (damaged.Count > 0 && !await AskWithoutDamagedAsync(damaged)) return;

        var without = damaged.Select(n => n.Id).ToHashSet();
        var result = await RunAsync("Sicherung wird erstellt …", failed, () =>
        {
            var notes = BackupWriter.Write(store, folders, path, without);
            var trashed = new Trash(store).List().Count(i => i.Error is null && !without.Contains(i.Id));
            return $"{Notes(notes)} gesichert" + (trashed > 0 ? $", dazu {Entries(trashed)} aus dem Papierkorb." : ".");
        });
        if (result is null) return;
        if (damaged.Count > 0) result += $" Nicht enthalten, weil nicht lesbar: {string.Join(", ", damaged.Select(n => n.Title))}.";
        await Dialogs.TellAsync("Sicherung erstellt", $"{result}\n{path}");
    }

    /// <summary>Prüft die Sicherung, sammelt alle Entscheidungen und übernimmt sie erst danach.</summary>
    public async Task RestoreFromAsync(string path)
    {
        if (!await window.CloseEditorAsync()) return;
        const string failed = "Nichts wiederhergestellt";
        using var session = await RunAsync("Sicherung wird geprüft …", failed, () => RestoreSession.Open(store, folders, path));
        if (session is null) return;
        // Bei gleichem Inhalt gibt es nichts zu entscheiden: Die aktuelle Notiz bleibt.
        var same = session.Conflicts.Where(c => c.HasSameContent).ToList();
        // Abweichende Notizen und Notizen, die hier im Papierkorb liegen, in einer Folge mit „Zurück“.
        if (await AskVersionsAsync([.. session.Conflicts.Except(same), .. session.TrashedNotes]) is not { } replaceById) return;
        foreach (var conflict in same) replaceById[conflict.Current.Id] = false;
        if (!await Dialogs.AskAsync("Jetzt wiederherstellen?", Summarize(session, replaceById, same.Count), "Wiederherstellen")) return;

        // Unter Windows ließe sich eine Notiz nicht austauschen, solange eine Vorschau daraus liest.
        await browse.Library.StopLoadingAsync();
        var done = await RunAsync("Wird wiederhergestellt …", failed, () => { session.Apply(replaceById); return "ok"; });
        browse.Reload();
        if (done is not null) await Dialogs.TellAsync("Wiederherstellung fertig", "Deine Notizen und Notizbücher sind da.");
    }

    private Task<bool> AskWithoutDamagedAsync(IReadOnlyList<NoteSummary> damaged)
    {
        var lines = damaged.Select(n => $"• {n.Title}: {n.Error}");
        return Dialogs.AskAsync("Nicht alle Notizen sind lesbar",
            $"Diese Notizen können nicht gesichert werden:\n{string.Join('\n', lines)}\n\nAlle anderen Notizen trotzdem sichern?", "Ohne diese sichern");
    }

    /// <summary>Fragt jede dieser Notizen einzeln ab. null heißt: abgebrochen.</summary>
    private async Task<Dictionary<Guid, bool>?> AskVersionsAsync(IReadOnlyList<RestoreConflict> conflicts)
    {
        var answers = new ConflictAnswer?[conflicts.Count];
        var index = 0;
        while (index < conflicts.Count)
        {
            var answer = await Dialogs.ShowAsync(new ConflictDialog(conflicts[index], index + 1, conflicts.Count, answers[index]));
            if (answer is null) return null;
            if (answer == ConflictAnswer.Back) index--;
            else answers[index++] = answer;
        }
        return conflicts.Zip(answers).ToDictionary(x => x.First.Current.Id, x => x.Second == ConflictAnswer.Replace);
    }

    private static string Summarize(RestoreSession session, Dictionary<Guid, bool> replaceById, int sameCount)
    {
        var trashed = session.TrashedNotes.Select(c => c.Current.Id).ToHashSet();
        var replaced = replaceById.Count(x => x.Value && !trashed.Contains(x.Key));
        var taken = replaceById.Count(x => x.Value && trashed.Contains(x.Key));
        var kept = replaceById.Count(x => !x.Value && !trashed.Contains(x.Key)) - sameCount;
        var text = $"Sicherung vom {session.Created.LocalDateTime:dd.MM.yyyy, HH:mm}\n\n"
            + $"Neu dazu: {Notes(session.NewNotes.Count)}\n"
            + $"Aus der Sicherung ersetzt: {Notes(replaced)}\n"
            + $"Aktuelle Fassung behalten: {Notes(kept)}\n"
            + $"Schon gleich: {Notes(sameCount)}\n";
        if (trashed.Count > 0)
            text += $"Aus dem Papierkorb wieder aktiv: {Notes(taken)}, übersprungen: {Notes(trashed.Count - taken)}\n";
        if (session.NewTrashEntries + session.SameTrashEntries > 0)
            text += $"In den Papierkorb: {Entries(session.NewTrashEntries)}, schon dort: {Entries(session.SameTrashEntries)}\n";
        return text + $"Neue Notizbücher: {session.NewFolderCount}\n\n"
            + "Alle anderen Notizen und der übrige Papierkorb bleiben unverändert.";
    }

    private static string Notes(int count) => count == 1 ? "1 Notiz" : $"{count} Notizen";
    private static string Entries(int count) => count == 1 ? "1 Eintrag" : $"{count} Einträge";

    /// <summary>Arbeitet im Hintergrund. Einen Fehler zeigt ein Dialog, dann ist das Ergebnis null.</summary>
    private async Task<T?> RunAsync<T>(string text, string failedTitle, Func<T> work) where T : class
    {
        string? problem = null;
        var mustQuit = false;
        var result = await window.RunBusyAsync<T>(text, () =>
        {
            try { return work(); }
            catch (Exception e)
            {
                problem = e.Message;
                mustQuit = e is RestoreInterruptedException;
                return null;
            }
        });
        if (problem is not null) await Dialogs.TellAsync(mustQuit ? "Bitte Randnotiz neu starten" : failedTitle, problem);
        if (mustQuit) window.Close();
        return result;
    }
}

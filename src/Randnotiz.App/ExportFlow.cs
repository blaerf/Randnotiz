using System.IO;
using Microsoft.Win32;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>PDF-Export ausgewählter Notizen aus der Übersicht mit allen Rückfragen.</summary>
public sealed class ExportFlow
{
    private const string Together = "Together", Separately = "Separately", NewNames = "NewNames", ReplaceFiles = "ReplaceFiles";
    private const string WithPaper = "WithPaper", WithoutPaper = "WithoutPaper";

    private readonly MainWindow _window;
    private readonly NoteStore _store;
    private readonly BrowseView _browse;

    /// <summary>Die Dateiauswahl von Windows; null heißt abgebrochen. Der Selbsttest ersetzt sie.</summary>
    public Func<string, string?> PickFile { get; set; }
    public Func<string?> PickFolder { get; set; }

    private DialogPresenter Dialogs => _browse.Dialogs;

    public ExportFlow(MainWindow window, NoteStore store, BrowseView browse)
    {
        (_window, _store, _browse) = (window, store, browse);
        PickFile = ShowFileDialog;
        PickFolder = ShowFolderDialog;
    }

    public async Task ExportAsync(IReadOnlyList<NoteSummary> notes)
    {
        if (notes.Count == 0 || !await _window.CloseEditorAsync()) return;
        if (notes.Count == 1)
        {
            if (await AskAboutPaperAsync(notes) is { } single) await ExportTogetherAsync(notes, ExportFile.NameFor(notes[0].Title), single);
            return;
        }
        var choice = await Dialogs.ShowAsync(new ActionDialog($"{notes.Count} Notizen als PDF exportieren",
        [
            new(Together, "Eine gemeinsame PDF", "IconNote"),
            new(Separately, "Je Notiz eine eigene PDF", "IconGrid"),
        ]));
        if (choice == Together && await Dialogs.ShowAsync(new OrderDialog(notes)) is { } ordered && await AskAboutPaperAsync(ordered) is { } together)
            await ExportTogetherAsync(ordered, $"Randnotiz-Export {DateTime.Now:yyyy-MM-dd HH-mm}", together);
        if (choice == Separately && await AskAboutPaperAsync(notes) is { } separately) await ExportSeparatelyAsync(notes, separately);
    }

    /// <summary>Mit oder ohne Papiermuster; null heißt abgebrochen. Ohne Muster in den Notizen gibt es nichts zu fragen.</summary>
    private async Task<bool?> AskAboutPaperAsync(IReadOnlyList<NoteSummary> notes)
    {
        if (!notes.Any(n => n.HasPaper)) return true;
        var choice = await Dialogs.ShowAsync(new ActionDialog("Papiermuster exportieren?",
        [
            new(WithPaper, "Mit Papiermuster", "IconPaper"),
            new(WithoutPaper, "Ohne Papiermuster", "IconNote"),
        ], "Linien, Karos und Punkte der Seiten. Die Notizen selbst bleiben, wie sie sind."));
        return choice switch { WithPaper => true, WithoutPaper => false, _ => null };
    }

    private async Task ExportTogetherAsync(IReadOnlyList<NoteSummary> notes, string name, bool withPaper)
    {
        // Ob eine vorhandene Datei ersetzt werden darf, fragt die Dateiauswahl von Windows.
        if (PickFile(name + ExportFile.Extension) is not { } path) return;
        await RunAsync("PDF wird erstellt …", stop => NoteExport.Together(_store, notes, path, overwrite: true, stop, withPaper));
    }

    private async Task ExportSeparatelyAsync(IReadOnlyList<NoteSummary> notes, bool withPaper)
    {
        if (PickFolder() is not { } folder) return;
        var targets = NoteExport.Plan(notes, folder, replaceExisting: true);
        var existing = targets.Where(t => t.Overwrite).ToList();
        if (existing.Count > 0)
        {
            var choice = await AskAboutExistingAsync(existing);
            if (choice is null) return;
            if (choice == NewNames) targets = NoteExport.Plan(notes, folder, replaceExisting: false);
        }
        await RunAsync("PDFs werden erstellt …", stop => NoteExport.Separately(_store, targets,
            index => _window.ReportBusy($"PDF {index + 1} von {targets.Count} wird erstellt …"), stop, withPaper));
    }

    private Task<string?> AskAboutExistingAsync(IReadOnlyList<ExportTarget> existing)
    {
        var title = existing.Count == 1 ? "1 Datei gibt es dort schon" : $"{existing.Count} Dateien gibt es dort schon";
        return Dialogs.ShowAsync(new ActionDialog(title,
        [
            new(NewNames, "Neue Namen verwenden", "IconPlus"),
            new(ReplaceFiles, "Vorhandene ersetzen", "IconUndo"),
        ], ListOf(existing.Select(t => Path.GetFileName(t.Path)))));
    }

    private async Task RunAsync(string text, Func<CancellationToken, ExportResult> export)
    {
        using var stop = new CancellationTokenSource();
        if (await _window.RunBusyAsync(text, () => export(stop.Token), stop) is not { } result) return;
        var (title, message) = Describe(result);
        await Dialogs.TellAsync(title, message);
        // Nach einem Fehler oder Abbruch bleibt die Auswahl für einen neuen Versuch.
        if (result.Failed.Count == 0 && !result.Cancelled) _browse.Library.StopSelecting();
    }

    private static (string Title, string Message) Describe(ExportResult result)
    {
        var paragraphs = new List<string>();
        if (result.Cancelled) paragraphs.Add(result.Created.Count == 0 ? "Es wurde keine PDF erstellt." : "Die bis dahin fertigen PDFs bleiben erhalten.");
        if (result.Created.Count > 0)
            paragraphs.Add($"Gespeichert in {Path.GetDirectoryName(result.Created[0])}:\n{ListOf(result.Created.Select(Path.GetFileName))}");
        if (result.Failed.Count > 0)
            paragraphs.Add("Nicht exportiert:\n" + ListOf(result.Failed.Select(f => $"{f.Title}: {f.Message}")));
        return (TitleOf(result), string.Join("\n\n", paragraphs));
    }

    private static string TitleOf(ExportResult result)
    {
        var created = result.Created.Count switch { 0 => "Keine PDF erstellt", 1 => "1 PDF erstellt", var count => $"{count} PDFs erstellt" };
        if (result.Cancelled) return "Export abgebrochen";
        return result is { Failed.Count: > 0, Created.Count: > 0 } ? $"{created}, {result.Failed.Count} nicht" : created;
    }

    private static string ListOf(IEnumerable<string?> lines) => string.Join('\n', lines.Select(line => "• " + line));

    private string? ShowFileDialog(string name)
    {
        var dialog = new SaveFileDialog { Title = "PDF speichern", Filter = "PDF-Dokument|*.pdf", DefaultExt = ExportFile.Extension, AddExtension = true, FileName = name };
        return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
    }

    private string? ShowFolderDialog()
    {
        var dialog = new OpenFolderDialog { Title = "Ordner für die PDFs wählen" };
        return dialog.ShowDialog(_window) == true ? dialog.FolderName : null;
    }
}

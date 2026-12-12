using System.Windows;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Sicherung und Wiederherstellung, alle Dialoge mit dem nachgebauten Stift bedient.
/// Nur die Dateiauswahl von Windows wird übersprungen.</summary>
internal static class BackupTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "backup-data");
        var backup = Path.Combine(dir, "Sicherung.randnotiz");
        var (rich, plain) = CreateCollection(root, Path.Combine(dir, "Skript.pdf"));

        await BackUpWithOpenNote(root, backup, rich);
        await RestoreIntoEmpty(Path.Combine(dir, "backup-empty"), backup, rich, dir);
        await RestoreIntoFilled(root, backup, rich, plain);
        await Rejections(root, dir, backup);
        await InterruptedRestore(root);
    }

    private static (Guid Rich, Guid Plain) CreateCollection(string root, string pdf)
    {
        var store = new NoteStore(root);
        var rich = Importer.ImportAsNote(store, pdf);
        var editor = new NoteEditor(rich);
        editor.AddStroke(rich.Pages[0], TestFiles.Line(10, 10, 200, 200));
        editor.AddObjects(rich.Pages[1], [PageObject.Create(rich.Pages[2].Background!, new(20, 20, 100, 200))]);
        editor.Rename("Analysis");
        store.Save(rich);
        var plain = new Note { Title = "Einkauf", Pages = { new NotePage() } };
        store.Save(plain);
        var folders = new FolderStore(store);
        var study = folders.Create("Studium", null);
        folders.Create("Leer", study.Id);
        folders.MoveNote(rich.Id, folders.Create("Mathe", study.Id).Id);
        return (rich.Id, plain.Id);
    }

    /// <summary>Ein Strich und ein neuer Titel unmittelbar vor der Sicherung müssen enthalten sein.</summary>
    private static async Task BackUpWithOpenNote(string root, string backup, Guid rich)
    {
        var win = await Open(root);
        win.OpenNote(rich);
        var surface = Find<InkSurface>(win.Editor!, "Surface");
        Wave(surface, 300);
        surface.Begin(InkTool.Pen, [new(50, 50, .5f), new(90, 90, .7f)], default); // Stift liegt noch auf
        Find<TextBox>(win.Editor!, "TitleBox").Text = "Analysis 2";
        var running = win.Backup.BackupToAsync(backup);
        await WaitFor(() => DialogOf<MessageDialog>(win) is not null);
        Check(win.Library is not null && File.Exists(backup), "Sicherung speichert zuerst die offene Notiz");
        await Settle(); // bis der Dialog im Fenster hängt; sonst lässt sich sein Knopf noch nicht antippen
        using (var pen = new FakePen(win)) pen.Tap(Part<Button>(win, "CancelButton"));
        await running;

        // Über die Einstellungen ist beides mit dem Stift erreichbar
        Find<RadioButton>(Browse(win), "SettingsItem").IsChecked = true;
        await Settle();
        var settings = (SettingsView)Find<ContentControl>(Browse(win), "Section").Content;
        Check(Find<Button>(settings, "BackupButton").IsEnabled && Find<Button>(settings, "RestoreButton").IsEnabled
            && Find<Button>(settings, "BackupButton").ActualHeight >= 56, "Sicherung und Wiederherstellung sind bedienbar und groß genug");
        Shot(win, "9a-einstellungen");
        win.Close();
    }

    private static async Task RestoreIntoEmpty(string root, string backup, Guid rich, string dir)
    {
        var win = await Open(root);
        using (var pen = new FakePen(win))
        {
            var running = win.Backup.RestoreFromAsync(backup);
            await WaitFor(() => DialogOf<MessageDialog>(win) is not null);
            await Settle();
            Shot(win, "9b-zusammenfassung");
            Check(!Directory.Exists(Path.Combine(root, rich.ToString("N"))), "vor der Zustimmung ist nichts übernommen");
            pen.Tap(Part<Button>(win, "CancelButton"));
            await running;
            Check(Snapshot(root).Count == 0, "Abbrechen lässt die leere Sammlung leer");

            running = win.Backup.RestoreFromAsync(backup);
            await WaitFor(() => DialogOf<MessageDialog>(win) is not null);
            await ConfirmRestore(win, pen, running);
        }
        Check(Titles(win).Order().SequenceEqual(["Analysis 2", "Einkauf"]), "leere Sammlung: alle Notizen sind wieder da");
        await Task.Delay(1500);
        Shot(win, "9c-wiederhergestellt");
        win.Close();

        // Neustart: Ordner, Inhalt, Bearbeiten, Export
        win = await Open(root);
        var folders = new FolderStore(new NoteStore(root));
        Check(Tree(folders) == "Studium0 Leer1 Mathe1" && folders.PathOf(folders.FolderOf(rich)) == "Studium › Mathe", "Ordner, leerer Ordner und Zuordnung nach dem Neustart");
        win.OpenNote(rich);
        var note = win.Editor!.Note;
        Check(note.Pages.Count == 4 && note.Pages[0].Strokes.Length == 3 && note.Pages[1].Objects.Length == 1, "Seiten, letzte Striche und Objekte da");
        await WaitFor(() => win.Editor.BackgroundReady);
        await Settle();
        Shot(win, "9d-notiz");
        var surface = Find<InkSurface>(win.Editor, "Surface");
        surface.Begin(InkTool.Eraser, [new(150, 50, .5f)], default);
        surface.Continue([new(150, 250, .5f)], default);
        surface.FinishInput();
        Check(note.Pages[0].Strokes.Length > 3, "wiederhergestellte Striche lassen sich radieren");
        Click(win, "UndoButton");
        Check(await win.ExportOpenAsync(Path.Combine(dir, "wiederhergestellt.pdf")), "Export der wiederhergestellten Notiz");
        await win.CloseEditorAsync();
        win.Close();
    }

    private static async Task RestoreIntoFilled(string root, string backup, Guid rich, Guid plain)
    {
        var store = new NoteStore(root);
        store.Rename(rich, "Umbenannt");
        store.Rename(plain, "Einkauf neu");
        var folders = new FolderStore(store);
        folders.MoveNote(rich, folders.Create("Archiv", null).Id);
        store.Save(new Note { Title = "Analysis 2", Pages = { new NotePage() } }); // unabhängig, gleicher Titel
        var before = Snapshot(root);

        var win = await Open(root);
        using var pen = new FakePen(win);

        // Abbrechen mitten in den Fragen
        var running = win.Backup.RestoreFromAsync(backup);
        await WaitFor(() => DialogOf<ConflictDialog>(win) is not null);
        await Settle();
        Check(!Part<Button>(win, "ConfirmButton").IsEnabled && !Part<Button>(win, "BackButton").IsEnabled
            && Part<RadioButton>(win, "KeepChoice").IsChecked == false && Part<RadioButton>(win, "ReplaceChoice").IsChecked == false, "keine Fassung ist vorgewählt");
        Check(Part<RadioButton>(win, "KeepChoice").ActualHeight >= 100, "Auswahlflächen sind groß genug");
        Shot(win, "9e-fassungen");
        pen.Tap(Part<RadioButton>(win, "ReplaceChoice"));
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await Settle();
        pen.Tap(Part<Button>(win, "CancelButton"));
        await running;
        Check(Snapshot(root).SequenceEqual(before), "Abbrechen mitten in den Fragen ändert nichts");

        // Erste Antwort ändern, doppelt tippen, dann übernehmen: rich ersetzen, plain behalten
        running = win.Backup.RestoreFromAsync(backup);
        await WaitFor(() => DialogOf<ConflictDialog>(win) is not null);
        await Settle();
        pen.Tap(Part<RadioButton>(win, "KeepChoice"));
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await Settle();
        Check(Heading(win).StartsWith("Notiz 2 von 2"), "doppelter Tipp auf Weiter entscheidet die nächste Notiz nicht");
        pen.Tap(Part<Button>(win, "BackButton"));
        await Settle();
        Check(Heading(win).StartsWith("Notiz 1 von 2") && Part<RadioButton>(win, "KeepChoice").IsChecked == true, "Zurück zeigt die frühere Antwort");
        for (var i = 0; i < 2; i++)
        {
            var isRich = Part<RadioButton>(win, "KeepChoice") is var keep && System.Windows.Automation.AutomationProperties.GetName(keep).Contains("Umbenannt");
            pen.Tap(Part<RadioButton>(win, isRich ? "ReplaceChoice" : "KeepChoice"));
            pen.Tap(Part<Button>(win, "ConfirmButton"));
            await Settle();
        }
        await ConfirmRestore(win, pen, running);
        Check(Titles(win).Order().SequenceEqual(["Analysis 2", "Analysis 2", "Einkauf neu"]), "umbenannte Notiz ersetzt, andere behalten, gleichnamige unabhängige bleibt");
        folders = new FolderStore(new NoteStore(root));
        Check(folders.PathOf(folders.FolderOf(rich)) == "Archiv" && Tree(folders) == "Archiv0 Studium0 Leer1 Mathe1", "ersetzte Notiz bleibt im aktuellen Ordner");

        // Noch einmal: keine zusätzlichen Kopien
        var once = Snapshot(root);
        running = win.Backup.RestoreFromAsync(backup);
        await WaitFor(() => DialogOf<ConflictDialog>(win) is not null);
        await Settle();
        Check(Heading(win).StartsWith("Notiz 1 von 1"), "nur die abweichende Notiz wird gefragt, die gleiche übersprungen");
        pen.Tap(Part<RadioButton>(win, "KeepChoice"));
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await Settle();
        Check(ObjectTests.Descendants<TextBlock>(DialogOf<MessageDialog>(win)!).Any(t => t.Text.Contains("Schon gleich: 1 Notiz")), "Zusammenfassung nennt die gleiche Notiz");
        await ConfirmRestore(win, pen, running);
        Check(Snapshot(root).SequenceEqual(once), "wiederholte Wiederherstellung legt nichts zusätzlich an");

        // Danach geht alles wie gewohnt weiter
        win.OpenNote(rich);
        Wave(Find<InkSurface>(win.Editor!, "Surface"), 500);
        await win.CloseEditorAsync();
        Check(new NoteStore(root).Load(rich).Pages[0].Strokes.Length == 4, "ersetzte Notiz lässt sich weiter beschreiben");
        pen.Dispose();
        win.Close();
    }

    private static async Task Rejections(string root, string dir, string backup)
    {
        var before = Snapshot(root);
        var bytes = File.ReadAllBytes(backup);
        File.WriteAllBytes(Path.Combine(dir, "halb.randnotiz"), bytes[..(bytes.Length / 2)]);
        bytes[bytes.Length / 2] ^= 0x41;
        File.WriteAllBytes(Path.Combine(dir, "kaputt.randnotiz"), bytes);
        var win = await Open(root);
        using var pen = new FakePen(win);
        foreach (var name in new[] { "halb.randnotiz", "kaputt.randnotiz", "Skript.pdf" })
        {
            var running = win.Backup.RestoreFromAsync(Path.Combine(dir, name));
            await WaitFor(() => Browse(win).Dialogs.Open is not null);
            await Settle();
            Check(Browse(win).Dialogs.Open is MessageDialog message && message.FindName("ConfirmButton") is null, name + " wird abgelehnt");
            if (name.StartsWith("halb")) Shot(win, "9f-abgelehnt");
            pen.Tap(Part<Button>(win, "CancelButton"));
            await running;
            Check(Snapshot(root).SequenceEqual(before), name + ": nichts verändert");
        }

        // Ziel lässt sich nicht schreiben
        var writing = win.Backup.BackupToAsync(Path.Combine(dir, "gibt", "es", "nicht.randnotiz"));
        await WaitFor(() => Browse(win).Dialogs.Open is not null);
        await Settle(); // bis der Dialog aufgebaut ist
        Check(Heading(win) == "Keine Sicherung erstellt", "misslungene Sicherung wird gemeldet");
        pen.Tap(Part<Button>(win, "CancelButton"));
        await writing;
        pen.Dispose();
        win.Close();
    }

    /// <summary>Wie nach einem Absturz mitten in der Übernahme: eine Notiz ist schon verschoben.</summary>
    private static async Task InterruptedRestore(string root)
    {
        var before = Snapshot(root);
        var id = new NoteStore(root).List()[0].Id;
        var work = Path.Combine(root, ".restore");
        Directory.CreateDirectory(Path.Combine(work, "incoming"));
        Directory.CreateDirectory(Path.Combine(work, "previous"));
        Directory.Move(Path.Combine(root, id.ToString("N")), Path.Combine(work, "previous", id.ToString("N")));
        File.WriteAllText(Path.Combine(work, "journal.json"), $$"""{"Notes":[{"Id":"{{id}}","HadPrevious":true}],"ReplacesFolders":false,"HadFolders":true}""");
        RestoreSession.RecoverAfterCrash(root);
        Check(Snapshot(root).SequenceEqual(before) && !Directory.Exists(work), "unterbrochene Übernahme wird beim Start zurückgenommen");
        var win = await Open(root);
        Check(Titles(win).Count == 3, "danach sind alle Notizen da");
        win.Close();
    }

    private static async Task ConfirmRestore(MainWindow win, FakePen pen, Task running)
    {
        await Settle();
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await WaitFor(() => Browse(win).Dialogs.Open is MessageDialog message && message.FindName("ConfirmButton") is null);
        await Settle();
        Check(Heading(win) == "Wiederherstellung fertig", "Wiederherstellung meldet Erfolg");
        pen.Tap(Part<Button>(win, "CancelButton"));
        await running;
        await Settle();
    }

    private static BrowseView Browse(MainWindow win) => (BrowseView)((ContentControl)win.FindName("Host")).Content;
    private static T? DialogOf<T>(MainWindow win) where T : class => win.Editor is null ? Browse(win).Dialogs.Open as T : null;
    private static T Part<T>(MainWindow win, string name) where T : class => Find<T>(Browse(win).Dialogs.Open ?? throw new Exception("Kein Dialog offen"), name);
    private static string Heading(MainWindow win) => ObjectTests.Descendants<TextBlock>(Browse(win).Dialogs.Open!).First(t => t.FontSize == 26).Text;
    private static string Tree(FolderStore folders) => string.Join(' ', folders.Tree().Select(x => x.Folder.Name + x.Depth));

    private static List<string> Titles(MainWindow win) =>
        [.. Find<ItemsControl>(win.Library!, "Notes").Items.Cast<object>().Select(e => (string)e.GetType().GetProperty("Title")!.GetValue(e)!)];

    private static List<string> Snapshot(string root) => !Directory.Exists(root) ? [] :
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Order(StringComparer.Ordinal)];

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

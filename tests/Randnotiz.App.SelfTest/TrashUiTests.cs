using System.Windows;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Papierkorb (ab 0.12.0) über die echte Oberfläche: Seite und Notiz löschen, Neustart, Wiederherstellen mit allen Rückfragen,
/// endgültig löschen und leeren (je Abbrechen und Bestätigen), Rückgängig, Export, Sicherung. Knöpfe und Dialoge bedient der
/// nachgebaute Stift; Striche gehen direkt an die Schreibfläche. Alles simuliert (Wine), kein Surface-Nachweis.</summary>
internal static class TrashUiTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "papierkorb");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "papierkorb-quellen")).FullName;
        var store = new NoteStore(root);
        var mixed = TestNotes.Mixed(store, sources);
        var single = new Note { Title = "Einzelseite", Pages = { NotePage.Blank(new PaperPattern(PaperKind.Lined, LineSpacingMm: 9)) } };
        new NoteEditor(single).AddStroke(single.Pages[0], TestFiles.Line(100, 100, 500, 300));
        store.Save(single);
        var folders = new FolderStore(store);
        var study = folders.Create("Studium", null);
        var archive = folders.Create("Archiv", null);
        folders.MoveNote(mixed.Id, study.Id);
        folders.MoveNote(single.Id, archive.Id);
        var original = store.Load(mixed.Id);
        var backupBefore = Path.Combine(dir, "papierkorb-vorher.randnotiz");
        BackupWriter.Write(store, folders, backupBefore);

        var (linedId, gridCopyId) = await TrashPagesInEditor(root, mixed.Id, original);
        await TrashLastPage(root, single.Id);
        await TrashWholeNote(root, single.Id);
        var win = await RestartAndRestore(root, mixed.Id, single.Id, original, linedId, gridCopyId, archive.Id);
        await FinalDelete(win, root);
        await SpecialCases(win, root, mixed.Id, original, backupBefore);
        win.Close();
        await BackupWithTrash(dir, root, mixed.Id);
        await TrashSelection(Path.Combine(dir, "papierkorb-auswahl"));
    }

    /// <summary>Ab 0.15.0: Im Auswahlmodus der Übersicht lassen sich mehrere Notizen auf einmal in den Papierkorb legen (Prüfschritt U10).</summary>
    private static async Task TrashSelection(string root)
    {
        var store = new NoteStore(root);
        foreach (var title in new[] { "Eins", "Zwei", "Drei" }) store.Save(new Note { Title = title, Pages = { new NotePage() } });
        var win = await Open(root);
        using var pen = new FakePen(win, onlyWhileSending: true);
        var library = win.Library!;
        pen.Tap(Find<Button>(library, "SelectButton"));
        await Settle();
        var trash = Find<Button>(library, "TrashSelectionButton");
        Check(trash.IsVisible && !trash.IsEnabled && (string)trash.Content == "In den Papierkorb", "Auswahlmodus: „In den Papierkorb“ da, ohne Auswahl gesperrt");
        pen.Tap(Find<Button>(library, "SelectAllButton"));
        await Settle();
        Check(trash.IsEnabled, "mit Auswahl freigegeben");
        Shot(win, "papierkorb-auswahl-1");
        pen.Tap(trash);
        await WaitFor(() => Titles(win).Count == 0);
        Check(Find<TextBlock>(library, "NoticeText").Text.StartsWith("3 Notizen liegen jetzt im Papierkorb"), "Hinweis nennt die Anzahl");
        Check(Find<TextBlock>(win.Browse, "TrashCount").Text == "3" && new Trash(new NoteStore(root)).List().Count == 3, "alle drei im Papierkorb");
        Shot(win, "papierkorb-auswahl-2");
        win.Close();
    }

    /// <summary>Seiten im Editor löschen: offener Strich kommt mit, Rückgängig trifft nur noch erlaubte Seiten, Kopie unabhängig.</summary>
    private static async Task<(Guid Lined, Guid GridCopy)> TrashPagesInEditor(string root, Guid id, Note original)
    {
        var win = await Open(root);
        win.OpenNote(id);
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var trashButton = Find<Button>(editor, "TrashPageButton");
        using var pen = new FakePen(win, onlyWhileSending: true);
        Check(trashButton.IsVisible && trashButton.ActualHeight >= 48 && trashButton.ActualWidth >= 160, $"„In den Papierkorb“ sichtbar und groß genug ({trashButton.ActualWidth:0} × {trashButton.ActualHeight:0})");
        Shot(win, "papierkorb-1-seitenleiste");

        // Strich auf der Bildseite (Seite 3), dann ein offener Strich auf der linierten Seite (Seite 2) und löschen
        pen.Tap(PageItem(editor, 2));
        await Settle();
        Wave(surface, 300);
        pen.Tap(PageItem(editor, 1));
        await Settle();
        var lined = editor.Note.Pages[1];
        var points = Enumerable.Range(0, 30).Select(i => new InkPoint(120 + i * 15, 700, i / 29f)).ToList();
        surface.Begin(InkTool.Pen, [points[0]], default);
        surface.Continue(points.Skip(1), default);
        pen.Tap(trashButton);
        await WaitFor(() => editor.Note.Pages.Count == 5);
        await Settle();
        Check(!editor.Note.Pages.Contains(lined) && editor.PageIndex == 1, "Seite 2 ist weg, angezeigt wird die Seite an ihrer Stelle");
        Check(Find<Border>(editor, "TrashBar").IsVisible && Find<TextBlock>(editor, "TrashHint").Text.StartsWith("Seite 2 liegt im Papierkorb"), "Hinweis nennt Seite und Papierkorb");
        var trash = new Trash(new NoteStore(root));
        var entry = trash.List().Single();
        var inTrash = trash.ContentOf(entry.Id).Load(id).Pages.Single();
        Check(inTrash.Strokes.Length == 5 && inTrash.Strokes[^1].Points.Length == 30, "letzter, noch offener Strich ist mit im Papierkorb");
        Check(new NoteStore(root).Load(id).Pages.Count == 5, "gespeicherte Notiz hat die Seite nicht mehr");
        await WaitFor(() => editor.BackgroundReady);
        await Task.Delay(1200);
        Shot(win, "papierkorb-2-seite-geloescht");

        // Rückgängig: nur noch der Strich auf der Bildseite; die gelöschte Seite kommt nicht zurück
        var picture = editor.Note.Pages[1];
        Check(picture.Strokes.Length == 2, "Bildseite hat den neuen Strich");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        await Settle();
        Check(picture.Strokes.Length == 1 && editor.Note.Pages.Count == 5 && !Find<Button>(editor, "UndoButton").IsEnabled,
            "Rückgängig nimmt nur den Strich der Bildseite zurück, danach ist nichts mehr rückgängig zu machen");
        Check(!editor.Note.Pages.Any(p => p.Id == lined.Id), "gelöschte Seite bleibt gelöscht");

        // Karierte Seite duplizieren, Kopie beschreiben und löschen; Original bleibt
        var grid = editor.Note.Pages[2];
        pen.Tap(PageItem(editor, 2));
        await Settle();
        pen.Tap(Find<Button>(editor, "DuplicatePageButton"));
        await Settle();
        var copy = editor.Note.Pages[3];
        Wave(surface, 900);
        pen.Tap(trashButton);
        await WaitFor(() => editor.Note.Pages.Count == 5);
        await Settle();
        Check(editor.Note.Pages[2] == grid && TestNotes.Content(grid) == TestNotes.Content(original.Pages[3]), "Original der Kopie unverändert");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        await Settle();
        Check(editor.Note.Pages.Count == 5 && !editor.Note.Pages.Any(p => p.Id == copy.Id), "Rückgängig holt die gelöschte Kopie nicht zurück");

        // Export der aktiven Notiz: gelöschte Seiten fehlen
        var pdf = Path.Combine(Path.GetDirectoryName(root)!, "papierkorb-aktiv.pdf");
        Check(await win.ExportOpenAsync(pdf), "Export der Notiz nach dem Löschen");
        using (var file = ImportFile.Open(pdf)) Check(file.PageSizes.Count == 5, "aktiver Export enthält die gelöschten Seiten nicht");

        // Im Whiteboard Mode ist die Seitenleiste mit dem Knopf weg; die Leiste bekommt keinen Knopf dazu
        editor.EnterWhiteboard();
        await Settle();
        Check(!trashButton.IsVisible && !Find<Border>(editor, "TrashBar").IsVisible, "Whiteboard Mode: kein Papierkorbknopf, kein Hinweis");
        Check(ObjectTests.Descendants<Button>(Find<FrameworkElement>(editor, "Whiteboard")).All(b => !(b.Content as string ?? "").Contains("Papierkorb")),
            "Whiteboard-Leiste ohne Papierkorbknopf");
        editor.LeaveWhiteboard();
        await Settle();
        Check(await win.CloseEditorAsync(), "Notiz schließt");
        win.Close();
        return (lined.Id, copy.Id);
    }

    /// <summary>Letzte Seite: Die Notiz bleibt und bekommt eine leere Seite mit dem Papier der gelöschten.</summary>
    private static async Task TrashLastPage(string root, Guid id)
    {
        var win = await Open(root);
        win.OpenNote(id);
        await Settle();
        var editor = win.Editor!;
        var page = editor.Note.Pages[0];
        using (var pen = new FakePen(win, onlyWhileSending: true)) pen.Tap(Find<Button>(editor, "TrashPageButton"));
        await WaitFor(() => editor.Note.Pages[0] != page);
        await Settle();
        var empty = editor.Note.Pages.Single();
        Check(empty.Strokes.IsEmpty && empty.Paper == page.Paper, "letzte Seite: neue leere Seite mit gleichem Papier");
        Check(Find<TextBlock>(editor, "TrashHint").Text.Contains("neue leere Seite"), "Hinweis nennt die Ersatzseite");
        Shot(win, "papierkorb-3-letzte-seite");
        Check(await win.CloseEditorAsync(), "Notiz schließt");
        Check(new NoteStore(root).List().Any(n => n.Id == id && n.PageCount == 1), "die Notiz bleibt in der Übersicht");
        win.Close();
    }

    /// <summary>Ganze Notiz über die Notizverwaltung; danach weder in der Liste noch in der Suche.</summary>
    private static async Task TrashWholeNote(string root, Guid id)
    {
        var win = await Open(root);
        var browse = win.Browse;
        using var pen = new FakePen(win, onlyWhileSending: true);
        var summary = new NoteStore(root).List().Single(n => n.Id == id);
        var menu = browse.Actions.NoteMenuAsync(summary);
        await Settle();
        var trashChoice = Find<Button>(browse.Actions.OpenDialog!, "Trash");
        Check(trashChoice.ActualHeight >= 48 && (string)trashChoice.Content == "In den Papierkorb", "Notizmenü bietet „In den Papierkorb“");
        Shot(win, "papierkorb-4-notizmenue");
        pen.Tap(trashChoice);
        await menu;
        await Settle();
        Check(!Titles(win).Contains("Einzelseite"), "Notiz ist nicht mehr in der Übersicht");
        Check(Find<Border>(win.Library!, "NoticeBar").IsVisible && Find<TextBlock>(win.Library!, "NoticeText").Text.Contains("Papierkorb"), "Hinweis in der Übersicht");
        Find<TextBox>(win.Library!, "SearchBox").Text = "Einzel";
        await Settle();
        Check(Titles(win).Count == 0, "gelöschte Notiz ist kein Suchtreffer");
        Shot(win, "papierkorb-5-suche");
        Find<TextBox>(win.Library!, "SearchBox").Text = "";
        Check(Find<TextBlock>(browse, "TrashCount").Text == "4", "Zähler am Papierkorb zeigt 4 Einträge");
        win.Close();
    }

    private static async Task<MainWindow> RestartAndRestore(string root, Guid mixed, Guid single, Note original, Guid linedId, Guid gridCopyId, Guid archive)
    {
        // Neustart wie beim App-Start: erst aufräumen, dann öffnen
        Trash.Recover(new NoteStore(root));
        var win = await Open(root);
        var browse = win.Browse;
        using var pen = new FakePen(win, onlyWhileSending: true);
        pen.Tap(Find<RadioButton>(browse, "TrashNav"));
        await Settle();
        var view = browse.TrashView;
        Check(browse.IsShowingTrash && view.Items.Count == 4, "nach Neustart: 4 Einträge im Papierkorb");
        Check(view.Items.Count(i => i.Entry!.Kind == TrashKind.Note) == 1 && view.Items.Count(i => i.Entry!.Kind == TrashKind.Page) == 3, "Notiz und Seiten unterscheidbar");
        await Task.Delay(1500); // Vorschaubilder
        Shot(win, "papierkorb-6-ansicht");
        foreach (var item in view.Items)
        {
            var restore = Find<Button>(view, "Restore" + item.Id.ToString("N"));
            var delete = Find<Button>(view, "Delete" + item.Id.ToString("N"));
            Check(restore.ActualHeight >= 48 && delete.ActualHeight >= 48 && restore.ActualWidth >= 200, $"Knöpfe groß genug: {TrashView.TitleOf(item)}");
        }

        // Linierte Seite zurück an ihre Stelle (Seite 2)
        var lined = view.Items.Single(i => i.Entry!.PageId == linedId);
        pen.Tap(Find<Button>(view, "Restore" + lined.Id.ToString("N")));
        await WaitFor(() => view.Items.Count == 3);
        await Settle();
        var note = new NoteStore(root).Load(mixed);
        Check(note.Pages[1].Id == linedId && TestNotes.Content(note.Pages[1]).Length > 0, "linierte Seite wieder an Stelle 2");
        Check(note.Pages[1].Strokes.Length == 5, "mit allen Strichen einschließlich des letzten");
        Check(Find<TextBlock>(view, "ResultText").Text.Contains("als Seite 2"), "Ergebnis nennt die Stelle");
        Shot(win, "papierkorb-7-seite-zurueck");

        // Ganze Notiz zurück, ihr Ordner fehlt inzwischen → Hinweis
        var deleting = browse.Actions.FolderMenuAsync(archive);           // wie in der Übersicht: Ordner … › Löschen
        await Settle();
        pen.Tap(Find<Button>(browse.Actions.OpenDialog!, "Delete"));
        await WaitFor(() => browse.Actions.OpenDialog is MessageDialog);
        pen.Tap(Find<Button>(browse.Actions.OpenDialog!, "ConfirmButton"));
        await deleting;
        Check(new FolderStore(new NoteStore(root)).Find(archive) is null, "Ordner „Archiv“ gelöscht (nur noch Papierkorbinhalt darin)");
        browse.ShowTrash();
        await Settle();
        var whole = view.Items.Single(i => i.Entry!.Kind == TrashKind.Note);
        pen.Tap(Find<Button>(view, "Restore" + whole.Id.ToString("N")));
        await WaitOrShot(win, () => browse.Dialogs.Open is MessageDialog, "papierkorb-fehler-ordner");
        await Settle();
        var text = ObjectTests.Descendants<TextBlock>(browse.Dialogs.Open!).Select(t => t.Text).ToList();
        Check(text.Any(t => t.Contains("„Archiv“ existiert nicht mehr") && t.Contains("Alle Notizen")), "Hinweis: Ordner fehlt, unter „Alle Notizen“");
        Shot(win, "papierkorb-8-ordner-fehlt");
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
        await Settle();
        var folders = new FolderStore(new NoteStore(root));
        Check(folders.FolderOf(single) is null && new NoteStore(root).Load(single).Pages.Count == 1, "Notiz zurück ohne Ordner, mit ihrer Ersatzseite");
        var lastPage = view.Items.Single(i => i.Entry!.PageId is { } p && p != gridCopyId);
        pen.Tap(Find<Button>(view, "Restore" + lastPage.Id.ToString("N")));
        await WaitFor(() => view.Items.Count == 1);
        var back = new NoteStore(root).Load(single).Pages.Single();
        Check(back.Strokes.Length == 1 && back.Paper.Kind == PaperKind.Lined, "letzte Seite zurück, unberührte Ersatzseite entfernt");
        return win;
    }

    /// <summary>Endgültig löschen und leeren, jeweils erst Abbrechen, dann Bestätigen.</summary>
    private static async Task FinalDelete(MainWindow win, string root)
    {
        var browse = win.Browse;
        var view = browse.TrashView;
        using var pen = new FakePen(win, onlyWhileSending: true);
        var active = Hashes(root, withoutTrash: true);
        var item = view.Items.Single();
        pen.Tap(Find<Button>(view, "Delete" + item.Id.ToString("N")));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        await Settle();
        var text = string.Join(" ", ObjectTests.Descendants<TextBlock>(browse.Dialogs.Open!).Select(t => t.Text));
        Check(text.Contains("endgültig gelöscht") && text.Contains(TrashView.TitleOf(item)) && text.Contains("gelöscht am"), "Rückfrage nennt Eintrag und Löschzeit");
        Check((string)Find<Button>(browse.Dialogs.Open!, "ConfirmButton").Content == "Endgültig löschen", "Knopf heißt „Endgültig löschen“");
        Shot(win, "papierkorb-9-endgueltig-frage");
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
        await Settle();
        Check(view.Items.Count == 1 && Hashes(root, withoutTrash: true) == active, "Abbrechen ändert nichts");
        pen.Tap(Find<Button>(view, "Delete" + item.Id.ToString("N")));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "ConfirmButton"));
        await WaitFor(() => view.Items.Count == 0);
        await Settle();
        Check(Hashes(root, withoutTrash: true) == active, "endgültiges Löschen ändert keine aktive Notiz");
        Check(!Find<Button>(view, "EmptyButton").IsEnabled && Find<TextBlock>(view, "EmptyText").IsVisible, "leerer Papierkorb: Leeren gesperrt, Hinweis");
        Shot(win, "papierkorb-10-leer");
    }

    /// <summary>Sonderfälle mit Rückfrage: Notiz liegt auch im Papierkorb, gleiche Seite schon aktiv. Dann Leeren mit Abbrechen und Bestätigen.</summary>
    private static async Task SpecialCases(MainWindow win, string root, Guid mixed, Note original, string backupBefore)
    {
        var browse = win.Browse;
        var view = browse.TrashView;
        using var pen = new FakePen(win, onlyWhileSending: true);
        var store = new NoteStore(root);
        var folders = new FolderStore(store);
        var trash = new Trash(store);
        var note = store.Load(mixed);
        var dots = note.Pages.First(p => p.Paper.Kind == PaperKind.Dots);
        var pageEntry = trash.TrashPage(note, dots, folders, null);
        trash.TrashNote(mixed, folders);
        browse.Reload();
        await Settle(); // neue Zeilen erst nach dem Layout antippen
        Check(view.Items.Count == 2, "Seite und ihre Notiz im Papierkorb");

        // Seite, deren Notiz im Papierkorb liegt: erst Abbrechen, dann als neue Notiz
        var page = view.Items.Single(i => i.Id == pageEntry.Id);
        pen.Tap(Find<Button>(view, "Restore" + page.Id.ToString("N")));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        await Settle();
        Check((string)Find<Button>(browse.Dialogs.Open!, "ConfirmButton").Content == "Als neue Notiz wiederherstellen", "Rückfrage: Notiz liegt auch im Papierkorb");
        Shot(win, "papierkorb-11-notiz-auch-im-papierkorb");
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
        await Settle();
        Check(view.Items.Count == 2 && new NoteStore(root).List().All(n => n.Id != mixed), "Abbrechen: nichts wiederhergestellt");
        // Erst die Notiz, dann die Seite: Sie kommt an ihre Stelle
        var whole = view.Items.Single(i => i.Entry!.Kind == TrashKind.Note);
        pen.Tap(Find<Button>(view, "Restore" + whole.Id.ToString("N")));
        await WaitFor(() => view.Items.Count == 1);
        await Settle();
        pen.Tap(Find<Button>(view, "Restore" + page.Id.ToString("N")));
        await WaitFor(() => view.Items.Count == 0);
        var restored = new NoteStore(root).Load(mixed);
        Check(restored.Pages.Any(p => p.Id == dots.Id) && TestNotes.Content(restored.Pages.First(p => p.Id == dots.Id)) == TestNotes.Content(dots), "Notiz und dann Seite an ihrer Stelle zurück");

        // Gleiche Seite schon aktiv (aus einer älteren Sicherung): nur als Kopie
        note = store.Load(mixed);
        var pdfPage = note.Pages[0];
        var entry = trash.TrashPage(note, pdfPage, folders, null);
        using (var session = RestoreSession.Open(store, folders, backupBefore))
            session.Apply(session.Conflicts.Concat(session.TrashedNotes).ToDictionary(c => c.Current.Id, c => c.Current.Id == mixed));
        browse.Reload();
        await Settle(); // neue Zeilen erst nach dem Layout antippen
        var before = Hashes(root, withoutTrash: true);
        pen.Tap(Find<Button>(view, "Restore" + entry.Id.ToString("N")));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        await Settle();
        Check((string)Find<Button>(browse.Dialogs.Open!, "ConfirmButton").Content == "Als Kopie wiederherstellen", "Rückfrage: Seite gibt es schon");
        Shot(win, "papierkorb-12-gibt-es-schon");
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
        await Settle();
        Check(Hashes(root, withoutTrash: true) == before && view.Items.Count == 1, "Abbrechen: nichts geändert");
        pen.Tap(Find<Button>(view, "Restore" + entry.Id.ToString("N")));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "ConfirmButton"));
        await WaitFor(() => view.Items.Count == 0);
        var withCopy = new NoteStore(root).Load(mixed);
        Check(withCopy.Pages.Count == original.Pages.Count + 1 && withCopy.Pages.Count(p => p.Background == pdfPage.Background) == 2
              && withCopy.Pages.Count(p => p.Id == pdfPage.Id) == 1, "als unabhängige Kopie neben der aktiven Seite");

        ExportAll(root, mixed);

        // Leeren: Abbrechen, dann Bestätigen; nur die gezeigten Einträge
        note = store.Load(mixed);
        trash.TrashPage(note, note.Pages[^1], folders, null);
        note = store.Load(mixed);
        trash.TrashPage(note, note.Pages[^1], folders, null);
        browse.Reload();
        await Settle(); // neue Zeilen erst nach dem Layout antippen
        var active = Hashes(root, withoutTrash: true);
        pen.Tap(Find<Button>(view, "EmptyButton"));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        await Settle();
        var question = string.Join(" ", ObjectTests.Descendants<TextBlock>(browse.Dialogs.Open!).Select(t => t.Text));
        Check(question.Contains("Alle 2 Einträge") && question.Contains("2 Seiten"), "Rückfrage nennt Umfang");
        Shot(win, "papierkorb-13-leeren-frage");
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
        await Settle();
        Check(view.Items.Count == 2, "Abbrechen: Papierkorb unverändert");
        pen.Tap(Find<Button>(view, "EmptyButton"));
        await WaitFor(() => browse.Dialogs.Open is MessageDialog);
        pen.Tap(Find<Button>(browse.Dialogs.Open!, "ConfirmButton"));
        await WaitFor(() => view.Items.Count == 0);
        Check(Hashes(root, withoutTrash: true) == active, "Leeren ändert keine aktive Notiz");
    }

    /// <summary>Sicherung mit Papierkorb über die Oberfläche einlesen: Notiz, die hier im Papierkorb liegt, wird gefragt.</summary>
    private static async Task BackupWithTrash(string dir, string root, Guid mixed)
    {
        var store = new NoteStore(root);
        var folders = new FolderStore(store);
        var trash = new Trash(store);
        var note = store.Load(mixed);
        trash.TrashPage(note, note.Pages[2], folders, null);
        var backup = Path.Combine(dir, "papierkorb.randnotiz");
        BackupWriter.Write(store, folders, backup);
        trash.TrashNote(mixed, folders);

        var win = await Open(root);
        var browse = win.Browse;
        using (var pen = new FakePen(win, onlyWhileSending: true))
        {
            var running = win.Backup.RestoreFromAsync(backup);
            await WaitFor(() => browse.Dialogs.Open is ConflictDialog);
            await Settle();
            Check(Find<RadioButton>(browse.Dialogs.Open!, "KeepChoice").Content is StackPanel, "Rückfrage für Notiz im Papierkorb");
            Shot(win, "papierkorb-14-sicherung-frage");
            pen.Tap(Find<RadioButton>(browse.Dialogs.Open!, "KeepChoice"));
            pen.Tap(Find<Button>(browse.Dialogs.Open!, "ConfirmButton"));
            await WaitFor(() => browse.Dialogs.Open is MessageDialog);
            await Settle();
            var summary = string.Join(" ", ObjectTests.Descendants<TextBlock>(browse.Dialogs.Open!).Select(t => t.Text));
            Check(summary.Contains("In den Papierkorb: 0 Einträge, schon dort: 1 Eintrag") && summary.Contains("übersprungen: 1 Notiz"), "Zusammenfassung nennt Papierkorb");
            Shot(win, "papierkorb-15-sicherung-zusammenfassung");
            pen.Tap(Find<Button>(browse.Dialogs.Open!, "ConfirmButton"));
            await WaitFor(() => browse.Dialogs.Open is MessageDialog m && m.FindName("ConfirmButton") is null);
            pen.Tap(Find<Button>(browse.Dialogs.Open!, "CancelButton"));
            await running;
        }
        Check(!new NoteStore(root).Exists(mixed) && new Trash(new NoteStore(root)).List().Count == 2, "übersprungen: Notiz bleibt im Papierkorb, keine Doppel");
        win.Close();
    }

    /// <summary>Alle drei Exportarten mit und ohne Papiermuster nach dem Wiederherstellen; nur aktive Inhalte, alle Seiten.
    /// Die PDFs prüft danach logbuch/werkzeuge/pdf-messpunkte.sh mit Poppler und MuPDF.</summary>
    private static void ExportAll(string root, Guid mixed)
    {
        var dir = Path.GetDirectoryName(root)!;
        var store = new NoteStore(root);
        var note = store.Load(mixed);
        var summaries = store.List();
        var activePages = summaries.Sum(n => n.PageCount);
        foreach (var withPaper in new[] { true, false })
        {
            var label = withPaper ? "mit" : "ohne";
            var single = Path.Combine(dir, $"papierkorb-export-notiz-{label}.pdf");
            PdfExporter.Export(store, note, single, withPaper);
            using (var file = ImportFile.Open(single)) Check(file.PageSizes.Count == note.Pages.Count, $"Notiz-Export ({label} Muster): alle {note.Pages.Count} Seiten");
            var together = Path.Combine(dir, $"papierkorb-export-gemeinsam-{label}.pdf");
            var result = NoteExport.Together(store, summaries, together, overwrite: false, CancellationToken.None, withPaper);
            using (var file = ImportFile.Open(together))
                Check(result.Created.Count == 1 && file.PageSizes.Count == activePages, $"gemeinsame PDF ({label} Muster): {activePages} aktive Seiten, nichts aus dem Papierkorb");
            var folder = Directory.CreateDirectory(Path.Combine(dir, $"papierkorb-je-notiz-{label}")).FullName;
            var separate = NoteExport.Separately(store, NoteExport.Plan(summaries, folder, replaceExisting: false), _ => { }, CancellationToken.None, withPaper);
            Check(separate.Created.Count == summaries.Count && separate.Failed.Count == 0, $"je Notiz eine PDF ({label} Muster)");
        }
    }

    private static async Task WaitOrShot(MainWindow win, Func<bool> done, string name)
    {
        try { await WaitFor(done); }
        catch
        {
            Shot(win, name);
            throw;
        }
    }

    private static FrameworkElement PageItem(EditorView editor, int index)
        => (FrameworkElement)Find<ListBox>(editor, "PageList").ItemContainerGenerator.ContainerFromIndex(index);

    private static List<string> Titles(MainWindow win) =>
        [.. Find<ItemsControl>(win.Library!, "Notes").Items.Cast<object>().Select(e => (string)e.GetType().GetProperty("Title")!.GetValue(e)!)];

    private static string Hashes(string root, bool withoutTrash)
        => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !(withoutTrash && f.StartsWith(Trash.DirName + "/")) && f != "werkzeuge.json" && f != "whiteboard.json").Order()
            .Select(f => f + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root, f))))));

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

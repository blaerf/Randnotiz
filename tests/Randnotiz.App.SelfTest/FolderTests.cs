using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Ordner, Umbenennen, Verschieben per Ziehen (ab 0.18.0) und globale Suche, alles mit dem nachgebauten Stift bzw. Finger bedient.</summary>
internal static class FolderTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "folder-data");
        var pdf = Path.Combine(dir, "Skript.pdf");
        var store = new NoteStore(root);
        var old = Importer.ImportAsNote(store, pdf); // gab es schon vor den Ordnern
        var editor = new NoteEditor(old);
        editor.AddStroke(old.Pages[0], Randnotiz.Core.Tests.TestFiles.Line(10, 10, 200, 200));
        editor.AddObjects(old.Pages[1], [PageObject.Create(old.Pages[2].Background!, new(20, 20, 100, 200))]);
        store.Save(old);

        await Organize(root, old);
        await CheckAfterRestart(root, old, pdf);
        await DamagedFolderFile(Path.Combine(dir, "folder-damaged"));
    }

    private static async Task Organize(string root, Note old)
    {
        var win = await Open(root);
        using var pen = new FakePen(win);
        var browse = Browse(win);
        var folders = new Func<FolderStore>(() => new FolderStore(new NoteStore(root)));
        Check(Titles(win).SequenceEqual(["Skript"]), "vorhandene Notiz steht unter Alle Notizen");

        // Anlegen; ein Tipp ins Namensfeld ruft die Bildschirmtastatur von Windows
        pen.Tap(Find<Button>(browse, "NewFolderButton"));
        await Settle();
        pen.Tap(Dialog<Button>(win, "ConfirmButton"));
        Check(Dialog<TextBlock>(win, "Problem").Text.Length > 0, "leerer Name wird abgelehnt");
        await Type(win, pen, "Studium", first: true);
        Check(Dialog<TextBlock>(win, "Problem").Text.Length == 0, "Meldung verschwindet beim Weitertippen");
        Shot(win, "8a-ordner-name");
        await Confirm(win, pen);
        await FolderMenu(win, pen, "Studium", "NewSubfolder");
        await Type(win, pen, "Mathe");
        await Confirm(win, pen);
        pen.Tap(Find<Button>(browse, "NewFolderButton"));
        await Settle();
        await Type(win, pen, "studium");
        pen.Tap(Dialog<Button>(win, "ConfirmButton"));
        Check(Dialog<TextBlock>(win, "Problem").Text.Contains("gibt es schon"), "doppelter Name wird abgelehnt");
        await Type(win, pen, "Archiv");
        await Confirm(win, pen);
        Check(Tree(folders()) == "Archiv0 Studium0 Mathe1", "drei Ordner angelegt und gespeichert");

        // Notiz im geöffneten Unterordner anlegen und über die Suche eines anderen Ordners finden
        OpenFolder(win, pen, "Studium");
        await Settle();
        pen.Tap(ByName(win, "Notizbuch darin Mathe"));
        await Settle();
        Check(Find<TextBlock>(win.Library!, "Heading").Text == "Mathe" && Find<TextBlock>(win.Library!, "ParentPath").Text == "Studium", "Unterordner öffnen zeigt den Weg");
        pen.Tap(Find<Button>(win.Library!, "NewButton"));
        await WaitFor(() => win.Editor is not null);
        await Settle();
        var newId = win.Editor!.Note.Id;
        Wave(Find<InkSurface>(win.Editor, "Surface"), 200);
        Find<TextBox>(win.Editor, "TitleBox").Text = "Analysis";
        await win.CloseEditorAsync();
        await Settle();
        Check(Titles(win).SequenceEqual(["Analysis"]) && folders().PathOf(folders().FolderOf(newId)) == "Studium › Mathe", "neue Notiz liegt im geöffneten Ordner, er ist nach dem Schließen wieder offen");
        Check(CountShown(win, "Mathe") == "1" && CountShown(win, "Studium") == "0" && AutomationProperties.GetItemStatus(FolderItem(win, "Mathe")) == "1 Notiz",
            "Leiste zählt die Notizen direkt im Notizbuch, rechtsbündig");

        // Notiz per Ziehen verschieben (ab 0.18.0) und umbenennen
        OpenAll(win, pen);
        await Settle();
        pen.Tap(ByName(win, "Notiz verwalten: Skript"));
        await Settle();
        Check(Browse(win).Actions.OpenDialog?.FindName("Rename") is not null && Browse(win).Actions.OpenDialog?.FindName("Move") is null, "Notizmenü ohne „In Ordner verschieben“");
        pen.Tap(Dialog<Button>(win, "CancelButton"));
        await Settle();
        await HoldAndDrag(pen, ByName(win, "Skript"), FolderItem(win, "Archiv"), hold: false);
        Check(folders().FolderOf(old.Id) is null, "ohne Halten: nichts verschoben");
        // Nur im Teststift: Seine nachgebauten Mausbewegungen tragen keine neue Stelle, der Knopf hält den Stift für nie weggezogen
        // und öffnet die Notiz beim Abheben. Ein echter Stift öffnet nach dem Wegziehen nichts (Surface-Prüfschritt).
        if (win.Editor is not null)
        {
            await win.CloseEditorAsync();
            await Settle();
        }
        await HoldAndDrag(pen, ByName(win, "Skript"), FolderItem(win, "Archiv"), beforeUp: () =>
        {
            Check(SeenOpacity(ByName(win, "Skript")) < 0.5, "gezogene Karte bleibt blass an ihrem Platz");
            ShotWhileDragging(win, "8b-verschieben");
        });
        Check(SeenOpacity(ByName(win, "Skript")) == 1, "nach dem Ablegen: Karte wieder voll sichtbar");
        Check(folders().PathOf(folders().FolderOf(old.Id)) == "Archiv" && win.Editor is null, "Halten und auf Archiv ziehen: Notiz verschoben, nicht geöffnet");
        Check(Notice(win) == "„Skript“ liegt jetzt in „Archiv“.", "Hinweis nennt das Ziel: " + Notice(win));
        Check(Titles(win).SequenceEqual(["Skript", "Analysis"]) || Titles(win).Order().SequenceEqual(["Analysis", "Skript"]), "Alle Notizen zeigt sie weiter");
        await NoteMenu(win, pen, "Skript", "Rename");
        await Type(win, pen, "Übung neu");
        await Confirm(win, pen);
        var loaded = new NoteStore(root).Load(old.Id);
        Check(loaded.Title == "Übung neu" && loaded.Pages.Count == 4 && loaded.Pages[0].Strokes.Length == 1 && loaded.Pages[1].Objects.Length == 1, "Notiz umbenannt, Inhalt unverändert");

        await GlobalSearch(win, pen);
        await MoveFolders(win, pen, folders, newId);
        await DeleteFolders(win, pen, folders);

        OpenAll(win, pen);
        await Task.Delay(1500);
        Shot(win, "8e-uebersicht");
        pen.Dispose();
        win.Close();
    }

    private static async Task GlobalSearch(MainWindow win, FakePen pen)
    {
        var library = win.Library!;
        var box = Find<TextBox>(library, "SearchBox");
        OpenFolder(win, pen, "Studium");
        await Settle();
        Check(Titles(win).Count == 0, "Studium selbst enthält keine Notiz");
        box.Text = "";
        var requests = TouchKeyboard.Requests;
        pen.Tap(box);
        await Settle();
        Check(box.IsKeyboardFocused && TouchKeyboard.Requests == requests + 1, "Tipp ins Suchfeld ruft die Bildschirmtastatur von Windows");
        Check(ObjectTests.Descendants<Button>(library).All(b => b.Name != "KeyboardButton"), "kein eigener Tastaturknopf mehr");
        box.Text = "ana";
        Check(Titles(win).SequenceEqual(["Analysis"]), "Suche aus Studium findet Notiz im Unterordner");
        box.Text = "übung";
        Check(Titles(win).SequenceEqual(["Übung neu"]), "Suche findet neuen Titel in anderem Ordner");
        box.Text = "n";
        Check(Titles(win).Count == 2, "Suche zeigt Treffer aus mehreren Ordnern");
        await Task.Delay(1000);
        Shot(win, "8c-suche");
        box.Text = "skript";
        Check(Titles(win).Count == 0, "alter Titel wird nicht mehr gefunden");
        Find<RadioButton>(Browse(win), "RecentItem").IsChecked = true;
        box.Text = "übung";
        Check(Titles(win).Count == 1, "Suche aus Zuletzt verwendet geht ebenfalls über alles");
        await Settle(); // bis die Trefferkarte gezeichnet ist

        // Treffer öffnen, Titel im Editor ändern, zurück in die Suche
        pen.Tap(ByName(win, "Übung neu"));
        await WaitFor(() => win.Editor is not null);
        Check(win.Editor!.Note.Title == "Übung neu", "Treffer öffnet die Notiz");
        Find<TextBox>(win.Editor, "TitleBox").Text = "Geometrie";
        await win.CloseEditorAsync();
        await Settle();
        Check(Titles(win).Count == 0, "nach Titeländerung passt die alte Suche nicht mehr");
        box.Text = "geom";
        Check(Titles(win).SequenceEqual(["Geometrie"]), "geänderter Titel wird gefunden");
        OpenFolder(win, pen, "Archiv");
        await Settle();
        Check(box.Text.Length == 0 && Titles(win).SequenceEqual(["Geometrie"]), "Ordner antippen beendet die Suche");
    }

    private static async Task MoveFolders(MainWindow win, FakePen pen, Func<FolderStore> folders, Guid noteInMath)
    {
        OpenFolder(win, pen, "Studium");
        await Settle();
        pen.Tap(Find<Button>(win.Library!, "FolderMenuButton"));
        await Settle();
        Check(Browse(win).Actions.OpenDialog?.FindName("Rename") is not null && Browse(win).Actions.OpenDialog?.FindName("Move") is null, "Ordnermenü ohne „Verschieben“");
        pen.Tap(Dialog<Button>(win, "CancelButton"));
        await Settle();

        // Ordner in der Leiste ziehen (ab 0.18.0)
        await HoldAndDrag(pen, FolderItem(win, "Studium"), FolderItem(win, "Mathe"));
        Check(Tree(folders()) == "Archiv0 Studium0 Mathe1", "Ordner in den eigenen Unterordner: nichts geändert");
        await HoldAndDrag(pen, FolderItem(win, "Studium"), FolderItem(win, "Archiv"));
        Check(Tree(folders()) == "Archiv0 Studium1 Mathe2" && folders().PathOf(folders().FolderOf(noteInMath)) == "Archiv › Studium › Mathe", "Ordner verschoben, Unterordner und Notiz sind mitgekommen");
        Check(Notice(win) == "Das Notizbuch „Studium“ liegt jetzt in „Archiv“.", "Hinweis zum Ordner: " + Notice(win));

        // Unterordner-Knopf in der Übersicht auf „Alle Notizen“: oberste Ebene, dann wieder zurück
        OpenFolder(win, pen, "Archiv");
        await Settle();
        await HoldAndDrag(pen, ByName(win, "Notizbuch darin Studium"), Find<RadioButton>(Browse(win), "AllItem"));
        Check(Tree(folders()) == "Archiv0 Studium0 Mathe1", "Unterordner auf „Alle Notizen“: oberste Ebene");
        await HoldAndDrag(pen, FolderItem(win, "Studium"), FolderItem(win, "Archiv"));
        Check(Tree(folders()) == "Archiv0 Studium1 Mathe2", "wieder in Archiv");

        // Finger: kurz halten, dann ziehen; ohne Halten nichts
        OpenFolder(win, pen, "Archiv");
        await Settle();
        FakePen? finger = null;
        try { finger = new FakePen(win, onlyWhileSending: true, type: System.Windows.Input.TabletDeviceType.Touch); }
        catch (Exception e) { Console.WriteLine("    (kein Testfinger möglich: " + e.Message + ")"); }
        if (finger is not null)
        {
            // Waagerecht, damit die Liste nicht rollt: Wine kennt die Randanzeige beim Rollen nicht (BeginPanningFeedback fehlt).
            var card = ByName(win, "Geometrie");
            await HoldAndDrag(finger, card, card, new Point(-200, card.ActualHeight / 2), hold: false, finger: true);
            if (win.Editor is not null) // wie beim Stift oben: nur im Teststift öffnet die Karte trotz Wegziehen
            {
                await win.CloseEditorAsync();
                await Settle();
            }
            Check(Titles(win).SequenceEqual(["Geometrie"]), "Finger ohne Halten: nichts verschoben");
            await HoldAndDrag(finger, ByName(win, "Geometrie"), Find<RadioButton>(Browse(win), "AllItem"), finger: true);
            Check(Titles(win).Count == 0 && Notice(win).Contains("in keinem Notizbuch mehr"), "Finger: kurz halten und auf „Alle Notizen“ ziehen nimmt die Notiz aus dem Ordner");
            finger.Dispose();
            OpenAll(win, pen);
            await Settle();
            await HoldAndDrag(pen, ByName(win, "Geometrie"), FolderItem(win, "Archiv"));
            OpenFolder(win, pen, "Archiv");
            await Settle();
            Check(Titles(win).SequenceEqual(["Geometrie"]), "Stift: wieder in Archiv");
        }

        // Mehrere gewählte Notizen zusammen ziehen (Stapel mit Zahl), danach Analysis zurück nach Mathe
        OpenAll(win, pen);
        await Settle();
        pen.Tap(Find<Button>(win.Library!, "SelectButton"));
        await Settle();
        pen.Tap(ByName(win, "Geometrie, nicht ausgewählt"));
        pen.Tap(ByName(win, "Analysis, nicht ausgewählt"));
        await Settle();
        await HoldAndDrag(pen, ByName(win, "Analysis, ausgewählt"), FolderItem(win, "Studium"), beforeUp: () => ShotWhileDragging(win, "8c-mehrere"));
        Check(Notice(win) == "2 Notizen liegen jetzt in „Studium“.", "zwei gewählte Notizen zusammen verschoben: " + Notice(win));
        pen.Tap(Find<Button>(win.Library!, "StopSelectingButton"));
        await Settle();
        await HoldAndDrag(pen, ByName(win, "Geometrie"), FolderItem(win, "Archiv"));
        await HoldAndDrag(pen, ByName(win, "Analysis"), FolderItem(win, "Mathe"));
        Check(folders().PathOf(folders().FolderOf(noteInMath)) == "Archiv › Studium › Mathe", "einzeln zurückgezogen");
        await FolderMenu(win, pen, "Studium", "Rename");
        await Type(win, pen, "Uni");
        await Confirm(win, pen);
        Check(Tree(folders()) == "Archiv0 Uni1 Mathe2", "Ordner umbenannt, Unterordner bleibt");
        Shot(win, "8d-ordner");
    }

    private static async Task DeleteFolders(MainWindow win, FakePen pen, Func<FolderStore> folders)
    {
        foreach (var name in new[] { "Uni", "Mathe", "Archiv" })
        {
            await FolderMenu(win, pen, name, "Delete");
            Check(Browse(win).Actions.OpenDialog is MessageDialog message && message.FindName("ConfirmButton") is null, $"{name} ist nicht leer und lässt sich nicht löschen");
            pen.Tap(Dialog<Button>(win, "CancelButton"));
            await Settle();
        }
        await FolderMenu(win, pen, "Mathe", "NewSubfolder");
        await Type(win, pen, "Leer");
        await Confirm(win, pen);
        await FolderMenu(win, pen, "Leer", "Delete");
        pen.Tap(Dialog<Button>(win, "CancelButton"));
        await Settle();
        Check(Tree(folders()).Contains("Leer"), "Löschen lässt sich abbrechen");
        await FolderMenu(win, pen, "Leer", "Delete");
        await Confirm(win, pen);
        Check(Tree(folders()) == "Archiv0 Uni1 Mathe2", "leerer Ordner gelöscht");
        Check(Find<TextBlock>(win.Library!, "Heading").Text == "Mathe", "danach ist der Ordner darüber offen");
    }

    private static async Task CheckAfterRestart(string root, Note old, string pdf)
    {
        var win = await Open(root);
        var folders = new FolderStore(new NoteStore(root));
        Check(Tree(folders) == "Archiv0 Uni1 Mathe2" && FolderItems(win).Count == 3, "Ordner nach dem Neustart da");
        Check(Titles(win).Order().SequenceEqual(["Analysis", "Geometrie"]), "alle Notizen nach dem Neustart da");
        using (var pen = new FakePen(win))
        {
            OpenFolder(win, pen, "Archiv");
            await Settle();
            Check(Titles(win).SequenceEqual(["Geometrie"]), "Zuordnung nach dem Neustart da");
        }
        await win.ImportAsNoteAsync(pdf);
        Check(win.Editor!.Note.Pages.Count == 4, "Import in den geöffneten Ordner übernimmt alle Seiten");
        await win.CloseEditorAsync();
        Check(Titles(win).Order().SequenceEqual(["Geometrie", "Skript"]), "importierte Notiz liegt im geöffneten Ordner");
        win.OpenNote(old.Id);
        Check(win.Editor!.Note.Pages[0].Strokes.Length == 1 && win.Editor.Note.Pages[1].Objects.Length == 1, "Handschrift und Objekte der verschobenen Notiz da");
        Check(await win.ExportOpenAsync(Path.Combine(root, "..", "ordner.pdf")), "Export der verschobenen Notiz");
        await win.CloseEditorAsync();
        win.Close();

        // Schmales Fenster: alles bleibt erreichbar
        win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 800, Height = 620, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        _ = Browse(win).Actions.CreateFolderAsync(null);
        await Settle();
        var confirm = Dialog<Button>(win, "ConfirmButton");
        var bottom = confirm.TransformToAncestor((System.Windows.Media.Visual)win.Content).Transform(new Point(0, confirm.ActualHeight)).Y;
        Check(bottom <= ((FrameworkElement)win.Content).ActualHeight, "Namensdialog passt in ein kleines Fenster");
        Shot(win, "8f-schmal");
        win.Close();
    }

    private static async Task DamagedFolderFile(string root)
    {
        var store = new NoteStore(root);
        store.Save(new Note { Title = "Da", Pages = { new NotePage() } });
        File.WriteAllText(Path.Combine(root, "folders.json"), "{kaputt");
        var win = await Open(root);
        Check(Titles(win).SequenceEqual(["Da"]), "kaputte Ordnerdatei: Notizen bleiben auffindbar");
        _ = Browse(win).Actions.CreateFolderAsync(null);
        Check(Browse(win).Actions.OpenDialog is MessageDialog, "kaputte Ordnerdatei wird gemeldet");
        Check(File.ReadAllText(Path.Combine(root, "folders.json")) == "{kaputt", "kaputte Ordnerdatei wird nicht überschrieben");
        win.Close();
    }

    // --- Bedienung mit dem Stift ---

    private static async Task FolderMenu(MainWindow win, FakePen pen, string folder, string action)
    {
        OpenFolder(win, pen, folder);
        await Settle();
        pen.Tap(Find<Button>(win.Library!, "FolderMenuButton"));
        await Settle();
        pen.Tap(Dialog<Button>(win, action));
        await Settle();
    }

    private static async Task NoteMenu(MainWindow win, FakePen pen, string title, string action)
    {
        pen.Tap(ByName(win, "Notiz verwalten: " + title));
        await Settle();
        Check(win.Editor is null, "„…“ öffnet das Menü und nicht die Notiz");
        pen.Tap(Dialog<Button>(win, action));
        await Settle();
    }

    /// <summary>Tippt ins Namensfeld (das ruft die Bildschirmtastatur von Windows) und ersetzt den Namen.
    /// Die Tasten selbst gehören zu Windows; der Test setzt den Text deshalb direkt.</summary>
    private static async Task Type(MainWindow win, FakePen pen, string text, bool first = false)
    {
        var box = Dialog<TextBox>(win, "NameBox");
        var requests = TouchKeyboard.Requests;
        pen.Tap(box);
        await Settle();
        if (first) Check(box.IsKeyboardFocused && TouchKeyboard.Requests == requests + 1 && Dialog<Button>(win, "ConfirmButton") is not null,
            "Tipp ins Namensfeld ruft die Bildschirmtastatur von Windows");
        box.Text = text;
        box.CaretIndex = text.Length;
        Check(box.Text == text, $"„{text}“ eingegeben");
    }

    private static async Task Confirm(MainWindow win, FakePen pen)
    {
        pen.Tap(Dialog<Button>(win, "ConfirmButton"));
        await Settle();
        Check(Browse(win).Actions.OpenDialog is null, "Dialog übernommen und geschlossen");
    }

    private static void OpenFolder(MainWindow win, FakePen pen, string name) => pen.Tap(FolderItems(win).First(i => AutomationProperties.GetName(i) == "Notizbuch " + name));
    private static void OpenAll(MainWindow win, FakePen pen) => pen.Tap(Find<RadioButton>(Browse(win), "AllItem"));

    // --- Nachsehen ---

    private static BrowseView Browse(MainWindow win) => (BrowseView)((ContentControl)win.FindName("Host")).Content;
    private static List<RadioButton> FolderItems(MainWindow win) => [.. Find<StackPanel>(Browse(win), "FolderTree").Children.OfType<RadioButton>()];
    private static T Dialog<T>(MainWindow win, string name) where T : class => Find<T>(Browse(win).Actions.OpenDialog ?? throw new Exception("Kein Dialog offen"), name);
    private static RadioButton FolderItem(MainWindow win, string name) => FolderItems(win).First(i => AutomationProperties.GetName(i) == "Notizbuch " + name);
    /// <summary>Die Zahl rechts im Eintrag; sie muss am rechten Rand des Eintrags stehen.</summary>
    private static string CountShown(MainWindow win, string name)
    {
        var item = FolderItem(win, name);
        var count = (TextBlock)((DockPanel)item.Content).Children[0];
        var right = count.TranslatePoint(new Point(count.ActualWidth, 0), item).X;
        return right > item.ActualWidth - 24 ? count.Text : "nicht rechtsbündig";
    }
    private static string Notice(MainWindow win) => Find<FrameworkElement>(win.Library!, "NoticeBar").IsVisible ? Find<TextBlock>(win.Library!, "NoticeText").Text : "";
    private static Button ByName(MainWindow win, string name) => ObjectTests.Descendants<Button>(win.Library!).First(b => AutomationProperties.GetName(b) == name);
    private static string Tree(FolderStore folders) => string.Join(' ', folders.Tree().Select(x => x.Folder.Name + x.Depth));
    private static Guid Id(FolderStore folders, string name) => folders.Tree().First(x => x.Folder.Name == name).Folder.Id;

    private static List<string> Titles(MainWindow win) =>
        [.. Find<ItemsControl>(win.Library!, "Notes").Items.Cast<object>().Select(e => (string)e.GetType().GetProperty("Title")!.GetValue(e)!)];

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Seiten umsortieren und duplizieren (ab 0.10.0). Alle Knöpfe und Tipps auf Seiten in der Leiste bedient der
/// nachgebaute Stift; Striche gehen wie in den anderen Tests direkt an die Schreibfläche, Musterwahl per Click-Ereignis
/// (das Papiermenü ist ein eigenes Fenster). Alles simuliert (Wine), kein Surface-Nachweis.</summary>
internal static class PageOrderUiTests
{
    public static async Task Run(string dir)
    {
        await EdgeButtonsChangeNothing(dir);

        var root = Path.Combine(dir, "seiten");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "seiten-quellen")).FullName;
        var note = TestNotes.Mixed(new NoteStore(root), sources);
        var start = note.Pages.Select(p => (p.Id, TestNotes.Content(p))).ToList();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var pen = new FakePen(win);
        Button duplicate = Find<Button>(editor, "DuplicatePageButton"), undo = Find<Button>(editor, "UndoButton");

        Check(new[] { "PageFirstButton", "PageUpButton", "PageDownButton", "PageLastButton" }.All(n => editor.FindName(n) is null), "keine Knöpfe Anfang/Hoch/Runter/Ende mehr (ab 0.18.0)");
        Check(duplicate.IsVisible && duplicate.ActualHeight >= 56 && duplicate.ActualWidth >= 80, $"Duplizieren sichtbar und groß genug ({duplicate.ActualWidth:0} × {duplicate.ActualHeight:0})");
        Check(Find<TextBlock>(editor, "PageActionsTitle").Text == "Seite 1 von 6", "Überschrift nennt Seite und Anzahl");
        Shot(win, "seiten-1-leiste");
        Shot(Sidebar(editor), "seiten-1b-leiste-ausschnitt");

        // Ziehen ohne Wirkung: ohne Halten, an die eigene Stelle, neben die Liste
        var steps = UndoCount(editor);
        await DragPage(pen, editor, 2, 0, hold: false);
        await DragPage(pen, editor, 2, 3);
        await HoldAndDrag(pen, Item(editor, 2), surface);
        Check(Ids(editor).SequenceEqual(start.Select(s => s.Id)) && UndoCount(editor) == steps, "ohne Halten, an die eigene Stelle oder neben die Liste: nichts geändert");

        // Die Bildseite (Seite 3) wandert; lange Wege rollen die Liste mit
        var picture = editor.Note.Pages[2];
        await DragPage(pen, editor, 2, 1, beforeUp: () =>
        {
            // Ab 0.19.0: Miniatur am Stift, Original blass, ab der Lücke rücken die Seiten um einen Eintrag nach unten
            var list = Find<ListBox>(editor, "PageList");
            double Moved(int i) => list.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem { RenderTransform: TranslateTransform t } ? t.Y : 0;
            var entry = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);
            Check(Moved(0) == 0 && Moved(1) > entry.ActualHeight * 0.9 && Moved(2) > entry.ActualHeight * 0.9,
                $"Seiten ab der Lücke machen Platz ({Moved(0):0}, {Moved(1):0}, {Moved(2):0} DIP, Eintrag {entry.ActualHeight:0})");
            Check(SeenOpacity((FrameworkElement)entry.Template.FindName("Ring", entry)) < 0.5, "gezogene Seite bleibt blass an ihrem Platz");
            ShotWhileDragging(win, "seiten-2b-platz");
        });
        CheckShown(editor, picture, 1, "eine Stelle nach oben");
        Check(Enumerable.Range(0, 6).All(i => Find<ListBox>(editor, "PageList").ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item
            || (item.RenderTransform is not TranslateTransform t || t.Y == 0) && SeenOpacity(item) == 1), "nach dem Ablegen: alle Seiten an ihrem Platz, keine blass");
        await DragPage(pen, editor, 1, 6, beforeUp: () => ShotWhileDragging(win, "seiten-2a-ziehen"));
        CheckShown(editor, picture, 5, "ans Ende (Liste rollt mit)");
        await WaitFor(() => editor.BackgroundReady);
        await Task.Delay(1500); // Vorschaubilder
        Shot(win, "seiten-2-ans-ende");
        await DragPage(pen, editor, 5, 0);
        CheckShown(editor, picture, 0, "an den Anfang (Liste rollt mit)");
        await DragPage(pen, editor, 0, 2);
        CheckShown(editor, picture, 1, "eine Stelle nach unten");
        // Eine andere Seite (die kleine gepunktete Seite 5) über drei Seiten hinweg
        var small = editor.Note.Pages[4];
        await DragPage(pen, editor, 4, 1);
        CheckShown(editor, small, 1, "drei Stellen nach oben");
        // Mit dem Finger: kurz halten, dann ziehen
        FakePen? finger = null;
        try { finger = new FakePen(win, onlyWhileSending: true, type: System.Windows.Input.TabletDeviceType.Touch); }
        catch (Exception e) { Console.WriteLine("    (kein Testfinger möglich: " + e.Message + ")"); }
        var moves = 5;
        if (finger is not null)
        {

            // Waagerecht, damit die Liste nicht rollt: Wine kennt die Randanzeige beim Rollen nicht (BeginPanningFeedback fehlt).
            var row = Item(editor, 1);
            await HoldAndDrag(finger, row, row, new Point(row.ActualWidth + 300, row.ActualHeight / 2), hold: false, finger: true);
            Check(editor.Note.Pages.IndexOf(small) == 1 && UndoCount(editor) == steps + moves, "Finger ohne Halten: nichts verschoben");
            await DragPage(finger, editor, 1, 3, finger: true);
            CheckShown(editor, small, 2, "Finger: eine Stelle nach unten");
            finger.Dispose();
            moves++;
        }
        Check(UndoCount(editor) == steps + moves, "jedes Ziehen ist ein Rückgängig-Schritt");
        Check(editor.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).OrderBy(x => x.Id).SequenceEqual(start.OrderBy(x => x.Id)),
            "Umsortieren lässt jeden Seiteninhalt unverändert");
        await Task.Delay(1500);
        Shot(win, "seiten-3-umsortiert");

        // Rückgängig Schritt für Schritt; die Anzeige folgt der betroffenen Seite
        for (var i = 0; i < moves; i++)
        {
            pen.Tap(undo);
            await Settle();
            CheckConsistent(editor, $"nach Rückgängig {i + 1}");
        }
        Check(Ids(editor).SequenceEqual(start.Select(s => s.Id)), "Rückgängig für jedes Ziehen stellt die alte Reihenfolge her");

        // Duplizieren mit einem Strich, der beim Tipp noch nicht abgeschlossen ist
        var grid = editor.Note.Pages[3];
        pen.Tap(Item(editor, 3));
        await Settle();
        var points = Enumerable.Range(0, 40).Select(i => new InkPoint(120 + i * 12, 950 + 20 * MathF.Sin(i / 4f), i / 39f)).ToList();
        surface.Begin(InkTool.Pen, [points[0]], default);
        surface.Continue(points.Skip(1), default);
        pen.Tap(duplicate);
        await Settle();
        var copy = editor.Note.Pages[4];
        Check(editor.Note.Pages.Count == 7 && editor.PageIndex == 4 && surface.Page == copy, "Kopie steht direkt dahinter und ist geöffnet");
        Check(grid.Strokes.Length == 2 && grid.Strokes[^1].Points.Length == 40, "offener Strich kam vor dem Duplizieren aufs Original");
        Check(TestNotes.Content(copy) == TestNotes.Content(grid), "Kopie ist vollständig (Striche, Objekte, Muster, Größe)");
        Check(copy.Id != grid.Id && !copy.Strokes.Select(s => s.Id).Intersect(grid.Strokes.Select(s => s.Id)).Any()
            && !copy.Objects.Select(o => o.Id).Intersect(grid.Objects.Select(o => o.Id)).Any(), "Kopie teilt keine Ids");
        CheckConsistent(editor, "nach Duplizieren");
        await WaitFor(() => editor.BackgroundReady);
        await Task.Delay(1500);
        Shot(win, "seiten-4-kopie");

        // Kopie bearbeiten: schreiben, radieren, Objekt verschieben und löschen, Muster ändern
        var gridBefore = TestNotes.Content(grid);
        Wave(surface, 150);
        surface.Begin(InkTool.Eraser, [new(400, 250, .5f)], default);
        surface.Continue([new(400, 1000, .5f)], default);
        surface.FinishInput();
        Select(editor, "ObjectTool");
        surface.SelectObject(copy.Objects[1].Id);
        surface.DeleteSelectedObject();
        Select(editor, "PenTool");
        await Choose(editor, "PaperDots");
        Check(copy.Paper.Kind == PaperKind.Dots && copy.Objects.Length == 1 && copy.Strokes.Length >= 4, "Kopie bearbeitet");
        Check(TestNotes.Content(grid) == gridBefore, "Original bleibt bei Änderungen an der Kopie gleich");

        // Original bearbeiten: Kopie bleibt gleich
        var copyBefore = TestNotes.Content(copy);
        pen.Tap(Item(editor, 3));
        await Settle();
        Check(surface.Page == grid, "Original wieder geöffnet");
        Wave(surface, 450);
        await Choose(editor, "PaperLined");
        Check(TestNotes.Content(copy) == copyBefore, "Kopie bleibt bei Änderungen am Original gleich");
        await Task.Delay(1500);
        Shot(win, "seiten-5-original-und-kopie");

        // Kopie umsortieren, dann alles zurück: Original bleibt, Kopie geht
        await DragPage(pen, editor, 4, 0);
        CheckShown(editor, copy, 0, "Kopie an den Anfang");
        while (editor.Note.Pages.Contains(copy) && UndoCount(editor) > 0)
        {
            pen.Tap(undo);
            await Settle();
            CheckConsistent(editor, "beim Zurücknehmen");
        }
        Check(!editor.Note.Pages.Contains(copy) && editor.Note.Pages.Contains(grid) && surface.Page == grid,
            "Rückgängig des Duplizierens entfernt nur die Kopie und zeigt das Original");
        Check(grid.Strokes.Length == 2, "Original behält den Strich von vor dem Duplizieren");
        // Das Papier ist kein Rückgängig-Schritt (seit 0.8.0): von Hand zurückstellen. Kariert behält dabei seine 4 mm.
        await Choose(editor, "PaperGrid");
        pen.Tap(undo);
        Check(editor.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(start), "ganz zurück: alles wie am Anfang");

        // Erste, letzte und wiederholt duplizieren
        pen.Tap(Item(editor, 0));
        pen.Tap(duplicate);
        pen.Tap(duplicate);
        await Settle();
        Check(editor.PageIndex == 2 && editor.Note.Pages.Take(3).Select(TestNotes.Content).Distinct().Count() == 1, "erste Seite zweimal dupliziert");
        pen.Tap(Item(editor, 7));
        pen.Tap(duplicate);
        await Settle();
        Check(editor.PageIndex == 8 && editor.Note.Pages.Count == 9 && TestNotes.Content(editor.Note.Pages[8]) == TestNotes.Content(editor.Note.Pages[7]),
            "letzte Seite dupliziert");
        pen.Tap(Item(editor, 2));
        Wave(surface, 900); // dritte Seite (zweite Kopie der PDF-Seite) beschreiben
        pen.Tap(Item(editor, 5)); // karierte Seite mit Objekten
        pen.Tap(duplicate);
        await DragPage(pen, editor, 6, 10);
        CheckConsistent(editor, "nach gemischtem Duplizieren");
        var order = editor.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).ToList();
        Check(editor.Note.Pages.Select(p => p.Id).Distinct().Count() == 10, "zehn Seiten mit eigenen Ids");

        // Export aus dem Editor, mit und ohne Muster
        foreach (var withPaper in new[] { true, false })
        {
            var file = Path.Combine(dir, $"seiten-export-{withPaper}.pdf");
            Check(await win.ExportOpenAsync(file, withPaper), $"Export (Muster: {withPaper})");
            var exported = Importer.ImportAsNote(new NoteStore(Path.Combine(dir, "seiten-pruefung")), file);
            Check(exported.Pages.Select(p => (Math.Round(p.Width), Math.Round(p.Height)))
                .SequenceEqual(editor.Note.Pages.Select(p => (Math.Round(p.Width), Math.Round(p.Height)))), "Export hat Reihenfolge und Seitengrößen");
        }

        // Schließen direkt nach dem Duplizieren, neu starten
        pen.Tap(Item(editor, 0));
        pen.Tap(duplicate);
        order.Insert(1, (editor.Note.Pages[1].Id, TestNotes.Content(editor.Note.Pages[1])));
        pen.Dispose();
        win.Close();
        await WaitFor(() => !win.IsVisible);
        var win2 = await Open(root);
        win2.OpenNote(note.Id);
        await Settle();
        var again = win2.Editor!;
        Check(again.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(order), "nach Neustart: Reihenfolge und alle Seiteninhalte erhalten");
        Check(Find<TextBlock>(again, "PageActionsTitle").Text == "Seite 1 von 11", "nach Neustart: Überschrift stimmt");
        await WaitFor(() => again.BackgroundReady);
        await Task.Delay(1500);
        Shot(win2, "seiten-6-nach-neustart");
        win2.Close();
        await WaitFor(() => !win2.IsVisible);

        // Sicherung und Wiederherstellung in einen leeren Ordner
        var backup = Path.Combine(dir, "seiten.randnotiz");
        var store = new NoteStore(root);
        BackupWriter.Write(store, new FolderStore(store), backup);
        var restoredStore = new NoteStore(Path.Combine(dir, "seiten-wiederhergestellt"));
        using (var session = RestoreSession.Open(restoredStore, new FolderStore(restoredStore), backup))
            session.Apply(new Dictionary<Guid, bool>());
        Check(restoredStore.Load(note.Id).Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(order), "Sicherung/Wiederherstellung erhält Reihenfolge und Inhalte");
    }

    /// <summary>Eine Notiz mit einer Seite: Ziehen der Seite ändert nichts, auch keine Datei.</summary>
    private static async Task EdgeButtonsChangeNothing(string dir)
    {
        var root = Path.Combine(dir, "seiten-einzeln");
        var store = new NoteStore(root);
        var note = new Note { Title = "Eine Seite", Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        editor.SetPaper(note.Pages[0], new PaperPattern(PaperKind.Grid, GridSpacingMm: 6));
        editor.AddStroke(note.Pages[0], TestFiles.Line(100, 100, 500, 300));
        store.Save(note);
        string Hashes() => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("werkzeuge.json")).Order()
            .Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
        var before = Hashes();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var view = win.Editor!;
        var pen = new FakePen(win);
        Check(Find<Button>(view, "DuplicatePageButton").IsEnabled, "eine Seite: Duplizieren möglich");
        Check(Find<TextBlock>(view, "PageActionsTitle").Text == "Seite 1 von 1", "Überschrift bei einer Seite");
        Shot(Sidebar(view), "seiten-0-eine-seite");
        await DragPage(pen, view, 0, 1);
        await DragPage(pen, view, 0, 0);
        Check(UndoCount(view) == 0, "einzige Seite ziehen ändert nichts");
        pen.Dispose();
        win.Close();
        await WaitFor(() => !win.IsVisible);
        Check(Hashes() == before, "Öffnen und Ziehen der einzigen Seite ändern keine Datei");
    }

    private static List<Guid> Ids(EditorView editor) => [.. editor.Note.Pages.Select(p => p.Id)];

    /// <summary>Angezeigte Seite, Seitenzahl, Auswahl in der Leiste, Nummern und Überschrift passen zusammen.</summary>
    private static void CheckConsistent(EditorView editor, string what)
    {
        var surface = Find<InkSurface>(editor, "Surface");
        var list = Find<ListBox>(editor, "PageList");
        var items = (IReadOnlyList<PageItem>)list.ItemsSource;
        var pages = editor.Note.Pages;
        Check(surface.Page == pages[editor.PageIndex] && list.SelectedIndex == editor.PageIndex
            && items.Select(i => i.Page).SequenceEqual(pages) && items.Select(i => i.Number).SequenceEqual(Enumerable.Range(1, pages.Count))
            && Find<TextBlock>(editor, "PageActionsTitle").Text == $"Seite {editor.PageIndex + 1} von {pages.Count}", what + ": Anzeige, Leiste und Nummern passen");
    }

    private static void CheckShown(EditorView editor, NotePage page, int index, string button)
    {
        Check(editor.Note.Pages.IndexOf(page) == index && editor.PageIndex == index, $"{button}: Seite steht an Stelle {index + 1} und bleibt geöffnet");
        CheckConsistent(editor, button);
    }

    private static ListBoxItem Item(EditorView editor, int index)
    {
        var list = Find<ListBox>(editor, "PageList");
        list.ScrollIntoView(list.Items[index]);
        list.UpdateLayout();
        return (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
    }

    /// <summary>Seite an der Stelle <paramref name="from"/> kurz halten und in die Lücke <paramref name="gap"/> ziehen (0 = vor die erste,
    /// Anzahl = hinter die letzte). Ist die Ziel-Lücke nicht zu sehen, bleibt der Stift am Rand der Liste, bis sie mitgerollt ist.</summary>
    private static async Task DragPage(FakePen pen, EditorView editor, int from, int gap, bool hold = true, bool finger = false, Action? beforeUp = null)
    {
        var list = Find<ListBox>(editor, "PageList");
        var count = editor.Note.Pages.Count;
        var source = Item(editor, from);
        var a = pen.Position(source, new Point(source.ActualWidth / 2, source.ActualHeight / 2));
        if (!finger) pen.Hover(a);
        pen.Down(a);
        if (!finger) pen.PressMessage(a);
        if (hold) await Task.Delay(900);
        var edge = pen.Position(list, new Point(list.ActualWidth / 2, gap <= from ? 6 : list.ActualHeight - 6));
        Point b = a, current = a;
        for (var tries = 0; tries < 200; tries++)
        {
            var targetIndex = Math.Min(gap, count - 1);
            if (list.ItemContainerGenerator.ContainerFromIndex(targetIndex) is ListBoxItem target && target.IsVisible)
            {
                // Ab 0.19.0 rücken Seiten beim Ziehen nach unten: gezielt wird auf ihren eigentlichen Platz, also in die Lücke.
                var moved = target.RenderTransform is TranslateTransform t ? t.Y : 0;
                var top = target.TransformToAncestor(list).Transform(new Point(0, 0)).Y - moved;
                if (top >= 0 && top + target.ActualHeight <= list.ActualHeight)
                {
                    b = pen.Position(target, new Point(target.ActualWidth / 2, (gap < count ? 12 : target.ActualHeight - 12) - moved));
                    break;
                }
            }
            if (!hold) break; // ohne Halten rollt nichts mit
            pen.Move(edge);
            current = edge;
            await Task.Delay(40);
        }
        const int Steps = 10;
        for (var i = 1; i <= Steps; i++)
        {
            pen.Move(current + (b - current) * i / Steps);
            await Task.Delay(15);
        }
        if (beforeUp is not null)
        {
            await Task.Delay(200); // bis die Einträge Platz gemacht haben (120 ms)
            beforeUp();
        }
        pen.Up(b);
        pen.LeaveRange();
        await Settle();
    }

    private static FrameworkElement Sidebar(EditorView editor) => (FrameworkElement)Find<ListBox>(editor, "PageList").Parent;

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }

    private static async Task Choose(EditorView editor, string name)
    {
        var choice = Find<RadioButton>(editor, name);
        choice.IsChecked = true;
        choice.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Settle();
    }

    private static int UndoCount(EditorView editor)
    {
        var field = typeof(NoteEditor).GetField("_undo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var editorField = typeof(EditorView).GetField("_editor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((System.Collections.ICollection)field.GetValue(editorField.GetValue(editor))!).Count;
    }
}

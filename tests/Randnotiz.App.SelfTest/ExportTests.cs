using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>PDF-Export aus der Übersicht, mit dem nachgebauten Stift bedient. Nur die Dateiauswahl von Windows wird ersetzt.</summary>
internal static class ExportTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "export-data");
        var target = Directory.CreateDirectory(Path.Combine(dir, "export-ziel")).FullName;
        var ids = CreateCollection(root, Path.Combine(dir, "Skript.pdf"));
        var before = Snapshot(root);

        var win = await Open(root);
        using (var pen = new FakePen(win))
        {
            await SelectNotes(win, pen, ids);
            await CommonPdf(win, pen, target);
            await SeparatePdfs(win, pen, target);
            await Problems(win, pen, dir);
            await CancelWhileRunning(win, pen, dir);
            await OneNote(win, pen, target, ids.Single);
        }
        Check(Snapshot(root).SequenceEqual(before), "Export hat keine Notiz und keinen Ordner verändert");
        await LastStroke(win, root, target, ids.Single);
        win.Close();
        await Narrow(root);
    }

    private sealed record Ids(Guid Rich, Guid Single, Guid TwinA, Guid TwinB, Guid Broken);

    private static Ids CreateCollection(string root, string pdf)
    {
        var store = new NoteStore(root);
        Guid Add(string title, params double[] widths)
        {
            var note = new Note { Title = title, Pages = [.. widths.Select(w => new NotePage { Width = w, Height = 500 })] };
            var editor = new NoteEditor(note);
            foreach (var page in note.Pages) editor.AddStroke(page, TestFiles.Line(20, 100, 200, 300));
            store.Save(note);
            return note.Id;
        }
        var broken = Add("Kaputt", 300);
        var twinB = Add("Übung: 1/2", 500, 520);
        var twinA = Add("Übung: 1/2", 400, 420, 440);
        var single = Add("Einzeln", 700);
        var rich = Importer.ImportAsNote(store, pdf);
        var folders = new FolderStore(store);
        folders.MoveNote(twinB, folders.Create("Mathe", null).Id);
        File.WriteAllText(Path.Combine(root, broken.ToString("N"), "note.json"), "kaputt");
        return new(rich.Id, single, twinA, twinB, broken);
    }

    private static async Task SelectNotes(MainWindow win, FakePen pen, Ids ids)
    {
        var library = win.Library!;
        pen.Tap(Find<Button>(library, "SelectButton"));
        await Settle();
        var export = Find<Button>(library, "ExportSelectionButton");
        Check(export.IsVisible && !export.IsEnabled && export.ActualHeight >= 48, "ohne Auswahl ist der Export gesperrt");
        Check(!Tile(win, ids.Broken).IsEnabled, "beschädigte Notiz ist nicht wählbar");
        pen.Tap(Tile(win, ids.TwinA));
        pen.Tap(Tile(win, ids.Rich));
        await Settle();
        Check(win.Editor is null && (string)export.Content == "2 Notizen als PDF", "Antippen wählt, statt zu öffnen");
        Check(AutomationProperties.GetName(Tile(win, ids.Rich)) == "Skript, ausgewählt", "Auswahl ist auch als Text lesbar");
        pen.Tap(Tile(win, ids.Rich));
        await Settle();
        Check((string)export.Content == "1 Notiz als PDF", "zweites Antippen wählt ab");

        // Auswahl gilt über Ordner und Suche hinweg
        Find<TextBox>(library, "SearchBox").Text = "Einz";
        await Settle();
        pen.Tap(Find<Button>(library, "SelectAllButton"));
        await Settle();
        Check((string)export.Content == "2 Notizen als PDF" && Find<TextBlock>(library, "HiddenSelection").Text.Contains("1 hier nicht"), "Auswahl bleibt bei einer Suche erhalten");
        library.ClearSearch();
        Find<RadioButton>(library, "ListChoice").IsChecked = true;
        await Settle();
        Shot(win, "10a-auswahl-liste");
        Find<RadioButton>(library, "GridChoice").IsChecked = true;
        pen.Tap(Find<Button>(library, "SelectAllButton"));
        await Task.Delay(1500);
        Check((string)export.Content == "4 Notizen als PDF", "alle lesbaren Notizen ausgewählt");
        Shot(win, "10b-auswahl");
    }

    private static async Task CommonPdf(MainWindow win, FakePen pen, string target)
    {
        var path = Path.Combine(target, "gemeinsam.pdf");
        win.Export.PickFile = _ => path;
        await StartAndTap(win, pen, "Together");
        await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
        await Settle();
        var dialog = (OrderDialog)Browse(win).Dialogs.Open!;
        Check(dialog.Titles.SequenceEqual(["Übung: 1/2", "Einzeln", "Skript", "Übung: 1/2"]), "Liste zeigt die Notizen in der Reihenfolge der Auswahl");
        // Ab 0.18.0 per Ziehen: kurz halten, auf die obere Hälfte einer Zeile = davor, untere Hälfte der letzten = ans Ende
        Check(ObjectTests.Descendants<Button>(dialog).All(b => b.Name is "CancelButton" or "ConfirmButton"), "keine Verschiebeknöpfe mehr");
        Check(OrderRows(dialog).All(r => r.ActualHeight >= 48), "Zeilen sind groß genug zum Greifen");
        await HoldAndDrag(pen, OrderRows(dialog)[0], OrderRows(dialog)[3], new Point(40, 30), hold: false);
        Check(dialog.Titles.SequenceEqual(["Übung: 1/2", "Einzeln", "Skript", "Übung: 1/2"]), "ohne Halten: Reihenfolge unverändert");
        await HoldAndDrag(pen, OrderRows(dialog)[0], OrderRows(dialog)[2], new Point(40, 8));
        Check(dialog.Titles.SequenceEqual(["Einzeln", "Übung: 1/2", "Skript", "Übung: 1/2"]), "erste Notiz hinter die zweite gezogen");
        await HoldAndDrag(pen, OrderRows(dialog)[2], OrderRows(dialog)[0], new Point(40, 8), beforeUp: () => ShotWhileDragging(win, "10c-reihenfolge"));
        Check(dialog.Titles.SequenceEqual(["Skript", "Einzeln", "Übung: 1/2", "Übung: 1/2"]), "Reihenfolge mit dem Stift geändert");
        var last = OrderRows(dialog)[3];
        await HoldAndDrag(pen, OrderRows(dialog)[0], last, new Point(40, last.ActualHeight - 8));
        Check(dialog.Titles.SequenceEqual(["Einzeln", "Übung: 1/2", "Übung: 1/2", "Skript"]), "ans Ende gezogen");
        await HoldAndDrag(pen, OrderRows(dialog)[3], OrderRows(dialog)[2], new Point(40, 8));
        Check(dialog.Titles.SequenceEqual(["Einzeln", "Übung: 1/2", "Skript", "Übung: 1/2"]), "eine Stelle nach oben gezogen");

        pen.Tap(Find<Button>(dialog, "CancelButton"));
        await Settle();
        Check(Browse(win).Dialogs.Open is null && !File.Exists(path), "Abbrechen in der Liste erstellt nichts");

        await StartAndTap(win, pen, "Together");
        await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
        await Settle();
        var order = (OrderDialog)Browse(win).Dialogs.Open!;
        var end = OrderRows(order)[3];
        await HoldAndDrag(pen, OrderRows(order)[0], end, new Point(40, end.ActualHeight - 8));
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await Message(win, pen, "1 PDF erstellt", "10d-fertig");
        Check(Widths(path).SequenceEqual([700, 793, 800, 400, 400, 500, 520, 400, 420, 440]), "gemeinsame PDF: geänderte Notizreihenfolge, gleiche Seitenreihenfolge: " + string.Join(' ', Widths(path)));
        Check(!Find<WrapPanel>(win.Library!, "SelectBar").IsVisible, "nach Erfolg endet die Auswahl");
    }

    private static async Task SeparatePdfs(MainWindow win, FakePen pen, string target)
    {
        await SelectAll(win, pen);
        win.Export.PickFolder = () => null;
        await StartAndTap(win, pen, "Separately");
        await Settle();
        Check(Directory.GetFiles(target).Length == 1 && Browse(win).Dialogs.Open is null, "Abbrechen der Ordnerwahl erstellt nichts");

        win.Export.PickFolder = () => target;
        File.WriteAllText(Path.Combine(target, "Einzeln.pdf"), "alt");
        await StartAndTap(win, pen, "Separately");
        await WaitFor(() => Browse(win).Dialogs.Open?.FindName("NewNames") is not null);
        await Settle();
        Shot(win, "10e-vorhanden");
        pen.Tap(Part<Button>(win, "CancelButton"));
        await Settle();
        Check(Directory.GetFiles(target).Length == 2, "Abbrechen bei vorhandener Datei erstellt nichts");

        await StartAndTap(win, pen, "Separately");
        await WaitFor(() => Browse(win).Dialogs.Open?.FindName("NewNames") is not null);
        await Settle();
        pen.Tap(Part<Button>(win, "NewNames"));
        await Message(win, pen, "4 PDFs erstellt");
        Check(File.ReadAllText(Path.Combine(target, "Einzeln.pdf")) == "alt", "vorhandene Datei bleibt");
        Check(Names(target).SequenceEqual(new[] { "Einzeln (2).pdf", "Einzeln.pdf", "Skript.pdf", "gemeinsam.pdf", "Übung_ 1_2 (2).pdf", "Übung_ 1_2.pdf" }.Order(StringComparer.Ordinal)), "Dateinamen gültig und eindeutig");
        Check(Widths(Path.Combine(target, "Übung_ 1_2.pdf")).Count + Widths(Path.Combine(target, "Übung_ 1_2 (2).pdf")).Count == 5
            && Widths(Path.Combine(target, "Skript.pdf")).Count == 4, "jede PDF hat die Seiten ihrer Notiz");

        await SelectAll(win, pen);
        await StartAndTap(win, pen, "Separately");
        await WaitFor(() => Browse(win).Dialogs.Open?.FindName("ReplaceFiles") is not null);
        await Settle();
        pen.Tap(Part<Button>(win, "ReplaceFiles"));
        await Message(win, pen, "4 PDFs erstellt");
        Check(Names(target).Count == 6 && Widths(Path.Combine(target, "Einzeln.pdf")).SequenceEqual([700]), "Ersetzen nach Zustimmung");
    }

    private static async Task Problems(MainWindow win, FakePen pen, string dir)
    {
        await SelectAll(win, pen);
        win.Export.PickFile = _ => Path.Combine(dir, "gibt", "es", "nicht.pdf");
        await StartAndTap(win, pen, "Together");
        await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
        await Settle();
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        await Message(win, pen, "Keine PDF erstellt", "10f-fehler");
        Check(Find<WrapPanel>(win.Library!, "SelectBar").IsVisible, "nach einem Fehler bleibt die Auswahl");

        // Teilweise: Ein Ziel ist inzwischen ein Ordner und lässt sich nicht ersetzen.
        var partial = Directory.CreateDirectory(Path.Combine(dir, "export-teil")).FullName;
        Directory.CreateDirectory(Path.Combine(partial, "Skript.pdf"));
        win.Export.PickFolder = () => partial;
        await StartAndTap(win, pen, "Separately");
        await WaitFor(() => Browse(win).Dialogs.Open?.FindName("ReplaceFiles") is not null);
        await Settle();
        pen.Tap(Part<Button>(win, "ReplaceFiles"));
        await Message(win, pen, "3 PDFs erstellt, 1 nicht", "10g-teilweise");
        Check(Directory.GetFiles(partial).Length == 3 && Directory.GetFiles(partial, "*.tmp").Length == 0, "nur erzeugte Dateien gemeldet, kein Rest");
    }

    /// <summary>Abbrechen mitten im Lauf über den sichtbaren Knopf.</summary>
    private static async Task CancelWhileRunning(MainWindow win, FakePen pen, string dir)
    {
        var path = Path.Combine(dir, "abgebrochen.pdf");
        win.Export.PickFile = _ => path;
        await StartAndTap(win, pen, "Together");
        await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
        await Settle();
        // PDFium ist kurz belegt, damit der Export sicher noch läuft.
        var gate = (Lock)typeof(PdfExporter).Assembly.GetType("Randnotiz.Core.Pdfium")!.GetField("Gate")!.GetValue(null)!;
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var holder = new Thread(() => { lock (gate) { held.Set(); release.Wait(); } });
        holder.Start();
        held.Wait();
        pen.Tap(Part<Button>(win, "ConfirmButton"));
        var cancel = (Button)win.FindName("BusyCancelButton");
        await WaitFor(() => cancel.IsVisible);
        await Settle();
        Check(cancel.ActualHeight >= 48, "Abbrechen ist während des Exports da und groß genug");
        Shot(win, "10h-laeuft");
        pen.Tap(cancel);
        await Settle();
        release.Set();
        holder.Join();
        await Message(win, pen, "Export abgebrochen");
        Check(!File.Exists(path), "abgebrochene gemeinsame PDF entsteht nicht");
    }

    private static async Task OneNote(MainWindow win, FakePen pen, string target, Guid id)
    {
        pen.Tap(Find<Button>(win.Library!, "StopSelectingButton"));
        await Settle();
        pen.Tap(Find<Button>(win.Library!, "SelectButton"));
        await Settle();
        pen.Tap(Tile(win, id));
        await Settle();
        string? suggested = null;
        var path = Path.Combine(target, "eine.pdf");
        win.Export.PickFile = name => { suggested = name; return path; };
        pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
        await Message(win, pen, "1 PDF erstellt");
        Check(suggested == "Einzeln.pdf" && Widths(path).SequenceEqual([700]), "eine Notiz geht ohne weitere Frage");
        pen.Tap(Tile(win, id));
        await WaitFor(() => win.Editor is not null);
        Check(win.Editor!.Note.Id == id, "nach dem Export öffnet Antippen wieder");
        await win.CloseEditorAsync();
        await Settle();
    }

    /// <summary>Ein Strich bei aufgesetztem Stift ist nach dem Zurückgehen gespeichert und in der PDF.</summary>
    private static async Task LastStroke(MainWindow win, string root, string target, Guid id)
    {
        win.OpenNote(id);
        var path = Path.Combine(target, "letzter-strich.pdf");
        win.Export.PickFile = _ => path;
        Find<InkSurface>(win.Editor!, "Surface").Begin(InkTool.Pen, [new(400, 400, .9f), new(600, 400, .9f)], default);
        var summary = new NoteStore(root).List().Single(n => n.Id == id);
        var running = win.Export.ExportAsync([summary]);
        await WaitFor(() => win.Editor is null && Browse(win).Dialogs.Open is MessageDialog);
        ((MessageDialog)Browse(win).Dialogs.Open!).Cancel();
        await running;
        using var temp = new TempStore();
        var note = Importer.ImportAsNote(temp.Store, path);
        using var renderer = new BackgroundRenderer(temp.Store);
        var image = renderer.Render(note.Id, note.Pages[0], 4)!;
        Check(TestFiles.At(image, 500 / 700.0, 400 / 500.0).R < 100, "letzter Strich vor dem Export ist enthalten");
    }

    /// <summary>Schmales Fenster wie im Hochformat bei 200 %: Alle Knöpfe bleiben sichtbar.</summary>
    private static async Task Narrow(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 660, Height = 920, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        using (var pen = new FakePen(win))
        {
            pen.Tap(Find<Button>(win.Library!, "SelectButton"));
            await Settle();
            pen.Tap(Find<Button>(win.Library!, "SelectAllButton"));
            await Settle();
            Shot(win, "10i-schmal");
            foreach (var name in new[] { "ExportSelectionButton", "TrashSelectionButton", "SelectAllButton", "StopSelectingButton" })
                Check(FitsInto(win, Find<Button>(win.Library!, name)), name + " ist im schmalen Fenster ganz zu sehen");
            await StartAndTap(win, pen, "Together");
            await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
            await Settle();
            Shot(win, "10j-reihenfolge-schmal");
            foreach (var name in new[] { "CancelButton", "ConfirmButton" })
                Check(FitsInto(win, Part<Button>(win, name)), name + " ist im schmalen Fenster ganz zu sehen");
            pen.Tap(Part<Button>(win, "CancelButton"));
            await Settle();
        }
        win.Close();
    }

    /// <summary>Die Zeilen des Reihenfolge-Dialogs von oben nach unten.</summary>
    private static List<Border> OrderRows(OrderDialog dialog)
        => [.. ObjectTests.Descendants<Border>(dialog).Where(b => b.Parent is StackPanel && b.DataContext is NoteSummary)];

    private static bool FitsInto(MainWindow win, FrameworkElement element)
    {
        var content = (FrameworkElement)win.Content;
        var area = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
        return element.IsVisible && new Rect(content.RenderSize).Contains(area);
    }

    private static async Task SelectAll(MainWindow win, FakePen pen)
    {
        pen.Tap(Find<Button>(win.Library!, "SelectButton"));
        await Settle();
        pen.Tap(Find<Button>(win.Library!, "SelectAllButton"));
        await Settle();
    }

    private static async Task StartAndTap(MainWindow win, FakePen pen, string choice)
    {
        pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
        await WaitFor(() => Browse(win).Dialogs.Open is ActionDialog);
        await Settle();
        if (choice == "Together") Shot(win, "10k-art");
        pen.Tap(Part<Button>(win, choice));
        await Settle();
    }

    private static async Task Message(MainWindow win, FakePen pen, string heading, string? shot = null)
    {
        await WaitFor(() => Browse(win).Dialogs.Open is MessageDialog);
        await Settle();
        var actual = ObjectTests.Descendants<TextBlock>(Browse(win).Dialogs.Open!).First(t => t.FontSize == 20).Text;
        if (shot is not null) Shot(win, shot);
        Check(actual == heading, $"Meldung „{heading}“ (war: {actual})");
        pen.Tap(Part<Button>(win, "CancelButton"));
        await Settle();
    }

    private static Button Tile(MainWindow win, Guid id) => ObjectTests.Descendants<Button>(Find<ItemsControl>(win.Library!, "Notes"))
        .First(b => b.ActualHeight >= 70 && ((NoteSummary)b.DataContext.GetType().GetProperty("Note")!.GetValue(b.DataContext)!).Id == id);

    private static List<int> Widths(string pdf)
    {
        using var temp = new TempStore();
        return [.. Importer.ImportAsNote(temp.Store, pdf).Pages.Select(p => (int)Math.Round(p.Width))];
    }

    private static List<string> Names(string folder) => [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];
    private static BrowseView Browse(MainWindow win) => (BrowseView)((ContentControl)win.FindName("Host")).Content;
    private static T Part<T>(MainWindow win, string name) where T : class => Find<T>(Browse(win).Dialogs.Open ?? throw new Exception("Kein Dialog offen"), name);

    private static List<string> Snapshot(string root) =>
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Order(StringComparer.Ordinal)];

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Bilder und PDF-Seiten auf einem Blatt: Seitenauswahl, Bearbeiten mit dem Stift, Wiederöffnen, Export.</summary>
internal static class ObjectTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "object-data");
        var pdf = Path.Combine(dir, "Skript.pdf");
        var jpg = Path.Combine(dir, "Foto.jpg");
        var id = await EditWithPen(root, dir, pdf, jpg);
        await ReopenAndExport(root, dir, id);
        await CloseWhilePicking(root, pdf, id);
        await ImportSelectedNotePages(Path.Combine(dir, "note-page-data"), pdf, jpg);
    }

    private static async Task<Guid> EditWithPen(string root, string dir, string pdf, string jpg)
    {
        var win = NewWindow(root);
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        Wave(surface, 300);
        var strokes = Page(editor).Strokes;

        // Menü mit beiden Wegen. Ohne Teststift: Er kann kein eigenes Menüfenster bedienen.
        Click(win, "InsertButton");
        Check(Find<Popup>(editor, "InsertMenu").IsOpen, "Menü Einfügen öffnet sich");
        Check((string)Find<Button>(editor, "ImportButton").Content == "Als Notizseiten importieren"
            && (string)Find<Button>(editor, "PlaceButton").Content == "Auf dieser Seite einfügen", "zwei Importwege");
        await Settle();
        Shot((FrameworkElement)Find<Popup>(editor, "InsertMenu").Child, "7a-einfuegen");
        Find<Popup>(editor, "InsertMenu").IsOpen = false;

        using var pen = new FakePen(win);
        await PickPages(win, pen, editor, pdf);
        var page = Page(editor);
        Check(editor.Note.Pages.Count == 1 && page.Objects.Select(o => o.Source.PageIndex).SequenceEqual([0, 2]), "zwei gewählte Seiten sind zwei Objekte, kein neues Blatt");
        Check(surface.Tool == InkTool.Objects && surface.SelectedObjectId == page.Objects[1].Id, "danach ist der Objektmodus aktiv");
        Check(page.Strokes == strokes, "Striche nach dem Einfügen unverändert");

        await win.PlaceOnOpenAsync(jpg);
        Check(page.Objects.Length == 3 && win.Picker is null, "Grafik kommt ohne Seitenauswahl auf das Blatt");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        Check(page.Objects.Length == 2, "Einfügen ist rückgängig zu machen");
        await Settle();

        MoveAndResize(pen, editor, surface);
        Check(page.Strokes == strokes, "Striche nach Verschieben, Skalieren und Löschen unverändert");
        WriteOnObject(pen, editor, surface);
        await win.PlaceOnOpenAsync(jpg);
        await SelectStacked(pen, editor, surface);

        await WaitFor(() => Find<TextBlock>(editor, "Status").Text == "Gespeichert");
        await Task.Delay(1500); // Bilder und Seitenvorschau
        Shot(win, "7d-objekte");
        // Zum Schluss ein Strich quer über die Objekte, für den Export
        Select(editor, "PenTool");
        Wave(surface, 250);
        Check(await win.CloseEditorAsync(), "Notiz mit Objekten geschlossen");
        win.Close();
        return editor.Note.Id;
    }

    /// <summary>Erst alle, dann keine, dann Seite 1 und 3 mit dem Stift wählen.</summary>
    private static async Task PickPages(MainWindow win, FakePen pen, EditorView editor, string pdf)
    {
        var canceled = win.PlaceOnOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        await Settle();
        pen.Tap(Find<Button>(win.Picker!, "CancelButton"));
        await canceled;
        Check(win.Picker is null && Page(editor).Objects.IsEmpty, "Abbrechen fügt nichts ein");

        var placing = win.PlaceOnOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        var picker = win.Picker!;
        await WaitFor(() => picker.Items.All(i => i.Preview is not null));
        await Settle();
        Check(!Find<Button>(picker, "ConfirmButton").IsEnabled, "ohne Auswahl kein Einfügen");
        pen.Tap(Find<Button>(picker, "ToggleAllButton"));
        Check(picker.Items.All(i => i.IsSelected), "ein Tipp wählt alle Seiten");
        pen.Tap(Find<Button>(picker, "ToggleAllButton"));
        Check(picker.Items.All(i => !i.IsSelected), "ein Tipp hebt die Auswahl auf");
        var tiles = Descendants<ToggleButton>(picker).ToList();
        Check(tiles.Count == 4 && tiles.All(t => t.ActualHeight > 200), "vier große Kacheln");
        pen.Tap(tiles[2]);
        pen.Tap(tiles[0]);
        await Settle();
        Shot(win, "7b-seitenauswahl");
        pen.Tap(Find<Button>(picker, "ConfirmButton"));
        await placing;
        await Settle();
    }

    private static void MoveAndResize(FakePen pen, EditorView editor, InkSurface surface)
    {
        var page = Page(editor);
        var (first, second) = (page.Objects[0], page.Objects[1]);
        var undo = Find<Button>(editor, "UndoButton");

        pen.Tap(surface, Center(first.Bounds));
        Check(surface.SelectedObjectId == first.Id && page.Objects[0] == first, "ein Tipp wählt ein Objekt aus und verschiebt es nicht");

        Drag(pen, surface, Center(first.Bounds), new Vector(60, 90));
        var moved = page.Objects[0].Bounds;
        Check(Near(moved.X, first.Bounds.X + 60) && Near(moved.Y, first.Bounds.Y + 90) && Near(moved.Width, first.Bounds.Width), "Stift verschiebt das Objekt");
        Check(page.Objects[1] == second, "das andere Objekt bleibt beim Verschieben liegen");
        pen.Tap(undo);
        Check(page.Objects[0] == first, "Verschieben rückgängig");

        Drag(pen, surface, new Point(first.Bounds.Right, first.Bounds.Bottom), new Vector(-80, -110));
        var resized = page.Objects[0].Bounds;
        Check(resized.Width < first.Bounds.Width - 40 && Near(resized.X, first.Bounds.X) && Near(resized.Y, first.Bounds.Y), "Eckgriff skaliert");
        Check(Near(resized.Width / resized.Height, first.Bounds.Width / first.Bounds.Height, .01), "Seitenverhältnis bleibt");
        Check(page.Objects[1] == second, "das andere Objekt bleibt beim Skalieren liegen");
        pen.Tap(undo);
        Check(page.Objects[0] == first, "Skalieren rückgängig");

        pen.Tap(surface, new Point(page.Width - 3, page.Height - 3));
        Check(surface.SelectedObjectId is null, "Tipp neben die Objekte hebt die Auswahl auf");
        Check(!Find<Button>(editor, "DeleteObjectButton").IsEnabled, "ohne Auswahl kein Löschen");
        pen.Tap(surface, Center(second.Bounds));
        pen.Tap(Find<Button>(editor, "DeleteObjectButton"));
        Check(page.Objects.Length == 1 && page.Objects[0] == first, "Löschen entfernt nur das gewählte Objekt");
        pen.Tap(undo);
        Check(page.Objects.SequenceEqual([first, second]), "Löschen rückgängig");
    }

    private static void WriteOnObject(FakePen pen, EditorView editor, InkSurface surface)
    {
        var page = Page(editor);
        var objects = page.Objects;
        var count = page.Strokes.Length;
        pen.Tap(Find<RadioButton>(editor, "PenTool"));
        Check(surface.SelectedObjectId is null && !Find<Border>(editor, "ObjectBar").IsVisible, "Stift beendet den Objektmodus");
        surface.UpdateLayout();
        Drag(pen, surface, Center(objects[0].Bounds), new Vector(40, 20));
        Check(page.Strokes.Length == count + 1 && page.Objects == objects, "Schreiben auf einem Objekt bewegt es nicht");
        pen.Tap(Find<RadioButton>(editor, "ObjectTool"));
        surface.UpdateLayout();
    }

    /// <summary>Liegt ein Objekt unter einem anderen, erreicht es ein zweiter Tipp.</summary>
    private static async Task SelectStacked(FakePen pen, EditorView editor, InkSurface surface)
    {
        await Settle();
        var page = Page(editor);
        var top = page.Objects[^1];
        // Das oberste Objekt ist gewählt; seine Mitte auf die Mitte des ersten ziehen.
        Drag(pen, surface, Center(top.Bounds), Center(page.Objects[0].Bounds) - Center(top.Bounds));
        var spot = Center(page.Objects[0].Bounds);
        var below = page.Objects.Take(page.Objects.Length - 1).Where(o => o.Bounds.Contains(spot.X, spot.Y)).ToList();
        Check(below.Count >= 1 && page.Objects[^1].Bounds.Contains(spot.X, spot.Y), "Objekte liegen übereinander");
        pen.Tap(surface, spot);
        Check(surface.SelectedObjectId == below[^1].Id, "zweiter Tipp wählt das Objekt darunter");
        pen.Tap(surface, spot);
        Check(surface.SelectedObjectId != below[^1].Id, "weiterer Tipp wechselt weiter");
    }

    private static async Task ReopenAndExport(string root, string dir, Guid id)
    {
        var expected = new NoteStore(root).Load(id).Pages[0];
        var store = new NoteStore(root);
        var win = NewWindow(root);
        win.OpenNote(id);
        var editor = win.Editor!;
        await WaitFor(() => editor.BackgroundReady);
        await Settle();
        Check(Page(editor).Objects.Length == 3 && Page(editor).Objects.SequenceEqual(expected.Objects), "Objekte nach dem Wiederöffnen an gleicher Stelle");
        Check(Page(editor).Strokes.Length == 3, "Striche nach dem Wiederöffnen da");
        Check(Find<InkSurface>(editor, "Surface").Tool == InkTool.Pen, "nach dem Öffnen ist der Stift gewählt");
        Shot(win, "7e-wieder-geoeffnet");

        var file = Path.Combine(dir, "objekte.pdf");
        Check(await win.ExportOpenAsync(file), "Export mit Objekten");
        var exported = Importer.ImportAsNote(store, file);
        using (var renderer = new BackgroundRenderer(store))
        {
            var onPage = PageThumbnail.Render(renderer, id, Page(editor), 500);
            var inExport = PageThumbnail.Render(renderer, exported.Id, exported.Pages[0], 500);
            var different = 0;
            for (var y = 0; y < onPage.Height; y++)
                for (var x = 0; x < 500; x++)
                {
                    double u = (x + .5) / 500, v = (y + .5) / onPage.Height;
                    if (!TestFiles.Near(TestFiles.At(onPage, u, v), TestFiles.At(inExport, u, v))) different++;
                }
            Check(different < 500 * onPage.Height * .02, $"Export sieht aus wie das Blatt ({different} abweichende Pixel)");
        }
        await win.CloseEditorAsync();
        win.Close();
    }

    private static async Task CloseWhilePicking(string root, string pdf, Guid id)
    {
        var win = NewWindow(root);
        win.OpenNote(id);
        await Settle();
        var placing = win.PlaceOnOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        win.Close();
        await placing;
        await WaitFor(() => !win.IsVisible);
        Check(new NoteStore(root).Load(id).Pages[0].Objects.Length == 3, "Schließen während der Seitenauswahl ändert nichts");
    }

    /// <summary>Auch „Als Notizseiten importieren“ fragt nach den Seiten; die Übersicht übernimmt weiter alle.</summary>
    private static async Task ImportSelectedNotePages(string root, string pdf, string jpg)
    {
        var win = NewWindow(root);
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var first = Page(editor);
        using (var pen = new FakePen(win))
        {
            var canceled = win.ImportIntoOpenAsync(pdf);
            await WaitFor(() => win.Picker is not null);
            await Settle();
            pen.Tap(Find<Button>(win.Picker!, "CancelButton"));
            await canceled;
            Check(editor.Note.Pages.Count == 1, "Notizseiten: Abbrechen fügt nichts ein");

            var importing = win.ImportIntoOpenAsync(pdf);
            await WaitFor(() => win.Picker is not null);
            await Settle();
            var tiles = Descendants<ToggleButton>(win.Picker!).ToList();
            pen.Tap(tiles[3]);
            pen.Tap(tiles[1]);
            pen.Tap(Find<Button>(win.Picker!, "ConfirmButton"));
            await importing;
        }
        Check(editor.Note.Pages[0] == first && editor.Note.Pages.Skip(1).Select(p => p.Background!.PageIndex).SequenceEqual([1, 3]), "nur die gewählten Seiten werden Notizseiten");
        Check(editor.PageIndex == 1 && editor.Note.Pages.All(p => p.Objects.IsEmpty), "Notizseiten sind keine Objekte");
        await win.ImportIntoOpenAsync(jpg);
        Check(win.Picker is null && editor.Note.Pages.Count == 4, "Grafik als Notizseite ohne Seitenauswahl");
        var id = editor.Note.Id;
        await win.CloseEditorAsync();
        win.OpenNote(id);
        Check(win.Editor!.Note.Pages.Count == 4, "Notizseiten nach dem Wiederöffnen da");
        await win.CloseEditorAsync();
        await win.ImportAsNoteAsync(pdf);
        Check(win.Picker is null && win.Editor!.Note.Pages.Count == 4, "Import aus der Übersicht übernimmt weiter alle Seiten");
        await win.CloseEditorAsync();
        win.Close();
    }

    private static MainWindow NewWindow(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        return win;
    }

    private static void Drag(FakePen pen, InkSurface surface, Point from, Vector distance)
    {
        var start = pen.Position(surface, from);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var i = 1; i <= 10; i++) pen.Move(pen.Position(surface, from + distance * i / 10));
        pen.Up(pen.Position(surface, from + distance));
    }

    private static Point Center(ObjectBounds b) => new(b.X + b.Width / 2, b.Y + b.Height / 2);

    /// <summary>Der Teststift kennt nur ganze Bildpunkte, daher ein kleiner Spielraum.</summary>
    private static bool Near(double a, double b, double tolerance = 4) => Math.Abs(a - b) <= tolerance;

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }
}

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using SkiaSharp;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Lasso, Verschieben, Kopieren und Einfügen von Handschrift (ab 0.9.0). Lasso, Ziehen und die Knöpfe
/// „Auswählen“, „Kopieren“, „Einfügen“, „Rückgängig“ bedient der nachgebaute Stift; Striche mit wechselndem Druck
/// gehen wie in den anderen Tests direkt an die Schreibfläche. Alles simuliert (Wine), kein Surface-Nachweis.</summary>
internal static class LassoUiTests
{
    private static readonly Color AccentFrame = Color.FromRgb(0x00, 0x5F, 0xB8); // Windows-Blau ab 0.21.0

    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "lasso");
        var photo = Path.Combine(dir, "lasso-foto.png");
        var pdf = Path.Combine(dir, "lasso-skript.pdf");
        File.WriteAllBytes(photo, TestFiles.Image(400, 300, SKEncodedImageFormat.Png));
        File.WriteAllBytes(pdf, TestFiles.Pdf());

        await SelectingWithoutEditingChangesNothing(dir);
        var win = await Open(root);
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var page = Page(editor);

        // Vier Werkzeuge mit wechselndem Druck, dazu ein angeschnittener und ein entfernter Strich
        var group = new List<InkStroke>();
        foreach (var (tool, y) in new[] { ("PenTool", 160f), ("PencilTool", 220f), ("FountainTool", 280f), ("HighlighterTool", 340f) })
        {
            Select(editor, tool);
            Write(surface, 120, y, 300, true);
            group.Add(page.Strokes[^1]);
        }
        Select(editor, "PenTool");
        Write(surface, 250, 420, 300, false);  // ragt rechts aus dem Lasso
        var cut = page.Strokes[^1];
        Write(surface, 500, 700, 200, false);  // weit weg
        var far = page.Strokes[^1];
        Check(group.Select(s => s.Kind).SequenceEqual(Enum.GetValues<InkKind>()), "vier Schreibwerkzeuge geschrieben");
        Check(group.Take(3).All(s => s.Points.Select(p => p.Pressure).Distinct().Count() > 5), "wechselnder Druck in den Strichen");
        await Settle();

        var pen = new FakePen(win);
        var selectButton = Find<RadioButton>(editor, "SelectTool");
        Check(selectButton.ActualHeight >= 48 && selectButton.ActualWidth >= 48, "„Auswählen“ ist groß genug");
        var toolbar = (Panel)VisualTreeHelper.GetParent(selectButton);
        Console.WriteLine($"    Leiste {toolbar.ActualWidth:0}: " + string.Join(" ", toolbar.Children.Cast<FrameworkElement>().Select(e => $"{e.Name}={e.ActualWidth:0}")));
        Check(Find<Button>(editor, "InsertButton").TranslatePoint(new Point(0, 0), Find<Button>(editor, "PaperButton")).Y == 0, "„Einfügen“ steht in der Titelzeile neben „Papier“");
        Check(Find<Button>(editor, "UndoButton").TranslatePoint(new Point(0, 0), Find<RadioButton>(editor, "PenTool")).Y == 0,
            "Werkzeugleiste bleibt bei 1440 px in einer Zeile");
        pen.Tap(selectButton);
        Check(surface.Tool == InkTool.Select, "ein Stifttipp wählt „Auswählen“");
        var bar = Find<Border>(editor, "SelectionBar");
        var copy = Find<Button>(editor, "CopyButton");
        var paste = Find<Button>(editor, "PasteButton");
        await Settle();
        Check(bar.IsVisible && !copy.IsEnabled && !paste.IsEnabled, "Leiste sichtbar, Kopieren und Einfügen noch gesperrt");
        Check(copy.ActualHeight >= 48 && paste.ActualHeight >= 48 && copy.ActualWidth >= 100 && paste.ActualWidth >= 100,
            $"Kopieren/Einfügen groß genug ({copy.ActualWidth:0} × {copy.ActualHeight:0}, {paste.ActualWidth:0} × {paste.ActualHeight:0})");
        Shot(win, "lasso-1-leiste");

        // Leeres Lasso
        var count = page.Strokes.Length;
        Lasso(pen, surface, Rect(600, 150, 750, 300));
        Check(surface.SelectedStrokes.Count == 0 && surface.SelectionFrame is null && !copy.IsEnabled, "leeres Lasso wählt nichts");
        Check(page.Strokes.Length == count, "Lasso erzeugt keinen Strich");

        // Lasso um die vier Striche; der angeschnittene ragt hinaus
        var lassoPath = Rect(80, 110, 460, 450);
        LassoStart(pen, surface, lassoPath);
        await Settle();
        Shot(win, "lasso-2-lasso-linie");
        Check(AnyNear(surface, Enumerable.Range(0, 12).Select(i => new Point(150 + i, 110)), AccentFrame), "Lasso-Linie ist zu sehen");
        LassoEnd(pen, surface, lassoPath);
        Check(surface.SelectedStrokes.Select(s => s.Id).SequenceEqual(group.Select(s => s.Id)), "genau die vier umschlossenen Striche gewählt");
        Check(page.Strokes.Length == count && page.Strokes.Contains(cut) && page.Strokes.Contains(far), "keine neuen Striche, Lasso nicht im Inhalt");
        Check(copy.IsEnabled && !paste.IsEnabled, "Kopieren jetzt möglich");
        await Settle();
        Shot(win, "lasso-3-auswahl");
        var frame = surface.SelectionFrame!.Value;
        Check(AnyNear(surface, Enumerable.Range(0, 12).Select(i => new Point(frame.Left + 1, frame.Top + 40 + i)), AccentFrame), "Rahmen ist zu sehen");
        Check(!AnyNear(surface, Enumerable.Range(0, 12).Select(i => new Point(150 + i, 110)), AccentFrame), "Lasso-Linie ist danach weg");
        var undoSteps = UndoCount(editor);

        // Vergrößern, Ausschnitt verschieben, dann die Gruppe ziehen
        for (var i = 0; i < 4; i++) Invoke(Menu(editor, "MoreMenu")[0]); // Vergrößern
        await Settle();
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        scroller.ScrollToVerticalOffset(120);
        scroller.ScrollToHorizontalOffset(60);
        await Settle();
        var zoom = ((ScaleTransform)surface.LayoutTransform).ScaleX;
        Check(zoom > 1.2, $"vergrößert ({zoom:0.00})");
        var before = page.Strokes;
        var grab = new Point(200, 250);
        var screenDelta = new Vector(140, 90);
        Drag(pen, surface, grab, pen.Position(surface, grab) + screenDelta);
        var moved = page.Strokes.Where(s => group.Any(g => g.Id == s.Id)).ToList();
        var (dx, dy) = (moved[0].Points[0].X - group[0].Points[0].X, moved[0].Points[0].Y - group[0].Points[0].Y);
        Check(Math.Abs(dx - screenDelta.X / zoom) < 2 && Math.Abs(dy - screenDelta.Y / zoom) < 2,
            $"Gruppe folgt dem Stift im Maßstab ({dx:0.0}, {dy:0.0} statt {screenDelta.X / zoom:0.0}, {screenDelta.Y / zoom:0.0})");
        for (var i = 0; i < group.Count; i++) Check(SameExceptOffset(group[i], moved[i], dx, dy), $"{group[i].Kind}: Farbe, Deckkraft, Breite, Druck, Form und Lage zueinander gleich");
        Check(page.Strokes.Contains(cut) && page.Strokes.Contains(far) && page.Strokes.Length == count, "nicht gewählte Striche bleiben unverändert");
        Check(UndoCount(editor) == undoSteps + 1, "Verschieben ist genau ein Rückgängig-Schritt");
        Check(surface.SelectedStrokes.Count == 4, "Auswahl bleibt nach dem Verschieben bestehen");
        await Settle();
        Shot(win, "lasso-4-verschoben-zoom");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        Check(page.Strokes.SequenceEqual(before.Select(s => group.FirstOrDefault(g => g.Id == s.Id) ?? s)), "Rückgängig stellt die ursprünglichen Striche wieder her");
        Check(page.Strokes.Where(s => group.Contains(s)).Count() == 4, "dieselben Strichobjekte wie vorher (keine Rundung)");

        // Am Rand anhalten
        Invoke(Menu(editor, "MoreMenu")[2]); // ganze Seite
        await Settle();
        Lasso(pen, surface, lassoPath);
        Drag(pen, surface, new Point(200, 250), pen.Position(surface, new Point(200, 250)) + new Vector(-2000, -2000));
        var bounds = InkSelection.Bounds(surface.SelectedStrokes)!.Value;
        Check(bounds.X >= -0.01 && bounds.Y >= -0.01 && bounds.X < 1 && bounds.Y < 1, $"Gruppe hält am linken und oberen Rand an ({bounds.X:0.00}, {bounds.Y:0.00})");
        Drag(pen, surface, new Point(bounds.X + 40, bounds.Y + 40), pen.Position(surface, new Point(bounds.X + 40, bounds.Y + 40)) + new Vector(3000, 3000));
        bounds = InkSelection.Bounds(surface.SelectedStrokes)!.Value;
        Check(Math.Abs(bounds.Right - page.Width) < 1 && Math.Abs(bounds.Bottom - page.Height) < 1, "Gruppe hält am rechten und unteren Rand an");
        await Settle();
        Shot(win, "lasso-5-rand");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        pen.Tap(Find<Button>(editor, "UndoButton"));
        Check(group.All(page.Strokes.Contains), "zweimal Rückgängig: Ausgangslage");

        // Daneben tippen hebt die Auswahl auf, ohne Strich
        Lasso(pen, surface, lassoPath);
        pen.Tap(surface, new Point(600, 900));
        Check(surface.SelectedStrokes.Count == 0 && page.Strokes.Length == count, "Tipp daneben hebt die Auswahl auf, kein Strich");
        Lasso(pen, surface, lassoPath);
        pen.Tap(Find<RadioButton>(editor, "PenTool"));
        Check(surface.SelectionFrame is null, "Werkzeugwechsel hebt die Auswahl auf");
        pen.Tap(selectButton);

        // Kopieren und auf derselben Seite einfügen
        Lasso(pen, surface, lassoPath);
        pen.Tap(copy);
        Check(paste.IsEnabled, "nach dem Kopieren ist Einfügen möglich");
        pen.Tap(paste);
        var pasted = surface.SelectedStrokes;
        Check(page.Strokes.Length == count + 4 && pasted.Count == 4 && pasted.All(p => group.All(g => g.Id != p.Id)), "Kopie eingefügt, eigene Striche, ausgewählt");
        var pastedBounds = InkSelection.Bounds(pasted)!.Value;
        var visible = VisibleCenter(editor, surface);
        Check(Math.Abs(pastedBounds.X + pastedBounds.Width / 2 - visible.X) < 2 && Math.Abs(pastedBounds.Y + pastedBounds.Height / 2 - visible.Y) < 2,
            "Kopie liegt mittig im sichtbaren Blattbereich");
        var pdx = pasted[0].Points[0].X - group[0].Points[0].X;
        var pdy = pasted[0].Points[0].Y - group[0].Points[0].Y;
        Check(group.Zip(pasted).All(x => SameExceptOffset(x.First, x.Second, pdx, pdy)), "Kopie hat alle Eigenschaften und die Anordnung des Originals");
        await Settle();
        Shot(win, "lasso-6-eingefuegt");
        // Direkt verschieben, ohne dass ein Strich entsteht
        var c = new Point(pastedBounds.X + pastedBounds.Width / 2, pastedBounds.Y + pastedBounds.Height / 2);
        Drag(pen, surface, c, pen.Position(surface, c) + new Vector(0, 150));
        Check(page.Strokes.Length == count + 4 && group.All(page.Strokes.Contains), "eingefügte Kopie direkt verschoben, kein neuer Strich, Original unverändert");
        // Kopie radieren: Original bleibt
        var copyPen = surface.SelectedStrokes.First(s => s.Kind == InkKind.Pen);
        surface.Begin(InkTool.Eraser, [new(copyPen.Points[15].X, copyPen.Points[15].Y - 40, .5f)], default);
        surface.Continue([new(copyPen.Points[15].X, copyPen.Points[15].Y + 40, .5f)], default);
        surface.FinishInput();
        Check(!page.Strokes.Contains(copyPen) && group.All(page.Strokes.Contains), "Kopie einzeln radiert, Original unverändert");
        Check(surface.SelectedStrokes.Count == 3, "radierter Strich fällt aus der Auswahl");
        pen.Tap(Find<Button>(editor, "UndoButton")); // Radieren
        pen.Tap(Find<Button>(editor, "UndoButton")); // Verschieben
        pen.Tap(Find<Button>(editor, "UndoButton")); // Einfügen als Ganzes
        Check(page.Strokes.Length == count && group.All(page.Strokes.Contains), "Rückgängig nimmt Radieren, Verschieben und das ganze Einfügen zurück");

        // Wiederholtes Einfügen
        pen.Tap(paste);
        pen.Tap(paste);
        Check(page.Strokes.Length == count + 8 && page.Strokes.Select(s => s.Id).Distinct().Count() == count + 8, "zweimal eingefügt, alle Striche eigenständig");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        Check(page.Strokes.Length == count + 4, "ein Rückgängig nimmt nur das letzte Einfügen zurück");

        // Andere Seite derselben Notiz
        Invoke(Menu(editor, "InsertMenu")[0]); // Leere Seite
        await Settle();
        Check(editor.PageIndex == 1 && Page(editor).Strokes.IsEmpty, "zweite Seite angelegt");
        pen.Tap(selectButton);
        pen.Tap(paste);
        Check(Page(editor).Strokes.Length == 4, "Kopie übersteht den Seitenwechsel");
        pen.Tap(Find<Button>(editor, "UndoButton"));
        Check(Page(editor).Strokes.IsEmpty && editor.PageIndex == 1, "Rückgängig am Ziel");

        // Seite mit Bild, Papiermuster und Handschrift auf dem Bild: Lasso nimmt nur Handschrift
        Invoke(Find<RadioButton>(editor, "PaperGrid"));
        await win.PlaceOnOpenAsync(photo);
        await Settle();
        var mixed = Page(editor);
        var objects = mixed.Objects;
        var placed = objects[^1].Bounds;
        Select(editor, "PenTool");
        Write(surface, (float)placed.X + 30, (float)placed.Y + 60, (float)placed.Width - 60, true);
        var onPhoto = mixed.Strokes[^1];
        pen.Tap(selectButton);
        var mixedCount = mixed.Strokes.Length;
        Lasso(pen, surface, Rect(placed.X - 20, placed.Y - 20, placed.Right + 20, placed.Bottom + 20));
        Check(surface.SelectedStrokes.Count == 1 && surface.SelectedStrokes[0] == onPhoto, "Lasso um Bild und Schrift wählt nur die Schrift");
        Drag(pen, surface, new Point(placed.X + 60, placed.Y + 60), pen.Position(surface, new Point(placed.X + 60, placed.Y + 60)) + new Vector(0, 200));
        Check(mixed.Objects == objects && mixed.Paper.Kind == PaperKind.Grid && mixed.Strokes.Length == mixedCount, "Bild und Papiermuster unverändert");
        await Settle();
        Shot(win, "lasso-7-bild-papier");

        // Importierte PDF-Seiten: A4 und eine kleine Seite (300 × 300 pt)
        var importing = win.ImportIntoOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        win.Picker!.Items[0].IsSelected = true;
        win.Picker!.Items[3].IsSelected = true;
        await Settle();
        ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(win.Picker, "ConfirmButton"))).Invoke();
        await importing;
        await WaitFor(() => editor.BackgroundReady);
        var pdfIndex = editor.PageIndex;
        pen.Tap(selectButton);
        pen.Tap(paste);
        var onPdf = Page(editor);
        Check(onPdf.Background is { Kind: BackgroundKind.Pdf } && onPdf.Strokes.Length == 4, "Kopie auf importierter PDF-Seite eingefügt");
        Lasso(pen, surface, Rect(3, 3, onPdf.Width - 3, onPdf.Height - 3));
        Check(surface.SelectedStrokes.Count == 4, "Lasso auf der PDF-Seite wählt die Handschrift, nicht die Vorlage");
        await Settle();
        Shot(win, "lasso-8-pdf-seite");

        // Größere Auswahl kopieren und auf der kleinen Seite einfügen: verkleinert eingefügt, Hinweis (ab 0.15.0)
        editor.ShowPage(0);
        await Settle();
        Lasso(pen, surface, Rect(60, 100, 740, 760));
        Check(surface.SelectedStrokes.Count >= 6, $"große Auswahl ({surface.SelectedStrokes.Count} Striche)");
        pen.Tap(copy);
        editor.ShowPage(pdfIndex + 1);
        await Settle();
        var small = Page(editor);
        Check(small.Background is { Kind: BackgroundKind.Pdf } && small.Width < 450, $"kleine PDF-Seite ({small.Width:0} × {small.Height:0})");
        pen.Tap(paste);
        var shrunk = InkSelection.Bounds(small.Strokes);
        Check(small.Strokes.Length >= 6 && shrunk is { } k && k.X >= -0.01 && k.Y >= -0.01 && k.Right <= small.Width + 0.01 && k.Bottom <= small.Height + 0.01
              && surface.SelectedStrokes.Count == small.Strokes.Length && Find<TextBlock>(editor, "SelectionHint").Text.Contains("verkleinert eingefügt"),
            "zu große Kopie wird verkleinert ganz auf der Seite eingefügt und gewählt, Hinweis erscheint");
        await Settle();
        Shot(win, "lasso-9-zu-gross");
        editor.Undo();
        await Settle();
        Check(small.Strokes.IsEmpty, "Rückgängig entfernt die verkleinerte Kopie");
        // Die vier Striche passen dagegen auf die kleine Seite, ganz auf dem Blatt
        editor.ShowPage(0);
        await Settle();
        Lasso(pen, surface, lassoPath);
        pen.Tap(copy);
        editor.ShowPage(pdfIndex + 1);
        await Settle();
        pen.Tap(paste);
        var fitted = InkSelection.Bounds(small.Strokes);
        Check(small.Strokes.Length == 4 && fitted is { } f && f.X >= -0.01 && f.Y >= -0.01 && f.Right <= small.Width + 0.01 && f.Bottom <= small.Height + 0.01,
            "kleinere Kopie liegt ganz auf der kleinen Seite");

        // Textmarker: Kopie über das Original legen bleibt gleich hell
        editor.ShowPage(0);
        await Settle();
        pen.Tap(selectButton);
        var marker = Page(editor).Strokes.First(s => s.Kind == InkKind.Highlighter);
        var mark = marker.Points[3];
        var single = Pixel(surface, mark.X, mark.Y);
        var markerOnly = new Rect(marker.Points[0].X - 20, marker.Points[0].Y - 20, marker.Points[^1].X - marker.Points[0].X + 40, 40);
        Lasso(pen, surface, Rect(markerOnly.Left, markerOnly.Top, markerOnly.Right, markerOnly.Bottom));
        Check(surface.SelectedStrokes.SequenceEqual([marker]), "nur der Textmarker gewählt");
        Drag(pen, surface, new Point(mark.X, mark.Y), pen.Position(surface, new Point(mark.X + 40, mark.Y)));
        pen.Tap(Find<RadioButton>(editor, "PenTool")); // Rahmen weg, damit nur die Farbe zählt
        var overlap = Pixel(surface, mark.X + 45, mark.Y);
        Check(Near(single, overlap, 6), $"verschobener Textmarker über dem alten Platz: nicht dunkler ({single} / {overlap})");
        await Settle();
        Shot(win, "lasso-10-textmarker");

        // Notiz wechseln: in einer anderen Notiz einfügen
        var firstId = editor.Note.Id;
        await win.CloseEditorAsync();
        win.CreateNote();
        await Settle();
        var other = win.Editor!;
        var otherSurface = Find<InkSurface>(other, "Surface");
        pen.Tap(Find<RadioButton>(other, "SelectTool"));
        Check(Find<Button>(other, "PasteButton").IsEnabled, "Kopie übersteht den Notizwechsel");
        pen.Tap(Find<Button>(other, "PasteButton"));
        Check(Page(other).Strokes.Length == 4 && group.Zip(Page(other).Strokes).All(x => x.First.Kind == x.Second.Kind && x.First.Argb == x.Second.Argb),
            "Kopie in der anderen Notiz eingefügt");
        var expected = Page(other).Strokes.Select(Describe).ToList();
        pen.Tap(Find<Button>(other, "UndoButton"));
        Check(Page(other).Strokes.IsEmpty, "Rückgängig in der anderen Notiz");
        pen.Tap(Find<Button>(other, "PasteButton"));
        var secondId = other.Note.Id;
        var secondStrokes = Page(other).Strokes.Select(Describe).ToList();
        Check(otherSurface.SelectedStrokes.Count == 4, "eingefügte Kopie ausgewählt");
        await Settle();
        Shot(win, "lasso-11-andere-notiz");
        await win.CloseEditorAsync();
        var firstStrokes = new NoteStore(root).Load(firstId).Pages.Select(p => p.Strokes.Select(Describe).ToList()).ToList();
        pen.Dispose();
        win.Close();

        // Neustart: alles wie gespeichert, keine Auswahlanzeige im Inhalt, keine Kopie mehr
        var again = await Open(root);
        var store = new NoteStore(root);
        Check(store.Load(secondId).Pages[0].Strokes.Select(Describe).SequenceEqual(secondStrokes), "Neustart: eingefügte Striche unverändert");
        Check(store.Load(firstId).Pages.Select(p => p.Strokes.Select(Describe).ToList()).Zip(firstStrokes).All(x => x.First.SequenceEqual(x.Second)),
            "Neustart: verschobene und eingefügte Striche der ersten Notiz unverändert");
        again.OpenNote(secondId);
        await Settle();
        using (var pen2 = new FakePen(again))
        {
            pen2.Tap(Find<RadioButton>(again.Editor!, "SelectTool"));
            Check(!Find<Button>(again.Editor!, "PasteButton").IsEnabled, "nach dem Neustart ist nichts mehr kopiert (so beschlossen)");
        }
        var pastedNow = Page(again.Editor!).Strokes;
        var selectedBounds = InkSelection.Bounds(pastedNow)!.Value;
        await again.CloseEditorAsync();

        // PDF: einzeln (Editor), gemeinsam und je Notiz (wie aus der Übersicht), jeweils mit und ohne Papiermuster.
        // Messpunkte für Poppler und MuPDF stehen im Protokoll (MESS …); geprüft wird außerhalb von Wine mit pdf-messpunkte.sh.
        var exportDir = Path.Combine(dir, "lasso-export");
        Directory.CreateDirectory(exportDir);
        again.OpenNote(firstId);
        await Settle();
        foreach (var withPaper in new[] { true, false })
            Check(await again.ExportOpenAsync(Path.Combine(exportDir, $"einzeln-{(withPaper ? "mit" : "ohne")}.pdf"), withPaper), "Einzelexport " + withPaper);
        await again.CloseEditorAsync();
        var summaries = store.List();
        var both = new[] { summaries.Single(n => n.Id == firstId), summaries.Single(n => n.Id == secondId) };
        foreach (var withPaper in new[] { true, false })
        {
            var suffix = withPaper ? "mit" : "ohne";
            Check(NoteExport.Together(store, both, Path.Combine(exportDir, $"gemeinsam-{suffix}.pdf"), false, default, withPaper).Created.Count == 1, "gemeinsamer Export " + suffix);
            var folder = Directory.CreateDirectory(Path.Combine(exportDir, "je-notiz-" + suffix)).FullName;
            Check(NoteExport.Separately(store, NoteExport.Plan(both, folder, false), _ => { }, default, withPaper).Created.Count == 2, "Export je Notiz " + suffix);
        }
        var first = store.Load(firstId);
        var firstPen = first.Pages[0].Strokes.First(s => s.Kind == InkKind.Pen);
        var movedMarker = first.Pages[0].Strokes.First(s => s.Kind == InkKind.Highlighter);
        var onGrid = first.Pages[1].Strokes[^1];
        string At(InkPoint p) => $"{p.X:0},{p.Y:0}";
        Console.WriteLine($"MESS notiz1 seite1 stift {At(firstPen.Points[30])} textmarker {At(movedMarker.Points[30])}");
        Console.WriteLine($"MESS notiz1 seite2 auf-bild {At(onGrid.Points[30])} papier {first.Pages[1].Width - 30:0},{first.Pages[1].Height - 30:0}");
        Console.WriteLine($"MESS notiz2 seite1 kopie {At(pastedNow.First(s => s.Kind == InkKind.Pen).Points[30])} rahmenlinie {selectedBounds.X - 8:0},{selectedBounds.Y + selectedBounds.Height / 2:0} seiten-notiz1 {first.Pages.Count}");
        again.Close();
        Check(expected.Count == 4, "Prüfwerte vollständig");
    }

    /// <summary>Eine vorhandene Notiz öffnen, auswählen, im Rahmen nur antippen, Auswahl aufheben: keine Datei ändert sich.</summary>
    private static async Task SelectingWithoutEditingChangesNothing(string dir)
    {
        var root = Path.Combine(dir, "lasso-unveraendert");
        var store = new NoteStore(root);
        var note = new Note { Title = "Alt", Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        editor.SetPaper(note.Pages[0], new PaperPattern(PaperKind.Lined));
        editor.AddStroke(note.Pages[0], InkStroke.Create(0xFF000000, 2, Enumerable.Range(0, 30).Select(i => new InkPoint(100 + i * 8, 200, i / 29f))));
        editor.AddStroke(note.Pages[0], InkStroke.Create(0x66FFDD00, 18.9f, Enumerable.Range(0, 30).Select(i => new InkPoint(100 + i * 8, 260, .5f)), InkKind.Highlighter));
        store.Save(note);
        string Hashes() => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("werkzeuge.json")).Order()
            .Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
        var before = Hashes();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var view = win.Editor!;
        var surface = Find<InkSurface>(view, "Surface");
        using (var pen = new FakePen(win))
        {
            pen.Tap(Find<RadioButton>(view, "SelectTool"));
            Lasso(pen, surface, Rect(60, 150, 400, 320));
            Check(surface.SelectedStrokes.Count == 2, "beide Striche der alten Notiz gewählt");
            pen.Tap(surface, new Point(200, 200)); // im Rahmen antippen, ohne zu ziehen
            Check(UndoCount(view) == 0, "Antippen im Rahmen ist keine Änderung");
            pen.Tap(surface, new Point(600, 900));
            pen.Tap(Find<RadioButton>(view, "PenTool"));
        }
        await win.CloseEditorAsync();
        win.Close();
        Check(Hashes() == before, "Auswählen ohne Bearbeiten: alle Dateien der Notiz Byte für Byte gleich");
    }

    // --- Hilfen ---

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }

    /// <summary>Welle mit wechselndem Druck von 0 bis 1 (oder gleichbleibend), über die Schreibfläche.</summary>
    private static void Write(InkSurface surface, float x, float y, float length, bool varying)
    {
        var points = Enumerable.Range(0, 61).Select(i => new InkPoint(x + length * i / 60, y + 12 * MathF.Sin(i / 6f), varying ? (i % 13) / 12f : .5f)).ToList();
        surface.Begin(InkTool.Pen, [points[0]], default);
        surface.Continue(points.Skip(1), default);
        surface.FinishInput();
    }

    private static Point[] Rect(double x0, double y0, double x1, double y1)
        => [new(x0, y0), new((x0 + x1) / 2, y0), new(x1, y0), new(x1, (y0 + y1) / 2), new(x1, y1), new((x0 + x1) / 2, y1), new(x0, y1), new(x0, (y0 + y1) / 2), new(x0, y0 + 5)];

    private static void Lasso(FakePen pen, InkSurface surface, Point[] path)
    {
        LassoStart(pen, surface, path);
        LassoEnd(pen, surface, path);
    }

    private static void LassoStart(FakePen pen, InkSurface surface, Point[] path)
    {
        var start = pen.Position(surface, path[0]);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var i = 1; i < path.Length; i++)
            for (var k = 1; k <= 8; k++)
                pen.Move(pen.Position(surface, path[i - 1] + (path[i] - path[i - 1]) * k / 8));
    }

    private static void LassoEnd(FakePen pen, InkSurface surface, Point[] path) => pen.Up(pen.Position(surface, path[^1]));

    /// <summary>Stift im Blatt bei from aufsetzen, in Bildschirmschritten bis zur Fensterstelle to ziehen, abheben.</summary>
    private static void Drag(FakePen pen, InkSurface surface, Point from, Point to)
    {
        var start = pen.Position(surface, from);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var k = 1; k <= 10; k++) pen.Move(start + (to - start) * k / 10);
        pen.Up(to);
    }

    private static bool SameExceptOffset(InkStroke a, InkStroke b, double dx, double dy)
        => a.Kind == b.Kind && a.Argb == b.Argb && a.Width == b.Width && a.Points.Length == b.Points.Length
           && a.Points.Zip(b.Points).All(x => x.First.Pressure == x.Second.Pressure
               && Math.Abs(x.First.X + dx - x.Second.X) < 1e-3 && Math.Abs(x.First.Y + dy - x.Second.Y) < 1e-3);

    private static string Describe(InkStroke s)
        => $"{s.Id} {s.Kind} {s.Argb:X8} {s.Width} " + string.Join(';', s.Points.Select(p => $"{p.X},{p.Y},{p.Pressure}"));

    private static bool Near(Color a, Color b, int tolerance) => Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    private static Color Pixel(InkSurface surface, double x, double y) => PaperUiTests.Pixel(surface, x, y);

    /// <summary>Gestrichelte Linien: Irgendeiner der Punkte muss die Farbe haben.</summary>
    private static bool AnyNear(InkSurface surface, IEnumerable<Point> points, Color color)
    {
        var bmp = points.Select(p => Pixel(surface, p.X, p.Y)).ToList();
        Console.WriteLine("    Farben: " + string.Join(" ", bmp.Select(c => $"{c.R},{c.G},{c.B}")));
        return bmp.Any(c => Near(c, color, 60));
    }

    /// <summary>Einträge eines Menüs. Menüfenster öffnen sich unter Wine nicht per Teststift-Tipp (siehe PaperUiTests), daher direkt.</summary>
    private static UIElement[] Menu(EditorView editor, string name)
        => [.. ((StackPanel)((Border)Find<Popup>(editor, name).Child).Child).Children.Cast<UIElement>()];

    private static void Invoke(UIElement element)
    {
        if (element is RadioButton radio) { radio.IsChecked = true; radio.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
        else ((IInvokeProvider)new ButtonAutomationPeer((Button)element)).Invoke();
        Dispatcher().Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static System.Windows.Threading.Dispatcher Dispatcher() => System.Windows.Threading.Dispatcher.CurrentDispatcher;

    private static int UndoCount(EditorView editor)
    {
        var field = typeof(NoteEditor).GetField("_undo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var editorField = typeof(EditorView).GetField("_editor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((System.Collections.ICollection)field.GetValue(editorField.GetValue(editor))!).Count;
    }

    /// <summary>Mitte des sichtbaren Blattausschnitts in Seiteneinheiten.</summary>
    private static Point VisibleCenter(EditorView editor, InkSurface surface)
    {
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        var visible = scroller.TransformToDescendant(surface).TransformBounds(new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight));
        visible.Intersect(new Rect(0, 0, surface.Width, surface.Height));
        return new Point(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
    }
}

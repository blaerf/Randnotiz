using System.Windows;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Werkzeugrad statt Werkzeugleiste (ab 0.20.0): Einstellung, normale Ansicht ohne Werkzeugzeile, Werkzeugknopf, acht Werkzeuge,
/// Rückgängig und Wiederholen im Werkzeugblock und im Rad, Whiteboard Mode mit sechs Werkzeugen, Rückweg zur Leiste.
/// Tipps und langer Druck mit dem nachgebauten Stift (FakePen). Strg+Y wird nicht geprüft (der Test kann keine Umschalttasten halten).
/// Alles simuliert unter Wine, kein Nachweis für Windows oder das Surface.</summary>
internal static class WheelModeUiTests
{
    private static bool _noToolTips;

    public static async Task Run(string dir)
    {
        // Wie im Whiteboard-Test: Tooltips scheitern unter Wine am Testtablett, darum unterdrückt.
        if (!_noToolTips)
        {
            _noToolTips = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => e.Handled = true));
        }
        var root = Path.Combine(dir, "werkzeugrad");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "werkzeugrad-quellen")).FullName;
        var note = TestNotes.Mixed(new NoteStore(root), sources);
        // Seiten: 0 PDF, 1 liniert mit allen Werkzeugen, 2 Bild, 3 kariert mit Objekten, 4 klein gepunktet, 5 leer

        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        var pen = new FakePen(win, onlyWhileSending: true);

        // --- Einstellung ---
        var settings = await OpenSettings(win);
        var toolbarChoice = Find<RadioButton>(settings, "ToolbarChoice");
        var wheelChoice = Find<RadioButton>(settings, "WheelChoice");
        Check(toolbarChoice.IsChecked == true && wheelChoice.IsChecked != true, "Einstellungen: anfangs Werkzeugleiste gewählt");
        pen.Tap(wheelChoice);
        await Settle();
        var file = Path.Combine(root, "werkzeuge.json");
        Check(wheelChoice.IsChecked == true && File.ReadAllText(file).Contains("\"wheel\": true"), "Tipp auf „Werkzeugrad“: gewählt und in werkzeuge.json gemerkt");
        Shot(win, "rad-1-einstellungen");

        // --- Normale Ansicht ohne Werkzeugzeile ---
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        var dock = Find<Border>(editor, "WheelDock");
        var knob = Find<Button>(editor, "ToolKnob");
        var undo = Find<Button>(editor, "DockUndoButton");
        var redo = Find<Button>(editor, "DockRedoButton");
        Check(editor.UsesWheel && !Find<WrapPanel>(editor, "ToolRow").IsVisible && dock.IsVisible, "Notiz: keine Werkzeugzeile, Werkzeugblock unten rechts");
        Check(new[] { "BackButton", "WhiteboardButton", "InsertButton", "PaperButton", "ExportButton", "MoreButton" }.All(n => Find<Button>(editor, n).IsVisible),
            "Titelzeile mit Zurück, Whiteboard Mode, Einfügen, Papier, Exportieren und Ansicht bleibt");
        Check(knob.ActualWidth >= 48 && knob.ActualHeight >= 48 && undo.ActualWidth >= 48 && redo.ActualWidth >= 48,
            $"Knöpfe im Werkzeugblock groß genug für den Stift ({undo.ActualWidth:0}, {redo.ActualWidth:0}, {knob.ActualWidth:0} × {knob.ActualHeight:0})");
        Check(knob.Tag == editor.FindResource("IconPen") && knob.Content is FrameworkElement, "Werkzeugknopf zeigt Stift und seine Farbe");
        Check(!undo.IsEnabled && !redo.IsEnabled, "Rückgängig und Wiederholen anfangs gesperrt");
        editor.ShowPage(5);
        await Settle();
        Shot(win, "rad-2-ansicht");

        // --- Werkzeugknopf öffnet das Rad mit acht Werkzeugen ---
        pen.Tap(knob);
        await Settle();
        var wheel = overlay.Wheel;
        var order = WheelGeometry.EditorToolOrder;
        Check(editor.IsWheelOpen && wheel.Order == order, "Werkzeugknopf öffnet das Rad mit acht Werkzeugen");
        var bounds = wheel.TransformToAncestor(overlay).TransformBounds(new Rect(0, 0, wheel.ActualWidth, wheel.ActualHeight));
        Check(bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= overlay.ActualWidth + 0.5 && bounds.Bottom <= overlay.ActualHeight + 0.5,
            $"Rad ganz sichtbar ({bounds.Left:0}, {bounds.Top:0} bis {bounds.Right:0}, {bounds.Bottom:0} in {overlay.ActualWidth:0} × {overlay.ActualHeight:0})");
        await Settle();
        Shot(win, "rad-3-acht-werkzeuge");
        await ScreenPhoto("rad-3-acht-werkzeuge");
        TextsFit(wheel);

        // --- Objekte und Bewegen aus dem Rad ---
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Objects, order));
        await Settle();
        Check(surface.Tool == InkTool.Objects && !editor.IsWheelOpen && Find<Border>(editor, "ObjectBar").IsVisible,
            "„Objekte“ im Rad: Objektmodus mit Hinweisleiste, Rad zu");
        Check(knob.Tag == editor.FindResource("IconObject") && knob.Content is null, "Werkzeugknopf zeigt „Objekte“ ohne Farbe");
        await LongPress(pen, surface, new Point(300, 300));
        Check(!editor.IsWheelOpen, "Objektmodus: langer Druck auf dem Blatt öffnet kein Rad (Objekte greift man und hält sie)");
        pen.Tap(knob);
        await Settle();
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Hand, order));
        await Settle();
        Check(surface.Tool == InkTool.Hand && !editor.IsWheelOpen, "„Bewegen“ im Rad: Blatt bewegen gewählt");
        pen.Tap(knob);
        await Settle();
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Lasso, order));
        await Settle();
        Check(surface.Tool == InkTool.Select && Find<Border>(editor, "SelectionBar").IsVisible && Find<Button>(editor, "CopyButton").IsVisible,
            "„Auswählen“ im Rad: Hinweisleiste mit Kopieren und Einfügen");
        pen.Tap(knob);
        await Settle();
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Pen, order));
        await Settle();
        Check(surface.Tool == InkTool.Pen && surface.Kind == InkKind.Pen, "„Stift“ im Rad: Stift gewählt");

        // --- Schreiben, Rückgängig und Wiederholen im Werkzeugblock ---
        var page = Page(editor);
        var count = page.Strokes.Length;
        DrawWithPen(pen, surface, 200);
        await Settle();
        Check(page.Strokes.Length == count + 1 && undo.IsEnabled && !redo.IsEnabled, "Strich geschrieben, Rückgängig frei");
        var written = page.Strokes[^1].Id;
        pen.Tap(undo);
        await Settle();
        Check(page.Strokes.Length == count && redo.IsEnabled, "Rückgängig im Werkzeugblock nimmt den Strich weg, Wiederholen frei");
        pen.Tap(redo);
        await Settle();
        Check(page.Strokes.Length == count + 1 && page.Strokes[^1].Id == written && !redo.IsEnabled, "Wiederholen im Werkzeugblock holt denselben Strich zurück");

        // --- Langer Druck auf dem Blatt und neben dem Blatt; Rückgängig und Wiederholen im Rad ---
        await LongPress(pen, surface, new Point(300, 500));
        Check(editor.IsWheelOpen && page.Strokes.Length == count + 1, "langer Druck auf dem Blatt öffnet das Rad, nichts geschrieben");
        pen.Tap(wheel, ToolWheel.UndoPoint);
        await Settle();
        Check(page.Strokes.Length == count && editor.IsWheelOpen, "Rückgängig im Rad: Strich weg, Rad bleibt offen");
        pen.Tap(wheel, ToolWheel.RedoPoint);
        await Settle();
        Check(page.Strokes.Length == count + 1 && editor.IsWheelOpen && !redo.IsEnabled, "Wiederholen im Rad: Strich zurück, Rad bleibt offen");
        await Settle();
        Shot(win, "rad-4-rueckgaengig-im-rad");
        pen.Tap(wheel, ToolWheel.ClosePoint);
        await Settle();
        Check(!editor.IsWheelOpen && !editor.IsWhiteboard, "X in der normalen Ansicht schließt nur das Rad");
        editor.ShowPage(4); // kleine Seite: viel grauer Rand
        await Settle();
        await LongPress(pen, overlay, new Point(overlay.ActualWidth - 40, overlay.ActualHeight / 2));
        Check(editor.IsWheelOpen, "langer Druck neben dem Blatt öffnet das Rad");
        pen.Tap(overlay, new Point(40, 40));
        pen.LeaveRange();
        await Settle();
        Check(!editor.IsWheelOpen, "Tipp neben das Rad schließt es");

        // --- Whiteboard Mode: sechs Werkzeuge, kein Werkzeugblock, Rückgängig im Rad ---
        editor.ShowPage(5);
        await Settle();
        pen.Tap(Find<Button>(editor, "WhiteboardButton"));
        await Settle();
        await WaitFor(() => overlay.ActualWidth > 0 && Math.Abs(overlay.ActualWidth - ((FrameworkElement)win.Content).ActualWidth) < 1);
        await Settle();
        Check(editor.IsWhiteboard && !dock.IsVisible, "Whiteboard Mode: kein Werkzeugblock, die Zeichenfläche bleibt frei");
        await LongPress(pen, surface, new Point(300, 500));
        Check(editor.IsWheelOpen && wheel.Order == WheelGeometry.ToolOrder, "Whiteboard Mode: Rad mit sechs Werkzeugen");
        pen.Tap(wheel, ToolWheel.UndoPoint);
        await Settle();
        Check(page.Strokes.Length == count && editor.IsWheelOpen, "Whiteboard Mode: Rückgängig im Rad (bisher nur mit Strg+Z)");
        await Settle();
        Shot(win, "rad-5-whiteboard");
        pen.Tap(wheel, ToolWheel.ClosePoint);
        await Settle();
        Check(!editor.IsWhiteboard && dock.IsVisible && !Find<WrapPanel>(editor, "ToolRow").IsVisible && !editor.IsWheelOpen,
            "X verlässt den Whiteboard Mode, zurück ohne Werkzeugzeile mit Werkzeugblock");
        await editor.SaveAllAsync();

        // --- Zurück zur Werkzeugleiste ---
        win.ShowLibrary();
        await Settle();
        settings = await OpenSettings(win);
        pen.Tap(Find<RadioButton>(settings, "ToolbarChoice"));
        await Settle();
        Check(!File.ReadAllText(file).Contains("\"wheel\": true"), "Tipp auf „Werkzeugleiste“: gemerkt");
        win.OpenNote(note.Id);
        await Settle();
        editor = win.Editor!;
        Check(!editor.UsesWheel && Find<WrapPanel>(editor, "ToolRow").IsVisible && !Find<Border>(editor, "WheelDock").IsVisible
            && !Find<WhiteboardOverlay>(editor, "Whiteboard").IsVisible, "Notiz wieder mit Werkzeugleiste, ohne Werkzeugblock und Rad");
        Check(Find<Button>(editor, "RedoButton").IsVisible, "Leiste hat „Wiederholen“ neben „Rückgängig“");
        Shot(win, "rad-6-leiste");
        pen.Dispose();
        win.Close();
        await WaitFor(() => !win.IsVisible);
    }

    private static async Task<SettingsView> OpenSettings(MainWindow win)
    {
        var browse = win.Browse;
        Find<RadioButton>(browse, "SettingsItem").IsChecked = true;
        await Settle();
        return (SettingsView)Find<ContentControl>(browse, "Section").Content;
    }

    /// <summary>Alle Texte im Rad mit acht Werkzeugen passen in ihren Bereich, für jedes Werkzeug als aktives.</summary>
    private static void TextsFit(ToolWheel wheel)
    {
        foreach (var tool in WheelGeometry.EditorToolOrder)
        {
            var kind = (int)tool < 4 ? (InkKind?)(InkKind)(int)tool : null;
            var setting = kind is { } k ? new ToolSetting(0x05695F, ToolSettings.Ranges[k].MaxWidthMm, 100, false) : null;
            wheel.Show(tool, kind, setting, false);
            var layout = wheel.TextLayout();
            var bad = layout.Where(t => !t.Fits).Select(t => $"„{t.Text}“").ToList();
            Check(bad.Count == 0, $"acht Werkzeuge, {ToolWheel.NameOf(tool)} aktiv: alle {layout.Count} Texte im Bereich, kleinste Schrift {layout.Min(t => t.Size):0.0}"
                + (bad.Count > 0 ? " – zu breit: " + string.Join(", ", bad) : ""));
        }
        var segments = wheel.TextLayout().Take(WheelGeometry.EditorToolOrder.Count);
        Console.WriteLine("    Namen: " + string.Join(", ", segments.Select(t => $"{t.Text} {t.Size:0.0}")));
    }

    /// <summary>Stift aufsetzen, 0,9 s still halten, abheben.</summary>
    private static async Task LongPress(FakePen pen, FrameworkElement target, Point inTarget)
    {
        var p = pen.Position(target, inTarget);
        pen.Hover(p);
        pen.Down(p);
        pen.PressMessage(p);
        await Task.Delay(900);
        pen.Up(p);
        pen.LeaveRange();
        await Settle();
    }

    private static void DrawWithPen(FakePen pen, InkSurface surface, double y, double x0 = 100, double x1 = 500)
    {
        var start = pen.Position(surface, new Point(x0, y));
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var x = x0 + 10; x <= x1; x += 10) pen.Move(pen.Position(surface, new Point(x, y)));
        pen.Up(pen.Position(surface, new Point(x1, y)));
        pen.LeaveRange();
    }
}

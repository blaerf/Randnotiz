using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Lineal (ab 0.16.0). Ein- und Ausblenden, Griffe, Striche an der Kante, Radierer, Lasso und Werkzeugrad bedient der
/// nachgebaute Stift (FakePen) über den echten WPF-Eingabeweg einschließlich Stift-Thread (DynamicRenderer). Direkt aufgerufen werden
/// nur: Lage des Lineals setzen (SetPose), Zoom (OnZoomIn), Werkzeugeinstellungen (ToolSettings.Set) und Blattverschiebung (Scroller).
/// Alles simuliert unter Wine, kein Nachweis für Windows, das Surface, echten Stiftdruck oder Handballen.</summary>
internal static class RulerUiTests
{
    private const double UnitsPerMm = 96 / 25.4;
    private static bool _noToolTips;

    public static async Task Run(string dir)
    {
        if (!_noToolTips)
        {
            _noToolTips = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => e.Handled = true));
        }
        var root = Path.Combine(dir, "lineal");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "lineal-quellen")).FullName;
        var note = TestNotes.Mixed(new NoteStore(root), sources);
        // Seiten: 0 PDF, 1 liniert mit allen Werkzeugen, 2 Bild, 3 kariert mit Objekten, 4 klein gepunktet, 5 leer
        var contentBefore = note.Pages.Select(TestNotes.Content).ToList();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var pen = new FakePen(win, onlyWhileSending: true);
        var surface = Find<InkSurface>(editor, "Surface");
        var ruler = Find<RulerOverlay>(editor, "Ruler");

        editor.ShowPage(5);
        await Settle();
        Check(!ruler.IsShown && surface.Ruler is null, "Lineal ist anfangs aus");
        var page = editor.Note.Pages[5];
        Draw(pen, surface, Wavy(new Point(120, 200), new Point(420, 230), 6));
        Check(page.Strokes.Length == 1 && Spread(page.Strokes[0]) > 4, "Ohne Lineal: freier Strich bleibt, wie gezogen (nicht gerade)");
        await editor.SaveAllAsync();
        var hashBefore = Hashes(root);

        await ToggleInNormalView(win, editor, pen, ruler, surface);
        await editor.SaveAllAsync();
        Check(Hashes(root) == hashBefore, "Ein-/Ausblenden über das Ansichtsmenü ändert keine Datei");
        Check(editor.Note.Pages.Take(5).Select(TestNotes.Content).SequenceEqual(contentBefore.Take(5)), "Übrige Seiten unverändert");

        await MoveAndRotate(win, editor, pen, ruler, surface);
        await editor.SaveAllAsync();
        Check(Hashes(root) == hashBefore, "Verschieben und Drehen mit den Griffen ändert keine Datei und erzeugt keinen Strich");

        // Wieder aus: freies Schreiben wie bisher, auch genau dort, wo das Lineal lag
        var where = ruler.MoveGripPoint!.Value;
        editor.ShowRuler(false);
        var at = ruler.TranslatePoint(where, surface);
        Draw(pen, surface, Wavy(new Point(at.X - 150, at.Y - 30), new Point(at.X + 150, at.Y - 20), 6));
        Check(Spread(editor.Note.Pages[5].Strokes[^1]) > 4 && editor.Note.Pages[5].Strokes.Length == 2, "Lineal aus: Strich an derselben Stelle frei wie bisher");
        editor.Undo();
        editor.ShowRuler(true);
        await Settle();

        await StraightStrokes(win, editor, pen, ruler, surface);
        await AllTools(win, editor, pen, ruler, surface);
        await EraserLassoHandUndo(win, editor, pen, ruler, surface);
        await OtherPages(win, editor, pen, ruler, surface, contentBefore);
        await Reachability(win, editor, pen, ruler, surface);
        await Whiteboard(win, editor, pen, ruler, surface);
        await Persistence(win, editor, pen, ruler, surface, root);
        pen.Dispose();
    }

    // --- Ein- und Ausblenden ---

    private static async Task ToggleInNormalView(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var tools = ToolSettingsOf(win);
        var settingsBefore = WheelTools(tools);
        var kind = surface.Kind;
        var strokes = editor.Note.Pages[5].Strokes;
        await TapMenuRuler(editor, pen);
        Check(ruler.IsShown && editor.IsRulerShown && surface.Ruler is not null && !Find<Popup>(editor, "MoreMenu").IsOpen,
            "Ansicht › Lineal: eingeblendet, Menü zu");
        Check(surface.Tool == InkTool.Pen && surface.Kind == kind && WheelTools(tools) == settingsBefore && editor.Note.Pages[5].Strokes == strokes,
            "Einblenden ändert weder Werkzeug noch Einstellungen, kein Strich");
        var grip = ruler.MoveGripPoint!.Value;
        Check(Math.Abs(grip.X - ruler.ActualWidth / 2) < 1 && Math.Abs(grip.Y - ruler.ActualHeight / 2) < 1 && ruler.Pose.Angle == 0,
            $"Erstes Einblenden: Mitte der Ansicht, waagerecht ({grip.X:0}, {grip.Y:0})");
        Check(Math.Abs(ruler.Length - RulerGeometry.LengthFor(ruler.ActualWidth, ruler.ActualHeight)) < 1e-9, $"Länge {ruler.Length:0} DIP");
        Shot(win, "lineal-1-eingeblendet");
        await TapMenuRuler(editor, pen);
        Check(!ruler.IsShown && surface.Ruler is null, "Ansicht › Lineal erneut: ausgeblendet");
        await TapMenuRuler(editor, pen);
        Check(ruler.IsShown, "wieder eingeblendet");
        Check(Find<CheckBox>(editor, "RulerMenuSwitch").IsChecked == true, "Schalter im Menü zeigt „an“");
    }

    /// <summary>Ansicht „…“ › Lineal. Per Automation-Klick: Unter Wine öffnet sich ein Menüfenster nicht, solange der Teststift angemeldet ist
    /// (siehe ImageEditUiTests). Geprüft wird, dass das Menü wirklich aufgeht und der Eintrag es schließt.</summary>
    private static async Task TapMenuRuler(EditorView editor, FakePen pen)
    {
        pen.LeaveRange();
        Invoke(Find<Button>(editor, "MoreButton"));
        await Settle();
        Check(Find<Popup>(editor, "MoreMenu").IsOpen, "Ansichtsmenü offen");
        Invoke(Find<Button>(editor, "RulerMenuButton"));
        await Settle();
    }

    private static void Invoke(Button button)
        => ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();

    // --- Griffe ---

    private static async Task MoveAndRotate(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var page = editor.Note.Pages[5];
        var strokes = page.Strokes;
        var undo = Find<Button>(editor, "UndoButton").IsEnabled;
        var before = ruler.Pose;
        var zoom = surface.Ruler!.Zoom;
        var grip = ruler.MoveGripPoint!.Value;
        DragLine(pen, ruler, grip, grip + new Vector(120, -80));
        await Settle();
        Check(Math.Abs(ruler.Pose.X - before.X - 120 / zoom) < 0.5 && Math.Abs(ruler.Pose.Y - before.Y + 80 / zoom) < 0.5 && ruler.Pose.Angle == before.Angle,
            $"Verschiebegriff: Lineal folgt dem Stift ({(ruler.Pose.X - before.X) * zoom:0.0}, {(ruler.Pose.Y - before.Y) * zoom:0.0} DIP)");
        Check(page.Strokes == strokes && Find<Button>(editor, "UndoButton").IsEnabled == undo && !ruler.IsDragging, "Verschieben: kein Strich, kein Rückgängig-Schritt");

        // Griff ruhig halten, dann ziehen: kein Punkt
        grip = ruler.MoveGripPoint!.Value;
        var p = pen.Position(ruler, grip);
        pen.Hover(p);
        pen.Down(p);
        pen.PressMessage(p);
        await Task.Delay(800);
        pen.Up(p);
        pen.LeaveRange();
        await Settle();
        Check(page.Strokes == strokes && !ruler.IsDragging, "Griff 0,8 s gehalten: kein Punkt, kein Strich");

        // Finger am Verschiebegriff verschiebt das Lineal; Finger auf dem Lineal außerhalb der Griffe schreibt nicht
        using (var finger = new FakePen(win, onlyWhileSending: true, type: System.Windows.Input.TabletDeviceType.Touch))
        {
            var start = ruler.Pose;
            grip = ruler.MoveGripPoint!.Value;
            DragLine(finger, ruler, grip, grip + new Vector(-70, 30));
            await Settle();
            Check(Math.Abs((ruler.Pose.X - start.X) * zoom + 70) < 1.5 && Math.Abs((ruler.Pose.Y - start.Y) * zoom - 30) < 1.5 && page.Strokes == strokes,
                $"Finger am Verschiebegriff: Lineal folgt ({(ruler.Pose.X - start.X) * zoom:0.0}, {(ruler.Pose.Y - start.Y) * zoom:0.0} DIP), kein Strich");
            var body = ruler.TranslatePoint(ruler.MoveGripPoint!.Value + new Vector(-150, 30), surface);
            Draw(finger, surface, [body, body + new Vector(100, 0)]);
            await Settle();
            Check(page.Strokes == strokes, "Finger auf dem Lineal: kein Strich");
        }

        // Drehen: freie Zwischenwinkel
        DragRotate(pen, ruler, 37);
        Check(Math.Abs(ruler.Pose.Angle - 37) < 0.6 && !ruler.IsSnapped && ruler.DisplayAngle == 323, $"Drehgriff: frei auf {ruler.Pose.Angle:0.0}° (Anzeige {ruler.DisplayAngle}°)");
        Shot(win, "lineal-2-frei-37");
        DragRotate(pen, ruler, 43.5);
        Check(ruler.Pose.Angle == 45 && ruler.IsSnapped, $"bei 43,5° eingerastet auf 45° ({ruler.Pose.Angle:0.0})");
        Shot(win, "lineal-3-eingerastet-45");
        DragRotate(pen, ruler, 49.5);
        Check(Math.Abs(ruler.Pose.Angle - 49.5) < 0.6 && !ruler.IsSnapped, $"Weiterdrehen überwindet das Einrasten ({ruler.Pose.Angle:0.0}°)");
        // Dicht neben einer Raststellung, in einem Zug: auf 45° einrasten, darüber hinaus und zurück auf 46°
        DragRotate(pen, ruler, 44, 50, 46);
        Check(Math.Abs(ruler.Pose.Angle - 46) < 0.6 && !ruler.IsSnapped, $"46° erreichbar ({ruler.Pose.Angle:0.0}°)");
        // Liegt es schon dort, lässt es sich fein nachstellen, ohne beim Aufsetzen auf 45° zu springen
        DragRotate(pen, ruler, 47);
        Check(Math.Abs(ruler.Pose.Angle - 47) < 0.6, $"von 46° fein auf 47° nachgestellt ({ruler.Pose.Angle:0.0}°)");
        // Alle 24 Raststellungen: von 8° darüber heranführen, einrasten, darüber hinaus lösen
        var snapped = 0;
        var overcome = 0;
        for (var stop = 0; stop < 360; stop += 15)
        {
            ruler.SetPose(ruler.Pose with { Angle = stop + 8 });
            await Settle();
            DragRotate(pen, ruler, stop + 1.5, stop - 5);
            if (Math.Abs(ruler.Pose.Angle - ObjectGeometry.NormalizeAngle(stop - 5)) < 0.6) overcome++;
            ruler.SetPose(ruler.Pose with { Angle = stop + 8 });
            await Settle();
            DragRotate(pen, ruler, stop + 2);
            if (ruler.Pose.Angle == stop && ruler.IsSnapped) snapped++;
        }
        Check(snapped == 24 && overcome == 24, $"alle 24 Raststellungen rasten ein ({snapped}) und lassen sich überwinden ({overcome})");
        Check(page.Strokes == strokes, "Drehen: kein Strich");
        ruler.SetPose(ruler.Pose with { Angle = 0 });
        await Settle();
    }

    // --- Striche an der Kante ---

    private static async Task StraightStrokes(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var page = editor.Note.Pages[5];
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        var zoomIn = typeof(EditorView).GetMethod("OnZoomIn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var cases = 0;
        var good = 0;
        var failures = new List<string>();
        foreach (var zoomed in new[] { false, true })
        {
            if (zoomed)
            {
                // Zweimal vergrößern (1,25² ≈ 1,56-fach) und den Ausschnitt verschieben
                zoomIn.Invoke(editor, [null, new RoutedEventArgs()]);
                zoomIn.Invoke(editor, [null, new RoutedEventArgs()]);
                await Settle();
                scroller.ScrollToHorizontalOffset(scroller.ScrollableWidth * 0.4);
                scroller.ScrollToVerticalOffset(scroller.ScrollableHeight * 0.5);
                await Settle();
            }
            foreach (var angle in new[] { 0.0, 30, 45, 77.3, 300 })
                foreach (var side in new[] { -1, 1 })
                    foreach (var reverse in new[] { false, true })
                    {
                        PlaceAtCenter(ruler, surface, angle);
                        await Settle();
                        var view = surface.Ruler!;
                        var edge = view.Edge(side);
                        // Hand 12 DIP außerhalb (oben) bzw. 10 DIP innerhalb (unten) der Kante, zittrig
                        var offset = side * (side < 0 ? 12 : -10) / view.Zoom;
                        double from = 60 / view.Zoom, to = (view.Length - 140) / view.Zoom;
                        if (reverse) (from, to) = (to, from);
                        var input = AlongEdge(edge, from, to, offset, 4 / view.Zoom);
                        var count = page.Strokes.Length;
                        Draw(pen, surface, input);
                        cases++;
                        if (page.Strokes.Length != count + 1) { failures.Add($"{angle}°/{side}/{reverse}/{zoomed}: kein Strich"); continue; }
                        var stroke = page.Strokes[^1];
                        var maxDist = stroke.Points.Max(p => edge.Distance(p.X, p.Y));
                        var along = stroke.Points.Select(p => edge.Along(p.X, p.Y)).ToList();
                        // Verglichen mit den Punkten, die der Teststift wirklich sendet (er schneidet auf ganze Bildschirmpunkte ab)
                        var sent = input.Select(p => Sent(pen, win, surface, p)).ToList();
                        var a0 = edge.Along(sent[0].X, sent[0].Y);
                        var a1 = edge.Along(sent[^1].X, sent[^1].Y);
                        var ok = maxDist < 0.05 && Math.Abs(along[0] - a0) < 0.05 && Math.Abs(along[^1] - a1) < 0.05
                            && along.Min() >= sent.Min(p => edge.Along(p.X, p.Y)) - 0.05 && along.Max() <= sent.Max(p => edge.Along(p.X, p.Y)) + 0.05;
                        if (ok) good++;
                        else failures.Add($"{angle}°/{side}/{reverse}/{zoomed}: Abstand {maxDist:0.000}, Anfang {along[0] - a0:0.00}, Ende {along[^1] - a1:0.00}");
                    }
            Shot(win, zoomed ? "lineal-5-striche-vergroessert" : "lineal-4-striche");
        }
        Check(good == cases && cases == 40, $"Striche an der Kante: {good} von {cases} genau auf der Kante, Anfang und Ende wie gezogen, keine Verlängerung"
            + (failures.Count > 0 ? " – " + string.Join("; ", failures) : ""));

        // Optisch: Strich liegt sichtbar auf der Kante (Lineal kurz aus, damit es nicht darüberliegt)
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        var e0 = surface.Ruler!.Edge(-1);
        var z = surface.Ruler.Zoom;
        Draw(pen, surface, AlongEdge(e0, 80 / z, 300 / z, 10 / z, 3 / z));
        var mid = e0.Project(e0.X + 190 / z, e0.Y);
        editor.ShowRuler(false);
        await Settle();
        var onEdge = PixelAt(win, surface, new Point(mid.X, mid.Y));
        var beside = PixelAt(win, surface, new Point(mid.X, mid.Y + 4));
        Check(onEdge.R < 90 && beside.R > 200, $"Bildschirm: Strich auf der Kante dunkel ({onEdge}), 4 Einheiten daneben hell ({beside})");
        editor.ShowRuler(true);
        Shot(win, "lineal-6-kante");
        // Zurück auf „ganze Seite“
        typeof(EditorView).GetMethod("OnFitPage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(editor, [null, new RoutedEventArgs()]);
        await Settle();
        for (var i = page.Strokes.Length; i > 1; i--) editor.Undo();
        Check(page.Strokes.Length == 1, "Rückgängig nimmt jeden Linealstrich als einen Schritt zurück");
    }

    // --- Alle vier Schreibwerkzeuge ---

    private static async Task AllTools(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var tools = ToolSettingsOf(win);
        var page = editor.Note.Pages[5];
        var originals = Enum.GetValues<InkKind>().ToDictionary(k => k, k => tools[k]);
        var cases = new (InkKind Kind, string Button, ToolSetting Setting)[]
        {
            (InkKind.Pen, "PenTool", tools[InkKind.Pen] with { Rgb = 0xE5383B, WidthMm = 1.0, Opacity = 100, Pressure = true }),
            (InkKind.Pencil, "PencilTool", tools[InkKind.Pencil] with { Rgb = 0x0B47D9, WidthMm = 0.5, Opacity = 60, Pressure = true }),
            (InkKind.Fountain, "FountainTool", tools[InkKind.Fountain] with { Rgb = 0x05695F, WidthMm = 2.5, Opacity = 100, Pressure = false }),
            (InkKind.Highlighter, "HighlighterTool", tools[InkKind.Highlighter] with { Rgb = 0xFFDD00, WidthMm = 7, Opacity = 40, Pressure = false }),
        };
        var ok = new List<string>();
        foreach (var (kind, button, setting) in cases)
        {
            tools.Set(kind, setting);
            // Erst ein anderes Werkzeug, damit die gesetzten Einstellungen beim Wählen übernommen werden
            await Choose(editor, pen, kind == InkKind.Pen ? "PencilTool" : "PenTool");
            await Choose(editor, pen, button);
            foreach (var angle in new[] { 0.0, 30 })
            {
                PlaceAtCenter(ruler, surface, angle);
                await Settle();
                var view = surface.Ruler!;
                var edge = view.Edge(1);
                Draw(pen, surface, AlongEdge(edge, 60 / view.Zoom, 360 / view.Zoom, -8 / view.Zoom, 3 / view.Zoom));
                var stroke = page.Strokes[^1];
                var expectWidth = (float)(setting.WidthMm * UnitsPerMm);
                var right = stroke.Kind == kind && stroke.Argb == setting.Argb && Math.Abs(stroke.Width - expectWidth) < 1e-3
                    && stroke.Points.All(p => edge.Distance(p.X, p.Y) < 0.05)
                    && (setting.Pressure || stroke.Points.All(p => p.Pressure == 0.5f));
                ok.Add($"{EditorView.ToolName(kind)} {angle}°: {(right ? "ok" : $"FALSCH {stroke.Kind} {stroke.Argb:X8} {stroke.Width}")}");
            }
        }
        Check(ok.All(o => o.EndsWith("ok")), "Alle vier Werkzeuge an der Kante mit Art, Farbe, Deckkraft, Breite und Druckeinstellung: " + string.Join(", ", ok));
        Shot(win, "lineal-7-werkzeuge");
        for (var i = 0; i < 8; i++) editor.Undo();

        // Druck: am Lineal wie frei geschrieben (der Teststift drückt gleichmäßig)
        tools.Set(InkKind.Pen, tools[InkKind.Pen] with { Pressure = true });
        await Choose(editor, pen, "PencilTool");
        await Choose(editor, pen, "PenTool");
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        var e = surface.Ruler!.Edge(1);
        Draw(pen, surface, AlongEdge(e, 40, 200, -6, 2));
        var guided = page.Strokes[^1];
        Draw(pen, surface, Wavy(new Point(60, 1000), new Point(300, 1010), 3));
        var free = page.Strokes[^1];
        Check(guided.Points.Select(p => p.Pressure).Distinct().SequenceEqual(free.Points.Select(p => p.Pressure).Distinct()), $"Druck am Lineal wie frei ({guided.Points[0].Pressure:0.000})");
        editor.Undo();
        editor.Undo();

        // Textmarker gleicher Farbe überlappend an derselben Kante: Überlappung nicht dunkler
        tools.Set(InkKind.Highlighter, tools[InkKind.Highlighter] with { Rgb = 0xFFDD00, Opacity = 40, WidthMm = 7 });
        await Choose(editor, pen, "PenTool");
        await Choose(editor, pen, "HighlighterTool");
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        var hv = surface.Ruler!;
        var he = hv.Edge(1);
        Draw(pen, surface, AlongEdge(he, 40 / hv.Zoom, 240 / hv.Zoom, 0, 0));
        Draw(pen, surface, AlongEdge(he, 160 / hv.Zoom, 360 / hv.Zoom, -5 / hv.Zoom, 2 / hv.Zoom));
        editor.ShowRuler(false);
        await Settle();
        var single = he.Project(he.X + 80 / hv.Zoom * he.DirX, he.Y + 80 / hv.Zoom * he.DirY);
        var both = he.Project(he.X + 200 / hv.Zoom * he.DirX, he.Y + 200 / hv.Zoom * he.DirY);
        var c1 = PixelAt(win, surface, new Point(single.X, single.Y));
        var c2 = PixelAt(win, surface, new Point(both.X, both.Y));
        Check(Near(c1, c2) && c1.B < 200, $"Textmarker am Lineal: Überlappung gleich hell ({c1} / {c2})");
        Shot(win, "lineal-7b-textmarker");
        editor.Undo();
        editor.Undo();
        editor.ShowRuler(true);
        // Ursprüngliche Einstellungen zurück
        foreach (var (k, s) in originals) tools.Set(k, s);
        await Choose(editor, pen, "PencilTool");
        await Choose(editor, pen, "PenTool");
    }

    // --- Radierer, Lasso, Blatt bewegen, Rückgängig ---

    private static async Task EraserLassoHandUndo(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var page = editor.Note.Pages[5];
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        var view = surface.Ruler!;
        var edge = view.Edge(-1);
        var z = view.Zoom;
        Draw(pen, surface, AlongEdge(edge, 40 / z, 440 / z, -6 / z, 2 / z));
        var line = page.Strokes[^1];
        var count = page.Strokes.Length;

        // Radierer: quer über die Linie, Beginn auf dem Lineal. Radiert nur an der Kreuzung, legt keine neue Linie an.
        await Choose(editor, pen, "EraserTool");
        var cross = edge.Project(edge.X + 240 / z, edge.Y);
        var (nx, ny) = (-edge.DirY, edge.DirX);
        Draw(pen, surface, [new Point(cross.X + nx * 30 / z, cross.Y + ny * 30 / z), new Point(cross.X, cross.Y), new Point(cross.X - nx * 30 / z, cross.Y - ny * 30 / z)]);
        var pieces = page.Strokes.Where(s => !s.Equals(line) && s.Points.All(p => edge.Distance(p.X, p.Y) < 0.05)).ToList();
        var length = pieces.Sum(s => s.Points.Max(p => edge.Along(p.X, p.Y)) - s.Points.Min(p => edge.Along(p.X, p.Y)));
        Check(!page.Strokes.Contains(line) && pieces.Count == 2 && length > 0.85 * 400 / z && page.Strokes.Length == count + 1,
            $"Radierer am Lineal: nur an der Kreuzung radiert ({pieces.Count} Reste, {length * z:0} von 400 DIP), kein gerader Radierstrich");
        editor.Undo();
        Check(page.Strokes.Contains(line), "Rückgängig stellt die Linie wieder her");

        // Lasso: Kreis um einen Teil der Linie, Beginn auf dem Lineal. Wäre er geführt, wäre er eine Gerade und wählte nichts.
        await Choose(editor, pen, "SelectTool");
        var c = edge.Project(edge.X + 240 / z, edge.Y);
        var loop = Enumerable.Range(0, 37).Select(i => new Point(c.X + Math.Cos(i * Math.PI / 18) * 260 / z, c.Y + Math.Sin(i * Math.PI / 18) * 30 / z)).ToList();
        loop.Insert(0, new Point(c.X + 4 / z * nx, c.Y + 4 / z * ny));
        var before = page.Strokes;
        Draw(pen, surface, loop);
        Check(surface.SelectedStrokes.Contains(line) && page.Strokes == before, $"Lasso am Lineal folgt dem Stift, nicht der Kante ({surface.SelectedStrokes.Count} gewählt)");
        // Auswahl verschieben: die Linie bleibt gerade und parallel
        var frame = surface.SelectionFrame!.Value;
        var grab = new Point(frame.X + frame.Width / 2, frame.Y + frame.Height / 2);
        Draw(pen, surface, [grab, grab + new Vector(20, 30)]);
        var shift = Sent(pen, win, surface, grab + new Vector(20, 30)) - Sent(pen, win, surface, grab);
        var moved = page.Strokes.First(s => s.Id == line.Id);
        var shifted = new RulerGuide(edge.X + shift.X, edge.Y + shift.Y, edge.DirX, edge.DirY);
        Check(moved.Points.All(p => shifted.Distance(p.X, p.Y) < 0.05), "Lasso verschiebt die Linealinie als einen Strich, sie bleibt gerade");
        editor.Undo();
        Check(page.Strokes.First(s => s.Id == line.Id).Points.SequenceEqual(line.Points), "Rückgängig: Linie wieder an der Kante");
        await Choose(editor, pen, "PenTool");

        // Blatt bewegen auf dem Lineal: kein Strich
        await Choose(editor, pen, "HandTool");
        before = page.Strokes;
        Draw(pen, surface, AlongEdge(edge, 100 / z, 200 / z, 10 / z, 0));
        Check(page.Strokes == before, "„Blatt bewegen“ auf dem Lineal: kein Strich");
        await Choose(editor, pen, "PenTool");

        // Stiftende: direkt an die Schreibfläche (der Teststift lässt sich nicht umdrehen); radiert, keine Gerade
        surface.Begin(InkTool.Eraser, [new InkPoint((float)(cross.X + nx * 30 / z), (float)(cross.Y + ny * 30 / z), 0.5f)], default);
        Check(surface.CurrentGuide is null, "Stiftende/Radierer auf dem Lineal: keine Führung (direkter Aufruf)");
        surface.Continue([new InkPoint((float)(cross.X - nx * 30 / z), (float)(cross.Y - ny * 30 / z), 0.5f)], default);
        surface.FinishInput();
        Check(!page.Strokes.Contains(line) && page.Strokes.All(s => s.Kind == InkKind.Pen), "Stiftende radiert die Linie an der Kreuzung");
        editor.Undo();
    }

    // --- Seiten mit Muster, Vorlage und Objekten ---

    private static async Task OtherPages(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface, List<string> contentBefore)
    {
        var results = new List<string>();
        foreach (var index in new[] { 0, 1, 2, 3, 4 })
        {
            editor.ShowPage(index);
            await Settle();
            await WaitFor(() => editor.BackgroundReady);
            var page = editor.Note.Pages[index];
            var old = page.Strokes.ToList();
            var objects = page.Objects;
            var paper = page.Paper;
            var background = page.Background;
            Check(ruler.IsShown && ruler.MoveGripPoint is { } g && g.X >= 0 && g.Y >= 0 && g.X <= ruler.ActualWidth && g.Y <= ruler.ActualHeight, $"Seite {index + 1}: Lineal sichtbar");
            PlaceAtCenter(ruler, surface, index * 20);
            await Settle();
            var view = surface.Ruler!;
            var edge = view.Edge(-1);
            Draw(pen, surface, AlongEdge(edge, 60 / view.Zoom, 300 / view.Zoom, -8 / view.Zoom, 3 / view.Zoom));
            var added = page.Strokes.Except(old).ToList();
            var ok = added.Count == 1 && added[0].Points.All(p => edge.Distance(p.X, p.Y) < 0.05) && old.All(page.Strokes.Contains)
                && page.Objects == objects && page.Paper == paper && page.Background == background;
            results.Add($"{index + 1}:{(ok ? "ok" : "FALSCH")}");
            if (index == 3) Shot(win, "lineal-8-objekte");
            editor.Undo();
        }
        Check(results.All(r => r.EndsWith("ok")), "Muster-, PDF-, Bild- und Objektseiten: nur die neue Linie dazu, alles andere unverändert (" + string.Join(" ", results) + ")");
        Check(editor.Note.Pages.Take(5).Select(TestNotes.Content).SequenceEqual(contentBefore.Take(5)), "Nach Rückgängig: Seiten 1–5 wie vorher");
        editor.ShowPage(5);
        await Settle();
    }

    // --- Erreichbarkeit nahe Rändern, bei Zoom, Verschieben und Fenstergröße ---

    private static async Task Reachability(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        bool Inside() => ruler.MoveGripPoint is { } g && g.X >= RulerGeometry.KeepVisible - 0.6 && g.Y >= RulerGeometry.KeepVisible - 0.6
            && g.X <= ruler.ActualWidth - RulerGeometry.KeepVisible + 0.6 && g.Y <= ruler.ActualHeight - RulerGeometry.KeepVisible + 0.6;
        // In die Ecke ziehen: bleibt mit dem Griff im Bild
        var grip = ruler.MoveGripPoint!.Value;
        DragLine(pen, ruler, grip, new Point(-200, -200));
        await Settle();
        Check(Inside(), $"Griff in die Ecke gezogen: Mitte bleibt sichtbar ({ruler.MoveGripPoint:0})");
        Shot(win, "lineal-9-ecke");
        // Seite auf, Lineal an den unteren Blattrand, dann weit vergrößern und verschieben
        ruler.SetPose(new RulerPose(400, 1100, 0));
        var zoomIn = typeof(EditorView).GetMethod("OnZoomIn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        for (var i = 0; i < 4; i++) zoomIn.Invoke(editor, [null, new RoutedEventArgs()]);
        await Settle();
        scroller.ScrollToTop();
        await Settle();
        Check(Inside(), "Stark vergrößert und Blatt verschoben: Lineal zurück in den sichtbaren Bereich geholt");
        // Gezeichnete Linie bleibt beim späteren Verschieben/Drehen des Lineals liegen
        var page = editor.Note.Pages[5];
        PlaceAtCenter(ruler, surface, 15);
        await Settle();
        var v = surface.Ruler!;
        Draw(pen, surface, AlongEdge(v.Edge(-1), 60 / v.Zoom, 300 / v.Zoom, -6 / v.Zoom, 2 / v.Zoom));
        var drawn = page.Strokes[^1];
        var points = drawn.Points.ToArray();
        DragRotate(pen, ruler, 70);
        DragLine(pen, ruler, ruler.MoveGripPoint!.Value, ruler.MoveGripPoint!.Value + new Vector(90, 40));
        Check(page.Strokes[^1] == drawn && drawn.Points.SequenceEqual(points), "Lineal danach gedreht und verschoben: Linie bleibt, wo sie ist");
        editor.Undo();
        typeof(EditorView).GetMethod("OnFitPage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(editor, [null, new RoutedEventArgs()]);
        await Settle();
        // Kleineres Fenster
        win.Width = 900;
        win.Height = 700;
        await Settle();
        Check(Inside() && Math.Abs(ruler.Length - RulerGeometry.LengthFor(ruler.ActualWidth, ruler.ActualHeight)) < 1e-9, $"Fenster 900 × 700: Lineal sichtbar, Länge {ruler.Length:0}");
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        v = surface.Ruler!;
        Draw(pen, surface, AlongEdge(v.Edge(1), 40 / v.Zoom, 200 / v.Zoom, -6 / v.Zoom, 2 / v.Zoom));
        Check(page.Strokes[^1].Points.All(p => v.Edge(1).Distance(p.X, p.Y) < 0.05), "Kleines Fenster: Strich auf der Kante");
        editor.Undo();
        Shot(win, "lineal-10-kleines-fenster");
        win.Width = 1440;
        win.Height = 940;
        await Settle();
    }

    // --- Whiteboard Mode und Werkzeugrad ---

    private static async Task Whiteboard(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface)
    {
        var page = editor.Note.Pages[5];
        var tools = ToolSettingsOf(win);
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        pen.Tap(Find<Button>(editor, "WhiteboardButton"));
        pen.LeaveRange();
        await Settle();
        await WaitFor(() => overlay.ActualWidth > 0 && Math.Abs(overlay.ActualWidth - ((FrameworkElement)win.Content).ActualWidth) < 1);
        await Settle();
        Check(editor.IsWhiteboard && ruler.IsShown && ruler.MoveGripPoint is { } g && g.X > 0 && g.X < ruler.ActualWidth && g.Y > 0 && g.Y < ruler.ActualHeight,
            "Whiteboard Mode: Lineal bleibt eingeblendet und sichtbar");

        PlaceAtCenter(ruler, surface, 30);
        await Settle();
        var view = surface.Ruler!;
        var edge = view.Edge(-1);
        Draw(pen, surface, AlongEdge(edge, 60 / view.Zoom, 400 / view.Zoom, -8 / view.Zoom, 3 / view.Zoom));
        Check(page.Strokes[^1].Points.All(p => edge.Distance(p.X, p.Y) < 0.05) && !editor.IsWheelOpen, "Whiteboard: Strich an der Kante (30°)");
        Shot(win, "lineal-11-whiteboard");

        // Griff lange halten: kein Rad, kein Punkt; danach ziehen geht
        var strokes = page.Strokes;
        var pose = ruler.Pose;
        await LongPress(pen, ruler, ruler.MoveGripPoint!.Value);
        Check(!editor.IsWheelOpen && page.Strokes == strokes && ruler.Pose == pose, $"Verschiebegriff 0,9 s gehalten: kein Rad, kein Punkt (Rad {editor.IsWheelOpen}, Striche {page.Strokes.Length - strokes.Length}, Lage {ruler.Pose} statt {pose})");
        await LongPress(pen, ruler, ruler.RotateGripPoints[0]);
        Check(!editor.IsWheelOpen && page.Strokes == strokes && ruler.Pose == pose, "Drehgriff 0,9 s gehalten: kein Rad, kein Punkt");
        DragLine(pen, ruler, ruler.MoveGripPoint!.Value, ruler.MoveGripPoint!.Value + new Vector(-60, 40));
        Check(!editor.IsWheelOpen && page.Strokes == strokes && ruler.Pose != pose, "Whiteboard: Verschiebegriff zieht");

        // Langer Druck auf der Kante öffnet wie überall das Rad, ohne Punkt
        view = surface.Ruler!;
        edge = view.Edge(-1);
        var at = edge.Project(view.World(-150 / view.Zoom, 0).X, view.World(-150 / view.Zoom, 0).Y);
        await LongPress(pen, surface, new Point(at.X, at.Y));
        Check(editor.IsWheelOpen && page.Strokes == strokes, "Stift auf der Kante gehalten: Rad öffnet, kein Punkt");

        // Mitte → Feld mit Linealschalter; Schalter ändert weder Werkzeug noch Einstellungen, Rad bleibt offen
        var settings = WheelTools(tools);
        var wheel = overlay.Wheel;
        pen.Tap(wheel, ToolWheel.CenterPoint);
        await Settle();
        Check(overlay.DetailsOpen && overlay.RulerSwitch.IsVisible && overlay.RulerSwitch.IsChecked == true, "Mitte: Feld mit Linealschalter (an)");
        pen.Tap(overlay.RulerSwitch);
        pen.LeaveRange();
        await Settle();
        Check(!ruler.IsShown && surface.Ruler is null && editor.IsWheelOpen && overlay.DetailsOpen && WheelTools(tools) == settings && surface.Tool == InkTool.Pen,
            "Linealschalter aus: Lineal weg, Rad und Feld offen, Werkzeug und Einstellungen unverändert");
        Shot(win, "lineal-12-feld-aus");
        pen.Tap(overlay.RulerSwitch);
        pen.LeaveRange();
        await Settle();
        Check(ruler.IsShown && editor.IsWheelOpen && WheelTools(tools) == settings, "Linealschalter an: Lineal wieder da, Rad offen");
        Shot(win, "lineal-13-feld-an");
        // Tipp daneben schließt ohne Strich
        pen.Tap(overlay, new Point(overlay.ActualWidth - 30, overlay.ActualHeight - 30));
        pen.LeaveRange();
        await Settle();
        Check(!editor.IsWheelOpen && page.Strokes == strokes, "Tipp daneben: Rad zu, kein Strich");

        // Radierer gewählt: Mitte zeigt nur den Linealschalter
        await LongPress(pen, surface, new Point(100, 1000));
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Eraser));
        await Settle();
        await LongPress(pen, surface, new Point(100, 1000));
        pen.Tap(wheel, ToolWheel.CenterPoint);
        await Settle();
        Check(overlay.DetailsOpen && !overlay.ToolRows.IsVisible && overlay.RulerSwitch.IsVisible, "Radierer: Feld nur mit Linealschalter");
        Shot(win, "lineal-14-radierer-feld");
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Pen));
        await Settle();
        Check(!editor.IsWheelOpen && surface.Tool == InkTool.Pen, "Stift wieder gewählt");

        // Verlassen: Lineal bleibt, sichtbar
        editor.LeaveWhiteboard();
        await Settle();
        Check(!editor.IsWhiteboard && ruler.IsShown && ruler.MoveGripPoint is { } g2 && g2.X > 0 && g2.Y > 0 && g2.X < ruler.ActualWidth && g2.Y < ruler.ActualHeight,
            "Zurück in der normalen Ansicht: Lineal eingeblendet und sichtbar");
        PlaceAtCenter(ruler, surface, 0);
        await Settle();
        view = surface.Ruler!;
        Draw(pen, surface, AlongEdge(view.Edge(1), 40 / view.Zoom, 200 / view.Zoom, -6 / view.Zoom, 2 / view.Zoom));
        Check(page.Strokes[^1].Points.All(p => view.Edge(1).Distance(p.X, p.Y) < 0.05), "Nach dem Wechsel: Strich auf der Kante");
    }

    // --- Speichern, Wiederöffnen, Export ---

    private static async Task Persistence(MainWindow win, EditorView editor, FakePen pen, RulerOverlay ruler, InkSurface surface, string root)
    {
        var noteId = editor.Note.Id;
        var expected = editor.Note.Pages[5].Strokes.Select(s => (s.Kind, s.Argb, s.Width, Points: string.Join(";", s.Points))).ToList();
        await editor.SaveAllAsync();
        var json = string.Join("\n", Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check(!json.Contains("ruler", StringComparison.OrdinalIgnoreCase) && !json.Contains("lineal", StringComparison.OrdinalIgnoreCase), "Kein Lineal in den gespeicherten Dateien");
        win.Close();
        await Settle();
        var again = await Open(root);
        again.OpenNote(noteId);
        await Settle();
        var reopened = again.Editor!;
        var loaded = reopened.Note.Pages[5].Strokes.Select(s => (s.Kind, s.Argb, s.Width, Points: string.Join(";", s.Points))).ToList();
        Check(loaded.SequenceEqual(expected), $"Nach Wiederöffnen: {loaded.Count} Striche gleich (Art, Farbe, Breite, Punkte)");
        Check(!reopened.IsRulerShown && Find<RulerOverlay>(reopened, "Ruler").View is null, "Nach Wiederöffnen ist das Lineal aus (nicht gespeichert)");

        // Export: nur Striche, kein Lineal (Lineal ist eingeblendet, während exportiert wird)
        reopened.ShowRuler(true);
        await Settle();
        var store = new NoteStore(root);
        var file = Path.Combine(root, "..", "lineal-export.pdf");
        PdfExporter.Export(store, reopened.Note, file, withPaper: true);
        using var check = new TempStore();
        var exported = Importer.ImportAsNote(check.Store, file);
        using var renderer = new BackgroundRenderer(check.Store);
        var rendered = renderer.Render(exported.Id, exported.Pages[5], 1)!;
        var pose = Find<RulerOverlay>(reopened, "Ruler").Pose;
        var pageSize = reopened.Note.Pages[5];
        // Mitte des Lineals (Verschiebegriff) liegt nicht auf einem Strich: dort muss das PDF weiß sein
        var colour = TestFiles.At(rendered, pose.X / pageSize.Width, pose.Y / pageSize.Height);
        Check(colour == (255, 255, 255), $"PDF: an der Stelle des Lineals nur Papier {colour}");
        Shot(again, "lineal-15-wiedergeoeffnet");
        again.Close();
        await Settle();
    }

    // --- Hilfen ---

    /// <summary>Lineal mit der Mitte in die Mitte der Ansicht, unter dem gegebenen Winkel (direkter Aufruf).</summary>
    private static void PlaceAtCenter(RulerOverlay ruler, InkSurface surface, double angle)
    {
        var center = ruler.TranslatePoint(new Point(ruler.ActualWidth / 2, ruler.ActualHeight / 2), surface);
        ruler.SetPose(new RulerPose(center.X, center.Y, angle));
    }

    /// <summary>Werkzeug mit dem Stift antippen, wenn es nicht schon gewählt ist (ein zweiter Tipp öffnete sein Menü).</summary>
    private static async Task Choose(EditorView editor, FakePen pen, string name)
    {
        var button = Find<RadioButton>(editor, name);
        if (button.IsChecked == true) return;
        pen.Tap(button);
        pen.LeaveRange();
        await Settle();
    }

    /// <summary>Wo ein Punkt der Schreibfläche ankommt, wenn der Teststift ihn sendet: Er schneidet Fensterkoordinaten auf ganze Punkte ab.</summary>
    private static Point Sent(FakePen pen, MainWindow win, InkSurface surface, Point p)
    {
        var w = pen.Position(surface, p);
        return win.TranslatePoint(new Point((int)w.X, (int)w.Y), surface); // das Fenster ist die Wurzel, an die der Teststift sendet
    }

    /// <summary>Punkte entlang einer Kante, versetzt und zittrig, in Seiteneinheiten.</summary>
    private static List<Point> AlongEdge(RulerGuide edge, double from, double to, double offset, double wobble)
    {
        var points = new List<Point>();
        var n = Math.Max(8, (int)(Math.Abs(to - from) / 6));
        for (var i = 0; i <= n; i++)
        {
            var t = from + (to - from) * i / n;
            var o = offset + wobble * Math.Sin(i * 0.9);
            points.Add(new Point(edge.X + t * edge.DirX - o * edge.DirY, edge.Y + t * edge.DirY + o * edge.DirX));
        }
        return points;
    }

    private static List<Point> Wavy(Point a, Point b, double amplitude)
        => [.. Enumerable.Range(0, 31).Select(i => new Point(a.X + (b.X - a.X) * i / 30, a.Y + (b.Y - a.Y) * i / 30 + amplitude * Math.Sin(i * 0.8)))];

    /// <summary>Wie weit die Punkte eines Strichs von der Geraden durch Anfang und Ende abweichen (Seiteneinheiten).</summary>
    private static double Spread(InkStroke stroke)
    {
        var a = stroke.Points[0];
        var b = stroke.Points[^1];
        var length = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
        var guide = new RulerGuide(a.X, a.Y, (b.X - a.X) / length, (b.Y - a.Y) / length);
        return stroke.Points.Max(p => guide.Distance(p.X, p.Y));
    }

    /// <summary>Stift aufsetzen, Punkte der Schreibfläche abfahren, abheben.</summary>
    private static void Draw(FakePen pen, InkSurface surface, IReadOnlyList<Point> points)
    {
        var start = pen.Position(surface, points[0]);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        foreach (var p in points.Skip(1)) pen.Move(pen.Position(surface, p));
        pen.Up(pen.Position(surface, points[^1]));
        pen.LeaveRange();
    }

    /// <summary>Griff fassen und in Schritten ziehen (Koordinaten der Linealebene).</summary>
    private static void DragLine(FakePen pen, RulerOverlay ruler, Point from, Point to)
    {
        var start = pen.Position(ruler, from);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var i = 1; i <= 20; i++) pen.Move(pen.Position(ruler, from + (to - from) * i / 20));
        pen.Up(pen.Position(ruler, to));
        pen.LeaveRange();
    }

    /// <summary>Rechten Drehgriff fassen und auf einem Kreis um die Mitte bis zu den angegebenen Winkeln führen (WPF: im Uhrzeigersinn).</summary>
    private static void DragRotate(FakePen pen, RulerOverlay ruler, params double[] targets)
    {
        var center = ruler.MoveGripPoint!.Value;
        var grip = ruler.RotateGripPoints[1];
        var radius = (grip - center).Length;
        var current = Math.Atan2(grip.Y - center.Y, grip.X - center.X) * 180 / Math.PI;
        var start = pen.Position(ruler, grip);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        Point last = grip;
        foreach (var target in targets)
        {
            var delta = ((target - current) % 360 + 540) % 360 - 180;
            var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(delta) / 0.5));
            for (var i = 1; i <= steps; i++)
            {
                var a = (current + delta * i / steps) * Math.PI / 180;
                last = new Point(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
                pen.Move(pen.Position(ruler, last));
            }
            current += delta;
        }
        pen.Up(pen.Position(ruler, last));
        pen.LeaveRange();
    }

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

    private static Color PixelAt(MainWindow win, FrameworkElement target, Point inTarget)
    {
        var root = (FrameworkElement)win.Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var p = target.TransformToAncestor(root).Transform(inTarget);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) <= 3 && Math.Abs(a.G - b.G) <= 3 && Math.Abs(a.B - b.B) <= 3;

    private static ToolSettings ToolSettingsOf(MainWindow win)
        => (ToolSettings)typeof(MainWindow).GetField("_tools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;

    private static string WheelTools(ToolSettings tools) => string.Join("|", Enum.GetValues<InkKind>().Select(k => tools[k]));

    private static string Hashes(string root)
        => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("werkzeuge.json")).Order()
            .Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

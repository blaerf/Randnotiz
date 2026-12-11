using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Formerkennung (ab 0.17.0). Gezeichnet wird mit dem nachgebauten Stift (FakePen) über den echten WPF-Eingabeweg;
/// „ruhig halten“ heißt: nach der letzten Bewegung warten, ohne abzuheben. Menü und Schalter per Automation-Klick bzw. Stifttipp.
/// Alles simuliert unter Wine, kein Nachweis für Windows, das Surface, echtes Stiftzittern oder echten Druck.</summary>
internal static class ShapeUiTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "formen");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "formen-quellen")).FullName;
        var note = TestNotes.Mixed(new NoteStore(root), sources);
        // Seite 5 ist leer und ohne Muster.
        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var pen = new FakePen(win, onlyWhileSending: true);
        var surface = Find<InkSurface>(editor, "Surface");
        var tools = ToolSettingsOf(win);
        editor.ShowPage(5);
        await Settle();
        var page = editor.Note.Pages[5];

        Check(tools.Shapes && surface.RecognizeShapes && Find<CheckBox>(editor, "ShapesMenuSwitch").IsChecked == true, "Formerkennung ist anfangs an (Menüschalter an)");

        // Rechteck mit Halten → sauberes Rechteck; Rückgängig: erst freihändig zurück, dann weg
        await Draw(pen, surface, HandBox(100, 120, 300, 160), hold: true);
        Check(page.Strokes.Length == 1 && IsBox(page.Strokes[0], 100, 120, 300, 160), $"Rechteck gezeichnet und gehalten: sauberes Rechteck ({Describe(page.Strokes)})");
        Shot(win, "formen-1-rechteck");
        editor.Undo();
        await Settle();
        Check(page.Strokes.Length == 1 && !IsBox(page.Strokes[0], 100, 120, 300, 160, tolerance: 1), "Rückgängig: der freihändige Strich ist wieder da");
        editor.Undo();
        await Settle();
        Check(page.Strokes.Length == 0, "Zweites Rückgängig: Strich weg");

        // Ohne Halten bleibt alles, wie es gezeichnet wurde
        await Draw(pen, surface, HandBox(100, 120, 300, 160), hold: false);
        Check(page.Strokes.Length == 1 && !IsBox(page.Strokes[0], 100, 120, 300, 160, tolerance: 1), "Rechteck ohne Halten: bleibt freihändig");
        editor.Undo();

        // Gehalten, aber keine Form: Strich läuft weiter und bleibt ein einziger freihändiger Strich
        var wave = Enumerable.Range(0, 40).Select(i => new Point(100 + 8 * i, 400 + 30 * Math.Sin(i / 3.0))).ToList();
        await Draw(pen, surface, wave, hold: true, thenMore: [new Point(450, 420), new Point(480, 440)]);
        Check(page.Strokes.Length == 1 && page.Strokes[0].Points.Length >= 40, $"Wellenlinie gehalten: keine Form, Strich läuft weiter ({Describe(page.Strokes)})");
        editor.Undo();

        // Alle vier Schreibwerkzeuge: Form behält Werkzeug, Farbe und Stärke
        foreach (var (button, kind) in new[] { ("PencilTool", InkKind.Pencil), ("FountainTool", InkKind.Fountain), ("HighlighterTool", InkKind.Highlighter), ("PenTool", InkKind.Pen) })
        {
            Select(editor, button);
            await Settle();
            var (argb, width) = (surface.Argb, surface.StrokeWidth);
            await Draw(pen, surface, Circle(300, 400, 90), hold: true);
            var s = page.Strokes[^1];
            Check(s.Kind == kind && s.Argb == argb && s.Width == width && IsCircle(s, 300, 400, 90),
                $"{kind}: Kreis mit Werkzeug, Farbe und Stärke ({Describe([s])}; {s.Argb:X8}/{argb:X8}, {s.Width}/{width}, {Roundness(s)})");
        }
        Shot(win, "formen-2-kreise");
        Check(page.Strokes.Length == 4, "vier Kreise");

        // Linie und Dreieck
        await Draw(pen, surface, Wobbly(new Point(80, 700), new Point(500, 706)), hold: true);
        var line = page.Strokes[^1];
        Check(Math.Abs(line.Points[0].Y - line.Points[^1].Y) < 0.01 && line.Points.All(p => Math.Abs(p.Y - line.Points[0].Y) < 0.01), "Fast waagrechte Linie: genau waagrecht");
        await Draw(pen, surface, HandPolygon([new Point(150, 800), new Point(350, 800), new Point(250, 950)]), hold: true);
        Check(ShapeRecognizer.Recognize([.. page.Strokes[^1].Points.Select(p => ((double)p.X, (double)p.Y))])?.Kind == ShapeKind.Triangle
              && page.Strokes[^1].Points.Length > 100, "Dreieck gehalten: sauberes Dreieck");
        Shot(win, "formen-3-linie-dreieck");

        // Am Lineal: keine Umwandlung (ein Rückgängig nimmt den Strich ganz weg)
        editor.ShowRuler(true);
        await Settle();
        var count = page.Strokes.Length;
        var ruler = Find<RulerOverlay>(editor, "Ruler");
        // Wie im Linealtest: Lineal in die Mitte der Ansicht, Strich knapp außen an der Kante entlang
        var center = ruler.TranslatePoint(new Point(ruler.ActualWidth / 2, ruler.ActualHeight / 2), surface);
        ruler.SetPose(new RulerPose(center.X, center.Y, 0));
        await Settle();
        var view = surface.Ruler!;
        var edge = view.Edge(-1);
        var along = Enumerable.Range(0, 41).Select(i =>
        {
            var t = (60 + 340.0 * i / 40) / view.Zoom;
            var o = (-8 + 3 * Math.Sin(i * 0.9)) / view.Zoom;
            return new Point(edge.X + t * edge.DirX - o * edge.DirY, edge.Y + t * edge.DirY + o * edge.DirX);
        }).ToList();
        await Draw(pen, surface, along, hold: true);
        Check(page.Strokes.Length == count + 1 && page.Strokes[^1].Points.All(p => edge.Distance(p.X, p.Y) < 0.05), $"Am Lineal gehalten: ein Strich auf der Kante ({page.Strokes.Length - count})");
        editor.Undo();
        Check(page.Strokes.Length == count, "Am Lineal: ein Rückgängig nimmt ihn ganz weg (keine Form dazwischen)");
        editor.ShowRuler(false);
        await Settle();

        // Ausschalten über das Ansichtsmenü: gemerkt, gehaltenes Rechteck bleibt freihändig
        await TapMenu(editor, pen);
        Check(!tools.Shapes && !surface.RecognizeShapes && Find<CheckBox>(editor, "ShapesMenuSwitch").IsChecked == false
              && !Find<Popup>(editor, "MoreMenu").IsOpen, "Ansicht › Formen erkennen: aus, Menü zu");
        Check(!new ToolSettings(Path.Combine(root, "werkzeuge.json")).Shapes, "Aus ist in der Werkzeugdatei gemerkt");
        await Draw(pen, surface, HandBox(450, 820, 250, 150), hold: true);
        Check(!IsBox(page.Strokes[^1], 450, 820, 250, 150, tolerance: 1), "Ausgeschaltet: gehaltenes Rechteck bleibt freihändig");
        editor.Undo();

        // Whiteboard Mode: Schalter im Feld des Rads; Halten am Strichende formt, ohne das Rad zu öffnen
        editor.EnterWhiteboard();
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        await WaitFor(() => overlay.ActualWidth > 0 && Math.Abs(overlay.ActualWidth - ((FrameworkElement)win.Content).ActualWidth) < 1);
        await Settle();
        await LongPress(pen, surface, new Point(600, 300));
        Check(editor.IsWheelOpen, "Whiteboard: langer Druck öffnet das Rad");
        pen.Tap(overlay.Wheel, ToolWheel.CenterPoint);
        await Settle();
        Check(overlay.DetailsOpen && overlay.ShapesSwitch.IsVisible && overlay.ShapesSwitch.IsChecked == false, "Mitte: Feld mit Formschalter (aus)");
        pen.Tap(overlay.ShapesSwitch);
        pen.LeaveRange();
        await Settle();
        Check(tools.Shapes && surface.RecognizeShapes && editor.IsWheelOpen && Find<CheckBox>(editor, "ShapesMenuSwitch").IsChecked == true,
            "Formschalter an: gemerkt, Rad bleibt offen, Menüschalter folgt");
        Shot(win, "formen-4-feld");
        pen.Tap(overlay, new Point(overlay.ActualWidth - 30, overlay.ActualHeight - 30));
        pen.LeaveRange();
        await Settle();
        count = page.Strokes.Length;
        await Draw(pen, surface, HandBox(450, 820, 250, 150), hold: true);
        Check(!editor.IsWheelOpen && page.Strokes.Length == count + 1 && IsBox(page.Strokes[^1], 450, 820, 250, 150), "Whiteboard: Rechteck gehalten → Rechteck, kein Rad");
        Shot(win, "formen-5-whiteboard");
        editor.LeaveWhiteboard();
        await Settle();

        // Gespeichert wie jeder Strich
        await editor.SaveAllAsync();
        var saved = new NoteStore(root).Load(note.Id).Pages[5].Strokes;
        Check(saved.Length == page.Strokes.Length && saved.Zip(page.Strokes).All(x => x.First.Points.SequenceEqual(x.Second.Points)), "Formen gespeichert wie jeder andere Strich");
        pen.Dispose();
        win.Close();
        await Settle();
    }

    // --- Zeichnen ---

    /// <summary>Aufsetzen, Punkte abfahren, dann wahlweise 0,8 s ruhig halten (und danach weiterziehen), abheben.</summary>
    private static async Task Draw(FakePen pen, InkSurface surface, IReadOnlyList<Point> points, bool hold, IReadOnlyList<Point>? thenMore = null)
    {
        var start = pen.Position(surface, points[0]);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        foreach (var p in points.Skip(1)) pen.Move(pen.Position(surface, p));
        await Settle();
        if (hold) await Task.Delay(800);
        var last = points[^1];
        foreach (var p in thenMore ?? [])
        {
            pen.Move(pen.Position(surface, p));
            last = p;
        }
        pen.Up(pen.Position(surface, last));
        pen.LeaveRange();
        await Settle();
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

    private static async Task TapMenu(EditorView editor, FakePen pen)
    {
        pen.LeaveRange();
        Invoke(Find<Button>(editor, "MoreButton"));
        await Settle();
        Check(Find<Popup>(editor, "MoreMenu").IsOpen, "Ansichtsmenü offen");
        Invoke(Find<Button>(editor, "ShapesMenuButton"));
        await Settle();
    }

    private static void Invoke(Button button)
        => ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();

    // --- Nachgeahmte Hand ---

    private static List<Point> HandBox(double x, double y, double w, double h)
        => HandPolygon([new Point(x, y), new Point(x + w, y), new Point(x + w, y + h), new Point(x, y + h)]);

    /// <summary>Geschlossenes Vieleck in kleinen Schritten mit leichtem Zittern (bis 2 Einheiten), Ende knapp vor dem Anfang.</summary>
    private static List<Point> HandPolygon(Point[] corners)
    {
        var result = new List<Point>();
        for (var i = 0; i < corners.Length; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Length]);
            var steps = (int)Math.Ceiling((b - a).Length / 6);
            for (var s = 0; s < steps; s++) result.Add(a + (b - a) * s / steps);
        }
        result.RemoveRange(result.Count - 2, 2);
        return [.. result.Select((p, i) => new Point(p.X + 2 * Math.Sin(i * 1.3), p.Y + 2 * Math.Cos(i * 0.9)))];
    }

    private static List<Point> Circle(double cx, double cy, double r)
        => [.. Enumerable.Range(0, 60).Select(i => new Point(cx + (r + 2 * Math.Sin(i * 1.7)) * Math.Cos(i * Math.PI / 30), cy + (r + 2 * Math.Sin(i * 1.7)) * Math.Sin(i * Math.PI / 30)))];

    private static List<Point> Wobbly(Point a, Point b)
        => [.. Enumerable.Range(0, 41).Select(i => a + (b - a) * i / 40 + new Vector(0, 2 * Math.Sin(i * 1.1)))];

    // --- Prüfen ---

    /// <summary>Alle Punkte liegen genau auf dem Rand eines achsparallelen Rechtecks nahe dem erwarteten.</summary>
    private static bool IsBox(InkStroke s, double x, double y, double w, double h, double tolerance = 8)
    {
        var (l, t, r, b) = (s.Points.Min(p => p.X), s.Points.Min(p => p.Y), s.Points.Max(p => p.X), s.Points.Max(p => p.Y));
        if (Math.Abs(l - x) > tolerance || Math.Abs(t - y) > tolerance || Math.Abs(r - x - w) > tolerance || Math.Abs(b - y - h) > tolerance) return false;
        return s.Points.All(p => Math.Min(Math.Min(Math.Abs(p.X - l), Math.Abs(p.X - r)), Math.Min(Math.Abs(p.Y - t), Math.Abs(p.Y - b))) < 0.01);
    }

    /// <summary>Ohne den Schlusspunkt gemessen: Er wiederholt den Anfang und verschöbe die Mitte.</summary>
    private static bool IsCircle(InkStroke s, double cx, double cy, double r)
    {
        var points = s.Points.Skip(1).ToList();
        var (mx, my) = (points.Average(p => p.X), points.Average(p => p.Y));
        var radii = points.Select(p => Math.Sqrt((p.X - mx) * (p.X - mx) + (p.Y - my) * (p.Y - my))).ToList();
        return Math.Abs(mx - cx) < 6 && Math.Abs(my - cy) < 6 && Math.Abs(radii.Average() - r) < 6 && radii.Max() - radii.Min() < 0.5;
    }

    private static string Roundness(InkStroke s)
    {
        var points = s.Points.Skip(1).ToList();
        var (mx, my) = (points.Average(p => p.X), points.Average(p => p.Y));
        var radii = points.Select(p => Math.Sqrt((p.X - mx) * (p.X - mx) + (p.Y - my) * (p.Y - my))).ToList();
        return $"Mitte {mx:0.0},{my:0.0}, Radius {radii.Min():0.00}–{radii.Max():0.00}";
    }

    private static string Describe(IEnumerable<InkStroke> strokes)
        => string.Join(", ", strokes.Select(s => $"{s.Kind} {s.Points.Length} Punkte, {s.Points.Min(p => p.X):0}–{s.Points.Max(p => p.X):0} × {s.Points.Min(p => p.Y):0}–{s.Points.Max(p => p.Y):0}"));

    private static ToolSettings ToolSettingsOf(MainWindow win)
        => (ToolSettings)typeof(MainWindow).GetField("_tools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

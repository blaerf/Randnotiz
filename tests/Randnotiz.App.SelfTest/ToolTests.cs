using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.App;
using Randnotiz.Core;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Bleistift, Füller, Textmarker: Leiste, Menü, gemerkte Einstellungen, Schließen ohne Strich (ab 0.7.0).
/// Die Eingaben sind simuliert (Wine); Druckgefühl und Verzögerung prüft das nur ein echter Surface Pen.</summary>
internal static class ToolTests
{
    private static readonly string[] Buttons = ["PenTool", "PencilTool", "FountainTool", "HighlighterTool"];

    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "werkzeuge");
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        var menu = Find<Popup>(editor, "PenMenu");

        // Leiste: vier große Knöpfe, jeder wählt sein Werkzeug
        foreach (var (name, kind) in Buttons.Zip(Enum.GetValues<InkKind>()))
        {
            var button = Find<RadioButton>(editor, name);
            Check(button.IsEnabled && button.ActualHeight >= 48 && button.ActualWidth >= 48, name + " ist groß genug");
            Select(editor, name);
            Check(surface.Tool == InkTool.Pen && surface.Kind == kind, name + " schreibt als " + kind);
        }
        Shot(win, "werkzeuge-1-leiste");

        // Ein Strich mit jedem Werkzeug in seinen Startwerten
        var y = 120f;
        foreach (var (name, kind) in Buttons.Zip(Enum.GetValues<InkKind>()))
        {
            Select(editor, name);
            Wave(surface, y += 110);
            var s = Page(editor).Strokes[^1];
            var d = ToolSettings.Ranges[kind].Default;
            Check(s.Kind == kind && s.Argb == d.Argb && Math.Abs(s.Width - d.WidthMm * 96 / 25.4) < 0.01, name + ": Startwerte im Strich");
        }
        var pressures = Page(editor).Strokes.Select(s => (s.Kind, Min: s.Points.Min(p => p.Pressure), Max: s.Points.Max(p => p.Pressure))).ToList();
        Check(pressures[0] is { Min: < 0.05f, Max: > 0.95f }, "Stift: Druck wirkt voll (0 bis 1)");
        Check(pressures[1] is { Min: > 0.28f and < 0.32f, Max: > 0.68f and < 0.72f }, "Bleistift: Druck wirkt schwach");
        Check(pressures[2] is { Min: > 0.15f and < 0.2f, Max: > 0.8f and < 0.85f }, "Füller: Druck wirkt mittel");
        Check(pressures[3] is { Min: 0.5f, Max: 0.5f }, "Textmarker: Druck ab Start aus");
        await Task.Delay(1200); // Seitenvorschau
        Shot(win, "werkzeuge-2-alle-startwerte");

        // Bleistift einstellen: Farbe einmal antippen schließt das Menü, danach direkt schreiben
        Select(editor, "PencilTool");
        await OpenMenu(editor, "PencilTool");
        Check(Find<TextBlock>(editor, "PenMenuTitle").Text == "Bleistift einstellen", "Menü zeigt den Bleistift");
        Find<Slider>(editor, "WidthSlider").Value = 1.2;
        Find<Slider>(editor, "OpacitySlider").Value = 55;
        await Settle();
        Check(menu.IsOpen, "Regler lassen das Menü offen");
        Shot((FrameworkElement)menu.Child, "werkzeuge-3-bleistiftmenue");
        TapSwatch(editor, 3); // Violett
        Check(!menu.IsOpen, "eine Farbe antippen schließt das Menü");
        var before = Page(editor).Strokes;
        Wave(surface, 800);
        var pencil = Page(editor).Strokes[^1];
        Check(Page(editor).Strokes.Length == before.Length + 1, "direkt danach schreiben ergibt genau einen Strich");
        Check(pencil is { Kind: InkKind.Pencil, Argb: 0x8C5B3CC4 } && Math.Abs(pencil.Width - 1.2 * 96 / 25.4) < 0.01, "neuer Strich hat Farbe, Stärke, Deckkraft");
        Check(before.SequenceEqual(Page(editor).Strokes.Take(before.Length)), "ältere Striche bleiben dieselben");

        // Stiftdruck ausschalten ist eine fertige Auswahl
        await OpenMenu(editor, "PencilTool");
        var pressure = Find<CheckBox>(editor, "PressureSwitch");
        pressure.IsChecked = false;
        pressure.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!menu.IsOpen, "Stiftdruck umschalten schließt das Menü");
        Wave(surface, 850);
        Check(Page(editor).Strokes[^1].Points.All(p => p.Pressure == 0.5f), "Bleistift ohne Druck gleich breit");

        // Menü offen, dann aufs Blatt: schließt nur, kein Strich, kein Radieren
        await OpenMenu(editor, "PencilTool");
        var count = Page(editor).Strokes.Length;
        Wave(surface, 900);
        Check(!menu.IsOpen && Page(editor).Strokes.Length == count, "Antippen des Blatts schließt das Menü ohne Strich");
        Wave(surface, 900);
        Check(Page(editor).Strokes.Length == count + 1, "der nächste Strich schreibt wieder");

        // Getrennte Einstellungen beim Wechsel
        Select(editor, "PenTool");
        Check(surface.Argb == 0xFF000000 && surface.UsePressure, "Stift behält seine eigenen Werte");
        Select(editor, "PencilTool");
        Check(surface.Argb == 0x8C5B3CC4 && !surface.UsePressure, "Bleistift bekommt seine Werte zurück");
        await OpenMenu(editor, "PencilTool");
        Check(Math.Abs(Find<Slider>(editor, "WidthSlider").Value - 1.2) < 1e-9 && Find<Slider>(editor, "OpacitySlider").Value == 55
              && ((RadioButton)Find<WrapPanel>(editor, "Swatches").Children[3]).IsChecked == true && pressure.IsChecked == false, "Menü zeigt die Werte des Bleistifts");
        TapSwatch(editor, 3); // dieselbe Farbe noch einmal
        Check(!menu.IsOpen && surface.Argb == 0x8C5B3CC4, "die schon gewählte Farbe antippen schließt ebenfalls");

        // Füller und Textmarker umstellen; Textmarker mit Druck
        Select(editor, "FountainTool");
        await OpenMenu(editor, "FountainTool");
        TapSwatch(editor, 4); // Rot
        Select(editor, "HighlighterTool");
        await OpenMenu(editor, "HighlighterTool");
        Check(Find<Slider>(editor, "WidthSlider").Maximum == 12, "Textmarker hat seinen eigenen Bereich für die Stärke");
        pressure.IsChecked = true;
        pressure.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Wave(surface, 1000);
        var marker = Page(editor).Strokes[^1];
        Check(marker.Kind == InkKind.Highlighter && marker.Points.Select(p => p.Pressure).Distinct().Count() > 10, "Textmarker mit eingeschaltetem Druck");

        // Radieren, Rückgängig
        var withMarker = Page(editor).Strokes;
        surface.Begin(InkTool.Eraser, [new(305, 0, .5f)], default); // wie das umgedrehte Stiftende
        surface.Continue([new(305, 1100, .5f)], default);
        surface.FinishInput();
        Check(Page(editor).Strokes.Length > withMarker.Length, "Radierer teilt die Striche");
        Check(Page(editor).Strokes.Where(s => !withMarker.Contains(s)).All(s => withMarker.Any(o => o.Kind == s.Kind && o.Argb == s.Argb && o.Width == s.Width)), "Reste behalten Werkzeug, Farbe, Stärke");
        await Task.Delay(1200);
        Shot(win, "werkzeuge-4-radiert");
        Click(win, "UndoButton");
        Check(Page(editor).Strokes.SequenceEqual(withMarker), "Rückgängig stellt die Striche wieder her");

        // Ansichtsmenü: jeder Eintrag schließt
        var more = Find<Popup>(editor, "MoreMenu");
        Find<Button>(editor, "MoreButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(more.IsOpen, "Ansichtsmenü offen");
        var zoomIn = ((StackPanel)((Border)more.Child).Child).Children.OfType<Button>().First();
        zoomIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!more.IsOpen, "Vergrößern schließt das Ansichtsmenü");
        // Direkt wieder öffnen geht: Die Sperre gilt nur, wenn ein Tipp das Menü von selbst geschlossen hat.
        Find<Button>(editor, "MoreButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        ((StackPanel)((Border)more.Child).Child).Children.OfType<Button>().ElementAt(2).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!more.IsOpen, "Ganze Seite schließt das Ansichtsmenü");

        // Neustart: letztes Werkzeug und alle Einstellungen sind wieder da
        var id = editor.Note.Id;
        var strokes = Page(editor).Strokes;
        await win.CloseEditorAsync();
        win.Close();
        var (win2, editor2) = await OpenNewNote(root);
        var surface2 = Find<InkSurface>(editor2, "Surface");
        Check(Find<RadioButton>(editor2, "HighlighterTool").IsChecked == true && surface2.Kind == InkKind.Highlighter && surface2.UsePressure, "nach Neustart: Textmarker mit Druck");
        Select(editor2, "PencilTool");
        Check(surface2.Argb == 0x8C5B3CC4 && !surface2.UsePressure && Math.Abs(surface2.StrokeWidth - 1.2 * 96 / 25.4) < 0.01, "nach Neustart: Bleistift wie eingestellt");
        Select(editor2, "FountainTool");
        Check(surface2.Argb == 0xFFE5383B, "nach Neustart: Füller rot");
        await win2.CloseEditorAsync();
        win2.OpenNote(id);
        await Settle();
        var reopened = Page(win2.Editor!).Strokes;
        Check(reopened.Length == strokes.Length && reopened.Zip(strokes).All(p => p.First.Id == p.Second.Id && p.First.Kind == p.Second.Kind
              && p.First.Argb == p.Second.Argb && p.First.Width == p.Second.Width && p.First.Points.SequenceEqual(p.Second.Points)), "nach Neustart: alle Striche vollständig");
        await Task.Delay(1200);
        Shot(win2, "werkzeuge-5-nach-neustart");
        await win2.CloseEditorAsync();
        win2.Close();

        await ToolbarAfterWriting(Path.Combine(dir, "werkzeuge-stift"));
        await HighlighterOverlap(Path.Combine(dir, "werkzeuge-textmarker"));
    }

    /// <summary>Textmarker gleicher Farbe dunkeln sich nie ab: weder gekreuzte Striche noch Reste nach dem Radieren
    /// (Surface-Befund zu 0.7.0: nach dem Radieren wurde der überlappte Bereich dunkler).</summary>
    private static async Task HighlighterOverlap(string root)
    {
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        Select(editor, "HighlighterTool");
        void Draw(params InkPoint[] points)
        {
            surface.Begin(InkTool.Pen, [points[0]], default);
            surface.Continue(points.Skip(1), default);
            surface.FinishInput();
        }
        IEnumerable<InkPoint> Line(float x0, float y0, float x1, float y1)
            => Enumerable.Range(0, 41).Select(i => new InkPoint(x0 + (x1 - x0) * i / 40, y0 + (y1 - y0) * i / 40, .5f));
        Draw([.. Line(100, 200, 500, 200)]);
        Draw([.. Line(300, 100, 300, 300)]);
        Draw([.. Line(100, 400, 400, 400), .. Line(400, 406, 100, 406)]); // hin und zurück in einem Zug
        await Settle();
        Check(Page(editor).Strokes.Length == 3 && Page(editor).Strokes.All(s => s.Kind == InkKind.Highlighter), "drei Textmarker-Striche");
        Shot(win, "werkzeuge-6-textmarker-gekreuzt");
        var single = Pixel(surface, 450, 200);
        Check(single.R > 240 && single.B < 200, "Textmarker ist gelb durchscheinend: " + single);
        Check(Near(Pixel(surface, 300, 200), single), "gekreuzte Textmarker bleiben gleich hell: " + Pixel(surface, 300, 200));
        Check(Near(Pixel(surface, 200, 403), single), "Hin und zurück bleibt gleich hell: " + Pixel(surface, 200, 403));

        var count = Page(editor).Strokes.Length;
        surface.Begin(InkTool.Eraser, [new(330, 350, .5f)], default); // wie das umgedrehte Stiftende
        surface.Continue([new(330, 460, .5f)], default);
        surface.FinishInput();
        await Settle();
        Check(Page(editor).Strokes.Length >= count + 1, "Radierer teilt den Textmarker");
        Check(Near(Pixel(surface, 200, 403), single), "nach dem Radieren bleibt die Überlappung gleich hell: " + Pixel(surface, 200, 403));
        Check(Pixel(surface, 330, 403) is { R: > 250, G: > 250, B: > 250 }, "radierte Stelle ist weiß");
        Shot(win, "werkzeuge-7-textmarker-radiert");
        Click(win, "UndoButton");
        await Settle();
        Check(Page(editor).Strokes.Length == count && Near(Pixel(surface, 330, 403), single), "Rückgängig stellt den Textmarker her");
        await win.CloseEditorAsync();
        win.Close();
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) <= 3 && Math.Abs(a.G - b.G) <= 3 && Math.Abs(a.B - b.B) <= 3;

    /// <summary>Farbe des Blatts an einer Stelle in Seiteneinheiten, so wie sie im Fenster erscheint (mit Zoom).</summary>
    private static Color Pixel(InkSurface surface, double x, double y)
    {
        var root = (FrameworkElement)VisualTreeHelper.GetChild(Window.GetWindow(surface)!, 0);
        var at = surface.TransformToAncestor(root).Transform(new Point(x, y));
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var pixel = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)at.X, (int)at.Y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    /// <summary>Mit dem nachgebauten Stift: nach einem Strich mit jedem Werkzeug wirkt der erste Tipp auf die Leiste.</summary>
    private static async Task ToolbarAfterWriting(string root)
    {
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        using (var pen = new FakePen(win))
        {
            var y = 150.0;
            foreach (var name in Buttons)
            {
                // Erst weg vom Werkzeug: Ein Tipp auf das schon gewählte öffnet sonst sein Menü.
                pen.Tap(Find<RadioButton>(editor, "EraserTool"));
                pen.Tap(Find<RadioButton>(editor, name));
                Check(Find<RadioButton>(editor, name).IsChecked == true, "Stift: ein Tipp wählt " + name);
                var count = Page(editor).Strokes.Length;
                var start = pen.Position(surface, new Point(100, y));
                pen.Hover(start);
                pen.Down(start);
                pen.PressMessage(start);
                for (var x = 110; x <= 300; x += 10) pen.Move(pen.Position(surface, new Point(x, y)));
                pen.Up(pen.Position(surface, new Point(300, y)));
                pen.LeaveRange();
                Check(Page(editor).Strokes.Length == count + 1 && Page(editor).Strokes[^1].Kind == surface.Kind, "Stift: Strich mit " + name);
                await Task.Delay(200);
                pen.Tap(Find<RadioButton>(editor, "EraserTool"));
                Check(surface.Tool == InkTool.Eraser, "Stift: nach " + name + " wählt der erste Tipp den Radierer");
                y += 80;
            }
        }
        await win.CloseEditorAsync();
        win.Close();
    }

    /// <summary>Zweiter Tipp auf das gewählte Werkzeug, wie in Program.CheckPenMenu.</summary>
    private static async Task OpenMenu(EditorView editor, string name)
    {
        var button = Find<RadioButton>(editor, name);
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(Find<Popup>(editor, "PenMenu").IsOpen, "zweiter Tipp öffnet das Menü von " + name);
    }

    /// <summary>Ein Tipp auf ein Farbfeld: erst gewählt, dann Click (so liefert WPF es). Das Menü ist ein eigenes Fenster,
    /// dort kann der nachgebaute Stift nicht tippen.</summary>
    private static void TapSwatch(EditorView editor, int index)
    {
        var swatch = (RadioButton)Find<WrapPanel>(editor, "Swatches").Children[index];
        swatch.IsChecked = true;
        swatch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static async Task<(MainWindow, EditorView)> OpenNewNote(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        win.CreateNote();
        await Settle();
        return (win, win.Editor!);
    }
}

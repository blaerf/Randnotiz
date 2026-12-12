using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.App;
using Randnotiz.Core;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Bis 0.6.0 bekam jeder angetippte Knopf einen roten Rahmen, weil er dabei den Tastaturfokus erhält.
/// Hier wird mit dem nachgebauten Stift getippt und das Bild nach roten Punkten durchsucht.
/// Mit der Tastatur muss der Fokus dagegen weiterhin sichtbar sein.</summary>
internal static class FocusFrameTests
{
    /// <summary>Die Farbe der bisherigen Rahmen (#D9480F).</summary>
    private static readonly Color OldFrame = Color.FromRgb(0xD9, 0x48, 0x0F);

    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "rahmen");
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1400, Height = 900, Left = 0, Top = 0 };
        win.Show();
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");

        using (var pen = new FakePen(win))
        {
            await ToolsAfterDrawing(win, editor, surface, pen);
            await PageList(win, editor, pen);
        }
        // Ohne nachgebauten Stift: Solange er angemeldet ist, baut Wine das Menüfenster nicht auf.
        await PenMenu(editor);
        using (var pen = new FakePen(win))
        {
            await Keyboard(win, editor, pen);

            pen.Tap(Find<Button>(editor, "BackButton"));
            await WaitFor(() => win.Library is not null);
            win.CreateNote();
            await Settle();
            pen.Tap(Find<Button>(win.Editor!, "BackButton"));
            await WaitFor(() => win.Library is not null);
            await NoteSelection(win, pen);
        }
        win.Close();
    }

    /// <summary>Erster Tipp auf die Leiste nach dem Schreiben: Werkzeug wechselt, Auswahl ist sichtbar, kein roter Rahmen.</summary>
    private static async Task ToolsAfterDrawing(MainWindow win, EditorView editor, InkSurface surface, FakePen pen)
    {
        var eraser = Find<RadioButton>(editor, "EraserTool");
        var hand = Find<RadioButton>(editor, "HandTool");
        Draw(pen, surface, 150);
        pen.Tap(eraser);
        await Settle();
        Shot(win, "rahmen-1-radierer-nach-tipp");
        Check(surface.Tool == InkTool.Eraser, "Rahmen: erster Tipp nach dem Schreiben wählt den Radierer");
        Check(eraser.IsKeyboardFocused, "Rahmen: der angetippte Knopf hat den Tastaturfokus (so entstand der Rahmen)");
        Check(RedPoints(win) == 0, "Rahmen: kein roter Rahmen nach dem Tipp (rote Punkte: " + RedPoints(win) + ")");
        Check(Chosen(eraser), "Rahmen: gewähltes Werkzeug ist farbig hinterlegt");
        Check(!HasFocusFrame(eraser), "Rahmen: kein Tastaturrahmen nach Stifttipp (zuletzt benutzt: " + InputManager.Current.MostRecentInputDevice?.GetType().Name  + ", Zugriffstasten unterstreichen: " + SystemParameters.KeyboardCues + ")");

        Draw(pen, surface, 400);
        pen.Tap(hand);
        await Settle();
        Check(surface.Tool == InkTool.Hand && Chosen(hand) && !Chosen(eraser),
            "Rahmen: Werkzeugwechsel zeigt nur das neue Werkzeug als gewählt");
        Check(RedPoints(win) == 0, "Rahmen: kein roter Rahmen nach dem Werkzeugwechsel");
        pen.Tap(Find<RadioButton>(editor, "PenTool"));
        Draw(pen, surface, 600);
        pen.Tap(Find<Button>(editor, "UndoButton"));
        await Settle();
        Check(Page(editor).Strokes.Length == 1, "Rahmen: erster Tipp auf Rückgängig wirkt"); // Radierer traf nichts
        Check(RedPoints(win) == 0, "Rahmen: kein roter Rahmen nach Rückgängig");
    }

    /// <summary>Seitenleiste: Die gewählte Seite behält ihren grünen Ring, auch wenn sie den Fokus hat.</summary>
    private static async Task PageList(MainWindow win, EditorView editor, FakePen pen)
    {
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(Find<Button>(editor, "AddPageButton"))).Invoke();
        await Settle();
        Check(editor.Note.Pages.Count == 2, "Rahmen: zweite Seite angelegt");
        var list = Find<ListBox>(editor, "PageList");
        var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        pen.Tap(first);
        await Settle();
        Shot(win, "rahmen-2-seitenleiste");
        Check(editor.PageIndex == 0, "Rahmen: Tipp auf die erste Seite öffnet sie");
        Check(RingOf(first) == Brush("Accent"), "Rahmen: gewählte Seite hat den grünen Ring");
        Check(RedPoints(win) == 0, "Rahmen: kein roter Ring in der Seitenleiste");
    }

    /// <summary>Stiftmenü: Die gewählte Farbe bleibt grün umrandet.</summary>
    private static async Task PenMenu(EditorView editor)
    {
        // Zweiter Tipp auf den gewählten Stift, wie in Program.CheckPenMenu
        var penTool = Find<RadioButton>(editor, "PenTool");
        penTool.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        penTool.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        var menu = Find<Popup>(editor, "PenMenu");
        Check(menu.IsOpen, "Rahmen: zweiter Tipp auf den Stift öffnet das Menü");
        var swatch = (RadioButton)Find<WrapPanel>(editor, "Swatches").Children[2];
        // Das Menü ist ein eigenes Fenster, dort kann der nachgebaute Stift nicht tippen.
        // Ein Tipp gibt dem Farbfeld den Fokus und wählt es, also genau das hier:
        swatch.Focus();
        swatch.IsChecked = true;
        await Settle();
        var card = (FrameworkElement)menu.Child;
        await WaitFor(() => card.ActualWidth > 0);
        Shot(card, "rahmen-3-stiftmenue");
        Check(RedPoints(card) == 0, "Rahmen: kein roter Ring um die gewählte Farbe");
        Check(RingOf(swatch) == Brush("Accent"), "Rahmen: gewählte Farbe ist grün umrandet");
        menu.IsOpen = false;
        ((RadioButton)Find<WrapPanel>(editor, "Swatches").Children[0]).IsChecked = true;
        await Settle();
    }

    /// <summary>Tastatur: Fokus wandert mit Tab, ist sichtbar und Leertaste löst aus.</summary>
    private static async Task Keyboard(MainWindow win, EditorView editor, FakePen pen)
    {
        var eraser = Find<RadioButton>(editor, "EraserTool");
        System.Windows.Input.Keyboard.Focus(Find<RadioButton>(editor, "PenTool"));
        FakeKeyboard.Press(win, Key.Tab);
        await Settle();
        var focused = System.Windows.Input.Keyboard.FocusedElement as FrameworkElement;
        Shot((FrameworkElement)VisualTreeHelper.GetChild(win, 0), "rahmen-4-tastatur");
        Check(focused is not null && focused != Find<RadioButton>(editor, "PenTool"), "Rahmen: Tab bewegt den Fokus (jetzt: " + Describe(focused) + ")");
        Check(focused is not null && HasFocusFrame(focused), "Rahmen: Tastaturfokus ist sichtbar");
        Check(RedPoints(win) == 0, "Rahmen: Tastaturfokus ist nicht rot");

        System.Windows.Input.Keyboard.Focus(eraser);
        FakeKeyboard.Press(win, Key.Space);
        await Settle();
        Check(Find<InkSurface>(editor, "Surface").Tool == InkTool.Eraser, "Rahmen: Leertaste wählt das Werkzeug mit Fokus");
        Check(HasFocusFrame(eraser), "Rahmen: Fokus auf dem Werkzeug ist sichtbar");
        Shot((FrameworkElement)VisualTreeHelper.GetChild(win, 0), "rahmen-5-tastatur-werkzeug");

        // Danach mit dem Stift tippen: Der Tastaturrahmen verschwindet wieder
        pen.Tap(Find<RadioButton>(editor, "PenTool"));
        await Settle();
        Check(!HasFocusFrame(Find<RadioButton>(editor, "PenTool")), "Rahmen: nach einem Stifttipp kein Tastaturrahmen mehr");
    }

    /// <summary>Übersicht: Ausgewählte Notizen sind grün, ohne roten Rahmen.</summary>
    private static async Task NoteSelection(MainWindow win, FakePen pen)
    {
        var library = win.Library!;
        await WaitFor(() => Find<ItemsControl>(library, "Notes").Items.Count == 2);
        pen.Tap(Find<Button>(library, "SelectButton"));
        await Settle();
        var tiles = ObjectTests.Descendants<Button>(Find<ItemsControl>(library, "Notes")).Where(b => b.ActualHeight >= 70).ToList();
        pen.Tap(tiles[0]);
        await Settle();
        Shot(win, "rahmen-6-auswahl-kacheln");
        Check(RingOf(tiles[0]) == Brush("Accent") && RingOf(tiles[1]) != Brush("Accent"), "Rahmen: ausgewählte Kachel ist grün umrandet");
        Check(RedPoints(win) == 0, "Rahmen: kein roter Rahmen an der ausgewählten Kachel");

        pen.Tap(Find<RadioButton>(library, "ListChoice"));
        await Settle();
        var rows = ObjectTests.Descendants<Button>(Find<ItemsControl>(library, "Notes")).Where(b => b.ActualHeight >= 70).ToList();
        pen.Tap(rows[1]);
        await Settle();
        Shot(win, "rahmen-7-auswahl-liste");
        Check(rows.All(r => RingOf(r) == Brush("Accent")), "Rahmen: beide Zeilen als gewählt erkennbar");
        Check(RedPoints(win) == 0, "Rahmen: kein roter Rahmen in der Liste");
        pen.Tap(Find<RadioButton>(library, "GridChoice"));
        pen.Tap(Find<Button>(library, "StopSelectingButton"));
        await Settle();
    }

    private static void Draw(FakePen pen, InkSurface surface, double y)
    {
        var start = pen.Position(surface, new Point(100, y));
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var x = 110; x <= 300; x += 10) pen.Move(pen.Position(surface, new Point(x, y)));
        pen.Up(pen.Position(surface, new Point(300, y)));
        pen.LeaveRange();
    }

    /// <summary>Trägt das Element einen Rahmen für Tastaturbedienung, von Randnotiz oder von WPF selbst?</summary>
    private static bool HasFocusFrame(UIElement element) =>
        KeyboardFocusFrame.Target == element
        || AdornerLayer.GetAdornerLayer(element)?.GetAdorners(element)?.Any(a => a.GetType().Name == "FocusVisualAdorner") == true;

    private static string Describe(FrameworkElement? e) => e is null ? "nichts" : $"{e.GetType().Name} {e.Name} {AutomationPropertiesName(e)}";
    private static string AutomationPropertiesName(DependencyObject e) => System.Windows.Automation.AutomationProperties.GetName(e);

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    /// <summary>Hintergrund des Kastens „Back“ in der Vorlage des Knopfs.</summary>
    /// <summary>Gewählt wie ein WinUI-Umschaltknopf: Akzentfläche, unter dem Stift die hellere Stufe (ab 0.21.1).</summary>
    private static bool Chosen(Control c) => BackgroundOf(c) == Brush("Accent") || BackgroundOf(c) == Brush("AccentHover");

    private static Brush BackgroundOf(Control c) => ((Border)c.Template.FindName("Back", c)).Background;

    /// <summary>Rand von „Ring“ oder „Back“, je nachdem, was die Vorlage hat.</summary>
    private static Brush RingOf(Control c) => ((c.Template.FindName("Ring", c) ?? c.Template.FindName("Back", c)) as Border)!.BorderBrush;

    /// <summary>Zählt Punkte in der Farbe der alten Rahmen. Bewertet wird das ganze Fenster samt Rahmen für Tastaturbedienung.</summary>
    private static int RedPoints(Window win) => RedPoints((FrameworkElement)VisualTreeHelper.GetChild(win, 0));

    private static int RedPoints(FrameworkElement root)
    {
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var pixels = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
        bmp.CopyPixels(pixels, bmp.PixelWidth * 4, 0);
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (Math.Abs(pixels[i + 2] - OldFrame.R) < 30 && Math.Abs(pixels[i + 1] - OldFrame.G) < 30 && Math.Abs(pixels[i] - OldFrame.B) < 30) count++;
        return count;
    }

    private static void ShotOf(FrameworkElement root, string name) => Shot(root, name);
}

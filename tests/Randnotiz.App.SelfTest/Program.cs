// Bedient die echte Oberfläche einmal komplett durch: anlegen, schreiben, radieren, Undo,
// importieren, speichern, schließen, neu öffnen, exportieren. Legt Bildschirmfotos im Ordner args[0] ab.
// Punkte mit Druck gehen hier direkt an die Schreibfläche; nur PenToolbarTests nutzt einen nachgebauten Stift.
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using SkiaSharp;

namespace Randnotiz.App.SelfTest;

public static class Program
{
    private static string _out = "";
    private static readonly List<Exception> _unhandled = [];

    [STAThread]
    public static int Main(string[] args)
    {
        _out = Path.GetFullPath(args.Length > 0 ? args[0] : "selftest");
        if (Directory.Exists(_out) && Directory.EnumerateFileSystemEntries(_out).Any()) { Console.WriteLine("Ausgabeordner ist nicht leer: " + _out); return 2; }
        Directory.CreateDirectory(_out);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Randnotiz;component/Theme.xaml", UriKind.Relative) });
        var code = 1;
        app.Startup += async (_, _) =>
        {
            app.DispatcherUnhandledException += (_, a) => { a.Handled = true; _unhandled.Add(a.Exception); };
            // Ein Tooltip ist ein eigenes Fenster und scheitert unter Wine am Testtablett (PenContexts.Enable). Ab 0.20.0 haben auch
            // Rückgängig und Wiederholen einen Tooltip und werden in vielen Tests angetippt; darum für alle Läufe unterdrückt.
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => e.Handled = true));
            if (args.Length > 1 && args[1] == "werkzeuge")
            {
                // Schneller Lauf nur für die Schreibwerkzeuge
                try { await ToolTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "papier")
            {
                // Schneller Lauf nur für Papier-Vorlagen und Versionsanzeige
                try { await PaperUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "lasso")
            {
                // Schneller Lauf nur für Lasso, Verschieben, Kopieren und Einfügen
                try { await LassoUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "ziehen")
            {
                // Schneller Lauf für das Ziehen (ab 0.18.0): Ordner und Notizen, Reihenfolge beim PDF-Export, Seiten
                try { File.WriteAllBytes(Path.Combine(_out, "Skript.pdf"), TestFiles.Pdf()); await FolderTests.Run(_out); await ExportTests.Run(_out); await PageOrderUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "seiten")
            {
                // Schneller Lauf nur für Umsortieren und Duplizieren von Seiten
                try { await PageOrderUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "lineal")
            {
                // Lineal (ab 0.16.0), mit Whiteboard Mode; braucht wie dieser einen Fenstermanager
                try { await RulerUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "formen")
            {
                // Formerkennung (ab 0.17.0), mit Whiteboard Mode; braucht wie dieser einen Fenstermanager
                try { await ShapeUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "aussehen")
            {
                // Fluent-Design hell und dunkel (ab 0.21.0) mit Fotos; Menüfotos brauchen wie der Whiteboard Mode einen Fenstermanager
                try { await ThemeUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "werkzeugrad")
            {
                // Werkzeugrad statt Leiste (ab 0.20.0), mit Whiteboard Mode; braucht wie dieser einen Fenstermanager
                try { await WheelModeUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "whiteboard")
            {
                // Whiteboard Mode; braucht einen Fenstermanager (wine-lauf.sh startet Openbox) und läuft deshalb immer als eigener Lauf
                try { await WhiteboardUiTests.Run(_out); await RulerUiTests.Run(_out); await ShapeUiTests.Run(_out); await WheelModeUiTests.Run(_out); await ThemeUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "papierkorb")
            {
                // Schneller Lauf nur für den Papierkorb (ab 0.12.0)
                try { await TrashUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "bilder")
            {
                // Schneller Lauf nur für Drehen und Zuschneiden von Bildern (ab 0.14.0)
                try { await ImageEditUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
                app.Shutdown();
                return;
            }
            if (args.Length > 1 && args[1] == "rahmen")
            {
                // Schneller Lauf nur für die Rahmen-Prüfung
                try { await FocusFrameTests.Run(_out); code = 0; Console.WriteLine("SELFTEST OK"); }
                catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e); }
                app.Shutdown();
                return;
            }
            try { await Run(); await CloseTests.Run(_out); await PenToolbarTests.Run(_out); await ObjectTests.Run(_out); await FolderTests.Run(_out); await BackupTests.Run(_out); await ExportTests.Run(_out); await FocusFrameTests.Run(_out); await ToolTests.Run(_out); await PaperUiTests.Run(_out); await LassoUiTests.Run(_out); await PageOrderUiTests.Run(_out); await TrashUiTests.Run(_out); await ImageEditUiTests.Run(_out); Check(_unhandled.Count == 0, "kein unbehandelter Fehler: " + string.Join(" | ", _unhandled.Select(x => x.Message))); code = 0; Console.WriteLine("SELFTEST OK"); }
            catch (Exception e) { Console.WriteLine("SELFTEST FEHLER\n" + e + "\nUnbehandelt: " + string.Join("\n", _unhandled)); }
            app.Shutdown();
        };
        app.Run();
        return code;
    }

    private static async Task Run()
    {
        var store = new NoteStore(Path.Combine(_out, "data"));
        var pdf = Path.Combine(_out, "Skript.pdf");
        var jpg = Path.Combine(_out, "Foto.jpg");
        File.WriteAllBytes(pdf, TestFiles.Pdf());
        File.WriteAllBytes(jpg, TestFiles.Image(800, 500, SKEncodedImageFormat.Jpeg));

        var win = new MainWindow(store) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        Shot(win, "1-uebersicht-leer");

        // Leere Notiz, schreiben mit wechselndem Druck
        Click(win, "NewButton");
        await Settle();
        var ed = win.Editor!;
        var surface = Find<InkSurface>(ed, "Surface");
        Wave(surface, 200);
        Wave(surface, 400);
        Check(Page(ed).Strokes.Length == 2, "zwei Striche");
        Check(Page(ed).Strokes[0].Points.Select(p => p.Pressure).Distinct().Count() > 10, "Druckwerte bleiben erhalten");

        // Radieren und Rückgängig über den sichtbaren Knopf
        Select(ed, "EraserTool");
        Check(surface.Tool == InkTool.Eraser, "Radierer gewählt");
        surface.Begin(InkTool.Eraser, [new(400, 100, .5f)], default);
        surface.Continue([new(400, 600, .5f)], default);
        surface.FinishInput();
        Check(Page(ed).Strokes.Length == 4, "Radierer teilt beide Striche");
        await Settle();
        Shot(win, "2-radiert");
        Click(win, "UndoButton");
        Check(Page(ed).Strokes.Length == 2, "Rückgängig stellt Striche her");
        Select(ed, "PenTool");
        await CheckPenMenu(win, ed);

        // Import in die geöffnete Notiz
        await win.ImportIntoOpenAsync(jpg);
        Check(ed.Note.Pages.Count == 2 && ed.PageIndex == 1 && Page(ed).Background!.Kind == BackgroundKind.Image, "Grafik eingefügt");
        var importing = win.ImportIntoOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        foreach (var item in win.Picker!.Items) item.IsSelected = true;
        await Settle();
        ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(win.Picker, "ConfirmButton"))).Invoke();
        await importing;
        Check(ed.Note.Pages.Count == 6, "PDF eingefügt");
        Check(ed.Note.Pages.Skip(2).Select(p => p.Background!.PageIndex).SequenceEqual([0, 1, 2, 3]), "Seitenreihenfolge");
        for (var i = 0; i < 4; i++)
        {
            await WaitFor(() => ed.BackgroundReady);
            Wave(surface, 120);
            await Settle();
            Shot(win, $"3-pdf-seite-{i + 1}");
            if (i < 3) Find<ListBox>(ed, "PageList").SelectedIndex++;
        }

        // Automatisch speichern (ohne Zutun), dann schließen
        await WaitFor(() => Find<TextBlock>(ed, "Status").Text == "Gespeichert");
        Check(store.Load(ed.Note.Id).Pages[5].Strokes.Length == 1, "automatisch gespeichert");
        Find<TextBox>(ed, "TitleBox").Text = "Mathe: Übung 1";
        var id = ed.Note.Id;
        var before = ed.Note.Pages.Select(p => p.Strokes.Sum(s => s.Points.Length)).ToList();
        Check(await win.CloseEditorAsync(), "Notiz geschlossen");

        // Import aus der Übersicht erstellt eine neue Notiz
        await win.ImportAsNoteAsync(pdf);
        Check(win.Editor!.Note.Title == "Skript" && win.Editor.Note.Pages.Count == 4, "Import als neue Notiz");
        await win.CloseEditorAsync();
        var library = win.Library!;
        await WaitFor(() => Find<ItemsControl>(library, "Notes").Items.Count == 2);
        await Task.Delay(1500); // Vorschaubilder
        Shot(win, "4-uebersicht");
        await CheckLibrary(win, library);
        win.Close();
        Check(!win.IsVisible, "Fenster geschlossen");

        // Neues Fenster, neuer Speicher: alles noch da
        var store2 = new NoteStore(store.Root);
        var win2 = new MainWindow(store2) { WindowState = WindowState.Normal, Width = 960, Height = 1000, Left = 0, Top = 0 };
        win2.Show();
        win2.OpenNote(id);
        var again = win2.Editor!;
        Check(again.Note.Title == "Mathe: Übung 1", "Titel erhalten");
        Check(again.Note.Pages.Select(p => p.Strokes.Sum(s => s.Points.Length)).SequenceEqual(before), "alle Punkte erhalten");
        await WaitFor(() => again.BackgroundReady);
        await Settle();
        Shot(win2, "5-wieder-geoeffnet-hochformat");
        again.ShowPage(2);
        await WaitFor(() => again.BackgroundReady);
        await Settle();
        Shot(win2, "6-pdf-hochformat");

        // Export
        var export = Path.Combine(_out, "export.pdf");
        Check(await win2.ExportOpenAsync(export), "Export");
        var check = Importer.ImportAsNote(store2, export);
        Check(check.Pages.Count == 6, "Export hat alle Seiten");
        using (var r = new BackgroundRenderer(store2))
        {
            var img = r.Render(check.Id, check.Pages[2], 1)!;
            Check(TestFiles.Near((255, 0, 0), TestFiles.At(img, .02, .02)), "Vorlage im Export");
            var dark = Enumerable.Range(0, img.Bgra.Length / 4).Count(i => img.Bgra[i * 4] < 80 && img.Bgra[i * 4 + 1] < 80 && img.Bgra[i * 4 + 2] < 80);
            Check(dark > 200, "Striche im Export");
        }

        // Letzte Änderung und sofort schließen: darf nicht verloren gehen
        again.ShowPage(1);
        Wave(Find<InkSurface>(again, "Surface"), 300);
        win2.Close();
        await WaitFor(() => !win2.IsVisible);
        Check(new NoteStore(store.Root).Load(id).Pages[1].Strokes.Length == 1, "Strich direkt vor dem Schließen gespeichert");
    }

    private static async Task CheckPenMenu(MainWindow win, EditorView ed)
    {
        var pen = Find<RadioButton>(ed, "PenTool");
        var menu = Find<Popup>(ed, "PenMenu");
        var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        pen.RaiseEvent(press);
        pen.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(menu.IsOpen, "zweiter Tipp auf Stift öffnet die Einstellungen");
        Find<Slider>(ed, "WidthSlider").Value = 2.5;
        ((RadioButton)Find<WrapPanel>(ed, "Swatches").Children[1]).IsChecked = true;
        await Settle();
        Shot((FrameworkElement)menu.Child, "2b-stiftmenue");
        Find<CheckBox>(ed, "PressureSwitch").IsChecked = false;

        var surface = Find<InkSurface>(ed, "Surface");
        var count = Page(ed).Strokes.Length;
        Wave(surface, 600);
        Check(!menu.IsOpen && Page(ed).Strokes.Length == count, "Antippen des Blatts schließt das Menü, ohne zu schreiben");
        Wave(surface, 600);
        var stroke = Page(ed).Strokes[^1];
        Check(stroke.Argb == 0xFF0B47D9 && Math.Abs(stroke.Width - 2.5 / 25.4 * 96) < 0.01, "Farbe und Strichstärke übernommen");
        Check(stroke.Points.All(p => p.Pressure == 0.5f), "ohne Stiftdruck bleibt die Breite gleich");
        await Task.Delay(1500); // Seitenvorschau
        Shot(win, "2c-ohne-stiftdruck");
        Click(win, "UndoButton");
        Find<CheckBox>(ed, "PressureSwitch").IsChecked = true;
        Find<Slider>(ed, "WidthSlider").Value = 0.5;
        ((RadioButton)Find<WrapPanel>(ed, "Swatches").Children[0]).IsChecked = true;
    }

    private static async Task CheckLibrary(MainWindow win, LibraryView library)
    {
        var notes = Find<ItemsControl>(library, "Notes");
        var search = Find<TextBox>(library, "SearchBox");
        search.Text = "skr";
        Check(notes.Items.Count == 1, "Suche findet Titel ohne Rücksicht auf Groß und Klein");
        search.Text = "gibt es nicht";
        Check(notes.Items.Count == 0 && Find<TextBlock>(library, "Empty").IsVisible, "Suche ohne Treffer");
        search.Clear();
        Find<RadioButton>(library, "ListChoice").IsChecked = true;
        await Settle();
        Shot(win, "4b-liste");
        Find<RadioButton>(library, "GridChoice").IsChecked = true;

        var browse = (BrowseView)((ContentControl)win.FindName("Host")).Content;
        Find<RadioButton>(browse, "RecentItem").IsChecked = true;
        Check(notes.Items.Count == 2, "Zuletzt verwendet zeigt neue Notizen");
        Find<RadioButton>(browse, "SettingsItem").IsChecked = true;
        await Settle();
        var settings = (SettingsView)Find<ContentControl>(browse, "Section").Content;
        Check(Find<Button>(settings, "BackupButton").IsEnabled && Find<Button>(settings, "RestoreButton").IsEnabled, "Sicherung ist erreichbar");
        Shot(win, "4c-einstellungen");
        browse.ShowNotes();
        Check(Find<ContentControl>(browse, "Section").Content == library, "zurück zur Übersicht");
        Find<RadioButton>(browse, "AllItem").IsChecked = true;
    }

    internal static NotePage Page(EditorView ed) => ed.Note.Pages[ed.PageIndex];

    internal static void Wave(InkSurface s, float y)
    {
        s.Begin(InkTool.Pen, [new(80, y, 0)], default);
        s.Continue(Enumerable.Range(1, 200).Select(i => new InkPoint(80 + i * 3, y + 60 * MathF.Sin(i / 12f), i / 200f)), default);
        s.FinishInput();
    }

    internal static T Find<T>(FrameworkElement root, string name) where T : class => root.FindName(name) as T ?? throw new Exception("Nicht gefunden: " + name);

    internal static void Click(MainWindow win, string name)
    {
        var view = (FrameworkElement?)win.Editor ?? win.Library!;
        var b = Find<Button>(view, name);
        Check(b.IsEnabled && b.ActualHeight >= 48, name + " ist bedienbar und groß genug");
        ((IInvokeProvider)new ButtonAutomationPeer(b)).Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    internal static void Select(EditorView ed, string name) => ((ISelectionItemProvider)new RadioButtonAutomationPeer(Find<RadioButton>(ed, name))).Select();

    internal static async Task Settle()
    {
        await Task.Delay(250);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Ziehen nach kurzem Halten (ab 0.18.0): aufsetzen, ruhig halten, in kleinen Schritten zum Ziel, dort abheben.
    /// Mit <paramref name="hold"/> false ohne Pause: dann darf nichts gezogen werden. Ein Finger meldet weder Schweben noch Mausdruck.</summary>
    internal static async Task HoldAndDrag(FakePen pen, FrameworkElement from, FrameworkElement to, Point? inTarget = null, bool hold = true, bool finger = false, Action? beforeUp = null)
    {
        var a = pen.Position(from, new Point(from.ActualWidth / 2, from.ActualHeight / 2));
        var b = pen.Position(to, inTarget ?? new Point(to.ActualWidth / 2, to.ActualHeight / 2));
        if (!finger) pen.Hover(a);
        pen.Down(a);
        if (!finger) pen.PressMessage(a);
        if (hold) await Task.Delay(900);
        const int Steps = 12;
        for (var i = 1; i <= Steps; i++)
        {
            pen.Move(a + (b - a) * i / Steps);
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

    internal static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200; i++) { if (done()) return; await Task.Delay(50); }
        throw new Exception("Zeitüberschreitung");
    }

    internal static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("Fehlgeschlagen: " + what);
        Console.WriteLine("ok  " + what);
    }

    internal static void Shot(Window w, string name) => Shot((FrameworkElement)w.Content, name);

    /// <summary>Foto des ganzen X-Bildschirms samt Menüs (eigene Fenster). Macht wine-lauf.sh von außen; läuft der Test
    /// ohne diesen Helfer, gibt es nach kurzer Wartezeit eben kein Foto.</summary>
    internal static async Task ScreenPhoto(string name)
    {
        var request = Path.Combine(_out, name + ".foto-bitte");
        File.WriteAllText(request, "");
        for (var i = 0; i < 40 && File.Exists(request); i++) await Task.Delay(100);
        if (File.Exists(request)) { File.Delete(request); Console.WriteLine("    (kein Bildschirmfoto: " + name + ")"); }
    }

    /// <summary>Foto während des Ziehens (ab 0.18.0): Rahmen, Linie und Beschriftung liegen in der Adorner-Ebene des Fensters,
    /// die <see cref="Shot(Window, string)"/> nicht mit aufnimmt. Prüft zugleich, dass sie zu sehen sind.</summary>
    internal static void ShotWhileDragging(Window w, string name)
    {
        var frame = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        Check(ObjectTests.Descendants<System.Windows.Documents.Adorner>(frame).Any(a => a.GetType().Name == "DragAdorner"), name + ": Ziehen ist zu sehen");
        Shot(frame, name);
    }

    /// <summary>Deckkraft, wie sie zu sehen ist: das Element mit allen Vorfahren.</summary>
    internal static double SeenOpacity(DependencyObject element)
    {
        var opacity = 1.0;
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement ui) opacity *= ui.Opacity;
        return opacity;
    }

    internal static void Shot(FrameworkElement root, string name)
    {
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var f = File.Create(Path.Combine(_out, name + ".png"));
        enc.Save(f);
    }
}

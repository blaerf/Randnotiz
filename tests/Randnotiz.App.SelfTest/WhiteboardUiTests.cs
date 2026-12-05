using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Whiteboard Mode (ab 0.11.0). Einstieg, Werkzeugwahl, X, Lasche und Ziehen bedient der nachgebaute Stift (FakePen);
/// Striche zeichnet er ebenfalls, nur das Radieren mit dem Stiftende geht direkt an die Schreibfläche (der Teststift kann nicht
/// umgedreht werden). Tipps, die ein Menü öffnen (zweiter Tipp, Pfeil), und die Wahl im Menü gehen als Click-Ereignis an den
/// Knopf: Unter Wine baut sich ein Menüfenster nicht auf, wenn es ein Tipp des Teststifts öffnet (PenContexts.Enable wirft,
/// wie in PaperUiTests beschrieben).
/// Alles simuliert unter Wine, kein Nachweis für Windows oder das Surface.</summary>
internal static class WhiteboardUiTests
{
    private const uint Red = 0xE5383B;

    private static bool _noToolTips;

    public static async Task Run(string dir)
    {
        // Mit Fenstermanager erscheinen Tooltips beim Schweben des Teststifts. Ein Tooltip ist ein eigenes Fenster und scheitert
        // unter Wine am Testtablett (PenContexts.Enable). Für diesen Test werden sie deshalb unterdrückt.
        if (!_noToolTips)
        {
            _noToolTips = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => e.Handled = true));
        }
        var root = Path.Combine(dir, "whiteboard");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "whiteboard-quellen")).FullName;
        var note = TestNotes.Mixed(new NoteStore(root), sources);
        // Seiten: 0 PDF, 1 liniert mit allen Werkzeugen, 2 Bild, 3 kariert mit Objekten, 4 klein gepunktet, 5 leer
        var before = Hashes(root);
        var contentBefore = note.Pages.Select(TestNotes.Content).ToList();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var pen = new FakePen(win, onlyWhileSending: true);

        await EnterAndLeaveOnEveryPage(win, editor, pen);
        await editor.SaveAllAsync();
        Check(Hashes(root) == before, "Nur Ansicht wechseln (alle sechs Seiten) ändert keine Inhaltsdatei");
        Check(editor.Note.Pages.Select(TestNotes.Content).SequenceEqual(contentBefore), "Seiteninhalte nach dem Wechseln unverändert");

        await ToolsAndMenus(win, editor, pen);
        await DragAndDock(win, editor, pen);
        await WritingOnAllKindsOfPages(win, editor, pen);

        // Letzter Strich unmittelbar vor dem Verlassen, dann sofort schließen
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        if (!Bar(editor).Collapsed) pen.Tap(Bar(editor).Grip);
        Check(Find<WhiteboardOverlay>(editor, "Whiteboard").Dock == BarDock.Right && Bar(editor).Collapsed, "rechts angedockt und eingeklappt");
        var count = Page(editor).Strokes.Length;
        surface.Begin(InkTool.Pen, [new(100, 900, .5f)], default);
        surface.Continue(Enumerable.Range(1, 40).Select(i => new InkPoint(100 + i * 10, 900, .5f)), default);
        Invoke(Bar(editor).CloseButton); // der Strich ist noch nicht abgesetzt
        Check(!editor.IsWhiteboard && Page(editor).Strokes.Length == count + 1, "X übernimmt den noch nicht abgesetzten Strich");
        var expected = editor.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).ToList();
        pen.Dispose();
        win.Close();
        await WaitFor(() => !win.IsVisible);

        // Neustart: App beginnt normal, Leiste kommt erst mit dem Whiteboard Mode zurück
        var saved = new WhiteboardSettings(Path.Combine(root, "whiteboard.json")).Bar;
        Check(saved is { Dock: BarDock.Right, Collapsed: true }, $"Leistenzustand gespeichert ({saved})");
        var win2 = await Open(root);
        Check(win2.Library is not null && win2.Editor is null && win2.WindowStyle == WindowStyle.SingleBorderWindow, "nach Neustart: Übersicht in normalem Fenster");
        win2.OpenNote(note.Id);
        await Settle();
        var again = win2.Editor!;
        Check(!again.IsWhiteboard && Find<Border>(again, "Header").IsVisible, "geöffnete Notiz zeigt die normale Ansicht");
        Check(again.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(expected), "nach Neustart: alle Bearbeitungen aus dem Whiteboard Mode erhalten");
        var pen2 = new FakePen(win2, onlyWhileSending: true);
        await EnterWithPen(win2, again, pen2);
        var overlay = Find<WhiteboardOverlay>(again, "Whiteboard");
        Check(overlay.Dock == BarDock.Right && overlay.Bar.Collapsed && overlay.Bar.IsVertical, "nach Neustart: rechts angedockt und eingeklappt wiederhergestellt");
        CheckOnScreen(overlay, "nach Neustart");
        pen2.Tap(overlay.Bar.Grip);
        Check(!overlay.Bar.Collapsed, "Lasche klappt nach dem Neustart wieder aus");
        pen2.Tap(overlay.Bar.CloseButton);
        await Settle();

        // Alle PDF-Exportarten aus dem Editor: Striche aus dem Whiteboard Mode drin, keine Bedienelemente
        foreach (var withPaper in new[] { true, false })
        {
            var file = Path.Combine(dir, $"whiteboard-export-{(withPaper ? "mit" : "ohne")}.pdf");
            Check(await win2.ExportOpenAsync(file, withPaper), $"Export aus dem Editor (Muster: {withPaper})");
            var exported = Importer.ImportAsNote(new NoteStore(Path.Combine(dir, "whiteboard-pruefung")), file);
            Check(exported.Pages.Count == again.Note.Pages.Count, "Export hat alle Seiten");
            CheckExportedBlankPage(dir, exported, again.Note.Pages.Count - 1, withPaper);
        }
        pen2.Dispose();
        win2.Close();
        await WaitFor(() => !win2.IsVisible);

        // Exporte wie aus der Übersicht: gemeinsame PDF (mit einer zweiten Notiz) und eine PDF je Notiz, jeweils mit und ohne Muster
        var store = new NoteStore(root);
        var other = new Note { Title = "Zweite", Pages = { new NotePage() } };
        store.Save(other);
        var summaries = store.List().OrderBy(n => n.Id == note.Id ? 0 : 1).ToList();
        foreach (var withPaper in new[] { true, false })
        {
            var label = withPaper ? "mit" : "ohne";
            var together = Path.Combine(dir, $"whiteboard-gemeinsam-{label}.pdf");
            var result = NoteExport.Together(store, summaries, together, overwrite: false, CancellationToken.None, withPaper);
            var joint = Importer.ImportAsNote(new NoteStore(Path.Combine(dir, "whiteboard-pruefung")), together);
            Check(result.Created.Count == 1 && joint.Pages.Count == expected.Count + 1, $"gemeinsame PDF ({label} Muster): alle Seiten beider Notizen");
            CheckExportedBlankPage(dir, joint, expected.Count - 1, withPaper);
            var folder = Directory.CreateDirectory(Path.Combine(dir, $"whiteboard-je-notiz-{label}")).FullName;
            var separate = NoteExport.Separately(store, NoteExport.Plan(summaries, folder, replaceExisting: false), _ => { }, CancellationToken.None, withPaper);
            Check(separate.Created.Count == 2 && separate.Failed.Count == 0, $"je Notiz eine PDF ({label} Muster)");
            var own = Importer.ImportAsNote(new NoteStore(Path.Combine(dir, "whiteboard-pruefung")), separate.Created.First(f => Path.GetFileName(f).StartsWith("Gemischt")));
            CheckExportedBlankPage(dir, own, expected.Count - 1, withPaper);
        }
        Check(Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories).All(f => new FileInfo(f).Length > 0), "alle PDFs geschrieben");

        // Sicherung und Wiederherstellung in einen leeren Ordner; die Leistenlage gehört nicht dazu
        var backup = Path.Combine(dir, "whiteboard.randnotiz");
        BackupWriter.Write(store, new FolderStore(store), backup);
        var restoredStore = new NoteStore(Path.Combine(dir, "whiteboard-wiederhergestellt"));
        using (var session = RestoreSession.Open(restoredStore, new FolderStore(restoredStore), backup))
            session.Apply(new Dictionary<Guid, bool>());
        Check(restoredStore.Load(note.Id).Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(expected), "Sicherung/Wiederherstellung erhält alle Bearbeitungen");
        Check(!File.Exists(Path.Combine(restoredStore.Root, "whiteboard.json")), "Leistenlage ist nicht in der Sicherung");
    }

    /// <summary>Auf jeder Seitenart hinein und wieder heraus: gleiche Seite, gleiche Maße, nur die Leiste als Bedienoberfläche.</summary>
    private static async Task EnterAndLeaveOnEveryPage(MainWindow win, EditorView editor, FakePen pen)
    {
        var surface = Find<InkSurface>(editor, "Surface");
        var button = Find<Button>(editor, "WhiteboardButton");
        Check(button.IsVisible && button.ActualHeight >= 56 && (string)button.Content == "Whiteboard Mode", "Schaltfläche „Whiteboard Mode“ in der Notiz sichtbar");
        var names = new[] { "PDF-Seite", "linierte Seite", "Bildseite", "karierte Seite mit Objekten", "kleine gepunktete Seite", "leere Seite" };
        for (var i = 0; i < names.Length; i++)
        {
            editor.ShowPage(i);
            await WaitFor(() => editor.BackgroundReady);
            var page = editor.Note.Pages[i];
            await EnterWithPen(win, editor, pen);
            Check(editor.PageIndex == i && surface.Page == page && surface.Width == page.Width && surface.Height == page.Height,
                $"{names[i]}: Whiteboard Mode zeigt dieselbe Seite in denselben Maßen");
            CheckOnlyBar(win, editor, names[i]);
            if (i is 0 or 3 or 5)
            {
                await WaitFor(() => editor.BackgroundReady);
                await Task.Delay(300);
                Shot(win, $"wb-1-seite-{i + 1}");
                await ScreenPhoto($"wb-1-seite-{i + 1}");
            }
            pen.Tap(Bar(editor).CloseButton);
            await Settle();
            Check(!editor.IsWhiteboard && editor.PageIndex == i && surface.Page == page && Find<Border>(editor, "Header").IsVisible
                && Find<Border>(editor, "Sidebar").IsVisible && Find<ListBox>(editor, "PageList").SelectedIndex == i
                && win.WindowStyle == WindowStyle.SingleBorderWindow && win.WindowState == WindowState.Normal,
                $"{names[i]}: X führt zur selben Seite in der normalen Ansicht zurück, Fenster wie vorher");
        }

        // Aus „Auswählen“ mit Auswahl und aus „Objekte“: Die Leiste übernimmt das zuletzt benutzte Schreibwerkzeug
        editor.ShowPage(1);
        Select(editor, "SelectTool");
        surface.SelectStrokes(editor.Note.Pages[1].Strokes.Take(2).Select(s => s.Id));
        await EnterWithPen(win, editor, pen);
        Check(surface.Tool == InkTool.Pen && surface.SelectedStrokes.Count == 0 && !Find<Border>(editor, "SelectionBar").IsVisible,
            "aus „Auswählen“: Auswahl aufgehoben, Schreibwerkzeug aktiv, keine Hinweisleiste");
        Check(Bar(editor).Selected == surface.Kind, "Leiste zeigt das aktive Werkzeug");
        pen.Tap(Bar(editor).CloseButton);
        await Settle();
        editor.ShowPage(3);
        Select(editor, "ObjectTool");
        await EnterWithPen(win, editor, pen);
        Check(surface.Tool == InkTool.Pen && !Find<Border>(editor, "ObjectBar").IsVisible, "aus „Objekte“: Schreibwerkzeug aktiv, keine Objektleiste");
        pen.Tap(Bar(editor).CloseButton);
        await Settle();
    }

    private static async Task ToolsAndMenus(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var bar = Bar(editor);
        var surface = Find<InkSurface>(editor, "Surface");
        var menu = Find<Popup>(editor, "PenMenu");
        var page = Page(editor);
        var strokes = page.Strokes.Length;

        // Das schon gewählte Werkzeug zuletzt, damit der erste Tipp auf jedes Feld wirklich ein erster ist.
        foreach (var kind in Enum.GetValues<InkKind>().OrderBy(k => k == bar.Selected))
        {
            Check(bar.ToolButton(kind).ActualWidth >= 48 && bar.ToolButton(kind).ActualHeight >= 56 && bar.ArrowButton(kind).ActualWidth >= 28,
                $"{EditorView.ToolName(kind)}: Feld {bar.ToolButton(kind).ActualWidth:0} × {bar.ToolButton(kind).ActualHeight:0}, Pfeil {bar.ArrowButton(kind).ActualWidth:0} × {bar.ArrowButton(kind).ActualHeight:0}");
            pen.Tap(bar.ToolButton(kind));
            Check(surface.Kind == kind && bar.Selected == kind && !menu.IsOpen, $"{EditorView.ToolName(kind)}: erster Tipp wählt, ohne Menü (Werkzeug {surface.Kind}, Leiste {bar.Selected}, Menü offen {menu.IsOpen}, Maus gefangen von {Mouse.Captured?.GetType().Name ?? "niemand"})");
            Invoke(bar.ToolButton(kind));
            Check(menu.IsOpen && Find<TextBlock>(editor, "PenMenuTitle").Text == EditorView.ToolName(kind) + " einstellen"
                && menu.PlacementTarget == bar.FieldFor(kind), $"{EditorView.ToolName(kind)}: zweiter Tipp öffnet die gewohnten Einstellungen am Feld (offen {menu.IsOpen}, {Find<TextBlock>(editor, "PenMenuTitle").Text}, am Feld {menu.PlacementTarget == bar.FieldFor(kind)})");
            TapPageBesideMenu(pen, editor);
            Check(!menu.IsOpen && page.Strokes.Length == strokes, $"{EditorView.ToolName(kind)}: Tipp aufs Blatt schließt das Menü ohne Strich (Menü offen {menu.IsOpen}, Striche {page.Strokes.Length - strokes} neu, Taste {Mouse.LeftButton})");
        }

        // Pfeil eines anderen Werkzeugs: wählt es und öffnet sofort seine Einstellungen
        Invoke(bar.ArrowButton(InkKind.Pen));
        Check(menu.IsOpen && surface.Kind == InkKind.Pen && Find<TextBlock>(editor, "PenMenuTitle").Text == "Stift einstellen", "Pfeil am Stift öffnet die Stifteinstellungen");
        Invoke(bar.ArrowButton(InkKind.Fountain));
        Check(menu.IsOpen && surface.Kind == InkKind.Fountain && bar.Selected == InkKind.Fountain && Find<TextBlock>(editor, "PenMenuTitle").Text == "Füller einstellen",
            "Pfeil am Füller bei offenem Stiftmenü: Füller gewählt, sein Menü offen");
        await Settle();
        Shot((FrameworkElement)menu.Child, "wb-2-fuellermenue");
        await ScreenPhoto("wb-2-fuellermenue");

        // Regler lassen offen, Farbe schließt
        Find<Slider>(editor, "WidthSlider").Value = 2.0;
        Find<Slider>(editor, "OpacitySlider").Value = 80;
        Check(menu.IsOpen, "Regler (Stärke, Deckkraft) lassen das Menü offen");
        var swatch = Find<WrapPanel>(editor, "Swatches").Children.Cast<RadioButton>().First(s => (uint)s.Tag == Red);
        swatch.IsChecked = true;
        swatch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!menu.IsOpen, "Farbwahl schließt das Menü");
        Check(surface.Argb == (0xCCu << 24 | Red) && Math.Abs(surface.StrokeWidth - 2.0 * 96 / 25.4) < 0.01, "Füller: Farbe, Stärke und Deckkraft übernommen");
        Check(((SolidColorBrush)StripeOf(bar, InkKind.Fountain)).Color == InkSurface.ToColor(0xCCu << 24 | Red), "Farbstreifen des Füllers zeigt die neue Farbe");

        // Stiftdruck aus schließt; dann wieder an
        Invoke(bar.ArrowButton(InkKind.Fountain));
        Check(menu.IsOpen, "Pfeil am gewählten Füller öffnet sein Menü");
        var pressure = Find<CheckBox>(editor, "PressureSwitch");
        pressure.IsChecked = false;
        pressure.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!menu.IsOpen && !surface.UsePressure, "Stiftdruck aus: übernommen, Menü zu");
        Invoke(bar.ArrowButton(InkKind.Fountain));
        pressure.IsChecked = true;
        pressure.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(!menu.IsOpen && surface.UsePressure, "Stiftdruck wieder an");
        Invoke(bar.ArrowButton(InkKind.Fountain));
        Check(menu.IsOpen, "Pfeil öffnet");
        Invoke(bar.ArrowButton(InkKind.Fountain));
        Check(!menu.IsOpen, "zweiter Tipp auf denselben Pfeil schließt das Menü");
        Check(page.Strokes.Length == strokes, "Bedienen der Leiste und der Menüs erzeugt keinen Strich");

        // Schreiben mit dem Füller: erster Stiftkontakt nach dem Menü schreibt
        DrawWithPen(pen, surface, 150);
        var fountain = page.Strokes[^1];
        Check(page.Strokes.Length == strokes + 1 && fountain.Kind == InkKind.Fountain && fountain.Argb == (0xCCu << 24 | Red), "Strich mit dem Füller in den neuen Einstellungen");
        Check(fountain.Points.Length > 5, "Stiftpunkte kommen an");

        // Die Einstellungen gelten auch in der normalen Ansicht (gleiche Werkzeugeinstellungen)
        pen.Tap(bar.CloseButton);
        await Settle();
        Check(Find<RadioButton>(editor, "FountainTool").IsChecked == true && surface.Argb == (0xCCu << 24 | Red), "normale Ansicht: Füller mit denselben Einstellungen");
        await EnterWithPen(win, editor, pen);
    }

    private static async Task DragAndDock(MainWindow win, EditorView editor, FakePen pen)
    {
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        var bar = overlay.Bar;
        var surface = Find<InkSurface>(editor, "Surface");
        var page = Page(editor);
        var strokes = page.Strokes.Length;
        var tool = surface.Kind;
        double W = overlay.ActualWidth, H = overlay.ActualHeight;
        Check(W >= 1000 && H >= 700, $"Leistenebene füllt den Bildschirm ({W:0} × {H:0})");
        Check(overlay.Dock == BarDock.Top && !bar.IsVertical, "Startlage: oben angedockt, waagerecht");
        Shot(win, "wb-3-oben-start");
        await ScreenPhoto("wb-3-oben-start");

        // Frei in die Mitte
        Drag(pen, overlay, new Point(W / 2, H / 2));
        Check(overlay.Dock == BarDock.None && !bar.IsVertical, "frei in der Mitte, waagerecht");
        var grip = GripCenter(overlay);
        Check((grip - new Point(W / 2, H / 2)).Length < 25, $"Lasche bleibt unter dem Stift ({grip.X:0}, {grip.Y:0})");
        CheckOnScreen(overlay, "frei");
        await Settle();
        Shot(win, "wb-4-frei");
        await ScreenPhoto("wb-4-frei");

        // Alle vier Ränder
        foreach (var (target, dock, name) in new[]
        {
            (new Point(W / 2, H - 20), BarDock.Bottom, "unten"), (new Point(20, H / 2), BarDock.Left, "links"),
            (new Point(W - 20, H / 2), BarDock.Right, "rechts"), (new Point(W / 3, 20), BarDock.Top, "oben"),
        })
        {
            Drag(pen, overlay, target);
            Check(overlay.Dock == dock && bar.IsVertical == BarLayout.IsVertical(dock), $"{name} angedockt, {(bar.IsVertical ? "senkrecht" : "waagerecht")}");
            var (left, top) = (Canvas.GetLeft(bar), Canvas.GetTop(bar));
            var atEdge = dock switch
            {
                BarDock.Top => top == BarLayout.Gap,
                BarDock.Bottom => Math.Abs(top + bar.ActualHeight + BarLayout.Gap - H) < 1,
                BarDock.Left => left == BarLayout.Gap,
                _ => Math.Abs(left + bar.ActualWidth + BarLayout.Gap - W) < 1,
            };
            Check(atEdge, $"{name}: Leiste sitzt am Rand");
            CheckOnScreen(overlay, name);
            await Settle();
            Shot(win, $"wb-5-{name}");
            await ScreenPhoto($"wb-5-{name}");
            // Menü an diesem Rand: geht zur Mitte hin auf und bleibt auf dem Bildschirm
            Invoke(bar.ArrowButton(InkKind.Highlighter));
            await Settle();
            var menu = Find<Popup>(editor, "PenMenu");
            Check(menu.IsOpen, $"{name}: Pfeil öffnet das Menü");
            CheckMenuOnScreen(menu, name);
            await ScreenPhoto($"wb-5-{name}-menue");
            TapPageBesideMenu(pen, editor);
            Check(!menu.IsOpen, $"{name}: Tipp aufs Blatt schließt das Menü");
        }

        // Ecken: bei gleichem Abstand oben bzw. unten; kein Hin und Her
        Drag(pen, overlay, new Point(W / 2, H / 2));
        Drag(pen, overlay, new Point(15, 15));
        Check(overlay.Dock == BarDock.Top, "Ecke oben links, gleicher Abstand: oben");
        Drag(pen, overlay, new Point(W / 2, H / 2));
        Drag(pen, overlay, new Point(W - 15, H - 15));
        Check(overlay.Dock == BarDock.Bottom, "Ecke unten rechts, gleicher Abstand: unten");
        CheckOnScreen(overlay, "Ecke unten rechts");
        Drag(pen, overlay, new Point(W / 2, H / 2));
        Drag(pen, overlay, new Point(10, H - 40));
        Check(overlay.Dock == BarDock.Left, "Ecke unten links, näher am linken Rand: links");
        CheckOnScreen(overlay, "Ecke unten links");
        // Von links angedockt in die Ecke oben links: bleibt links
        Drag(pen, overlay, new Point(20, 12));
        Check(overlay.Dock == BarDock.Left, "angedockt links bleibt in der Ecke links (kein Wechsel)");
        // Ablösen und neu andocken
        Drag(pen, overlay, new Point(W / 2, H / 3));
        Check(overlay.Dock == BarDock.None && !bar.IsVertical, "durch Ziehen wieder frei");
        Drag(pen, overlay, new Point(W - 30, H / 3));
        Check(overlay.Dock == BarDock.Right, "erneut rechts angedockt");

        // Ein- und ausklappen
        Invoke(bar.ArrowButton(InkKind.Pencil));
        Check(Find<Popup>(editor, "PenMenu").IsOpen, "Menü offen vor dem Einklappen");
        // Klick statt Teststift: Ein Stifttipp neben ein offenes Menüfenster kommt unter Wine mit Fenstermanager nicht an (siehe TapPageBesideMenu).
        Invoke(bar.Grip);
        Check(bar.Collapsed && !Find<Popup>(editor, "PenMenu").IsOpen, "Lasche antippen: eingeklappt, Menü zu");
        Check(!bar.ToolButton(InkKind.Pen).IsVisible && bar.CloseButton.IsVisible && bar.Grip.IsVisible, "eingeklappt: nur Lasche und X");
        CheckOnScreen(overlay, "eingeklappt rechts");
        await Settle();
        Shot(win, "wb-6-eingeklappt-rechts");
        await ScreenPhoto("wb-6-eingeklappt-rechts");
        Drag(pen, overlay, new Point(W / 2, H - 15));
        Check(bar.Collapsed && overlay.Dock == BarDock.Bottom, "eingeklappt ziehen und unten andocken; bleibt eingeklappt");
        await Settle();
        Shot(win, "wb-6b-eingeklappt-unten");
        await ScreenPhoto("wb-6b-eingeklappt-unten");
        Drag(pen, overlay, new Point(W / 2, H / 2));
        Check(bar.Collapsed && overlay.Dock == BarDock.None, "eingeklappt frei");
        await Settle();
        Shot(win, "wb-6c-eingeklappt-frei");
        await ScreenPhoto("wb-6c-eingeklappt-frei");
        pen.Tap(bar.Grip);
        Check(!bar.Collapsed && bar.ToolButton(InkKind.Pen).IsVisible && bar.Selected == surface.Kind, "ausgeklappt: Werkzeugfelder wieder da, Auswahl erhalten");
        CheckOnScreen(overlay, "ausgeklappt");
        Check(surface.Kind == InkKind.Pencil, "Pfeil vorhin hat den Bleistift gewählt");
        pen.Tap(bar.ToolButton(tool));
        Check(page.Strokes.Length == strokes && surface.Kind == tool, "Ziehen, Andocken, Klappen: kein Strich, Werkzeug wie gewählt");

        // Andere Bildschirmgröße (wie Drehen auf hochkant): Leiste bleibt ganz sichtbar
        Drag(pen, overlay, new Point(W - 40, H - 120));
        Check(overlay.Dock == BarDock.Right, "rechts unten angedockt");
        win.WindowState = WindowState.Normal;
        win.Width = 760;
        win.Height = 1000;
        await Settle();
        Check(overlay.ActualWidth < 800, $"Fläche jetzt {overlay.ActualWidth:0} × {overlay.ActualHeight:0}");
        CheckOnScreen(overlay, "nach Größenwechsel (hochkant)");
        Check(overlay.Dock == BarDock.Right && Math.Abs(Canvas.GetLeft(bar) + bar.ActualWidth + BarLayout.Gap - overlay.ActualWidth) < 1, "hochkant: weiter am rechten Rand");
        await Settle();
        Shot(win, "wb-7-hochkant");
        await ScreenPhoto("wb-7-hochkant");
        win.Width = 1500;
        win.Height = 700;
        await Settle();
        CheckOnScreen(overlay, "nach Größenwechsel (flach)");
        win.WindowState = WindowState.Maximized;
        await Settle();

        // Gespeicherte Lage weit außerhalb (etwa von einem größeren Bildschirm): beim Aufruf auf den Bildschirm geholt
        pen.Tap(bar.CloseButton);
        await Settle();
        var kept = new WhiteboardSettings(StorePath(win)).Bar;
        Check(kept is { Dock: BarDock.Right }, $"Lage beim Verlassen gemerkt ({kept})");
        File.WriteAllText(StorePath(win), """{"schema":1,"dock":"None","x":5000,"y":4000,"collapsed":false}""");
        SetSettings(win, editor, new WhiteboardSettings(StorePath(win)));
        await EnterWithPen(win, editor, pen);
        CheckOnScreen(overlay, "gespeicherte Lage außerhalb");
        // Zurück auf rechts, eingeklappt: so prüft der Neustart weiter oben
        Drag(pen, overlay, new Point(W - 20, H / 2));
        pen.Tap(bar.Grip);
        Check(overlay.Dock == BarDock.Right && bar.Collapsed, "rechts angedockt und eingeklappt für den Neustart");
        pen.Tap(bar.CloseButton);
        await Settle();
        await EnterWithPen(win, editor, pen);
        Check(overlay.Dock == BarDock.Right && bar.Collapsed, "nach erneutem Aufruf: Lage und Klappzustand wiederhergestellt");
        pen.Tap(bar.CloseButton);
        await Settle();
    }

    private static async Task WritingOnAllKindsOfPages(MainWindow win, EditorView editor, FakePen pen)
    {
        var bar = Bar(editor);
        var surface = Find<InkSurface>(editor, "Surface");
        foreach (var (index, name) in new[] { (0, "PDF-Seite"), (2, "Bildseite"), (3, "karierte Seite"), (4, "gepunktete Seite") })
        {
            editor.ShowPage(index);
            await EnterWithPen(win, editor, pen);
            if (bar.Collapsed) pen.Tap(bar.Grip);
            var page = Page(editor);
            var count = page.Strokes.Length;
            var (width, height, paper) = (page.Width, page.Height, page.Paper);
            double from = page.Width * 0.1, to = page.Width * 0.9;
            pen.Tap(bar.ToolButton(InkKind.Pen));
            DrawWithPen(pen, surface, page.Height * 0.3, from, to);
            pen.Tap(bar.ToolButton(InkKind.Pencil));
            DrawWithPen(pen, surface, page.Height * 0.4, from, to);
            pen.Tap(bar.ToolButton(InkKind.Highlighter));
            DrawWithPen(pen, surface, page.Height * 0.3, from, to);
            DrawWithPen(pen, surface, page.Height * 0.3 + 4, from, to);
            var kinds = page.Strokes.Skip(count).Select(s => s.Kind).ToList();
            Check(kinds.SequenceEqual([InkKind.Pen, InkKind.Pencil, InkKind.Highlighter, InkKind.Highlighter]), $"{name}: Stift, Bleistift und zwei Textmarker geschrieben");
            // Radieren mit dem Stiftende: direkt an die Schreibfläche (der Teststift kann nicht umgedreht werden)
            var x = (float)(page.Width * 0.5);
            surface.Begin(InkTool.Eraser, [new(x, (float)(page.Height * 0.2), .5f)], default);
            surface.Continue([new(x, (float)(page.Height * 0.5), .5f)], default);
            surface.FinishInput();
            Check(page.Strokes.Length > count + 4, $"{name}: Radierer teilt die neuen Striche");
            Check(page.Width == width && page.Height == height && page.Paper == paper, $"{name}: Seitenmaße und Papier unverändert");
            await WaitFor(() => editor.BackgroundReady);
            await Task.Delay(300);
            if (index is 0 or 3) Shot(win, $"wb-8-geschrieben-seite-{index + 1}");
            pen.Tap(bar.CloseButton);
            await Settle();
        }

        // Textmarker gleicher Farbe nie dunkler: Bildpunkt in der Überlappung = Bildpunkt eines einzelnen Strichs (leere Seite)
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        // Der Textmarker ist von der letzten Seite her schon gewählt; ein weiterer Tipp würde sein Menü öffnen.
        Check(surface.Kind == InkKind.Highlighter && bar.Selected == InkKind.Highlighter, "Textmarker bleibt beim Seitenwechsel gewählt");
        var blank = Page(editor);
        DrawWithPen(pen, surface, 500, 100, 500);
        DrawWithPen(pen, surface, 500, 300, 700);
        await Settle();
        var single = PixelAt(win, surface, new Point(150, 500));
        var overlap = PixelAt(win, surface, new Point(400, 500));
        var background = PixelAt(win, surface, new Point(150, 700));
        Check(single != background && Near(single, overlap), $"Textmarker-Überlappung nicht dunkler ({single} / {overlap})");
        Shot(win, "wb-9-textmarker");
        await ScreenPhoto("wb-9-textmarker");
        Check(blank.Strokes.Count(s => s.Kind == InkKind.Highlighter) == 2, "zwei Textmarker-Striche auf der leeren Seite");
        pen.Tap(bar.CloseButton);
        await Settle();
    }

    /// <summary>Auf der letzten (leeren) Seite stehen nur Striche aus dem Whiteboard Mode. Unten rechts, wo nichts gezeichnet wurde
    /// und wo die Leiste rechts angedockt saß, ist die PDF-Seite leer: Bedienelemente kommen nicht hinein.</summary>
    private static void CheckExportedBlankPage(string dir, Note exported, int index, bool withPaper)
    {
        using var renderer = new BackgroundRenderer(new NoteStore(Path.Combine(dir, "whiteboard-pruefung")));
        var image = renderer.Render(exported.Id, exported.Pages[index], 1)!;
        // Auf dieser Seite: roter Füller, gelbe Textmarker, der letzte Strich vor dem X. Alles, was nicht fast weiß ist, zählt.
        var inked = Enumerable.Range(0, image.Bgra.Length / 4).Count(i => image.Bgra[i * 4] < 235 || image.Bgra[i * 4 + 1] < 235 || image.Bgra[i * 4 + 2] < 235);
        Check(inked > 500, $"Export (Muster: {withPaper}): Striche aus dem Whiteboard Mode sind drin ({inked} farbige Bildpunkte)");
        var corner = TestFiles.At(image, 0.95, 0.95);
        Check(TestFiles.Near((255, 255, 255), corner), $"Export (Muster: {withPaper}): leere Ecke ist weiß, keine Leiste");
    }

    // --- Hilfen ---

    private static WhiteboardBar Bar(EditorView editor) => Find<WhiteboardOverlay>(editor, "Whiteboard").Bar;

    private static async Task EnterWithPen(MainWindow win, EditorView editor, FakePen pen)
    {
        pen.Tap(Find<Button>(editor, "WhiteboardButton"));
        await Settle();
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        await WaitFor(() => overlay.ActualWidth > 0 && Math.Abs(overlay.ActualWidth - ((FrameworkElement)win.Content).ActualWidth) < 1);
        await Settle();
        Check(editor.IsWhiteboard && win.WindowStyle == WindowStyle.None && win.WindowState == WindowState.Maximized, "Whiteboard Mode: Fenster randlos über den ganzen Bildschirm");
    }

    /// <summary>Nur die Leiste ist als Bedienoberfläche sichtbar; Notizfläche und Leistenebene füllen das Fenster.</summary>
    private static void CheckOnlyBar(MainWindow win, EditorView editor, string name)
    {
        var hidden = new[] { "Header", "ObjectBar", "SelectionBar", "Sidebar" }.All(n => !Find<Border>(editor, n).IsVisible);
        var content = (FrameworkElement)win.Content;
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        var overlay = Find<WhiteboardOverlay>(editor, "Whiteboard");
        Check(hidden && overlay.IsVisible && Math.Abs(scroller.ActualWidth - content.ActualWidth) < 1 && Math.Abs(scroller.ActualHeight - content.ActualHeight) < 1
            && overlay.Children.Count == 1, $"{name}: Kopf, Seitenleiste und Hinweisleisten weg, Notiz füllt das Fenster, nur die Leiste schwebt darüber");
        Check(win.ActualWidth >= SystemParameters.PrimaryScreenWidth - 1 && win.ActualHeight >= SystemParameters.PrimaryScreenHeight - 1,
            $"{name}: Fenster {win.ActualWidth:0} × {win.ActualHeight:0} deckt den Bildschirm {SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}");
    }

    private static void CheckOnScreen(WhiteboardOverlay overlay, string what)
    {
        overlay.UpdateLayout();
        var bar = overlay.Bar;
        double left = Canvas.GetLeft(bar), top = Canvas.GetTop(bar);
        Check(left >= 0 && top >= 0 && left + bar.ActualWidth <= overlay.ActualWidth + 0.5 && top + bar.ActualHeight <= overlay.ActualHeight + 0.5
            && bar.CloseButton.IsVisible && bar.Grip.IsVisible,
            $"{what}: Leiste ganz sichtbar ({left:0}, {top:0}, {bar.ActualWidth:0} × {bar.ActualHeight:0} in {overlay.ActualWidth:0} × {overlay.ActualHeight:0}), X und Lasche da");
    }

    private static void CheckMenuOnScreen(Popup menu, string what)
    {
        var child = (FrameworkElement)menu.Child;
        child.UpdateLayout();
        var topLeft = child.PointToScreen(new Point(0, 0));
        var bottomRight = child.PointToScreen(new Point(child.ActualWidth, child.ActualHeight));
        Check(topLeft.X >= -0.5 && topLeft.Y >= -0.5 && bottomRight.X <= SystemParameters.PrimaryScreenWidth + 0.5 && bottomRight.Y <= SystemParameters.PrimaryScreenHeight + 0.5,
            $"{what}: Menü ganz auf dem Bildschirm ({topLeft.X:0}, {topLeft.Y:0} bis {bottomRight.X:0}, {bottomRight.Y:0})");
    }

    /// <summary>Antippen des Blatts bei offenem Menü, direkt an die Schreibfläche wie in ToolTests (Wave). Mit dem Teststift geht das
    /// unter Wine mit Fenstermanager nicht: Das Menüfenster schließt sich dort schon, bevor der Stift die Fläche erreicht, und es
    /// entsteht ein Punkt – in der normalen Ansicht genauso (am 05.12. verglichen), also eine Eigenheit der Testumgebung.</summary>
    private static void TapPageBesideMenu(FakePen pen, EditorView editor)
    {
        _ = pen;
        var surface = Find<InkSurface>(editor, "Surface");
        surface.Begin(InkTool.Pen, [new((float)(surface.ActualWidth * 0.2), (float)(surface.ActualHeight * 0.85), .5f)], default);
        surface.FinishInput();
    }

    private static Point GripCenter(WhiteboardOverlay overlay)
    {
        var grip = overlay.Bar.Grip;
        return grip.TransformToAncestor(overlay).Transform(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2));
    }

    /// <summary>Mit dem Stift auf die Mitte der Lasche, gedrückt halten, in Schritten zum Ziel, abheben.</summary>
    private static void Drag(FakePen pen, WhiteboardOverlay overlay, Point target) => DragFrom(pen, overlay, GripCenter(overlay), target);

    private static void DragFrom(FakePen pen, WhiteboardOverlay overlay, Point start, Point target)
    {
        var from = pen.Position(overlay, start);
        pen.Hover(from);
        pen.Down(from);
        pen.PressMessage(from);
        for (var i = 1; i <= 24; i++)
        {
            var t = i / 24.0;
            pen.Move(pen.Position(overlay, new Point(start.X + (target.X - start.X) * t, start.Y + (target.Y - start.Y) * t)));
        }
        pen.Up(pen.Position(overlay, target));
        pen.LeaveRange();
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

    private static Color PixelAt(MainWindow win, FrameworkElement target, Point inTarget)
    {
        var root = (FrameworkElement)win.Content;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var p = target.TransformToAncestor(root).Transform(inTarget);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) <= 3 && Math.Abs(a.G - b.G) <= 3 && Math.Abs(a.B - b.B) <= 3;

    private static Brush StripeOf(WhiteboardBar bar, InkKind kind)
        => ((Border)((Grid)bar.ToolButton(kind).Content).Children[1]).Background;

    /// <summary>Klick über die Automatisierung; WPF führt ihn erst danach aus, darum warten, bis er durch ist.</summary>
    private static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static string StorePath(MainWindow win)
    {
        var store = (NoteStore)typeof(MainWindow).GetField("_store", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
        return Path.Combine(store.Root, "whiteboard.json");
    }

    /// <summary>Wie ein Neustart mit dieser Datei, ohne das Fenster zu schließen.</summary>
    private static void SetSettings(MainWindow win, EditorView editor, WhiteboardSettings settings)
        => typeof(EditorView).GetField("_whiteboardSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(editor, settings);

    private static string Hashes(string root)
        => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("werkzeuge.json") && !f.EndsWith("whiteboard.json")).Order()
            .Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

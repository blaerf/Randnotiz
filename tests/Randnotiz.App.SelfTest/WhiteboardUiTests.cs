using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Whiteboard Mode mit Werkzeugrad (ab 0.13.0). Einstieg, langer Druck, Tipps aufs Rad, Tipps daneben und Striche bedient
/// der nachgebaute Stift (FakePen) mit echter Wartezeit für den langen Druck. Direkt an die Schreibfläche gehen nur das Radieren mit
/// dem Stiftende (der Teststift kann nicht umgedreht werden) und der Strich, der beim Verlassen noch nicht abgesetzt ist.
/// Deckkraft-Regler: Wert direkt gesetzt. Rechtsklick der Maus: Ereignis direkt ausgelöst.
/// Alles simuliert unter Wine, kein Nachweis für Windows oder das Surface.</summary>
internal static class WhiteboardUiTests
{
    private const uint Red = 0xE5383B;
    private const int RedIndex = 4; // Reihenfolge der Farben wie im Menü
    private const double UnitsPerMm = 96 / 25.4;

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
        // Gemerkte Leistenlage aus 0.11.0/0.12.0: bleibt unangetastet liegen und wird nicht mehr benutzt.
        var oldBar = Path.Combine(root, "whiteboard.json");
        File.WriteAllText(oldBar, """{"schema":1,"dock":"Right","x":1364,"y":212.3,"collapsed":true}""");
        var oldBarBytes = File.ReadAllBytes(oldBar);
        var before = Hashes(root);
        var contentBefore = note.Pages.Select(TestNotes.Content).ToList();

        var win = await Open(root);
        win.OpenNote(note.Id);
        await Settle();
        var editor = win.Editor!;
        var pen = new FakePen(win, onlyWhileSending: true);

        await EnterAndLeaveOnEveryPage(win, editor, pen);
        await editor.SaveAllAsync();
        Check(Hashes(root) == before, "Rad öffnen und Modus wechseln (alle sechs Seiten) ändert keine Inhaltsdatei");
        Check(editor.Note.Pages.Select(TestNotes.Content).SequenceEqual(contentBefore), "Seiteninhalte nach den Aufrufen unverändert");

        // Pausen mitten im Strich: hier geht es nur um das Rad. Mit Formerkennung (ab 0.17.0, anfangs an) würde eine Pause nach einem
        // geraden Stück eine Linie ergeben; das prüft ShapeUiTests.
        editor.SetShapes(false);
        await NormalInputStaysNormal(win, editor, pen);
        editor.SetShapes(true);
        await ExampleFlow(win, editor, pen);
        await ToolsAndSeparateSettings(win, editor, pen);
        await EraserAndLasso(win, editor, pen);
        await DetailsAndClose(win, editor, pen);
        await Placement(win, editor, pen);
        await TextsFit(win, editor, pen);
        await FingersAndMouse(win, editor, pen);
        await WritingOnAllKindsOfPages(win, editor, pen);

        // Letzter Strich unmittelbar vor dem Verlassen: Das Verlassen übernimmt ihn (wie das X im Rad)
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var count = Page(editor).Strokes.Length;
        surface.Begin(InkTool.Pen, [new(100, 900, .5f)], default);
        surface.Continue(Enumerable.Range(1, 40).Select(i => new InkPoint(100 + i * 10, 900, .5f)), default);
        editor.LeaveWhiteboard(); // der Strich ist noch nicht abgesetzt
        Check(!editor.IsWhiteboard && Page(editor).Strokes.Length == count + 1, "Verlassen übernimmt den noch nicht abgesetzten Strich");
        var expected = editor.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).ToList();
        pen.Dispose();
        win.Close();
        await WaitFor(() => !win.IsVisible);

        // Neustart: App beginnt normal; im Modus wieder keine Leiste, das Rad ist zu
        var win2 = await Open(root);
        Check(win2.Library is not null && win2.Editor is null && win2.WindowStyle == WindowStyle.SingleBorderWindow, "nach Neustart: Übersicht in normalem Fenster");
        win2.OpenNote(note.Id);
        await Settle();
        var again = win2.Editor!;
        Check(!again.IsWhiteboard && Find<Border>(again, "Header").IsVisible, "geöffnete Notiz zeigt die normale Ansicht");
        Check(again.Note.Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(expected), "nach Neustart: alle Bearbeitungen aus dem Whiteboard Mode erhalten");
        var pen2 = new FakePen(win2, onlyWhileSending: true);
        again.ShowPage(5);
        await EnterWithPen(win2, again, pen2);
        CheckNoPalette(again, "nach Neustart");
        var tool = Find<InkSurface>(again, "Surface").Kind;
        Check(tool == surface.Kind, $"nach Neustart: zuletzt gewähltes Werkzeug ({tool})");
        await LongPress(pen2, Find<InkSurface>(again, "Surface"), new Point(300, 300));
        var wheel = Overlay(again).Wheel;
        Check(again.IsWheelOpen && wheel.Setting == ToolSettingsOf(win2)[tool], "nach Neustart: Rad zeigt die gespeicherten Werte des Werkzeugs");
        pen2.Tap(wheel, ToolWheel.ClosePoint);
        await Settle();
        Check(!again.IsWhiteboard, "X verlässt den Modus");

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

        // Sicherung und Wiederherstellung in einen leeren Ordner; Geräteeinstellungen gehören nicht dazu
        var backup = Path.Combine(dir, "whiteboard.randnotiz");
        BackupWriter.Write(store, new FolderStore(store), backup);
        var restoredStore = new NoteStore(Path.Combine(dir, "whiteboard-wiederhergestellt"));
        using (var session = RestoreSession.Open(restoredStore, new FolderStore(restoredStore), backup))
            session.Apply(new Dictionary<Guid, bool>());
        Check(restoredStore.Load(note.Id).Pages.Select(p => (p.Id, TestNotes.Content(p))).SequenceEqual(expected), "Sicherung/Wiederherstellung erhält alle Bearbeitungen");
        Check(!File.Exists(Path.Combine(restoredStore.Root, "whiteboard.json")), "alte Leistenlage ist nicht in der Sicherung");
        Check(File.ReadAllBytes(oldBar).SequenceEqual(oldBarBytes), "alte whiteboard.json aus 0.12.0 liegt unverändert da");
    }

    /// <summary>Auf jeder Seitenart: hinein, keine Leiste, langer Druck öffnet das Rad ohne Spur, X führt zurück.</summary>
    private static async Task EnterAndLeaveOnEveryPage(MainWindow win, EditorView editor, FakePen pen)
    {
        var surface = Find<InkSurface>(editor, "Surface");
        var button = Find<Button>(editor, "WhiteboardButton");
        Check(button.IsVisible && button.ActualHeight >= 48 && (string)button.Content == "Whiteboard Mode", "Schaltfläche „Whiteboard Mode“ in der Notiz sichtbar");
        var names = new[] { "PDF-Seite", "linierte Seite mit allen Werkzeugen", "Bildseite", "karierte Seite mit Objekten", "kleine gepunktete Seite", "leere Seite" };
        for (var i = 0; i < names.Length; i++)
        {
            editor.ShowPage(i);
            await WaitFor(() => editor.BackgroundReady);
            var page = editor.Note.Pages[i];
            var strokes = page.Strokes;
            await EnterWithPen(win, editor, pen);
            Check(editor.PageIndex == i && surface.Page == page && surface.Width == page.Width && surface.Height == page.Height,
                $"{names[i]}: Whiteboard Mode zeigt dieselbe Seite in denselben Maßen");
            CheckNoPalette(editor, names[i]);
            // Auf Handschrift (linierte Seite: auf dem Stift-Strich, PDF- und Bildseite: auf ihrem Strich), sonst mitten aufs Blatt
            var at = page.Strokes.Length > 0 ? new Point(page.Strokes[0].Points[2].X, page.Strokes[0].Points[2].Y) : new Point(page.Width / 2, page.Height / 2);
            await LongPress(pen, surface, at);
            Check(editor.IsWheelOpen && page.Strokes == strokes, $"{names[i]}: langer Druck öffnet das Rad, kein Punkt, Striche unverändert ({page.Strokes.Length - strokes.Length} neu)");
            if (i is 0 or 1 or 3 or 5)
            {
                await WaitFor(() => editor.BackgroundReady);
                await Task.Delay(300);
                Shot(win, $"wb-1-rad-seite-{i + 1}");
                await ScreenPhoto($"wb-1-rad-seite-{i + 1}");
            }
            if (i == 5)
            {
                // Esc schließt das Rad, auch wenn nach dem Stift kein Element den Tastaturfokus hat (Prüfschritt R16, 0.15.0).
                var target = Keyboard.FocusedElement as UIElement ?? win;
                target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                await Settle();
                Check(!editor.IsWheelOpen && editor.IsWhiteboard && page.Strokes == strokes, $"Esc schließt das Rad (Fokus: {target.GetType().Name}), Whiteboard Mode bleibt");
                await LongPress(pen, surface, at);
                Check(editor.IsWheelOpen, "Rad lässt sich nach Esc wieder öffnen");
            }
            pen.Tap(Overlay(editor).Wheel, ToolWheel.ClosePoint);
            await Settle();
            Check(!editor.IsWhiteboard && editor.PageIndex == i && surface.Page == page && page.Strokes == strokes && Find<Border>(editor, "Header").IsVisible
                && Find<Border>(editor, "Sidebar").IsVisible && Find<ListBox>(editor, "PageList").SelectedIndex == i
                && win.WindowStyle == WindowStyle.SingleBorderWindow && win.WindowState == WindowState.Normal,
                $"{names[i]}: X führt zur selben Seite in der normalen Ansicht zurück, Fenster wie vorher, kein Strich");
        }

        // Aus „Objekte“: das zuletzt benutzte Schreibwerkzeug. Aus „Auswählen“: bleibt (das Rad kennt es), Auswahl bleibt.
        editor.ShowPage(3);
        Select(editor, "ObjectTool");
        await EnterWithPen(win, editor, pen);
        Check(surface.Tool == InkTool.Pen && !Find<Border>(editor, "ObjectBar").IsVisible, "aus „Objekte“: Schreibwerkzeug aktiv, keine Objektleiste");
        editor.LeaveWhiteboard();
        editor.ShowPage(1);
        Select(editor, "SelectTool");
        surface.SelectStrokes(editor.Note.Pages[1].Strokes.Take(2).Select(s => s.Id));
        await EnterWithPen(win, editor, pen);
        Check(surface.Tool == InkTool.Select && surface.SelectedStrokes.Count == 2 && !Find<Border>(editor, "SelectionBar").IsVisible,
            "aus „Auswählen“: bleibt gewählt samt Auswahl, keine Hinweisleiste");
        editor.LeaveWhiteboard();
        Check(Find<Border>(editor, "SelectionBar").IsVisible, "zurück: Hinweisleiste „Auswählen“ wieder da");
        surface.ClearSelection();
        Select(editor, "PenTool");
        await Settle();
    }

    /// <summary>Normales Schreiben bleibt sofort und vollständig; nur ein still gehaltener Stift öffnet das Rad.</summary>
    private static async Task NormalInputStaysNormal(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var page = Page(editor);
        var n = page.Strokes.Length;

        DrawWithPen(pen, surface, 150);
        Check(page.Strokes.Length == n + 1 && !editor.IsWheelOpen && page.Strokes[^1].Points.Length > 30, "sofortiger Strich: geschrieben, alle Punkte, kein Rad");
        var p = pen.Position(surface, new Point(200, 250));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p); pen.Up(p); pen.LeaveRange();
        await Settle();
        Check(page.Strokes.Length == n + 2 && !editor.IsWheelOpen, "kurzer Tipp: ein Punkt, kein Rad");
        p = pen.Position(surface, new Point(260, 250));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        await Task.Delay(300);
        pen.Up(p); pen.LeaveRange();
        await Task.Delay(700);
        Check(page.Strokes.Length == n + 3 && !editor.IsWheelOpen, "300 ms still: normaler Punkt, kein Rad");

        // Strich mit Pause: erst bewegt, dann 1 s still, dann weiter – bleibt ein Strich
        p = pen.Position(surface, new Point(100, 350));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        for (var x = 110; x <= 200; x += 10) pen.Move(pen.Position(surface, new Point(x, 350)));
        await Task.Delay(1000);
        for (var x = 210; x <= 300; x += 10) pen.Move(pen.Position(surface, new Point(x, 350)));
        pen.Up(pen.Position(surface, new Point(300, 350))); pen.LeaveRange();
        await Settle();
        Check(page.Strokes.Length == n + 4 && !editor.IsWheelOpen && page.Strokes[^1].Points[^1].X >= 299, "Strich mit Pause in der Mitte: ein ganzer Strich, kein Rad");

        // Aufsetzen, 300 ms still, dann zügig los (wie ein zögerlicher Strichanfang), danach 1 s still: Strich
        p = pen.Position(surface, new Point(100, 450));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        await Task.Delay(300);
        for (var x = 110; x <= 160; x += 10) pen.Move(pen.Position(surface, new Point(x, 450)));
        await Task.Delay(1000);
        pen.Up(pen.Position(surface, new Point(160, 450))); pen.LeaveRange();
        await Settle();
        Check(page.Strokes.Length == n + 5 && !editor.IsWheelOpen, "zögerlicher Strichanfang, dann Pause: Strich, kein Rad");

        // Ab 0.13.1 (gemessen auf dem Surface): Rutscher beim Aufsetzen (10 DIP) und Zittern um die Ruhelage (±5 DIP) öffnen das Rad
        var before131 = page.Strokes;
        p = pen.Position(surface, new Point(500, 800));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        pen.Move(pen.Position(surface, new Point(505, 805)));
        pen.Move(pen.Position(surface, new Point(507, 807)));
        await Task.Delay(150);
        for (var i = 0; i < 6; i++)
        {
            pen.Move(pen.Position(surface, new Point(507 + (i % 2 == 0 ? 4 : -4), 807 + (i % 3 - 1) * 3)));
            await Task.Delay(80);
        }
        await Task.Delay(300);
        Check(editor.IsWheelOpen, "Rutscher beim Aufsetzen und Zittern beim Halten: Rad öffnet");
        pen.Up(p); pen.LeaveRange();
        await Settle();
        Check(page.Strokes == before131, "dabei kein Strich");
        TapOutside(pen, editor, new Point(60, 60));

        // Kurzer Strich (4 mm), dann 1,2 s Denkpause mit aufgesetztem Stift: bleibt ein Strich (Rückmeldung zu 0.13.1-rc1)
        var beforePause = page.Strokes.Length;
        p = pen.Position(surface, new Point(300, 950));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        for (var x = 303; x <= 321; x += 3) { pen.Move(pen.Position(surface, new Point(x, 950))); await Task.Delay(25); }
        await Task.Delay(1200);
        pen.Up(pen.Position(surface, new Point(321, 950))); pen.LeaveRange();
        await Settle();
        Check(!editor.IsWheelOpen && page.Strokes.Length == beforePause + 1, "kurzer Strich, dann Pause mit aufgesetztem Stift: Strich, kein Rad");

        // Zittern innerhalb der Toleranz während des Haltens: Rad
        var strokes = page.Strokes;
        p = pen.Position(surface, new Point(400, 600));
        pen.Hover(p); pen.Down(p); pen.PressMessage(p);
        for (var i = 0; i < 6; i++)
        {
            pen.Move(pen.Position(surface, new Point(400 + (i % 2 == 0 ? 3 : -2), 600 + (i % 3) * 2)));
            await Task.Delay(120);
        }
        await Task.Delay(300);
        Check(editor.IsWheelOpen, "still gehalten mit leichtem Zittern: Rad öffnet schon vor dem Abheben");
        // Nach dem Öffnen weiterbewegen und abheben: zeichnet nichts
        for (var x = 410; x <= 500; x += 10) pen.Move(pen.Position(surface, new Point(x, 600)));
        pen.Up(pen.Position(surface, new Point(500, 600))); pen.LeaveRange();
        await Settle();
        Check(editor.IsWheelOpen && page.Strokes == strokes, "Weiterziehen nach dem Öffnen: kein Strich, Rad bleibt offen");
        Shot(win, "wb-2-rad-mitte");
        await ScreenPhoto("wb-2-rad-mitte");
        TapOutside(pen, editor, new Point(60, 60));
        Check(!editor.IsWheelOpen && page.Strokes == strokes, "Tipp daneben schließt, ohne zu schreiben");
        DrawWithPen(pen, surface, 700);
        Check(page.Strokes.Length == strokes.Length + 1, "nächster Kontakt schreibt sofort");
        editor.LeaveWhiteboard();
    }

    /// <summary>Verbindlicher Ablauf: Stift aktiv → lange drücken → Stärke ändern → daneben tippen → mit neuer Stärke schreiben.</summary>
    private static async Task ExampleFlow(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        Select(editor, "PenTool");
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var wheel = Overlay(editor).Wheel;
        var tools = ToolSettingsOf(win);
        var page = Page(editor);
        var pencilBefore = tools[InkKind.Pencil];
        var penBefore = tools[InkKind.Pen];
        var strokes = page.Strokes;

        await LongPress(pen, surface, new Point(500, 500));
        Check(editor.IsWheelOpen && wheel.Tool == WheelTool.Pen && wheel.Setting == penBefore, "Rad zeigt den Stift mit seinen Werten");
        var step = WheelGeometry.WidthSteps(InkKind.Pen)[3];
        pen.Tap(wheel, ToolWheel.WidthPoint(3));
        Check(editor.IsWheelOpen && tools[InkKind.Pen].WidthMm == step && wheel.Setting!.WidthMm == step, $"Stärkenstufe {step} mm: übernommen, Rad bleibt offen");
        pen.Tap(wheel, ToolWheel.ColorPoint(RedIndex));
        Check(editor.IsWheelOpen && tools[InkKind.Pen].Rgb == Red, "Farbe Rot: übernommen, Rad bleibt offen");
        await Settle();
        Shot(win, "wb-3-rad-geaendert");
        await ScreenPhoto("wb-3-rad-geaendert");
        TapOutside(pen, editor, new Point(Overlay(editor).ActualWidth - 80, Overlay(editor).ActualHeight - 80));
        Check(!editor.IsWheelOpen && page.Strokes == strokes && surface.Tool == InkTool.Pen && surface.Kind == InkKind.Pen,
            "Tipp daneben: Rad zu, kein Strich, Stift bleibt aktiv");
        DrawWithPen(pen, surface, 300);
        var stroke = page.Strokes[^1];
        Check(page.Strokes.Length == strokes.Length + 1 && stroke.Kind == InkKind.Pen && stroke.Argb == (0xFFu << 24 | Red) && Math.Abs(stroke.Width - step * UnitsPerMm) < 0.01,
            $"nächster Strich: Stift, Rot, {step} mm");

        // Bogenregler: vom Anfang bis zur Mitte ziehen
        await LongPress(pen, surface, new Point(500, 500));
        Check(wheel.Setting!.WidthMm == step && wheel.Setting.Rgb == Red, "erneut geöffnet: zeigt Rot und die neue Stärke");
        var from = pen.Position(wheel, ToolWheel.ArcPoint(0.05));
        pen.Hover(from); pen.Down(from); pen.PressMessage(from);
        for (var i = 1; i <= 10; i++) pen.Move(pen.Position(wheel, ToolWheel.ArcPoint(0.05 + 0.045 * i)));
        pen.Up(pen.Position(wheel, ToolWheel.ArcPoint(0.5))); pen.LeaveRange();
        var expectedWidth = WheelGeometry.WidthAtArc(InkKind.Pen, WheelGeometry.ArcAngle(0.5));
        Check(editor.IsWheelOpen && tools[InkKind.Pen].WidthMm == expectedWidth, $"Bogenregler auf halbe Strecke: {tools[InkKind.Pen].WidthMm} mm (erwartet {expectedWidth}), Rad offen");
        await Settle();
        Shot(win, "wb-4-bogenregler");
        TapOutside(pen, editor, new Point(60, Overlay(editor).ActualHeight - 60));
        DrawWithPen(pen, surface, 400);
        Check(Math.Abs(page.Strokes[^1].Width - expectedWidth * UnitsPerMm) < 0.01, "nächster Strich mit der Stärke vom Bogenregler");
        Check(tools[InkKind.Pencil] == pencilBefore, "Bleistift unverändert (nichts übertragen)");
        editor.LeaveWhiteboard();
    }

    /// <summary>Werkzeug antippen wählt und schließt; getrennte Einstellungen; Änderung bleibt beim vorigen Werkzeug.</summary>
    private static async Task ToolsAndSeparateSettings(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var wheel = Overlay(editor).Wheel;
        var tools = ToolSettingsOf(win);
        var page = Page(editor);
        var strokes = page.Strokes;
        var kinds = new[] { (WheelTool.Pencil, InkKind.Pencil, "PencilTool"), (WheelTool.Fountain, InkKind.Fountain, "FountainTool"), (WheelTool.Highlighter, InkKind.Highlighter, "HighlighterTool"), (WheelTool.Pen, InkKind.Pen, "PenTool") };
        foreach (var (tool, kind, button) in kinds)
        {
            var setting = tools[kind];
            await LongPress(pen, surface, new Point(450, 450));
            pen.Tap(wheel, ToolWheel.ToolPoint(tool));
            Check(!editor.IsWheelOpen && surface.Tool == InkTool.Pen && surface.Kind == kind && Find<RadioButton>(editor, button).IsChecked == true
                && surface.Argb == setting.Argb && Math.Abs(surface.StrokeWidth - setting.WidthMm * UnitsPerMm) < 0.01,
                $"{EditorView.ToolName(kind)} antippen: gewählt mit eigenen Werten, Rad zu");
        }
        Check(page.Strokes == strokes, "Werkzeugwahl erzeugt keinen Strich");

        // Bleistift ändern, dann im selben Rad den Füller wählen: Änderung bleibt beim Bleistift, Füller unverändert
        await LongPress(pen, surface, new Point(450, 450));
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Pencil));
        var fountain = tools[InkKind.Fountain];
        await LongPress(pen, surface, new Point(450, 450));
        pen.Tap(wheel, ToolWheel.WidthPoint(4));
        pen.Tap(wheel, ToolWheel.ColorPoint(1));
        var pencil = tools[InkKind.Pencil];
        Check(pencil.WidthMm == WheelGeometry.WidthSteps(InkKind.Pencil)[4] && pencil.Rgb == 0x0B47D9, "Bleistift geändert (2,0 mm, Blau)");
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Fountain));
        Check(!editor.IsWheelOpen && surface.Kind == InkKind.Fountain && tools[InkKind.Fountain] == fountain && tools[InkKind.Pencil] == pencil,
            "danach Füller gewählt: Füller mit eigenen Werten, Änderung bleibt beim Bleistift");
        DrawWithPen(pen, surface, 820);
        Check(page.Strokes[^1].Kind == InkKind.Fountain && page.Strokes[^1].Argb == fountain.Argb, "Füller schreibt mit seinen Werten");
        editor.LeaveWhiteboard();
        Check(Find<RadioButton>(editor, "FountainTool").IsChecked == true && surface.Argb == fountain.Argb, "normale Ansicht: Füller mit denselben Einstellungen");
    }

    private static async Task EraserAndLasso(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var wheel = Overlay(editor).Wheel;
        var tools = ToolSettingsOf(win);
        var page = Page(editor);

        // Radierer: wählen, Rad zeigt keine Einstellungen; Farben gesperrt
        await LongPress(pen, surface, new Point(600, 900));
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Eraser));
        Check(surface.Tool == InkTool.Eraser && Find<RadioButton>(editor, "EraserTool").IsChecked == true && !editor.IsWheelOpen, "Radierer gewählt, Rad zu");
        var strokes = page.Strokes;
        var target = page.Strokes[^1].Points[page.Strokes[^1].Points.Length / 2];
        await LongPress(pen, surface, new Point(target.X, target.Y));
        Check(editor.IsWheelOpen && page.Strokes == strokes, "Radierer: langer Druck auf Handschrift öffnet das Rad, nichts radiert");
        Check(wheel.Tool == WheelTool.Eraser && wheel.Setting is null, "Rad: Radierer aktiv, keine Einstellungen");
        var allTools = WheelTools(tools);
        pen.Tap(wheel, ToolWheel.ColorPoint(RedIndex));
        pen.Tap(wheel, ToolWheel.WidthPoint(0));
        Check(editor.IsWheelOpen && !Overlay(editor).DetailsOpen && WheelTools(tools) == allTools, "Radierer: Farben und Stärken gesperrt");
        // Ab 0.16.0 öffnet die Mitte auch beim Radierer das Feld, dann nur mit dem Linealschalter.
        pen.Tap(wheel, ToolWheel.CenterPoint);
        Check(editor.IsWheelOpen && Overlay(editor).DetailsOpen && !Overlay(editor).ToolRows.IsVisible && Overlay(editor).RulerSwitch.IsVisible
            && Overlay(editor).DetailsTitle.Text == "Radierer: keine Einstellungen" && WheelTools(tools) == allTools, "Radierer: Mitte öffnet nur den Linealschalter, keine Werkzeugwerte");
        pen.Tap(wheel, ToolWheel.CenterPoint);
        Check(editor.IsWheelOpen && !Overlay(editor).DetailsOpen, "Radierer: Mitte erneut klappt das Feld zu");
        await Settle();
        Shot(win, "wb-5-radierer");
        TapOutside(pen, editor, new Point(60, 60));
        var undoBefore = Find<Button>(editor, "UndoButton").IsEnabled;
        DrawWithPen(pen, surface, target.Y, target.X - 30, target.X + 30);
        Check(page.Strokes != strokes && page.Strokes.Length >= strokes.Length, "Radierer radiert mit dem nächsten Strich");
        editor.Undo();
        Check(page.Strokes.SequenceEqual(strokes), "Strg+Z nimmt das Radieren zurück");
        _ = undoBefore;

        // Auswählen (Lasso): wählen, Kreis um den letzten Strich, langer Druck im Rahmen verschiebt nichts, Ziehen verschiebt
        await LongPress(pen, surface, new Point(600, 900));
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Lasso));
        Check(surface.Tool == InkTool.Select && !editor.IsWheelOpen && !Find<Border>(editor, "SelectionBar").IsVisible, "Auswählen gewählt, keine Hinweisleiste");
        var last = page.Strokes[^1];
        var minX = last.Points.Min(q => q.X) - 30; var maxX = last.Points.Max(q => q.X) + 30;
        var minY = last.Points.Min(q => q.Y) - 30; var maxY = last.Points.Max(q => q.Y) + 30;
        DrawPath(pen, surface, [new(minX, minY), new(maxX, minY), new(maxX, maxY), new(minX, maxY), new(minX, minY + 5)]);
        Check(surface.SelectedStrokes.Count >= 1 && surface.SelectedStrokes.Any(s => s.Id == last.Id), $"Lasso wählt Handschrift ({surface.SelectedStrokes.Count})");
        var selected = surface.SelectedStrokes.Select(s => s.Id).ToList();
        strokes = page.Strokes;
        var inside = surface.SelectionFrame!.Value;
        await LongPress(pen, surface, new Point(inside.X + inside.Width / 2, inside.Y + inside.Height / 2));
        Check(editor.IsWheelOpen && page.Strokes == strokes && surface.SelectedStrokes.Select(s => s.Id).SequenceEqual(selected), "langer Druck im Auswahlrahmen: Rad, nichts verschoben, Auswahl bleibt");
        Check(wheel.Tool == WheelTool.Lasso && wheel.Setting is null, "Rad: Auswählen aktiv, keine Einstellungen");
        TapOutside(pen, editor, new Point(60, 60));
        var c = new Point(inside.X + inside.Width / 2, inside.Y + inside.Height / 2);
        DrawPath(pen, surface, [c, new(c.X - 20, c.Y - 30), new(c.X - 40, c.Y - 60)]);
        Check(page.Strokes != strokes && page.Strokes.Single(s => s.Id == last.Id).Points[0].Y < last.Points[0].Y - 50, "Auswahl ziehen verschiebt");
        editor.Undo();
        Check(page.Strokes.SequenceEqual(strokes), "Strg+Z nimmt das Verschieben zurück");
        // Lange drücken außerhalb des Rahmens: Rad, Auswahl bleibt (Strg+Z hat sie aufgehoben, darum neu wählen)
        surface.SelectStrokes(selected);
        await LongPress(pen, surface, new Point(80, 80));
        Check(editor.IsWheelOpen && surface.SelectedStrokes.Select(s => s.Id).SequenceEqual(selected), "langer Druck neben dem Rahmen: Rad, Auswahl wie vorher");
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Pen));
        Check(surface.Tool == InkTool.Pen && surface.Kind == InkKind.Pen, "zurück zum Stift");
        editor.LeaveWhiteboard();
    }

    /// <summary>Mitte antippen: Deckkraft und Stiftdruck; X mit offenen Änderungen übernimmt.</summary>
    private static async Task DetailsAndClose(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var overlay = Overlay(editor);
        var wheel = overlay.Wheel;
        var tools = ToolSettingsOf(win);
        var page = Page(editor);
        var strokes = page.Strokes;

        await LongPress(pen, surface, new Point(500, 500));
        pen.Tap(wheel, ToolWheel.CenterPoint);
        await Settle();
        Check(overlay.DetailsOpen && editor.IsWheelOpen && overlay.DetailsTitle.Text == "Stift: Deckkraft und Druck", "Mitte antippen: Feld für Deckkraft und Stiftdruck, Rad bleibt offen");
        CheckInside(overlay, overlay.Details, "Feld");
        Check(overlay.OpacitySlider.Value == tools[InkKind.Pen].Opacity && overlay.PressureSwitch.IsChecked == tools[InkKind.Pen].Pressure, "Feld zeigt die Werte des Stifts");
        overlay.OpacitySlider.Value = 60;
        Check(tools[InkKind.Pen].Opacity == 60 && editor.IsWheelOpen && overlay.DetailsOpen, "Deckkraft 60 %: übernommen, alles bleibt offen");
        pen.Tap(overlay.PressureSwitch);
        Check(!tools[InkKind.Pen].Pressure && editor.IsWheelOpen && overlay.DetailsOpen && !surface.UsePressure, "Stiftdruck aus per Stift: übernommen, bleibt offen");
        await Settle();
        Shot(win, "wb-6-feld");
        await ScreenPhoto("wb-6-feld");
        pen.Tap(wheel, ToolWheel.CenterPoint);
        Check(!overlay.DetailsOpen && editor.IsWheelOpen, "Mitte erneut: Feld zu, Rad offen");
        pen.Tap(wheel, ToolWheel.CenterPoint);
        pen.Tap(overlay.PressureSwitch);
        Check(tools[InkKind.Pen].Pressure, "Stiftdruck wieder an");
        TapOutside(pen, editor, new Point(60, 60));
        Check(!editor.IsWheelOpen && !overlay.DetailsOpen && page.Strokes == strokes, "Tipp daneben schließt Rad und Feld, kein Strich");
        DrawWithPen(pen, surface, 250);
        Check(page.Strokes[^1].Argb >> 24 == (uint)Math.Round(60 * 2.55), "nächster Strich mit 60 % Deckkraft");

        // X mit gerade geänderter Stärke: übernommen, zurück in die normale Ansicht
        await LongPress(pen, surface, new Point(500, 500));
        pen.Tap(wheel, ToolWheel.WidthPoint(0));
        var width = tools[InkKind.Pen].WidthMm;
        strokes = page.Strokes;
        pen.Tap(wheel, ToolWheel.ClosePoint);
        await Settle();
        Check(!editor.IsWhiteboard && width == WheelGeometry.WidthSteps(InkKind.Pen)[0] && Math.Abs(surface.StrokeWidth - width * UnitsPerMm) < 0.01
            && Find<RadioButton>(editor, "PenTool").IsChecked == true && page.Strokes == strokes, "X nach Änderung: übernommen, normale Ansicht, kein Strich");
        await EnterWithPen(win, editor, pen);
        CheckNoPalette(editor, "erneut aufgerufen");
        editor.LeaveWhiteboard();
    }

    /// <summary>Rad in der Mitte, an allen Rändern und in allen Ecken ganz auf dem Bildschirm, samt X und Feld; auch hochkant.</summary>
    private static async Task Placement(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var overlay = Overlay(editor);
        var wheel = overlay.Wheel;
        double W = overlay.ActualWidth, H = overlay.ActualHeight;
        var page = Page(editor);
        var strokes = page.Strokes;
        foreach (var (at, name) in new[]
        {
            (new Point(W / 2, H / 2), "Mitte"), (new Point(W / 2, 4), "oben"), (new Point(W / 2, H - 4), "unten"), (new Point(4, H / 2), "links"),
            (new Point(W - 4, H / 2), "rechts"), (new Point(4, 4), "oben links"), (new Point(W - 4, 4), "oben rechts"),
            (new Point(4, H - 4), "unten links"), (new Point(W - 4, H - 4), "unten rechts"),
        })
        {
            await LongPressOnDesk(pen, editor, at);
            Check(editor.IsWheelOpen, $"{name}: langer Druck öffnet das Rad");
            CheckInside(overlay, wheel, $"{name}: Rad");
            var placement = overlay.Placement;
            if (name == "Mitte") Check(Math.Abs(placement.CenterX - at.X) < 1 && Math.Abs(placement.CenterY - at.Y) < 1, "Mitte: Rad sitzt am Aufrufort");
            if (name is "oben" or "unten") Check(Math.Abs(placement.CenterX - at.X) < 1, $"{name}: waagerecht am Aufrufort");
            if (name is "links" or "rechts") Check(Math.Abs(placement.CenterY - at.Y) < 1, $"{name}: senkrecht am Aufrufort");
            pen.Tap(wheel, ToolWheel.CenterPoint);
            await Settle();
            CheckInside(overlay, overlay.Details, $"{name}: Feld");
            if (name is "Mitte" or "oben links" or "unten rechts" or "rechts")
            {
                Shot(win, $"wb-7-lage-{name.Replace(' ', '-')}");
                await ScreenPhoto($"wb-7-lage-{name.Replace(' ', '-')}");
            }
            // X ist erreichbar: antippen beendet den Modus; danach wieder hinein
            if (name == "oben rechts")
            {
                pen.Tap(wheel, ToolWheel.ClosePoint);
                await Settle();
                Check(!editor.IsWhiteboard, $"{name}: X erreichbar und wirksam");
                await EnterWithPen(win, editor, pen);
                continue;
            }
            TapOutside(pen, editor, new Point(W - at.X < W / 2 ? 40 : W - 40, H - at.Y < H / 2 ? 40 : H - 40));
            Check(!editor.IsWheelOpen, $"{name}: Tipp daneben schließt");
        }
        Check(page.Strokes == strokes, "Aufrufe am Rand und daneben tippen: kein Strich");

        // Hochkant (andere Fenstergröße) mit offenem Rad und Feld unten rechts
        await LongPressOnDesk(pen, editor, new Point(W - 10, H - 10));
        pen.Tap(wheel, ToolWheel.CenterPoint);
        win.WindowState = WindowState.Normal;
        win.Width = 760;
        win.Height = 1000;
        await Settle();
        Check(overlay.ActualWidth < 800, $"Fläche jetzt {overlay.ActualWidth:0} × {overlay.ActualHeight:0}");
        CheckInside(overlay, wheel, "hochkant: Rad");
        CheckInside(overlay, overlay.Details, "hochkant: Feld");
        Shot(win, "wb-8-hochkant");
        await ScreenPhoto("wb-8-hochkant");
        // Kleinste Fenstergröße der App (640 × 560): Das Rad passt unverkleinert (verkleinert wird erst unter 412 DIP, siehe Kerntests)
        win.Width = 640;
        win.Height = 560;
        await Settle();
        Check(overlay.Placement.Scale == 1, $"kleinstes Fenster {overlay.ActualWidth:0} × {overlay.ActualHeight:0}: Rad in voller Größe");
        CheckInside(overlay, wheel, "kleinstes Fenster: Rad");
        CheckInside(overlay, overlay.Details, "kleinstes Fenster: Feld");
        Shot(win, "wb-8b-klein");
        pen.Tap(wheel, ToolWheel.ClosePoint);
        await Settle();
        Check(!editor.IsWhiteboard, "kleinstes Fenster: X trifft");
        win.WindowState = WindowState.Normal;
        win.Width = 1440;
        win.Height = 940;
        await Settle();
    }

    /// <summary>Ab 0.13.2: Jeder Text im Rad liegt mit Abstand in seinem Bereich, auch mit den längsten Werten (Textmarker, „Dunkelgrün“,
    /// 12,0 mm, „100 % · Druck aus“). Der Selbsttest läuft dafür mit einer zu Segoe UI maßgleichen Schrift (Selawik, segoe-ersatz.py),
    /// wenn das Wine-Prefix sie hat; sonst mit der Ersatzschrift von Wine.</summary>
    private static async Task TextsFit(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        await LongPress(pen, surface, new Point(450, 450));
        var wheel = Overlay(editor).Wheel;
        var font = new System.Windows.Media.FontFamily("Segoe UI");
        var real = new System.Windows.Media.Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs)
            ? string.Join(",", glyphs.FamilyNames.Values) + " / " + string.Join(",", glyphs.FaceNames.Values) : "keine";
        Console.WriteLine("    Schrift für „Segoe UI“: " + real);
        var cases = new List<(WheelTool, InkKind?, ToolSetting?, string)>();
        foreach (var kind in Enum.GetValues<InkKind>())
        {
            var range = ToolSettings.Ranges[kind];
            var tool = (WheelTool)(int)kind;
            cases.Add((tool, kind, range.Default, $"{EditorView.ToolName(kind)} Startwerte"));
            cases.Add((tool, kind, new ToolSetting(0x05695F, range.MaxWidthMm, 100, false), $"{EditorView.ToolName(kind)}, Dunkelgrün, {range.MaxWidthMm} mm, 100 %, Druck aus"));
            cases.Add((tool, kind, new ToolSetting(0xEE7D23, range.MinWidthMm, 10, true), $"{EditorView.ToolName(kind)}, Orange, {range.MinWidthMm} mm, 10 %"));
        }
        cases.Add((WheelTool.Eraser, null, null, "Radierer"));
        cases.Add((WheelTool.Lasso, null, null, "Auswählen"));
        foreach (var (tool, kind, setting, name) in cases)
        {
            wheel.Show(tool, kind, setting, false);
            var layout = wheel.TextLayout();
            var bad = layout.Where(t => !t.Fits).Select(t => $"„{t.Text}“").ToList();
            Check(bad.Count == 0, $"{name}: alle {layout.Count} Texte mit {ToolWheel.TextMargin} DIP Abstand im Bereich, kleinste Schrift {layout.Min(t => t.Size):0.0}" + (bad.Count > 0 ? " – zu breit: " + string.Join(", ", bad) : ""));
        }
        // Hover (ab 0.13.4): schwebende Stiftspitze hebt das Ziel hervor, ändert aber nichts
        var tools = ToolSettingsOf(win);
        var before = WheelTools(tools);
        var page = Page(editor);
        var strokes = page.Strokes;
        editor.LeaveWhiteboard();
        Select(editor, "PenTool");
        await EnterWithPen(win, editor, pen);
        await LongPress(pen, surface, new Point(450, 450));
        wheel = Overlay(editor).Wheel;
        foreach (var (point, expected, name) in new (Point, WheelHit, string)[]
        {
            (ToolWheel.ToolPoint(WheelTool.Pencil), new(WheelPart.Tool, (int)WheelTool.Pencil), "Bleistift"),
            (ToolWheel.ToolPoint(WheelTool.Pen), new(WheelPart.Tool, (int)WheelTool.Pen), "aktiver Stift"),
            (ToolWheel.ColorPoint(RedIndex), new(WheelPart.Color, RedIndex), "Rot"),
            (ToolWheel.WidthPoint(2), new(WheelPart.Width, 2), "Stärke 1"),
            (ToolWheel.CenterPoint, new(WheelPart.Center), "Mitte"),
            (ToolWheel.ClosePoint, new(WheelPart.Close), "X"),
        })
        {
            pen.Hover(pen.Position(wheel, point));
            await Task.Delay(50);
            Check(wheel.HoverTarget == expected, $"Hover über {name}: hervorgehoben ({wheel.HoverTarget})");
            if (name is "Bleistift" or "X") { await Settle(); Shot(win, $"wb-12-hover-{name}"); await ScreenPhoto($"wb-12-hover-{name}"); }
        }
        pen.Hover(pen.Position(wheel, ToolWheel.ArcPoint(0.3)));
        await Task.Delay(50);
        Check(wheel.HoverTarget?.Part == WheelPart.Arc, "Hover über dem Bogen: Griff hervorgehoben");
        pen.Hover(pen.Position(Overlay(editor), new Point(40, 40)));
        await Task.Delay(50);
        Check(wheel.HoverTarget is null, "Stift neben dem Rad: nichts hervorgehoben");
        pen.Hover(pen.Position(wheel, ToolWheel.ToolPoint(WheelTool.Fountain)));
        pen.LeaveRange();
        await Task.Delay(50);
        Check(wheel.HoverTarget is null, "Stift aus der Reichweite: nichts hervorgehoben");
        Check(WheelTools(tools) == before && page.Strokes == strokes && editor.IsWheelOpen, "Hover ändert keine Einstellung, keinen Strich, Rad bleibt offen");
        // Bei Radierer: Farben und Stärken sind gesperrt und leuchten nicht auf
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Eraser));
        await LongPress(pen, surface, new Point(450, 450));
        pen.Hover(pen.Position(wheel, ToolWheel.ColorPoint(RedIndex)));
        await Task.Delay(50);
        Check(wheel.HoverTarget is null, "Radierer: gesperrte Farbe leuchtet nicht auf");
        pen.Hover(pen.Position(wheel, ToolWheel.ToolPoint(WheelTool.Pen)));
        await Task.Delay(50);
        Check(wheel.HoverTarget == new WheelHit(WheelPart.Tool, (int)WheelTool.Pen), "Radierer: Werkzeug leuchtet auf");
        pen.Tap(wheel, ToolWheel.ToolPoint(WheelTool.Pen));
        await LongPress(pen, surface, new Point(450, 450));
        wheel.Show(WheelTool.Highlighter, InkKind.Highlighter, new ToolSetting(0x05695F, 12, 100, false), false);
        await Settle();
        Shot(win, "wb-11-lange-texte");
        await ScreenPhoto("wb-11-lange-texte");
        TapOutside(pen, editor, new Point(60, 60));
        editor.LeaveWhiteboard();
    }

    /// <summary>Finger öffnen das Rad nicht und schließen es nicht; die echte Maus öffnet es mit Rechtsklick.</summary>
    private static async Task FingersAndMouse(MainWindow win, EditorView editor, FakePen pen)
    {
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        var surface = Find<InkSurface>(editor, "Surface");
        var page = Page(editor);
        var strokes = page.Strokes;
        FakePen? finger = null;
        try { finger = new FakePen(win, onlyWhileSending: true, type: System.Windows.Input.TabletDeviceType.Touch); }
        catch (Exception e) { Console.WriteLine("    (kein Testfinger möglich: " + e.Message + ")"); }
        if (finger is not null)
        {
            var p = finger.Position(surface, new Point(500, 500));
            finger.Down(p);
            await Task.Delay(1000);
            finger.Up(p);
            finger.LeaveRange();
            await Settle();
            Check(!editor.IsWheelOpen && page.Strokes == strokes, "Finger lange aufgelegt: kein Rad, kein Strich");
            await LongPress(pen, surface, new Point(500, 500));
            finger.Tap(Overlay(editor), new Point(40, 40));
            await Settle();
            Check(editor.IsWheelOpen, "Finger neben dem Rad: Rad bleibt offen");
            finger.Tap(Overlay(editor).Wheel, ToolWheel.ToolPoint(WheelTool.Highlighter));
            await Settle();
            Check(editor.IsWheelOpen && surface.Kind != InkKind.Highlighter, "Finger auf ein Werkzeug: nichts gewählt");
            TapOutside(pen, editor, new Point(40, 40));
            finger.Dispose();
        }
        var desk = (Grid)Find<ScrollViewer>(editor, "Scroller").Parent;
        desk.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
        await Settle();
        Check(editor.IsWheelOpen, "Rechtsklick der Maus öffnet das Rad");
        editor.LeaveWhiteboard();
        Check(!editor.IsWheelOpen && page.Strokes == strokes, "Verlassen schließt das Rad, kein Strich");
        desk.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
        Check(!editor.IsWheelOpen, "normale Ansicht: Rechtsklick öffnet kein Rad");
    }

    private static async Task WritingOnAllKindsOfPages(MainWindow win, EditorView editor, FakePen pen)
    {
        var surface = Find<InkSurface>(editor, "Surface");
        foreach (var (index, name) in new[] { (0, "PDF-Seite"), (2, "Bildseite"), (3, "karierte Seite"), (4, "gepunktete Seite") })
        {
            editor.ShowPage(index);
            await EnterWithPen(win, editor, pen);
            var wheel = Overlay(editor).Wheel;
            var page = Page(editor);
            var count = page.Strokes.Length;
            var (width, height, paper) = (page.Width, page.Height, page.Paper);
            double from = page.Width * 0.1, to = page.Width * 0.9;
            var call = new Point(page.Width * 0.5, page.Height * 0.75);
            foreach (var (tool, y) in new[] { (WheelTool.Pen, 0.3), (WheelTool.Pencil, 0.4), (WheelTool.Highlighter, 0.3) })
            {
                await LongPress(pen, surface, call);
                pen.Tap(wheel, ToolWheel.ToolPoint(tool));
                DrawWithPen(pen, surface, page.Height * y, from, to);
            }
            DrawWithPen(pen, surface, page.Height * 0.3 + 4, from, to);
            var kinds = page.Strokes.Skip(count).Select(s => s.Kind).ToList();
            Check(kinds.SequenceEqual([InkKind.Pen, InkKind.Pencil, InkKind.Highlighter, InkKind.Highlighter]), $"{name}: Stift, Bleistift und zwei Textmarker über das Rad gewählt und geschrieben");
            // Radieren mit dem Stiftende: direkt an die Schreibfläche (der Teststift kann nicht umgedreht werden)
            var x = (float)(page.Width * 0.5);
            surface.Begin(InkTool.Eraser, [new(x, (float)(page.Height * 0.2), .5f)], default);
            surface.Continue([new(x, (float)(page.Height * 0.5), .5f)], default);
            surface.FinishInput();
            Check(page.Strokes.Length > count + 4, $"{name}: Stiftende radiert");
            Check(page.Width == width && page.Height == height && page.Paper == paper, $"{name}: Seitenmaße und Papier unverändert");
            await WaitFor(() => editor.BackgroundReady);
            await Task.Delay(300);
            if (index is 0 or 3) Shot(win, $"wb-9-geschrieben-seite-{index + 1}");
            editor.LeaveWhiteboard();
        }

        // Textmarker gleicher Farbe nie dunkler: Bildpunkt in der Überlappung = Bildpunkt eines einzelnen Strichs (leere Seite)
        editor.ShowPage(5);
        await EnterWithPen(win, editor, pen);
        Check(surface.Kind == InkKind.Highlighter, "Textmarker bleibt beim Seitenwechsel gewählt");
        var blank = Page(editor);
        var before = blank.Strokes.Count(s => s.Kind == InkKind.Highlighter);
        DrawWithPen(pen, surface, 1000, 100, 500);
        DrawWithPen(pen, surface, 1000, 300, 700);
        await Settle();
        var single = PixelAt(win, surface, new Point(150, 1000));
        var overlap = PixelAt(win, surface, new Point(400, 1000));
        var background = PixelAt(win, surface, new Point(150, 1060));
        Check(single != background && Near(single, overlap), $"Textmarker-Überlappung nicht dunkler ({single} / {overlap})");
        Shot(win, "wb-10-textmarker");
        Check(blank.Strokes.Count(s => s.Kind == InkKind.Highlighter) == before + 2, "zwei Textmarker-Striche auf der leeren Seite");
        editor.LeaveWhiteboard();
    }

    /// <summary>Auf der letzten (leeren) Seite stehen nur Striche aus dem Whiteboard Mode. Unten rechts, wo nichts gezeichnet wurde
    /// und wo das Rad oft offen war, ist die PDF-Seite leer: Bedienelemente kommen nicht hinein.</summary>
    private static void CheckExportedBlankPage(string dir, Note exported, int index, bool withPaper)
    {
        using var renderer = new BackgroundRenderer(new NoteStore(Path.Combine(dir, "whiteboard-pruefung")));
        var image = renderer.Render(exported.Id, exported.Pages[index], 1)!;
        var inked = Enumerable.Range(0, image.Bgra.Length / 4).Count(i => image.Bgra[i * 4] < 235 || image.Bgra[i * 4 + 1] < 235 || image.Bgra[i * 4 + 2] < 235);
        Check(inked > 500, $"Export (Muster: {withPaper}): Striche aus dem Whiteboard Mode sind drin ({inked} farbige Bildpunkte)");
        var corner = TestFiles.At(image, 0.95, 0.95);
        Check(TestFiles.Near((255, 255, 255), corner), $"Export (Muster: {withPaper}): leere Ecke ist weiß, kein Rad");
    }

    // --- Hilfen ---

    private static WhiteboardOverlay Overlay(EditorView editor) => Find<WhiteboardOverlay>(editor, "Whiteboard");

    private static ToolSettings ToolSettingsOf(MainWindow win)
        => (ToolSettings)typeof(MainWindow).GetField("_tools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;

    private static string WheelTools(ToolSettings tools) => string.Join("|", Enum.GetValues<InkKind>().Select(k => tools[k]));

    private static async Task EnterWithPen(MainWindow win, EditorView editor, FakePen pen)
    {
        pen.Tap(Find<Button>(editor, "WhiteboardButton"));
        await Settle();
        var overlay = Overlay(editor);
        await WaitFor(() => overlay.ActualWidth > 0 && Math.Abs(overlay.ActualWidth - ((FrameworkElement)win.Content).ActualWidth) < 1);
        await Settle();
        Check(editor.IsWhiteboard && win.WindowStyle == WindowStyle.None && win.WindowState == WindowState.Maximized, $"Whiteboard Mode: Fenster randlos über den ganzen Bildschirm (Modus {editor.IsWhiteboard}, {win.WindowStyle}, {win.WindowState})");
    }

    /// <summary>Keine dauerhafte Leiste: Notiz füllt das Fenster, die Radebene ist leer und nimmt keine Berührung an.</summary>
    private static void CheckNoPalette(EditorView editor, string name)
    {
        var win = (MainWindow)Window.GetWindow(editor);
        var hidden = new[] { "Header", "ObjectBar", "SelectionBar", "Sidebar" }.All(n => !Find<Border>(editor, n).IsVisible);
        var content = (FrameworkElement)win.Content;
        var scroller = Find<ScrollViewer>(editor, "Scroller");
        var overlay = Overlay(editor);
        Check(hidden && !editor.IsWheelOpen && !overlay.Wheel.IsVisible && !overlay.DetailsOpen && overlay.Background is null
            && ObjectTests.Descendants<ButtonBase>(overlay).All(b => !b.IsVisible)
            && Math.Abs(scroller.ActualWidth - content.ActualWidth) < 1 && Math.Abs(scroller.ActualHeight - content.ActualHeight) < 1,
            $"{name}: keine Leiste, kein Rad, Notiz füllt das Fenster");
        Check(win.ActualWidth >= SystemParameters.PrimaryScreenWidth - 1 && win.ActualHeight >= SystemParameters.PrimaryScreenHeight - 1,
            $"{name}: Fenster {win.ActualWidth:0} × {win.ActualHeight:0} deckt den Bildschirm {SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}");
    }

    private static void CheckInside(WhiteboardOverlay overlay, FrameworkElement element, string what)
    {
        overlay.UpdateLayout();
        var bounds = element.TransformToAncestor(overlay).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Check(element.IsVisible && bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= overlay.ActualWidth + 0.5 && bounds.Bottom <= overlay.ActualHeight + 0.5,
            $"{what} ganz sichtbar ({bounds.Left:0}, {bounds.Top:0} bis {bounds.Right:0}, {bounds.Bottom:0} in {overlay.ActualWidth:0} × {overlay.ActualHeight:0})");
        if (element is ToolWheel wheel)
        {
            var x = wheel.TransformToAncestor(overlay).Transform(ToolWheel.ClosePoint);
            Check(x.X >= 0 && x.Y >= 0 && x.X <= overlay.ActualWidth && x.Y <= overlay.ActualHeight, $"{what}: X auf dem Bildschirm");
        }
        if (element == overlay.Details)
        {
            var wheelBounds = overlay.Wheel.TransformToAncestor(overlay).TransformBounds(new Rect(0, 0, overlay.Wheel.ActualWidth, overlay.Wheel.ActualHeight));
            var c = new Point(wheelBounds.Left + wheelBounds.Width / 2, wheelBounds.Top + wheelBounds.Height / 2);
            var r = wheelBounds.Width / 2;
            // Das Feld deckt das Rad nicht zu, wo Platz ist (Kreis gegen Rechteck)
            var nx = Math.Clamp(c.X, bounds.Left, bounds.Right) - c.X;
            var ny = Math.Clamp(c.Y, bounds.Top, bounds.Bottom) - c.Y;
            if (overlay.ActualWidth >= 2 * r + WhiteboardOverlay.PanelWidth + 40)
                Check(nx * nx + ny * ny >= r * r - 1, $"{what}: liegt neben dem Rad");
        }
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

    /// <summary>Langer Druck an einer Stelle des Bildschirms (Koordinaten der Radebene), auch neben dem Blatt.</summary>
    private static Task LongPressOnDesk(FakePen pen, EditorView editor, Point at) => LongPress(pen, Overlay(editor), at);

    private static void TapOutside(FakePen pen, EditorView editor, Point at)
    {
        pen.Tap(Overlay(editor), at);
        pen.LeaveRange();
        Dispatcher().Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static System.Windows.Threading.Dispatcher Dispatcher() => System.Windows.Threading.Dispatcher.CurrentDispatcher;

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

    private static void DrawPath(FakePen pen, InkSurface surface, IReadOnlyList<Point> corners)
    {
        var start = pen.Position(surface, corners[0]);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var i = 1; i < corners.Count; i++)
            for (var t = 1; t <= 10; t++)
            {
                var a = corners[i - 1]; var b = corners[i];
                pen.Move(pen.Position(surface, new Point(a.X + (b.X - a.X) * t / 10, a.Y + (b.Y - a.Y) * t / 10)));
            }
        pen.Up(pen.Position(surface, corners[^1]));
        pen.LeaveRange();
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

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using SkiaSharp;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Papier-Vorlagen und Versionsanzeige (ab 0.8.0). Knöpfe auf der Leiste und in Dialogen tippt der nachgebaute Stift;
/// im Menüfenster (eigenes Popup-Fenster) wird wie in ToolTests gewählt und Click ausgelöst. Alles simuliert, kein Surface-Nachweis.</summary>
internal static class PaperUiTests
{
    private const double UnitsPerMm = 96 / 25.4;

    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "papier");
        var image = Path.Combine(dir, "papier-foto.png");
        var pdf = Path.Combine(dir, "papier-skript.pdf");
        File.WriteAllBytes(image, TestFiles.Image(400, 300, SKEncodedImageFormat.Png));
        File.WriteAllBytes(pdf, TestFiles.Pdf());

        var win = await Open(root);
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var menu = Find<Popup>(editor, "PaperMenu");
        var page = Page(editor);
        Check(page.Paper == PaperPattern.Plain, "neue Notiz: erste Seite ohne Muster (wie bisher)");
        Wave(surface, 300);
        Wave(surface, 700);
        var strokes = page.Strokes;

        // Papier-Knopf mit dem Stift antippen
        var paperButton = Find<Button>(editor, "PaperButton");
        Check(paperButton.ActualHeight >= 56 && paperButton.ActualWidth >= 56, "Papier-Knopf ist groß genug");
        var insert = Find<Button>(editor, "InsertButton");
        Check(insert.TranslatePoint(new Point(0, 0), Find<RadioButton>(editor, "PenTool")).Y == 0, "Werkzeugleiste bleibt bei 1440 px in einer Zeile");
        Check(paperButton.TranslatePoint(new Point(0, 0), Find<Button>(editor, "ExportButton")).Y == 0, "Papier-Knopf steht in der Titelzeile neben „Exportieren“");
        // Unter Wine baut sich ein Menüfenster nicht auf, wenn es ein Tipp des Teststifts öffnet (PenContexts.Enable wirft, siehe 0.6.1/0.7.0);
        // darum hier Click wie in ToolTests. Mit dem Teststift getippt werden nur Knöpfe, die kein Menüfenster öffnen.
        await OpenMenu(editor);
        Check(Find<RadioButton>(editor, "PaperNone").IsChecked == true && Find<StackPanel>(editor, "SpacingPanel").Visibility != Visibility.Visible, "Menü zeigt „Ohne“, kein Abstand");
        foreach (var name in new[] { "PaperNone", "PaperLined", "PaperGrid", "PaperDots" })
        {
            var choice = Find<RadioButton>(editor, name);
            Check(choice.ActualHeight >= 56 && choice.ActualWidth >= 90, $"{name} ist groß genug ({choice.ActualWidth:0} × {choice.ActualHeight:0})");
        }
        Shot((FrameworkElement)menu.Child, "papier-1-menue-ohne");

        // Liniert: Auswahl schließt das Menü, Striche bleiben dieselben
        await Choose(editor, "PaperLined");
        Check(!menu.IsOpen, "Muster wählen schließt das Menü");
        Check(page.Paper is { Kind: PaperKind.Lined, LineSpacingMm: 8 }, "Liniert mit Startwert 8 mm");
        Check(page.Strokes == strokes && page.Strokes.SequenceEqual(strokes), "Striche bleiben unverändert");
        await Task.Delay(1300); // Vorschau
        Shot(win, "papier-2-liniert-8mm");
        var line = PaperDrawing.For(page).Lines[10];
        var lineY = line.Y + line.Height / 2;
        CheckColor(surface, 40, lineY, PaperDrawing.LineArgb, "Linie auf dem Blatt");
        CheckWhite(surface, 40, lineY + 4 * UnitsPerMm, "zwischen den Linien weiß");
        var ink = Pixel(surface, 80 + 50 * 3, 300 + 60 * MathF.Sin(50 / 12f));
        Check(ink.R < 80 && ink.G < 80 && ink.B < 80, "Handschrift liegt über dem Muster: " + ink);

        // Abstand: Grenzen und Schritte, das Menü bleibt dabei offen
        await OpenMenu(editor);
        Check(Find<TextBlock>(editor, "SpacingLabel").Text == "Zeilenabstand" && Find<TextBlock>(editor, "SpacingText").Text == "8,0 mm", "Menü zeigt Zeilenabstand 8,0 mm");
        Find<Button>(editor, "SpacingUp").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(menu.IsOpen && page.Paper.LineSpacingMm == 8.5 && Find<TextBlock>(editor, "SpacingText").Text == "8,5 mm", "Plus: 8,5 mm, Menü bleibt offen");
        var slider = Find<Slider>(editor, "SpacingSlider");
        slider.Value = 25;
        await Settle();
        Check(page.Paper.LineSpacingMm == 20 && !Find<Button>(editor, "SpacingUp").IsEnabled, "Obergrenze 20 mm, Plus gesperrt");
        Shot((FrameworkElement)menu.Child, "papier-3-menue-20mm");
        slider.Value = 1;
        await Settle();
        Check(page.Paper.LineSpacingMm == 2 && !Find<Button>(editor, "SpacingDown").IsEnabled, "Untergrenze 2 mm, Minus gesperrt");
        slider.Value = 12.3;
        await Settle();
        Check(page.Paper.LineSpacingMm == 12.5 || page.Paper.LineSpacingMm == 12, "Regler rastet auf 0,5 mm: " + page.Paper.LineSpacingMm);
        slider.Value = 12;
        Find<Button>(editor, "SpacingDown").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(page.Paper.LineSpacingMm == 11.5 && menu.IsOpen, "Minus: 11,5 mm");
        Check(page.Strokes == strokes, "Abstand ändern lässt die Striche unberührt");
        Wave(surface, 1000); // Blatt antippen schließt das Menü, ohne Strich
        Check(!menu.IsOpen && page.Strokes == strokes, "Antippen des Blatts schließt das Papiermenü ohne Strich");

        // Zoom ändert die Abstände auf der Seite nicht: dieselbe Seitenstelle ist bei jedem Zoom eine Linie
        line = PaperDrawing.For(page).Lines[20];
        lineY = line.Y + line.Height / 2;
        foreach (var (button, label) in new[] { ("ZoomIn", "vergrößert"), ("ZoomIn", "stärker vergrößert"), ("FitWidth", "Seitenbreite"), ("FitPage", "ganze Seite") })
        {
            Zoom(editor, button);
            await Settle();
            CheckColor(surface, 40, lineY, PaperDrawing.LineArgb, "Linie " + label);
            CheckWhite(surface, 40, lineY + 5.75 * UnitsPerMm, "Mitte zwischen zwei Linien " + label);
            if (label == "stärker vergrößert") Shot(win, "papier-4-liniert-zoom");
        }

        // Kariert und gepunktet, je eigener Abstand
        await OpenMenu(editor);
        await Choose(editor, "PaperGrid");
        Check(page.Paper is { Kind: PaperKind.Grid, GridSpacingMm: 5, LineSpacingMm: 11.5 }, "Kariert mit Startwert 5 mm, Zeilenabstand gemerkt");
        await OpenMenu(editor);
        Check(Find<TextBlock>(editor, "SpacingLabel").Text == "Kästchengröße" && Find<TextBlock>(editor, "SpacingText").Text == "5,0 mm", "Menü zeigt Kästchengröße 5,0 mm");
        Find<Button>(editor, "SpacingUp").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Wave(surface, 1050); // schließt nur das Menü
        Wave(surface, 1050);
        await Task.Delay(1300);
        Shot(win, "papier-5-kariert-5-5mm");
        var grid = PaperDrawing.For(page);
        var vertical = grid.Lines.First(r => r.Height > r.Width);
        CheckColor(surface, vertical.X + vertical.Width / 2, 20, PaperDrawing.LineArgb, "senkrechte Karolinie");
        await OpenMenu(editor);
        await Choose(editor, "PaperDots");
        Check(page.Paper is { Kind: PaperKind.Dots, DotSpacingMm: 5 }, "Gepunktet mit Startwert 5 mm");
        await Task.Delay(1300);
        Shot(win, "papier-6-gepunktet-5mm");
        var dot = PaperDrawing.For(page).Dots[100];
        CheckColor(surface, dot.X, dot.Y, PaperDrawing.DotArgb, "Punkt auf dem Blatt", tolerance: 30);
        CheckWhite(surface, dot.X + 2.5 * UnitsPerMm, dot.Y, "zwischen den Punkten weiß");
        await OpenMenu(editor);
        await Choose(editor, "PaperLined");
        Check(page.Paper is { Kind: PaperKind.Lined, LineSpacingMm: 11.5 }, "zurück zu Liniert: 11,5 mm sind noch da");
        Check(page.Strokes.Length == strokes.Length + 1, "nur der eine neue Strich ist dazugekommen");
        var withStroke = page.Strokes;

        // Rückgängig betrifft das Geschriebene, nicht das Papier
        Click(win, "UndoButton");
        Check(page.Strokes.SequenceEqual(strokes) && page.Paper.Kind == PaperKind.Lined, "Rückgängig nimmt den Strich zurück, Papier bleibt");

        // Neue leere Seite übernimmt Muster und Abstand; die anderen Seiten bleiben
        Find<Button>(editor, "InsertButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Find<Button>(editor, "AddPageButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(editor.PageIndex == 1 && Page(editor).Paper == page.Paper, "neue leere Seite: Liniert 11,5 mm übernommen");
        await OpenMenu(editor);
        await Choose(editor, "PaperDots");
        Check(Page(editor).Paper.Kind == PaperKind.Dots && page.Paper.Kind == PaperKind.Lined, "zweite Seite gepunktet, erste bleibt liniert");
        Find<Button>(editor, "InsertButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Find<Button>(editor, "AddPageButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(Page(editor).Paper.Kind == PaperKind.Dots, "dritte Seite übernimmt Gepunktet von der zweiten");

        // Bild auf der Seite einfügen: Muster bleibt, das Bild verdeckt es an seiner Stelle
        await win.PlaceOnOpenAsync(image);
        await WaitFor(() => editor.BackgroundReady);
        await Settle();
        var placed = Page(editor).Objects.Single();
        Check(Page(editor).Paper.Kind == PaperKind.Dots, "Einfügen als Objekt erhält die Vorlage");
        var covered = PaperDrawing.For(Page(editor)).Dots.First(d => d.X > placed.Bounds.X + 20 && d.X < placed.Bounds.Right - 20 && d.Y > placed.Bounds.Y + 20 && d.Y < placed.Bounds.Bottom - 20);
        var underObject = Pixel(surface, covered.X, covered.Y);
        Check(!Near(underObject, InkSurface.ToColor(PaperDrawing.DotArgb), 12), "Bild verdeckt den Punkt darunter: " + underObject);
        Shot(win, "papier-7-bild-ueber-punkten");
        Select(editor, "PenTool");

        // Als Notizseiten importieren: ohne Muster, Auswahl gesperrt
        var importing = win.ImportIntoOpenAsync(pdf);
        await WaitFor(() => win.Picker is not null);
        var picker = win.Picker!;
        await WaitFor(() => picker.Items.All(i => i.Preview is not null));
        Find<Button>(picker, "ToggleAllButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Find<Button>(picker, "ConfirmButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await importing;
        await Settle();
        Check(Page(editor).Background is not null, "PDF als Notizseiten importiert");
        Check(Page(editor).Paper == PaperPattern.Plain, "importierte PDF-Seite startet ohne Muster");
        await OpenMenu(editor);
        Check(!Find<UniformGrid>(editor, "PaperChoices").IsEnabled && Find<TextBlock>(editor, "PaperHint").Text.StartsWith("Importierte"), "bei importierten Seiten ist die Musterwahl gesperrt und erklärt");
        Shot((FrameworkElement)menu.Child, "papier-8-menue-importierte-seite");
        CloseMenu(editor);

        // Export aus dem Editor: Menü mit und ohne Muster
        var noteId = editor.Note.Id;
        var exportMenu = Find<Popup>(editor, "ExportMenu");
        Find<Button>(editor, "ExportButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(exportMenu.IsOpen && Find<Button>(editor, "ExportWithoutPaperButton").ActualHeight >= 56, "Exportieren fragt mit oder ohne Papiermuster");
        Shot(win, "papier-9-exportmenue");
        CloseMenu(editor);
        var papers = editor.Note.Pages.Select(p => p.Paper).ToList();
        var withFile = Path.Combine(dir, "papier-mit.pdf");
        var withoutFile = Path.Combine(dir, "papier-ohne.pdf");
        Check(await win.ExportOpenAsync(withFile, withPaper: true), "Export mit Papiermuster");
        Check(await win.ExportOpenAsync(withoutFile, withPaper: false), "Export ohne Papiermuster");
        Check(editor.Note.Pages.Select(p => p.Paper).SequenceEqual(papers), "Export lässt die Vorlagen der Notiz unverändert");
        CheckPdf(withFile, editor.Note, withPaper: true);
        CheckPdf(withoutFile, editor.Note, withPaper: false);

        // Wiederöffnen und vollständiger Neustart
        var lengths = editor.Note.Pages.Select(p => p.Strokes.Length).ToList();
        await win.CloseEditorAsync();
        win.OpenNote(noteId);
        await Settle();
        Check(win.Editor!.Note.Pages.Select(p => p.Paper).SequenceEqual(papers), "nach dem Wiederöffnen: alle Vorlagen und Abstände");
        await win.CloseEditorAsync();
        win.Close();
        var win2 = await Open(root);
        win2.OpenNote(noteId);
        await Task.Delay(1300);
        Check(win2.Editor!.Note.Pages.Select(p => p.Paper).SequenceEqual(papers)
              && win2.Editor.Note.Pages.Select(p => p.Strokes.Length).SequenceEqual(lengths), "nach dem Neustart: Vorlagen, Abstände und Striche");
        Shot(win2, "papier-10-nach-neustart");
        await win2.CloseEditorAsync();

        await LibraryExport(win2, dir);
        await Version(win2);
        win2.Close();
    }

    /// <summary>Export aus der Übersicht: einzeln, gemeinsam und je Notiz, jeweils mit und ohne Muster.</summary>
    private static async Task LibraryExport(MainWindow win, string dir)
    {
        var target = Directory.CreateDirectory(Path.Combine(dir, "papier-export")).FullName;
        var store = new NoteStore(Path.Combine(dir, "papier"));
        var plain = new Note { Title = "Ohne Muster", Pages = { new NotePage() } };
        store.Save(plain);
        var before = Snapshot(store.Root);
        win.ShowLibrary();
        await Settle();
        using var pen = new FakePen(win);

        foreach (var withPaper in new[] { true, false })
        {
            var suffix = withPaper ? "mit" : "ohne";
            var answer = withPaper ? "WithPaper" : "WithoutPaper";

            // Eine Notiz
            await SelectNotes(win, pen, all: false);
            var single = Path.Combine(target, $"einzeln-{suffix}.pdf");
            win.Export.PickFile = _ => single;
            pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
            await AnswerPaper(win, pen, answer, withPaper ? "papier-11-frage" : null);
            await Message(win, pen);
            Check(Lined(single, 0) == withPaper, $"Einzelnotiz-Export {suffix} Papiermuster");

            // Gemeinsam
            await SelectNotes(win, pen, all: true);
            var together = Path.Combine(target, $"gemeinsam-{suffix}.pdf");
            win.Export.PickFile = _ => together;
            pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
            await WaitFor(() => Browse(win).Dialogs.Open is ActionDialog);
            await Settle();
            pen.Tap(Part<Button>(win, "Together"));
            await WaitFor(() => Browse(win).Dialogs.Open is OrderDialog);
            await Settle();
            pen.Tap(Part<Button>(win, "ConfirmButton"));
            await AnswerPaper(win, pen, answer, null);
            await Message(win, pen);
            var pages = PageCount(together);
            var patterned = Enumerable.Range(0, pages).Count(i => Lined(together, i));
            Check(pages == 8 && patterned == (withPaper ? 3 : 0), $"gemeinsame PDF {suffix} Papiermuster: {patterned} von {pages} Seiten mit Muster");

            // Je Notiz eine PDF
            await SelectNotes(win, pen, all: true);
            var folder = Directory.CreateDirectory(Path.Combine(target, "je-" + suffix)).FullName;
            win.Export.PickFolder = () => folder;
            pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
            await WaitFor(() => Browse(win).Dialogs.Open is ActionDialog);
            await Settle();
            pen.Tap(Part<Button>(win, "Separately"));
            await AnswerPaper(win, pen, answer, null);
            await Message(win, pen);
            var files = Directory.GetFiles(folder).Order().ToList();
            Check(files.Count == 2 && Lined(files.Single(f => !f.EndsWith("Ohne Muster.pdf")), 0) == withPaper && !Lined(files.Single(f => f.EndsWith("Ohne Muster.pdf")), 0),
                $"je Notiz eine PDF {suffix} Papiermuster");
        }

        // Nur Notizen ohne Muster: keine Frage
        await SelectNotes(win, pen, all: false, title: "Ohne Muster");
        var plainFile = Path.Combine(target, "ohne-muster.pdf");
        win.Export.PickFile = _ => plainFile;
        pen.Tap(Find<Button>(win.Library!, "ExportSelectionButton"));
        await Message(win, pen);
        Check(File.Exists(plainFile), "Notiz ohne Muster: Export ohne Rückfrage");
        Check(Snapshot(store.Root).SequenceEqual(before), "Export aus der Übersicht hat keine Notiz verändert");
    }

    private static async Task AnswerPaper(MainWindow win, FakePen pen, string answer, string? shot)
    {
        await WaitFor(() => Browse(win).Dialogs.Open?.FindName("WithPaper") is not null);
        await Settle();
        Check(Part<Button>(win, "WithPaper").ActualHeight >= 56 && Part<Button>(win, "WithoutPaper").ActualHeight >= 56, "Frage nach dem Papiermuster mit großen Knöpfen");
        if (shot is not null) Shot(win, shot);
        pen.Tap(Part<Button>(win, answer));
        await Settle();
    }

    private static async Task Message(MainWindow win, FakePen pen)
    {
        await WaitFor(() => Browse(win).Dialogs.Open is MessageDialog);
        await Settle();
        pen.Tap(Part<Button>(win, "CancelButton"));
        await Settle();
    }

    private static async Task SelectNotes(MainWindow win, FakePen pen, bool all, string? title = null)
    {
        var library = win.Library!;
        library.StopSelecting();
        await Settle();
        pen.Tap(Find<Button>(library, "SelectButton"));
        await Settle();
        if (all) pen.Tap(Find<Button>(library, "SelectAllButton"));
        else
        {
            var tiles = ObjectTests.Descendants<Button>(Find<ItemsControl>(library, "Notes"))
                .Where(b => b.ActualHeight >= 70 && b.DataContext?.GetType().GetProperty("Note")?.GetValue(b.DataContext) is NoteSummary);
            pen.Tap(tiles.First(b => ((NoteSummary)b.DataContext.GetType().GetProperty("Note")!.GetValue(b.DataContext)!).Title is var t && (title is null ? t != "Ohne Muster" : t == title)));
        }
        await Settle();
    }

    /// <summary>Versionsanzeige in den Einstellungen gegen die Angabe im Programm selbst.</summary>
    private static async Task Version(MainWindow win)
    {
        var browse = Browse(win);
        Find<RadioButton>(browse, "SettingsItem").IsChecked = true;
        await Settle();
        var settings = (SettingsView)Find<ContentControl>(browse, "Section").Content;
        var shown = Find<TextBlock>(settings, "VersionText");
        var file = FileVersionInfo.GetVersionInfo(typeof(SettingsView).Assembly.Location);
        var expected = "Version " + file.ProductVersion!.Split('+')[0];
        settings.BringIntoView();
        Find<TextBlock>(settings, "BuildText").BringIntoView();
        await Settle();
        Shot(win, "papier-12-einstellungen-version");
        Check(shown.Text == expected && shown.FontSize >= 20 && shown.IsVisible, $"Einstellungen zeigen „{shown.Text}“ (Programmdatei: {expected}, {file.ProductVersion})");
        Check(Find<TextBlock>(settings, "BuildText").Text.Contains("x64") || Find<TextBlock>(settings, "BuildText").Text.Contains("ARM64"), "Build und Architektur: " + Find<TextBlock>(settings, "BuildText").Text);
        browse.ShowNotes();
    }

    // --- PDF ---

    private static void CheckPdf(string file, Note note, bool withPaper)
    {
        using var temp = new TempStore();
        var exported = Importer.ImportAsNote(temp.Store, file);
        Check(exported.Pages.Count == note.Pages.Count, $"PDF {(withPaper ? "mit" : "ohne")} Muster: alle {note.Pages.Count} Seiten");
        using var renderer = new BackgroundRenderer(temp.Store);
        for (var i = 0; i < note.Pages.Count; i++)
        {
            var drawing = PaperDrawing.For(note.Pages[i]);
            if (drawing == PaperDrawing.Empty) continue;
            var img = renderer.Render(exported.Id, exported.Pages[i], 4)!;
            (double X, double Y) probe;
            uint argb;
            if (drawing.Dots.Count > 0)
            {
                var objects = note.Pages[i].Objects;
                probe = drawing.Dots.First(d => !objects.Any(o => d.X > o.Bounds.X - 5 && d.X < o.Bounds.Right + 5 && d.Y > o.Bounds.Y - 5 && d.Y < o.Bounds.Bottom + 5));
                argb = PaperDrawing.DotArgb;
            }
            else { var r = drawing.Lines[3]; probe = (20, r.Y + r.Height / 2); argb = PaperDrawing.LineArgb; }
            var color = TestFiles.At(img, probe.X / note.Pages[i].Width, probe.Y / note.Pages[i].Height);
            var expected = withPaper ? ((int)(argb >> 16 & 255), (int)(argb >> 8 & 255), (int)(argb & 255)) : (255, 255, 255);
            Check(Math.Abs(color.R - expected.Item1) <= 8 && Math.Abs(color.G - expected.Item2) <= 8 && Math.Abs(color.B - expected.Item3) <= 8,
                $"PDF Seite {i + 1} {(withPaper ? "mit" : "ohne")} Muster: {color}");
        }
    }

    private static int PageCount(string pdf)
    {
        using var temp = new TempStore();
        return Importer.ImportAsNote(temp.Store, pdf).Pages.Count;
    }

    /// <summary>Zeigt die Seite der PDF ein Papiermuster? Zählt Bildpunkte in Linien- oder Punktfarbe;
    /// Handschrift, Testbild und Test-PDF haben andere Farben.</summary>
    private static bool Lined(string pdf, int index)
    {
        using var temp = new TempStore();
        var note = Importer.ImportAsNote(temp.Store, pdf);
        using var renderer = new BackgroundRenderer(temp.Store);
        var img = renderer.Render(note.Id, note.Pages[index], 2)!;
        bool Like(int i, uint argb) => Math.Abs(img.Bgra[i + 2] - (int)(argb >> 16 & 255)) <= 10
            && Math.Abs(img.Bgra[i + 1] - (int)(argb >> 8 & 255)) <= 10 && Math.Abs(img.Bgra[i] - (int)(argb & 255)) <= 10;
        var count = 0;
        for (var i = 0; i < img.Bgra.Length; i += 4)
            if (Like(i, PaperDrawing.LineArgb) || Like(i, PaperDrawing.DotArgb)) count++;
        return count > 200;
    }

    // --- Oberfläche ---

    private static async Task OpenMenu(EditorView editor)
    {
        Find<Button>(editor, "PaperButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
        Check(Find<Popup>(editor, "PaperMenu").IsOpen, "Papiermenü offen");
    }

    private static void CloseMenu(EditorView editor)
    {
        foreach (var name in new[] { "PaperMenu", "ExportMenu" }) Find<Popup>(editor, name).IsOpen = false;
    }

    /// <summary>Wie ein Tipp: erst gewählt, dann Click.</summary>
    private static async Task Choose(EditorView editor, string name)
    {
        var choice = Find<RadioButton>(editor, name);
        choice.IsChecked = true;
        choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle();
    }

    private static void Zoom(EditorView editor, string which)
    {
        var more = Find<Popup>(editor, "MoreMenu");
        Find<Button>(editor, "MoreButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var buttons = ((StackPanel)((Border)more.Child).Child).Children.OfType<Button>().ToList();
        var index = which switch { "ZoomIn" => 0, "FitPage" => 2, _ => 3 };
        buttons[index].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>Nimmt den dunkelsten Bildpunkt in ±1 Seiteneinheit: Eine 0,25-mm-Linie ist bei kleinem Zoom schmaler als zwei Bildpunkte
    /// und wird geglättet; mittig auf ihr liegt aber ein Bildpunkt in voller Farbe.</summary>
    private static void CheckColor(InkSurface surface, double x, double y, uint argb, string what, int tolerance = 12)
    {
        var around = new List<Color>();
        for (var dx = -1.0; dx <= 1.0; dx += 0.25)
            for (var dy = -1.0; dy <= 1.0; dy += 0.25)
                around.Add(Pixel(surface, x + dx, y + dy));
        var actual = around.MinBy(c => c.R + c.G + c.B);
        Check(Near(actual, InkSurface.ToColor(argb), tolerance), $"{what}: {actual}");
    }

    private static void CheckWhite(InkSurface surface, double x, double y, string what)
    {
        var actual = Pixel(surface, x, y);
        Check(actual is { R: > 250, G: > 250, B: > 250 }, $"{what}: {actual}");
    }

    private static bool Near(Color a, Color b, int tolerance) => Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    /// <summary>Farbe des Blatts an einer Stelle in Seiteneinheiten, wie im Fenster zu sehen (mit Zoom). Rendert mit 2 Pixeln je Bildpunkt wie bei 200 %.</summary>
    private static Color Pixel(InkSurface surface, double x, double y)
    {
        // Bei starkem Zoom liegt die Stelle sonst außerhalb des sichtbaren Ausschnitts.
        surface.BringIntoView(new Rect(x - 30, y - 30, 60, 60));
        surface.UpdateLayout();
        var root = (FrameworkElement)VisualTreeHelper.GetChild(Window.GetWindow(surface)!, 0);
        var at = surface.TransformToAncestor(root).Transform(new Point(x, y));
        const double dpi = 192;
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(root);
        var pixel = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)(at.X * 2), (int)(at.Y * 2), 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private static List<string> Snapshot(string root) =>
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("werkzeuge.json"))
            .Select(f => Path.GetRelativePath(root, f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Order(StringComparer.Ordinal)];

    private static BrowseView Browse(MainWindow win) => (BrowseView)((ContentControl)win.FindName("Host")).Content;
    private static T Part<T>(MainWindow win, string name) where T : class => Find<T>(Browse(win).Dialogs.Open ?? throw new Exception("Kein Dialog offen"), name);

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using SkiaSharp;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Bilder drehen und zuschneiden (ab 0.14.0). Griffe und Knöpfe bedient der nachgebaute Stift (FakePen, simuliert);
/// Handschrift und Lage der Objekte werden zum Teil direkt über den Editor gesetzt (direkte Eingabe). Kein Surface-Nachweis.</summary>
internal static class ImageEditUiTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "bilder");
        // Der Teststift muss vor dem nächsten Fenster weg sein: Sonst stürzt PenIMC unter Wine beim neuen Fenster ab.
        var (noteId, expected) = await EditWithPen(dir, root);
        await ReopenAndExport(dir, root, noteId, expected);
    }

    private static async Task<(Guid, List<string>)> EditWithPen(string dir, string root)
    {
        var big = Path.Combine(dir, "gross-quer.png");
        var portrait = Path.Combine(dir, "hoch.jpg");
        var transparent = Path.Combine(dir, "transparent.png");
        File.WriteAllBytes(big, Quadrants(3000, 2000, SKEncodedImageFormat.Png));
        File.WriteAllBytes(portrait, Quadrants(600, 1000, SKEncodedImageFormat.Jpeg));
        File.WriteAllBytes(transparent, TransparentPng());

        var win = await Open(root);
        win.CreateNote();
        await Settle();
        var editor = win.Editor!;
        var surface = Find<InkSurface>(editor, "Surface");
        var page = Page(editor);
        var model = surface.Editor!;
        using var pen = new FakePen(win);

        // Drei Bilder über das Menü „Einfügen“, ein PDF-Objekt direkt; dann Lage direkt setzen (direkte Eingabe).
        await win.PlaceOnOpenAsync(big);
        await win.PlaceOnOpenAsync(portrait);
        await win.PlaceOnOpenAsync(transparent);
        using (var file = ImportFile.Open(WriteFile(dir, "objekt.pdf", TestFiles.TextPdf("Objekt"))))
            model.AddObjects(page, [PageObject.Create(file.Store(new NoteStore(root), editor.Note.Id, [0]).Single().Source, new(470, 680, 240, 240))]);
        Place(model, page, 0, new(120, 170, 450, 300));
        Place(model, page, 1, new(600, 150, 150, 250));
        Place(model, page, 2, new(120, 690, 220, 220));
        // Handschrift aller Werkzeuge quer über das große Bild (direkte Eingabe)
        model.AddStrokes(page,
        [
            TestFiles.Line(80, 260, 720, 260),
            TestFiles.Line(80, 300, 720, 300, 3, 0xB4545D66) with { Kind = InkKind.Pencil },
            TestFiles.Line(80, 340, 720, 340, 5, 0xFF0B47D9) with { Kind = InkKind.Fountain },
            TestFiles.Line(80, 380, 720, 380, 18, 0x66FFDD00) with { Kind = InkKind.Highlighter },
            TestFiles.Line(80, 400, 720, 400, 18, 0x66FFDD00) with { Kind = InkKind.Highlighter },
        ]);
        var strokes = page.Strokes;
        Select(editor, "ObjectTool");
        await Settle();
        await Task.Delay(1500);
        var image = page.Objects[0];
        var others = page.Objects.RemoveAt(0);

        // --- Auswahl und Drehgriff ---
        pen.Tap(surface, Center(image.Bounds));
        Check(surface.SelectedObjectId == image.Id && Find<Button>(editor, "CropButton").IsVisible, "Bild gewählt: „Zuschneiden“ sichtbar");
        Check(Find<Button>(editor, "CropButton").ActualHeight >= 48, "„Zuschneiden“ ist groß genug");
        Check(Find<TextBlock>(editor, "ObjectHint").Text.Contains("(0°)"), "Hinweis zeigt die Drehung");
        await Settle();
        Shot(win, "bild-1-gewaehlt");

        // --- Frei drehen im Uhrzeigersinn ---
        var stepsBefore = UndoSteps(model);
        RotateBy(pen, surface, 37);
        var rotated = page.Objects[0];
        Check(Near(rotated.Rotation, 37, 1.2), $"frei gedreht: {rotated.Rotation:0.0}° (Ziel 37°)");
        Check(rotated.Bounds == image.Bounds && rotated.Crop is null, "Drehen verschiebt und skaliert nicht");
        Check(page.Strokes == strokes && page.Objects.RemoveAt(0).SequenceEqual(others), "Handschrift und andere Objekte unverändert");
        Check(UndoSteps(model) == stepsBefore + 1, "ein Drehvorgang ist ein Rückgängig-Schritt");
        Check(Find<TextBlock>(editor, "ObjectHint").Text.Contains("(37°)"), "Hinweis zeigt 37°");
        await Settle();
        await Task.Delay(500);
        Shot(win, "bild-2-gedreht-37");

        // --- Einrasten bei 90°, Weiterdrehen löst, jeder Winkel erreichbar ---
        var live = new List<double>();
        RotateBy(pen, surface, 49, during: () => live.Add(surface.SelectedObjectRotation ?? -1), keepDown: true);   // 37 + 49 = 86 → 90
        Check(live[^1] == 90, $"bei 86° rastet es auf 90° ein (angezeigt {live[^1]:0.0}°)");
        await Settle();
        Shot(win, "bild-3-eingerastet-90");
        ContinueBy(pen, surface, 11, during: () => live.Add(surface.SelectedObjectRotation ?? -1));                // 97: gelöst
        Check(Near(live[^1], 97, 1.2), $"Weiterdrehen über den Rastbereich löst: {live[^1]:0.0}°");
        ContinueBy(pen, surface, -4, during: () => live.Add(surface.SelectedObjectRotation ?? -1));                // 93: frei
        Check(Near(live[^1], 93, 1.2), $"zurück in den Rastbereich bleibt frei: {live[^1]:0.0}°");
        EndDrag(pen);
        Check(Near(page.Objects[0].Rotation, 93, 1.2), $"93° bleibt nach dem Abheben: {page.Objects[0].Rotation:0.0}°");
        Check(UndoSteps(model) == stepsBefore + 2, "ganzer Drehvorgang mit Einrasten ist ein Schritt");

        // --- Gegen den Uhrzeigersinn über 0° hinweg ---
        RotateBy(pen, surface, -113);   // 93 − 113 = −20 → 340
        Check(Near(page.Objects[0].Rotation, 340, 1.2), $"gegen den Uhrzeigersinn: {page.Objects[0].Rotation:0.0}°");

        // --- Andere Zoomstufe: Griffe passen weiter ---
        Zoom(editor, "ZoomIn");
        Zoom(editor, "ZoomIn");
        await Settle();
        await Task.Delay(500);
        RotateBy(pen, surface, 18);     // 358 → rastet auf 0°
        Check(page.Objects[0].Rotation == 0, $"vergrößert: Drehen und Einrasten auf 0° ({page.Objects[0].Rotation:0.0}°)");
        RotateBy(pen, surface, 180 + 15);
        Check(Near(page.Objects[0].Rotation, 195, 1.2), $"vergrößert: frei auf 195° ({page.Objects[0].Rotation:0.0}°)");
        Zoom(editor, "FitPage");
        await Settle();
        await Task.Delay(500);
        Shot(win, "bild-4-gedreht-195");

        // Rückgängig: genau ein Drehvorgang je Schritt
        Tap(pen, editor, "UndoButton");
        Check(page.Objects[0].Rotation == 0, "Rückgängig nimmt den letzten Drehvorgang zurück");
        Tap(pen, editor, "UndoButton");
        Check(Near(page.Objects[0].Rotation, 340, 1.2), "und den davor");
        Check(page.Strokes == strokes, "Striche nach Rückgängig unverändert");

        // --- Zuschneiden: Abbrechen ändert nichts ---
        var beforeCrop = page.Objects[0];
        var steps = UndoSteps(model);
        Tap(pen, editor, "CropButton");
        Check(surface.IsCropping && Find<Button>(editor, "CropApplyButton").IsVisible && !Find<Button>(editor, "DeleteObjectButton").IsVisible, "Zuschneiden beginnt, Leiste zeigt Übernehmen/Abbrechen");
        foreach (var name in new[] { "CropApplyButton", "CropCancelButton", "CropWholeButton" })
            Check(Find<Button>(editor, name).ActualHeight >= 48, name + " ist groß genug");
        await Settle();
        await Task.Delay(1200);
        Shot(win, "bild-5-zuschneiden-start");
        DragCrop(pen, surface, CropHandle.Right, -120, 0);
        DragCrop(pen, surface, CropHandle.TopLeft, 60, 40);
        Check(page.Objects[0] == beforeCrop, "während des Zuschneidens bleibt die Notiz unverändert");
        Tap(pen, editor, "CropCancelButton");
        Check(!surface.IsCropping && page.Objects[0] == beforeCrop && UndoSteps(model) == steps, "Abbrechen: Bild und Rückgängig-Liste unverändert");

        // --- Zuschneiden mit allen Griffarten, Übernehmen ist ein Schritt ---
        Tap(pen, editor, "CropButton");
        DragCrop(pen, surface, CropHandle.Right, -120, 0);
        DragCrop(pen, surface, CropHandle.Bottom, 0, -60);
        DragCrop(pen, surface, CropHandle.TopLeft, 60, 40);
        DragCrop(pen, surface, CropHandle.Inside, -30, 10);
        await Settle();
        await Task.Delay(800);
        Shot(win, "bild-6-zuschneiden-gezogen");
        Tap(pen, editor, "CropApplyButton");
        var cropped = page.Objects[0];
        Check(cropped.Crop is { } c && Near(c.Width * 450, 450 - 180, 4) && Near(c.Height * 300, 300 - 100, 4), $"Ausschnitt übernommen: {cropped.Crop}");
        Check(cropped == ImageCropping.WithCrop(beforeCrop, cropped.Crop!.Value), "sichtbarer Inhalt bleibt an seiner Stelle (gleiche Rechnung wie im Kern)");
        Check(cropped.Rotation == beforeCrop.Rotation && UndoSteps(model) == steps + 1, "Zuschneiden ist ein Schritt, Drehung bleibt");
        Check(page.Strokes == strokes && page.Objects.RemoveAt(0).SequenceEqual(others), "Handschrift und andere Objekte beim Zuschneiden unverändert");
        await Settle();
        await Task.Delay(1200);
        Shot(win, "bild-7-zugeschnitten");

        // --- Drehen → Zuschneiden → Drehen → wieder einblenden ---
        RotateBy(pen, surface, 40);
        Check(page.Objects[0].Crop == cropped.Crop && Near(page.Objects[0].Rotation, (cropped.Rotation + 40) % 360, 1.2), $"zugeschnittenes Bild dreht mit seinem Ausschnitt ({page.Objects[0].Rotation:0.0}°)");
        var turned = page.Objects[0];
        Tap(pen, editor, "CropButton");
        Tap(pen, editor, "CropWholeButton");
        await Settle();
        await Task.Delay(1200);
        Shot(win, "bild-8-ganzes-bild");
        Tap(pen, editor, "CropApplyButton");
        var whole = page.Objects[0];
        Check(whole.Crop is null && whole.Rotation == turned.Rotation, "„Ganzes Bild“ blendet alles wieder ein, Drehung bleibt");
        Check(Near(whole.Bounds.Width, 450, .01) && Near(whole.Bounds.Height, 300, .01), "ursprüngliche Größe ohne Qualitäts-/Datenverlust (kein neuer Import)");
        var full = ImageCropping.FullImage(turned);
        var corner = ObjectGeometry.ToPage(turned.Bounds, turned.Rotation, full.X, full.Y);
        var cornerNow = ObjectGeometry.ToPage(whole.Bounds, whole.Rotation, whole.Bounds.X, whole.Bounds.Y);
        Check(Near(corner.X, cornerNow.X, .01) && Near(corner.Y, cornerNow.Y, .01), "wieder eingeblendete Teile liegen an ihrer alten Stelle");
        await Settle();
        await Task.Delay(1200);

        // --- Treffer am gedrehten Umriss ---
        Tap(pen, surface, new Point(page.Width - 5, page.Height - 5));
        Check(surface.SelectedObjectId is null, "Tipp daneben hebt die Auswahl auf");
        var tip = ObjectGeometry.ToPage(whole.Bounds, whole.Rotation, whole.Bounds.X + 10, whole.Bounds.Y + 10);
        pen.Tap(surface, new Point(tip.X, tip.Y));
        Check(surface.SelectedObjectId == whole.Id, "gedrehtes Bild ist an seiner sichtbaren Ecke wählbar");

        // --- Blattrand: Überstand bleibt, wird nie größer ---
        Place(model, page, 0, whole.Bounds with { X = 200, Y = 20 });
        model.ReplaceObject(page, page.Objects[0] with { Rotation = 0 });
        RotateBy(pen, surface, 90);
        var standing = page.Objects[0];
        var extent = ObjectGeometry.Extent(standing);
        Check(standing.Rotation == 90 && standing.Bounds.X == 200 && standing.Bounds.Y == 20 && extent.Y < 0, $"90° am oberen Rand: steht über ({extent.Y:0} Einheiten), nichts verschoben");
        await Settle();
        await Task.Delay(1000);
        Shot(win, "bild-9-ueberstand");
        DragBody(pen, surface, Center(standing.Bounds) + new Vector(0, 40), new Vector(0, -200));
        Check(Near(ObjectGeometry.Extent(page.Objects[0]).Y, extent.Y, .01), "nach oben ziehen bringt es nicht weiter hinaus");
        DragBody(pen, surface, Center(page.Objects[0].Bounds), new Vector(0, 150));
        Check(ObjectGeometry.Extent(page.Objects[0]).Y >= -0.01, "nach unten gezogen liegt es ganz auf dem Blatt");
        Check(page.Strokes == strokes, "Striche nach allen Bildänderungen unverändert");

        // --- Seitenkopie unabhängig, Rückgängig nach Seitenwechsel und Umsortieren ---
        var originalPage = page;
        var originalImage = page.Objects[0];
        Tap(pen, editor, "DuplicatePageButton");
        var copy = Page(editor);
        Check(copy != originalPage && copy.Objects[0].Rotation == originalImage.Rotation, "Seite dupliziert, Kopie geöffnet");
        Select(editor, "ObjectTool");
        pen.Tap(surface, Center(copy.Objects[0].Bounds));
        RotateBy(pen, surface, 30);
        Tap(pen, editor, "CropButton");
        DragCrop(pen, surface, CropHandle.Left, 80, 0);
        Tap(pen, editor, "CropApplyButton");
        Check(originalPage.Objects[0] == originalImage, "Bearbeiten der Kopie ändert das Original nicht");
        var copyImage = copy.Objects[0];
        editor.MovePage(copy, editor.Note.Pages.IndexOf(copy) - 1); // Kopie nach vorn (das Ziehen selbst prüft PageOrderUiTests)
        Find<ListBox>(editor, "PageList").SelectedIndex = 1;       // Original anzeigen
        await Settle();
        Check(Page(editor) == originalPage, "Original angezeigt");
        Tap(pen, editor, "UndoButton");                            // nimmt das Umsortieren zurück
        Tap(pen, editor, "UndoButton");                            // nimmt das Zuschneiden der Kopie zurück
        Check(Page(editor) == copy && copy.Objects[0].Crop is null && Near(copy.Objects[0].Rotation, (originalImage.Rotation + 30) % 360, 1.2),
            "Rückgängig nach Seitenwechsel und Umsortieren trifft die Kopie");
        Check(originalPage.Objects[0] == originalImage, "Original bleibt dabei unverändert");
        RotateWith(model, copy, copyImage);                        // danach weiter bearbeiten (direkt)

        // --- Wiederöffnen und Export ---
        await WaitFor(() => Find<TextBlock>(editor, "Status").Text == "Gespeichert");
        var expected = editor.Note.Pages.Select(TestNotes.Content).ToList();
        var noteId = editor.Note.Id;
        Check(await win.CloseEditorAsync(), "Notiz geschlossen");
        var noteJson = File.ReadAllBytes(Path.Combine(root, noteId.ToString("N"), "note.json"));
        Check(JsonDocument.Parse(noteJson).RootElement.GetProperty("schema").GetInt32() == 4, "Notizdatei Version 4");
        win.Close();
        return (noteId, expected);
    }

    private static async Task ReopenAndExport(string dir, string root, Guid noteId, List<string> expected)
    {
        var win = await Open(root);
        win.OpenNote(noteId);
        await Settle();
        var editor = win.Editor!;
        Check(editor.Note.Pages.Select(TestNotes.Content).SequenceEqual(expected), "nach dem Wiederöffnen gleich (Drehung, Ausschnitt, Lage)");
        await Task.Delay(1500);
        Shot(win, "bild-10-wieder-geoeffnet");
        var pdf = Path.Combine(dir, "bilder-export.pdf");
        Check(await win.ExportOpenAsync(pdf), "Export der Notiz");
        CheckExport(root, editor.Note, pdf, dir);
        await win.CloseEditorAsync();
        win.Close();
    }

    private static void RotateWith(NoteEditor model, NotePage page, PageObject image) => model.ReplaceObject(page, image with { Rotation = 12.5 });

    /// <summary>PDF wieder einlesen und gegen die Seitenvorschau prüfen: Winkel und Ausschnitt wie auf dem Bildschirm, kein Rahmen, kein Griff.</summary>
    private static void CheckExport(string root, Note note, string pdf, string dir)
    {
        var store = new NoteStore(root);
        var exportStore = new NoteStore(Path.Combine(dir, "bilder-export"));
        var exported = Importer.ImportAsNote(exportStore, pdf);
        using var renderer = new BackgroundRenderer(store);
        using var exportRenderer = new BackgroundRenderer(exportStore);
        for (var i = 0; i < note.Pages.Count; i++)
        {
            var onPage = PageThumbnail.Render(renderer, note.Id, note.Pages[i], 500);
            var inExport = PageThumbnail.Render(exportRenderer, exported.Id, exported.Pages[i], 500);
            var different = 0;
            for (var y = 0; y < onPage.Height; y++)
                for (var x = 0; x < 500; x++)
                {
                    double u = (x + .5) / 500, v = (y + .5) / onPage.Height;
                    if (!TestFiles.Near(TestFiles.At(onPage, u, v), TestFiles.At(inExport, u, v))) different++;
                }
            Check(different < 500 * onPage.Height * 0.02, $"Export Seite {i + 1} wie die Seite ({different} abweichende Pixel)");
        }
    }

    // --- Stift ---

    private static Vector _lastPointer;
    private static Point _center;

    /// <summary>Drehgriff greifen und um degrees um die Bildmitte führen (positiv: im Uhrzeigersinn), dann abheben.</summary>
    private static void RotateBy(FakePen pen, InkSurface surface, double degrees, Action? during = null, bool keepDown = false)
    {
        var image = surface.SelectedObject!;
        var handle = RotationHandle(surface);
        _center = Center(image.Bounds);
        _lastPointer = handle - _center;
        var start = pen.Position(surface, handle);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        ContinueBy(pen, surface, degrees, during);
        if (!keepDown) EndDrag(pen);
    }

    private static void ContinueBy(FakePen pen, InkSurface surface, double degrees, Action? during = null)
    {
        var steps = Math.Max(4, (int)Math.Ceiling(Math.Abs(degrees) / 3));
        var from = _lastPointer;
        for (var i = 1; i <= steps; i++)
        {
            var (x, y) = ObjectGeometry.RotateVector(from.X, from.Y, degrees * i / steps);
            _lastPointer = new Vector(x, y);
            _lastWindow = pen.Position(surface, _center + _lastPointer);
            pen.Move(_lastWindow);
        }
        during?.Invoke();
    }

    private static Point _lastWindow;

    private static void EndDrag(FakePen pen) => pen.Up(_lastWindow);

    private static Point RotationHandle(InkSurface surface)
    {
        var (x, y) = surface.RotationHandlePosition!.Value;
        return new Point(x, y);
    }

    /// <summary>Zuschneidegriff ziehen; dx, dy im ungedrehten Bild (Seiteneinheiten).</summary>
    private static void DragCrop(FakePen pen, InkSurface surface, CropHandle handle, double dx, double dy)
    {
        var image = surface.SelectedObject!;
        var (x, y) = surface.CropHandlePosition(handle)!.Value;
        var (mx, my) = ObjectGeometry.RotateVector(dx, dy, image.Rotation);
        DragBody(pen, surface, new Point(x, y), new Vector(mx, my));
    }

    private static void DragBody(FakePen pen, InkSurface surface, Point from, Vector distance)
    {
        var start = pen.Position(surface, from);
        pen.Hover(start);
        pen.Down(start);
        pen.PressMessage(start);
        for (var i = 1; i <= 10; i++) pen.Move(pen.Position(surface, from + distance * i / 10));
        _lastWindow = pen.Position(surface, from + distance);
        pen.Up(_lastWindow);
    }

    private static void Tap(FakePen pen, EditorView editor, string button)
    {
        var target = Find<Button>(editor, button);
        Check(target.IsEnabled && target.IsVisible, button + " ist bedienbar");
        pen.Tap(target);
    }

    private static void Tap(FakePen pen, InkSurface surface, Point at) => pen.Tap(surface, at);

    // --- Hilfen ---

    private static int UndoSteps(NoteEditor model)
    {
        var list = typeof(NoteEditor).GetField("_undo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(model)!;
        return (int)list.GetType().GetProperty("Count")!.GetValue(list)!;
    }

    private static void Place(NoteEditor model, NotePage page, int index, ObjectBounds bounds) => model.SetObjectBounds(page, page.Objects[index].Id, bounds);

    /// <summary>Zoom wie über das Menü „…“, aber ohne Menüfenster: Unter Wine öffnet sich ein Popup bei aktivem Teststift nicht
    /// (PenContexts, siehe PaperUiTests). Ruft dieselben Handler wie die Menüknöpfe.</summary>
    private static void Zoom(EditorView editor, string which)
    {
        var handler = which switch { "ZoomIn" => "OnZoomIn", "FitPage" => "OnFitPage", _ => "OnFitWidth" };
        var method = typeof(EditorView).GetMethod(handler, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                     ?? throw new Exception("Nicht gefunden: " + handler);
        method.Invoke(editor, [editor, new RoutedEventArgs()]);
    }

    private static string WriteFile(string dir, string name, byte[] data)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static Point Center(ObjectBounds b) => new(b.X + b.Width / 2, b.Y + b.Height / 2);

    private static bool Near(double a, double b, double tolerance) => Math.Abs(a - b) <= tolerance;

    private static byte[] Quadrants(int w, int h, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.DrawRect(0, 0, w / 2f, h / 2f, new SKPaint { Color = SKColors.Red });
            canvas.DrawRect(w / 2f, 0, w / 2f, h / 2f, new SKPaint { Color = new SKColor(0, 200, 0) });
            canvas.DrawRect(0, h / 2f, w / 2f, h / 2f, new SKPaint { Color = SKColors.Blue });
            canvas.DrawRect(w / 2f, h / 2f, w / 2f, h / 2f, new SKPaint { Color = SKColors.Yellow });
            canvas.DrawCircle(w / 2f, h / 2f, Math.Min(w, h) / 6f, new SKPaint { Color = SKColors.White });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 92);
        return data.ToArray();
    }

    private static byte[] TransparentPng()
    {
        using var bitmap = new SKBitmap(200, 200);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawCircle(100, 100, 70, new SKPaint { Color = new SKColor(0x05, 0x69, 0x5F), IsAntialias = true });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task<MainWindow> Open(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        return win;
    }
}

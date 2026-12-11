using System.Text.Json;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Bilder drehen und zuschneiden (ab 0.14.0): Geometrie, Einrasten, Rückgängig, Speichern, Kopien, Papierkorb, Sicherung, Export.</summary>
public class ImageEditTests
{
    private static readonly PageBackground AnyImage = new(BackgroundKind.Image, "x.png", 0);

    private static (double X, double Y) Round((double X, double Y) p) => (Math.Round(p.X, 6), Math.Round(p.Y, 6));

    // --- Einrasten ---

    private static double Drag(RotationDrag drag, params double[] pointer)
    {
        foreach (var angle in pointer) drag.Update(ObjectGeometry.NormalizeAngle(angle));
        return drag.Angle;
    }

    [Fact]
    public void Rotation_snaps_at_all_four_stops_in_both_directions()
    {
        foreach (var stop in new[] { 0.0, 90, 180, 270 })
        {
            // Von 30° davor heran: ab 5° davor steht das Bild genau auf der Raststellung.
            var clockwise = new RotationDrag(stop - 30 + 360, 0);
            Assert.Equal(ObjectGeometry.NormalizeAngle(stop - 6), Drag(clockwise, 10, 20, 24), 6);
            Assert.Equal(stop, Drag(clockwise, 25.5));
            Assert.Equal(stop, Drag(clockwise, 30, 34.9));
            Assert.True(clockwise.IsSnapped);

            var counter = new RotationDrag(stop + 30, 0);
            Assert.Equal(stop, Drag(counter, -10, -20, -26));
            Assert.Equal(stop, Drag(counter, -34.9));
        }
    }

    [Fact]
    public void Turning_further_releases_the_stop_and_every_angle_stays_reachable()
    {
        var drag = new RotationDrag(80, 0);
        Assert.Equal(90, Drag(drag, 5, 10, 14));
        Assert.Equal(95.5, Drag(drag, 15.5), 6);                  // über 5° hinaus: gelöst, folgt dem Stift
        Assert.Equal(92, Drag(drag, 12), 6);                      // zurück in den Rastbereich: bleibt frei
        Assert.Equal(88, Drag(drag, 8), 6);                       // auch auf der anderen Seite
        Assert.Equal(89.5, Drag(drag, 9.5), 6);
        Assert.Equal(101, Drag(drag, 21), 6);                     // weiter als 10° weg: wieder scharf
        Assert.Equal(90, Drag(drag, 14));

        var nearZero = new RotationDrag(0, 0);
        Assert.Equal(0, Drag(nearZero, 3));                       // ein gerades Bild rastet zuerst
        Assert.Equal(2, Drag(nearZero, 6, 2), 6);                 // 2° nach Weiterdrehen und zurück
        Assert.Equal(358, Drag(nearZero, -2), 6);                 // auch gegen den Uhrzeigersinn
    }

    [Fact]
    public void Image_slightly_off_a_stop_can_be_fine_tuned_without_jumping()
    {
        var drag = new RotationDrag(92, 300);
        Assert.Equal(93, Drag(drag, 301), 6);
        Assert.Equal(91, Drag(drag, 299), 6);
        Assert.Equal(89, Drag(drag, 297), 6);
    }

    [Fact]
    public void Several_full_turns_do_not_jump()
    {
        var drag = new RotationDrag(0, 0);
        double angle = 0;
        for (var step = 1; step <= 72 * 3 + 6; step++) angle = Drag(drag, step * 5 + 0.5);
        Assert.Equal(30.5, angle, 6);
    }

    // --- Geometrie ---

    [Fact]
    public void Rotated_object_is_hit_and_handled_where_it_is_shown()
    {
        var bounds = new ObjectBounds(100, 100, 200, 100);
        Assert.True(ObjectGeometry.Contains(bounds, 90, 200, 60));    // hochkant: oben über dem ungedrehten Rahmen
        Assert.False(ObjectGeometry.Contains(bounds, 90, 120, 150));  // links davon ist jetzt leer
        var extent = ObjectGeometry.Extent(bounds, 90);
        Assert.Equal(new ObjectBounds(150, 50, 100, 200), extent);

        var page = new NotePage();
        // Die Ecke „oben links“ des Bildes liegt nach 90° oben rechts.
        Assert.Equal((250, 50), Round(ObjectGeometry.HandleCenter(bounds, 90, ObjectCorner.TopLeft, 14, page)));
        Assert.Equal(ObjectCorner.TopLeft, ObjectGeometry.FindHandle(bounds, 90, 245, 55, 14, 28, page));
    }

    [Fact]
    public void Resizing_a_rotated_image_keeps_the_opposite_corner_and_the_aspect()
    {
        var page = new NotePage();
        var start = new ObjectBounds(200, 300, 200, 100);
        const double rotation = 30;
        var fixedBefore = ObjectGeometry.ToPage(start, rotation, start.X, start.Y);
        var (dx, dy) = ObjectGeometry.RotateVector(40, 20, rotation);
        var result = ObjectGeometry.Resize(start, rotation, ObjectCorner.BottomRight, dx, dy, page);

        Assert.Equal(2, result.Width / result.Height, 6);
        Assert.Equal(240, result.Width, 6);
        Assert.Equal(Round(fixedBefore), Round(ObjectGeometry.ToPage(result, rotation, result.X, result.Y)));
    }

    [Fact]
    public void Overhanging_image_never_moves_or_grows_further_out_and_fitting_objects_stay_on_the_page()
    {
        var page = new NotePage { Width = 400, Height = 600 };
        // 300 × 100, um 90° gedreht: 100 breit, 300 hoch; ragt oben 50 über.
        var bounds = new ObjectBounds(50, 50, 300, 100);
        Assert.Equal(-50, ObjectGeometry.Extent(bounds, 90).Y, 6);

        var up = ObjectGeometry.Extent(ObjectGeometry.Move(bounds, 90, 0, -100, page), 90);
        Assert.Equal(-50, up.Y, 6);                                  // nicht weiter hinaus
        var down = ObjectGeometry.Extent(ObjectGeometry.Move(bounds, 90, 0, 400, page), 90);
        Assert.Equal(600, down.Bottom, 6);
        var back = ObjectGeometry.Extent(ObjectGeometry.Move(ObjectGeometry.Move(bounds, 90, 0, 100, page), 90, 0, -200, page), 90);
        Assert.Equal(0, back.Y, 6);                                  // einmal drin, bleibt es drin

        var grown = ObjectGeometry.Resize(bounds, 90, ObjectCorner.TopLeft, 100, -100, page);
        var grownExtent = ObjectGeometry.Extent(grown, 90);
        Assert.True(grownExtent.Y >= -50 - 1e-6 && grownExtent.X >= -1e-6 && grownExtent.Right <= 400 + 1e-6 && grownExtent.Bottom <= 600 + 1e-6);

        // Breiter als das Blatt: seitlich nur so weit, wie es das Blatt ganz überdeckt.
        var wide = new ObjectBounds(-100, 100, 600, 100);
        Assert.Equal(-200, ObjectGeometry.Move(wide, 0, -500, 0, page).X, 6);
        Assert.Equal(0, ObjectGeometry.Move(wide, 0, 500, 0, page).X, 6);
    }

    [Fact]
    public void Unrotated_objects_move_and_resize_exactly_as_before()
    {
        var page = new NotePage();
        var start = new ObjectBounds(100, 100, 200, 100);
        Assert.Equal(new ObjectBounds(0, 0, 200, 100), ObjectGeometry.Move(start, -500, -500, page));
        Assert.Equal(new ObjectBounds(page.Width - 200, page.Height - 100, 200, 100), ObjectGeometry.Move(start, 5000, 5000, page));
        var resized = ObjectGeometry.Resize(start, ObjectCorner.BottomRight, 5000, 5000, page);
        Assert.Equal((100, 100), (resized.X, resized.Y));
        Assert.Equal(page.Width, resized.Right, 9);
    }

    // --- Zuschneiden ---

    [Fact]
    public void Cropping_keeps_the_visible_content_where_it_is_even_when_rotated()
    {
        var original = PageObject.Create(AnyImage, new(100, 200, 400, 300)) with { Rotation = 37 };
        var full = ImageCropping.FullImage(original);
        // Ein Bildpunkt bei 70 % / 60 % des Bildes, vorher auf dem Blatt:
        var before = ObjectGeometry.ToPage(original.Bounds, 37, full.X + .7 * full.Width, full.Y + .6 * full.Height);

        var cropped = ImageCropping.WithCrop(original, new ObjectCrop(.5, .25, .4, .5));
        Assert.Equal((160, 150), (Math.Round(cropped.Bounds.Width, 6), Math.Round(cropped.Bounds.Height, 6)));
        var croppedFull = ImageCropping.FullImage(cropped);
        var after = ObjectGeometry.ToPage(cropped.Bounds, 37, croppedFull.X + .7 * croppedFull.Width, croppedFull.Y + .6 * croppedFull.Height);
        Assert.Equal(Round(before), Round(after));

        // Wieder ganz einblenden: dasselbe Bild an derselben Stelle wie vor dem Zuschneiden.
        var revealed = ImageCropping.WithCrop(cropped, ObjectCrop.Full);
        Assert.Null(revealed.Crop);
        Assert.Equal(37, revealed.Rotation);
        Assert.Equal(Round((original.Bounds.X, original.Bounds.Y)), Round((revealed.Bounds.X, revealed.Bounds.Y)));
        Assert.Equal(Round((original.Bounds.Width, original.Bounds.Height)), Round((revealed.Bounds.Width, revealed.Bounds.Height)));
    }

    [Fact]
    public void Every_crop_handle_moves_only_its_edges_and_snaps_to_whole_pixels()
    {
        var full = new ObjectBounds(0, 0, 400, 300);
        var start = new ObjectCrop(.25, .25, .5, .5);
        (int, int) pixels = (40, 30);

        Assert.Equal(new ObjectCrop(.1, .25, .65, .5), Rounded(ImageCropping.Drag(start, CropHandle.Left, -60, 99, full, pixels)));
        Assert.Equal(new ObjectCrop(.25, .25, .6, .5), Rounded(ImageCropping.Drag(start, CropHandle.Right, 42, 0, full, pixels)));
        Assert.Equal(new ObjectCrop(.25, 0, .5, .75), Rounded(ImageCropping.Drag(start, CropHandle.Top, 0, -300, full, pixels)));
        Assert.Equal(new ObjectCrop(.25, .25, .5, .75), Rounded(ImageCropping.Drag(start, CropHandle.Bottom, 0, 300, full, pixels)));
        Assert.Equal(new ObjectCrop(0, 0, .75, .75), Rounded(ImageCropping.Drag(start, CropHandle.TopLeft, -500, -500, full, pixels)));
        Assert.Equal(new ObjectCrop(.25, 0, .75, .75), Rounded(ImageCropping.Drag(start, CropHandle.TopRight, 500, -500, full, pixels)));
        Assert.Equal(new ObjectCrop(.25, .25, .75, .75), Rounded(ImageCropping.Drag(start, CropHandle.BottomRight, 500, 500, full, pixels)));
        Assert.Equal(new ObjectCrop(0, .25, .75, .75), Rounded(ImageCropping.Drag(start, CropHandle.BottomLeft, -500, 500, full, pixels)));
        // Verschieben behält die Größe und bleibt im Bild.
        Assert.Equal(new ObjectCrop(.5, 0, .5, .5), Rounded(ImageCropping.Drag(start, CropHandle.Inside, 900, -900, full, pixels)));
    }

    [Fact]
    public void Crop_never_gets_smaller_than_the_minimum_or_one_pixel()
    {
        var full = new ObjectBounds(0, 0, 400, 300);
        var start = new ObjectCrop(.25, .25, .5, .5);
        var tiny = ImageCropping.Drag(start, CropHandle.Right, -1000, 0, full, (4000, 3000));
        Assert.Equal(ImageCropping.MinSide, tiny.Width * full.Width, 6);
        var fewPixels = ImageCropping.Drag(ObjectCrop.Full, CropHandle.Bottom, 0, -1000, full, (2, 2));
        Assert.Equal(0.5, fewPixels.Height, 9);   // ein Bildpunkt ist hier mehr als die Mindestgröße
        Assert.True(fewPixels.IsValid);
    }

    private static ObjectCrop Rounded(ObjectCrop c) => new(Math.Round(c.X, 9), Math.Round(c.Y, 9), Math.Round(c.Width, 9), Math.Round(c.Height, 9));

    // --- Rückgängig ---

    [Fact]
    public void Rotating_and_cropping_are_one_undo_step_each_and_touch_nothing_else()
    {
        var page = new NotePage();
        var other = new NotePage();
        var editor = new NoteEditor(new Note { Pages = { page, other } });
        var image = PageObject.Create(AnyImage, new(100, 100, 200, 100));
        var pdf = PageObject.Create(new PageBackground(BackgroundKind.Pdf, "y.pdf", 0), new(400, 400, 100, 100));
        editor.AddObjects(page, [image, pdf]);
        editor.AddStrokes(page, [Line(0, 0, 300, 300), Line(0, 0, 300, 300, 18, 0x66FFDD00) with { Kind = InkKind.Highlighter }]);
        var strokes = page.Strokes;

        editor.ReplaceObject(page, image with { Rotation = 45 });
        editor.ReplaceObject(page, ImageCropping.WithCrop(page.Objects[0], new ObjectCrop(0, 0, .5, 1)));
        Assert.Equal(strokes, page.Strokes);
        Assert.Same(pdf, page.Objects[1]);
        Assert.Throws<ArgumentException>(() => editor.ReplaceObject(page, pdf with { Rotation = 10 }));

        // Seite umsortieren, dann rückgängig: zuerst das Umsortieren, dann Zuschnitt, dann Drehung, jeweils auf der richtigen Seite.
        editor.MovePage(page, 1);
        editor.Undo();
        Assert.Same(page, editor.Note.Pages[0]);
        Assert.Same(page, editor.Undo());
        Assert.Equal((45.0, (ObjectCrop?)null), (page.Objects[0].Rotation, page.Objects[0].Crop));
        Assert.Same(page, editor.Undo());
        Assert.Equal(image, page.Objects[0]);
        Assert.Equal(strokes, page.Strokes);
    }

    // --- Speichern, Kopien, Papierkorb, Sicherung ---

    private static (TempStore T, Note Note, PageObject Image) StoredNoteWithImage(SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        var t = new TempStore();
        var note = new Note { Title = "Bild", Pages = { new NotePage() } };
        using var file = ImportFile.Open(t.Write(format == SKEncodedImageFormat.Png ? "q.png" : "q.jpg", Quadrants(400, 300, format)));
        var source = file.Store(t.Store, note.Id, [0]).Single().Source;
        var image = PageObject.Create(source, new(100, 150, 400, 300));
        var editor = new NoteEditor(note);
        editor.AddObjects(note.Pages[0], [image]);
        editor.AddStroke(note.Pages[0], Line(50, 300, 700, 300));
        t.Store.Save(note);
        return (t, note, image);
    }

    private static string NoteFile(TempStore t, Note note) => Path.Combine(t.Store.Root, note.Id.ToString("N"), "note.json");

    private static int SchemaOf(byte[] json) => JsonDocument.Parse(json).RootElement.GetProperty("schema").GetInt32();

    [Fact]
    public void Unedited_notes_stay_byte_for_byte_and_edited_ones_round_trip_with_version_4()
    {
        var (t, note, image) = StoredNoteWithImage();
        using var _ = t;
        var before = File.ReadAllBytes(NoteFile(t, note));
        Assert.Equal(2, SchemaOf(before));
        Assert.DoesNotContain("rotation", File.ReadAllText(NoteFile(t, note)));
        t.Store.Save(t.Store.Load(note.Id));
        Assert.Equal(before, File.ReadAllBytes(NoteFile(t, note)));

        var edited = ImageCropping.WithCrop(image with { Rotation = 123.25 }, new ObjectCrop(.25, .1, .5, .6));
        new NoteEditor(note).ReplaceObject(note.Pages[0], edited);
        t.Store.Save(note);
        Assert.Equal(4, SchemaOf(File.ReadAllBytes(NoteFile(t, note))));
        var loaded = new NoteStore(t.Store.Root).Load(note.Id);
        Assert.Equal(edited, loaded.Pages[0].Objects[0]);

        // Zurück auf gerade und ganz: wieder Version 2, wie eine nie bearbeitete Notiz.
        new NoteEditor(note).ReplaceObject(note.Pages[0], ImageCropping.WithCrop(note.Pages[0].Objects[0] with { Rotation = 0 }, ObjectCrop.Full));
        t.Store.Save(note);
        Assert.Equal(2, SchemaOf(File.ReadAllBytes(NoteFile(t, note))));
    }

    [Theory]
    [InlineData("\"rotation\":400")]
    [InlineData("\"rotation\":-1")]
    [InlineData("\"crop\":{\"x\":0.5,\"y\":0,\"width\":0.6,\"height\":1}")]
    [InlineData("\"crop\":{\"x\":0,\"y\":0,\"width\":0,\"height\":1}")]
    public void Damaged_rotation_or_crop_is_an_error_and_the_files_stay_untouched(string damage)
    {
        var (t, note, image) = StoredNoteWithImage();
        using var _ = t;
        new NoteEditor(note).ReplaceObject(note.Pages[0], image with { Rotation = 10 });
        t.Store.Save(note);
        var file = NoteFile(t, note);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"rotation\":10", damage));
        var damaged = File.ReadAllBytes(file);
        Assert.Throws<RandnotizException>(() => t.Store.Load(note.Id));
        Assert.Equal(damaged, File.ReadAllBytes(file));
    }

    [Fact]
    public void Duplicated_page_is_edited_independently_and_the_shared_image_file_never_changes()
    {
        var (t, note, image) = StoredNoteWithImage();
        using var _ = t;
        var asset = t.Store.AssetPath(note.Id, image.Source.Asset);
        var assetBytes = File.ReadAllBytes(asset);
        var editor = new NoteEditor(note);
        var copy = editor.DuplicatePage(note.Pages[0]);

        editor.ReplaceObject(copy, ImageCropping.WithCrop(copy.Objects[0] with { Rotation = 90 }, new ObjectCrop(0, 0, .5, .5)));
        Assert.Equal(image, note.Pages[0].Objects[0]);
        editor.ReplaceObject(note.Pages[0], image with { Rotation = 200 });
        Assert.Equal(90, copy.Objects[0].Rotation);
        Assert.Equal(new ObjectCrop(0, 0, .5, .5), copy.Objects[0].Crop);
        t.Store.Save(note);
        Assert.Equal(assetBytes, File.ReadAllBytes(asset));
        Assert.Equal(image.Source, copy.Objects[0].Source);
    }

    [Fact]
    public void Trash_restart_and_backup_keep_rotation_crop_and_the_whole_image()
    {
        var (t, note, image) = StoredNoteWithImage(SKEncodedImageFormat.Jpeg);
        using var _ = t;
        var editor = new NoteEditor(note);
        var copy = editor.DuplicatePage(note.Pages[0]);
        var edited = ImageCropping.WithCrop(image with { Rotation = 270 }, new ObjectCrop(.5, 0, .5, .5));
        editor.ReplaceObject(note.Pages[0], edited);
        editor.ReplaceObject(copy, ImageCropping.WithCrop(copy.Objects[0], new ObjectCrop(0, .5, .5, .5)));
        t.Store.Save(note);
        var folders = new FolderStore(t.Store);
        var trash = new Trash(t.Store);
        var assetBytes = File.ReadAllBytes(t.Store.AssetPath(note.Id, image.Source.Asset));

        // Bearbeitete Seite in den Papierkorb, die andere Kopie bleibt aktiv.
        var loaded = t.Store.Load(note.Id);
        var pageEntry = trash.TrashPage(loaded, loaded.Pages[0], folders, null);
        // Sicherung mit Papierkorb: Version 5, weil Notiz und Papierkorb bearbeitete Bilder haben.
        var backup = Path.Combine(t.Dir, "sicherung.zip");
        BackupWriter.Write(t.Store, folders, backup);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(backup))
        using (var manifest = zip.GetEntry("manifest.json")!.Open())
            Assert.Equal(BackupFormat.SchemaWithImageEdits, JsonDocument.Parse(manifest).RootElement.GetProperty("schema").GetInt32());

        // Andere Kopie endgültig löschen (ganze Notiz in den Papierkorb und dort löschen), dann die Seite zurückholen.
        var noteEntry = trash.TrashNote(note.Id, folders);
        trash.Delete(noteEntry.Id);
        var restored = trash.Restore(pageEntry.Id, Trash.ModeFor(trash.Check(pageEntry.Id)), folders);
        var back = new NoteStore(t.Store.Root).Load(restored.NoteId);
        var page = back.Pages.Single(p => p.Objects.Length == 1);
        Assert.Equal((edited.Rotation, edited.Crop, edited.Bounds), (page.Objects[0].Rotation, page.Objects[0].Crop, page.Objects[0].Bounds));
        Assert.Equal(assetBytes, File.ReadAllBytes(t.Store.AssetPath(restored.NoteId, image.Source.Asset)));

        // Wieder einblenden ohne erneuten Import: das ganze Bild ist noch da.
        var whole = ImageCropping.WithCrop(page.Objects[0], ObjectCrop.Full);
        Assert.Equal(400, whole.Bounds.Width, 6);
        using var renderer = new BackgroundRenderer(t.Store);
        Assert.Equal((400, 300), renderer.ImageSize(restored.NoteId, whole.Source));

        // Sicherung zweimal in eine leere Sammlung einlesen: beide Fassungen bleiben erhalten.
        using var fresh = new TempStore();
        var freshFolders = new FolderStore(fresh.Store);
        for (var round = 0; round < 2; round++)
        {
            using var session = RestoreSession.Open(fresh.Store, freshFolders, backup);
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => false));
        }
        var restoredNote = fresh.Store.Load(note.Id);
        Assert.Equal(new ObjectCrop(0, .5, .5, .5), restoredNote.Pages.Single().Objects[0].Crop);
        var freshTrash = new Trash(fresh.Store);
        var trashed = Assert.Single(freshTrash.List());
        var trashedPage = freshTrash.ContentOf(trashed.Id).Load(note.Id).Pages.Single();
        Assert.Equal(edited, trashedPage.Objects[0] with { Id = edited.Id });
    }

    // --- Export ---

    /// <summary>Vier Viertel: oben links rot, oben rechts grün, unten links blau, unten rechts gelb.</summary>
    private static byte[] Quadrants(int w, int h, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.DrawRect(0, 0, w / 2f, h / 2f, new SKPaint { Color = SKColors.Red });
            canvas.DrawRect(w / 2f, 0, w / 2f, h / 2f, new SKPaint { Color = new SKColor(0, 200, 0) });
            canvas.DrawRect(0, h / 2f, w / 2f, h / 2f, new SKPaint { Color = SKColors.Blue });
            canvas.DrawRect(w / 2f, h / 2f, w / 2f, h / 2f, new SKPaint { Color = SKColors.Yellow });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    private static int Count(RenderedPage page, (int R, int G, int B) color, double maxV = 1)
    {
        var count = 0;
        for (var y = 0; y < page.Height * maxV; y++)
            for (var x = 0; x < page.Width; x++)
                if (Near(At(page, (x + .5) / page.Width, (y + .5) / page.Height), color)) count++;
        return count;
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    public void Every_export_shows_exactly_the_rotated_crop_and_nothing_hidden(SKEncodedImageFormat format)
    {
        var (t, note, image) = StoredNoteWithImage(format);
        using var _ = t;
        var editor = new NoteEditor(note);
        editor.SetPaper(note.Pages[0], new PaperPattern(PaperKind.Grid, GridSpacingMm: 5));
        // Grünes Viertel, um 30° gedreht; dazu ein ungedrehtes PDF-Objekt und ein zweites, unbearbeitetes Bild.
        editor.ReplaceObject(note.Pages[0], ImageCropping.WithCrop(image with { Rotation = 30 }, new ObjectCrop(.5, 0, .5, .5)));
        using (var file = ImportFile.Open(t.Write("o.pdf", TextPdf("Objekt"))))
            editor.AddObjects(note.Pages[0], [PageObject.Create(file.Store(t.Store, note.Id, [0]).Single().Source, new(450, 800, 200, 200))]);
        editor.AddObjects(note.Pages[0], [image with { Id = Guid.NewGuid(), Bounds = new(100, 800, 200, 150) }]);
        t.Store.Save(note);
        var summary = t.Store.List().Single();

        using var renderer = new BackgroundRenderer(t.Store);
        const int width = 400;
        foreach (var withPaper in new[] { true, false })
        {
            var single = Path.Combine(t.Dir, $"einzeln-{withPaper}.pdf");
            PdfExporter.Export(t.Store, note, single, withPaper);
            var together = Path.Combine(t.Dir, $"gemeinsam-{withPaper}.pdf");
            Assert.Single(NoteExport.Together(t.Store, [summary, summary], together, false, CancellationToken.None, withPaper).Created);
            var folder = Directory.CreateDirectory(Path.Combine(t.Dir, $"getrennt-{withPaper}")).FullName;
            Assert.Single(NoteExport.Separately(t.Store, NoteExport.Plan([summary], folder, false), _ => { }, CancellationToken.None, withPaper).Created);

            var expectedPage = withPaper ? note.Pages[0] : WithoutPaper(note.Pages[0]);
            var expected = PageThumbnail.Render(renderer, note.Id, expectedPage, width);
            foreach (var pdf in new[] { single, together, Directory.GetFiles(folder).Single() })
            {
                var exported = Importer.ImportAsNote(t.Store, pdf);
                foreach (var page in exported.Pages)
                {
                    var shown = PageThumbnail.Render(renderer, exported.Id, page, width);
                    var different = 0;
                    for (var y = 0; y < shown.Height; y++)
                        for (var x = 0; x < width; x++)
                        {
                            double u = (x + .5) / width, v = (y + .5) / shown.Height;
                            if (!Near(At(expected, u, v), At(shown, u, v))) different++;
                        }
                    Assert.True(different < width * shown.Height * 0.02, $"{Path.GetFileName(pdf)}: {different} abweichende Pixel");
                    // Rot, Blau und Gelb sind ausgeblendet; sie kommen nur im unbearbeiteten zweiten Bild unten vor (ab 70 % der Höhe).
                    foreach (var hidden in new[] { (255, 0, 0), (0, 0, 255), (255, 255, 0) })
                        Assert.Equal(0, Count(shown, hidden, maxV: .65));
                    Assert.True(Count(shown, (0, 200, 0), maxV: .65) > 2000);
                    Assert.True(Count(shown, (255, 0, 0)) > 1000);
                }
            }
        }
    }

    private static NotePage WithoutPaper(NotePage page) => new()
    {
        Id = page.Id, Width = page.Width, Height = page.Height, Background = page.Background, Objects = page.Objects, Strokes = page.Strokes,
    };

    [Fact]
    public void Rotated_transparent_image_shows_the_paper_below_on_page_and_in_export()
    {
        using var t = new TempStore();
        var note = new Note { Title = "t", Pages = { NotePage.Blank(new PaperPattern(PaperKind.Lined, LineSpacingMm: 7)) } };
        using var bitmap = new SKBitmap(100, 100);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawRect(20, 20, 60, 60, new SKPaint { Color = SKColors.Green });
        }
        using var encoded = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Png, 100);
        using var file = ImportFile.Open(t.Write("t.png", encoded.ToArray()));
        var source = file.Store(t.Store, note.Id, [0]).Single().Source;
        new NoteEditor(note).AddObjects(note.Pages[0], [PageObject.Create(source, new(200, 200, 300, 300)) with { Rotation = 45 }]);
        t.Store.Save(note);
        var pdf = Path.Combine(t.Dir, "t.pdf");
        PdfExporter.Export(t.Store, note, pdf);
        using var renderer = new BackgroundRenderer(t.Store);
        var exported = Importer.ImportAsNote(t.Store, pdf);
        var shown = PageThumbnail.Render(renderer, exported.Id, exported.Pages[0], 400);
        var expected = PageThumbnail.Render(renderer, note.Id, note.Pages[0], 400);
        var different = 0;
        for (var y = 0; y < shown.Height; y++)
            for (var x = 0; x < 400; x++)
                if (!Near(At(expected, (x + .5) / 400, (y + .5) / shown.Height), At(shown, (x + .5) / 400, (y + .5) / shown.Height))) different++;
        Assert.True(different < 400 * shown.Height * 0.02, $"{different} abweichende Pixel");
        // Ab 0.15.0 liegen durchsichtige Bilder nicht mehr auf Weiß: Im durchsichtigen Teil des gedrehten Bilds
        // (außerhalb des grünen Quadrats) sieht man die Linien des Papiers, auf dem Blatt wie im Export.
        Assert.True(PaperLinePixels(expected, note.Pages[0]) > 0, "Vorschau: keine Linien unter dem durchsichtigen Bild");
        Assert.True(PaperLinePixels(shown, note.Pages[0]) > 0, "Export: keine Linien unter dem durchsichtigen Bild");
    }

    /// <summary>Nicht weiße, nicht grüne Bildpunkte im Streifen x 160..175, y 335..365: innerhalb des gedrehten Bilds, außerhalb des Grüns.</summary>
    private static int PaperLinePixels(RenderedPage picture, NotePage page)
    {
        var count = 0;
        for (var y = 335.0; y <= 365; y += 0.5)
            for (var x = 160.0; x <= 175; x += 0.5)
            {
                var (r, g, b) = At(picture, x / page.Width, y / page.Height);
                if (b < 248 && b >= r && !(g > r + 40)) count++; // bläulich graue Linie, kein Weiß, kein Grün
            }
        return count;
    }
}

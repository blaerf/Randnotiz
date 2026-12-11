using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Lineal (ab 0.16.0): Geometrie, Kantenführung, Einrasten, Skala und Länge im PDF.</summary>
public class RulerTests
{
    private const double Mm = RulerGeometry.UnitsPerMillimeter;

    private static RulerView View(double x = 400, double y = 500, double angle = 0, double zoom = 1, double length = 700)
        => new(new RulerPose(x, y, angle), zoom, length);

    /// <summary>Eine leicht zittrige Hand, die ungefähr an der Kante entlangfährt.</summary>
    private static List<InkPoint> Wobbly(RulerGuide edge, double from, double to, double offset, int count = 60)
    {
        var points = new List<InkPoint>();
        var normal = (X: -edge.DirY, Y: edge.DirX);
        for (var i = 0; i <= count; i++)
        {
            var t = from + (to - from) * i / count;
            var wobble = offset + 3 * Math.Sin(i * 0.7);
            points.Add(new InkPoint((float)(edge.X + t * edge.DirX + wobble * normal.X), (float)(edge.Y + t * edge.DirY + wobble * normal.Y), 0.2f + 0.6f * i / count));
        }
        return points;
    }

    private static List<InkPoint> Guided(RulerGuide edge, IEnumerable<InkPoint> points)
        => [.. points.Select(p => { var (x, y) = edge.Project(p.X, p.Y); return p with { X = (float)x, Y = (float)y }; })];

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(137.5)]
    [InlineData(200)]
    [InlineData(333)]
    public void Pen_down_on_the_ruler_or_near_an_edge_follows_the_nearer_edge(double angle)
    {
        foreach (var zoom in new[] { 0.5, 1.0, 2.5 })
        {
            var view = View(angle: angle, zoom: zoom);
            var w = view.HalfWidth;
            var dipToUnits = 1 / zoom;
            // Auf dem Lineal oberhalb der Mitte → obere Kante, unterhalb → untere; dicht außerhalb ebenso.
            foreach (var (v, side) in new[] { (-w * 0.6, -1), (w * 0.6, 1), (-w - 20 * dipToUnits, -1), (w + 20 * dipToUnits, 1) })
            {
                var (x, y) = view.World(150 * dipToUnits, v);
                var guide = view.GuideAt(x, y);
                Assert.NotNull(guide);
                var expected = view.Edge(side);
                Assert.Equal(0, expected.Distance(guide!.Value.X, guide.Value.Y), 6);
                Assert.Equal(Math.Cos(angle * Math.PI / 180), guide.Value.DirX, 9);
            }
            // Weiter außerhalb, hinter den Enden und auf den Griffen: frei bzw. kein Strich.
            Assert.Null(view.GuideAt(view.World(0, w + 30 * dipToUnits).X, view.World(0, w + 30 * dipToUnits).Y));
            Assert.Null(view.GuideAt(view.World(view.HalfLength + 5 * dipToUnits, 0).X, view.World(view.HalfLength + 5 * dipToUnits, 0).Y));
            Assert.Equal(RulerPart.MoveGrip, view.HitTest(view.MoveGrip.X, view.MoveGrip.Y));
            Assert.Null(view.GuideAt(view.MoveGrip.X, view.MoveGrip.Y));
            foreach (var grip in view.RotateGrips)
            {
                Assert.Equal(RulerPart.RotateGrip, view.HitTest(grip.X, grip.Y));
                Assert.Null(view.GuideAt(grip.X, grip.Y));
            }
        }
    }

    [Fact]
    public void Ruler_measures_keep_their_screen_size_at_every_zoom()
    {
        foreach (var zoom in new[] { 0.3, 1, 4 })
        {
            var view = View(zoom: zoom);
            Assert.Equal(RulerGeometry.Width, 2 * view.HalfWidth * zoom, 9);
            Assert.Equal(700, 2 * view.HalfLength * zoom, 9);
            // Griff-Trefferkreis 36 DIP, also bei jedem Zoom gleich gut zu treffen
            var (x, y) = view.World((RulerGeometry.GripHitRadius - 1) / zoom, 0);
            Assert.Equal(RulerPart.MoveGrip, view.HitTest(x, y));
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 1)]
    [InlineData(195, 1)]
    [InlineData(77.3, 2)]
    [InlineData(300, 0.6)]
    public void Guided_stroke_lies_on_the_edge_and_spans_only_what_was_drawn(double angle, double zoom)
    {
        var view = View(angle: angle, zoom: zoom);
        var edge = view.Edge(-1);
        // In beide Richtungen ziehen; die Hand ist 4 Einheiten neben der Kante und zittert.
        foreach (var (from, to) in new[] { (20.0, 220.0), (220.0, 20.0) })
        {
            var points = Guided(edge, Wobbly(edge, from, to, -4));
            Assert.All(points, p => Assert.True(edge.Distance(p.X, p.Y) < 1e-3));
            var along = points.Select(p => edge.Along(p.X, p.Y)).ToList();
            Assert.Equal(from, along[0], 2);
            Assert.Equal(to, along[^1], 2);
            Assert.True(along.Min() >= Math.Min(from, to) - 0.01 && along.Max() <= Math.Max(from, to) + 0.01, "keine Verlängerung über die gezogene Strecke");
            // Druck bleibt Punkt für Punkt erhalten
            Assert.Equal(0.2f, points[0].Pressure, 3);
            Assert.Equal(0.8f, points[^1].Pressure, 3);
        }
    }

    [Fact]
    public void Each_15_degree_stop_snaps_and_can_be_overcome()
    {
        for (var stop = 0; stop < 360; stop += 15)
        {
            // Von 10° davor heranführen: rastet ein, sobald der Griff 3° davor ist
            var drag = new RotationDrag(stop - 10 + 360, 0, RulerGeometry.SnapStep, RulerGeometry.SnapRange, RulerGeometry.RearmRange);
            Assert.False(drag.IsSnapped);
            Assert.Equal(stop, drag.Update(8), 6);
            Assert.True(drag.IsSnapped);
            Assert.Equal(stop, drag.Update(12.5), 6); // noch 2,5° darüber hinaus: bleibt
            // Weiterdrehen löst
            Assert.Equal(ObjectGeometry.NormalizeAngle(stop + 4), drag.Update(14), 6);
            Assert.False(drag.IsSnapped);
        }
    }

    [Fact]
    public void Every_angle_is_reachable_also_right_next_to_a_stop()
    {
        foreach (var target in new[] { 1.0, 2.0, 14.0, 16.5, 44.0, 89.0, 91.0, 181.0, 359.0, 7.5 })
        {
            var stop = Math.Round(target / 15) * 15;
            // Erst auf die nächste Raststellung, darüber hinaus (gelöst) und zurück zum Ziel
            var drag = new RotationDrag(stop - 10 + 360, 0, RulerGeometry.SnapStep, RulerGeometry.SnapRange, RulerGeometry.RearmRange);
            drag.Update(10);
            var beyond = target >= stop ? 10 + (target - stop) + 4 : 10 - (stop - target) - 4;
            drag.Update(beyond);
            var reached = drag.Update(10 + target - stop);
            Assert.Equal(ObjectGeometry.NormalizeAngle(target), reached, 6);
            Assert.False(drag.IsSnapped);
        }
        // Liegt das Lineal schon knapp neben einer Raststellung, springt es beim Aufsetzen nicht dorthin.
        var fine = new RotationDrag(2, 0, RulerGeometry.SnapStep, RulerGeometry.SnapRange, RulerGeometry.RearmRange);
        Assert.Equal(2.5, fine.Update(0.5), 6);
    }

    [Fact]
    public void Images_keep_their_90_degree_stops()
    {
        var drag = new RotationDrag(0, 0);
        Assert.Equal(20, drag.Update(20), 6); // 15° wäre beim Lineal eine Raststellung, beim Bild nicht
        Assert.Equal(90, drag.Update(87), 6);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(330, 30)]
    [InlineData(30, 330)]
    [InlineData(270, 90)]
    [InlineData(180, 180)]
    [InlineData(359.6, 0)]
    public void Displayed_angle_counts_counterclockwise(double rotation, int shown) => Assert.Equal(shown, RulerGeometry.DisplayAngle(rotation));

    [Fact]
    public void Scale_counts_page_millimetres_and_thins_out_when_small()
    {
        var at1 = RulerGeometry.Marks(1, 700).ToList();
        Assert.Equal(1, at1[1]); // 3,8 DIP je mm: jeder Millimeter
        Assert.Equal((int)Math.Floor((700 - 2 * RulerGeometry.ScaleInset) / Mm), at1[^1]);
        var at05 = RulerGeometry.Marks(0.5, 700).ToList();
        Assert.Equal(5, at05[1]); // 1,9 DIP je mm: halbe Zentimeter
        Assert.Equal(10, RulerGeometry.Marks(0.3, 700).Skip(1).First());
        Assert.Equal(1, RulerGeometry.LabelEvery(1));
        Assert.True(RulerGeometry.LabelEvery(0.3) > 1);
        // 5 cm der Skala sind bei jedem Zoom 50 mm der Seite
        foreach (var zoom in new[] { 0.5, 1, 3 })
            Assert.Equal(50 * Mm, View(zoom: zoom).MarkOffset(50), 9);
    }

    [Fact]
    public void Ruler_length_depends_on_the_view_only()
    {
        Assert.Equal(705, RulerGeometry.LengthFor(1440, 940));
        Assert.Equal(RulerGeometry.MaxLength, RulerGeometry.LengthFor(3000, 2000));
        Assert.Equal(RulerGeometry.MinLength, RulerGeometry.LengthFor(400, 300));
        Assert.Equal((44.0, 300.0), RulerGeometry.KeepInside(-50, 300, 800, 600));
        Assert.Equal((756.0, 556.0), RulerGeometry.KeepInside(900, 700, 800, 600));
    }

    /// <summary>5 cm an der Skala gezogen sind im PDF 50 mm, gleich bei welchem Zoom gezeichnet; bei 30° ebenso.
    /// Gespeicherte Punkte liegen nach Speichern und Laden noch auf der Kante; alle vier Werkzeuge behalten Art, Farbe, Breite und Druck.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 2.5)]
    [InlineData(330, 0.7)]
    public void Five_centimetres_at_the_scale_are_50_mm_in_the_pdf(double angle, double zoom)
    {
        using var t = new TempStore();
        var page = new NotePage();
        var note = new Note { Title = "Lineal", Pages = [page] };
        var editor = new NoteEditor(note);
        var view = View(page.Width / 2, page.Height / 2, angle, zoom, length: 500);
        var edge = view.Edge(1);
        // Von der 2-cm- bis zur 7-cm-Marke, Hand 5 Einheiten neben der Kante
        var points = Guided(edge, Wobbly(edge, view.MarkOffset(20), view.MarkOffset(70), 5));
        var width = (float)(0.5 * Mm);
        editor.AddStroke(page, InkStroke.Create(0xFF000000, width, points, InkKind.Pen));
        // Die übrigen Werkzeuge an derselben Kante, versetzt weiter unten auf der Seite (eigene Kanten)
        var kinds = new[] { (InkKind.Pencil, 0xBF000000u, 0.3), (InkKind.Fountain, 0xFF0B47D9u, 1.0), (InkKind.Highlighter, 0x66FFDD00u, 5.0) };
        for (var i = 0; i < kinds.Length; i++)
        {
            var other = View(page.Width / 2, page.Height / 2 + 120 * (i + 1), angle, zoom).Edge(-1);
            editor.AddStroke(page, InkStroke.Create(kinds[i].Item2, (float)(kinds[i].Item3 * Mm), Guided(other, Wobbly(other, 40, 300, 3)), kinds[i].Item1));
        }
        t.Store.Save(note);

        var loaded = t.Store.Load(note.Id).Pages[0].Strokes;
        Assert.Equal(new[] { InkKind.Pen, InkKind.Pencil, InkKind.Fountain, InkKind.Highlighter }, loaded.Select(s => s.Kind).ToArray());
        Assert.All(loaded[0].Points, p => Assert.True(edge.Distance(p.X, p.Y) < 0.01));
        Assert.Equal([InkKind.Pen, InkKind.Pencil, InkKind.Fountain, InkKind.Highlighter], loaded.Select(s => s.Kind));
        Assert.Equal(0x66FFDD00u, loaded[3].Argb);
        Assert.Equal(points.Select(p => p.Pressure), loaded[0].Points.Select(p => p.Pressure));

        var file = Path.Combine(t.Dir, "lineal.pdf");
        PdfExporter.Export(t.Store, note, file);
        var exported = Importer.ImportAsNote(t.Store, file);
        Assert.Equal(page.Width, exported.Pages[0].Width, 1);
        using var r = new BackgroundRenderer(t.Store);
        const double scale = 4;
        var pdf = r.Render(exported.Id, exported.Pages[0], scale)!;
        // Dunkle Bildpunkte entlang der Kante (Strichmitte) suchen: erster und letzter
        var inked = new List<double>();
        for (var s = 0.0; s <= 100 * Mm; s += 0.05)
        {
            var (x, y) = (edge.X + s * edge.DirX, edge.Y + s * edge.DirY);
            var (cr, cg, cb) = At(pdf, x / page.Width, y / page.Height);
            if (cr + cg + cb < 200) inked.Add(s);
        }
        var lengthMm = (inked.Max() - inked.Min()) / Mm;
        // Runde Spitze: an beiden Enden je eine halbe Strichbreite dazu (0,5 mm bei mittlerem Druck, je nach Druck 0,25- bis 1,75-fach)
        Assert.InRange(lengthMm, 50, 51.2);
        Assert.InRange(inked.Min() / Mm, 19.4, 20.05);
        Assert.InRange(inked.Max() / Mm, 69.95, 70.8);
    }

    /// <summary>Einzelexport, gemeinsamer und getrennter Mehrfachexport, jeweils mit und ohne Muster: Die 5-cm-Linie misst überall 50 mm
    /// und das Muster erscheint nur, wenn gewählt. Mit RANDNOTIZ_KEEP_DIR bleiben die PDFs für die Gegenprüfung mit Poppler und MuPDF liegen.</summary>
    [Fact]
    public void All_export_kinds_keep_the_5_cm_line_with_and_without_paper()
    {
        using var t = new TempStore();
        var page = NotePage.Blank(PaperPattern.Plain with { Kind = PaperKind.Grid });
        var note = new Note { Title = "Lineal-Export", Pages = [page] };
        var editor = new NoteEditor(note);
        var view = View(page.Width / 2, page.Height / 2, 0, 1, length: 500);
        var edge = view.Edge(1);
        editor.AddStroke(page, InkStroke.Create(0xFF000000, (float)(0.5 * Mm), Guided(edge, Wobbly(edge, view.MarkOffset(20), view.MarkOffset(70), 5)).Select(p => p with { Pressure = 0.5f }), InkKind.Pen));
        editor.Rename("Lineal-Export");
        t.Store.Save(note);
        var other = new Note { Title = "Andere", Pages = [new NotePage()] };
        t.Store.Save(other);
        var summaries = t.Store.List();
        var mine = summaries.Single(n => n.Id == note.Id);
        var folder = Directory.CreateDirectory(Path.Combine(t.Dir, "Ziel")).FullName;

        var files = new List<(string Name, string Path, int Page, bool Paper)>();
        foreach (var paper in new[] { true, false })
        {
            var suffix = paper ? "mit" : "ohne";
            var single = Path.Combine(folder, $"einzeln-{suffix}.pdf");
            PdfExporter.Export(t.Store, t.Store.Load(note.Id), single, paper);
            files.Add(("Einzelexport " + suffix, single, 0, paper));
            var together = Path.Combine(folder, $"gemeinsam-{suffix}.pdf");
            NoteExport.Together(t.Store, [summaries.Single(n => n.Id == other.Id), mine], together, true, default, paper);
            files.Add(("gemeinsam " + suffix, together, 1, paper));
            var separate = Directory.CreateDirectory(Path.Combine(folder, "getrennt-" + suffix)).FullName;
            var created = NoteExport.Separately(t.Store, NoteExport.Plan([mine], separate, true), _ => { }, default, paper).Created;
            files.Add(("getrennt " + suffix, created.Single(), 0, paper));
        }
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_DIR") is { } keep)
            foreach (var f in files) File.Copy(f.Path, Path.Combine(keep, "lineal-" + f.Name.Replace(' ', '-') + ".pdf"), true);

        using var r = new BackgroundRenderer(t.Store);
        foreach (var (name, file, index, paper) in files)
        {
            var exported = Importer.ImportAsNote(t.Store, file);
            var pdf = r.Render(exported.Id, exported.Pages[index], 4)!;
            var inked = new List<double>();
            for (var s = 0.0; s <= 100 * Mm; s += 0.05)
            {
                var (cr, cg, cb) = At(pdf, (edge.X + s) / page.Width, edge.Y / page.Height);
                if (cr + cg + cb < 200) inked.Add(s);
            }
            var lengthMm = (inked.Max() - inked.Min()) / Mm;
            Assert.True(lengthMm is >= 50.3 and <= 50.7, $"{name}: {lengthMm:0.00} mm");
            // Über der Linie (30 Einheiten, mehr als ein 5-mm-Kästchen): ein Kästchenstrich nur mit Muster
            var gridLine = Enumerable.Range(0, 120).Select(i => At(pdf, (edge.X + 100) / page.Width, (edge.Y - 2 * Mm - i * 0.25) / page.Height)).Any(c => c != (255, 255, 255));
            Assert.True(gridLine == paper, $"{name}: Muster {(paper ? "fehlt" : "unerwartet")}");
        }
    }
}

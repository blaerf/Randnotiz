namespace Randnotiz.Core.Tests;

/// <summary>Formerkennung (ab 0.17.0): ungefähr gezeichnete Formen werden erkannt, alles andere bleibt, wie es ist.</summary>
public class ShapeTests
{
    /// <summary>Zieht eine Hand nach: gleichmäßig entlang der Ecken, mit Zittern quer zur Richtung, abgerundeten Ecken
    /// (Mittelung benachbarter Punkte) und wahlweise Lücke oder Überstand am Schluss.</summary>
    private static List<(double X, double Y)> Hand(IReadOnlyList<(double X, double Y)> corners, bool closed, double wobble = 2.5, int seed = 1,
        double gap = 0, double overshoot = 0, int round = 4)
    {
        var path = closed ? [.. corners, corners[0]] : corners.ToList();
        var dense = new List<(double X, double Y)>();
        for (var i = 1; i < path.Count; i++)
        {
            var (a, b) = (path[i - 1], path[i]);
            var steps = (int)Math.Ceiling(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) / 3);
            for (var s = 0; s < steps; s++) dense.Add((a.X + (b.X - a.X) * s / steps, a.Y + (b.Y - a.Y) * s / steps));
        }
        dense.Add(path[^1]);
        if (closed && overshoot > 0) dense.AddRange(dense.Skip(1).Take((int)(dense.Count * overshoot)).ToList());
        if (closed && gap > 0) dense.RemoveRange(dense.Count - (int)(dense.Count * gap), (int)(dense.Count * gap));

        var random = new Random(seed);
        var noisy = dense.Select(p => (X: p.X + wobble * (random.NextDouble() * 2 - 1), Y: p.Y + wobble * (random.NextDouble() * 2 - 1))).ToList();
        return [.. Enumerable.Range(0, noisy.Count).Select(i =>
        {
            var near = noisy.Skip(Math.Max(0, i - round)).Take(2 * round + 1).ToList();
            return (near.Average(p => p.X), near.Average(p => p.Y));
        })];
    }

    private static List<(double X, double Y)> Ellipse(double cx, double cy, double a, double b, double degrees, int count = 80, double turns = 1)
    {
        var angle = degrees * Math.PI / 180;
        return [.. Enumerable.Range(0, (int)(count * turns) + 1).Select(i =>
        {
            var t = 2 * Math.PI * i / count;
            var (u, v) = (a * Math.Cos(t), b * Math.Sin(t));
            return (cx + u * Math.Cos(angle) - v * Math.Sin(angle), cy + u * Math.Sin(angle) + v * Math.Cos(angle));
        })];
    }

    private static List<(double X, double Y)> Rotated(IEnumerable<(double X, double Y)> points, double degrees, double cx = 300, double cy = 300)
    {
        var angle = degrees * Math.PI / 180;
        return [.. points.Select(p => (cx + (p.X - cx) * Math.Cos(angle) - (p.Y - cy) * Math.Sin(angle), cy + (p.X - cx) * Math.Sin(angle) + (p.Y - cy) * Math.Cos(angle)))];
    }

    private static (double X, double Y)[] Box(double x, double y, double w, double h) => [(x, y), (x + w, y), (x + w, y + h), (x, y + h)];

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(2, 0.05, 0)]
    [InlineData(3, 0, 0.12)]
    [InlineData(4, 0.1, 0)]
    public void HandDrawnRectangleBecomesAxisAlignedRectangle(int seed, double gap, double overshoot)
    {
        var drawn = Hand(Box(100, 200, 300, 150), closed: true, seed: seed, gap: gap, overshoot: overshoot);
        var shape = ShapeRecognizer.Recognize(drawn);
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Rectangle, shape.Kind);
        Assert.Equal(4, shape.Outline.Count);
        // Waagrecht ausgerichtet, ungefähr an der gezeichneten Stelle.
        Assert.Equal(shape.Outline[0].Y, shape.Outline[1].Y, 6);
        Assert.Equal(shape.Outline[1].X, shape.Outline[2].X, 6);
        Assert.InRange(shape.Outline.Max(p => p.X) - shape.Outline.Min(p => p.X), 285, 315);
        Assert.InRange(shape.Outline.Max(p => p.Y) - shape.Outline.Min(p => p.Y), 135, 165);
    }

    [Fact]
    public void SquareKeepsEqualSides()
    {
        var shape = ShapeRecognizer.Recognize(Hand(Box(100, 100, 200, 190), closed: true));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Square, shape.Kind);
        var o = shape.Outline;
        Assert.Equal(o[1].X - o[0].X, o[2].Y - o[1].Y, 6);
    }

    [Fact]
    public void TiltedRectangleKeepsItsAngle()
    {
        var shape = ShapeRecognizer.Recognize(Rotated(Hand(Box(150, 220, 300, 160), closed: true), 25));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Rectangle, shape.Kind);
        var o = shape.Outline;
        var angles = Enumerable.Range(0, 4).Select(i => Math.Atan2(o[(i + 1) % 4].Y - o[i].Y, o[(i + 1) % 4].X - o[i].X) * 180 / Math.PI).ToList();
        Assert.Contains(angles, a => Math.Abs(((a - 25) % 90 + 90) % 90) < 3 || Math.Abs(((a - 25) % 90 + 90) % 90 - 90) < 3);
    }

    [Fact]
    public void NearlyLevelRectangleIsStraightened()
    {
        var shape = ShapeRecognizer.Recognize(Rotated(Hand(Box(150, 220, 300, 160), closed: true), 4));
        Assert.NotNull(shape);
        Assert.Equal(shape.Outline[0].Y, shape.Outline[1].Y, 6);
    }

    [Theory]
    [InlineData(new double[] { 300, 100, 450, 380, 150, 380 })] // gleichschenklig
    [InlineData(new double[] { 100, 100, 400, 140, 180, 330 })] // schief
    [InlineData(new double[] { 100, 100, 100, 400, 350, 400 })] // rechtwinklig
    public void TriangleGetsThreeSharpCorners(double[] c)
    {
        (double X, double Y)[] corners = [(c[0], c[1]), (c[2], c[3]), (c[4], c[5])];
        var shape = ShapeRecognizer.Recognize(Hand(corners, closed: true, gap: 0.03));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Triangle, shape.Kind);
        foreach (var corner in corners) Assert.Contains(shape.Outline, p => Math.Abs(p.X - corner.X) < 12 && Math.Abs(p.Y - corner.Y) < 12);
    }

    [Theory]
    [InlineData(new double[] { 150, 100, 400, 100, 350, 300, 100, 300 })] // Parallelogramm
    [InlineData(new double[] { 300, 150, 500, 250, 300, 350, 100, 250 })] // Raute
    [InlineData(new double[] { 120, 120, 420, 90, 380, 330, 160, 280 })] // unregelmäßig
    public void OtherQuadrilateralsKeepTheirCorners(double[] c)
    {
        (double X, double Y)[] corners = [(c[0], c[1]), (c[2], c[3]), (c[4], c[5]), (c[6], c[7])];
        var shape = ShapeRecognizer.Recognize(Hand(corners, closed: true));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Quadrilateral, shape.Kind);
        foreach (var corner in corners) Assert.Contains(shape.Outline, p => Math.Abs(p.X - corner.X) < 12 && Math.Abs(p.Y - corner.Y) < 12);
    }

    [Theory]
    [InlineData(1, 1.0)]
    [InlineData(2, 0.93)]
    [InlineData(3, 1.1)]
    public void HandDrawnCircleBecomesCircle(int seed, double turns)
    {
        var drawn = Hand(Ellipse(300, 300, 100, 95, 30, turns: turns), closed: false, seed: seed, wobble: 3, round: 2);
        var shape = ShapeRecognizer.Recognize(drawn);
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Circle, shape.Kind);
        var (cx, cy) = (shape.Outline.Average(p => p.X), shape.Outline.Average(p => p.Y));
        Assert.InRange(Math.Sqrt((cx - 300) * (cx - 300) + (cy - 300) * (cy - 300)), 0, 6);
        var radii = shape.Outline.Select(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy))).ToList();
        Assert.InRange(radii.Min(), 90, 105);
        Assert.InRange(radii.Max() - radii.Min(), 0, 0.01);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(35)]
    [InlineData(93)]
    public void OvalBecomesEllipse(double degrees)
    {
        var shape = ShapeRecognizer.Recognize(Hand(Ellipse(300, 300, 160, 80, degrees), closed: false, wobble: 3, round: 2));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Ellipse, shape.Kind);
        var far = shape.Outline.MaxBy(p => (p.X - 300) * (p.X - 300) + (p.Y - 300) * (p.Y - 300));
        var direction = Math.Atan2(far.Y - 300, far.X - 300) * 180 / Math.PI;
        var expected = degrees == 93 ? 90 : degrees; // fast senkrecht wird senkrecht
        Assert.True(Math.Abs(((direction - expected) % 180 + 180) % 180) < 4 || Math.Abs(((direction - expected) % 180 + 180) % 180 - 180) < 4, $"Richtung {direction}");
    }

    [Theory]
    [InlineData(100, 100, 500, 130, false)]
    [InlineData(100, 100, 400, 400, false)]
    [InlineData(200, 100, 204, 500, true)]
    public void StraightishLineBecomesLine(double x0, double y0, double x1, double y1, bool vertical)
    {
        var shape = ShapeRecognizer.Recognize(Hand([(x0, y0), (x1, y1)], closed: false, wobble: 3));
        Assert.NotNull(shape);
        Assert.Equal(ShapeKind.Line, shape.Kind);
        Assert.Equal(2, shape.Outline.Count);
        if (vertical) Assert.Equal(shape.Outline[0].X, shape.Outline[1].X, 6);
        var length = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        var drawnLength = Math.Sqrt(Math.Pow(shape.Outline[1].X - shape.Outline[0].X, 2) + Math.Pow(shape.Outline[1].Y - shape.Outline[0].Y, 2));
        // Die nachgeahmte Hand rundet die Enden etwas ab und verkürzt sie dabei.
        Assert.InRange(drawnLength, length - 20, length + 5);
    }

    [Fact]
    public void ThingsThatAreNoShapeStayUnchanged()
    {
        // Bogen, Wellenlinie, Haken, Schleife wie in Schreibschrift, kleiner Kreis wie ein „o“, Kritzel.
        Assert.Null(ShapeRecognizer.Recognize(Ellipse(300, 300, 150, 150, 0, turns: 0.4)));
        Assert.Null(ShapeRecognizer.Recognize([.. Enumerable.Range(0, 100).Select(i => (100.0 + 4 * i, 300 + 40 * Math.Sin(i / 8.0)))]));
        Assert.Null(ShapeRecognizer.Recognize(Hand([(100, 100), (300, 100), (300, 300)], closed: false)));
        Assert.Null(ShapeRecognizer.Recognize(Hand(Ellipse(300, 300, 10, 8, 0), closed: false, wobble: 0.5, round: 1)));
        var random = new Random(7);
        Assert.Null(ShapeRecognizer.Recognize([.. Enumerable.Range(0, 120).Select(_ => (100 + 200 * random.NextDouble(), 100 + 200 * random.NextDouble()))]));
        // Achterschleife und Stern (fünf Ecken) sind keine der erkannten Formen.
        Assert.Null(ShapeRecognizer.Recognize([.. Enumerable.Range(0, 101).Select(i => { var t = 2 * Math.PI * i / 100; return (300 + 150 * Math.Sin(t), 300 + 80 * Math.Sin(2 * t)); })]));
        var star = Enumerable.Range(0, 5).Select(i => { var t = Math.PI / 2 + i * 4 * Math.PI / 5; return (300 + 150 * Math.Cos(t), 300 - 150 * Math.Sin(t)); }).ToArray();
        Assert.Null(ShapeRecognizer.Recognize(Hand(star, closed: true)));
    }

    [Fact]
    public void StrokeKeepsToolColorAndWidthAndUsesEvenPressure()
    {
        var points = Hand(Box(100, 100, 300, 150), closed: true).Select((p, i) => new InkPoint((float)p.X, (float)p.Y, i % 2 == 0 ? 0.3f : 0.7f));
        var drawn = InkStroke.Create(0xFF0B47D9, 3, points, InkKind.Fountain);
        var clean = ShapeRecognizer.ToStroke(drawn);
        Assert.NotNull(clean);
        Assert.NotEqual(drawn.Id, clean.Id);
        Assert.Equal((drawn.Argb, drawn.Width, drawn.Kind), (clean.Argb, clean.Width, clean.Kind));
        Assert.Single(clean.Points.Select(p => p.Pressure).Distinct());
        // Geschlossen: endet am Anfang; dicht genug für den Radierer.
        Assert.Equal(clean.Points[0], clean.Points[^1]);
        for (var i = 1; i < clean.Points.Length; i++)
            Assert.True(MathF.Sqrt(MathF.Pow(clean.Points[i].X - clean.Points[i - 1].X, 2) + MathF.Pow(clean.Points[i].Y - clean.Points[i - 1].Y, 2)) <= 2.01f);
    }

    /// <summary>Viele zufällige Hände je Form: Jede wird als ihre Art erkannt (Zittern bis 4 Einheiten, also rund 1 mm).</summary>
    [Fact]
    public void ManyHandsAreRecognizedReliably()
    {
        var wrong = new List<string>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var wobble = 1 + seed % 4;
            var gap = seed % 3 == 0 ? 0.06 : 0;
            var overshoot = seed % 5 == 0 ? 0.1 : 0;
            void Expect(ShapeKind kind, List<(double X, double Y)> drawn, string name)
            {
                var found = ShapeRecognizer.Recognize(drawn)?.Kind;
                if (found != kind) wrong.Add($"{name} Hand {seed}: {found?.ToString() ?? "nichts"}");
            }
            Expect(ShapeKind.Rectangle, Rotated(Hand(Box(100, 150, 320, 180), true, wobble, seed, gap, overshoot), seed * 9 % 40 - 20), "Rechteck");
            Expect(ShapeKind.Triangle, Hand([(300, 100), (480, 380), (120, 400)], true, wobble, seed, gap, overshoot), "Dreieck");
            Expect(ShapeKind.Circle, Hand(Ellipse(300, 300, 120, 112, seed * 7, turns: 1 - gap + overshoot), false, wobble, seed, round: 2), "Kreis");
            Expect(ShapeKind.Ellipse, Hand(Ellipse(300, 300, 170, 90, seed * 7, turns: 1 - gap + overshoot), false, wobble, seed, round: 2), "Ellipse");
            Expect(ShapeKind.Quadrilateral, Hand([(150, 100), (420, 100), (360, 300), (90, 300)], true, wobble, seed, gap, overshoot), "Parallelogramm");
            Expect(ShapeKind.Line, Hand([(100, 100), (100 + 4 * seed, 400)], false, wobble, seed), "Linie");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    [Fact]
    public void ReplacedStrokeKeepsItsPlaceAndUndoBringsBackTheDrawing()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        var drawn = InkStroke.Create(0xFF000000, 2, Hand(Box(100, 100, 300, 150), closed: true).Select(p => new InkPoint((float)p.X, (float)p.Y, 0.5f)));
        var below = InkStroke.Create(0xFF000000, 2, [new InkPoint(0, 0, 0.5f), new InkPoint(10, 10, 0.5f)]);
        var above = below with { Id = Guid.NewGuid() };
        editor.AddStroke(page, below);
        editor.AddStroke(page, drawn);
        editor.AddStroke(page, above);
        var clean = ShapeRecognizer.ToStroke(drawn)!;
        editor.ReplaceStroke(page, drawn.Id, clean);
        Assert.Equal([below.Id, clean.Id, above.Id], page.Strokes.Select(x => x.Id));
        editor.Undo();
        Assert.Equal([below.Id, drawn.Id, above.Id], page.Strokes.Select(x => x.Id));
        editor.ReplaceStroke(page, Guid.NewGuid(), clean); // fehlt: nichts
        Assert.Equal([below.Id, drawn.Id, above.Id], page.Strokes.Select(x => x.Id));
    }

    [Fact]
    public void ShapeSwitchIsOnAtFirstAndRemembered()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "werkzeuge.json");
            Assert.True(new ToolSettings(path).Shapes);
            // Datei einer älteren Version ohne Eintrag: an.
            File.WriteAllText(path, """{"schema":1,"current":"Pen","tools":{}}""");
            var tools = new ToolSettings(path);
            Assert.True(tools.Shapes);
            tools.SetShapes(false);
            Assert.False(new ToolSettings(path).Shapes);
            Assert.Equal(InkKind.Pen, new ToolSettings(path).Current);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void StillPenWaitsUntilTheTipRests()
    {
        var still = new StillPen();
        still.Start(0, 0, 0);
        Assert.False(still.Move(5, 5, 300)); // Zittern
        Assert.False(still.Due(499));
        Assert.True(still.Due(500));
        Assert.True(still.Move(30, 0, 600)); // weitergezogen: Wartezeit von vorn
        Assert.False(still.Due(1000));
        Assert.True(still.Due(1100));
    }
}

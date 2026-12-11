namespace Randnotiz.Core;

/// <summary>Arten, in die ein freihändiger Strich umgewandelt werden kann (ab 0.17.0).</summary>
public enum ShapeKind { Line, Triangle, Rectangle, Square, Quadrilateral, Ellipse, Circle }

/// <summary>Erkannte Form. Outline sind die Eckpunkte (Linie: Anfang und Ende, Ellipse: dicht gesetzte Punkte am Umfang);
/// geschlossene Formen wiederholen den ersten Punkt am Ende nicht.</summary>
public sealed record RecognizedShape(ShapeKind Kind, IReadOnlyList<(double X, double Y)> Outline)
{
    public bool Closed => Kind != ShapeKind.Line;
}

/// <summary>Erkennt ungefähr gezeichnete Formen (Formerkennung ab 0.17.0, Entscheidung des Nutzers vom 11.12.2026):
/// gerade Linie, Dreieck, Rechteck, Quadrat, beliebiges Viereck, Ellipse und Kreis.
///
/// Vorgehen: Der Strich wird gleichmäßig neu abgetastet. Offene Striche können nur eine Linie sein.
/// Geschlossene werden zweimal angenähert, als Ellipse und als Vieleck mit wenigen Ecken; die Form mit dem kleineren
/// mittleren Abstand zum Strich gewinnt, wenn er klein genug ist. Alles andere bleibt, wie es gezeichnet wurde (null).
/// Koordinaten sind Seiteneinheiten (1/96 Zoll).</summary>
public static class ShapeRecognizer
{
    /// <summary>Kleinere Striche (Breite und Höhe, rund 6 mm) sind Schrift oder Punkte, keine Formen.</summary>
    public const double MinSize = 24;

    /// <summary>Anfang und Ende liegen höchstens so weit auseinander (Anteil an der Strichlänge): geschlossen.</summary>
    private const double CloseGap = 0.2;

    /// <summary>Linie: Strich höchstens so viel länger als die Strecke von Anfang bis Ende, und kein Punkt weiter als dieser Anteil davon weg.</summary>
    private const double LineDetour = 1.08, LineDeviation = 0.07;

    /// <summary>Erlaubter mittlerer Abstand zwischen Strich und Form, als Anteil des mittleren Halbmessers der Form.</summary>
    private const double PolygonError = 0.075, EllipseError = 0.09;

    /// <summary>Innenwinkel ab hier gilt eine Ecke als keine Ecke (die Kanten laufen fast gerade weiter).</summary>
    private const double StraightCorner = 150;

    /// <summary>Viereck mit allen Winkeln so nah an 90°: Rechteck. Seiten im Verhältnis ab SquareRatio: Quadrat.</summary>
    private const double RightAngleTolerance = 14, SquareRatio = 0.88;

    /// <summary>Ellipse mit Achsenverhältnis ab hier: Kreis.</summary>
    private const double CircleRatio = 0.85;

    /// <summary>So nah an waagrecht oder senkrecht wird eine Linie, ein Rechteck oder eine Ellipse ausgerichtet (Grad).</summary>
    private const double AxisSnap = 6;

    private const int Samples = 96;

    public static RecognizedShape? Recognize(IReadOnlyList<(double X, double Y)> drawn)
    {
        if (drawn.Count < 2) return null;
        var (minX, minY, maxX, maxY) = Bounds(drawn);
        if (Math.Max(maxX - minX, maxY - minY) < MinSize) return null;
        var length = PathLength(drawn);
        var gap = Distance(drawn[0], drawn[^1]);
        if (gap > CloseGap * length) return RecognizeLine(drawn, length);

        var loop = Resample(TrimOvershoot(drawn), Samples, closed: true);
        var ellipse = FitEllipse(loop);
        var polygon = FitPolygon(loop);
        if (polygon is { } p && (ellipse is null || p.Error <= ellipse.Value.Error) && p.Error <= PolygonError) return p.Shape;
        if (ellipse is { } e && e.Error <= EllipseError) return e.Shape;
        return null;
    }

    /// <summary>Wandelt einen gezeichneten Strich in die erkannte Form um, oder null. Der neue Strich behält Werkzeug, Farbe
    /// und Breite; alle Punkte bekommen den mittleren Druck des gezeichneten Strichs, damit die Form überall gleich breit ist.</summary>
    public static InkStroke? ToStroke(InkStroke drawn)
    {
        if (Recognize([.. drawn.Points.Select(p => ((double)p.X, (double)p.Y))]) is not { } shape) return null;
        var pressures = drawn.Points.Select(p => p.Pressure).Order().ToList();
        var pressure = pressures[pressures.Count / 2];
        var points = Densify(shape, spacing: 2).Select(p => new InkPoint((float)p.X, (float)p.Y, pressure));
        return InkStroke.Create(drawn.Argb, drawn.Width, points, drawn.Kind);
    }

    /// <summary>Punkte entlang der Form höchstens <paramref name="spacing"/> auseinander; geschlossene Formen enden am Anfangspunkt.
    /// Dichte Punkte halten den Radierer genau, der Strichteile zwischen Punkten abschneidet.</summary>
    public static List<(double X, double Y)> Densify(RecognizedShape shape, double spacing)
    {
        var corners = shape.Outline.ToList();
        if (shape.Closed) corners.Add(corners[0]);
        var result = new List<(double X, double Y)> { corners[0] };
        for (var i = 1; i < corners.Count; i++)
        {
            var (a, b) = (corners[i - 1], corners[i]);
            var steps = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / spacing));
            for (var s = 1; s <= steps; s++) result.Add(Lerp(a, b, (double)s / steps));
        }
        return result;
    }

    // --- Linie ---

    private static RecognizedShape? RecognizeLine(IReadOnlyList<(double X, double Y)> drawn, double length)
    {
        var (start, end) = (drawn[0], drawn[^1]);
        var chord = Distance(start, end);
        if (chord < MinSize || length > LineDetour * chord) return null;
        if (drawn.Max(p => DistanceToLine(p, start, end)) > LineDeviation * chord) return null;
        // Die Linie geht durch die Mitte des Gezeichneten, nicht nur durch Anfang und Ende, und behält deren Länge.
        var fit = FitLine(Resample(drawn, Samples, closed: false));
        var angle = SnapToAxis(Math.Atan2(fit.DirY, fit.DirX) * 180 / Math.PI) * Math.PI / 180;
        var (dx, dy) = (Math.Cos(angle), Math.Sin(angle));
        var t0 = (start.X - fit.X) * dx + (start.Y - fit.Y) * dy;
        var t1 = (end.X - fit.X) * dx + (end.Y - fit.Y) * dy;
        return new(ShapeKind.Line, [(fit.X + t0 * dx, fit.Y + t0 * dy), (fit.X + t1 * dx, fit.Y + t1 * dy)]);
    }

    // --- Ellipse und Kreis ---

    private static (RecognizedShape Shape, double Error)? FitEllipse(IReadOnlyList<(double X, double Y)> loop)
    {
        // Hauptachse aus der Streuung der Punkte; Halbachsen und Mitte aus der Ausdehnung entlang der Achsen.
        var line = FitLine(loop);
        var angle = Math.Atan2(line.DirY, line.DirX);
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        var us = loop.Select(p => (p.X - line.X) * cos + (p.Y - line.Y) * sin).ToList();
        var vs = loop.Select(p => -(p.X - line.X) * sin + (p.Y - line.Y) * cos).ToList();
        var (a, b) = ((us.Max() - us.Min()) / 2, (vs.Max() - vs.Min()) / 2);
        if (b < 0.15 * a || b < MinSize / 4) return null; // hin und zurück gezogen, keine Fläche
        var (cu, cv) = ((us.Max() + us.Min()) / 2, (vs.Max() + vs.Min()) / 2);
        var center = (X: line.X + cu * cos - cv * sin, Y: line.Y + cu * sin + cv * cos);
        // Abstand zum Umfang, genähert: Abweichung des Ellipsen-„Radius“ von 1, mal Halbachse in dieser Richtung.
        var error = 0.0;
        for (var i = 0; i < loop.Count; i++)
        {
            var (u, v) = (us[i] - cu, vs[i] - cv);
            var r = Math.Sqrt(u * u / (a * a) + v * v / (b * b));
            error += Math.Abs(r - 1) * Math.Sqrt(u * u + v * v) / Math.Max(r, 1e-9);
        }
        error /= loop.Count * ((a + b) / 2);

        if (b / a >= CircleRatio)
        {
            var radius = (a + b) / 2;
            return (new(ShapeKind.Circle, EllipsePoints(center, radius, radius, 0)), error);
        }
        var degrees = SnapToAxis(angle * 180 / Math.PI);
        return (new(ShapeKind.Ellipse, EllipsePoints(center, a, b, degrees * Math.PI / 180)), error);
    }

    private static List<(double X, double Y)> EllipsePoints((double X, double Y) center, double a, double b, double angle)
    {
        // Genug Punkte, dass die Sehnen höchstens etwa 0,05 Einheiten vom Bogen abweichen.
        var count = Math.Clamp((int)Math.Ceiling(Math.PI / Math.Acos(1 - 0.05 / Math.Max(a, 1))), 24, 360);
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            var t = 2 * Math.PI * i / count;
            var (u, v) = (a * Math.Cos(t), b * Math.Sin(t));
            return (center.X + u * cos - v * sin, center.Y + u * sin + v * cos);
        })];
    }

    // --- Vielecke ---

    private static (RecognizedShape Shape, double Error)? FitPolygon(IReadOnlyList<(double X, double Y)> loop)
    {
        var corners = Corners(loop);
        if (corners.Count is < 3 or > 4) return null;
        var vertices = Straighten(loop, corners);
        if (vertices is null) return null;
        var scale = MeanRadius(vertices);
        if (scale < MinSize / 4) return null;
        var error = loop.Average(p => DistanceToPolygon(p, vertices)) / scale;
        var shape = vertices.Count == 3 ? new RecognizedShape(ShapeKind.Triangle, vertices) : Quadrilateral(vertices);
        return (shape, error);
    }

    /// <summary>Indizes der Ecken im geschlossenen Zug: Douglas-Peucker ab dem Punkt, der am weitesten von der Mitte liegt,
    /// danach fast gerade Ecken entfernen.</summary>
    private static List<int> Corners(IReadOnlyList<(double X, double Y)> loop)
    {
        var center = (X: loop.Average(p => p.X), Y: loop.Average(p => p.Y));
        var first = Enumerable.Range(0, loop.Count).MaxBy(i => Distance(loop[i], center));
        var opposite = Enumerable.Range(0, loop.Count).MaxBy(i => Distance(loop[i], loop[first]));
        var epsilon = 0.04 * PathLength([.. loop, loop[0]]);
        var corners = new SortedSet<int> { first, opposite };
        Simplify(loop, first, opposite, epsilon, corners);
        Simplify(loop, opposite, first, epsilon, corners);

        var list = corners.ToList();
        bool removed;
        do
        {
            removed = false;
            if (list.Count <= 3) break;
            // Die geradeste Ecke zuerst entfernen, dann neu bewerten.
            var angles = list.Select((c, i) => InteriorAngle(loop[list[(i - 1 + list.Count) % list.Count]], loop[c], loop[list[(i + 1) % list.Count]])).ToList();
            var straightest = angles.IndexOf(angles.Max());
            if (angles[straightest] >= StraightCorner)
            {
                list.RemoveAt(straightest);
                removed = true;
            }
        } while (removed);
        return list;
    }

    /// <summary>Douglas-Peucker auf dem Bogen von <paramref name="from"/> nach <paramref name="to"/> (im Kreis gezählt).</summary>
    private static void Simplify(IReadOnlyList<(double X, double Y)> loop, int from, int to, double epsilon, SortedSet<int> corners)
    {
        var n = loop.Count;
        var span = (to - from + n) % n;
        if (span < 2) return;
        var (best, bestDistance) = (-1, 0.0);
        for (var k = 1; k < span; k++)
        {
            var i = (from + k) % n;
            var d = DistanceToSegment(loop[i], loop[from], loop[to]);
            if (d > bestDistance) (best, bestDistance) = (i, d);
        }
        if (best < 0 || bestDistance <= epsilon) return;
        corners.Add(best);
        Simplify(loop, from, best, epsilon, corners);
        Simplify(loop, best, to, epsilon, corners);
    }

    /// <summary>Legt durch die Punkte jeder Seite (ohne die runden Enden an den Ecken) eine Ausgleichsgerade und schneidet
    /// benachbarte Geraden. Das ergibt scharfe Ecken, auch wo die Hand sie abgerundet hat.</summary>
    private static List<(double X, double Y)>? Straighten(IReadOnlyList<(double X, double Y)> loop, List<int> corners)
    {
        var n = loop.Count;
        var lines = new List<(double X, double Y, double DirX, double DirY)>();
        for (var i = 0; i < corners.Count; i++)
        {
            var (from, to) = (corners[i], corners[(i + 1) % corners.Count]);
            var span = (to - from + n) % n;
            var skip = span / 6;
            var side = Enumerable.Range(skip, Math.Max(2, span - 2 * skip + 1)).Select(k => loop[(from + k) % n]).ToList();
            lines.Add(FitLine(side));
        }
        var vertices = new List<(double X, double Y)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (prev, next) = (lines[(i - 1 + lines.Count) % lines.Count], lines[i]);
            if (Intersect(prev, next) is not { } point) return null;
            // Fast parallele Nachbarseiten schneiden sich weit weg; dann ist es keine saubere Ecke.
            if (Distance(point, loop[corners[i]]) > 0.5 * MeanRadius([.. corners.Select(c => loop[c])])) return null;
            vertices.Add(point);
        }
        return vertices;
    }

    private static RecognizedShape Quadrilateral(List<(double X, double Y)> v)
    {
        var angles = Enumerable.Range(0, 4).Select(i => InteriorAngle(v[(i + 3) % 4], v[i], v[(i + 1) % 4])).ToList();
        if (angles.Any(a => Math.Abs(a - 90) > RightAngleTolerance)) return new(ShapeKind.Quadrilateral, v);

        // Rechteck: Ausrichtung als Mittel der vier Kantenrichtungen (modulo 90°), Seiten als Mittel der Gegenseiten.
        double sumX = 0, sumY = 0;
        for (var i = 0; i < 4; i++)
        {
            var a = 4 * Math.Atan2(v[(i + 1) % 4].Y - v[i].Y, v[(i + 1) % 4].X - v[i].X);
            (sumX, sumY) = (sumX + Math.Cos(a), sumY + Math.Sin(a));
        }
        var degrees = SnapToAxis(Math.Atan2(sumY, sumX) / 4 * 180 / Math.PI);
        var angle = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        var center = (X: v.Average(p => p.X), Y: v.Average(p => p.Y));
        var us = v.Select(p => (p.X - center.X) * cos + (p.Y - center.Y) * sin).ToList();
        var vs = v.Select(p => -(p.X - center.X) * sin + (p.Y - center.Y) * cos).ToList();
        var halfWidth = us.Average(Math.Abs);
        var halfHeight = vs.Average(Math.Abs);
        var kind = ShapeKind.Rectangle;
        if (Math.Min(halfWidth, halfHeight) / Math.Max(halfWidth, halfHeight) >= SquareRatio)
        {
            halfWidth = halfHeight = (halfWidth + halfHeight) / 2;
            kind = ShapeKind.Square;
        }
        (double X, double Y) At(double u, double w) => (center.X + u * cos - w * sin, center.Y + u * sin + w * cos);
        return new(kind, [At(-halfWidth, -halfHeight), At(halfWidth, -halfHeight), At(halfWidth, halfHeight), At(-halfWidth, halfHeight)]);
    }

    // --- Hilfen ---

    /// <summary>Winkel fast waagrecht oder senkrecht wird genau ausgerichtet; sonst bleibt er.</summary>
    private static double SnapToAxis(double degrees)
    {
        var nearest = Math.Round(degrees / 90) * 90;
        return Math.Abs(degrees - nearest) <= AxisSnap ? nearest : degrees;
    }

    /// <summary>Schwerpunkt und Hauptrichtung (Ausgleichsgerade senkrecht zu den Punkten).</summary>
    private static (double X, double Y, double DirX, double DirY) FitLine(IReadOnlyList<(double X, double Y)> points)
    {
        var (mx, my) = (points.Average(p => p.X), points.Average(p => p.Y));
        double sxx = 0, syy = 0, sxy = 0;
        foreach (var (x, y) in points)
        {
            sxx += (x - mx) * (x - mx);
            syy += (y - my) * (y - my);
            sxy += (x - mx) * (y - my);
        }
        var angle = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
        return (mx, my, Math.Cos(angle), Math.Sin(angle));
    }

    private static (double X, double Y)? Intersect((double X, double Y, double DirX, double DirY) a, (double X, double Y, double DirX, double DirY) b)
    {
        var cross = a.DirX * b.DirY - a.DirY * b.DirX;
        if (Math.Abs(cross) < 0.2) return null; // unter etwa 12° gegeneinander
        var t = ((b.X - a.X) * b.DirY - (b.Y - a.Y) * b.DirX) / cross;
        return (a.X + t * a.DirX, a.Y + t * a.DirY);
    }

    /// <summary>Schneidet ab, was nach dem Schließen weitergezogen wurde: Ende am Punkt der letzten 30 %, der dem Anfang am nächsten liegt.</summary>
    private static IReadOnlyList<(double X, double Y)> TrimOvershoot(IReadOnlyList<(double X, double Y)> drawn)
    {
        var from = (int)(drawn.Count * 0.7);
        var end = Enumerable.Range(from, drawn.Count - from).MinBy(i => Distance(drawn[i], drawn[0]));
        return end < 2 ? drawn : [.. drawn.Take(end + 1)];
    }

    /// <summary>Gleich weit auseinanderliegende Punkte entlang des Strichs; geschlossen: einschließlich der Strecke vom Ende zum Anfang.</summary>
    private static List<(double X, double Y)> Resample(IReadOnlyList<(double X, double Y)> points, int count, bool closed)
    {
        var path = closed ? [.. points, points[0]] : points.ToList();
        var length = PathLength(path);
        var step = length / (closed ? count : count - 1);
        var result = new List<(double X, double Y)> { path[0] };
        var walked = 0.0;
        var next = step;
        for (var i = 1; i < path.Count && result.Count < count; i++)
        {
            var segment = Distance(path[i - 1], path[i]);
            while (segment > 0 && walked + segment >= next && result.Count < count)
            {
                result.Add(Lerp(path[i - 1], path[i], (next - walked) / segment));
                next += step;
            }
            walked += segment;
        }
        while (result.Count < count) result.Add(closed ? path[^2] : path[^1]);
        return result;
    }

    private static double MeanRadius(IReadOnlyList<(double X, double Y)> points)
    {
        var center = (X: points.Average(p => p.X), Y: points.Average(p => p.Y));
        return points.Average(p => Distance(p, center));
    }

    private static double InteriorAngle((double X, double Y) prev, (double X, double Y) at, (double X, double Y) next)
    {
        var (ax, ay, bx, by) = (prev.X - at.X, prev.Y - at.Y, next.X - at.X, next.Y - at.Y);
        var la = Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by);
        return la == 0 ? 180 : Math.Acos(Math.Clamp((ax * bx + ay * by) / la, -1, 1)) * 180 / Math.PI;
    }

    private static double DistanceToPolygon((double X, double Y) p, IReadOnlyList<(double X, double Y)> vertices)
        => Enumerable.Range(0, vertices.Count).Min(i => DistanceToSegment(p, vertices[i], vertices[(i + 1) % vertices.Count]));

    private static double DistanceToSegment((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return Distance(p, (a.X + t * dx, a.Y + t * dy));
    }

    private static double DistanceToLine((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        var length = Distance(a, b);
        return length == 0 ? Distance(p, a) : Math.Abs((b.X - a.X) * (a.Y - p.Y) - (a.X - p.X) * (b.Y - a.Y)) / length;
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) Bounds(IReadOnlyList<(double X, double Y)> points)
        => (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    private static double PathLength(IReadOnlyList<(double X, double Y)> points)
    {
        var length = 0.0;
        for (var i = 1; i < points.Count; i++) length += Distance(points[i - 1], points[i]);
        return length;
    }

    private static (double X, double Y) Lerp((double X, double Y) a, (double X, double Y) b, double t) => (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

/// <summary>Merkt, ob die Stiftspitze am Ende eines Strichs ruhig liegt (Formerkennung ab 0.17.0). Bewegt sich die Spitze weiter als
/// <see cref="Tolerance"/> von der Ruhelage, beginnt die Wartezeit neu. Werte in Bildschirmpunkten, damit Zoom nichts ändert;
/// die Toleranz ist die für das Zittern gemessene des langen Drucks (<see cref="PressAndHold.Tolerance"/>).</summary>
public sealed class StillPen
{
    public static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(500);
    public const double Tolerance = PressAndHold.Tolerance;

    private double _x, _y, _since;

    /// <summary>Seit diesem Zeitpunkt (ms) liegt die Spitze ruhig.</summary>
    public double Since => _since;

    public void Start(double x, double y, double ms) => (_x, _y, _since) = (x, y, ms);

    /// <summary>Liefert true, wenn die Ruhelage neu gesetzt wurde (die Wartezeit beginnt von vorn).</summary>
    public bool Move(double x, double y, double ms)
    {
        if (Math.Sqrt((x - _x) * (x - _x) + (y - _y) * (y - _y)) <= Tolerance) return false;
        Start(x, y, ms);
        return true;
    }

    public bool Due(double ms) => ms - _since >= HoldTime.TotalMilliseconds;
}

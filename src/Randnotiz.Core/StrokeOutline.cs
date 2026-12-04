namespace Randnotiz.Core;

/// <summary>Zerlegt einen druckabhängigen Strich in gleich orientierte Polygone
/// (Füllregel „nonzero“): ein Kreis je Punkt, ein Viereck je Abschnitt.
/// Flache Spitzen (Füller, Textmarker): ein Rechteck je Punkt, die konvexe Hülle zweier Rechtecke je Abschnitt.
/// So überstreicht WPF eine rechteckige Spitze auch.</summary>
public static class StrokeOutline
{
    public static IEnumerable<(double X, double Y)[]> Polygons(InkStroke stroke)
        => stroke.Tip.Round ? RoundPolygons(stroke) : FlatPolygons(stroke);

    private static IEnumerable<(double X, double Y)[]> RoundPolygons(InkStroke stroke)
    {
        InkPoint? prev = null;
        for (var i = 0; i < stroke.Points.Length; i++)
        {
            var p = stroke.Points[i];
            var isLast = i == stroke.Points.Length - 1;
            // Praktisch deckungsgleiche Punkte überspringen; das hält die PDF klein.
            if (prev is { } q0 && !isLast && Math.Abs(p.X - q0.X) < 0.2 && Math.Abs(p.Y - q0.Y) < 0.2
                && Math.Abs(p.Pressure - q0.Pressure) < 0.02) continue;

            double r = Math.Max(0.1, stroke.RadiusAt(p));
            var n = Math.Clamp((int)(6 + r * 4), 8, 32);
            var circle = new (double, double)[n];
            for (var k = 0; k < n; k++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * k / n);
                circle[k] = (p.X + r * cos, p.Y + r * sin);
            }
            yield return circle;

            if (prev is { } q)
            {
                double dx = p.X - q.X, dy = p.Y - q.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-4)
                {
                    double nx = -dy / len, ny = dx / len, rq = Math.Max(0.1, stroke.RadiusAt(q));
                    yield return
                    [
                        (q.X - nx * rq, q.Y - ny * rq), (p.X - nx * r, p.Y - ny * r),
                        (p.X + nx * r, p.Y + ny * r), (q.X + nx * rq, q.Y + ny * rq),
                    ];
                }
            }
            prev = p;
        }
    }

    private static IEnumerable<(double X, double Y)[]> FlatPolygons(InkStroke stroke)
    {
        var tip = stroke.Tip;
        var (sin, cos) = Math.SinCos(tip.Angle * Math.PI / 180);
        (double, double)[] Rectangle(InkPoint p)
        {
            double f = Math.Max(0.05, InkStroke.Factor(p)), hw = tip.Width * f / 2, hh = tip.Height * f / 2;
            // Gleiche Drehung wie WPF-Matrix.Rotate: x' = x·cos − y·sin, y' = x·sin + y·cos
            (double, double) Corner(double x, double y) => (p.X + x * cos - y * sin, p.Y + x * sin + y * cos);
            return [Corner(-hw, -hh), Corner(hw, -hh), Corner(hw, hh), Corner(-hw, hh)];
        }

        (double X, double Y)[]? prev = null;
        InkPoint? prevPoint = null;
        for (var i = 0; i < stroke.Points.Length; i++)
        {
            var p = stroke.Points[i];
            var isLast = i == stroke.Points.Length - 1;
            if (prevPoint is { } q0 && !isLast && Math.Abs(p.X - q0.X) < 0.2 && Math.Abs(p.Y - q0.Y) < 0.2
                && Math.Abs(p.Pressure - q0.Pressure) < 0.02) continue;
            var rect = Rectangle(p);
            yield return rect;
            if (prev is not null) yield return ConvexHull([.. prev, .. rect]);
            prev = rect;
            prevPoint = p;
        }
    }

    /// <summary>Konvexe Hülle (Andrew), gleiche Drehrichtung wie Kreise und Rechtecke oben.</summary>
    private static (double X, double Y)[] ConvexHull((double X, double Y)[] points)
    {
        var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
        static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b)
            => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<(double X, double Y)>();
        foreach (var pass in new[] { sorted, sorted.Reverse().ToArray() })
        {
            var start = hull.Count;
            foreach (var p in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return [.. hull];
    }
}

namespace Randnotiz.Core;

/// <summary>Zerlegt einen druckabhängigen Strich in gleich orientierte Polygone
/// (Füllregel „nonzero“): ein Kreis je Punkt, ein Viereck je Abschnitt.</summary>
public static class StrokeOutline
{
    public static IEnumerable<(double X, double Y)[]> Polygons(InkStroke stroke)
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
}

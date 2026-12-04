using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Radiert Teile eines Strichs. Der Rest zerfällt in eigenständige Striche.</summary>
public static class StrokeEraser
{
    /// <returns>null, wenn der Strich nicht getroffen wurde; sonst die verbleibenden Teile.</returns>
    public static IReadOnlyList<InkStroke>? Erase(InkStroke stroke, InkPoint a, InkPoint b, float radius)
    {
        var pts = stroke.Points;
        // Schneller Vorabtest über Rechtecke.
        var margin = radius + stroke.Width;
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, btm = float.MinValue;
        foreach (var p in pts)
        {
            l = MathF.Min(l, p.X); r = MathF.Max(r, p.X);
            t = MathF.Min(t, p.Y); btm = MathF.Max(btm, p.Y);
        }
        if (MathF.Max(a.X, b.X) + margin < l || MathF.Min(a.X, b.X) - margin > r ||
            MathF.Max(a.Y, b.Y) + margin < t || MathF.Min(a.Y, b.Y) - margin > btm) return null;

        bool Hit(InkPoint p) => DistanceToSegment(p, a, b) < radius + stroke.RadiusAt(p) * 0.5f;

        if (pts.Length == 1) return Hit(pts[0]) ? [] : null;

        var step = MathF.Max(0.25f, MathF.Min(1f, radius / 3));
        var result = new List<InkStroke>();
        var run = new List<InkPoint>();
        InkPoint lastKept = default;
        var anyHit = false;

        void Close()
        {
            if (run.Count > 0 && run[^1] != lastKept) run.Add(lastKept);
            // Reste behalten alle Eigenschaften des Strichs, nur Kennung und Punkte sind neu.
            if (run.Count > 1) result.Add(stroke with { Id = Guid.NewGuid(), Points = [.. run] });
            run.Clear();
        }

        void Visit(InkPoint p, bool original)
        {
            if (Hit(p)) { anyHit = true; Close(); return; }
            // Zwischenpunkte nur an Schnittkanten behalten, damit Striche nicht wachsen.
            if (run.Count == 0 || original) run.Add(p);
            lastKept = p;
        }

        Visit(pts[0], true);
        for (var i = 1; i < pts.Length; i++)
        {
            var (p, q) = (pts[i - 1], pts[i]);
            var n = (int)MathF.Ceiling(Dist(p, q) / step);
            for (var k = 1; k < n; k++) Visit(Lerp(p, q, (float)k / n), false);
            Visit(q, true);
        }
        if (!anyHit) return null;
        Close();
        return result;
    }

    internal static float DistanceToSegment(InkPoint p, InkPoint a, InkPoint b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, len = dx * dx + dy * dy;
        var t = len == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len, 0, 1);
        return MathF.Sqrt(Sq(p.X - a.X - t * dx) + Sq(p.Y - a.Y - t * dy));
    }

    private static float Dist(InkPoint p, InkPoint q) => MathF.Sqrt(Sq(p.X - q.X) + Sq(p.Y - q.Y));
    private static float Sq(float v) => v * v;
    private static InkPoint Lerp(InkPoint p, InkPoint q, float t)
        => new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t, p.Pressure + (q.Pressure - p.Pressure) * t);
}

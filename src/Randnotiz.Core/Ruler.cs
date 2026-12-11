namespace Randnotiz.Core;

/// <summary>Teile des Lineals, die ein Stift treffen kann (ab 0.16.0).</summary>
public enum RulerPart { None, Body, MoveGrip, RotateGrip }

/// <summary>Lage des Lineals auf der Seite: Mitte in Seiteneinheiten, Drehung in Grad im Uhrzeigersinn (wie WPF).
/// Bei 0° liegt es waagerecht, die Skala zählt von links nach rechts.</summary>
public readonly record struct RulerPose(double X, double Y, double Angle);

/// <summary>Eine Kante des Lineals als Gerade in Seiteneinheiten: Punkt auf der Kante und Richtung (Länge 1).
/// Ein Strich an der Kante besteht aus den senkrecht auf diese Gerade gefällten Stiftpunkten.</summary>
public readonly record struct RulerGuide(double X, double Y, double DirX, double DirY)
{
    /// <summary>Fußpunkt des Lots: der nächste Punkt der Kante. Nur dieser Punkt wird gespeichert; Druck und Reihenfolge bleiben.</summary>
    public (double X, double Y) Project(double x, double y)
    {
        var t = (x - X) * DirX + (y - Y) * DirY;
        return (X + t * DirX, Y + t * DirY);
    }

    /// <summary>Abstand eines Punkts von der Kante.</summary>
    public double Distance(double x, double y) => Math.Abs(-(x - X) * DirY + (y - Y) * DirX);

    /// <summary>Lage eines Punkts entlang der Kante (Seiteneinheiten ab dem Bezugspunkt).</summary>
    public double Along(double x, double y) => (x - X) * DirX + (y - Y) * DirY;
}

/// <summary>Maße und Regeln des Lineals. Alle Längen in DIP (Bildschirmpunkten) sind bei jeder Zoomstufe gleich groß,
/// damit Griffe und Kante mit dem Stift gleich gut zu treffen sind; die Skala dagegen misst Millimeter der Seite
/// und wächst mit dem Zoom. 1 mm der Seite sind 96/25,4 Seiteneinheiten, im PDF genau 1 mm.</summary>
public static class RulerGeometry
{
    public const double UnitsPerMillimeter = 96 / 25.4;

    /// <summary>Breite des Lineals (DIP).</summary>
    public const double Width = 96;
    /// <summary>Länge: drei Viertel der kürzeren Seite der Ansicht, mindestens <see cref="MinLength"/>, höchstens <see cref="MaxLength"/> DIP.</summary>
    public const double MinLength = 360, MaxLength = 1000, LengthShare = 0.75;
    /// <summary>Griffe: gezeichneter Kreis und Trefferkreis (Radius, DIP).</summary>
    public const double GripRadius = 28, GripHitRadius = 36;
    /// <summary>Abstand der Drehgriffe von den Enden (Mitte des Griffs, DIP).</summary>
    public const double RotateGripInset = 52;
    /// <summary>Wie weit außerhalb einer Kante ein Aufsetzen noch an diese Kante führt (DIP). Auf dem Lineal selbst führt jede Stelle außer den Griffen.</summary>
    public const double EdgeCapture = 24;
    /// <summary>Abstand der Null vom linken Ende (DIP).</summary>
    public const double ScaleInset = 14;
    /// <summary>Die Mitte (Verschiebegriff) bleibt mindestens so weit im sichtbaren Bereich (DIP).</summary>
    public const double KeepVisible = 44;
    /// <summary>Einrasten: alle 15°, Raststellung greift bis 3° daneben, gelöst bis 6° Abstand (siehe <see cref="RotationDrag"/>).</summary>
    public const double SnapStep = 15, SnapRange = 3, RearmRange = 6;

    public static double LengthFor(double viewWidth, double viewHeight)
        => Math.Clamp(LengthShare * Math.Min(viewWidth, viewHeight), MinLength, MaxLength);

    /// <summary>Angezeigter Winkel in ganzen Grad, 0 bis 359, gegen den Uhrzeigersinn wie am Geodreieck:
    /// Ein nach rechts oben ansteigendes Lineal zeigt z. B. 30°, ein nach rechts unten fallendes 330°.</summary>
    public static int DisplayAngle(double angle) => (int)Math.Round(ObjectGeometry.NormalizeAngle(-angle)) % 360;

    /// <summary>Hält die Mitte des Lineals (in Koordinaten der Ansicht) im sichtbaren Bereich.</summary>
    public static (double X, double Y) KeepInside(double x, double y, double viewWidth, double viewHeight)
    {
        var mx = Math.Min(KeepVisible, viewWidth / 2);
        var my = Math.Min(KeepVisible, viewHeight / 2);
        return (Math.Clamp(x, mx, viewWidth - mx), Math.Clamp(y, my, viewHeight - my));
    }

    /// <summary>Teilstriche der Skala: Millimeter ab der Null, nur so dicht, wie man sie noch unterscheiden kann.
    /// Ab 3 DIP je Millimeter jeder Millimeter, sonst nur halbe und ganze Zentimeter, unter 1,2 DIP nur ganze.</summary>
    public static IEnumerable<int> Marks(double zoom, double length)
    {
        var dipPerMm = zoom * UnitsPerMillimeter;
        var count = (int)Math.Floor((length - 2 * ScaleInset) / dipPerMm + 1e-9);
        var step = dipPerMm >= 3 ? 1 : dipPerMm >= 1.2 ? 5 : 10;
        for (var mm = 0; mm <= count; mm += step) yield return mm;
    }

    /// <summary>Jeder wievielte Zentimeter beschriftet wird, damit die Zahlen nicht ineinanderlaufen (mindestens 26 DIP Abstand).</summary>
    public static int LabelEvery(double zoom)
    {
        var dipPerCm = zoom * UnitsPerMillimeter * 10;
        foreach (var every in new[] { 1, 2, 5, 10 })
            if (dipPerCm * every >= 26) return every;
        return 20;
    }
}

/// <summary>Das Lineal in einer bestimmten Ansicht: Lage, Zoom (DIP je Seiteneinheit) und Länge in DIP.
/// Unveränderlich, damit der Stift-Thread des DynamicRenderer es ohne Sperre lesen kann.</summary>
public sealed record RulerView(RulerPose Pose, double Zoom, double Length)
{
    private double Rad => Pose.Angle * Math.PI / 180;
    public double DirX => Math.Cos(Rad);
    public double DirY => Math.Sin(Rad);

    /// <summary>Halbe Länge und Breite in Seiteneinheiten.</summary>
    public double HalfLength => Length / 2 / Zoom;
    public double HalfWidth => RulerGeometry.Width / 2 / Zoom;

    /// <summary>Seitenpunkt → (entlang, quer) in Seiteneinheiten relativ zur Mitte. Quer positiv: zur unteren Kante (bei 0°).</summary>
    public (double U, double V) Local(double x, double y)
    {
        double dx = x - Pose.X, dy = y - Pose.Y;
        return (dx * DirX + dy * DirY, -dx * DirY + dy * DirX);
    }

    public (double X, double Y) World(double u, double v) => (Pose.X + u * DirX - v * DirY, Pose.Y + u * DirY + v * DirX);

    /// <summary>Mitte des Verschiebegriffs: die Mitte des Lineals.</summary>
    public (double X, double Y) MoveGrip => (Pose.X, Pose.Y);

    /// <summary>Mitten der beiden Drehgriffe nahe den Enden; beide drehen um die Mitte.</summary>
    public IReadOnlyList<(double X, double Y)> RotateGrips
    {
        get
        {
            var u = HalfLength - RulerGeometry.RotateGripInset / Zoom;
            return [World(-u, 0), World(u, 0)];
        }
    }

    public RulerPart HitTest(double x, double y)
    {
        var (u, v) = Local(x, y);
        double du = u * Zoom, dv = v * Zoom; // in DIP
        if (du * du + dv * dv <= RulerGeometry.GripHitRadius * RulerGeometry.GripHitRadius) return RulerPart.MoveGrip;
        var gu = Length / 2 - RulerGeometry.RotateGripInset;
        if (Math.Pow(Math.Abs(du) - gu, 2) + dv * dv <= RulerGeometry.GripHitRadius * RulerGeometry.GripHitRadius) return RulerPart.RotateGrip;
        return Math.Abs(du) <= Length / 2 && Math.Abs(dv) <= RulerGeometry.Width / 2 ? RulerPart.Body : RulerPart.None;
    }

    /// <summary>Kante, an der ein Strich mit diesem Aufsetzpunkt entlangläuft, oder null (freies Schreiben).
    /// Geführt wird auf dem Lineal (außer auf den Griffen) und bis <see cref="RulerGeometry.EdgeCapture"/> DIP außerhalb einer langen Kante,
    /// jeweils nur zwischen den beiden Enden. Es gilt die nähere Kante.</summary>
    public RulerGuide? GuideAt(double x, double y)
    {
        var part = HitTest(x, y);
        if (part is RulerPart.MoveGrip or RulerPart.RotateGrip) return null;
        var (u, v) = Local(x, y);
        if (Math.Abs(u) > HalfLength || Math.Abs(v) > HalfWidth + RulerGeometry.EdgeCapture / Zoom) return null;
        return Edge(v < 0 ? -1 : 1);
    }

    /// <summary>Obere (−1) oder untere (+1) Kante als Gerade; Bezugspunkt ist die Null der Skala.</summary>
    public RulerGuide Edge(int side)
    {
        var (x, y) = World(-HalfLength + RulerGeometry.ScaleInset / Zoom, side * HalfWidth);
        return new RulerGuide(x, y, DirX, DirY);
    }

    /// <summary>Stelle der Skala in Seiteneinheiten entlang der Kante: so viele Millimeter von der Null.</summary>
    public double MarkOffset(double mm) => mm * RulerGeometry.UnitsPerMillimeter;
}

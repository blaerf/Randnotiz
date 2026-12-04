namespace Randnotiz.Core;

/// <summary>Muster einer leeren Seite. Seiten aus Versionen vor 0.8.0 sind alle „None“.</summary>
public enum PaperKind { None, Lined, Grid, Dots }

/// <summary>Papiermuster einer Seite. Jede Musterart behält ihren eigenen Abstand in Millimetern,
/// damit ein kurzer Wechsel zu „Kariert“ den Zeilenabstand von „Liniert“ nicht vergisst.
/// Millimeter beziehen sich auf die Seite, nicht auf die Anzeige: Zoom ändert die Abstände nicht.</summary>
public sealed record PaperPattern(PaperKind Kind = PaperKind.None, double LineSpacingMm = 8, double GridSpacingMm = 5, double DotSpacingMm = 5)
{
    public const double MinSpacingMm = 2, MaxSpacingMm = 20, SpacingStepMm = 0.5;

    /// <summary>Leeres Blatt mit den Startwerten; so sehen alle Seiten aus älteren Versionen aus.</summary>
    public static readonly PaperPattern Plain = new();

    /// <summary>Abstand der gewählten Musterart; bei „None“ der Zeilenabstand (wird nicht gezeichnet).</summary>
    public double SpacingMm => Kind switch
    {
        PaperKind.Grid => GridSpacingMm,
        PaperKind.Dots => DotSpacingMm,
        _ => LineSpacingMm,
    };

    /// <summary>Setzt den Abstand der gewählten Musterart, auf 0,5 mm gerundet und auf 2–20 mm begrenzt.</summary>
    public PaperPattern WithSpacing(double mm) => Kind switch
    {
        PaperKind.Lined => this with { LineSpacingMm = Snap(mm) },
        PaperKind.Grid => this with { GridSpacingMm = Snap(mm) },
        PaperKind.Dots => this with { DotSpacingMm = Snap(mm) },
        _ => this,
    };

    public static double Snap(double mm) => Math.Clamp(Math.Round(mm / SpacingStepMm) * SpacingStepMm, MinSpacingMm, MaxSpacingMm);

    /// <summary>Alle Abstände liegen im erlaubten Bereich und auf dem 0,5-mm-Raster.</summary>
    public bool IsValid => Enum.IsDefined(Kind) && new[] { LineSpacingMm, GridSpacingMm, DotSpacingMm }.All(mm => Snap(mm) == mm);
}

/// <summary>Was ein Papiermuster auf einer Seite zeichnet, in Seiteneinheiten (1/96 Zoll).
/// Linien sind schmale Rechtecke, Punkte kleine Kreise. Bildschirm, Vorschau und PDF zeichnen dieselben Formen.</summary>
public sealed record PaperDrawing(IReadOnlyList<PaperRect> Lines, IReadOnlyList<(double X, double Y)> Dots)
{
    private const double UnitsPerMm = 96 / 25.4;

    /// <summary>Linienfarbe: helles Blaugrau, deckend, damit sich Kreuzungen im Karo nicht abdunkeln.</summary>
    public const uint LineArgb = 0xFFC3CDD8;
    /// <summary>Punkte sind klein und brauchen etwas mehr Kontrast als Linien.</summary>
    public const uint DotArgb = 0xFFA3B1C0;
    public const double LineWidth = 0.25 * UnitsPerMm, DotRadius = 0.35 * UnitsPerMm;

    public static readonly PaperDrawing Empty = new([], []);

    /// <summary>Linien und Punkte für eine Seite. Seiten mit importierter Vorlage (PDF- oder Bildseite) bekommen kein Muster:
    /// es läge ohnehin ganz unter der Vorlage.</summary>
    public static PaperDrawing For(NotePage page) => page.Background is null ? For(page.Paper, page.Width, page.Height) : Empty;

    public static PaperDrawing For(PaperPattern paper, double width, double height)
    {
        if (paper.Kind == PaperKind.None) return Empty;
        var step = paper.SpacingMm * UnitsPerMm;
        var xs = Positions(width, step);
        var ys = Positions(height, step);
        var half = LineWidth / 2;
        return paper.Kind switch
        {
            PaperKind.Lined => new([.. ys.Select(y => new PaperRect(0, y - half, width, LineWidth))], []),
            PaperKind.Grid => new(
                [.. ys.Select(y => new PaperRect(0, y - half, width, LineWidth)), .. xs.Select(x => new PaperRect(x - half, 0, LineWidth, height))], []),
            _ => new([], [.. ys.SelectMany(y => xs.Select(x => (x, y)))]),
        };
    }

    /// <summary>Gleichmäßig verteilte Positionen im Inneren, mit gleich großem Rand an beiden Seiten.
    /// Eine Linie direkt auf der Blattkante entfällt.</summary>
    private static List<double> Positions(double length, double step)
    {
        var count = (int)Math.Floor(length / step + 1e-9);
        var margin = (length - count * step) / 2;
        var result = new List<double>();
        for (var i = 0; i <= count; i++)
        {
            var position = margin + i * step;
            if (position > 1e-6 && position < length - 1e-6) result.Add(position);
        }
        return result;
    }

    /// <summary>Umriss eines Punkts als Vieleck, für Ausgaben ohne Kreise (PDF).</summary>
    public static (double X, double Y)[] DotPolygon((double X, double Y) center, int corners = 16)
        => [.. Enumerable.Range(0, corners).Select(i =>
        {
            var angle = 2 * Math.PI * i / corners;
            return (center.X + DotRadius * Math.Cos(angle), center.Y + DotRadius * Math.Sin(angle));
        })];
}

public readonly record struct PaperRect(double X, double Y, double Width, double Height);

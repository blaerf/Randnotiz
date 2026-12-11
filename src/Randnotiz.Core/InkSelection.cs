using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Lasso-Auswahl von Handschrift (ab 0.9.0). Ausgewählt wird, was im Lasso liegt (Spielraum siehe Enclosed);
/// Bilder, PDF-Objekte und Papier gehören nie dazu, weil hier nur Striche hineinkommen.</summary>
public static class InkSelection
{
    /// <summary>Striche, die das Lasso umschließt. Gezählt wird die Strichmitte, mit Spielraum: Ein Punkt darf bis zu
    /// einer Strichbreite außerhalb der Lasso-Linie liegen (für alle Werkzeuge, Entscheidung des Nutzers 11.12., ersetzt
    /// „Strichlinie innen“ vom 04.12.). Mindestens ein Punkt muss wirklich innen liegen, sonst würde ein Lasso
    /// neben einem breiten Strich diesen wählen. Das Lasso gilt als geschlossen; weniger als drei Punkte umschließen nichts.</summary>
    public static IReadOnlyList<InkStroke> Enclosed(IEnumerable<InkStroke> strokes, IReadOnlyList<(double X, double Y)> lasso)
    {
        if (lasso.Count < 3) return [];
        return [.. strokes.Where(s => !s.Points.IsDefaultOrEmpty && IsEnclosed(s, lasso))];
    }

    private static bool IsEnclosed(InkStroke stroke, IReadOnlyList<(double X, double Y)> lasso)
    {
        var anyInside = false;
        foreach (var p in stroke.Points)
        {
            if (IsInside(lasso, p.X, p.Y)) anyInside = true;
            else if (DistanceToOutline(lasso, p.X, p.Y) > stroke.Width) return false;
        }
        return anyInside;
    }

    /// <summary>Kürzester Abstand des Punkts zur Lasso-Linie (einschließlich der Schlusskante).</summary>
    public static double DistanceToOutline(IReadOnlyList<(double X, double Y)> polygon, double x, double y)
    {
        var best = double.MaxValue;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var ((ax, ay), (bx, by)) = (polygon[j], polygon[i]);
            double dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
            var t = length == 0 ? 0 : Math.Clamp(((x - ax) * dx + (y - ay) * dy) / length, 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(x - (ax + t * dx), 2) + Math.Pow(y - (ay + t * dy), 2)));
        }
        return best;
    }

    /// <summary>Liegt der Punkt im Vieleck? Strahl nach rechts, Schnittpunkte zählen (gerade-ungerade).
    /// Eine Schleife im Lasso zählt damit als außen, wie beim Ausmalen.</summary>
    public static bool IsInside(IReadOnlyList<(double X, double Y)> polygon, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Sichtbare Ausdehnung der Striche, mit Breite und Spitze (dieselbe Form wie auf dem Blatt und im PDF).
    /// null, wenn es keine Striche gibt.</summary>
    public static ObjectBounds? Bounds(IEnumerable<InkStroke> strokes)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var (x, y) in strokes.SelectMany(StrokeOutline.Polygons).SelectMany(polygon => polygon))
        {
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }
        return left > right ? null : new ObjectBounds(left, top, right - left, bottom - top);
    }

    /// <summary>Derselbe Strich, um dx, dy verschoben: gleiche Id, Farbe, Deckkraft, Breite, Art und Druckwerte.</summary>
    public static InkStroke Moved(InkStroke stroke, double dx, double dy)
        => stroke with { Points = [.. stroke.Points.Select(p => p with { X = (float)(p.X + dx), Y = (float)(p.Y + dy) })] };

    /// <summary>Begrenzt eine Verschiebung so, dass die Auswahl auf dem Blatt bleibt (Entscheidung „Am Rand anhalten“).
    /// Ragt sie schon über einen Rand (etwa ein breiter Strich ganz am Blattrand), darf sie dort nicht weiter hinaus,
    /// aber zurück aufs Blatt.</summary>
    public static (double Dx, double Dy) KeepOnPage(ObjectBounds bounds, double dx, double dy, double pageWidth, double pageHeight)
        => (Math.Clamp(dx, Math.Min(0, -bounds.X), Math.Max(0, pageWidth - bounds.Right)),
            Math.Clamp(dy, Math.Min(0, -bounds.Y), Math.Max(0, pageHeight - bounds.Bottom)));
}

/// <summary>Kopierte Handschrift innerhalb der laufenden App. Bleibt beim Wechsel von Seite und Notiz erhalten,
/// nicht über einen Neustart. Keine Verbindung zur Windows-Zwischenablage.</summary>
public sealed class InkClipboard
{
    private ImmutableArray<InkStroke> _strokes = [];

    public bool IsEmpty => _strokes.IsEmpty;
    public int Count => _strokes.Length;

    /// <summary>Merkt sich die Striche in ihrer Reihenfolge. Striche sind unveränderlich; spätere Änderungen am Original wirken hier nicht.</summary>
    public void Copy(IEnumerable<InkStroke> strokes) => _strokes = [.. strokes];

    /// <summary>Neue, unabhängige Striche (neue Ids) mit der Mitte möglichst bei centerX, centerY, ganz auf der Seite.
    /// Jeder Aufruf erzeugt eigene Striche, so lässt sich mehrfach einfügen. Ist die Kopie größer als die Seite, wird sie
    /// samt Strichbreiten so weit verkleinert, dass sie ganz draufpasst (Entscheidung des Nutzers 11.12., vorher: nicht einfügen).
    /// null: nichts kopiert.</summary>
    public ImmutableArray<InkStroke>? PlaceOn(NotePage page, double centerX, double centerY)
    {
        if (InkSelection.Bounds(_strokes) is not { } original) return null;
        var strokes = _strokes;
        if (!FitsOn(page))
        {
            // Etwas Luft, damit Rundungen die verkleinerte Kopie nicht wieder über den Rand schieben.
            var factor = Math.Min(page.Width / original.Width, page.Height / original.Height) * 0.999;
            strokes = [.. strokes.Select(s => Scaled(s, original.X, original.Y, factor))];
        }
        if (InkSelection.Bounds(strokes) is not { } bounds || bounds.Width > page.Width || bounds.Height > page.Height) return null;
        var x = Math.Clamp(centerX - bounds.Width / 2, 0, page.Width - bounds.Width);
        var y = Math.Clamp(centerY - bounds.Height / 2, 0, page.Height - bounds.Height);
        double dx = x - bounds.X, dy = y - bounds.Y;
        return [.. strokes.Select(s => InkSelection.Moved(s, dx, dy) with { Id = Guid.NewGuid() })];
    }

    /// <summary>Strich um den Punkt (originX, originY) verkleinert; die Breite schrumpft mit, Druckwerte bleiben.</summary>
    private static InkStroke Scaled(InkStroke stroke, double originX, double originY, double factor)
        => stroke with
        {
            Width = (float)(stroke.Width * factor),
            Points = [.. stroke.Points.Select(p => p with { X = (float)(originX + (p.X - originX) * factor), Y = (float)(originY + (p.Y - originY) * factor) })],
        };

    /// <summary>Passt die Kopie ohne Verkleinern auf diese Seite?</summary>
    public bool FitsOn(NotePage page)
        => InkSelection.Bounds(_strokes) is { } bounds && bounds.Width <= page.Width && bounds.Height <= page.Height;
}

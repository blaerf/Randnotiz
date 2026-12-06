namespace Randnotiz.Core;

public enum ObjectCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Rechnet Verschieben, Skalieren und Anordnen aus. Objekte behalten ihr Seitenverhältnis.
/// Ein Objekt, das ganz auf dem Blatt liegt, bleibt dort. Ragt ein gedrehtes Bild schon über den Rand (ab 0.14.0 erlaubt),
/// bringen Verschieben und Skalieren es nie weiter hinaus, als es schon ist.
/// Ecken und Griffe beziehen sich auf das ungedrehte Objekt: „oben links“ bleibt beim Drehen dieselbe Ecke des Bildes.</summary>
public static class ObjectGeometry
{
    /// <summary>So lang bleibt die längere Seite mindestens, damit das Objekt greifbar ist.</summary>
    public const double MinSide = 40;

    private const double SingleObjectShare = 0.7;
    private const double GridGap = 12;

    private static readonly ObjectCorner[] Corners = Enum.GetValues<ObjectCorner>();

    // --- Drehung ---

    /// <summary>Lage eines Punkts im ungedrehten Objekt (Seiteneinheiten, wie in bounds) auf dem Blatt.
    /// Gedreht wird um die Mitte von bounds.</summary>
    public static (double X, double Y) ToPage(ObjectBounds bounds, double rotation, double x, double y)
        => RotateAround(x, y, bounds.CenterX, bounds.CenterY, rotation);

    /// <summary>Umkehrung von ToPage: die Stelle im ungedrehten Objekt, die auf dem Blatt bei x, y liegt.</summary>
    public static (double X, double Y) ToLocal(ObjectBounds bounds, double rotation, double x, double y)
        => RotateAround(x, y, bounds.CenterX, bounds.CenterY, -rotation);

    /// <summary>Dreht einen Punkt um einen anderen, im Uhrzeigersinn auf dem Bildschirm (y zeigt nach unten).</summary>
    public static (double X, double Y) RotateAround(double x, double y, double centerX, double centerY, double degrees)
    {
        if (degrees == 0) return (x, y);
        var (sin, cos) = SinCos(degrees);
        double dx = x - centerX, dy = y - centerY;
        return (centerX + dx * cos - dy * sin, centerY + dx * sin + dy * cos);
    }

    /// <summary>Dreht eine Bewegung (ohne Drehpunkt).</summary>
    public static (double X, double Y) RotateVector(double dx, double dy, double degrees)
    {
        if (degrees == 0) return (dx, dy);
        var (sin, cos) = SinCos(degrees);
        return (dx * cos - dy * sin, dx * sin + dy * cos);
    }

    /// <summary>Genau 90°, 180° und 270° ohne Rundungsrest, damit gerade gedrehte Bilder exakt achsparallel bleiben.</summary>
    private static (double Sin, double Cos) SinCos(double degrees)
    {
        var normalized = NormalizeAngle(degrees);
        return normalized switch
        {
            0 => (0, 1),
            90 => (1, 0),
            180 => (0, -1),
            270 => (-1, 0),
            _ => Math.SinCos(normalized * Math.PI / 180),
        };
    }

    /// <summary>Winkel auf 0 bis unter 360 Grad.</summary>
    public static double NormalizeAngle(double degrees)
    {
        var result = degrees % 360;
        if (result < 0) result += 360;
        return result >= 360 ? 0 : result;
    }

    /// <summary>Die vier Ecken auf dem Blatt: oben links, oben rechts, unten rechts, unten links (des ungedrehten Objekts).</summary>
    public static (double X, double Y)[] CornerPoints(ObjectBounds bounds, double rotation) =>
    [
        ToPage(bounds, rotation, bounds.X, bounds.Y),
        ToPage(bounds, rotation, bounds.Right, bounds.Y),
        ToPage(bounds, rotation, bounds.Right, bounds.Bottom),
        ToPage(bounds, rotation, bounds.X, bounds.Bottom),
    ];

    /// <summary>Achsparalleles Rechteck um das gedrehte Objekt; ohne Drehung bounds selbst.</summary>
    public static ObjectBounds Extent(ObjectBounds bounds, double rotation)
    {
        if (rotation == 0) return bounds;
        var points = CornerPoints(bounds, rotation);
        double left = points.Min(p => p.X), top = points.Min(p => p.Y);
        return new ObjectBounds(left, top, points.Max(p => p.X) - left, points.Max(p => p.Y) - top);
    }

    public static ObjectBounds Extent(PageObject pageObject) => Extent(pageObject.Bounds, pageObject.Rotation);

    /// <summary>Liegt die Stelle auf dem sichtbaren, gedrehten Ausschnitt?</summary>
    public static bool Contains(ObjectBounds bounds, double rotation, double x, double y)
    {
        var (localX, localY) = ToLocal(bounds, rotation, x, y);
        return bounds.Contains(localX, localY);
    }

    public static bool Contains(PageObject pageObject, double x, double y) => Contains(pageObject.Bounds, pageObject.Rotation, x, y);

    // --- Verschieben und Skalieren ---

    public static ObjectBounds Move(ObjectBounds start, double dx, double dy, NotePage page) => Move(start, 0, dx, dy, page);

    /// <summary>Verschiebt um dx, dy. Ohne Überstand bleibt das Objekt ganz auf dem Blatt; ein vorhandener Überstand
    /// wird an keiner Seite größer. Ist das gedrehte Objekt breiter (höher) als das Blatt, darf es in dieser Richtung
    /// bewegt werden, solange es das Blatt ganz überdeckt.</summary>
    public static ObjectBounds Move(ObjectBounds start, double rotation, double dx, double dy, NotePage page)
    {
        var extent = Extent(start, rotation);
        var x = AllowedPosition(extent.X, extent.Width, page.Width, dx);
        var y = AllowedPosition(extent.Y, extent.Height, page.Height, dy);
        // Ohne Drehung ist der Umriss das Objekt selbst; so bleibt das Ergebnis genau wie vor 0.14.0.
        return rotation == 0 ? start with { X = x, Y = y } : start with { X = start.X + (x - extent.X), Y = start.Y + (y - extent.Y) };
    }

    /// <summary>Neue Lage einer Umrissseite nach der Verschiebung, begrenzt nach der Regel oben.</summary>
    private static double AllowedPosition(double position, double length, double available, double shift)
    {
        double lowest, highest;
        if (length <= available)
        {
            lowest = Math.Min(0, position);
            highest = Math.Max(available - length, position);
        }
        else
        {
            lowest = Math.Min(available - length, position);
            highest = Math.Max(0, position);
        }
        return Math.Clamp(position + shift, lowest, highest);
    }

    public static ObjectBounds Resize(ObjectBounds start, ObjectCorner corner, double dx, double dy, NotePage page)
        => Resize(start, 0, corner, dx, dy, page);

    /// <summary>Zieht eine Ecke um dx, dy (auf dem Blatt). Die gegenüberliegende Ecke bleibt liegen, die Drehung bleibt.</summary>
    public static ObjectBounds Resize(ObjectBounds start, double rotation, ObjectCorner corner, double dx, double dy, NotePage page)
    {
        var draggedIsRight = IsRight(corner);
        var draggedIsBottom = IsBottom(corner);
        (dx, dy) = RotateVector(dx, dy, -rotation);

        // Nur der Anteil der Bewegung entlang der Diagonale zählt.
        var wantedWidth = start.Width + (draggedIsRight ? dx : -dx);
        var wantedHeight = start.Height + (draggedIsBottom ? dy : -dy);
        var scale = (wantedWidth * start.Width + wantedHeight * start.Height)
                    / (start.Width * start.Width + start.Height * start.Height);

        var fixedLocal = (X: draggedIsRight ? start.X : start.Right, Y: draggedIsBottom ? start.Y : start.Bottom);
        var fixedPoint = ToPage(start, rotation, fixedLocal.X, fixedLocal.Y);
        var smallest = MinSide / Math.Max(start.Width, start.Height);
        var largest = LargestScale(Extent(start, rotation), fixedPoint, page);
        scale = Math.Min(Math.Max(scale, smallest), largest);

        // Um die feste Ecke skalieren: Die neue Mitte liegt auf der Strecke von der festen Ecke zur alten Mitte.
        var width = start.Width * scale;
        var height = start.Height * scale;
        var centerX = fixedPoint.X + (start.CenterX - fixedPoint.X) * scale;
        var centerY = fixedPoint.Y + (start.CenterY - fixedPoint.Y) * scale;
        // Ohne Drehung genau wie bisher rechnen, damit nichts an Rundung hängen bleibt.
        if (rotation == 0)
            return new ObjectBounds(draggedIsRight ? fixedPoint.X : fixedPoint.X - width, draggedIsBottom ? fixedPoint.Y : fixedPoint.Y - height, width, height);
        return new ObjectBounds(centerX - width / 2, centerY - height / 2, width, height);
    }

    /// <summary>Größter Faktor beim Skalieren um fixedPoint, bei dem keine Seite des Umrisses weiter über den Blattrand reicht
    /// als vorher (ohne Überstand: gar nicht). Beim Skalieren um einen Punkt wächst der Umriss linear mit dem Faktor.</summary>
    private static double LargestScale(ObjectBounds extent, (double X, double Y) fixedPoint, NotePage page)
    {
        var largest = double.PositiveInfinity;
        void Limit(double reach, double allowed)
        {
            // reach: Abstand der Umrissseite vom festen Punkt bei Faktor 1; allowed: höchstens erlaubter Abstand.
            if (reach > 1e-9) largest = Math.Min(largest, Math.Max(allowed, reach) / reach);
        }
        Limit(fixedPoint.X - extent.X, fixedPoint.X - Math.Min(0, extent.X));
        Limit(extent.Right - fixedPoint.X, Math.Max(page.Width, extent.Right) - fixedPoint.X);
        Limit(fixedPoint.Y - extent.Y, fixedPoint.Y - Math.Min(0, extent.Y));
        Limit(extent.Bottom - fixedPoint.Y, Math.Max(page.Height, extent.Bottom) - fixedPoint.Y);
        return largest;
    }

    // --- Griffe ---

    public static (double X, double Y) HandleCenter(ObjectBounds bounds, ObjectCorner corner, double radius, NotePage page)
        => HandleCenter(bounds, 0, corner, radius, page);

    /// <summary>Mitte eines Eckgriffs. An den Blatträndern rückt der Griff nach innen und bleibt ganz sichtbar.</summary>
    public static (double X, double Y) HandleCenter(ObjectBounds bounds, double rotation, ObjectCorner corner, double radius, NotePage page)
    {
        var point = ToPage(bounds, rotation, IsRight(corner) ? bounds.Right : bounds.X, IsBottom(corner) ? bounds.Bottom : bounds.Y);
        return KeepVisible(point, radius, page);
    }

    /// <summary>Hält einen Griff ganz auf dem Blatt; außerhalb wäre er nicht zu sehen und nicht zu greifen.</summary>
    public static (double X, double Y) KeepVisible((double X, double Y) point, double radius, NotePage page)
        => (Math.Clamp(point.X, radius, Math.Max(radius, page.Width - radius)),
            Math.Clamp(point.Y, radius, Math.Max(radius, page.Height - radius)));

    public static ObjectCorner? FindHandle(ObjectBounds bounds, double x, double y, double radius, double reach, NotePage page)
        => FindHandle(bounds, 0, x, y, radius, reach, page);

    /// <summary>Findet den Eckgriff unter dem Stift. Das innere Drittel des Objekts gehört immer
    /// zum Verschieben, sonst wären kleine Objekte nicht mehr zu bewegen.</summary>
    public static ObjectCorner? FindHandle(ObjectBounds bounds, double rotation, double x, double y, double radius, double reach, NotePage page)
    {
        var middle = new ObjectBounds(bounds.X + bounds.Width / 3, bounds.Y + bounds.Height / 3, bounds.Width / 3, bounds.Height / 3);
        var (localX, localY) = ToLocal(bounds, rotation, x, y);
        if (middle.Contains(localX, localY)) return null;

        ObjectCorner? nearest = null;
        var nearestDistance = reach;
        foreach (var corner in Corners)
        {
            var center = HandleCenter(bounds, rotation, corner, radius, page);
            var distance = Distance(x, y, center);
            if (distance > nearestDistance) continue;
            nearest = corner;
            nearestDistance = distance;
        }
        return nearest;
    }

    /// <summary>Mitte des Drehgriffs: distance über der Mitte der oberen Kante (des ungedrehten Bildes), senkrecht nach außen.
    /// Läge er dort neben dem Blatt, kommt er unter die untere Kante; liegt auch die daneben, rückt er nach innen.</summary>
    public static (double X, double Y) RotationHandleCenter(ObjectBounds bounds, double rotation, double distance, double radius, NotePage page)
    {
        var above = ToPage(bounds, rotation, bounds.CenterX, bounds.Y - distance);
        if (IsVisible(above, radius, page)) return above;
        var below = ToPage(bounds, rotation, bounds.CenterX, bounds.Bottom + distance);
        return IsVisible(below, radius, page) ? below : KeepVisible(above, radius, page);
    }

    private static bool IsVisible((double X, double Y) point, double radius, NotePage page)
        => point.X >= radius && point.Y >= radius && point.X <= page.Width - radius && point.Y <= page.Height - radius;

    /// <summary>Winkel der Stelle x, y von der Objektmitte aus, in Grad im Uhrzeigersinn; 0 heißt gerade nach oben.</summary>
    public static double PointerAngle(ObjectBounds bounds, double x, double y)
        => NormalizeAngle(Math.Atan2(x - bounds.CenterX, -(y - bounds.CenterY)) * 180 / Math.PI);

    public static double Distance(double x, double y, (double X, double Y) point) => Math.Sqrt(Math.Pow(x - point.X, 2) + Math.Pow(y - point.Y, 2));

    // --- Anordnen ---

    /// <summary>Verteilt neue Objekte ohne Überlappung auf einer Fläche: eines mittig, mehrere im Raster.</summary>
    public static IReadOnlyList<ObjectBounds> Arrange(IReadOnlyList<(double Width, double Height)> sizes, ObjectBounds area)
    {
        if (sizes.Count == 1)
        {
            var width = area.Width * SingleObjectShare;
            var height = area.Height * SingleObjectShare;
            var box = new ObjectBounds(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
            return [FitCentered(sizes[0], box)];
        }

        var columns = (int)Math.Ceiling(Math.Sqrt(sizes.Count));
        var rows = (int)Math.Ceiling(sizes.Count / (double)columns);
        var cellWidth = area.Width / columns;
        var cellHeight = area.Height / rows;
        var gap = Math.Min(GridGap, Math.Min(cellWidth, cellHeight) / 8);
        var result = new List<ObjectBounds>();
        for (var i = 0; i < sizes.Count; i++)
        {
            var cell = new ObjectBounds(
                area.X + i % columns * cellWidth + gap,
                area.Y + i / columns * cellHeight + gap,
                cellWidth - 2 * gap, cellHeight - 2 * gap);
            result.Add(FitCentered(sizes[i], cell));
        }
        return result;
    }

    private static ObjectBounds FitCentered((double Width, double Height) size, ObjectBounds box)
    {
        var scale = Math.Min(box.Width / size.Width, box.Height / size.Height);
        var width = size.Width * scale;
        var height = size.Height * scale;
        return new ObjectBounds(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    internal static bool IsRight(ObjectCorner corner) => corner is ObjectCorner.TopRight or ObjectCorner.BottomRight;
    internal static bool IsBottom(ObjectCorner corner) => corner is ObjectCorner.BottomLeft or ObjectCorner.BottomRight;
}

namespace Randnotiz.Core;

public enum ObjectCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Rechnet Verschieben, Skalieren und Anordnen aus. Objekte bleiben ganz auf dem Blatt
/// und behalten ihr Seitenverhältnis.</summary>
public static class ObjectGeometry
{
    /// <summary>So lang bleibt die längere Seite mindestens, damit das Objekt greifbar ist.</summary>
    public const double MinSide = 40;

    private const double SingleObjectShare = 0.7;
    private const double GridGap = 12;

    private static readonly ObjectCorner[] Corners = Enum.GetValues<ObjectCorner>();

    public static ObjectBounds Move(ObjectBounds start, double dx, double dy, NotePage page) => start with
    {
        X = KeepInside(start.X + dx, start.Width, page.Width),
        Y = KeepInside(start.Y + dy, start.Height, page.Height),
    };

    /// <summary>Zieht eine Ecke um dx, dy. Die gegenüberliegende Ecke bleibt liegen.</summary>
    public static ObjectBounds Resize(ObjectBounds start, ObjectCorner corner, double dx, double dy, NotePage page)
    {
        var draggedIsRight = IsRight(corner);
        var draggedIsBottom = IsBottom(corner);
        var fixedX = draggedIsRight ? start.X : start.Right;
        var fixedY = draggedIsBottom ? start.Y : start.Bottom;

        // Nur der Anteil der Bewegung entlang der Diagonale zählt.
        var wantedWidth = start.Width + (draggedIsRight ? dx : -dx);
        var wantedHeight = start.Height + (draggedIsBottom ? dy : -dy);
        var scale = (wantedWidth * start.Width + wantedHeight * start.Height)
                    / (start.Width * start.Width + start.Height * start.Height);

        var smallest = MinSide / Math.Max(start.Width, start.Height);
        var roomX = draggedIsRight ? page.Width - fixedX : fixedX;
        var roomY = draggedIsBottom ? page.Height - fixedY : fixedY;
        var largest = Math.Min(roomX / start.Width, roomY / start.Height);
        scale = Math.Min(Math.Max(scale, smallest), largest);

        var width = start.Width * scale;
        var height = start.Height * scale;
        return new ObjectBounds(
            draggedIsRight ? fixedX : fixedX - width,
            draggedIsBottom ? fixedY : fixedY - height,
            width, height);
    }

    /// <summary>Mitte eines Eckgriffs. An den Blatträndern rückt der Griff nach innen und bleibt ganz sichtbar.</summary>
    public static (double X, double Y) HandleCenter(ObjectBounds bounds, ObjectCorner corner, double radius, NotePage page)
        => (Math.Clamp(IsRight(corner) ? bounds.Right : bounds.X, radius, Math.Max(radius, page.Width - radius)),
            Math.Clamp(IsBottom(corner) ? bounds.Bottom : bounds.Y, radius, Math.Max(radius, page.Height - radius)));

    /// <summary>Findet den Eckgriff unter dem Stift. Das innere Drittel des Objekts gehört immer
    /// zum Verschieben, sonst wären kleine Objekte nicht mehr zu bewegen.</summary>
    public static ObjectCorner? FindHandle(ObjectBounds bounds, double x, double y, double radius, double reach, NotePage page)
    {
        var middle = new ObjectBounds(bounds.X + bounds.Width / 3, bounds.Y + bounds.Height / 3, bounds.Width / 3, bounds.Height / 3);
        if (middle.Contains(x, y)) return null;

        ObjectCorner? nearest = null;
        var nearestDistance = reach;
        foreach (var corner in Corners)
        {
            var center = HandleCenter(bounds, corner, radius, page);
            var distance = Math.Sqrt(Math.Pow(x - center.X, 2) + Math.Pow(y - center.Y, 2));
            if (distance > nearestDistance) continue;
            nearest = corner;
            nearestDistance = distance;
        }
        return nearest;
    }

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

    private static double KeepInside(double position, double length, double available)
        => Math.Clamp(position, 0, Math.Max(0, available - length));

    private static bool IsRight(ObjectCorner corner) => corner is ObjectCorner.TopRight or ObjectCorner.BottomRight;
    private static bool IsBottom(ObjectCorner corner) => corner is ObjectCorner.BottomLeft or ObjectCorner.BottomRight;
}

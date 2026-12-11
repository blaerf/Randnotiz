namespace Randnotiz.Core;

/// <summary>Griffe des Zuschneiderahmens; Inside verschiebt den Ausschnitt über das Bild.</summary>
public enum CropHandle { TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left, Inside }

/// <summary>Zuschneiden eingefügter Bilder (ab 0.14.0). Der Ausschnitt wird im ungedrehten Bild bearbeitet und dreht sich mit ihm.
/// Das Bild bleibt dabei auf dem Blatt liegen, wo es ist: Nur der sichtbare Teil ändert sich, kein Bildpunkt wandert.</summary>
public static class ImageCropping
{
    /// <summary>So lang bleibt jede Seite des Ausschnitts mindestens (Seiteneinheiten), damit er sichtbar und greifbar bleibt.
    /// Ist das ganze Bild in einer Richtung kleiner, gilt dessen Maß.</summary>
    public const double MinSide = 20;

    private static readonly CropHandle[] Handles = Enum.GetValues<CropHandle>().Where(h => h != CropHandle.Inside).ToArray();

    /// <summary>Das ganze Bild im ungedrehten Rahmen des Objekts (Seiteneinheiten). Gedreht wird es wie das Objekt
    /// um die Mitte von pageObject.Bounds, nicht um seine eigene Mitte.</summary>
    public static ObjectBounds FullImage(PageObject pageObject)
    {
        var crop = pageObject.Visible;
        var width = pageObject.Bounds.Width / crop.Width;
        var height = pageObject.Bounds.Height / crop.Height;
        return new ObjectBounds(pageObject.Bounds.X - crop.X * width, pageObject.Bounds.Y - crop.Y * height, width, height);
    }

    /// <summary>Der Ausschnitt crop im selben Rahmen wie FullImage.</summary>
    public static ObjectBounds CropArea(ObjectBounds fullImage, ObjectCrop crop)
        => new(fullImage.X + crop.X * fullImage.Width, fullImage.Y + crop.Y * fullImage.Height, crop.Width * fullImage.Width, crop.Height * fullImage.Height);

    /// <summary>Dasselbe Bild mit anderem Ausschnitt. Alles, was vorher und nachher sichtbar ist, bleibt an seiner Stelle auf dem Blatt;
    /// Drehung und Maßstab bleiben. Der ganze Ausschnitt wird als „kein Ausschnitt“ gespeichert.</summary>
    public static PageObject WithCrop(PageObject pageObject, ObjectCrop crop)
    {
        if (!crop.IsValid) throw new ArgumentException("Ungültiger Ausschnitt.", nameof(crop));
        var full = FullImage(pageObject);
        var area = CropArea(full, crop);
        var center = ObjectGeometry.ToPage(pageObject.Bounds, pageObject.Rotation, area.CenterX, area.CenterY);
        return pageObject with
        {
            Bounds = new ObjectBounds(center.X - area.Width / 2, center.Y - area.Height / 2, area.Width, area.Height),
            Crop = IsFull(crop) ? null : crop,
        };
    }

    private static bool IsFull(ObjectCrop crop) => crop.X <= 0 && crop.Y <= 0 && crop.Right >= 1 && crop.Bottom >= 1;

    /// <summary>Zieht einen Griff um localDx, localDy (im ungedrehten Bild, Seiteneinheiten). Gerechnet wird immer vom Ausschnitt
    /// beim Aufsetzen aus. pixels: Größe des Bildes in Bildpunkten; die Kanten landen dann auf ganzen Bildpunkten,
    /// so zeigen Bildschirm und PDF genau denselben Ausschnitt.</summary>
    public static ObjectCrop Drag(ObjectCrop start, CropHandle handle, double localDx, double localDy, ObjectBounds fullImage, (int Width, int Height)? pixels)
    {
        var (left, right) = DragAxis(start.X, start.Right, localDx / fullImage.Width, MinShare(fullImage.Width), pixels?.Width,
            moveStart: handle is CropHandle.TopLeft or CropHandle.Left or CropHandle.BottomLeft or CropHandle.Inside,
            moveEnd: handle is CropHandle.TopRight or CropHandle.Right or CropHandle.BottomRight or CropHandle.Inside);
        var (top, bottom) = DragAxis(start.Y, start.Bottom, localDy / fullImage.Height, MinShare(fullImage.Height), pixels?.Height,
            moveStart: handle is CropHandle.TopLeft or CropHandle.Top or CropHandle.TopRight or CropHandle.Inside,
            moveEnd: handle is CropHandle.BottomLeft or CropHandle.Bottom or CropHandle.BottomRight or CropHandle.Inside);
        return new ObjectCrop(left, top, right - left, bottom - top);
    }

    private static double MinShare(double fullLength) => Math.Min(1, MinSide / fullLength);

    /// <summary>Eine Richtung: Anfang und Ende als Anteil 0..1. Beide zusammen verschieben den Ausschnitt, ohne seine Größe zu ändern.</summary>
    private static (double Start, double End) DragAxis(double start, double end, double shift, double minLength, int? pixels, bool moveStart, bool moveEnd)
    {
        if (moveStart && moveEnd)
        {
            var length = end - start;
            var newStart = Snap(Math.Clamp(start + shift, 0, 1 - length), pixels);
            return (newStart, Math.Min(1, newStart + length));
        }
        if (pixels is { } count) minLength = Math.Max(minLength, 1.0 / count);
        if (moveStart) return (Snap(Math.Clamp(start + shift, 0, end - minLength), pixels, upTo: end - minLength), end);
        if (moveEnd) return (start, Snap(Math.Clamp(end + shift, start + minLength, 1), pixels, from: start + minLength));
        return (start, end);
    }

    /// <summary>Auf den nächsten ganzen Bildpunkt, ohne die Grenzen zu verletzen.</summary>
    private static double Snap(double share, int? pixels, double from = 0, double upTo = 1)
    {
        if (pixels is not { } count || count <= 0) return share;
        var snapped = Math.Round(share * count) / count;
        if (snapped < from) snapped = Math.Ceiling(from * count - 1e-9) / count;
        if (snapped > upTo) snapped = Math.Floor(upTo * count + 1e-9) / count;
        return Math.Clamp(snapped, 0, 1);
    }

    /// <summary>Mitte eines Griffs auf dem Blatt. fullImage, pivot und rotation stammen vom Bild beim Beginn des Zuschneidens.</summary>
    public static (double X, double Y) HandleCenter(ObjectBounds fullImage, ObjectBounds pivot, double rotation, ObjectCrop crop, CropHandle handle)
    {
        var area = CropArea(fullImage, crop);
        var x = handle switch
        {
            CropHandle.TopLeft or CropHandle.Left or CropHandle.BottomLeft => area.X,
            CropHandle.TopRight or CropHandle.Right or CropHandle.BottomRight => area.Right,
            _ => area.CenterX,
        };
        var y = handle switch
        {
            CropHandle.TopLeft or CropHandle.Top or CropHandle.TopRight => area.Y,
            CropHandle.BottomLeft or CropHandle.Bottom or CropHandle.BottomRight => area.Bottom,
            _ => area.CenterY,
        };
        return ObjectGeometry.ToPage(pivot, rotation, x, y);
    }

    /// <summary>Der Griff unter dem Stift (Ecken vor Kanten bei gleichem Abstand), sonst Inside, wenn die Stelle im Ausschnitt liegt.
    /// handleAt rechnet die Griffmitte so, wie sie angezeigt wird (am Blattrand nach innen gerückt).</summary>
    public static CropHandle? FindHandle(ObjectBounds fullImage, ObjectBounds pivot, double rotation, ObjectCrop crop, double x, double y, double reach,
        Func<(double X, double Y), (double X, double Y)> handleAt)
    {
        CropHandle? nearest = null;
        var nearestDistance = reach;
        foreach (var handle in Handles)
        {
            var distance = ObjectGeometry.Distance(x, y, handleAt(HandleCenter(fullImage, pivot, rotation, crop, handle)));
            if (distance >= nearestDistance) continue;
            nearest = handle;
            nearestDistance = distance;
        }
        if (nearest is not null) return nearest;
        var (localX, localY) = ObjectGeometry.ToLocal(pivot, rotation, x, y);
        return CropArea(fullImage, crop).Contains(localX, localY) ? CropHandle.Inside : null;
    }

    /// <summary>Ausschnitt in ganzen Bildpunkten (links, oben, Breite, Höhe), mindestens 1 × 1. Für Bildschirm und PDF gleich.</summary>
    public static (int X, int Y, int Width, int Height) PixelArea(ObjectCrop crop, int width, int height)
    {
        var left = Math.Clamp((int)Math.Round(crop.X * width), 0, width - 1);
        var top = Math.Clamp((int)Math.Round(crop.Y * height), 0, height - 1);
        var right = Math.Clamp((int)Math.Round(crop.Right * width), left + 1, width);
        var bottom = Math.Clamp((int)Math.Round(crop.Bottom * height), top + 1, height);
        return (left, top, right - left, bottom - top);
    }
}

/// <summary>Drehen mit dem Drehgriff (ab 0.14.0). Jeder Winkel ist erreichbar; bei 0°, 90°, 180° und 270° rastet das Bild ein.
/// Einrasten: Liegt der Griffwinkel höchstens SnapRange von einer Raststellung entfernt, steht das Bild genau dort.
/// Wer weiterdreht, löst es; dieselbe Raststellung greift danach erst wieder, wenn der Griff einmal mehr als RearmRange
/// davon entfernt war. So lassen sich auch Winkel dicht neben einer Raststellung einstellen (etwa 2° oder 88°):
/// über die Raststellung hinaus drehen und zurück.
/// Ab 0.16.0 auch für das Lineal mit anderem Raster (15°) und engeren Grenzen (<see cref="RulerGeometry"/>).</summary>
public sealed class RotationDrag
{
    public const double SnapRange = 5;
    public const double RearmRange = 10;

    private readonly double _step, _snapRange, _rearmRange;
    private readonly double _startRotation;
    private double _lastPointer;
    private double _turned;
    private double? _disarmed;

    /// <param name="rotation">Drehung des Bildes beim Aufsetzen.</param>
    /// <param name="pointerAngle">Winkel des Stifts um die Bildmitte beim Aufsetzen (ObjectGeometry.PointerAngle).</param>
    /// <param name="step">Abstand der Raststellungen in Grad (Bilder 90°, Lineal 15°).</param>
    public RotationDrag(double rotation, double pointerAngle, double step = 90, double snapRange = SnapRange, double rearmRange = RearmRange)
    {
        (_step, _snapRange, _rearmRange) = (step, snapRange, rearmRange);
        _startRotation = ObjectGeometry.NormalizeAngle(rotation);
        _lastPointer = pointerAngle;
        Angle = _startRotation;
        // Ein Bild knapp neben einer Raststellung (im Rastbereich) soll sich fein nachstellen lassen, ohne beim Aufsetzen dorthin zu springen.
        var nearest = NearestStop(_startRotation);
        var distance = Math.Abs(Difference(_startRotation, nearest));
        IsSnapped = distance <= 1e-9;
        if (!IsSnapped && distance <= _snapRange) _disarmed = nearest;
    }

    /// <summary>Angezeigte Drehung, 0 bis unter 360.</summary>
    public double Angle { get; private set; }

    /// <summary>Steht das Bild gerade auf einer Raststellung?</summary>
    public bool IsSnapped { get; private set; }

    /// <summary>Neuer Stiftwinkel; liefert die neue Drehung. Mehrere Umdrehungen werden mitgezählt, damit nichts springt.</summary>
    public double Update(double pointerAngle)
    {
        _turned += Difference(pointerAngle, _lastPointer);
        _lastPointer = pointerAngle;
        var free = ObjectGeometry.NormalizeAngle(_startRotation + _turned);

        if (_disarmed is { } disarmed && Math.Abs(Difference(free, disarmed)) > _rearmRange) _disarmed = null;
        var stop = NearestStop(free);
        var near = Math.Abs(Difference(free, stop)) <= _snapRange;
        if (near && stop != _disarmed)
        {
            Angle = stop;
            IsSnapped = true;
            return Angle;
        }
        // Über die Raststellung hinaus gedreht: gelöst, bis der Griff weit genug weg war.
        if (IsSnapped && !near) _disarmed = NearestStop(Angle);
        IsSnapped = false;
        Angle = free;
        return Angle;
    }

    private double NearestStop(double angle) => ObjectGeometry.NormalizeAngle(Math.Round(angle / _step) * _step);

    /// <summary>a − b auf −180 bis 180 Grad.</summary>
    private static double Difference(double a, double b)
    {
        var d = (a - b) % 360;
        if (d > 180) d -= 360;
        if (d <= -180) d += 360;
        return d;
    }
}

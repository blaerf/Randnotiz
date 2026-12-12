using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeichnet im Objektmodus die Rahmen aller Objekte, die Eckgriffe und den Drehgriff des gewählten
/// und beim Zuschneiden den Ausschnittrahmen. Die Größen gelten auf dem Bildschirm und bleiben bei jeder Vergrößerung gleich.
/// Nichts davon gehört zur Notiz: Vorschau und PDF zeigen es nie.</summary>
internal sealed class ObjectHandles : FrameworkElement
{
    public const double HandleRadius = 14;
    /// <summary>So weit neben der Griffmitte darf der Stift aufsetzen.</summary>
    public const double HandleReach = 28;
    /// <summary>Drehgriff (ab 0.14.0): etwas größer als die Eckgriffe und deutlich vom Bild abgesetzt.</summary>
    public const double RotationRadius = 16, RotationDistance = 44;
    /// <summary>Griffe des Zuschneiderahmens.</summary>
    public const double CropHandleRadius = 15;

    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x00, 0x5F, 0xB8));
    /// <summary>Legt sich beim Zuschneiden über die ausgeblendeten Teile; sie bleiben erkennbar.</summary>
    private static readonly Brush Hidden = new SolidColorBrush(Color.FromArgb(0xA6, 0x30, 0x30, 0x30));
    private static readonly Geometry RotateIcon = Geometry.Parse("M19.5,12 A7.5,7.5 0 1 1 16.8,6.2 M18,2.5 V7 H13.5");

    private readonly ObjectEditing _editing;

    public ObjectHandles(ObjectEditing editing)
    {
        _editing = editing;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (!_editing.IsActive || _editing.Page is not { } page) return;
        var pixel = 1 / _editing.Zoom;
        var outline = new Pen(Accent, 1.5 * pixel) { DashStyle = new DashStyle([4, 4], 0) };
        var selectedOutline = new Pen(Accent, 3 * pixel);
        foreach (var pageObject in page.Objects)
        {
            if (_editing.IsCropping && pageObject.Id == _editing.SelectedId) continue;
            var shown = _editing.Shown(pageObject);
            drawing.DrawGeometry(null, pageObject.Id == _editing.SelectedId ? selectedOutline : outline, Polygon(ObjectGeometry.CornerPoints(shown.Bounds, shown.Rotation)));
        }

        if (_editing.IsCropping)
        {
            DrawCrop(drawing, pixel);
            return;
        }
        if (_editing.Selected is not { } selected) return;
        var current = _editing.Shown(selected);
        var radius = HandleRadius * pixel;
        foreach (var corner in Enum.GetValues<ObjectCorner>())
        {
            var (x, y) = ObjectGeometry.HandleCenter(current.Bounds, current.Rotation, corner, radius, page);
            drawing.DrawEllipse(Brushes.White, selectedOutline, new Point(x, y), radius - 1.5 * pixel, radius - 1.5 * pixel);
        }
        if (_editing.RotationHandle() is { } handle) DrawRotationHandle(drawing, current, handle, pixel, selectedOutline);
    }

    /// <summary>Kreis mit Drehpfeil, mit einer Linie zur Kante verbunden. Beim Drehen steht der Winkel daneben.</summary>
    private void DrawRotationHandle(DrawingContext drawing, PageObject shown, (double X, double Y) handle, double pixel, Pen pen)
    {
        var center = new Point(handle.X, handle.Y);
        var bounds = shown.Bounds;
        // Die Linie führt zur näheren der beiden Kantenmitten (oben oder unten), je nachdem, wo der Griff sitzt.
        var top = ObjectGeometry.ToPage(bounds, shown.Rotation, bounds.CenterX, bounds.Y);
        var bottom = ObjectGeometry.ToPage(bounds, shown.Rotation, bounds.CenterX, bounds.Bottom);
        var edge = ObjectGeometry.Distance(handle.X, handle.Y, top) <= ObjectGeometry.Distance(handle.X, handle.Y, bottom) ? top : bottom;
        drawing.DrawLine(new Pen(Accent, 2 * pixel), new Point(edge.X, edge.Y), center);

        var radius = RotationRadius * pixel;
        drawing.DrawEllipse(_editing.IsRotating ? Accent : Brushes.White, pen, center, radius - 1.5 * pixel, radius - 1.5 * pixel);
        var icon = RotateIcon.Clone();
        var iconScale = 0.85 * radius * 2 / 24;
        var transform = new TransformGroup();
        transform.Children.Add(new TranslateTransform(-12, -12));
        transform.Children.Add(new ScaleTransform(iconScale, iconScale));
        transform.Children.Add(new TranslateTransform(center.X, center.Y));
        icon.Transform = transform;
        drawing.DrawGeometry(null, new Pen(_editing.IsRotating ? Brushes.White : Accent, 2 * pixel) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, icon);

        if (_editing.IsRotating) DrawAngle(drawing, center, radius, shown.Rotation, pixel);
    }

    /// <summary>Winkelanzeige neben dem Drehgriff: ganze Grad, auf dem Bildschirm immer gleich groß.</summary>
    private void DrawAngle(DrawingContext drawing, Point handle, double radius, double rotation, double pixel)
    {
        var text = new FormattedText(Math.Round(rotation) % 360 + "°", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 18 * pixel, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var padding = 6 * pixel;
        var box = new Rect(handle.X + radius + 6 * pixel, handle.Y - text.Height / 2 - padding / 2, text.Width + 2 * padding, text.Height + padding);
        // Am rechten Blattrand steht der Winkel links vom Griff.
        if (box.Right > ActualWidth) box.X = handle.X - radius - 6 * pixel - box.Width;
        drawing.DrawRoundedRectangle(Accent, null, box, 4 * pixel, 4 * pixel);
        drawing.DrawText(text, new Point(box.X + padding, box.Y + padding / 2));
    }

    /// <summary>Zuschneiden: ausgeblendete Teile abgedunkelt, Ausschnitt mit kräftigem Rahmen, große Griffe an Ecken und Kanten.</summary>
    private void DrawCrop(DrawingContext drawing, double pixel)
    {
        if (_editing.CropFullImage is not { } full || _editing.CropPivot is not { } pivot || _editing.CropArea is not { } crop) return;
        var rotation = _editing.CropRotation;
        var area = ImageCropping.CropArea(full, crop);
        var shade = new GeometryGroup { FillRule = FillRule.EvenOdd };
        shade.Children.Add(Polygon(Corners(full, pivot, rotation)));
        shade.Children.Add(Polygon(Corners(area, pivot, rotation)));
        drawing.DrawGeometry(Hidden, null, shade);
        drawing.DrawGeometry(null, new Pen(Brushes.White, 1.5 * pixel) { DashStyle = new DashStyle([4, 4], 0) }, Polygon(Corners(full, pivot, rotation)));
        drawing.DrawGeometry(null, new Pen(Brushes.White, 5 * pixel), Polygon(Corners(area, pivot, rotation)));
        drawing.DrawGeometry(null, new Pen(Accent, 3 * pixel), Polygon(Corners(area, pivot, rotation)));

        var radius = CropHandleRadius * pixel;
        var pen = new Pen(Accent, 3 * pixel);
        foreach (var handle in Enum.GetValues<CropHandle>().Where(h => h != CropHandle.Inside))
        {
            var (x, y) = _editing.CropHandleCenter(handle);
            var isCorner = handle is CropHandle.TopLeft or CropHandle.TopRight or CropHandle.BottomLeft or CropHandle.BottomRight;
            if (isCorner) drawing.DrawEllipse(Brushes.White, pen, new Point(x, y), radius - 1.5 * pixel, radius - 1.5 * pixel);
            else DrawEdgeHandle(drawing, handle, new Point(x, y), radius, rotation, pen);
        }
    }

    /// <summary>Kantengriff als Balken entlang der Kante, damit er sich von den runden Eckgriffen unterscheidet.</summary>
    private static void DrawEdgeHandle(DrawingContext drawing, CropHandle handle, Point center, double radius, double rotation, Pen pen)
    {
        var alongX = handle is CropHandle.Top or CropHandle.Bottom;
        var size = alongX ? new Size(radius * 2.6, radius * 1.2) : new Size(radius * 1.2, radius * 2.6);
        drawing.PushTransform(new RotateTransform(rotation, center.X, center.Y));
        drawing.DrawRoundedRectangle(Brushes.White, pen, new Rect(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height), radius * 0.5, radius * 0.5);
        drawing.Pop();
    }

    private static (double X, double Y)[] Corners(ObjectBounds rect, ObjectBounds pivot, double rotation) =>
    [
        ObjectGeometry.ToPage(pivot, rotation, rect.X, rect.Y),
        ObjectGeometry.ToPage(pivot, rotation, rect.Right, rect.Y),
        ObjectGeometry.ToPage(pivot, rotation, rect.Right, rect.Bottom),
        ObjectGeometry.ToPage(pivot, rotation, rect.X, rect.Bottom),
    ];

    private static StreamGeometry Polygon((double X, double Y)[] points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: true, isClosed: true);
            context.PolyLineTo([.. points.Skip(1).Select(p => new Point(p.X, p.Y))], isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }
}

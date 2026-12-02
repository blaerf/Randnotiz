using System.Windows;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeichnet im Objektmodus die Rahmen aller Objekte und die Eckgriffe des gewählten.
/// Die Größen gelten auf dem Bildschirm und bleiben bei jeder Vergrößerung gleich.</summary>
internal sealed class ObjectHandles : FrameworkElement
{
    public const double HandleRadius = 14;
    /// <summary>So weit neben der Griffmitte darf der Stift aufsetzen.</summary>
    public const double HandleReach = 28;

    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x05, 0x69, 0x5F));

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
            var isSelected = pageObject.Id == _editing.SelectedId;
            drawing.DrawRectangle(null, isSelected ? selectedOutline : outline, ToRect(_editing.ShownBounds(pageObject)));
        }

        if (_editing.Selected is not { } selected) return;
        var radius = HandleRadius * pixel;
        foreach (var corner in Enum.GetValues<ObjectCorner>())
        {
            var (x, y) = ObjectGeometry.HandleCenter(_editing.ShownBounds(selected), corner, radius, page);
            drawing.DrawEllipse(Brushes.White, selectedOutline, new Point(x, y), radius - 1.5 * pixel, radius - 1.5 * pixel);
        }
    }

    private static Rect ToRect(ObjectBounds bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
}

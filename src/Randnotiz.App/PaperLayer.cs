using System.Windows;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeichnet das Papiermuster der Seite als unterste Ebene, unter Objekten und Handschrift.
/// Die Formen kommen aus PaperDrawing, genau wie in Vorschau und PDF. Sie sind in Seiteneinheiten angegeben
/// und werden mit dem Blatt gezoomt; die Abstände auf der Seite bleiben dabei gleich.</summary>
public sealed class PaperLayer : FrameworkElement
{
    private static readonly Brush LineBrush = Frozen(PaperDrawing.LineArgb), DotBrush = Frozen(PaperDrawing.DotArgb);
    private (PaperPattern Paper, bool Imported, double Width, double Height)? _shown;
    private Geometry? _lines, _dots;

    public PaperLayer() => IsHitTestVisible = false;

    /// <summary>Muster der Seite anzeigen. Baut die Formen nur neu, wenn sich Muster oder Seitengröße geändert haben.</summary>
    public void Show(NotePage? page)
    {
        var wanted = page is null ? ((PaperPattern, bool, double, double)?)null : (page.Paper, page.Background is not null, page.Width, page.Height);
        if (wanted == _shown) return;
        _shown = wanted;
        var drawing = page is null ? PaperDrawing.Empty : PaperDrawing.For(page);
        _lines = drawing.Lines.Count == 0 ? null : Lines(drawing.Lines);
        _dots = drawing.Dots.Count == 0 ? null : Dots(drawing.Dots);
        InvalidateVisual();
    }

    private static Geometry Lines(IReadOnlyList<PaperRect> lines)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
            foreach (var r in lines)
            {
                context.BeginFigure(new Point(r.X, r.Y), isFilled: true, isClosed: true);
                context.PolyLineTo([new(r.X + r.Width, r.Y), new(r.X + r.Width, r.Y + r.Height), new(r.X, r.Y + r.Height)], isStroked: false, isSmoothJoin: false);
            }
        geometry.Freeze();
        return geometry;
    }

    private static Geometry Dots(IReadOnlyList<(double X, double Y)> dots)
    {
        var geometry = new StreamGeometry();
        var radius = PaperDrawing.DotRadius;
        var size = new Size(radius, radius);
        using (var context = geometry.Open())
            foreach (var (x, y) in dots)
            {
                // Zwei Halbkreise ergeben einen Kreis.
                context.BeginFigure(new Point(x - radius, y), isFilled: true, isClosed: true);
                context.ArcTo(new Point(x + radius, y), size, 0, false, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
                context.ArcTo(new Point(x - radius, y), size, 0, false, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
            }
        geometry.Freeze();
        return geometry;
    }

    private static Brush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(InkSurface.ToColor(argb));
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_lines is not null) dc.DrawGeometry(LineBrush, null, _lines);
        if (_dots is not null) dc.DrawGeometry(DotBrush, null, _dots);
    }
}

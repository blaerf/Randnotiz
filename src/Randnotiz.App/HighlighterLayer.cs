using System.Windows;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeichnet die Textmarker unter die übrige Schrift. Alle Textmarker gleicher Farbe und Deckkraft
/// sind eine gemeinsame Fläche und dunkeln sich nie gegenseitig ab, auch nicht Reste nach dem Radieren.
/// Die Form kommt aus StrokeOutline, also genau wie in Vorschau und PDF.</summary>
public sealed class HighlighterLayer : FrameworkElement
{
    private IReadOnlyList<InkStroke> _strokes = [];
    private readonly List<(Brush Brush, Geometry Area)> _layers = [];

    public HighlighterLayer() => IsHitTestVisible = false;

    /// <summary>Übernimmt die Textmarker der Seite. Baut die Flächen nur neu, wenn sich etwas geändert hat.</summary>
    public void Show(IReadOnlyList<InkStroke> highlighters)
    {
        if (highlighters.SequenceEqual(_strokes, ReferenceEqualityComparer.Instance)) return;
        _strokes = highlighters;
        _layers.Clear();
        foreach (var layer in InkTools.DrawingLayers(highlighters))
        {
            var brush = new SolidColorBrush(InkSurface.ToColor(layer.Argb));
            brush.Freeze();
            _layers.Add((brush, Area(layer)));
        }
        InvalidateVisual();
    }

    private static Geometry Area(InkLayer layer)
    {
        var area = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var context = area.Open())
        {
            foreach (var polygon in layer.Polygons())
            {
                context.BeginFigure(new Point(polygon[0].X, polygon[0].Y), isFilled: true, isClosed: true);
                context.PolyLineTo([.. polygon.Skip(1).Select(p => new Point(p.X, p.Y))], isStroked: false, isSmoothJoin: false);
            }
        }
        area.Freeze();
        return area;
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var (brush, area) in _layers) dc.DrawGeometry(brush, null, area);
    }
}

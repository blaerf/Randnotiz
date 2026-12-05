using System.Windows;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeigt beim Auswählen die Lasso-Linie und danach den Rahmen um die gewählten Striche.
/// Nur Anzeige: nichts davon ist Teil der Notiz, der Vorschau oder des PDFs.
/// Linienstärken gelten auf dem Bildschirm und bleiben bei jeder Vergrößerung gleich.</summary>
internal sealed class SelectionLayer : FrameworkElement
{
    /// <summary>Abstand des Rahmens um die Striche, in Bildschirmpunkten. Innerhalb des Rahmens greift der Stift die Auswahl.</summary>
    public const double FramePadding = 12;

    private static readonly Color AccentColor = Color.FromRgb(0x05, 0x69, 0x5F);
    private static readonly Brush Accent = Frozen(new SolidColorBrush(AccentColor));
    private static readonly Brush Tint = Frozen(new SolidColorBrush(Color.FromArgb(0x14, 0x05, 0x69, 0x5F)));

    private IReadOnlyList<Point> _lasso = [];
    private Rect? _frame;
    private double _zoom = 1;

    public SelectionLayer() => IsHitTestVisible = false;

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public void ShowLasso(IReadOnlyList<Point> points)
    {
        _lasso = points;
        InvalidateVisual();
    }

    /// <summary>Rahmen um die sichtbare Ausdehnung der Auswahl; null blendet ihn aus.</summary>
    public void ShowFrame(ObjectBounds? strokes)
    {
        _frame = strokes is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null;
        InvalidateVisual();
    }

    /// <summary>Der angezeigte Rahmen samt Abstand, in Seiteneinheiten.</summary>
    public Rect? Frame => _frame is { } f ? Inflated(f) : null;

    public void SetZoom(double zoom)
    {
        _zoom = zoom;
        InvalidateVisual();
    }

    private Rect Inflated(Rect r)
    {
        r.Inflate(FramePadding / _zoom, FramePadding / _zoom);
        return r;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var pixel = 1 / _zoom;
        if (_lasso.Count > 1)
        {
            var line = new StreamGeometry();
            using (var context = line.Open())
            {
                context.BeginFigure(_lasso[0], isFilled: false, isClosed: false);
                context.PolyLineTo([.. _lasso.Skip(1)], isStroked: true, isSmoothJoin: true);
            }
            // Weiß darunter, damit die Linie auf dunkler Schrift und auf Bildern sichtbar bleibt
            drawing.DrawGeometry(null, new Pen(Brushes.White, 4 * pixel) { LineJoin = PenLineJoin.Round }, line);
            drawing.DrawGeometry(null, new Pen(Accent, 2 * pixel) { DashStyle = new DashStyle([3, 2], 0), LineJoin = PenLineJoin.Round }, line);
        }
        if (Frame is { } frame)
        {
            drawing.DrawRectangle(Tint, new Pen(Brushes.White, 5 * pixel), frame);
            drawing.DrawRectangle(null, new Pen(Accent, 2.5 * pixel) { DashStyle = new DashStyle([4, 2], 0) }, frame);
        }
    }
}

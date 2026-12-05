using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Randnotiz.Core;
using G = Randnotiz.Core.WheelGeometry;

namespace Randnotiz.App;

/// <summary>Rundes Werkzeugrad des Whiteboard Mode (ab 0.13.0). Aufbau und Maße stehen in <see cref="WheelGeometry"/>.
/// Das Rad zeichnet sich selbst und wertet Stift und Maus selbst aus: Ein Tipp zählt beim Abheben, wenn er dort endet,
/// wo er begann (wie bei einem Knopf); der Bogenregler folgt dem Stift schon beim Aufsetzen und Ziehen.
/// Finger und Handballen bewirken nichts (das regelt <see cref="WhiteboardOverlay"/>).
/// Das Rad weiß nichts von Notizen; es zeigt Werte an und meldet, was angetippt wurde.</summary>
public sealed class ToolWheel : FrameworkElement
{
    public const double Size = 2 * G.Radius;
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static readonly IReadOnlyList<(WheelTool Tool, string Name, string Icon)> Tools =
    [
        (WheelTool.Pen, "Stift", "IconPen"), (WheelTool.Pencil, "Bleistift", "IconPencil"), (WheelTool.Fountain, "Füller", "IconFountain"),
        (WheelTool.Highlighter, "Textmarker", "IconMarker"), (WheelTool.Eraser, "Radierer", "IconEraser"), (WheelTool.Lasso, "Auswählen", "IconLasso"),
    ];

    private IReadOnlyList<(uint Rgb, string Name)> _colors = [];
    private WheelTool _tool;
    private InkKind? _kind;
    private ToolSetting? _setting;
    private bool _detailsOpen;
    /// <summary>Wo der laufende Tipp aufgesetzt hat; null: kein Tipp.</summary>
    private WheelHit? _press;
    private bool _draggingArc;

    public event Action<WheelTool>? ToolChosen;
    public event Action<uint>? ColorChosen;
    /// <summary>Neue Strichstärke in mm, vom Bogenregler oder einer Stufe.</summary>
    public event Action<double>? WidthChosen;
    public event Action? CenterTapped, CloseTapped;

    public ToolWheel()
    {
        Width = Height = Size;
        Focusable = false;
        Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.28 };
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        AutomationProperties.SetName(this, "Werkzeugrad");
    }

    public WheelTool Tool => _tool;
    public bool DetailsOpen => _detailsOpen;
    /// <summary>Angezeigte Werte; null bei Radierer und Auswählen.</summary>
    public ToolSetting? Setting => _setting;

    /// <summary>Das Rad zeigt die neun Farben der Werkzeugmenüs; Rgb ohne Deckkraft.</summary>
    public void SetColors(IReadOnlyList<(uint Rgb, string Name)> colors)
    {
        _colors = colors;
        InvalidateVisual();
    }

    /// <summary>Zeigt das aktive Werkzeug. Für Radierer und Auswählen ist <paramref name="setting"/> null: Farben, Stärken und Mitte sind dann gesperrt.</summary>
    public void Show(WheelTool tool, InkKind? kind, ToolSetting? setting, bool detailsOpen)
    {
        (_tool, _kind, _setting, _detailsOpen) = (tool, kind, setting, detailsOpen);
        InvalidateVisual();
    }

    /// <summary>Name der Farbe, wie im Menü; eine Farbe, die es dort nicht gibt (etwa aus einer Datei), heißt „Eigene Farbe“.</summary>
    public string ColorName(uint rgb) => _colors.FirstOrDefault(c => c.Rgb == (rgb & 0xFFFFFF)).Name ?? "Eigene Farbe";

    public static string Millimetres(double mm) => mm.ToString("0.0", German) + " mm";

    // --- Stellen für Tests und Platzierung (Koordinaten im Rad, Maßstab 1) ---

    private static Point Spot(double angle, double radius)
    {
        var (x, y) = G.PointAt(angle, radius);
        return new Point(G.Radius + x, G.Radius + y);
    }

    public static Point CenterPoint => new(G.Radius, G.Radius);
    public static Point ToolPoint(WheelTool tool) => Spot(G.ToolAngle((int)tool), (G.ToolInner + G.ToolOuter) / 2);
    public static Point ColorPoint(int index) => Spot(G.ColorAngle(index), G.OuterMid);
    public static Point WidthPoint(int index) => Spot(G.WidthAngle(index), G.OuterMid);
    public static Point ClosePoint => Spot(G.CloseAngle, G.OuterMid);
    public static Point ArcPoint(double fraction) => Spot(G.ArcAngle(fraction), G.ArcTrack);

    // --- Eingabe ---
    // Stift: eigene Stylus-Ereignisse, nichts als erledigt markiert (wie die Schreibfläche, siehe InkSurface).
    // Mausereignisse zählen nur von der echten Maus; die aus dem Stift abgeleiteten tragen ein StylusDevice.

    private static bool IsPen(StylusDevice? d) => d?.TabletDevice?.Type == TabletDeviceType.Stylus;

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        if (!IsPen(e.StylusDevice)) return;
        CaptureStylus();
        Press(e.GetPosition(this));
    }

    protected override void OnStylusMove(StylusEventArgs e)
    {
        base.OnStylusMove(e);
        if (IsPen(e.StylusDevice) && !e.InAir) Drag(e.GetPosition(this));
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (!IsPen(e.StylusDevice)) return;
        Release(e.GetPosition(this));
        ReleaseStylusCapture();
    }

    protected override void OnLostStylusCapture(StylusEventArgs e)
    {
        base.OnLostStylusCapture(e);
        Cancel();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.StylusDevice is not null) return;
        CaptureMouse();
        Press(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.StylusDevice is null && IsMouseCaptured) Drag(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (e.StylusDevice is not null || !IsMouseCaptured) return;
        Release(e.GetPosition(this));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.StylusDevice is null) Cancel();
    }

    private static WheelHit HitAt(Point p) => G.HitTest(p.X - G.Radius, p.Y - G.Radius);

    private bool Writing => _kind is not null && _setting is not null;

    private void Press(Point p)
    {
        var hit = HitAt(p);
        _press = hit;
        _draggingArc = hit.Part == WheelPart.Arc && Writing;
        if (_draggingArc) WidthChosen?.Invoke(G.WidthAtArc(_kind!.Value, hit.Angle));
        InvalidateVisual();
    }

    private void Drag(Point p)
    {
        if (!_draggingArc || _kind is not { } kind) return;
        var width = G.WidthAtArc(kind, G.AngleOf(p.X - G.Radius, p.Y - G.Radius));
        if (_setting is null || width != _setting.WidthMm) WidthChosen?.Invoke(width);
    }

    private void Release(Point p)
    {
        if (_press is not { } press) return;
        _press = null;
        if (_draggingArc)
        {
            Drag(p);
            _draggingArc = false;
            InvalidateVisual();
            return;
        }
        InvalidateVisual();
        var hit = HitAt(p);
        if (hit.Part != press.Part || hit.Index != press.Index) return; // vom Ziel weggezogen: kein Tipp
        switch (hit.Part)
        {
            case WheelPart.Tool: ToolChosen?.Invoke((WheelTool)hit.Index); break;
            case WheelPart.Close: CloseTapped?.Invoke(); break;
            case WheelPart.Center when Writing: CenterTapped?.Invoke(); break;
            case WheelPart.Color when Writing && hit.Index < _colors.Count: ColorChosen?.Invoke(_colors[hit.Index].Rgb); break;
            case WheelPart.Width when Writing: WidthChosen?.Invoke(G.WidthSteps(_kind!.Value)[hit.Index]); break;
        }
    }

    private void Cancel()
    {
        _press = null;
        _draggingArc = false;
        InvalidateVisual();
    }

    // --- Zeichnen ---

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    protected override void OnRender(DrawingContext dc)
    {
        var center = CenterPoint;
        var line = new Pen(Res("Line"), 1);
        var accent = Res("Accent");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Grundscheibe und Außenring
        dc.DrawEllipse(Res("Surface"), line, center, G.Radius, G.Radius);
        dc.DrawEllipse(Brushes.White, line, center, G.ToolOuter, G.ToolOuter);

        // Werkzeugsegmente; das aktive grün, ein gerade gedrücktes hellgrün
        foreach (var (tool, name, icon) in Tools)
        {
            var index = (int)tool;
            var angle = G.ToolAngle(index);
            var active = tool == _tool;
            var pressed = _press is { Part: WheelPart.Tool } p && p.Index == index;
            var fill = active ? accent : pressed ? Res("Press") : Brushes.White;
            dc.DrawGeometry(fill, new Pen(Res("Line"), 1), Sector(angle - 30 + 1.2, angle + 30 - 1.2, G.ToolInner, G.ToolOuter));
            var ink = active ? Brushes.White : Res("Ink");
            // Symbol über dem Namen, beide waagerecht um die Mitte des Segments; so bleibt auch „Auswählen“ links im Ring.
            var mid = Spot(angle, (G.ToolInner + G.ToolOuter) / 2);
            DrawIcon(dc, icon, new Point(mid.X, mid.Y - 11), 28, ink);
            DrawText(dc, name, new Point(mid.X, mid.Y + 14), 13, ink, active ? FontWeights.SemiBold : FontWeights.Normal, dpi);
        }

        // Bogenregler für die Strichstärke
        dc.DrawEllipse(Res("Content"), null, center, G.ArcOuter, G.ArcOuter);
        if (Writing)
        {
            var kind = _kind!.Value;
            var value = G.ArcAngleForWidth(kind, _setting!.WidthMm);
            dc.DrawGeometry(null, new Pen(Res("Line"), 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, G.ArcEnd, G.ArcTrack));
            var to = value > 180 ? value - 360 : value;
            if (to > G.ArcStart + 0.5)
                dc.DrawGeometry(null, new Pen(accent, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, to, G.ArcTrack));
            dc.DrawEllipse(accent, new Pen(Brushes.White, 3), Spot(value, G.ArcTrack), _draggingArc ? 14 : 12, _draggingArc ? 14 : 12);
        }
        else dc.DrawGeometry(null, new Pen(Res("Frame"), 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, G.ArcEnd, G.ArcTrack));

        // Mitte: Werkzeug und Werte
        var centerFill = _press is { Part: WheelPart.Center } && Writing ? Res("Press") : _detailsOpen ? Res("AccentTile") : Brushes.White;
        dc.DrawEllipse(centerFill, new Pen(_detailsOpen ? accent : Res("Line"), _detailsOpen ? 2 : 1), center, G.CenterRadius, G.CenterRadius);
        DrawCenter(dc, dpi);

        // Außenring: Farben links, Stärken rechts, X oben
        var dim = Writing ? 1.0 : 0.3;
        dc.PushOpacity(dim);
        for (var i = 0; i < _colors.Count && i < G.ColorCount; i++)
        {
            var at = ColorPoint(i);
            var chosen = Writing && (_setting!.Rgb & 0xFFFFFF) == _colors[i].Rgb;
            if (chosen) dc.DrawEllipse(null, new Pen(accent, 3), at, 20, 20);
            var pressed = _press is { Part: WheelPart.Color } p && p.Index == i;
            dc.DrawEllipse(new SolidColorBrush(InkSurface.ToColor(0xFF000000 | _colors[i].Rgb)), new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1), at, pressed ? 13 : 15, pressed ? 13 : 15);
        }
        if (_kind is { } k)
        {
            var steps = G.WidthSteps(k);
            var range = ToolSettings.Ranges[k];
            for (var i = 0; i < steps.Count; i++)
            {
                var angle = G.WidthAngle(i);
                var chosen = Writing && Math.Abs(_setting!.WidthMm - steps[i]) < 0.05;
                var at = Spot(angle, G.OuterMid);
                var dot = new Point(at.X, at.Y - 9);
                var size = 2 + 5 * (steps[i] - range.MinWidthMm) / (range.MaxWidthMm - range.MinWidthMm);
                // Markierung umfasst Punkt und Beschriftung
                var tile = new Rect(at.X - 27, at.Y - 20, 54, 40);
                if (chosen) dc.DrawRoundedRectangle(Res("AccentTile"), new Pen(accent, 2), tile, 12, 12);
                else if (_press is { Part: WheelPart.Width } p && p.Index == i) dc.DrawRoundedRectangle(Res("Press"), null, tile, 12, 12);
                dc.DrawEllipse(chosen ? accent : Res("Ink"), null, dot, size, size);
                DrawText(dc, Millimetres(steps[i]), new Point(at.X, at.Y + 9), 12.5, chosen ? accent : Res("Ink"), chosen ? FontWeights.SemiBold : FontWeights.Normal, dpi);
            }
        }
        dc.Pop();

        var closeAt = ClosePoint;
        var closePressed = _press is { Part: WheelPart.Close };
        dc.DrawEllipse(closePressed ? Res("Press") : Res("Frame"), new Pen(Res("MutedInk"), 1.2), closeAt, 20, 20);
        DrawIcon(dc, "IconClose", closeAt, 26, Res("Ink"));
    }

    private void DrawCenter(DrawingContext dc, double dpi)
    {
        var name = Tools[(int)_tool].Name;
        var accent = Res("Accent");
        if (!Writing)
        {
            DrawText(dc, name, new Point(G.Radius, G.Radius - 18), 16, accent, FontWeights.SemiBold, dpi);
            DrawText(dc, "keine", new Point(G.Radius, G.Radius + 4), 13, Res("MutedInk"), FontWeights.Normal, dpi);
            DrawText(dc, "Einstellungen", new Point(G.Radius, G.Radius + 20), 13, Res("MutedInk"), FontWeights.Normal, dpi);
            return;
        }
        var s = _setting!;
        DrawText(dc, name, new Point(G.Radius, G.Radius - 30), 16, accent, FontWeights.SemiBold, dpi);
        DrawText(dc, Millimetres(s.WidthMm), new Point(G.Radius, G.Radius - 10), 16, Res("Ink"), FontWeights.Normal, dpi);
        var colorName = ColorName(s.Rgb);
        var text = Text(colorName, 13, Res("Ink"), FontWeights.Normal, dpi);
        var swatch = 10.0;
        var left = G.Radius - (text.Width + swatch + 4) / 2;
        dc.DrawEllipse(new SolidColorBrush(InkSurface.ToColor(s.Argb)), new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 0.8), new Point(left + swatch / 2, G.Radius + 10), swatch / 2, swatch / 2);
        dc.DrawText(text, new Point(left + swatch + 4, G.Radius + 10 - text.Height / 2));
        var last = s.Pressure ? $"Deckkraft {s.Opacity} %" : $"{s.Opacity} % · Druck aus";
        DrawText(dc, last, new Point(G.Radius, G.Radius + 26), 11.5, Res("MutedInk"), FontWeights.Normal, dpi);
    }

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight, double dpi)
        => new(text, German, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi);

    /// <summary>Text mittig um <paramref name="at"/>.</summary>
    private void DrawText(DrawingContext dc, string text, Point at, double size, Brush brush, FontWeight weight, double dpi)
    {
        var formatted = Text(text, size, brush, weight, dpi);
        dc.DrawText(formatted, new Point(at.X - formatted.Width / 2, at.Y - formatted.Height / 2));
    }

    /// <summary>Symbol aus Icons.xaml (24 × 24, gezeichnet als Linie wie der Stil „Icon“) mittig um <paramref name="at"/>.</summary>
    private static void DrawIcon(DrawingContext dc, string key, Point at, double size, Brush brush)
    {
        var geometry = (Geometry)Application.Current.FindResource(key);
        var scale = size / 24;
        dc.PushTransform(new TranslateTransform(at.X - size / 2, at.Y - size / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(null, new Pen(brush, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
        dc.Pop();
        dc.Pop();
    }

    private static Geometry Sector(double from, double to, double inner, double outer)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(Spot(from, outer), true, true);
            c.ArcTo(Spot(to, outer), new Size(outer, outer), 0, to - from > 180, SweepDirection.Clockwise, true, false);
            c.LineTo(Spot(to, inner), true, false);
            c.ArcTo(Spot(from, inner), new Size(inner, inner), 0, to - from > 180, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private static Geometry Arc(double from, double to, double radius)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(Spot(from, radius), false, false);
            c.ArcTo(Spot(to, radius), new Size(radius, radius), 0, to - from > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}

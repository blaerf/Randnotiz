using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Randnotiz.Core;
using G = Randnotiz.Core.WheelGeometry;

namespace Randnotiz.App;

/// <summary>Rundes Werkzeugrad des Whiteboard Mode (ab 0.13.0), ab 0.20.0 auf Wunsch auch in der normalen Ansicht (dann mit acht Werkzeugen).
/// Aufbau und Maße stehen in <see cref="WheelGeometry"/>.
/// Das Rad zeichnet sich selbst und wertet Stift und Maus selbst aus: Ein Tipp zählt beim Abheben, wenn er dort endet,
/// wo er begann (wie bei einem Knopf); der Bogenregler folgt dem Stift schon beim Aufsetzen und Ziehen.
/// Finger und Handballen bewirken nichts (das regelt <see cref="WhiteboardOverlay"/>).
/// Das Rad weiß nichts von Notizen; es zeigt Werte an und meldet, was angetippt wurde.</summary>
public sealed class ToolWheel : FrameworkElement
{
    public const double Size = 2 * G.Radius;
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Name und Symbol je Werkzeug, in der Reihenfolge von <see cref="WheelTool"/>.</summary>
    public static readonly IReadOnlyList<(WheelTool Tool, string Name, string Icon)> Tools =
    [
        (WheelTool.Pen, "Stift", "IconPen"), (WheelTool.Pencil, "Bleistift", "IconPencil"), (WheelTool.Fountain, "Füller", "IconFountain"),
        (WheelTool.Highlighter, "Textmarker", "IconMarker"), (WheelTool.Eraser, "Radierer", "IconEraser"), (WheelTool.Lasso, "Auswählen", "IconLasso"),
        (WheelTool.Hand, "Bewegen", "IconMove"), (WheelTool.Objects, "Objekte", "IconObject"),
    ];

    public static string NameOf(WheelTool tool) => Tools[(int)tool].Name;

    private IReadOnlyList<(uint Rgb, string Name)> _colors = [];
    /// <summary>Werkzeuge im Ring, im Uhrzeigersinn ab oben links.</summary>
    private IReadOnlyList<WheelTool> _order = WheelGeometry.ToolOrder;
    private bool _canUndo, _canRedo;
    private WheelTool _tool;
    private InkKind? _kind;
    private ToolSetting? _setting;
    private bool _detailsOpen;
    /// <summary>Wo der laufende Tipp aufgesetzt hat; null: kein Tipp.</summary>
    private WheelHit? _press;
    /// <summary>Ziel unter der schwebenden Stiftspitze oder der Maus (ab 0.13.4); null: keins.</summary>
    private WheelHit? _hover;
    private bool _draggingArc;

    public event Action<WheelTool>? ToolChosen;
    public event Action<uint>? ColorChosen;
    /// <summary>Neue Strichstärke in mm, vom Bogenregler oder einer Stufe.</summary>
    public event Action<double>? WidthChosen;
    public event Action? CenterTapped, CloseTapped, UndoTapped, RedoTapped;

    public ToolWheel()
    {
        Width = Height = Size;
        Focusable = false;
        Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.28 };
        Stylus.SetIsPressAndHoldEnabled(this, false);
        // Farben aus dem gültigen Design (ab 0.21.0); beim Wechsel neu zeichnen
        Loaded += (_, _) => ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        AutomationProperties.SetName(this, "Werkzeugrad");
        // Beim nächsten Öffnen nichts Altes hervorheben
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearHover(); };
    }

    public WheelTool Tool => _tool;
    public bool DetailsOpen => _detailsOpen;
    /// <summary>Angezeigte Werte; null bei Radierer und Auswählen.</summary>
    public ToolSetting? Setting => _setting;
    /// <summary>Für Tests: das gerade hervorgehobene Ziel.</summary>
    public WheelHit? HoverTarget => _hover;

    public IReadOnlyList<WheelTool> Order => _order;

    /// <summary>Sechs Werkzeuge im Whiteboard Mode, acht in der normalen Ansicht (ab 0.20.0).</summary>
    public void SetTools(IReadOnlyList<WheelTool> order)
    {
        if (_order == order) return;
        _order = order;
        _hover = null;
        InvalidateVisual();
    }

    /// <summary>Ob Rückgängig und Wiederholen gerade etwas tun; sonst sind die Knöpfe blass und gesperrt.</summary>
    public void SetHistory(bool canUndo, bool canRedo)
    {
        if ((_canUndo, _canRedo) == (canUndo, canRedo)) return;
        (_canUndo, _canRedo) = (canUndo, canRedo);
        InvalidateVisual();
    }

    /// <summary>Das Rad zeigt die neun Farben der Werkzeugmenüs; Rgb ohne Deckkraft.</summary>
    public void SetColors(IReadOnlyList<(uint Rgb, string Name)> colors)
    {
        _colors = colors;
        InvalidateVisual();
    }

    /// <summary>Zeigt das aktive Werkzeug. Für Radierer und Auswählen ist <paramref name="setting"/> null: Farben, Stärken und Bogen sind dann gesperrt;
    /// die Mitte öffnet dann ein Feld nur mit dem Linealschalter (ab 0.16.0).</summary>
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
    public static Point ToolPoint(WheelTool tool) => ToolPoint(tool, G.ToolOrder);
    public static Point ToolPoint(WheelTool tool, IReadOnlyList<WheelTool> order) => Spot(G.ToolAngle(tool, order), (G.ToolInner + G.ToolOuter) / 2);
    public static Point ColorPoint(int index) => Spot(G.ColorAngle(index), G.OuterMid);
    public static Point WidthPoint(int index) => Spot(G.WidthAngle(index), G.OuterMid);
    public static Point ClosePoint => Spot(G.CloseAngle, G.OuterMid);
    public static Point UndoPoint => Spot(G.UndoAngle, G.OuterMid);
    public static Point RedoPoint => Spot(G.RedoAngle, G.OuterMid);
    public static Point ArcPoint(double fraction) => Spot(G.ArcAngle(fraction), G.ArcTrack);

    // --- Eingabe ---
    // Stift: eigene Stylus-Ereignisse, nichts als erledigt markiert (wie die Schreibfläche, siehe InkSurface).
    // Mausereignisse zählen nur von der echten Maus; die aus dem Stift abgeleiteten tragen ein StylusDevice.

    private static bool IsPen(StylusDevice? d) => d?.TabletDevice?.Type == TabletDeviceType.Stylus;

    // --- Hover (ab 0.13.4): Was unter der schwebenden Stiftspitze bzw. der Maus liegt, wird hervorgehoben ---

    protected override void OnStylusInAirMove(StylusEventArgs e)
    {
        base.OnStylusInAirMove(e);
        if (IsPen(e.StylusDevice)) SetHover(e.GetPosition(this));
    }

    protected override void OnStylusLeave(StylusEventArgs e) { base.OnStylusLeave(e); ClearHover(); }
    protected override void OnStylusOutOfRange(StylusEventArgs e) { base.OnStylusOutOfRange(e); ClearHover(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (e.StylusDevice is null) ClearHover(); }

    /// <summary>Nur bedienbare Ziele leuchten auf: bei Radierer und Auswählen also weder Farben noch Stärken oder Bogen.
    /// Die Mitte ist ab 0.16.0 immer bedienbar: Ihr Feld enthält auch den Schalter für das Lineal.</summary>
    private void SetHover(Point p)
    {
        var hit = HitAt(p);
        var usable = hit.Part switch
        {
            WheelPart.Tool or WheelPart.Close or WheelPart.Center => true,
            WheelPart.Undo => _canUndo,
            WheelPart.Redo => _canRedo,
            WheelPart.Arc or WheelPart.Width => Writing,
            WheelPart.Color => Writing && hit.Index < _colors.Count,
            _ => false,
        };
        WheelHit? hover = usable ? hit with { Angle = 0 } : null;
        if (hover == _hover) return;
        _hover = hover;
        InvalidateVisual();
    }

    private void ClearHover()
    {
        if (_hover is null) return;
        _hover = null;
        InvalidateVisual();
    }

    private bool Hovered(WheelPart part, int index = -1) => _press is null && _hover is { } h && h.Part == part && (index < 0 || h.Index == index);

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
        if (e.StylusDevice is not null) return;
        if (IsMouseCaptured) Drag(e.GetPosition(this));
        else SetHover(e.GetPosition(this));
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

    private WheelHit HitAt(Point p) => G.HitTest(p.X - G.Radius, p.Y - G.Radius, _order);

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
            case WheelPart.Undo when _canUndo: UndoTapped?.Invoke(); break;
            case WheelPart.Redo when _canRedo: RedoTapped?.Invoke(); break;
            case WheelPart.Center: CenterTapped?.Invoke(); break;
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
        dc.DrawEllipse(Res("Flyout"), line, center, G.Radius, G.Radius);
        dc.DrawEllipse(Res("SolidSurface"), line, center, G.ToolOuter, G.ToolOuter);

        // Werkzeugsegmente; das aktive grün, ein gerade gedrücktes hellgrün
        var half = G.SegmentAngle(_order) / 2;
        foreach (var tool in _order)
        {
            var (_, name, icon) = Tools[(int)tool];
            var index = (int)tool;
            var angle = G.ToolAngle(tool, _order);
            var active = tool == _tool;
            var pressed = _press is { Part: WheelPart.Tool } p && p.Index == index;
            var hovered = Hovered(WheelPart.Tool, index);
            var fill = active ? (hovered ? Res("AccentHover") : accent) : pressed ? Res("Press") : hovered ? Res("AccentTile") : Res("SolidSurface");
            dc.DrawGeometry(fill, new Pen(Res("Line"), 1), Sector(angle - half + 1.2, angle + half - 1.2, G.ToolInner, G.ToolOuter));
            var ink = active ? Res("OnAccent") : Res("Ink");
            // Symbol und Name übereinander, waagerecht um die Mitte des Segments. Der Name liegt auf der Seite zur Radmitte hin,
            // wo das Segment breiter ist: oben unter dem Symbol, unten über dem Symbol.
            var (iconAt, labelAt) = SegmentSpots(angle);
            DrawIcon(dc, icon, iconAt, 24, ink);
            DrawFitted(dc, name, labelAt, 13, 9.5, ink, active ? FontWeights.SemiBold : FontWeights.Normal, dpi, q => InSegment(q, angle, half));
        }

        // Bogenregler für die Strichstärke
        dc.DrawEllipse(Res("SurfaceAlt"), null, center, G.ArcOuter, G.ArcOuter);
        if (Writing)
        {
            var kind = _kind!.Value;
            var value = G.ArcAngleForWidth(kind, _setting!.WidthMm);
            dc.DrawGeometry(null, new Pen(Res("Line"), 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, G.ArcEnd, G.ArcTrack));
            var to = value > 180 ? value - 360 : value;
            if (to > G.ArcStart + 0.5)
                dc.DrawGeometry(null, new Pen(accent, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, to, G.ArcTrack));
            var thumb = _draggingArc || Hovered(WheelPart.Arc) ? 14 : 12;
            if (Hovered(WheelPart.Arc)) dc.DrawEllipse(Res("Press"), null, Spot(value, G.ArcTrack), 18, 18);
            dc.DrawEllipse(accent, new Pen(Res("SolidSurface"), 3), Spot(value, G.ArcTrack), thumb, thumb);
        }
        else dc.DrawGeometry(null, new Pen(Res("Frame"), 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(G.ArcStart, G.ArcEnd, G.ArcTrack));

        // Mitte: Werkzeug und Werte
        var centerHovered = Hovered(WheelPart.Center);
        var centerFill = _press is { Part: WheelPart.Center } ? Res("Press") : _detailsOpen || centerHovered ? Res("AccentTile") : Res("SolidSurface");
        dc.DrawEllipse(centerFill, new Pen(_detailsOpen || centerHovered ? accent : Res("Line"), _detailsOpen || centerHovered ? 2 : 1), center, G.CenterRadius, G.CenterRadius);
        DrawCenter(dc, dpi);

        // Außenring: Farben links, Stärken rechts, X oben
        var dim = Writing ? 1.0 : 0.3;
        dc.PushOpacity(dim);
        for (var i = 0; i < _colors.Count && i < G.ColorCount; i++)
        {
            var at = ColorPoint(i);
            var chosen = Writing && (_setting!.Rgb & 0xFFFFFF) == _colors[i].Rgb;
            if (chosen) dc.DrawEllipse(null, new Pen(accent, 3), at, 20, 20);
            else if (Hovered(WheelPart.Color, i)) dc.DrawEllipse(null, new Pen(Res("MutedInk"), 2), at, 20, 20);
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
                // Nur die Zahl; „mm“ steht in der Mitte. Die Markierung umfasst Punkt und Zahl.
                var label = Text(StepLabel(steps[i]), 13, chosen ? accent : Res("Ink"), chosen ? FontWeights.SemiBold : FontWeights.Normal, dpi);
                var tile = new Rect(at.X - Math.Max(label.Width, 14) / 2 - 8, at.Y - 18, Math.Max(label.Width, 14) + 16, 36);
                if (chosen) dc.DrawRoundedRectangle(Res("AccentTile"), new Pen(accent, 2), tile, 10, 10);
                else if (_press is { Part: WheelPart.Width } p && p.Index == i) dc.DrawRoundedRectangle(Res("Press"), null, tile, 10, 10);
                else if (Hovered(WheelPart.Width, i)) dc.DrawRoundedRectangle(Res("AccentTile"), new Pen(Res("Line"), 1), tile, 10, 10);
                dc.DrawEllipse(chosen ? accent : Res("Ink"), null, dot, size, size);
                var a = angle;
                DrawFitted(dc, StepLabel(steps[i]), new Point(at.X, at.Y + 8), 13, 10, chosen ? accent : Res("Ink"), chosen ? FontWeights.SemiBold : FontWeights.Normal, dpi, q => InWidthCell(q, a));
            }
        }
        dc.Pop();

        var closeAt = ClosePoint;
        var closePressed = _press is { Part: WheelPart.Close };
        var closeHovered = Hovered(WheelPart.Close);
        dc.DrawEllipse(closePressed ? Res("Press") : closeHovered ? Res("AccentTile") : Res("Frame"), new Pen(closeHovered ? accent : Res("MutedInk"), closeHovered ? 2 : 1.2), closeAt, 20, 20);
        DrawIcon(dc, "IconClose", closeAt, 26, Res("Ink"));

        DrawRoundButton(dc, WheelPart.Undo, UndoPoint, "IconUndo", _canUndo);
        DrawRoundButton(dc, WheelPart.Redo, RedoPoint, "IconRedo", _canRedo);
    }

    /// <summary>Runder Knopf auf dem Außenring wie das X; gesperrt blass und ohne Hervorhebung.</summary>
    private void DrawRoundButton(DrawingContext dc, WheelPart part, Point at, string icon, bool enabled)
    {
        var accent = Res("Accent");
        var pressed = enabled && _press is { } p && p.Part == part;
        var hovered = enabled && Hovered(part);
        dc.PushOpacity(enabled ? 1 : 0.3);
        dc.DrawEllipse(pressed ? Res("Press") : hovered ? Res("AccentTile") : Res("Frame"), new Pen(hovered ? accent : Res("MutedInk"), hovered ? 2 : 1.2), at, 20, 20);
        DrawIcon(dc, icon, at, 24, Res("Ink"));
        dc.Pop();
    }

    private void DrawCenter(DrawingContext dc, double dpi)
    {
        var name = NameOf(_tool);
        var accent = Res("Accent");
        var muted = Res("MutedInk");
        if (!Writing)
        {
            DrawFitted(dc, name, new Point(G.Radius, G.Radius - 16), 16, 11, accent, FontWeights.SemiBold, dpi, InCenter);
            DrawFitted(dc, "keine", new Point(G.Radius, G.Radius + 5), 13, 10, muted, FontWeights.Normal, dpi, InCenter);
            DrawFitted(dc, "Einstellungen", new Point(G.Radius, G.Radius + 21), 13, 10, muted, FontWeights.Normal, dpi, InCenter);
            return;
        }
        // Werkzeug, Stärke, Farbe (mit Deckkraft, wenn unter 100 %), „ohne Druck“ nur wenn der Stiftdruck aus ist.
        // Deckkraft und Stiftdruck im Einzelnen zeigt das Feld, das ein Tipp auf die Mitte öffnet.
        var s = _setting!;
        var lines = CenterLines(s);
        DrawFitted(dc, name, new Point(G.Radius, G.Radius + lines.NameY), 15, 11, accent, FontWeights.SemiBold, dpi, InCenter);
        DrawFitted(dc, Millimetres(s.WidthMm), new Point(G.Radius, G.Radius + lines.WidthY), 15, 11, Res("Ink"), FontWeights.Normal, dpi, InCenter);
        // Farbpunkt und Text als eine Zeile; beides zusammen muss in den Kreis passen
        const double swatch = 10, gap = 4;
        var y = G.Radius + lines.ColorY;
        var color = Text(lines.Color, 13, Res("Ink"), FontWeights.Normal, dpi);
        for (var size = 13.0; size >= 10; size -= 0.5)
        {
            color = Text(lines.Color, size, Res("Ink"), FontWeights.Normal, dpi);
            var width = swatch + gap + color.Width;
            if (Fits(new Rect(G.Radius - width / 2, y - size * 0.6, width, size * 1.2), InCenter)) break;
        }
        var left = G.Radius - (swatch + gap + color.Width) / 2;
        dc.DrawEllipse(new SolidColorBrush(InkSurface.ToColor(s.Argb)), new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 0.8), new Point(left + swatch / 2, y), swatch / 2, swatch / 2);
        dc.DrawText(color, new Point(left + swatch + gap, y - color.Height / 2));
        if (!s.Pressure) DrawFitted(dc, "ohne Druck", new Point(G.Radius, G.Radius + lines.PressureY), 12, 10, muted, FontWeights.Normal, dpi, InCenter);
    }

    /// <summary>Inhalt und Lage (y relativ zur Mitte) der Zeilen in der Mitte. Ohne Zeile „ohne Druck“ rücken die drei übrigen zusammen.</summary>
    private (string Color, double NameY, double WidthY, double ColorY, double PressureY) CenterLines(ToolSetting s)
    {
        var color = ColorName(s.Rgb) + (s.Opacity < 100 ? $" · {s.Opacity} %" : "");
        return s.Pressure ? (color, -19, 0, 19, 0) : (color, -26, -8, 9, 26);
    }

    private FormattedText Text(string text, double size, Brush brush, FontWeight weight, double dpi)
        => new(text, German, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi);

    // --- Text in seinen Bereich einpassen ---
    // Jeder Text hat einen Bereich (Segment, Feld einer Stärkenstufe, Mitte) und hält zu dessen Rändern TextMargin Abstand.
    // Passt er in der Wunschgröße nicht, wird er in halben Punkten kleiner gesetzt, höchstens bis zur Mindestgröße. Gemessen wird mit der Schrift,
    // die das Gerät wirklich benutzt; so passt es auch, wenn Segoe UI breiter läuft als eine Ersatzschrift.

    /// <summary>Abstand eines Texts zum Rand seines Bereichs (DIP).</summary>
    public const double TextMargin = 5;

    private static (double R, double Angle) Polar(Point q)
    {
        var (dx, dy) = (q.X - G.Radius, q.Y - G.Radius);
        return (Math.Sqrt(dx * dx + dy * dy), G.AngleOf(dx, dy));
    }

    /// <summary>Abstand eines Punkts (Polarkoordinaten) zum Strahl unter dem Winkel <paramref name="ray"/>.</summary>
    private static double DistanceToRay(double r, double angle, double ray)
    {
        var d = Math.Abs(((angle - ray) % 360 + 540) % 360 - 180) * Math.PI / 180;
        return d >= Math.PI / 2 ? r : r * Math.Sin(d);
    }

    private static bool InSector(Point q, double center, double halfWidth, double inner, double outer)
    {
        var (r, a) = Polar(q);
        var off = Math.Abs(((a - center) % 360 + 540) % 360 - 180);
        return r >= inner + TextMargin && r <= outer - TextMargin && off < halfWidth
            && DistanceToRay(r, a, center - halfWidth) >= TextMargin && DistanceToRay(r, a, center + halfWidth) >= TextMargin;
    }

    public static bool InSegment(Point q, double angle, double halfWidth = 30) => InSector(q, angle, halfWidth, G.ToolInner, G.ToolOuter);
    public static bool InWidthCell(Point q, double angle) => InSector(q, angle, G.WidthStep / 2, G.OuterInner, G.Radius);
    public static bool InCenter(Point q) => Polar(q).R <= G.CenterRadius - TextMargin;

    /// <summary>Liegt das Rechteck (Ecken und Kantenmitten) ganz im Bereich?</summary>
    public static bool Fits(Rect box, Func<Point, bool> inside)
    {
        for (var i = 0; i <= 4; i++)
            for (var j = 0; j <= 2; j++)
            {
                if (i is > 0 and < 4 && j == 1) continue;
                if (!inside(new Point(box.Left + box.Width * i / 4, box.Top + box.Height * j / 2))) return false;
            }
        return true;
    }

    /// <summary>Text mittig um <paramref name="at"/>, höchstens <paramref name="size"/> groß, ganz im Bereich; nie kleiner als <paramref name="minSize"/>.
    /// Die Höhe des Texts zählt mit 1,2 × Schriftgröße (Großbuchstaben und Unterlängen).</summary>
    private Rect DrawFitted(DrawingContext dc, string text, Point at, double size, double minSize, Brush brush, FontWeight weight, double dpi, Func<Point, bool> inside)
    {
        var fitted = FitText(text, at, size, minSize, weight, dpi, inside, brush);
        dc.DrawText(fitted.Text, new Point(at.X - fitted.Text.Width / 2, at.Y - fitted.Text.Height / 2));
        return fitted.Box;
    }

    private (FormattedText Text, Rect Box) FitText(string text, Point at, double size, double minSize, FontWeight weight, double dpi, Func<Point, bool> inside, Brush? brush = null)
    {
        for (var s = size; ; s -= 0.5)
        {
            var formatted = Text(text, s, brush ?? Brushes.Black, weight, dpi);
            var box = new Rect(at.X - formatted.Width / 2, at.Y - s * 0.6, formatted.Width, s * 1.2);
            if (s - 0.5 < minSize || Fits(box, inside)) return (formatted, box);
        }
    }

    /// <summary>Für Tests: Lage und Größe jedes Texts im Rad, wie er beim aktuellen Zustand gezeichnet wird, und ob er in seinen Bereich passt.</summary>
    public IReadOnlyList<(string Text, Rect Box, double Size, bool Fits)> TextLayout()
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var result = new List<(string, Rect, double, bool)>();
        void Add(string text, Point at, double size, double min, FontWeight weight, Func<Point, bool> inside)
        {
            var (f, box) = FitText(text, at, size, min, weight, dpi, inside);
            result.Add((text, box, f.Height > 0 ? box.Height / 1.2 : 0, Fits(box, inside)));
        }
        var half = G.SegmentAngle(_order) / 2;
        foreach (var tool in _order)
        {
            var angle = G.ToolAngle(tool, _order);
            Add(NameOf(tool), SegmentSpots(angle).Label, 13, 9.5, tool == _tool ? FontWeights.SemiBold : FontWeights.Normal, q => InSegment(q, angle, half));
        }
        if (_kind is { } k)
            for (var i = 0; i < G.WidthCount; i++)
            {
                var at = Spot(G.WidthAngle(i), G.OuterMid);
                var a = G.WidthAngle(i);
                Add(StepLabel(G.WidthSteps(k)[i]), new Point(at.X, at.Y + 8), 13, 10, FontWeights.SemiBold, q => InWidthCell(q, a));
            }
        if (Writing)
        {
            var lines = CenterLines(_setting!);
            Add(NameOf(_tool), new Point(G.Radius, G.Radius + lines.NameY), 15, 11, FontWeights.SemiBold, InCenter);
            Add(Millimetres(_setting!.WidthMm), new Point(G.Radius, G.Radius + lines.WidthY), 15, 11, FontWeights.Normal, InCenter);
            Add("●  " + lines.Color, new Point(G.Radius, G.Radius + lines.ColorY), 13, 10, FontWeights.Normal, InCenter);
            if (!_setting.Pressure) Add("ohne Druck", new Point(G.Radius, G.Radius + lines.PressureY), 12, 10, FontWeights.Normal, InCenter);
        }
        else
        {
            Add(NameOf(_tool), new Point(G.Radius, G.Radius - 16), 16, 11, FontWeights.SemiBold, InCenter);
            Add("Einstellungen", new Point(G.Radius, G.Radius + 21), 13, 10, FontWeights.Normal, InCenter);
        }
        return result;
    }

    /// <summary>Stelle von Symbol und Name in einem Werkzeugsegment (ab 0.13.3): Beide bilden eine Gruppe, deren Mitte auf der Mittellinie des
    /// Segments liegt, bei den schrägen Segmenten 2 DIP außerhalb der Ringmitte (durchgerechnet: dort passen bis 69 DIP Name, seitlich 52).
    /// Der Name liegt auf der Seite zur Radmitte hin: oben und seitlich unter dem Symbol, unten über dem Symbol. Abstand der Mitten 21 DIP.</summary>
    private static (Point Icon, Point Label) SegmentSpots(double angle)
    {
        var side = Math.Abs(Math.Sin(angle * Math.PI / 180)) > 0.99;
        var lower = !side && Math.Cos(angle * Math.PI / 180) < 0;
        var group = Spot(angle, (G.ToolInner + G.ToolOuter) / 2 + (side ? 0 : 2));
        return lower
            ? (new Point(group.X, group.Y + 10.5), new Point(group.X, group.Y - 10.5))
            : (new Point(group.X, group.Y - 10.5), new Point(group.X, group.Y + 10.5));
    }

    /// <summary>Beschriftung einer Stärkenstufe: nur die Zahl, „0,3“ bzw. „12“.</summary>
    public static string StepLabel(double mm) => mm.ToString("0.#", German);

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

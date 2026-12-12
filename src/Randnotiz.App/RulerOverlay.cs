using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Randnotiz.Core;
using G = Randnotiz.Core.RulerGeometry;

namespace Randnotiz.App;

/// <summary>Digitales Lineal über dem Blatt (ab 0.16.0). Ein Hilfsmittel, kein Notizinhalt: Es wird nie gespeichert,
/// erscheint nicht in Vorschau, Sicherung oder PDF und ändert beim Ein- und Ausblenden nichts an der Notiz.
///
/// Die Ebene liegt über der ganzen Ansicht (auch neben dem Blatt) und nimmt nur an den beiden Griffarten Eingaben an:
/// Verschiebegriff in der Mitte, Drehgriffe an beiden Enden. Alles andere geht durch zur Schreibfläche; ein Strich,
/// der auf dem Lineal oder dicht an einer Kante beginnt, läuft dort an der Kante entlang (<see cref="InkSurface.Ruler"/>).
///
/// Lage: Die Mitte ist ein Punkt der Seite; beim Zoomen und Verschieben des Blatts wandert das Lineal mit wie ein Lineal auf Papier.
/// Länge, Breite und Griffe sind Bildschirmmaße; die Skala misst Millimeter der Seite und wächst mit dem Zoom.
/// Verlässt die Mitte den sichtbaren Bereich, wird sie an dessen Rand zurückgeholt, damit der Verschiebegriff erreichbar bleibt.</summary>
public sealed class RulerOverlay : FrameworkElement
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly Geometry RotateIcon = Geometry.Parse("M19.5,12 A7.5,7.5 0 1 1 16.8,6.2 M18,2.5 V7 H13.5");
    private static readonly Geometry MoveIcon = Geometry.Parse("M12,3 V21 M3,12 H21 M9,6 L12,3 L15,6 M9,18 L12,21 L15,18 M6,9 L3,12 L6,15 M18,9 L21,12 L18,15");
    /// <summary>Halbdurchsichtig, damit Schrift und Muster darunter lesbar bleiben. Die Striche selbst bekommen davon nichts ab.</summary>
    private static readonly Brush Body = Frozen(new SolidColorBrush(Color.FromArgb(0x9E, 0xF5, 0xF7, 0xFA)));
    private static readonly Brush EdgeBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x00, 0x5F, 0xB8)));
    private static readonly Brush TickBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x1C)));
    private static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0x00, 0x5F, 0xB8)));
    private static readonly Brush Pressed = Frozen(new SolidColorBrush(Color.FromRgb(0xCC, 0xDF, 0xF1)));
    private static readonly Brush Hover = Frozen(new SolidColorBrush(Color.FromRgb(0xE6, 0xEF, 0xF8)));

    private enum Drag { None, Move, Rotate }

    private FrameworkElement? _page;
    private RulerPose _pose;
    private bool _placed, _shown;
    private Drag _drag;
    /// <summary>Gerät des laufenden Griffzugs: Stift/Finger (Id) oder Maus (null bei <see cref="_mouse"/>).</summary>
    private int? _stylusId;
    private bool _mouse;
    /// <summary>Beim Verschieben: Abstand vom Stift zur Mitte (Ansicht), damit das Lineal nicht springt.</summary>
    private Vector _grab;
    private RotationDrag? _rotation;
    private RulerPart _hover;
    private RulerView? _lastView;
    private Matrix _lastTransform;

    /// <summary>Lage, Sichtbarkeit oder Maßstab haben sich geändert; die Schreibfläche braucht das neue <see cref="View"/>.</summary>
    public event Action? Changed;
    /// <summary>Ein Griff wurde gefasst (Menüs schließen).</summary>
    public event Action? GripPressed;

    public RulerOverlay()
    {
        Focusable = false;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        Stylus.SetIsTouchFeedbackEnabled(this, false);
        LayoutUpdated += (_, _) => Follow();
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>Das Element, dessen Koordinaten Seiteneinheiten sind (die Schreibfläche).</summary>
    public void Attach(FrameworkElement page) => _page = page;

    public bool IsShown => _shown;
    public RulerPose Pose => _pose;
    public bool IsDragging => _drag != Drag.None;
    public bool IsSnapped => _rotation?.IsSnapped ?? Math.Abs(_pose.Angle / G.SnapStep - Math.Round(_pose.Angle / G.SnapStep)) < 1e-9;
    public int DisplayAngle => G.DisplayAngle(_pose.Angle);

    /// <summary>Lineal in der aktuellen Ansicht, oder null, solange es ausgeblendet ist.</summary>
    public RulerView? View => _shown && _placed && Zoom is { } zoom ? new RulerView(_pose, zoom, Length) : null;

    public double Length => G.LengthFor(ActualWidth, ActualHeight);

    /// <summary>DIP je Seiteneinheit, aus der tatsächlichen Abbildung der Seite auf diese Ebene.</summary>
    private double? Zoom
    {
        get
        {
            if (ToView(new Point(0, 0)) is not { } a || ToView(new Point(1, 0)) is not { } b) return null;
            var zoom = (b - a).Length;
            return zoom > 1e-6 ? zoom : null;
        }
    }

    public void Show()
    {
        if (_shown) return;
        _shown = true;
        Place();
        InvalidateVisual();
        Announce();
    }

    public void Hide()
    {
        if (!_shown) return;
        EndDrag();
        _shown = false;
        InvalidateVisual();
        Announce();
    }

    /// <summary>Setzt die Lage (Seiteneinheiten, Grad im Uhrzeigersinn), etwa für den Selbsttest. Die Mitte bleibt sichtbar.</summary>
    public void SetPose(RulerPose pose)
    {
        _pose = pose with { Angle = ObjectGeometry.NormalizeAngle(pose.Angle) };
        _placed = true;
        KeepVisible();
        InvalidateVisual();
        Announce();
    }

    /// <summary>Beim ersten Einblenden mitten in den sichtbaren Bereich, waagerecht. Danach bleibt die letzte Lage (sichtbar gehalten).</summary>
    private void Place()
    {
        if (ActualWidth < 1 || ActualHeight < 1 || _page is null) return;
        if (!_placed && ToPage(new Point(ActualWidth / 2, ActualHeight / 2)) is { } center)
        {
            _pose = new RulerPose(center.X, center.Y, 0);
            _placed = true;
        }
        KeepVisible();
    }

    /// <summary>Holt die Mitte zurück in den sichtbaren Bereich, wenn Zoom, Blattverschiebung, Seitenwechsel,
    /// Fenstergröße oder der Wechsel in den Whiteboard Mode sie hinausgeschoben haben.</summary>
    private void KeepVisible()
    {
        if (!_placed || ToView(new Point(_pose.X, _pose.Y)) is not { } c) return;
        var (x, y) = G.KeepInside(c.X, c.Y, ActualWidth, ActualHeight);
        if (Math.Abs(x - c.X) < 0.01 && Math.Abs(y - c.Y) < 0.01) return;
        if (ToPage(new Point(x, y)) is { } page) _pose = _pose with { X = page.X, Y = page.Y };
    }

    /// <summary>Nach jedem Layout: Hat sich die Abbildung der Seite geändert, folgt das Lineal (neu zeichnen, sichtbar halten, melden).</summary>
    private void Follow()
    {
        if (!_shown || _page is null || !_page.IsVisible) return;
        if (!_placed) Place();
        var transform = _page.TransformToVisual(this) is MatrixTransform m ? m.Matrix : Matrix.Identity;
        if (transform == _lastTransform && _lastView is not null && _lastView.Length == Length) return;
        _lastTransform = transform;
        if (_drag == Drag.None) KeepVisible();
        InvalidateVisual();
        Announce();
    }

    private void Announce()
    {
        var view = View;
        if (view == _lastView) return;
        _lastView = view;
        Changed?.Invoke();
    }

    private Point? ToView(Point page)
    {
        if (_page is null || !_page.IsVisible || PresentationSource.FromVisual(this) is null) return null;
        try { return _page.TransformToVisual(this).Transform(page); }
        catch (InvalidOperationException) { return null; } // kein gemeinsamer Vorfahr
    }

    private Point? ToPage(Point view)
    {
        if (_page is null || !_page.IsVisible || PresentationSource.FromVisual(this) is null) return null;
        try { return TransformToVisual(_page).Transform(view); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Mitte des Verschiebegriffs in Koordinaten dieser Ebene (auch für den Selbsttest).</summary>
    public Point? MoveGripPoint => View is { } v ? ToView(new Point(v.MoveGrip.X, v.MoveGrip.Y)) : null;

    /// <summary>Mitten der beiden Drehgriffe in Koordinaten dieser Ebene.</summary>
    public IReadOnlyList<Point> RotateGripPoints => View is { } v ? [.. v.RotateGrips.Select(g => ToView(new Point(g.X, g.Y))).OfType<Point>()] : [];

    /// <summary>Welcher Teil des Lineals an dieser Stelle der Ebene liegt.</summary>
    public RulerPart PartAt(Point view) => View is { } v && ToPage(view) is { } p ? v.HitTest(p.X, p.Y) : RulerPart.None;

    // --- Treffer: nur die Griffe nehmen Eingaben an ---

    protected override HitTestResult? HitTestCore(PointHitTestParameters hit)
    {
        if (_drag != Drag.None) return new PointHitTestResult(this, hit.HitPoint);
        return PartAt(hit.HitPoint) is RulerPart.MoveGrip or RulerPart.RotateGrip ? new PointHitTestResult(this, hit.HitPoint) : null;
    }

    protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hit) => null;

    // --- Stift und Finger ---
    // Down und Up gelten wie bei der Schreibfläche nicht als erledigt: WPF leitet daraus Mausklicks ab, und ein erledigtes Up
    // ließe die Maustaste für WPF gedrückt. Die abgeleiteten Mausereignisse überspringt der Mausteil (StylusDevice gesetzt).

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        if (_drag != Drag.None || e.StylusDevice is null) return;
        if (!BeginDrag(e.GetPosition(this))) return;
        _stylusId = e.StylusDevice.Id;
        CaptureStylus();
    }

    protected override void OnStylusMove(StylusEventArgs e)
    {
        base.OnStylusMove(e);
        if (e.StylusDevice?.Id == _stylusId && _drag != Drag.None)
        {
            ContinueDrag(e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (e.InAir) ShowHover(e.GetPosition(this));
    }

    protected override void OnStylusInAirMove(StylusEventArgs e)
    {
        base.OnStylusInAirMove(e);
        if (_drag == Drag.None) ShowHover(e.GetPosition(this));
    }

    protected override void OnStylusLeave(StylusEventArgs e)
    {
        base.OnStylusLeave(e);
        if (_drag == Drag.None) ShowHover(null);
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (e.StylusDevice?.Id != _stylusId) return;
        ContinueDrag(e.GetPosition(this));
        EndDrag();
    }

    protected override void OnLostStylusCapture(StylusEventArgs e)
    {
        base.OnLostStylusCapture(e);
        if (e.StylusDevice?.Id == _stylusId) EndDrag();
    }

    // --- Maus (nur echte Maus) ---

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.StylusDevice is not null || _drag != Drag.None) return;
        if (!BeginDrag(e.GetPosition(this))) return;
        _mouse = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.StylusDevice is not null) return;
        if (_mouse && _drag != Drag.None) ContinueDrag(e.GetPosition(this));
        else if (_drag == Drag.None) ShowHover(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_drag == Drag.None) ShowHover(null);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (e.StylusDevice is not null || !_mouse) return;
        ContinueDrag(e.GetPosition(this));
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_mouse) EndDrag();
    }

    // --- Griffzug ---

    private bool BeginDrag(Point at)
    {
        var part = PartAt(at);
        if (part is not (RulerPart.MoveGrip or RulerPart.RotateGrip) || MoveGripPoint is not { } center) return false;
        GripPressed?.Invoke();
        if (part == RulerPart.MoveGrip)
        {
            _drag = Drag.Move;
            _grab = at - center;
        }
        else
        {
            _drag = Drag.Rotate;
            _rotation = new RotationDrag(_pose.Angle, PointerAngle(center, at), G.SnapStep, G.SnapRange, G.RearmRange);
        }
        _hover = part;
        InvalidateVisual();
        return true;
    }

    private void ContinueDrag(Point at)
    {
        if (_drag == Drag.None || MoveGripPoint is not { } center) return;
        if (_drag == Drag.Move)
        {
            var target = at - _grab;
            var (x, y) = G.KeepInside(target.X, target.Y, ActualWidth, ActualHeight);
            // Ruhig gehalten: Lage unverändert, auch ohne Rundungsrest aus der Umrechnung
            if (Math.Abs(x - center.X) < 0.01 && Math.Abs(y - center.Y) < 0.01) return;
            if (ToPage(new Point(x, y)) is { } page) _pose = _pose with { X = page.X, Y = page.Y };
        }
        else if (_rotation is not null && (at - center).Length > 4)
            _pose = _pose with { Angle = _rotation.Update(PointerAngle(center, at)) };
        InvalidateVisual();
        Announce();
    }

    private void EndDrag()
    {
        if (_drag == Drag.None) return;
        _drag = Drag.None;
        _rotation = null;
        _stylusId = null;
        if (_mouse && IsMouseCaptured) ReleaseMouseCapture();
        _mouse = false;
        if (IsStylusCaptured) ReleaseStylusCapture();
        _hover = RulerPart.None;
        InvalidateVisual();
        Announce();
    }

    /// <summary>Winkel des Stifts um die Mitte: 0 oben, im Uhrzeigersinn (wie beim Bilddrehen).
    /// Das Lineal folgt dem Griff ab seiner Lage beim Aufsetzen; es springt nicht.</summary>
    private static double PointerAngle(Point center, Point at)
        => ObjectGeometry.NormalizeAngle(Math.Atan2(at.X - center.X, -(at.Y - center.Y)) * 180 / Math.PI);

    private void ShowHover(Point? at)
    {
        var part = at is { } p ? PartAt(p) : RulerPart.None;
        if (part is not (RulerPart.MoveGrip or RulerPart.RotateGrip)) part = RulerPart.None;
        if (part == _hover) return;
        _hover = part;
        InvalidateVisual();
    }

    // --- Zeichnen ---

    protected override void OnRender(DrawingContext dc)
    {
        if (View is not { } view || ToView(new Point(_pose.X, _pose.Y)) is not { } center) return;
        var length = view.Length;
        double half = length / 2, w = G.Width / 2;
        var dipPerMm = view.Zoom * G.UnitsPerMillimeter;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        dc.PushTransform(new RotateTransform(_pose.Angle));

        // Körper und Kanten. Die Kanten sind die Führungslinien der Striche.
        dc.DrawRoundedRectangle(Body, null, new Rect(-half, -w, length, 2 * w), 6, 6);
        var edge = new Pen(EdgeBrush, 1.5);
        dc.DrawLine(edge, new Point(-half, -w), new Point(half, -w));
        dc.DrawLine(edge, new Point(-half, w), new Point(half, w));
        dc.DrawRoundedRectangle(null, new Pen(EdgeBrush, 0.75), new Rect(-half, -w, length, 2 * w), 6, 6);

        // Skala an beiden Kanten, beschriftet in Zentimetern an der oberen. Null am linken Ende.
        var tick = new Pen(TickBrush, 1);
        var labelEvery = G.LabelEvery(view.Zoom);
        foreach (var mm in G.Marks(view.Zoom, length))
        {
            var x = -half + G.ScaleInset + mm * dipPerMm;
            var size = mm % 10 == 0 ? 18 : mm % 5 == 0 ? 12 : 7;
            dc.DrawLine(tick, new Point(x, -w), new Point(x, -w + size));
            dc.DrawLine(tick, new Point(x, w), new Point(x, w - size));
            if (mm % 10 != 0 || mm / 10 % labelEvery != 0) continue;
            var text = new FormattedText((mm / 10).ToString(German), German, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, TickBrush, dpi);
            var box = new Rect(x - text.Width / 2, -w + 20, text.Width, text.Height);
            if (OverlapsGrip(box, view)) continue;
            dc.DrawText(text, box.TopLeft);
        }
        // Einheit am rechten Ende der oberen Skala
        var unit = new FormattedText("cm", German, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, TickBrush, dpi);
        var unitBox = new Rect(half - unit.Width - 6, w - 18 - unit.Height - 2, unit.Width, unit.Height);
        if (!OverlapsGrip(unitBox, view)) dc.DrawText(unit, unitBox.TopLeft);

        // Griffe: Mitte verschieben, Enden drehen
        DrawGrip(dc, new Point(0, 0), MoveIcon, RulerPart.MoveGrip, _drag == Drag.Move);
        var gu = half - G.RotateGripInset;
        DrawGrip(dc, new Point(-gu, 0), RotateIcon, RulerPart.RotateGrip, _drag == Drag.Rotate);
        DrawGrip(dc, new Point(gu, 0), RotateIcon, RulerPart.RotateGrip, _drag == Drag.Rotate);

        dc.Pop();
        dc.Pop();

        // Winkelanzeige rechts neben dem Verschiebegriff, immer aufrecht lesbar; grün, wenn eingerastet.
        var angle = new FormattedText(DisplayAngle.ToString(German) + "°", German, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 15, IsSnapped ? Brushes.White : TickBrush, dpi);
        var pillWidth = Math.Max(46, angle.Width + 16);
        var rad = _pose.Angle * Math.PI / 180;
        var along = G.GripRadius + 10 + pillWidth / 2;
        var mid = new Point(center.X + along * Math.Cos(rad), center.Y + along * Math.Sin(rad));
        var pill = new Rect(mid.X - pillWidth / 2, mid.Y - 14, pillWidth, 28);
        dc.DrawRoundedRectangle(IsSnapped ? Accent : Brushes.White, new Pen(Accent, 1), pill, 14, 14);
        dc.DrawText(angle, new Point(pill.X + (pill.Width - angle.Width) / 2, pill.Y + (pill.Height - angle.Height) / 2));
    }

    private static bool OverlapsGrip(Rect box, RulerView view)
    {
        var reach = G.GripRadius + 4;
        var gu = view.Length / 2 - G.RotateGripInset;
        bool Near(double x) => box.Right > x - reach && box.Left < x + reach;
        // Mitte: Griff und Winkelanzeige rechts daneben
        return Near(-gu) || Near(gu) || (box.Right > -reach && box.Left < reach + 80);
    }

    private void DrawGrip(DrawingContext dc, Point at, Geometry icon, RulerPart part, bool active)
    {
        var fill = active ? Pressed : _hover == part ? Hover : Brushes.White;
        dc.DrawEllipse(fill, new Pen(Accent, active || _hover == part ? 2.5 : 1.5), at, G.GripRadius, G.GripRadius);
        var shape = icon.Clone();
        var scale = 1.25 * G.GripRadius * 2 / 24 * 0.6;
        var transform = new TransformGroup();
        transform.Children.Add(new TranslateTransform(-12, -12));
        transform.Children.Add(new ScaleTransform(scale, scale));
        // Symbole bleiben aufrecht lesbar, auch wenn das Lineal gedreht ist.
        transform.Children.Add(new RotateTransform(-_pose.Angle));
        transform.Children.Add(new TranslateTransform(at.X, at.Y));
        shape.Transform = transform;
        dc.DrawGeometry(null, new Pen(Accent, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, shape);
    }
}

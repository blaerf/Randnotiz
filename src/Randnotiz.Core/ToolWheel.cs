namespace Randnotiz.Core;

/// <summary>Werkzeuge im Werkzeugrad. Im Whiteboard Mode die ersten sechs (Belegung vom Nutzer am 05.12.2026 festgelegt, Lage in
/// <see cref="WheelGeometry.ToolOrder"/>); in der normalen Ansicht mit Werkzeugrad (ab 0.20.0) zusätzlich „Blatt bewegen“ und „Objekte“
/// (<see cref="WheelGeometry.EditorToolOrder"/>), weil es dort keine Werkzeugleiste mehr gibt.</summary>
public enum WheelTool { Pen, Pencil, Fountain, Highlighter, Eraser, Lasso, Hand, Objects }

/// <summary>Teile des Werkzeugrads, von innen nach außen. Undo und Redo (ab 0.20.0) sitzen unten auf dem Außenring.</summary>
public enum WheelPart { Outside, Center, Arc, Tool, Color, Width, Close, Ring, Undo, Redo }

/// <summary>Was an einer Stelle des Rads liegt. Index: Werkzeug, Farbe oder Stärkenstufe; Angle: Winkel (für den Bogenregler).</summary>
public readonly record struct WheelHit(WheelPart Part, int Index = -1, double Angle = 0);

/// <summary>Aufbau des Werkzeugrads in DIP, ohne Oberfläche, damit die Maße getestet werden können.
/// Winkel in Grad: 0 ist oben, es geht im Uhrzeigersinn. Abstände gelten für Maßstab 1; das Rad wird nur verkleinert,
/// wenn der Bildschirm kleiner ist als das Rad.
///
///   Mitte (Radius bis 56): aktuelles Werkzeug und seine Werte; antippen klappt Deckkraft und Stiftdruck auf.
///   Bogenregler (56–86): Strichstärke stufenlos, von unten links (−150°) über oben bis unten rechts (+150°).
///   Werkzeugring (88–156): sechs Segmente zu 60° (Whiteboard Mode) bzw. acht zu 45° (normale Ansicht, ab 0.20.0).
///     Ab 0.13.3 außen 6 DIP breiter, damit Symbol und Name auf der Mittellinie Platz haben.
///   Außenring (156–204): links die neun Farben, rechts fünf Stärkenstufen, oben das X, unten Rückgängig und Wiederholen (ab 0.20.0).</summary>
public static class WheelGeometry
{
    public const double Radius = 204;
    public const double CenterRadius = 56;
    public const double ArcOuter = 86, ArcTrack = 71;
    public const double ToolInner = 88, ToolOuter = 156;
    public const double OuterInner = 156, OuterMid = 180;
    /// <summary>Anfang und Ende des Bogenreglers; unten bleibt eine Lücke von 60°.</summary>
    public const double ArcStart = -150, ArcEnd = 150;
    public const int ColorCount = 9, WidthCount = 5;
    /// <summary>Farben von unten links (210°) bis oben links (330°), 15° auseinander (auf dem Außenring rund 45 DIP).</summary>
    public const double ColorFirst = 210, ColorStep = 15;
    /// <summary>Stärkenstufen von rechts oben (40°) bis rechts unten (140°), 25° auseinander (rund 76 DIP).</summary>
    public const double WidthFirst = 40, WidthStep = 25;
    /// <summary>Das X sitzt oben auf dem Außenring; so weit (DIP) um seine Mitte zählt ein Tipp.</summary>
    public const double CloseAngle = 0, CloseHitRadius = 26;
    /// <summary>Rückgängig unten links, Wiederholen unten rechts (ab 0.20.0), zwischen der letzten Stärke (140°) und der ersten Farbe (210°).
    /// 26° auseinander, rund 82 DIP; getroffen wird wie beim X in <see cref="CloseHitRadius"/> um die Mitte.</summary>
    public const double UndoAngle = 193, RedoAngle = 167;
    /// <summary>Mindestabstand des Rads und des Felds daneben zum Bildschirmrand.</summary>
    public const double Margin = 8;
    /// <summary>Abstand zwischen Rad und Feld für Deckkraft und Stiftdruck.</summary>
    public const double PanelGap = 12;

    /// <summary>Winkel eines Punkts relativ zur Mitte, 0 bis unter 360.</summary>
    public static double AngleOf(double dx, double dy)
    {
        var angle = Math.Atan2(dx, -dy) * 180 / Math.PI;
        return angle < 0 ? angle + 360 : angle;
    }

    public static (double X, double Y) PointAt(double angle, double radius)
    {
        var rad = angle * Math.PI / 180;
        return (Math.Sin(rad) * radius, -Math.Cos(rad) * radius);
    }

    /// <summary>Werkzeuge im Uhrzeigersinn ab oben links (−30°, 30°, 90°, 150°, 210°, 270°). Ab 0.13.2 liegt „Auswählen“ unten links und der
    /// Radierer links: In den seitlichen Segmenten ist waagerecht nur Platz für kurze Namen (rund 52 DIP), „Auswählen“ braucht mit Segoe UI 65.</summary>
    public static readonly IReadOnlyList<WheelTool> ToolOrder =
        [WheelTool.Pen, WheelTool.Pencil, WheelTool.Fountain, WheelTool.Highlighter, WheelTool.Lasso, WheelTool.Eraser];

    /// <summary>Rad der normalen Ansicht (ab 0.20.0): acht Segmente zu 45°, im Uhrzeigersinn ab oben links (−22,5°, 22,5°, 67,5° …).
    /// Die sechs Werkzeuge stehen in derselben Folge wie im Whiteboard Mode, „Objekte“ und „Bewegen“ links dahinter.
    /// Lange Namen („Auswählen“, „Textmarker“) liegen in den unteren Segmenten, wo waagerecht mehr Platz ist.</summary>
    public static readonly IReadOnlyList<WheelTool> EditorToolOrder =
        [WheelTool.Pen, WheelTool.Pencil, WheelTool.Fountain, WheelTool.Eraser, WheelTool.Highlighter, WheelTool.Lasso, WheelTool.Objects, WheelTool.Hand];

    /// <summary>Winkel eines Segments: 60° bei sechs, 45° bei acht Werkzeugen.</summary>
    public static double SegmentAngle(IReadOnlyList<WheelTool> order) => 360.0 / order.Count;

    /// <summary>Mitte des Segments eines Werkzeugs im Rad des Whiteboard Mode.</summary>
    public static double ToolAngle(WheelTool tool) => ToolAngle(tool, ToolOrder);

    /// <summary>Mitte des Segments eines Werkzeugs; das erste Segment liegt oben links, halb vor 0°.</summary>
    public static double ToolAngle(WheelTool tool, IReadOnlyList<WheelTool> order)
    {
        var segment = SegmentAngle(order);
        return Normalize(-segment / 2 + segment * order.ToList().IndexOf(tool));
    }

    public static double ColorAngle(int index) => ColorFirst + index * ColorStep;
    public static double WidthAngle(int index) => WidthFirst + index * WidthStep;

    /// <summary>Was liegt an der Stelle (dx, dy) relativ zur Mitte im Rad des Whiteboard Mode? Erwartet Maßstab 1.</summary>
    public static WheelHit HitTest(double dx, double dy) => HitTest(dx, dy, ToolOrder);

    /// <summary>Was liegt an der Stelle (dx, dy) relativ zur Mitte? Erwartet Maßstab 1.</summary>
    public static WheelHit HitTest(double dx, double dy, IReadOnlyList<WheelTool> order)
    {
        var r = Math.Sqrt(dx * dx + dy * dy);
        var angle = AngleOf(dx, dy);
        if (r > Radius) return new(WheelPart.Outside);
        if (r <= CenterRadius) return new(WheelPart.Center);
        if (r <= ArcOuter)
            return InArcGap(angle) ? new(WheelPart.Ring) : new(WheelPart.Arc, Angle: angle);
        if (r <= ToolInner) return new(WheelPart.Ring);
        if (r <= ToolOuter)
        {
            var segment = SegmentAngle(order);
            return new(WheelPart.Tool, (int)order[(int)(Normalize(angle + segment) / segment) % order.Count]);
        }
        if (NearButton(dx, dy, CloseAngle)) return new(WheelPart.Close);
        if (NearButton(dx, dy, UndoAngle)) return new(WheelPart.Undo);
        if (NearButton(dx, dy, RedoAngle)) return new(WheelPart.Redo);
        for (var i = 0; i < ColorCount; i++)
            if (Math.Abs(Difference(angle, ColorAngle(i))) <= ColorStep / 2) return new(WheelPart.Color, i);
        for (var i = 0; i < WidthCount; i++)
            if (Math.Abs(Difference(angle, WidthAngle(i))) <= WidthStep / 2) return new(WheelPart.Width, i);
        return new(WheelPart.Ring);
    }

    /// <summary>Liegt die Stelle auf einem runden Knopf des Außenrings (X, Rückgängig, Wiederholen)?</summary>
    private static bool NearButton(double dx, double dy, double angle)
    {
        var (cx, cy) = PointAt(angle, OuterMid);
        return Math.Sqrt((dx - cx) * (dx - cx) + (dy - cy) * (dy - cy)) <= CloseHitRadius;
    }

    /// <summary>Der Bogenregler hat unten eine Lücke; dort liegt nichts.</summary>
    public static bool InArcGap(double angle)
    {
        var signed = Signed(angle);
        return signed > ArcEnd || signed < ArcStart;
    }

    /// <summary>Anteil 0 bis 1 entlang des Bogens. Beim Ziehen über die Lücke hinaus bleibt der Regler am näheren Ende stehen.</summary>
    public static double ArcFraction(double angle)
        => (Math.Clamp(Signed(angle), ArcStart, ArcEnd) - ArcStart) / (ArcEnd - ArcStart);

    public static double ArcAngle(double fraction) => Normalize(ArcStart + Math.Clamp(fraction, 0, 1) * (ArcEnd - ArcStart));

    /// <summary>Strichstärke am Winkel des Bogenreglers, linear über den Bereich des Werkzeugs, in 0,1-mm-Schritten wie der bisherige Regler.</summary>
    public static double WidthAtArc(InkKind kind, double angle)
    {
        var range = ToolSettings.Ranges[kind];
        var width = range.MinWidthMm + ArcFraction(angle) * (range.MaxWidthMm - range.MinWidthMm);
        return Math.Clamp(Math.Round(width, 1), range.MinWidthMm, range.MaxWidthMm);
    }

    public static double ArcAngleForWidth(InkKind kind, double widthMm)
    {
        var range = ToolSettings.Ranges[kind];
        return ArcAngle((widthMm - range.MinWidthMm) / (range.MaxWidthMm - range.MinWidthMm));
    }

    /// <summary>Fünf feste Stärken je Werkzeug zum direkten Antippen. Die Startwerte der Werkzeuge sind jeweils dabei.</summary>
    public static IReadOnlyList<double> WidthSteps(InkKind kind) => kind switch
    {
        InkKind.Pencil => [0.2, 0.3, 0.5, 1.0, 2.0],
        InkKind.Fountain => [0.5, 1.0, 1.5, 2.5, 4.0],
        InkKind.Highlighter => [3, 5, 7, 9, 12],
        _ => [0.3, 0.5, 1.0, 2.0, 3.5],
    };

    /// <summary>Wo das Rad erscheint: möglichst mit der Mitte am Aufrufort, aber immer ganz auf dem Bildschirm (mit Rand).
    /// Ist der Bildschirm kleiner als das Rad, wird es so weit verkleinert, dass es passt.</summary>
    public static WheelPlacement Place(double x, double y, double screenWidth, double screenHeight)
    {
        var scale = Math.Min(1, Math.Min(screenWidth - 2 * Margin, screenHeight - 2 * Margin) / (2 * Radius));
        scale = Math.Max(scale, 0.1);
        var r = Radius * scale;
        return new(Keep(x, r, screenWidth), Keep(y, r, screenHeight), scale);
    }

    /// <summary>Feld für Deckkraft und Stiftdruck neben dem Rad: rechts, sonst links, sonst darunter, sonst darüber;
    /// passt es nirgends daneben, liegt es unten über dem Rad. Immer ganz auf dem Bildschirm.</summary>
    public static (double Left, double Top) PlacePanel(WheelPlacement wheel, double width, double height, double screenWidth, double screenHeight)
    {
        var r = Radius * wheel.Scale;
        var top = Math.Clamp(wheel.CenterY - height / 2, Margin, Math.Max(Margin, screenHeight - Margin - height));
        var left = Math.Clamp(wheel.CenterX - width / 2, Margin, Math.Max(Margin, screenWidth - Margin - width));
        if (wheel.CenterX + r + PanelGap + width <= screenWidth - Margin) return (wheel.CenterX + r + PanelGap, top);
        if (wheel.CenterX - r - PanelGap - width >= Margin) return (wheel.CenterX - r - PanelGap - width, top);
        if (wheel.CenterY + r + PanelGap + height <= screenHeight - Margin) return (left, wheel.CenterY + r + PanelGap);
        if (wheel.CenterY - r - PanelGap - height >= Margin) return (left, wheel.CenterY - r - PanelGap - height);
        return (left, Math.Max(Margin, screenHeight - Margin - height));
    }

    private static double Keep(double value, double r, double screen)
        => screen - 2 * Margin < 2 * r ? screen / 2 : Math.Clamp(value, Margin + r, screen - Margin - r);

    private static double Normalize(double angle) => (angle % 360 + 360) % 360;

    /// <summary>Winkel zwischen −180 und 180.</summary>
    private static double Signed(double angle)
    {
        var a = Normalize(angle);
        return a > 180 ? a - 360 : a;
    }

    private static double Difference(double a, double b) => Signed(a - b);
}

/// <summary>Mitte des Rads auf dem Bildschirm und sein Maßstab (1 = volle Größe).</summary>
public readonly record struct WheelPlacement(double CenterX, double CenterY, double Scale);

/// <summary>Erkennt den langen Druck mit der Stiftspitze, der das Werkzeugrad öffnet. Werte ab 0.13.1 aus der Messung des Nutzers
/// auf dem Surface Pro 9 vom 05.12.2026 (36 Halteversuche, 30 Schreibkontakte, siehe docs/whiteboard.md):
/// Beim Aufsetzen rutscht die Spitze kurz, danach liegt sie sehr ruhig. Ein kurzer Strich mit anschließender Denkpause wandert dagegen weiter.
///   - Der Stift darf sich während der ganzen Haltezeit höchstens <see cref="Limit"/> vom Aufsetzpunkt entfernen (Rutscher ja, kurzer Strich nein).
///   - Nach der Aufsetzphase (<see cref="Settle"/>) ist der erste Punkt die Ruhelage; davon höchstens <see cref="Tolerance"/> (Zittern).
///   - Beides <see cref="HoldTime"/> lang.
/// Hat der Stift eine Grenze einmal überschritten, ist der Kontakt ein Strich und bleibt es, auch wenn er danach still steht.</summary>
public sealed class PressAndHold
{
    public static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);
    /// <summary>15 DIP vom Aufsetzpunkt (Surface Pro 9: bei 150 % rund 2,1 mm, bei 200 % rund 2,9 mm).</summary>
    public const double Limit = 15;
    /// <summary>10 DIP um die Ruhelage (bei 150 % rund 1,4 mm, bei 200 % rund 1,9 mm).</summary>
    public const double Tolerance = 10;

    private double _x, _y, _start;
    private (double X, double Y)? _rest;

    public bool Armed { get; private set; }

    /// <param name="ms">Zeitpunkt in Millisekunden (beliebiger, gleichbleibender Ursprung).</param>
    public void Start(double x, double y, double ms)
    {
        (_x, _y, _start) = (x, y, ms);
        _rest = null;
        Armed = true;
    }

    /// <summary>Liefert, ob der Kontakt noch ein möglicher langer Druck ist.</summary>
    public bool Move(double x, double y, double ms)
    {
        if (!Armed) return false;
        if (Distance(x, y, _x, _y) > Limit) Armed = false;
        else if (ms - _start >= Settle.TotalMilliseconds)
        {
            _rest ??= (x, y);
            if (Distance(x, y, _rest.Value.X, _rest.Value.Y) > Tolerance) Armed = false;
        }
        return Armed;
    }

    public void Stop() => Armed = false;

    private static double Distance(double x0, double y0, double x1, double y1) => Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));
}

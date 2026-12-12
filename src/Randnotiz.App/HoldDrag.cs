using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Randnotiz.App;

/// <summary>Was gezogen wird. Aus <paramref name="Source"/> entsteht die Miniatur am Stift (ab 0.19.0); das Element selbst bleibt
/// blass an seinem Platz. <paramref name="Count"/> über 1: Stapel mit Zahl (mehrere Notizen).
/// <paramref name="CurrentSource"/>: in Listen, die Einträge wiederverwenden (Seitenleiste), das Element, das den Inhalt gerade zeigt.</summary>
public sealed record DragItem(object Payload, FrameworkElement Source, int Count = 1, Func<FrameworkElement?>? CurrentSource = null);

/// <summary>Wohin es fallen würde, in Koordinaten der Zieh-Fläche. Ohne <paramref name="IsGap"/>: <paramref name="Area"/> ist das Ziel
/// (ein Ordner) und wird hervorgehoben. Mit <paramref name="IsGap"/>: <paramref name="Area"/> ist der Platz, an dem der Eintrag landet;
/// die Einträge in <paramref name="Rows"/> ab der Stelle <paramref name="Gap"/> rücken um seine Höhe nach unten und machen Platz.</summary>
public sealed record DropSpot(object Target, Rect Area, bool IsGap, IReadOnlyList<(int Index, FrameworkElement Row)>? Rows = null, int Gap = 0);

/// <summary>Ziehen nach kurzem Halten (ab 0.18.0), gleich für Stift, Finger und Maus: Erst wer
/// <see cref="Randnotiz.Core.PressAndHold.HoldTime"/> lang ruhig hält (wie beim Werkzeugrad), zieht. Ohne Halten bleibt alles wie bisher:
/// Tippen öffnet, der Finger rollt die Liste. Die Zieh-Fläche fängt die Eingabe ab, sobald das Ziehen beginnt;
/// der gedrückte Knopf löst dann keinen Klick mehr aus. Loslassen ohne gültiges Ziel ändert nichts.</summary>
public sealed class HoldDrag
{
    /// <summary>So nah am oberen oder unteren Rand einer Liste rollt sie mit.</summary>
    private const double EdgeZone = 56;
    /// <summary>Weg je Takt ganz am Rand; weiter innen langsamer.</summary>
    private const double MaxScrollStep = 16;
    /// <summary>So blass bleibt das Original an seinem Platz, solange seine Miniatur gezogen wird.</summary>
    private const double DimmedOpacity = 0.35;
    /// <summary>So lange brauchen die Einträge, um Platz zu machen oder zurückzurücken.</summary>
    private static readonly TimeSpan MakeRoomTime = TimeSpan.FromMilliseconds(120);

    private enum Pointer { None, Mouse, Pen, Touch }

    private readonly FrameworkElement _root;
    private readonly Func<Point, DragItem?> _pick;
    private readonly Func<object, Point, DropSpot?> _aim;
    private readonly Action<object, object> _drop;
    private readonly Func<IEnumerable<ScrollViewer>> _scrollers;
    private readonly HoldWatcher _hold = new();
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };

    private Pointer _pointer;
    private TouchDevice? _touch;
    private StylusDevice? _stylus;
    private DragItem? _item;
    private DropSpot? _spot;
    private DragAdorner? _adorner;
    private Point _last;
    /// <summary>Das blasse Original und seine eigene Deckkraft.</summary>
    private (FrameworkElement Element, double Opacity)? _dimmed;
    /// <summary>Einträge, die gerade Platz machen, mit ihrem Versatz nach unten.</summary>
    private readonly Dictionary<FrameworkElement, double> _shifted = [];
    /// <summary>Lage des Originals beim Greifen; ohne Ziel fliegt die Miniatur dorthin zurück.</summary>
    private Rect _startBounds;
    /// <summary>Ein Finger hat gezogen; seine nachgereichten Mausmeldungen dürfen nichts auslösen.</summary>
    private bool _swallowFingerMouse;
    /// <summary>Gerade wird die Eingabe von Hand übergeben oder freigegeben: ein Verlust ist dann kein Abbruch.</summary>
    private bool _releasing;

    /// <param name="root">Zieh-Fläche: Quellen und Ziele liegen darin, alle Stellen sind in ihren Koordinaten.</param>
    /// <param name="pick">Was an der Stelle gegriffen wird, sonst null (dann geschieht nichts).</param>
    /// <param name="aim">Ziel an der Stelle für den gezogenen Inhalt; null, wenn es dort nicht hinfallen kann.</param>
    /// <param name="drop">Inhalt und Ziel nach dem Loslassen über einem gültigen Ziel.</param>
    /// <param name="scrollers">Listen, die beim Ziehen an ihrem Rand mitrollen.</param>
    public HoldDrag(FrameworkElement root, Func<Point, DragItem?> pick, Func<object, Point, DropSpot?> aim, Action<object, object> drop,
        Func<IEnumerable<ScrollViewer>> scrollers)
    {
        (_root, _pick, _aim, _drop, _scrollers) = (root, pick, aim, drop, scrollers);
        _hold.Held += OnHeld;
        _scrollTimer.Tick += (_, _) => ScrollAtEdge();

        // Nach einem Fingerziehen reicht WPF die nachgebaute Maus des Fingers nach: Drücken und Loslassen an der Stelle, wo der Finger
        // aufgesetzt hat. Das wäre ein Klick auf die gezogene Karte. Diese Meldungen gehen ins Leere, bis das Loslassen durch ist.
        root.PreviewMouseDown += (_, e) =>
        {
            if (_swallowFingerMouse && IsFinger(e.StylusDevice)) e.Handled = true;
        };
        root.PreviewMouseUp += (_, e) =>
        {
            if (!_swallowFingerMouse || !IsFinger(e.StylusDevice)) return;
            e.Handled = true;
            _swallowFingerMouse = false;
        };

        // Maus: nur eine echte Maus. Stift und Finger kommen über ihre eigenen Ereignisse; ihre nachgebauten Mausmeldungen zählen nicht.
        root.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice is not null || IsDragging) return; // ein früherer Druck, dessen Abheben woanders ankam, zählt nicht mehr
            Press(Pointer.Mouse, e.GetPosition(root));
        };
        root.PreviewMouseMove += (_, e) =>
        {
            if (_pointer == Pointer.Mouse && e.StylusDevice is null) Follow(e.GetPosition(root), e);
        };
        root.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_pointer == Pointer.Mouse && e.StylusDevice is null) Release(e.GetPosition(root), e);
        };
        // Das Ereignis steigt auch auf, wenn der gedrückte Knopf seine Eingabe an die Zieh-Fläche abgibt; abgebrochen wird nur,
        // wenn die Fläche selbst sie verliert (etwa durch ein Fenster, das sich öffnet).
        root.LostMouseCapture += (_, _) =>
        {
            if (_pointer == Pointer.Mouse && IsDragging && !_releasing && Mouse.Captured != _root) End();
        };

        root.PreviewStylusDown += (_, e) =>
        {
            if (IsFinger(e.StylusDevice) || IsDragging) return;
            _stylus = e.StylusDevice;
            Press(Pointer.Pen, e.GetPosition(root));
        };
        root.PreviewStylusMove += (_, e) =>
        {
            if (_pointer == Pointer.Pen && e.StylusDevice == _stylus) Follow(e.GetPosition(root), e);
        };
        root.PreviewStylusUp += (_, e) =>
        {
            if (_pointer == Pointer.Pen && e.StylusDevice == _stylus) Release(e.GetPosition(root), e);
        };
        root.LostStylusCapture += (_, e) =>
        {
            if (_pointer == Pointer.Pen && e.StylusDevice == _stylus && IsDragging && !_releasing && e.StylusDevice.Captured != _root) End();
        };

        root.PreviewTouchDown += (_, e) =>
        {
            if (IsDragging) return;
            _swallowFingerMouse = false; // ein neuer Finger: alte Meldungen sind durch
            _touch = e.TouchDevice;
            Press(Pointer.Touch, e.GetTouchPoint(root).Position);
        };
        root.PreviewTouchMove += (_, e) =>
        {
            if (_pointer == Pointer.Touch && e.TouchDevice == _touch) Follow(e.GetTouchPoint(root).Position, e);
        };
        root.PreviewTouchUp += (_, e) =>
        {
            if (_pointer == Pointer.Touch && e.TouchDevice == _touch) Release(e.GetTouchPoint(root).Position, e);
        };
        root.LostTouchCapture += (_, e) =>
        {
            if (_pointer == Pointer.Touch && e.TouchDevice == _touch && IsDragging && !_releasing && e.TouchDevice.Captured != _root) End();
        };
    }

    public bool IsDragging => _item is not null;

    /// <summary>Der Finger kommt über die Touch-Ereignisse, die zusammen mit der Rollbewegung der Listen ausgewertet werden.</summary>
    private static bool IsFinger(StylusDevice? device) => device?.TabletDevice?.Type == TabletDeviceType.Touch;

    private void Press(Pointer pointer, Point at)
    {
        _pointer = pointer;
        _last = at;
        _hold.Start(at);
    }

    private void Follow(Point at, RoutedEventArgs e)
    {
        if (!IsDragging)
        {
            _hold.Move([at]);
            return;
        }
        if (_pointer != Pointer.Touch) e.Handled = true; // Fingerbewegungen laufen weiter wie das Abheben, siehe Release
        Update(at);
    }

    private void Release(Point at, RoutedEventArgs e)
    {
        _hold.Stop();
        if (!IsDragging)
        {
            Reset();
            return;
        }
        // Das Abheben läuft weiter (nicht als erledigt markiert), damit WPF die nachgebaute Maus von Stift und Finger wieder loslässt;
        // sonst hielte es die Taste für gedrückt, und der nächste Tipp käme nicht als Klick an. Einen Klick löst das Abheben nicht aus:
        // Gedrückt wurde bis hierher nur die Zieh-Fläche.
        Update(at);
        var (item, spot) = (_item!, _spot);
        End(lifted: true, spot switch
        {
            null => DragAdorner.Flight.Back(_startBounds),
            { IsGap: true } => DragAdorner.Flight.IntoGap(spot.Area),
            _ => DragAdorner.Flight.IntoFolder(spot.Area),
        });
        // Erst wenn WPF das Abheben ganz verarbeitet hat: Das Ablegen baut Listen neu auf, und der Eintrag unter dem Finger
        // muss die nachgebaute Maus des Fingers noch loslassen können. Sonst ginge der nächste Tipp an die alte Fingerstelle.
        if (spot is not null) _root.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _drop(item.Payload, spot.Target));
    }

    private void OnHeld(Point at)
    {
        if (_pointer == Pointer.None) return;
        if (_pick(at) is not { } item)
        {
            Reset();
            return;
        }
        _item = item;
        _releasing = true; // die Eingabe wechselt gleich den Besitzer; das ist kein Abbruch
        try
        {
            if (_pointer == Pointer.Touch && _touch is { } touch)
            {
                _swallowFingerMouse = true;
                touch.Capture(_root);
                // Eine Liste, die der Finger schon ein Stück gerollt hat, rollt ab jetzt nicht mehr mit.
                foreach (var scroller in _scrollers())
                    if (Manipulation.IsManipulationActive(scroller)) Manipulation.CompleteManipulation(scroller);
                // Hat ein Knopf die nachgebaute Maus des Fingers schon an sich gezogen, verliert er sie: kein Klick beim Abheben.
                if (Mouse.Captured is Visual pressed && pressed.IsDescendantOf(_root)) Mouse.Capture(_root);
            }
            else
            {
                _stylus?.Capture(_root);
                Mouse.Capture(_root); // nimmt dem gedrückten Knopf die Eingabe: kein Klick beim Loslassen
            }
        }
        finally { _releasing = false; }
        if (!IsDragging) return;
        _startBounds = BoundsIn(_root, item.Source);
        if (AdornerLayer.GetAdornerLayer(_root) is { } layer)
        {
            // Erst das Bild, dann blass machen: Die Miniatur zeigt das Original in voller Farbe.
            _adorner = new DragAdorner(_root, Snapshot(item.Source), _startBounds, at, item.Count);
            layer.Add(_adorner);
        }
        Dim(item.Source);
        Update(at);
        _scrollTimer.Start();
    }

    private void Update(Point at)
    {
        _last = at;
        _spot = _aim(_item!.Payload, at);
        if (_item.CurrentSource?.Invoke() is var current && _item.CurrentSource is not null && current != _dimmed?.Element)
        {
            Undim();
            if (current is not null) Dim(current);
        }
        MakeRoom(_spot);
        _adorner?.Show(at, _spot is { IsGap: false } folder ? folder.Area : null);
    }

    private void Dim(FrameworkElement element)
    {
        _dimmed = (element, element.Opacity);
        element.Opacity = DimmedOpacity;
    }

    private void Undim()
    {
        if (_dimmed is { } dimmed) dimmed.Element.Opacity = dimmed.Opacity;
        _dimmed = null;
    }

    /// <summary>Einträge ab der Lücke rücken um die Höhe des gezogenen Eintrags nach unten, alle anderen zurück an ihren Platz.</summary>
    private void MakeRoom(DropSpot? spot)
    {
        var wanted = new Dictionary<FrameworkElement, double>();
        if (spot is { IsGap: true, Rows: { } rows })
            foreach (var (index, row) in rows) wanted[row] = index >= spot.Gap ? spot.Area.Height : 0;
        foreach (var row in _shifted.Keys.Union(wanted.Keys).ToList())
        {
            var y = wanted.GetValueOrDefault(row);
            if (_shifted.GetValueOrDefault(row) != y) Shift(row, y, animate: true);
            if (y == 0) _shifted.Remove(row);
            else _shifted[row] = y;
        }
    }

    /// <summary>Beim Ende sofort und ohne Bewegung: Danach baut das Ablegen die Liste ohnehin neu auf.</summary>
    private void ClearRoom()
    {
        foreach (var row in _shifted.Keys) Shift(row, 0, animate: false);
        _shifted.Clear();
    }

    private static void Shift(FrameworkElement row, double y, bool animate)
    {
        if (row.RenderTransform is not TranslateTransform { IsFrozen: false } move)
        {
            move = new TranslateTransform();
            row.RenderTransform = move;
        }
        if (!animate)
        {
            move.BeginAnimation(TranslateTransform.YProperty, null);
            move.Y = y;
            return;
        }
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, MakeRoomTime) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>Bild des Elements so, wie es gerade zu sehen ist, scharf in der Auflösung des Bildschirms.</summary>
    private static BitmapSource Snapshot(FrameworkElement element)
    {
        var dpi = VisualTreeHelper.GetDpi(element);
        var size = element.RenderSize;
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(size.Width * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(size.Height * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Über einen Pinsel: Direkt gerendert läge das Element um seine Lage im Fenster versetzt im Bild.
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(size));
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    /// <param name="lifted">Beim Abheben: Den Finger gibt WPF danach selbst frei. Gäbe ihn die Zieh-Fläche schon jetzt frei,
    /// bliebe die nachgebaute Maus des Fingers gedrückt, und der nächste Stifttipp ginge an die alte Fingerstelle.</param>
    /// <param name="flight">Wohin die Miniatur zum Schluss fliegt; ohne Angabe verschwindet sie sofort (Abbruch).</param>
    private void End(bool lifted = false, DragAdorner.Flight? flight = null)
    {
        _releasing = true;
        try
        {
            if (_pointer == Pointer.Touch && !lifted) _touch?.Capture(null);
            if (_pointer == Pointer.Pen && _stylus?.Captured == _root) _stylus.Capture(null);
            if (Mouse.Captured == _root) Mouse.Capture(null);
        }
        finally { _releasing = false; }
        ClearRoom();
        Undim();
        if (_adorner is { } adorner)
        {
            var layer = AdornerLayer.GetAdornerLayer(_root);
            if (flight is null) layer?.Remove(adorner);
            else adorner.FlyAway(flight, () => layer?.Remove(adorner));
        }
        Reset();
    }

    private void Reset()
    {
        _hold.Stop();
        _scrollTimer.Stop();
        _pointer = Pointer.None;
        _touch = null;
        _stylus = null;
        _item = null;
        _spot = null;
        _adorner = null;
    }

    private void ScrollAtEdge()
    {
        foreach (var scroller in _scrollers())
        {
            if (!scroller.IsVisible || !scroller.IsDescendantOf(_root)) continue;
            var area = scroller.TransformToAncestor(_root).TransformBounds(new Rect(scroller.RenderSize));
            if (_last.X < area.Left || _last.X > area.Right) continue;
            var step = 0.0;
            if (_last.Y < area.Top + EdgeZone && _last.Y > area.Top - EdgeZone) step = -Speed(_last.Y - area.Top);
            else if (_last.Y > area.Bottom - EdgeZone && _last.Y < area.Bottom + EdgeZone) step = Speed(area.Bottom - _last.Y);
            if (step == 0) continue;
            var before = scroller.VerticalOffset;
            scroller.ScrollToVerticalOffset(before + step);
            scroller.UpdateLayout();
            if (scroller.VerticalOffset != before) Update(_last);
        }
    }

    /// <summary>Am Rand und darüber hinaus am schnellsten, am inneren Ende der Randzone langsam.</summary>
    private static double Speed(double distanceInside)
        => MaxScrollStep * Math.Clamp(1 - distanceInside / EdgeZone, 0.2, 1);

    // --- Hilfen für die Aufrufer ---

    /// <summary>Das oberste Element an der Stelle und seine Vorfahren bis zur Zieh-Fläche: das erste, auf das <paramref name="match"/> passt.</summary>
    public static T? FindAt<T>(FrameworkElement root, Point at, Func<DependencyObject, T?> match) where T : class
    {
        if (root.InputHitTest(at) is not DependencyObject hit) return null;
        for (DependencyObject? current = hit; current is not null && current != root; current = Parent(current))
            if (match(current) is { } found) return found;
        return null;
    }

    /// <summary>Wie <see cref="FindAt{T}"/>, für Werte wie Kennungen.</summary>
    public static T? FindValueAt<T>(FrameworkElement root, Point at, Func<DependencyObject, T?> match) where T : struct
    {
        if (root.InputHitTest(at) is not DependencyObject hit) return null;
        for (DependencyObject? current = hit; current is not null && current != root; current = Parent(current))
            if (match(current) is { } found) return found;
        return null;
    }

    private static DependencyObject? Parent(DependencyObject element)
        => element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    /// <summary>Lage eines Elements in Koordinaten der Zieh-Fläche.</summary>
    public static Rect BoundsIn(FrameworkElement root, FrameworkElement element)
        => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    /// <summary>Die Rollfläche in einer Liste (etwa der ListBox der Seiten).</summary>
    public static ScrollViewer? ScrollerIn(DependencyObject element)
    {
        if (element is ScrollViewer scroller) return scroller;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (ScrollerIn(VisualTreeHelper.GetChild(element, i)) is { } found) return found;
        return null;
    }

    /// <summary>Lücke zwischen den Einträgen einer senkrechten Liste, über der die Stelle liegt, und der Platz, den der gezogene Eintrag
    /// (Höhe <paramref name="height"/>) dort einnimmt. <paramref name="rows"/>: die sichtbaren Einträge mit ihrer Stelle in der ganzen Liste,
    /// von oben nach unten. Gerechnet wird mit den Plätzen ohne das Platzmachen, sonst spränge die Lücke hin und her.</summary>
    public static (int Gap, Rect Slot)? GapAt(FrameworkElement root, Point at, IEnumerable<(int Index, FrameworkElement Row)> rows, double height)
    {
        (int Index, Rect Bounds)? last = null;
        foreach (var (index, row) in rows)
        {
            var bounds = BoundsIn(root, row);
            if (row.RenderTransform is TranslateTransform move) bounds.Offset(0, -move.Y);
            if (at.Y < bounds.Top + bounds.Height / 2) return (index, new Rect(bounds.Left, bounds.Top, bounds.Width, height));
            last = (index, bounds);
        }
        if (last is not { } end) return null;
        return (end.Index + 1, new Rect(end.Bounds.Left, end.Bounds.Bottom, end.Bounds.Width, height));
    }
}

/// <summary>Zeichnet beim Ziehen die Miniatur am Stift (ab 0.19.0) und den hervorgehobenen Zielordner. Nimmt keine Eingabe an.
/// Nach dem Loslassen fliegt die Miniatur kurz in den Ordner, an ihren neuen Platz oder ohne Ziel zurück.</summary>
internal sealed class DragAdorner : Adorner
{
    /// <summary>Verkleinerung der Miniatur: rund 220 DIP breit, aber nicht kleiner als 45 % und nicht größer als 75 %.</summary>
    private const double TargetWidth = 220, MinScale = 0.45, MaxScale = 0.75;
    private const double Opacity0 = 0.85;
    private static readonly TimeSpan FlightTime = TimeSpan.FromMilliseconds(200);

    /// <summary>Ziel des Schlussflugs: Endlage und Deckkraft am Ende.</summary>
    public sealed record Flight(Rect To, double EndOpacity)
    {
        /// <summary>In den Ordner: schrumpft auf seine Mitte zusammen.</summary>
        public static Flight IntoFolder(Rect folder) => new(new Rect(folder.X + folder.Width / 2 - 8, folder.Y + folder.Height / 2 - 6, 16, 12), 0);
        /// <summary>An den neuen Platz: wächst auf volle Größe an der Lücke und verblasst.</summary>
        public static Flight IntoGap(Rect slot) => new(slot, 0.2);
        /// <summary>Ohne Ziel: zurück auf das Original.</summary>
        public static Flight Back(Rect original) => new(original, 0);
    }

    private readonly BitmapSource _picture;
    private readonly Size _size;
    private readonly Vector _grab;
    private readonly double _scale;
    private readonly int _count;
    private readonly Brush _accent = (Brush)Application.Current.FindResource("Accent");
    private readonly Brush _soft = (Brush)Application.Current.FindResource("Hover");
    private readonly Brush _line = (Brush)Application.Current.FindResource("Line");
    private Point _at;
    private Rect? _folder;
    private (Rect From, Flight Flight, DateTime Start)? _flying;

    /// <param name="original">Lage des Originals; <paramref name="at"/>: wo es gegriffen wurde. Diese Stelle bleibt unter dem Stift.</param>
    public DragAdorner(UIElement adorned, BitmapSource picture, Rect original, Point at, int count) : base(adorned)
    {
        IsHitTestVisible = false;
        (_picture, _size, _count, _at) = (picture, original.Size, count, at);
        _grab = at - original.TopLeft;
        _scale = Math.Clamp(TargetWidth / Math.Max(1, original.Width), MinScale, MaxScale);
    }

    public void Show(Point at, Rect? folder)
    {
        (_at, _folder) = (at, folder);
        InvalidateVisual();
    }

    /// <summary>Lage der Miniatur am Stift.</summary>
    private Rect Mini => new(_at - _grab * _scale, new Size(_size.Width * _scale, _size.Height * _scale));

    public void FlyAway(Flight flight, Action done)
    {
        _flying = (Mini, flight, DateTime.Now);
        _folder = null;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            InvalidateVisual();
            if (DateTime.Now - _flying.Value.Start < FlightTime) return;
            timer.Stop();
            done();
        };
        timer.Start();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_folder is { } folder)
        {
            var soft = _soft.CloneCurrentValue();
            soft.Opacity = 0.6;
            dc.DrawRoundedRectangle(soft, new Pen(_accent, 3), folder, 8, 8);
        }

        var box = Mini;
        var opacity = Opacity0;
        if (_flying is { } flying)
        {
            var t = Math.Clamp((DateTime.Now - flying.Start).TotalMilliseconds / FlightTime.TotalMilliseconds, 0, 1);
            var eased = 1 - (1 - t) * (1 - t); // schnell los, sanft an
            var (from, to) = (flying.From, flying.Flight.To);
            box = new Rect(from.X + (to.X - from.X) * eased, from.Y + (to.Y - from.Y) * eased,
                from.Width + (to.Width - from.Width) * eased, from.Height + (to.Height - from.Height) * eased);
            opacity = Opacity0 + (flying.Flight.EndOpacity - Opacity0) * eased;
        }
        if (box.Width < 1 || box.Height < 1) return;

        dc.PushOpacity(opacity);
        // Weicher Schatten: einige durchscheinende Flächen, nach unten versetzt
        for (var i = 3; i >= 1; i--)
        {
            var shadow = box;
            shadow.Inflate(i * 2, i * 2);
            shadow.Offset(0, 4);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(18, 0, 0, 0)), null, shadow, 10, 10);
        }
        // Mehrere Notizen: zwei Karten dahinter
        if (_count > 1)
            foreach (var offset in new[] { 10.0, 5.0 })
            {
                var back = box;
                back.Offset(offset, offset);
                dc.DrawRoundedRectangle(ThemeManager.Brush("SolidSurface"), new Pen(_line, 1.5), back, 8, 8);
            }
        dc.PushClip(new RectangleGeometry(box, 8, 8));
        dc.DrawRectangle(Brushes.White, null, box);
        dc.DrawImage(_picture, box);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(_accent, 2), box, 8, 8);
        if (_count > 1) DrawBadge(dc, box);
        dc.Pop();
    }

    /// <summary>Zahl der gezogenen Notizen in einem grünen Kreis an der rechten oberen Ecke.</summary>
    private void DrawBadge(DrawingContext dc, Rect box)
    {
        var text = new FormattedText(_count.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 17, ThemeManager.Brush("OnAccent"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var radius = Math.Max(15, text.Width / 2 + 8);
        var center = new Point(box.Right, box.Top);
        dc.DrawEllipse(_accent, new Pen(ThemeManager.Brush("SolidSurface"), 2), center, radius, 15);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }
}

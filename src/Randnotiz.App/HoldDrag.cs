using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Randnotiz.App;

/// <summary>Was gezogen wird: der Inhalt für den Aufrufer und die Beschriftung, die unter dem Stift oder Finger mitwandert.</summary>
public sealed record DragItem(object Payload, string Label);

/// <summary>Wohin es fallen würde. <paramref name="Area"/> in Koordinaten der Zieh-Fläche.
/// <paramref name="IsGap"/>: eine Linie zeigt die Einfügestelle; sonst wird das Ziel (ein Ordner) hervorgehoben.</summary>
public sealed record DropSpot(object Target, Rect Area, bool IsGap);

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
        End(lifted: true);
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
        if (AdornerLayer.GetAdornerLayer(_root) is { } layer)
        {
            _adorner = new DragAdorner(_root, item.Label);
            layer.Add(_adorner);
        }
        Update(at);
        _scrollTimer.Start();
    }

    private void Update(Point at)
    {
        _last = at;
        _spot = _aim(_item!.Payload, at);
        _adorner?.Show(at, _spot);
    }

    /// <param name="lifted">Beim Abheben: Den Finger gibt WPF danach selbst frei. Gäbe ihn die Zieh-Fläche schon jetzt frei,
    /// bliebe die nachgebaute Maus des Fingers gedrückt, und der nächste Stifttipp ginge an die alte Fingerstelle.</param>
    private void End(bool lifted = false)
    {
        _releasing = true;
        try
        {
            if (_pointer == Pointer.Touch && !lifted) _touch?.Capture(null);
            if (_pointer == Pointer.Pen && _stylus?.Captured == _root) _stylus.Capture(null);
            if (Mouse.Captured == _root) Mouse.Capture(null);
        }
        finally { _releasing = false; }
        if (_adorner is not null) AdornerLayer.GetAdornerLayer(_root)?.Remove(_adorner);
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

    /// <summary>Lücke zwischen den Einträgen einer senkrechten Liste, über der die Stelle liegt, und die Linie dafür.
    /// <paramref name="rows"/>: die sichtbaren Einträge mit ihrer Stelle in der ganzen Liste, von oben nach unten.</summary>
    public static (int Gap, Rect Line)? GapAt(FrameworkElement root, Point at, IEnumerable<(int Index, FrameworkElement Row)> rows)
    {
        const double LineThickness = 4;
        (int Index, Rect Bounds)? last = null;
        foreach (var (index, row) in rows)
        {
            var bounds = BoundsIn(root, row);
            if (at.Y < bounds.Top + bounds.Height / 2)
                return (index, new Rect(bounds.Left, bounds.Top - LineThickness / 2, bounds.Width, LineThickness));
            last = (index, bounds);
        }
        if (last is not { } end) return null;
        return (end.Index + 1, new Rect(end.Bounds.Left, end.Bounds.Bottom - LineThickness / 2, end.Bounds.Width, LineThickness));
    }
}

/// <summary>Zeichnet beim Ziehen das Ziel (Rahmen oder Einfügelinie) und die Beschriftung unter dem Stift. Nimmt keine Eingabe an.</summary>
internal sealed class DragAdorner : Adorner
{
    private readonly string _label;
    private readonly Brush _accent = (Brush)Application.Current.FindResource("Accent");
    private readonly Brush _soft = (Brush)Application.Current.FindResource("AccentSoft");
    private Point _at;
    private DropSpot? _spot;

    public DragAdorner(UIElement adorned, string label) : base(adorned)
    {
        _label = label;
        IsHitTestVisible = false;
    }

    public void Show(Point at, DropSpot? spot)
    {
        (_at, _spot) = (at, spot);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_spot is { } spot)
        {
            if (spot.IsGap) dc.DrawRoundedRectangle(_accent, null, spot.Area, 2, 2);
            else
            {
                var soft = _soft.CloneCurrentValue();
                soft.Opacity = 0.6;
                dc.DrawRoundedRectangle(soft, new Pen(_accent, 3), spot.Area, 8, 8);
            }
        }

        var text = new FormattedText(_label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 18,
            Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = 320, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        var size = new Size(text.Width + 28, text.Height + 16);
        // Rechts unter dem Stift, damit Hand und Stift die Beschriftung nicht verdecken; am Rand der Fläche zurückgeschoben.
        var area = ((FrameworkElement)AdornedElement).RenderSize;
        var x = Math.Max(0, Math.Min(_at.X + 20, area.Width - size.Width));
        var y = Math.Max(0, Math.Min(_at.Y + 16, area.Height - size.Height));
        var box = new Rect(new Point(x, y), size);
        dc.PushOpacity(_spot is null ? 0.7 : 0.95);
        dc.DrawRoundedRectangle(Brushes.White, new Pen(_accent, 2), box, 8, 8);
        dc.DrawText(text, new Point(x + 14, y + 8));
        dc.Pop();
    }
}

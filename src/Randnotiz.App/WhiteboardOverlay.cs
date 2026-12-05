using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Durchsichtige Ebene über der Notiz im Whiteboard Mode. Sie trägt die schwebende Leiste, lässt sie an der Lasche
/// ziehen, andocken und ein- und ausklappen und hält sie immer ganz auf dem Bildschirm. Außerhalb der Leiste geht jede
/// Berührung durch zur Notiz.</summary>
public sealed class WhiteboardOverlay : Canvas
{
    /// <summary>Erst ab dieser Bewegung (rund 1,5 mm) ist ein Druck auf die Lasche ein Ziehen und kein Antippen.</summary>
    public const double DragThreshold = 8;

    private BarDock _dock = BarDock.Top;
    private double _x = double.NaN, _y = double.NaN;
    /// <summary>Wiederherzustellende Lage, sobald die Ebene ihre Größe kennt. Leer: schon angewendet.</summary>
    private (bool Pending, BarState? State) _restore;
    private Point _press, _grab;
    private bool _pressed, _dragging, _dragged;

    public WhiteboardBar Bar { get; } = new();

    /// <summary>Ziehen hat begonnen; offene Menüs sollen schließen.</summary>
    public event Action? DragStarted;

    /// <summary>Die Leiste ist ein- oder ausgeklappt worden.</summary>
    public event Action? CollapsedChanged;

    /// <summary>Der Nutzer hat Lage oder Klappzustand geändert; dann wird gespeichert. Ein Verschieben,
    /// das nur der Bildschirmgröße folgt, meldet sich nicht: Auf dem alten Bildschirm stimmt die gemerkte Lage weiter.</summary>
    public event Action<BarState>? StateChosen;

    public BarDock Dock => _dock;
    public BarState State => new(_dock, _x, _y, Bar.Collapsed);
    public bool IsDragging => _dragging;

    public WhiteboardOverlay()
    {
        // Ohne Hintergrund nimmt die Ebene selbst keine Berührungen an.
        Background = null;
        Children.Add(Bar);
        Bar.Grip.PreviewMouseLeftButtonDown += OnGripDown;
        Bar.Grip.PreviewMouseMove += OnGripMove;
        Bar.Grip.PreviewStylusMove += OnGripStylusMove;
        Bar.Grip.PreviewMouseLeftButtonUp += OnGripUp;
        Bar.Grip.LostMouseCapture += (_, _) => EndDrag();
        Bar.Grip.Click += OnGripClick;
        SizeChanged += (_, _) => Arrange();
        Bar.SizeChanged += (_, _) => Arrange();
    }

    /// <summary>Stellt die gemerkte Lage wieder her; null heißt Startlage (oben in der Mitte).</summary>
    public void Restore(BarState? state)
    {
        _restore = (true, state);
        Arrange();
    }

    /// <summary>Hält die Leiste ganz auf dem Bildschirm, etwa nach Drehen oder anderer Skalierung.</summary>
    private void Arrange()
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        if (_restore.Pending)
        {
            var state = _restore.State;
            _restore = (false, null);
            if (state is null)
            {
                Bar.IsVertical = false;
                Bar.Collapsed = false;
                state = BarLayout.Start(Measure().Width, ActualWidth);
            }
            _dock = state.Dock;
            Bar.IsVertical = BarLayout.IsVertical(_dock);
            Bar.Collapsed = state.Collapsed;
            (_x, _y) = (state.X, state.Y);
        }
        Place(_x, _y, remember: false);
    }

    private Size Measure()
    {
        Bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Bar.DesiredSize;
    }

    /// <param name="remember">false: nur für die Anzeige verschieben, die gewünschte Lage bleibt gemerkt.</param>
    private void Place(double x, double y, bool remember = true)
    {
        var size = Measure();
        var (left, top) = BarLayout.Place(_dock, x, y, size.Width, size.Height, ActualWidth, ActualHeight);
        SetLeft(Bar, left);
        SetTop(Bar, top);
        if (remember) (_x, _y) = (left, top);
    }

    // --- Lasche: ziehen oder antippen ---
    // Aufsetzen und Abheben kommen für Maus, Stift und Finger als Mausereignisse an, genau wie bei allen anderen Knöpfen;
    // der Knopf hält die Eingabe fest, solange gedrückt ist. Bewegungen von Stift und Finger nimmt die Lasche aber aus deren
    // eigenen Ereignissen: Die davon abgeleiteten Mausbewegungen bleiben an der Aufsetzstelle stehen, bis Windows „gezogen“
    // meldet. Wie bei der Schreibfläche zählen Mausereignisse deshalb nur von der echten Maus (ohne StylusDevice).
    // Nichts davon gilt als erledigt, damit WPF den Klick des Knopfs richtig abschließt.

    private void OnGripDown(object s, MouseButtonEventArgs e)
    {
        _press = e.GetPosition(this);
        _grab = e.GetPosition(Bar);
        _pressed = true;
        _dragging = _dragged = false;
    }

    private void OnGripMove(object s, MouseEventArgs e)
    {
        if (e.StylusDevice is null && e.LeftButton == MouseButtonState.Pressed) DragTo(e.GetPosition(this));
    }

    private void OnGripStylusMove(object s, StylusEventArgs e)
    {
        if (!e.InAir) DragTo(e.GetPosition(this));
    }

    private void DragTo(Point pen)
    {
        if (!_pressed) return;
        if (!_dragging)
        {
            if ((pen - _press).Length < DragThreshold) return;
            _dragging = _dragged = true;
            DragStarted?.Invoke();
        }
        MoveTo(pen);
    }

    private void OnGripUp(object s, MouseButtonEventArgs e)
    {
        if (_dragging && e.StylusDevice is null) MoveTo(e.GetPosition(this));
        EndDrag();
        // Der Klick des Knopfs folgt gleich auf dieses Ereignis (oder gar nicht, wenn der Stift nicht mehr auf der Lasche ist).
        // Danach darf der Merker nicht stehen bleiben, sonst schluckte er etwa einen späteren Klick per Tastatur.
        if (_dragged) Dispatcher.BeginInvoke(() => _dragged = false, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void EndDrag()
    {
        _pressed = false;
        if (!_dragging) return;
        _dragging = false;
        StateChosen?.Invoke(State);
    }

    /// <summary>Ein Tipp ohne Ziehen klappt ein oder aus; nach dem Ziehen kommt der Klick des Knopfs noch nach und zählt nicht.</summary>
    private void OnGripClick(object s, RoutedEventArgs e)
    {
        if (_dragged)
        {
            _dragged = false;
            return;
        }
        SetCollapsed(!Bar.Collapsed);
    }

    public void SetCollapsed(bool collapsed)
    {
        if (Bar.Collapsed == collapsed) return;
        Bar.Collapsed = collapsed;
        CollapsedChanged?.Invoke();
        Place(_x, _y);
        StateChosen?.Invoke(State);
    }

    /// <summary>Die Lasche bleibt unter dem Stift. Kippt die Leiste beim Andocken, bleibt der Griffpunkt in der Lasche.</summary>
    private void MoveTo(Point pen)
    {
        var dock = BarLayout.DockWhileDragging(pen.X, pen.Y, ActualWidth, ActualHeight, _dock);
        if (dock != _dock)
        {
            _dock = dock;
            Bar.IsVertical = BarLayout.IsVertical(dock);
        }
        var grip = Bar.GripExtent;
        var grab = new Point(Math.Min(_grab.X, grip.Width - 1), Math.Min(_grab.Y, grip.Height - 1));
        Place(pen.X - grab.X, pen.Y - grab.Y);
    }
}

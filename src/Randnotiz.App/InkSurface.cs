using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

public enum InkTool { Pen, Eraser, Hand }

/// <summary>Schreibfläche einer Seite. Aufbau nach dem Microsoft-Muster „Creating an Ink Input Control“:
/// DynamicRenderer zeichnet schon im Stift-Thread, InkPresenter zeigt die fertigen Striche.
/// Finger schreiben nicht, sie verschieben die Ansicht.</summary>
public sealed class InkSurface : Border
{
    private const float EraserRadius = 9;
    /// <summary>Bei diesem Druck ist der Strich genau so breit wie eingestellt.</summary>
    private const float NormalPressure = 0.5f;

    /// <summary>Zeichnet die laufende Stiftlinie, aber nie für Finger oder Radierer.</summary>
    private sealed class PenRenderer : DynamicRenderer
    {
        public volatile bool Suspended;
        private volatile int[] _touchTablets = [];
        private bool _active; // nur im Stift-Thread

        public void RefreshTablets() => _touchTablets =
            [.. Tablet.TabletDevices.Cast<TabletDevice>().Where(t => t.Type == TabletDeviceType.Touch).Select(t => t.Id)];

        protected override void OnStylusDown(RawStylusInput raw)
        {
            _active = !Suspended && !_touchTablets.Contains(raw.TabletDeviceId);
            if (_active) base.OnStylusDown(raw);
        }

        protected override void OnStylusMove(RawStylusInput raw) { if (_active) base.OnStylusMove(raw); }

        protected override void OnStylusUp(RawStylusInput raw)
        {
            if (_active) base.OnStylusUp(raw);
            _active = false;
        }
    }

    private readonly InkPresenter _presenter = new();
    private readonly PenRenderer _pen = new();
    private readonly Dictionary<InkStroke, Stroke> _shown = new(ReferenceEqualityComparer.Instance);
    private readonly List<InkPoint> _points = [];
    private NotePage? _page;
    private InkTool _tool = InkTool.Pen;
    private InkTool? _gesture;
    private Stroke? _mouseStroke;
    private Point _lastPan;
    private uint _argb = 0xFF000000;
    private float _strokeWidth = 2;
    private bool _usePressure = true;

    public event Action? GestureStarted, GestureEnded;
    public event Action<Vector>? PanRequested;

    public NoteEditor? Editor { get; set; }
    public FrameworkElement? ViewportElement { get; set; }

    public InkSurface()
    {
        ClipToBounds = true;
        Focusable = false;
        Background = Brushes.White;
        Cursor = Cursors.Pen;
        Child = _presenter;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        Stylus.SetIsTouchFeedbackEnabled(this, false);
        StylusPlugIns.Add(_pen);
        _presenter.AttachVisuals(_pen.RootVisual, _pen.DrawingAttributes);
        Loaded += (_, _) => _pen.RefreshTablets();
        UpdateAttributes();
    }

    public NotePage? Page
    {
        get => _page;
        set
        {
            FinishInput();
            _page = value;
            _shown.Clear();
            _presenter.Strokes = [];
            if (value is null) return;
            (Width, Height) = (value.Width, value.Height);
            Refresh();
        }
    }

    public InkTool Tool
    {
        get => _tool;
        set
        {
            FinishInput();
            _tool = value;
            _pen.Suspended = value != InkTool.Pen;
            Cursor = value switch { InkTool.Eraser => Cursors.Cross, InkTool.Hand => Cursors.Hand, _ => Cursors.Pen };
        }
    }

    public uint Argb { get => _argb; set { _argb = value; UpdateAttributes(); } }
    public float StrokeWidth { get => _strokeWidth; set { _strokeWidth = value; UpdateAttributes(); } }

    /// <summary>false: Der Strich bleibt gleich breit, egal wie fest der Stift drückt.</summary>
    public bool UsePressure
    {
        get => _usePressure;
        set { FinishInput(); _usePressure = value; UpdateAttributes(); }
    }

    public static Color ToColor(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    /// <summary>Gleicht die Anzeige mit den Strichen der Seite ab.</summary>
    public void Refresh()
    {
        if (_page is null) return;
        var wanted = new HashSet<InkStroke>(_page.Strokes, ReferenceEqualityComparer.Instance);
        foreach (var gone in _shown.Keys.Where(s => !wanted.Contains(s)).ToList())
        {
            _presenter.Strokes.Remove(_shown[gone]);
            _shown.Remove(gone);
        }
        for (var i = 0; i < _page.Strokes.Length; i++)
        {
            var model = _page.Strokes[i];
            if (_shown.ContainsKey(model)) continue;
            var stroke = new Stroke(new StylusPointCollection(model.Points.Select(p => new StylusPoint(p.X, p.Y, p.Pressure))), Attributes(model.Argb, model.Width));
            _shown[model] = stroke;
            _presenter.Strokes.Insert(Math.Min(i, _presenter.Strokes.Count), stroke);
        }
    }

    // --- Gemeinsamer Ablauf für Stift und Maus ---

    public void Begin(InkTool tool, IEnumerable<InkPoint> points, Point viewport)
    {
        if (_page is null || Editor is null) return;
        FinishInput();
        GestureStarted?.Invoke();
        _gesture = tool;
        _lastPan = viewport;
        if (tool == InkTool.Eraser) Editor.BeginErase(_page);
        Continue(points, viewport);
    }

    public void Continue(IEnumerable<InkPoint> points, Point viewport)
    {
        if (_gesture == InkTool.Hand)
        {
            PanRequested?.Invoke(viewport - _lastPan);
            _lastPan = viewport;
            return;
        }
        foreach (var point in points)
        {
            var p = _usePressure ? point : point with { Pressure = NormalPressure };
            if (_gesture == InkTool.Eraser) Editor!.Erase(_points.Count > 0 ? _points[^1] : p, p, EraserRadius);
            _points.Add(p);
            if (_gesture == InkTool.Pen && _mouseStroke is not null) _mouseStroke.StylusPoints.Add(new StylusPoint(p.X, p.Y, p.Pressure));
        }
    }

    public void FinishInput()
    {
        if (_gesture is not { } gesture) return;
        _gesture = null;
        if (_mouseStroke is not null) _presenter.Strokes.Remove(_mouseStroke);
        _mouseStroke = null;
        if (gesture == InkTool.Pen && _points.Count > 0) Editor!.AddStroke(_page!, InkStroke.Create(_argb, _strokeWidth, _points));
        if (gesture == InkTool.Eraser) Editor!.EndErase();
        _points.Clear();
        GestureEnded?.Invoke();
    }

    // --- Stift ---
    //
    // WPF leitet aus jedem Strich auch einen Mausklick ab. Down und Up dürfen deshalb nicht als erledigt
    // (Handled) gelten: Gilt Up als erledigt, bleibt die Maustaste für WPF gedrückt. Der nächste Tipp auf
    // einen Knopf lässt sie dann nur los und löst nichts aus. Die abgeleiteten Mausereignisse stören
    // nicht, der Mausteil unten überspringt sie.

    private static bool IsPen(StylusDevice? d) => d?.TabletDevice?.Type == TabletDeviceType.Stylus;

    private void UpdateSuspension(StylusEventArgs e)
    {
        // Das umgedrehte Stiftende ist schon im Schweben erkennbar, also vor dem Aufsetzen.
        if (IsPen(e.StylusDevice)) _pen.Suspended = _tool != InkTool.Pen || e.Inverted;
    }

    protected override void OnStylusInRange(StylusEventArgs e) { base.OnStylusInRange(e); _pen.RefreshTablets(); UpdateSuspension(e); }
    protected override void OnStylusInAirMove(StylusEventArgs e) { base.OnStylusInAirMove(e); UpdateSuspension(e); }

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        if (!IsPen(e.StylusDevice)) return;
        CaptureStylus();
        var tool = e.Inverted ? InkTool.Eraser : _tool;
        Begin(tool, Read(e), e.GetPosition(ViewportElement));
    }

    protected override void OnStylusMove(StylusEventArgs e)
    {
        base.OnStylusMove(e);
        if (_gesture is null || !IsPen(e.StylusDevice)) return;
        Continue(Read(e), e.GetPosition(ViewportElement));
        e.Handled = true;
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (!IsPen(e.StylusDevice)) return;
        if (_gesture is not null)
        {
            Continue(Read(e), e.GetPosition(ViewportElement));
            FinishInput();
        }
        // Auch wenn der Strich schon vorzeitig endete, etwa durch Strg+Z.
        ReleaseStylusCapture();
    }

    protected override void OnLostStylusCapture(StylusEventArgs e)
    {
        base.OnLostStylusCapture(e);
        if (IsPen(e.StylusDevice)) FinishInput();
    }

    private IEnumerable<InkPoint> Read(StylusEventArgs e)
        => e.GetStylusPoints(this).Select(p => new InkPoint((float)p.X, (float)p.Y, p.PressureFactor)).ToList();

    // --- Maus (nur echte Maus; von Stift oder Finger abgeleitete Mausereignisse haben ein StylusDevice) ---

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.StylusDevice is not null) return;
        CaptureMouse();
        var p = e.GetPosition(this);
        Begin(_tool, [FromMouse(p)], e.GetPosition(ViewportElement));
        if (_tool == InkTool.Pen)
        {
            _mouseStroke = new Stroke(new StylusPointCollection([new StylusPoint(p.X, p.Y, 0.5f)]), Attributes(_argb, _strokeWidth));
            _presenter.Strokes.Add(_mouseStroke);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.StylusDevice is null && _gesture is not null && IsMouseCaptured)
            Continue([FromMouse(e.GetPosition(this))], e.GetPosition(ViewportElement));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (e.StylusDevice is null && IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.StylusDevice is null) FinishInput();
    }

    private static InkPoint FromMouse(Point p) => new((float)p.X, (float)p.Y, NormalPressure);

    private void UpdateAttributes()
    {
        var attributes = Attributes(_argb, _strokeWidth);
        attributes.IgnorePressure = !_usePressure;
        _pen.DrawingAttributes = attributes;
    }

    private static DrawingAttributes Attributes(uint argb, float width) => new()
    {
        Color = ToColor(argb), Width = width, Height = width, FitToCurve = false, IgnorePressure = false, StylusTip = StylusTip.Ellipse,
    };
}

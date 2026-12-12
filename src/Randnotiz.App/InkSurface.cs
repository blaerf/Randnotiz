using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Select: Lasso um Handschrift ziehen und die Auswahl verschieben (ab 0.9.0).</summary>
public enum InkTool { Pen, Eraser, Hand, Objects, Select }

/// <summary>Schreibfläche einer Seite. Aufbau nach dem Microsoft-Muster „Creating an Ink Input Control“:
/// DynamicRenderer zeichnet schon im Stift-Thread, InkPresenter zeigt die fertigen Striche.
/// Finger schreiben nicht, sie verschieben die Ansicht.
/// Objekte liegen unter der Handschrift und reagieren nur mit dem Werkzeug „Objekte“.</summary>
public sealed class InkSurface : Border
{
    private const float EraserRadius = 9;
    /// <summary>Bei diesem Druck ist der Strich genau so breit wie eingestellt.</summary>
    private const float NormalPressure = 0.5f;

    /// <summary>Zeichnet die laufende Stiftlinie, aber nie für Finger oder Radierer.
    /// Den Druck rechnet er wie die Schreibfläche auf das Werkzeug um, nur für die eigene Anzeige.</summary>
    private sealed class PenRenderer : DynamicRenderer
    {
        public volatile bool Suspended;
        /// <summary>Der laufende Kontakt hat das Werkzeugrad geöffnet: nichts mehr dazuzeichnen. Die schon gezeichnete
        /// Spur entfernt der DynamicRenderer wie immer nach dem Abheben; die Schreibfläche übernimmt sie nicht als Strich.</summary>
        public volatile bool Held;
        public volatile int Kind; // InkKind; volatile geht nur mit int
        public volatile bool UsePressure = true;
        /// <summary>Eingeblendetes Lineal (ab 0.16.0) oder null. Unveränderlich; die Oberfläche ersetzt es nur als Ganzes.</summary>
        public volatile RulerView? Ruler;
        private volatile int[] _touchTablets = [];
        private bool _active; // nur im Stift-Thread
        /// <summary>Kante, an der der laufende Strich entlangläuft; null: frei. Nur im Stift-Thread.</summary>
        private RulerGuide? _guide;

        public void RefreshTablets() => _touchTablets =
            [.. Tablet.TabletDevices.Cast<TabletDevice>().Where(t => t.Type == TabletDeviceType.Touch).Select(t => t.Id)];

        protected override void OnStylusDown(RawStylusInput raw)
        {
            Held = false;
            _active = !Suspended && !_touchTablets.Contains(raw.TabletDeviceId);
            // Dieselbe Entscheidung trifft die Schreibfläche mit demselben ersten Punkt (InkSurface.Begin).
            var first = raw.GetStylusPoints();
            _guide = _active && first.Count > 0 ? Ruler?.GuideAt(first[0].X, first[0].Y) : null;
            if (_active) WithToolPressure(raw, base.OnStylusDown);
        }

        protected override void OnStylusMove(RawStylusInput raw) { if (_active && !Held) WithToolPressure(raw, base.OnStylusMove); }

        protected override void OnStylusUp(RawStylusInput raw)
        {
            if (_active) WithToolPressure(raw, base.OnStylusUp);
            _active = false;
            _guide = null;
        }

        /// <summary>Druck auf das Werkzeug umrechnen und am Lineal auf die Kante legen, nur für die eigene Anzeige.
        /// Die Anwendung bekommt danach wieder die echten Punkte; umgerechnet wird dort nur einmal.</summary>
        private void WithToolPressure(RawStylusInput raw, Action<RawStylusInput> draw)
        {
            var kind = (InkKind)Kind;
            var mapPressure = kind != InkKind.Pen && UsePressure;
            if (!mapPressure && _guide is null) { draw(raw); return; }
            var original = raw.GetStylusPoints();
            var mapped = original.Clone();
            for (var i = 0; i < mapped.Count; i++)
            {
                var point = mapped[i];
                if (mapPressure) point = point with { PressureFactor = InkTools.EffectivePressure(kind, point.PressureFactor) };
                if (_guide is { } guide)
                {
                    var (x, y) = guide.Project(point.X, point.Y);
                    point = point with { X = x, Y = y };
                }
                mapped[i] = point;
            }
            raw.SetStylusPoints(mapped);
            draw(raw);
            raw.SetStylusPoints(original);
        }
    }

    private readonly InkPresenter _presenter = new();
    private readonly PaperLayer _paper = new();
    private readonly HighlighterLayer _highlighters = new();
    private readonly PenRenderer _pen = new();
    private readonly ObjectEditing _objects = new();
    private readonly ObjectLayer _objectLayer = new();
    private readonly ObjectHandles _objectHandles;
    private readonly SelectionLayer _selection = new();
    /// <summary>Ids der gewählten Striche. Leer: keine Auswahl.</summary>
    private readonly HashSet<Guid> _selected = [];
    private readonly List<Point> _lasso = [];
    /// <summary>Beim Verschieben der Auswahl: wo der Stift aufgesetzt hat.</summary>
    private Point? _moveFrom;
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
    private InkKind _kind = InkKind.Pen;
    private bool _menuOpen;
    /// <summary>Langer Druck mit der Stiftspitze (nur im Whiteboard Mode, ab 0.13.0).</summary>
    private readonly HoldWatcher _hold = new();
    /// <summary>Auswahl beim Aufsetzen; ein langer Druck stellt sie wieder her.</summary>
    private Guid[] _selectionAtDown = [];
    /// <summary>Eingeblendetes Lineal in der aktuellen Ansicht (ab 0.16.0), oder null.</summary>
    private RulerView? _ruler;
    /// <summary>Kante, an der der laufende Strich entlangläuft; null: frei geschrieben.</summary>
    private RulerGuide? _guide;
    /// <summary>Formerkennung (ab 0.17.0): liegt die Spitze am Ende eines freien Strichs ruhig, wird er zur sauberen Form.</summary>
    private readonly StillPen _still = new();
    private readonly DispatcherTimer _shapeTimer = new(DispatcherPriority.Background);

    public event Action? GestureStarted, GestureEnded;

    /// <summary>Ein Menü ist offen und soll schließen. Die Berührung, die das auslöst, schreibt nicht.</summary>
    public event Action? DismissRequested;
    public event Action<Vector>? PanRequested;

    /// <summary>Die Stiftspitze lag lange still (nur wenn <see cref="HoldOpensWheel"/>). Was der Kontakt bis dahin bewirkt hat,
    /// ist schon zurückgenommen. Die Stelle ist in Koordinaten von <see cref="ViewportElement"/>.</summary>
    public event Action<Point>? HoldDetected;

    /// <summary>Whiteboard Mode und normale Ansicht mit Werkzeugrad (ab 0.20.0): Ein langer Druck mit der Stiftspitze öffnet das Werkzeugrad, statt zu schreiben.</summary>
    public bool HoldOpensWheel { get; set; }

    /// <summary>Ein anderes oder kein Objekt ist gewählt, oder die Seite hat sich geändert.</summary>
    public event Action? SelectedObjectChanged;

    /// <summary>Andere oder keine Striche sind gewählt.</summary>
    public event Action? SelectedStrokesChanged;

    public NoteEditor? Editor
    {
        get => _objects.Editor;
        set => _objects.Editor = value;
    }

    public FrameworkElement? ViewportElement { get; set; }

    public InkSurface()
    {
        ClipToBounds = true;
        Focusable = false;
        Background = Brushes.White;
        Cursor = Cursors.Pen;
        _objectHandles = new ObjectHandles(_objects);
        // Von unten nach oben: Papiermuster, Objekte, Textmarker, übrige Handschrift, Griffe, Lasso und Auswahlrahmen.
        // Eine importierte Vorlage (PDF- oder Bildseite) ist der Hintergrund des Rahmens; diese Seiten haben kein Muster.
        Child = new Grid { Children = { _paper, _objectLayer, _highlighters, _presenter, _objectHandles, _selection } };
        _objects.Changed += ShowObjects;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        Stylus.SetIsTouchFeedbackEnabled(this, false);
        StylusPlugIns.Add(_pen);
        _presenter.AttachVisuals(_pen.RootVisual, _pen.DrawingAttributes);
        Loaded += (_, _) => _pen.RefreshTablets();
        UpdateAttributes();
        _hold.Held += OnHold;
        // Niedrige Vorrangstufe wie beim langen Druck: Schon eingetroffene Stiftbewegungen werden vorher ausgewertet.
        _shapeTimer.Tick += OnShapeTimer;
    }

    /// <summary>Formerkennung an: Wer am Ende eines Strichs den Stift kurz ruhig hält, bekommt eine saubere Form,
    /// sofern der Strich einer gleicht (<see cref="ShapeRecognizer"/>). Gilt für alle vier Schreibwerkzeuge, nicht am Lineal.</summary>
    public bool RecognizeShapes { get; set; } = true;

    public NotePage? Page
    {
        get => _page;
        set
        {
            FinishInput();
            ClearSelection();
            _page = value;
            _shown.Clear();
            _presenter.Strokes = [];
            _highlighters.Show([]);
            _paper.Show(value);
            _objectLayer.Clear();
            _objects.SetPage(value);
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
            if (value != InkTool.Select) ClearSelection();
            _objects.SetActive(value == InkTool.Objects);
            _pen.Suspended = value != InkTool.Pen || _menuOpen;
            Cursor = value switch
            {
                InkTool.Eraser => Cursors.Cross, InkTool.Hand => Cursors.Hand, InkTool.Objects or InkTool.Select => Cursors.Arrow, _ => Cursors.Pen,
            };
        }
    }

    /// <summary>Eingeblendetes Lineal (ab 0.16.0). Beginnt ein Strich auf dem Lineal oder dicht an einer Kante, liegt jeder seiner Punkte
    /// auf dieser Kante. Null: kein Lineal, alles wie bisher. Ein laufender Strich behält seine Kante.</summary>
    public RulerView? Ruler
    {
        get => _ruler;
        set
        {
            _ruler = value;
            _pen.Ruler = value;
        }
    }

    /// <summary>Kante des laufenden Strichs, oder null (auch für den Selbsttest).</summary>
    public RulerGuide? CurrentGuide => _guide;

    public InkKind Kind => _kind;
    public uint Argb => _argb;
    public float StrokeWidth => _strokeWidth;

    /// <summary>false: Der Strich bleibt gleich breit, egal wie fest der Stift drückt.</summary>
    public bool UsePressure => _usePressure;

    /// <summary>Stellt das Schreibwerkzeug ein. Nur neue Striche bekommen diese Werte; vorhandene bleiben, wie sie sind.</summary>
    public void SetPen(InkKind kind, uint argb, float width, bool usePressure)
    {
        FinishInput();
        (_kind, _argb, _strokeWidth, _usePressure) = (kind, argb, width, usePressure);
        _pen.Kind = (int)kind;
        _pen.UsePressure = usePressure;
        UpdateAttributes();
    }

    /// <summary>Solange ein Menü offen ist, zeichnet der Stift nichts; die erste Berührung schließt nur das Menü.</summary>
    public bool MenuOpen
    {
        get => _menuOpen;
        set { _menuOpen = value; _pen.Suspended = _tool != InkTool.Pen || value; }
    }

    public static Color ToColor(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    /// <summary>Gleicht die Anzeige mit den Strichen der Seite ab.</summary>
    public void Refresh()
    {
        if (_page is null) return;
        _objects.PageChanged();
        _paper.Show(_page);
        // Textmarker zeichnet eine eigene Ebene darunter; der InkPresenter zeigt nur die übrigen Striche.
        _highlighters.Show([.. _page.Strokes.Where(InkTools.IsHighlighter)]);
        var wanted = new HashSet<InkStroke>(_page.Strokes.Where(s => !InkTools.IsHighlighter(s)), ReferenceEqualityComparer.Instance);
        foreach (var gone in _shown.Keys.Where(s => !wanted.Contains(s)).ToList())
        {
            _presenter.Strokes.Remove(_shown[gone]);
            _shown.Remove(gone);
        }
        var ordered = _page.Strokes.Where(wanted.Contains).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var model = ordered[i];
            if (_shown.ContainsKey(model)) continue;
            var stroke = new Stroke(new StylusPointCollection(model.Points.Select(p => new StylusPoint(p.X, p.Y, p.Pressure))), Attributes(model.Kind, model.Argb, model.Width));
            _shown[model] = stroke;
            _presenter.Strokes.Insert(Math.Min(i, _presenter.Strokes.Count), stroke);
        }
        UpdateSelection();
    }

    // --- Auswahl von Handschrift ---

    /// <summary>Die gewählten Striche in der Reihenfolge der Seite.</summary>
    public IReadOnlyList<InkStroke> SelectedStrokes
        => _page is null || _selected.Count == 0 ? [] : [.. _page.Strokes.Where(s => _selected.Contains(s.Id))];

    /// <summary>Der angezeigte Auswahlrahmen in Seiteneinheiten (mit Abstand), oder null.</summary>
    public Rect? SelectionFrame => _selection.Frame;

    public void SelectStrokes(IEnumerable<Guid> ids)
    {
        _selected.Clear();
        _selected.UnionWith(ids);
        UpdateSelection(force: true);
    }

    public void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        UpdateSelection(force: true);
    }

    /// <summary>Hält Auswahl und Rahmen bei den Strichen der Seite. Radierte oder rückgängig gemachte Striche fallen heraus.</summary>
    private void UpdateSelection(bool force = false)
    {
        var count = _selected.Count;
        if (_page is null) _selected.Clear();
        else _selected.IntersectWith(_page.Strokes.Select(s => s.Id));
        _selection.ShowFrame(InkSelection.Bounds(SelectedStrokes));
        if (force || count != _selected.Count) SelectedStrokesChanged?.Invoke();
    }

    // --- Objekte ---

    public Guid? SelectedObjectId => _objects.SelectedId;

    public void SelectObject(Guid objectId) => _objects.Select(objectId);
    public void DeleteSelectedObject() => _objects.DeleteSelected();
    public void SetZoom(double zoom)
    {
        _objects.SetZoom(zoom);
        _selection.SetZoom(zoom);
    }

    /// <summary>So ist das Objekt zu zeichnen: beim Zuschneiden als ganzes Bild, sonst wie gespeichert.
    /// Während einer Bewegung wird das vorhandene Bild nur mitgezogen, nicht neu gezeichnet.</summary>
    public PageObject PictureOf(PageObject pageObject) => _objects.IsCropping ? _objects.Shown(pageObject) : pageObject;

    public bool ObjectNeedsPicture(PageObject pictureOf, int pixelWidth) => _objectLayer.NeedsPicture(pictureOf.Id, pixelWidth, pictureOf.Visible);
    public void SetObjectPicture(PageObject pictureOf, BitmapSource picture, int pixelWidth)
        => _objectLayer.SetPicture(pictureOf.Id, picture, pixelWidth, pictureOf.Visible, _objects.Shown(pictureOf));

    // --- Drehen und Zuschneiden von Bildern (ab 0.14.0) ---

    public bool SelectedObjectIsImage => _objects.SelectedIsImage;
    public PageObject? SelectedObject => _objects.Selected;
    public double? SelectedObjectRotation => _objects.ShownRotation;
    public bool IsCropping => _objects.IsCropping;

    public void BeginCrop((int Width, int Height)? pixels)
    {
        FinishInput();
        _objects.BeginCrop(pixels);
    }

    public void ShowWholeImage() => _objects.ShowWholeImage();

    /// <summary>Mitte des Drehgriffs auf dem Blatt, null ohne gewähltes Bild (auch für den Selbsttest).</summary>
    public (double X, double Y)? RotationHandlePosition => _objects.RotationHandle();

    /// <summary>Mitte eines Zuschneidegriffs wie angezeigt; Inside: Mitte des Ausschnitts. Null außerhalb des Zuschneidens.</summary>
    public (double X, double Y)? CropHandlePosition(CropHandle handle) => _objects.IsCropping ? _objects.CropHandleCenter(handle) : null;

    /// <summary>Der beim Zuschneiden gerade gezeigte Ausschnitt.</summary>
    public ObjectCrop? CropArea => _objects.CropArea;

    public void ApplyCrop()
    {
        FinishInput();
        _objects.ApplyCrop();
    }

    public void CancelCrop()
    {
        FinishInput();
        _objects.CancelCrop();
    }

    private void ShowObjects()
    {
        if (_objects.Page is { } page) _objectLayer.Show(page.Objects, _objects.Shown);
        _objectHandles.InvalidateVisual();
        SelectedObjectChanged?.Invoke();
    }

    // --- Gemeinsamer Ablauf für Stift und Maus ---

    public void Begin(InkTool tool, IEnumerable<InkPoint> points, Point viewport)
    {
        if (_page is null || Editor is null) return;
        FinishInput();
        if (_menuOpen)
        {
            // Nur schließen: kein Strich, kein Radieren, kein Verschieben bis zum Abheben.
            DismissRequested?.Invoke();
            return;
        }
        GestureStarted?.Invoke();
        _gesture = tool;
        _lastPan = viewport;
        // Nur Schreibwerkzeuge folgen dem Lineal; Radierer, Stiftende, Lasso, Objekte und Blatt bewegen nie.
        _guide = tool == InkTool.Pen && points.Select(p => (InkPoint?)p).FirstOrDefault() is { } first ? _ruler?.GuideAt(first.X, first.Y) : null;
        if (tool == InkTool.Eraser) Editor.BeginErase(_page);
        if (tool == InkTool.Objects)
        {
            if (LastPosition(points) is { } position) _objects.Press(position);
            return;
        }
        if (tool == InkTool.Select)
        {
            BeginSelect(points);
            return;
        }
        Continue(points, viewport);
        if (tool == InkTool.Pen && RecognizeShapes && _guide is null) WatchStill(viewport, restart: true);
    }

    /// <summary>Im Rahmen aufsetzen greift die Auswahl; daneben beginnt ein neues Lasso und die alte Auswahl endet.</summary>
    private void BeginSelect(IEnumerable<InkPoint> points)
    {
        if (LastPosition(points) is not { } position) return;
        if (_selection.Frame is { } frame && frame.Contains(position))
        {
            _moveFrom = position;
            Editor!.BeginMove(_page!, _selected);
            return;
        }
        ClearSelection();
        _lasso.Add(position);
        _selection.ShowLasso(_lasso);
    }

    public void Continue(IEnumerable<InkPoint> points, Point viewport)
    {
        if (_gesture is null) return; // auch nach einer Berührung, die nur ein Menü geschlossen hat
        if (_gesture == InkTool.Hand)
        {
            PanRequested?.Invoke(viewport - _lastPan);
            _lastPan = viewport;
            return;
        }
        if (_gesture == InkTool.Objects)
        {
            if (LastPosition(points) is { } position) _objects.Drag(position);
            return;
        }
        if (_gesture == InkTool.Select)
        {
            if (_moveFrom is { } from && LastPosition(points) is { } to) Editor!.Move(to.X - from.X, to.Y - from.Y);
            else if (_moveFrom is null)
            {
                _lasso.AddRange(points.Select(p => new Point(p.X, p.Y)));
                _selection.ShowLasso(_lasso);
            }
            return;
        }
        foreach (var point in points)
        {
            var p = point with { Pressure = _usePressure ? InkTools.EffectivePressure(_kind, point.Pressure) : NormalPressure };
            if (_gesture == InkTool.Pen) p = OnGuide(p);
            if (_gesture == InkTool.Eraser) Editor!.Erase(_points.Count > 0 ? _points[^1] : p, p, EraserRadius);
            _points.Add(p);
            if (_gesture == InkTool.Pen && _mouseStroke is not null) _mouseStroke.StylusPoints.Add(new StylusPoint(p.X, p.Y, p.Pressure));
        }
        if (_gesture == InkTool.Pen && _shapeTimer.IsEnabled) WatchStill(viewport, restart: false);
    }

    // --- Formerkennung (ab 0.17.0) ---

    /// <summary>Beginnt die Wartezeit, sobald die Spitze an einer neuen Stelle liegt. Bildschirmpunkte: Zoom ändert die Toleranz nicht.</summary>
    private void WatchStill(Point viewport, bool restart)
    {
        var now = Environment.TickCount64;
        if (restart) _still.Start(viewport.X, viewport.Y, now);
        else if (!_still.Move(viewport.X, viewport.Y, now)) return;
        _shapeTimer.Stop();
        _shapeTimer.Interval = StillPen.HoldTime;
        _shapeTimer.Start();
    }

    private void StopWatchingStill() => _shapeTimer.Stop();

    private void OnShapeTimer(object? sender, EventArgs e)
    {
        _shapeTimer.Stop();
        if (_gesture != InkTool.Pen || _guide is not null || !RecognizeShapes || _page is null || Editor is null || _points.Count < 2) return;
        var now = Environment.TickCount64;
        if (!_still.Due(now))
        {
            // Die Uhr lief zu früh (Vorrangstufe, Rundung): den Rest abwarten.
            _shapeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, StillPen.HoldTime.TotalMilliseconds - (now - _still.Since)));
            _shapeTimer.Start();
            return;
        }
        var drawn = InkStroke.Create(_argb, _strokeWidth, _points, _kind);
        // Keine Form erkannt: Der Strich läuft einfach weiter, als wäre nichts gewesen.
        if (ShapeRecognizer.ToStroke(drawn) is not { } shape) return;

        // Der Kontakt ist damit fertig. Bis zum Abheben zeichnet der Stift nichts mehr, die nasse Spur ist sofort weg.
        _pen.Held = true;
        ShowWetInk(false);
        _hold.Stop();
        _gesture = null;
        if (_mouseStroke is not null) _presenter.Strokes.Remove(_mouseStroke);
        _mouseStroke = null;
        _points.Clear();
        // Zwei Schritte: Rückgängig bringt zuerst den freihändigen Strich zurück, dann nimmt es ihn weg.
        Editor.AddStroke(_page, drawn);
        Editor.ReplaceStroke(_page, drawn.Id, shape);
        ShapeDrawn?.Invoke(shape);
        GestureEnded?.Invoke();
    }

    /// <summary>Eine Form ist entstanden (auch für den Selbsttest).</summary>
    public event Action<InkStroke>? ShapeDrawn;

    /// <summary>Blendet die Spur des DynamicRenderer aus oder wieder ein. Er entfernt sie selbst erst nach dem Abheben.</summary>
    private void ShowWetInk(bool show)
    {
        if (_pen.RootVisual is ContainerVisual wet) wet.Opacity = show ? 1 : 0;
    }

    /// <summary>Am Lineal: der Fußpunkt auf der Kante, mit unverändertem Druck. Frei: der Punkt selbst.</summary>
    private InkPoint OnGuide(InkPoint point)
    {
        if (_guide is not { } guide) return point;
        var (x, y) = guide.Project(point.X, point.Y);
        return point with { X = (float)x, Y = (float)y };
    }

    public void FinishInput()
    {
        _hold.Stop();
        StopWatchingStill();
        if (_gesture is not { } gesture) return;
        _gesture = null;
        _guide = null;
        if (_mouseStroke is not null) _presenter.Strokes.Remove(_mouseStroke);
        _mouseStroke = null;
        if (gesture == InkTool.Pen && _points.Count > 0) Editor!.AddStroke(_page!, InkStroke.Create(_argb, _strokeWidth, _points, _kind));
        if (gesture == InkTool.Eraser) Editor!.EndErase();
        if (gesture == InkTool.Objects) _objects.Release();
        if (gesture == InkTool.Select) FinishSelect();
        _points.Clear();
        GestureEnded?.Invoke();
    }

    /// <summary>Nimmt zurück, was der laufende Kontakt bewirkt hat: kein Strich, Radiertes und Verschobenes wieder wie vorher,
    /// ein angefangenes Lasso weg, die Auswahl wie beim Aufsetzen. Für den langen Druck, der das Werkzeugrad öffnet.</summary>
    private void CancelInput()
    {
        StopWatchingStill();
        if (_gesture is not { } gesture) return;
        _gesture = null;
        _guide = null;
        if (_mouseStroke is not null) _presenter.Strokes.Remove(_mouseStroke);
        _mouseStroke = null;
        _points.Clear();
        if (gesture is InkTool.Eraser or InkTool.Select) Editor!.CancelGestures();
        if (gesture == InkTool.Select)
        {
            _moveFrom = null;
            _lasso.Clear();
            _selection.ShowLasso([]);
            SelectStrokes(_selectionAtDown);
        }
        GestureEnded?.Invoke();
    }

    private void OnHold(Point viewport)
    {
        _pen.Held = true;
        CancelInput();
        HoldDetected?.Invoke(viewport);
    }

    /// <summary>Verschieben endet als ein Undo-Schritt; ein Lasso wählt, was ganz darin liegt (auch nichts).</summary>
    private void FinishSelect()
    {
        if (_moveFrom is not null)
        {
            _moveFrom = null;
            Editor!.EndMove();
            UpdateSelection();
            return;
        }
        var lasso = _lasso.Select(p => (p.X, p.Y)).ToList();
        _lasso.Clear();
        _selection.ShowLasso([]);
        SelectStrokes(InkSelection.Enclosed(_page!.Strokes, lasso).Select(s => s.Id));
    }

    private static Point? LastPosition(IEnumerable<InkPoint> points)
        => points.Select(p => (Point?)new Point(p.X, p.Y)).LastOrDefault();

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
        if (IsPen(e.StylusDevice)) _pen.Suspended = _tool != InkTool.Pen || e.Inverted || _menuOpen;
    }

    protected override void OnStylusInRange(StylusEventArgs e) { base.OnStylusInRange(e); _pen.RefreshTablets(); UpdateSuspension(e); }
    protected override void OnStylusInAirMove(StylusEventArgs e) { base.OnStylusInAirMove(e); UpdateSuspension(e); }

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        if (!IsPen(e.StylusDevice)) return;
        CaptureStylus();
        ShowWetInk(true); // nach einer Form ausgeblendet; die alte Spur ist da längst entfernt
        var tool = e.Inverted ? InkTool.Eraser : _tool;
        _selectionAtDown = [.. _selected];
        Begin(tool, Read(e), e.GetPosition(ViewportElement));
        // Geschrieben wird sofort; erst wenn der Stift lange still liegt, wird daraus der Aufruf des Werkzeugrads.
        // Das Stiftende radiert immer, Finger kommen hier gar nicht an. Ein Objekt greift man oft und hält es kurz, bevor man zieht:
        // Im Objektmodus (nur in der normalen Ansicht mit Werkzeugrad, ab 0.20.0) öffnet das Rad deshalb nur der Werkzeugknopf oder ein langer Druck neben dem Blatt.
        if (HoldOpensWheel && !e.Inverted && _gesture is not null && _gesture != InkTool.Objects) _hold.Start(e.GetPosition(ViewportElement));
    }

    protected override void OnStylusMove(StylusEventArgs e)
    {
        base.OnStylusMove(e);
        if (_hold.Armed && IsPen(e.StylusDevice) && ViewportElement is { } viewport)
            _hold.Move(e.GetStylusPoints(viewport).Select(p => new Point(p.X, p.Y)));
        if (_gesture is null || !IsPen(e.StylusDevice)) return;
        Continue(Read(e), e.GetPosition(ViewportElement));
        e.Handled = true;
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (!IsPen(e.StylusDevice)) return;
        _hold.Stop();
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
        if (_tool == InkTool.Pen && _gesture == InkTool.Pen)
        {
            var start = OnGuide(FromMouse(p));
            _mouseStroke = new Stroke(new StylusPointCollection([new StylusPoint(start.X, start.Y, 0.5f)]), Attributes(_kind, _argb, _strokeWidth));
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
        var attributes = Attributes(_kind, _argb, _strokeWidth);
        attributes.IgnorePressure = !_usePressure;
        _pen.DrawingAttributes = attributes;
    }

    /// <summary>Spitze aus InkTools.Tip, damit Bildschirm und Export dieselbe Form haben.</summary>
    private static DrawingAttributes Attributes(InkKind kind, uint argb, float width)
    {
        var tip = InkTools.Tip(kind, width);
        var attributes = new DrawingAttributes
        {
            Color = ToColor(argb), Width = tip.Width, Height = tip.Height, FitToCurve = false, IgnorePressure = false,
            StylusTip = tip.Round ? StylusTip.Ellipse : StylusTip.Rectangle,
        };
        if (tip.Angle != 0)
        {
            var rotation = Matrix.Identity;
            rotation.Rotate(tip.Angle);
            attributes.StylusTipTransform = rotation;
        }
        return attributes;
    }
}

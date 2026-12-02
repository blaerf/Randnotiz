using System.Windows;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Auswählen, Verschieben und Skalieren einzelner Objekte mit einer Ziehbewegung.
/// Während der Bewegung ändert sich nur die Anzeige, erst das Abheben ändert die Notiz.</summary>
internal sealed class ObjectEditing
{
    /// <summary>Kleinere Bewegungen (auf dem Bildschirm) gelten als Tippen.</summary>
    private const double DragThreshold = 5;

    private Point _start;
    private ObjectBounds _startBounds;
    private ObjectCorner? _corner;
    private ObjectBounds? _liveBounds;
    private Guid? _selectedBeforePress;
    private bool _pressed, _dragging;

    /// <summary>Auswahl oder angezeigte Lage hat sich geändert.</summary>
    public event Action? Changed;

    public NoteEditor? Editor { get; set; }
    public NotePage? Page { get; private set; }
    public bool IsActive { get; private set; }
    public double Zoom { get; private set; } = 1;
    public Guid? SelectedId { get; private set; }
    public PageObject? Selected => Find(SelectedId);

    public ObjectBounds ShownBounds(PageObject pageObject)
        => pageObject.Id == SelectedId && _liveBounds is { } live ? live : pageObject.Bounds;

    public void SetPage(NotePage? page)
    {
        Page = page;
        Select(null);
    }

    public void SetActive(bool active)
    {
        IsActive = active;
        Select(null);
    }

    public void SetZoom(double zoom)
    {
        Zoom = zoom;
        Changed?.Invoke();
    }

    public void Select(Guid? objectId)
    {
        SelectedId = objectId;
        Changed?.Invoke();
    }

    /// <summary>Nach einer Änderung der Seite: Ein verschwundenes Objekt ist nicht mehr gewählt.</summary>
    public void PageChanged()
    {
        if (SelectedId is not null && Selected is null) SelectedId = null;
        Changed?.Invoke();
    }

    public void Press(Point position)
    {
        _pressed = true;
        _dragging = false;
        _start = position;
        _selectedBeforePress = SelectedId;
        _corner = FindHandle(position);
        // Das schon gewählte Objekt hat Vorrang, damit es auch unter einem anderen beweglich bleibt.
        var keepSelection = _corner is not null || Selected?.Bounds.Contains(position.X, position.Y) == true;
        if (!keepSelection) SelectedId = ObjectsAt(position).FirstOrDefault()?.Id;
        _startBounds = Selected?.Bounds ?? default;
        Changed?.Invoke();
    }

    public void Drag(Point position)
    {
        if (!_pressed || Page is null || Selected is null) return;
        var movement = position - _start;
        if (!_dragging && movement.Length * Zoom < DragThreshold) return;
        _dragging = true;
        _liveBounds = _corner is { } corner
            ? ObjectGeometry.Resize(_startBounds, corner, movement.X, movement.Y, Page)
            : ObjectGeometry.Move(_startBounds, movement.X, movement.Y, Page);
        Changed?.Invoke();
    }

    /// <summary>Beendet die Bewegung und übernimmt das Ergebnis als einen Undo-Schritt.</summary>
    public void Release()
    {
        if (!_pressed) return;
        _pressed = false;
        var result = _liveBounds;
        _liveBounds = null;
        if (_dragging && result is { } bounds && Page is not null && SelectedId is { } id) Editor?.SetObjectBounds(Page, id, bounds);
        else if (_corner is null) SelectNextBelow();
        Changed?.Invoke();
    }

    public void DeleteSelected()
    {
        if (Page is not null && SelectedId is { } id) Editor?.RemoveObject(Page, id);
    }

    /// <summary>Ein weiterer Tipp auf dieselbe Stelle wählt das Objekt darunter, danach wieder das oberste.</summary>
    private void SelectNextBelow()
    {
        if (SelectedId is null || SelectedId != _selectedBeforePress) return;
        var stack = ObjectsAt(_start).Select(o => o.Id).ToList();
        if (stack.Count == 0) return;
        SelectedId = stack[(stack.IndexOf(SelectedId.Value) + 1) % stack.Count];
    }

    private ObjectCorner? FindHandle(Point position)
        => Page is not null && Selected is { } selected
            ? ObjectGeometry.FindHandle(selected.Bounds, position.X, position.Y, ObjectHandles.HandleRadius / Zoom, ObjectHandles.HandleReach / Zoom, Page)
            : null;

    /// <summary>Objekte an dieser Stelle, das oberste zuerst.</summary>
    private IEnumerable<PageObject> ObjectsAt(Point position)
        => Page?.Objects.Reverse().Where(o => o.Bounds.Contains(position.X, position.Y)) ?? [];

    private PageObject? Find(Guid? objectId) => Page?.Objects.FirstOrDefault(o => o.Id == objectId);
}

using System.Windows;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Auswählen, Verschieben, Skalieren und Drehen einzelner Objekte mit einer Ziehbewegung, dazu das Zuschneiden von Bildern.
/// Während der Bewegung ändert sich nur die Anzeige, erst das Abheben (Drehen, Verschieben, Skalieren) bzw. „Übernehmen“
/// (Zuschneiden) ändert die Notiz, jeweils als ein Undo-Schritt.</summary>
internal sealed class ObjectEditing
{
    /// <summary>Kleinere Bewegungen (auf dem Bildschirm) gelten als Tippen.</summary>
    private const double DragThreshold = 5;

    /// <summary>Zuschneiden eines Bildes: das Bild beim Beginn, sein ganzes Bild im ungedrehten Rahmen und der gerade gezeigte Ausschnitt.
    /// Alles rechnet im Rahmen des Bildes beim Beginn; das Bild selbst bleibt dabei liegen.</summary>
    private sealed class CropSession(PageObject original, (int Width, int Height)? pixels)
    {
        public PageObject Original { get; } = original;
        public ObjectBounds FullImage { get; } = ImageCropping.FullImage(original);
        public (int Width, int Height)? Pixels { get; } = pixels;
        public ObjectCrop Crop { get; set; } = original.Visible;
        /// <summary>Das ganze Bild als Objekt, so wie es beim Zuschneiden gezeigt wird.</summary>
        public PageObject Whole { get; } = ImageCropping.WithCrop(original, ObjectCrop.Full);
    }

    private enum Gesture { None, Move, Resize, Rotate, Crop }

    private Point _start;
    private PageObject? _startObject;
    private Gesture _gesture;
    private ObjectCorner? _corner;
    private CropHandle? _cropHandle;
    private ObjectCrop _cropStart;
    private RotationDrag? _rotation;
    private PageObject? _live;
    private CropSession? _crop;
    private Guid? _selectedBeforePress;
    private bool _pressed, _dragging;

    /// <summary>Auswahl, angezeigte Lage oder Zuschneiden hat sich geändert.</summary>
    public event Action? Changed;

    public NoteEditor? Editor { get; set; }
    public NotePage? Page { get; private set; }
    public bool IsActive { get; private set; }
    public double Zoom { get; private set; } = 1;
    public Guid? SelectedId { get; private set; }
    public PageObject? Selected => Find(SelectedId);

    /// <summary>Das gewählte Objekt ist ein Bild; nur Bilder lassen sich drehen und zuschneiden.</summary>
    public bool SelectedIsImage => Selected?.Source.Kind == BackgroundKind.Image;

    public bool IsCropping => _crop is not null;
    public bool IsRotating => _gesture == Gesture.Rotate && _dragging;

    /// <summary>Drehung, wie sie gerade angezeigt wird (auch während des Drehens).</summary>
    public double? ShownRotation => Selected is { } selected ? Shown(selected).Rotation : null;

    /// <summary>So wird das Objekt gerade gezeigt: während einer Bewegung in der neuen Lage, beim Zuschneiden als ganzes Bild.</summary>
    public PageObject Shown(PageObject pageObject)
    {
        if (_crop is { } crop && crop.Original.Id == pageObject.Id) return crop.Whole;
        return pageObject.Id == SelectedId && _live is { } live ? live : pageObject;
    }

    // Für ObjectHandles: Rahmen des Zuschneidens.
    public ObjectBounds? CropFullImage => _crop?.FullImage;
    public ObjectBounds? CropPivot => _crop?.Original.Bounds;
    public double CropRotation => _crop?.Original.Rotation ?? 0;
    public ObjectCrop? CropArea => _crop?.Crop;

    public void SetPage(NotePage? page)
    {
        CancelCrop();
        Page = page;
        Select(null);
    }

    public void SetActive(bool active)
    {
        CancelCrop();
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

    /// <summary>Nach einer Änderung der Seite: Ein verschwundenes Objekt ist nicht mehr gewählt; ein geändertes Bild beendet das Zuschneiden.</summary>
    public void PageChanged()
    {
        if (_crop is { } crop && Find(crop.Original.Id) != crop.Original) _crop = null;
        if (SelectedId is not null && Selected is null) SelectedId = null;
        Changed?.Invoke();
    }

    // --- Zuschneiden ---

    /// <summary>Beginnt das Zuschneiden des gewählten Bildes. pixels: Größe des Bildes in Bildpunkten, falls bekannt.</summary>
    public void BeginCrop((int Width, int Height)? pixels)
    {
        if (!SelectedIsImage || _pressed) return;
        _crop = new CropSession(Selected!, pixels);
        Changed?.Invoke();
    }

    /// <summary>Zeigt wieder das ganze Bild im Rahmen; erst „Übernehmen“ ändert die Notiz.</summary>
    public void ShowWholeImage()
    {
        if (_crop is null) return;
        _crop.Crop = ObjectCrop.Full;
        Changed?.Invoke();
    }

    /// <summary>Übernimmt den Ausschnitt als einen Undo-Schritt. Unverändert entsteht kein Schritt.</summary>
    public void ApplyCrop()
    {
        if (_crop is not { } crop) return;
        FinishPress();
        _crop = null;
        if (Page is not null && crop.Crop != crop.Original.Visible) Editor?.ReplaceObject(Page, ImageCropping.WithCrop(crop.Original, crop.Crop));
        Changed?.Invoke();
    }

    /// <summary>Beendet das Zuschneiden ohne Änderung.</summary>
    public void CancelCrop()
    {
        if (_crop is null) return;
        FinishPress();
        _crop = null;
        Changed?.Invoke();
    }

    // --- Stift und Maus ---

    public void Press(Point position)
    {
        _pressed = true;
        _dragging = false;
        _start = position;
        _selectedBeforePress = SelectedId;
        _gesture = Gesture.None;
        if (_crop is { } crop)
        {
            // Beim Zuschneiden greifen nur die Griffe und der Ausschnitt; daneben passiert nichts, auch keine andere Auswahl.
            _cropHandle = FindCropHandle(crop, position);
            _cropStart = crop.Crop;
            if (_cropHandle is not null) _gesture = Gesture.Crop;
            Changed?.Invoke();
            return;
        }

        if (IsOnRotationHandle(position)) _gesture = Gesture.Rotate;
        else if ((_corner = FindHandle(position)) is not null) _gesture = Gesture.Resize;
        else
        {
            // Das schon gewählte Objekt hat Vorrang, damit es auch unter einem anderen beweglich bleibt.
            var keepSelection = Selected is { } selected && ObjectGeometry.Contains(selected, position.X, position.Y);
            if (!keepSelection) SelectedId = ObjectsAt(position).FirstOrDefault()?.Id;
            _gesture = Gesture.Move;
        }
        _startObject = Selected;
        if (_gesture == Gesture.Rotate && _startObject is { } start)
            _rotation = new RotationDrag(start.Rotation, ObjectGeometry.PointerAngle(start.Bounds, position.X, position.Y));
        Changed?.Invoke();
    }

    public void Drag(Point position)
    {
        if (!_pressed || Page is null) return;
        var movement = position - _start;
        if (!_dragging && movement.Length * Zoom < DragThreshold) return;

        if (_gesture == Gesture.Crop && _crop is { } crop && _cropHandle is { } handle)
        {
            _dragging = true;
            var (localDx, localDy) = ObjectGeometry.RotateVector(movement.X, movement.Y, -crop.Original.Rotation);
            crop.Crop = ImageCropping.Drag(_cropStart, handle, localDx, localDy, crop.FullImage, crop.Pixels);
            Changed?.Invoke();
            return;
        }
        if (_startObject is not { } start || _gesture is Gesture.None or Gesture.Crop) return;
        _dragging = true;
        _live = _gesture switch
        {
            Gesture.Rotate => start with { Rotation = _rotation!.Update(ObjectGeometry.PointerAngle(start.Bounds, position.X, position.Y)) },
            Gesture.Resize => start with { Bounds = ObjectGeometry.Resize(start.Bounds, start.Rotation, _corner!.Value, movement.X, movement.Y, Page) },
            _ => start with { Bounds = ObjectGeometry.Move(start.Bounds, start.Rotation, movement.X, movement.Y, Page) },
        };
        Changed?.Invoke();
    }

    /// <summary>Beendet die Bewegung und übernimmt das Ergebnis als einen Undo-Schritt.</summary>
    public void Release()
    {
        if (!_pressed) return;
        var result = _live;
        var gesture = _gesture;
        var dragged = _dragging;
        FinishPress();
        if (gesture == Gesture.Crop || _crop is not null) { Changed?.Invoke(); return; }
        if (dragged && result is not null && Page is not null) Editor?.ReplaceObject(Page, result);
        else if (gesture == Gesture.Move) SelectNextBelow();
        Changed?.Invoke();
    }

    private void FinishPress()
    {
        _pressed = false;
        _dragging = false;
        _live = null;
        _rotation = null;
        _cropHandle = null;
        _startObject = null;
        _gesture = Gesture.None;
    }

    public void DeleteSelected()
    {
        if (_crop is null && Page is not null && SelectedId is { } id) Editor?.RemoveObject(Page, id);
    }

    /// <summary>Ein weiterer Tipp auf dieselbe Stelle wählt das Objekt darunter, danach wieder das oberste.</summary>
    private void SelectNextBelow()
    {
        if (SelectedId is null || SelectedId != _selectedBeforePress) return;
        var stack = ObjectsAt(_start).Select(o => o.Id).ToList();
        if (stack.Count == 0) return;
        SelectedId = stack[(stack.IndexOf(SelectedId.Value) + 1) % stack.Count];
    }

    // --- Griffe ---

    /// <summary>Mitte des Drehgriffs auf dem Blatt; null, wenn das gewählte Objekt kein Bild ist.</summary>
    public (double X, double Y)? RotationHandle()
    {
        if (Page is null || _crop is not null || !SelectedIsImage) return null;
        var shown = Shown(Selected!);
        return ObjectGeometry.RotationHandleCenter(shown.Bounds, shown.Rotation,
            ObjectHandles.RotationDistance / Zoom, ObjectHandles.RotationRadius / Zoom, Page);
    }

    private bool IsOnRotationHandle(Point position)
        => RotationHandle() is { } center && ObjectGeometry.Distance(position.X, position.Y, center) <= ObjectHandles.HandleReach / Zoom;

    private ObjectCorner? FindHandle(Point position)
        => Page is not null && Selected is { } selected
            ? ObjectGeometry.FindHandle(selected.Bounds, selected.Rotation, position.X, position.Y,
                ObjectHandles.HandleRadius / Zoom, ObjectHandles.HandleReach / Zoom, Page)
            : null;

    /// <summary>Mitte eines Zuschneidegriffs, wie er angezeigt wird: am Blattrand nach innen gerückt.</summary>
    public (double X, double Y) CropHandleCenter(CropHandle handle)
    {
        var crop = _crop!;
        if (handle == CropHandle.Inside)
        {
            var area = ImageCropping.CropArea(crop.FullImage, crop.Crop);
            return ObjectGeometry.ToPage(crop.Original.Bounds, crop.Original.Rotation, area.CenterX, area.CenterY);
        }
        var center = ImageCropping.HandleCenter(crop.FullImage, crop.Original.Bounds, crop.Original.Rotation, crop.Crop, handle);
        return ObjectGeometry.KeepVisible(center, ObjectHandles.CropHandleRadius / Zoom, Page!);
    }

    private CropHandle? FindCropHandle(CropSession crop, Point position)
        => Page is null ? null : ImageCropping.FindHandle(crop.FullImage, crop.Original.Bounds, crop.Original.Rotation, crop.Crop,
            position.X, position.Y, ObjectHandles.HandleReach / Zoom,
            point => ObjectGeometry.KeepVisible(point, ObjectHandles.CropHandleRadius / Zoom, Page));

    /// <summary>Objekte an dieser Stelle, das oberste zuerst.</summary>
    private IEnumerable<PageObject> ObjectsAt(Point position)
        => Page?.Objects.Reverse().Where(o => ObjectGeometry.Contains(o, position.X, position.Y)) ?? [];

    private PageObject? Find(Guid? objectId) => Page?.Objects.FirstOrDefault(o => o.Id == objectId);
}

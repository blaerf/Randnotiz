using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeigt die platzierten Bilder und PDF-Seiten unter der Handschrift. Nimmt selbst keine Eingaben an.
/// Jedes Objekt ist ein Rahmen in der Größe seines sichtbaren Ausschnitts, um seine Mitte gedreht; das gezeichnete Bild
/// liegt darin an der Stelle seines Ausschnitts. So bleibt beim Zuschneiden das alte Bild richtig liegen, bis das neue gezeichnet ist.</summary>
internal sealed class ObjectLayer : Canvas
{
    private sealed class ObjectView
    {
        public required Border Frame { get; init; }
        public required Canvas Inner { get; init; }
        public required Image Picture { get; init; }
        /// <summary>Breite in Pixeln und Ausschnitt, für die das Bild gezeichnet wurde.</summary>
        public int DrawnWidth { get; set; }
        public ObjectCrop DrawnCrop { get; set; } = ObjectCrop.Full;
    }

    private readonly Dictionary<Guid, ObjectView> _views = [];

    public ObjectLayer() => IsHitTestVisible = false;

    public void Clear()
    {
        _views.Clear();
        Children.Clear();
    }

    /// <summary>Gleicht die Anzeige mit den Objekten ab. shownAs liefert das Objekt so, wie es gerade zu zeigen ist.</summary>
    public void Show(IReadOnlyList<PageObject> objects, Func<PageObject, PageObject> shownAs)
    {
        var wanted = objects.Select(o => o.Id).ToHashSet();
        foreach (var gone in _views.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            Children.Remove(_views[gone].Frame);
            _views.Remove(gone);
        }
        for (var i = 0; i < objects.Count; i++)
        {
            var view = GetOrAddView(objects[i]);
            var shown = shownAs(objects[i]);
            var bounds = shown.Bounds;
            SetLeft(view.Frame, bounds.X);
            SetTop(view.Frame, bounds.Y);
            (view.Frame.Width, view.Frame.Height) = (bounds.Width, bounds.Height);
            view.Frame.RenderTransform = shown.Rotation == 0 ? Transform.Identity : new RotateTransform(shown.Rotation, bounds.Width / 2, bounds.Height / 2);
            PlacePicture(view, shown);
            SetZIndex(view.Frame, i);
        }
    }

    /// <summary>Legt das gezeichnete Bild so in den Rahmen, dass sein Ausschnitt an der richtigen Stelle des ganzen Bildes liegt.</summary>
    private static void PlacePicture(ObjectView view, PageObject shown)
    {
        var crop = shown.Visible;
        var fullWidth = shown.Bounds.Width / crop.Width;
        var fullHeight = shown.Bounds.Height / crop.Height;
        var drawn = view.DrawnCrop;
        SetLeft(view.Picture, (drawn.X - crop.X) * fullWidth);
        SetTop(view.Picture, (drawn.Y - crop.Y) * fullHeight);
        view.Picture.Width = drawn.Width * fullWidth;
        view.Picture.Height = drawn.Height * fullHeight;
    }

    public bool NeedsPicture(Guid objectId, int pixelWidth, ObjectCrop crop)
        => _views.TryGetValue(objectId, out var view) && (view.DrawnWidth != pixelWidth || view.DrawnCrop != crop);

    public void SetPicture(Guid objectId, BitmapSource picture, int pixelWidth, ObjectCrop crop, PageObject shown)
    {
        if (!_views.TryGetValue(objectId, out var view)) return;
        view.Picture.Source = picture;
        view.DrawnWidth = pixelWidth;
        view.DrawnCrop = crop;
        PlacePicture(view, shown);
    }

    private ObjectView GetOrAddView(PageObject pageObject)
    {
        if (_views.TryGetValue(pageObject.Id, out var existing)) return existing;
        var picture = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        var inner = new Canvas { Children = { picture } };
        // Kein eigener Hintergrund: Durchsichtige Bilder zeigen das Blatt darunter (ab 0.15.0).
        // Was außerhalb des Ausschnitts liegt, schneidet der Rahmen ab.
        var frame = new Border { Background = Brushes.Transparent, Child = inner, ClipToBounds = true };
        var view = new ObjectView { Frame = frame, Inner = inner, Picture = picture, DrawnCrop = pageObject.Visible };
        _views[pageObject.Id] = view;
        Children.Add(frame);
        return view;
    }
}

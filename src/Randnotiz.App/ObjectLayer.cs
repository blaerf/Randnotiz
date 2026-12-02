using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Zeigt die platzierten Bilder und PDF-Seiten unter der Handschrift. Nimmt selbst keine Eingaben an.</summary>
internal sealed class ObjectLayer : Canvas
{
    private sealed class ObjectView
    {
        public required Border Frame { get; init; }
        public required Image Picture { get; init; }
        /// <summary>Breite in Pixeln, für die das Bild gezeichnet wurde.</summary>
        public int DrawnWidth { get; set; }
    }

    private readonly Dictionary<Guid, ObjectView> _views = [];

    public ObjectLayer() => IsHitTestVisible = false;

    public void Clear()
    {
        _views.Clear();
        Children.Clear();
    }

    /// <summary>Gleicht die Anzeige mit den Objekten ab. boundsOf liefert die gerade angezeigte Lage.</summary>
    public void Show(IReadOnlyList<PageObject> objects, Func<PageObject, ObjectBounds> boundsOf)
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
            var bounds = boundsOf(objects[i]);
            SetLeft(view.Frame, bounds.X);
            SetTop(view.Frame, bounds.Y);
            (view.Frame.Width, view.Frame.Height) = (bounds.Width, bounds.Height);
            SetZIndex(view.Frame, i);
        }
    }

    public bool NeedsPicture(Guid objectId, int pixelWidth) => _views.TryGetValue(objectId, out var view) && view.DrawnWidth != pixelWidth;

    public void SetPicture(Guid objectId, BitmapSource picture, int pixelWidth)
    {
        if (!_views.TryGetValue(objectId, out var view)) return;
        view.Picture.Source = picture;
        view.DrawnWidth = pixelWidth;
    }

    private ObjectView GetOrAddView(PageObject pageObject)
    {
        if (_views.TryGetValue(pageObject.Id, out var existing)) return existing;
        var picture = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        // Bis das Bild gezeichnet ist, steht hier eine weiße Fläche.
        var frame = new Border { Background = Brushes.White, Child = picture };
        var view = new ObjectView { Frame = frame, Picture = picture };
        _views[pageObject.Id] = view;
        Children.Add(frame);
        return view;
    }
}

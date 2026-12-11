using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

internal static class Bitmaps
{
    /// <summary>Macht ein gezeichnetes Bild für WPF nutzbar, mit Durchsichtigkeit (vormultipliziert wie bei Skia). maxRows schneidet unten ab.</summary>
    public static BitmapSource Create(RenderedPage page, int maxRows = int.MaxValue)
    {
        var rows = Math.Min(page.Height, maxRows);
        var bitmap = BitmapSource.Create(page.Width, rows, 96, 96, PixelFormats.Pbgra32, null, page.Bgra, page.Stride);
        bitmap.Freeze(); // damit ihn jeder Thread benutzen darf
        return bitmap;
    }
}

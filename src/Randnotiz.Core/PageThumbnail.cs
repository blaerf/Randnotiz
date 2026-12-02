using System.Runtime.InteropServices;
using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Zeichnet eine kleine Vorschau einer Seite: Vorlage und Striche.</summary>
public static class PageThumbnail
{
    /// <param name="width">Breite der Vorschau in Pixeln; die Höhe folgt aus der Seite.</param>
    public static RenderedPage Render(BackgroundRenderer renderer, Guid noteId, NotePage page, int width)
    {
        var scale = width / page.Width;
        var height = Math.Max(1, (int)Math.Round(page.Height * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        if (renderer.Render(noteId, page, scale) is { } background)
            DrawBackground(canvas, background, width, height);

        canvas.Scale((float)scale);
        foreach (var stroke in page.Strokes) DrawStroke(canvas, stroke);
        canvas.Flush();
        return new RenderedPage(width, height, bitmap.Bytes);
    }

    private static void DrawBackground(SKCanvas canvas, RenderedPage background, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(background.Width, background.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        Marshal.Copy(background.Bgra, 0, bitmap.GetPixels(), background.Bgra.Length);
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
    }

    private static void DrawStroke(SKCanvas canvas, InkStroke stroke)
    {
        using var builder = new SKPathBuilder { FillType = SKPathFillType.Winding };
        foreach (var polygon in StrokeOutline.Polygons(stroke))
            builder.AddPoly([.. polygon.Select(p => new SKPoint((float)p.X, (float)p.Y))], close: true);
        using var path = builder.Detach();
        using var paint = new SKPaint { Color = new SKColor(stroke.Argb), IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path, paint);
    }
}

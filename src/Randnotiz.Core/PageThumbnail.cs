using System.Runtime.InteropServices;
using SkiaSharp;

namespace Randnotiz.Core;

/// <summary>Zeichnet eine kleine Vorschau einer Seite: Vorlage, Objekte und Striche.</summary>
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
        DrawPaper(canvas, page, scale);

        if (renderer.Render(noteId, page, scale) is { } background)
            DrawImage(canvas, background, new SKRect(0, 0, width, height));
        foreach (var pageObject in page.Objects) DrawObject(canvas, renderer, noteId, pageObject, scale);

        canvas.Scale((float)scale);
        foreach (var layer in InkTools.DrawingLayers(page.Strokes)) DrawLayer(canvas, layer);
        canvas.Flush();
        return new RenderedPage(width, height, bitmap.Bytes);
    }

    /// <summary>Papiermuster als unterste Ebene, in denselben Formen wie Bildschirm und PDF.</summary>
    private static void DrawPaper(SKCanvas canvas, NotePage page, double scale)
    {
        var paper = PaperDrawing.For(page);
        var f = (float)scale;
        using var line = new SKPaint { Color = new SKColor(PaperDrawing.LineArgb), IsAntialias = true, Style = SKPaintStyle.Fill };
        foreach (var r in paper.Lines)
            canvas.DrawRect((float)r.X * f, (float)r.Y * f, (float)r.Width * f, (float)r.Height * f, line);
        using var dot = new SKPaint { Color = new SKColor(PaperDrawing.DotArgb), IsAntialias = true, Style = SKPaintStyle.Fill };
        foreach (var (x, y) in paper.Dots)
            canvas.DrawCircle((float)x * f, (float)y * f, (float)PaperDrawing.DotRadius * f, dot);
    }

    private static void DrawImage(SKCanvas canvas, RenderedPage picture, SKRect target)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        Marshal.Copy(picture.Bgra, 0, bitmap.GetPixels(), picture.Bgra.Length);
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, target, new SKSamplingOptions(SKFilterMode.Linear));
    }

    private static void DrawObject(SKCanvas canvas, BackgroundRenderer renderer, Guid noteId, PageObject pageObject, double scale)
    {
        var bounds = pageObject.Bounds;
        var image = renderer.Render(noteId, pageObject.Source, bounds.Width, bounds.Height, scale, pageObject.Visible);
        var target = SKRect.Create(
            (float)(bounds.X * scale), (float)(bounds.Y * scale), (float)(bounds.Width * scale), (float)(bounds.Height * scale));
        canvas.Save();
        // Gedreht wird um die Mitte des sichtbaren Ausschnitts, im Uhrzeigersinn wie auf dem Bildschirm.
        if (pageObject.Rotation != 0) canvas.RotateDegrees((float)pageObject.Rotation, target.MidX, target.MidY);
        DrawImage(canvas, image, target);
        canvas.Restore();
    }

    private static void DrawLayer(SKCanvas canvas, InkLayer layer)
    {
        using var builder = new SKPathBuilder { FillType = SKPathFillType.Winding };
        foreach (var polygon in layer.Polygons())
            builder.AddPoly([.. polygon.Select(p => new SKPoint((float)p.X, (float)p.Y))], close: true);
        using var path = builder.Detach();
        using var paint = new SKPaint { Color = new SKColor(layer.Argb), IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path, paint);
    }
}

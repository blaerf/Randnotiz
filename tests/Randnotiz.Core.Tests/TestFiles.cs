using System.Text;
using SkiaSharp;

namespace Randnotiz.Core.Tests;

public sealed class TempStore : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("randnotiz").FullName;
    public NoteStore Store { get; }
    public TempStore() => Store = new(Path.Combine(Dir, "Notes"));
    public string Write(string name, byte[] data)
    {
        var path = Path.Combine(Dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }
    public void Dispose() => Directory.Delete(Dir, true);
}

public static class TestFiles
{
    /// <summary>Vier Seiten: rot (A4), grün (gedreht), blau (beschnitten + offene Transformation), weiß mit Anmerkung.</summary>
    public static byte[] Pdf()
    {
        string[] pages =
        [
            "/MediaBox [0 0 595 842]",
            "/MediaBox [0 0 400 600] /Rotate 90",
            "/MediaBox [0 0 500 700] /CropBox [100 50 400 650]",
            "/MediaBox [0 0 300 300] /Annots [20 0 R]",
        ];
        string[] contents =
        [
            "1 0 0 rg 0 742 100 100 re f",
            "0 1 0 rg 0 500 100 100 re f",
            "2 0 0 2 30 40 cm 0 0 1 rg 35 255 50 50 re f",
            "q Q",
        ];
        var objects = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', Enumerable.Range(0, pages.Length).Select(i => $"{3 + i} 0 R"))}] >>",
            [20] = "<< /Type /Annot /Subtype /Square /F 4 /Rect [100 100 200 200] /AP << /N 21 0 R >> >>",
            [21] = Stream("1 1 0 rg 0 0 100 100 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 100]"),
        };
        for (var i = 0; i < pages.Length; i++)
        {
            objects[3 + i] = $"<< /Type /Page /Parent 2 0 R {pages[i]} /Resources << >> /Contents {10 + i} 0 R >>";
            objects[10 + i] = Stream(contents[i], "");
        }
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new Dictionary<int, int>();
        foreach (var (id, body) in objects)
        {
            offsets[id] = sb.Length;
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append("xref\n0 22\n0000000000 65535 f \n");
        for (var i = 1; i < 22; i++)
            sb.Append(offsets.TryGetValue(i, out var o) ? $"{o:D10} 00000 n \n" : "0000000000 00000 f \n");
        sb.Append($"trailer << /Size 22 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());

        static string Stream(string s, string dict) => $"<< {dict} /Length {s.Length} >>\nstream\n{s}\nendstream";
    }

    /// <summary>Eine Seite mit einem Wort als Text.</summary>
    public static byte[] TextPdf(string word)
    {
        var content = $"BT /F1 40 Tf 50 100 Td ({word}) Tj ET";
        return Encoding.ASCII.GetBytes($"""
            %PDF-1.7
            1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
            2 0 obj << /Type /Pages /Count 1 /Kids [3 0 R] >> endobj
            3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >> endobj
            4 0 obj << /Length {content.Length} >>
            stream
            {content}
            endstream endobj
            5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj
            trailer << /Size 6 /Root 1 0 R >>
            %%EOF
            """);
    }

    /// <summary>Bild mit roter linker und blauer rechter Hälfte.</summary>
    public static byte[] Image(int w, int h, SKEncodedImageFormat format)
    {
        using var bmp = new SKBitmap(w, h);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Blue);
            c.DrawRect(0, 0, w / 2f, h, new SKPaint { Color = SKColors.Red });
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(format, 95);
        return data.ToArray();
    }

    /// <summary>Fügt einem JPEG eine EXIF-Ausrichtung hinzu.</summary>
    public static byte[] WithExif(byte[] jpeg, byte orientation)
    {
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*\0\0\0\u0008"u8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0];
        return [jpeg[0], jpeg[1], .. exif, .. jpeg[2..]];
    }

    public static (int R, int G, int B) At(RenderedPage p, double u, double v)
    {
        int x = Math.Clamp((int)(u * p.Width), 0, p.Width - 1), y = Math.Clamp((int)(v * p.Height), 0, p.Height - 1);
        var i = y * p.Stride + x * 4;
        return (p.Bgra[i + 2], p.Bgra[i + 1], p.Bgra[i]);
    }

    public static bool Near((int R, int G, int B) a, (int R, int G, int B) b)
        => Math.Abs(a.R - b.R) < 30 && Math.Abs(a.G - b.G) < 30 && Math.Abs(a.B - b.B) < 30;

    public static InkStroke Line(float x0, float y0, float x1, float y1, float width = 8, uint argb = 0xFF800080, float pressure = 0.5f)
        => InkStroke.Create(argb, width, Enumerable.Range(0, 21).Select(i =>
            new InkPoint(x0 + (x1 - x0) * i / 20, y0 + (y1 - y0) * i / 20, pressure)));
}

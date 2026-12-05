using System.Text.Json;
using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Wo die schwebende Leiste des Whiteboard Mode sitzt. None: frei auf dem Bildschirm (waagerecht).</summary>
public enum BarDock { None, Top, Bottom, Left, Right }

/// <summary>Lage der Leiste in geräteunabhängigen Bildpunkten (1/96 Zoll), gemessen von der linken oberen Bildschirmecke.
/// X und Y sind die linke obere Ecke der Leiste.</summary>
public sealed record BarState(BarDock Dock, double X, double Y, bool Collapsed);

/// <summary>Rechnung für das Ziehen und Andocken der Leiste. Kennt keine Oberfläche, nur Zahlen.</summary>
public static class BarLayout
{
    /// <summary>So nah (oder näher) muss die Stiftspitze beim Ziehen an einen Bildschirmrand, damit die Leiste dort andockt.
    /// 64 Bildpunkte sind auf dem Surface Pro 9 bei 200 % rund 12 mm.</summary>
    public const double SnapDistance = 64;

    /// <summary>Erst weiter weg löst sich eine angedockte Leiste wieder (rund 18 mm). Der Abstand zwischen beiden Werten
    /// verhindert ein Hin- und Herspringen, wenn der Stift genau an der Grenze zittert.</summary>
    public const double ReleaseDistance = 96;

    /// <summary>Abstand der Leiste zum Bildschirmrand, angedockt wie frei.</summary>
    public const double Gap = 8;

    /// <summary>Reihenfolge bei gleichem Abstand, etwa genau in einer Ecke: erst oben, dann unten, dann links, dann rechts.
    /// Waagerechte Lagen gehen vor, weil sie in der Höhe am wenigsten Platz nehmen.</summary>
    private static readonly BarDock[] Sides = [BarDock.Top, BarDock.Bottom, BarDock.Left, BarDock.Right];

    public static bool IsVertical(BarDock dock) => dock is BarDock.Left or BarDock.Right;

    /// <summary>Seite, an der die Leiste beim Ziehen gerade andockt.</summary>
    /// <param name="penX">Stiftspitze, von links gemessen.</param>
    /// <param name="penY">Stiftspitze, von oben gemessen.</param>
    /// <param name="current">Seite, an der sie in diesem Moment angedockt ist.</param>
    public static BarDock DockWhileDragging(double penX, double penY, double screenWidth, double screenHeight, BarDock current)
    {
        double DistanceTo(BarDock side) => side switch
        {
            BarDock.Top => penY,
            BarDock.Bottom => screenHeight - penY,
            BarDock.Left => penX,
            BarDock.Right => screenWidth - penX,
            _ => double.PositiveInfinity,
        };

        // Angedockt bleibt angedockt, bis der Stift sich deutlich von diesem Rand entfernt.
        if (current != BarDock.None && DistanceTo(current) <= ReleaseDistance) return current;

        var nearest = BarDock.None;
        var nearestDistance = SnapDistance;
        foreach (var side in Sides)
        {
            var distance = DistanceTo(side);
            // Nur echt kleiner: Bei Gleichstand bleibt die Seite, die in Sides weiter vorn steht.
            if (distance < nearestDistance || (nearest == BarDock.None && distance <= SnapDistance))
            {
                nearest = side;
                nearestDistance = distance;
            }
        }
        return nearest;
    }

    /// <summary>Lage der Leiste ganz auf dem Bildschirm. Angedockt sitzt sie an ihrem Rand; längs des Randes und frei
    /// wird sie nur so weit verschoben, dass sie mit allen Knöpfen sichtbar bleibt.</summary>
    /// <param name="x">Gewünschte linke Kante.</param>
    /// <param name="y">Gewünschte obere Kante.</param>
    public static (double X, double Y) Place(BarDock dock, double x, double y, double barWidth, double barHeight, double screenWidth, double screenHeight)
    {
        x = dock switch
        {
            BarDock.Left => Gap,
            BarDock.Right => screenWidth - barWidth - Gap,
            _ => x,
        };
        y = dock switch
        {
            BarDock.Top => Gap,
            BarDock.Bottom => screenHeight - barHeight - Gap,
            _ => y,
        };
        return (Fit(x, barWidth, screenWidth), Fit(y, barHeight, screenHeight));
    }

    /// <summary>Startlage beim allerersten Aufruf: oben angedockt, waagerecht in der Mitte.</summary>
    public static BarState Start(double barWidth, double screenWidth)
        => new(BarDock.Top, Math.Max(Gap, (screenWidth - barWidth) / 2), Gap, false);

    /// <summary>Hält eine Kante zwischen den Rändern. Passt die Leiste gar nicht, beginnt sie am Rand (auf einem Bildschirm,
    /// der kleiner ist als die Leiste, lässt sich nicht alles zeigen).</summary>
    private static double Fit(double position, double size, double screen)
    {
        if (!double.IsFinite(position)) position = Gap;
        var highest = screen - size - Gap;
        if (highest < Gap) return Math.Max(0, (screen - size) / 2);
        return Math.Clamp(position, Gap, highest);
    }
}

/// <summary>Merkt sich Lage, Andockseite und Klappzustand der Leiste in einer kleinen JSON-Datei neben <c>werkzeuge.json</c>.
/// Das ist eine Einstellung dieses Geräts, kein Notizinhalt: Sie kommt nicht in die Sicherung, und eine fehlende oder
/// unlesbare Datei ergibt die Startlage.</summary>
public sealed class WhiteboardSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Converters = { new JsonStringEnumConverter() },
    };

    private sealed record FileContent(int Schema, BarDock Dock, double X, double Y, bool Collapsed);

    private readonly string _path;

    /// <summary>null: Die Leiste wurde auf diesem Gerät noch nie gezeigt.</summary>
    public BarState? Bar { get; private set; }

    /// <summary>Letzter Fehler beim Schreiben; die Lage gilt dann nur bis zum Beenden.</summary>
    public string? SaveError { get; private set; }

    public WhiteboardSettings(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<FileContent>(File.ReadAllBytes(path), Json) is { Schema: 1 } file
                && Enum.IsDefined(file.Dock) && double.IsFinite(file.X) && double.IsFinite(file.Y))
                Bar = new BarState(file.Dock, file.X, file.Y, file.Collapsed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { /* Startlage */ }
    }

    public void Save(BarState bar)
    {
        if (bar == Bar) return;
        Bar = bar;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            NoteStore.AtomicWrite(_path, JsonSerializer.SerializeToUtf8Bytes(new FileContent(1, bar.Dock, Math.Round(bar.X, 1), Math.Round(bar.Y, 1), bar.Collapsed), Json));
            SaveError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveError = e.Message; }
    }
}

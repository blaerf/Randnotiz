namespace Randnotiz.Core;

/// <summary>Eigenschaften der vier Schreibwerkzeuge. Bildschirm, Vorschau und PDF lesen sie alle von hier.</summary>
public static class InkTools
{
    /// <summary>Wie stark der Stiftdruck die Breite ändert: Faktor bei Druck 0 und bei Druck 1.
    /// Bei mittlerem Druck (0,5) ist jeder Strich genau so breit wie eingestellt.</summary>
    private static (float AtZero, float AtFull) PressureRange(InkKind kind) => kind switch
    {
        InkKind.Pencil => (0.7f, 1.3f),
        InkKind.Fountain or InkKind.Highlighter => (0.5f, 1.5f),
        _ => (0.25f, 1.75f),
    };

    /// <summary>Rechnet den Druck des Stifts so um, dass die WPF-Formel (InkStroke.Factor) den Faktor des Werkzeugs ergibt.
    /// Beim Stift bleibt er unverändert.</summary>
    public static float EffectivePressure(InkKind kind, float pressure)
    {
        var (atZero, atFull) = PressureRange(kind);
        var factor = atZero + (atFull - atZero) * Math.Clamp(pressure, 0, 1);
        return (factor - 0.25f) / 1.5f;
    }

    /// <summary>Spitze bei mittlerem Druck. Füller: schräge Feder, quer zur Feder dünn. Textmarker: senkrechter Keil.</summary>
    public static InkTip Tip(InkKind kind, float width) => kind switch
    {
        InkKind.Fountain => new(false, width * 0.2f, width, 45),
        InkKind.Highlighter => new(false, width * 0.3f, width, 0),
        _ => new(true, width, width, 0),
    };

    /// <summary>Was auf dem Blatt nacheinander als je eine Fläche gefüllt wird, von unten nach oben.
    /// Zuerst die Textmarker: alle gleicher Farbe und Deckkraft zusammen als eine Fläche, damit sie sich nie
    /// gegenseitig abdunkeln (auch nicht Reste nach dem Radieren). Danach jeder andere Strich einzeln, wie geschrieben.
    /// Ein einzelner Strich deckt sich selbst nicht doppelt ab, weil er ebenfalls als eine Fläche gefüllt wird.</summary>
    public static IEnumerable<InkLayer> DrawingLayers(IEnumerable<InkStroke> strokes)
    {
        var all = strokes.ToList();
        foreach (var group in all.Where(IsHighlighter).GroupBy(s => s.Argb)) // GroupBy behält die Reihenfolge des ersten Auftretens
            yield return new InkLayer(group.Key, [.. group]);
        foreach (var stroke in all.Where(s => !IsHighlighter(s)))
            yield return new InkLayer(stroke.Argb, [stroke]);
    }

    public static bool IsHighlighter(InkStroke stroke) => stroke.Kind == InkKind.Highlighter;
}

/// <summary>Eine Fläche auf dem Blatt: ein oder mehrere Striche, gefüllt mit einer Farbe (Füllregel „nonzero“).</summary>
public sealed record InkLayer(uint Argb, IReadOnlyList<InkStroke> Strokes)
{
    public IEnumerable<(double X, double Y)[]> Polygons() => Strokes.SelectMany(StrokeOutline.Polygons);
}

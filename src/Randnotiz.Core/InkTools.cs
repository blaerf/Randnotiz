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

    /// <summary>Reihenfolge auf dem Blatt: Textmarker unten, sonst wie geschrieben.</summary>
    public static IEnumerable<InkStroke> DrawingOrder(IEnumerable<InkStroke> strokes)
        => strokes.OrderBy(s => s.Kind == InkKind.Highlighter ? 0 : 1); // OrderBy ist stabil
}

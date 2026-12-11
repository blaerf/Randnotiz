namespace Randnotiz.Core;

/// <summary>Umsortieren per Ziehen (ab 0.18.0): Beim Ziehen zeigt eine Linie eine Lücke zwischen zwei Einträgen.
/// Lücke 0 liegt vor dem ersten Eintrag, Lücke <c>count</c> hinter dem letzten.</summary>
public static class Reorder
{
    /// <summary>Neue Stelle des gezogenen Eintrags, wenn er in die Lücke fällt. Hinter ihm rückt alles um eins auf,
    /// darum zählt eine Lücke hinter dem Eintrag eins weniger.</summary>
    public static int IndexForGap(int from, int gap) => gap > from ? gap - 1 : gap;

    /// <summary>Die Lücken direkt vor und hinter dem Eintrag ändern nichts.</summary>
    public static bool Changes(int from, int gap) => gap != from && gap != from + 1;

    /// <summary>Stellt den Eintrag an der Stelle <paramref name="from"/> in die Lücke <paramref name="gap"/>.</summary>
    public static void Move<T>(IList<T> items, int from, int gap)
    {
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(IndexForGap(from, gap), item);
    }
}

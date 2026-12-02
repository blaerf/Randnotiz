namespace Randnotiz.Core;

/// <summary>Kurze Datumsangabe für die Übersicht, zum Beispiel „Heute, 10:24“.</summary>
public static class NoteDate
{
    private static readonly string[] Months =
        ["Jan.", "Feb.", "März", "Apr.", "Mai", "Juni", "Juli", "Aug.", "Sep.", "Okt.", "Nov.", "Dez."];

    public static string Format(DateTime date, DateTime now)
    {
        var time = $"{date.Hour:00}:{date.Minute:00}";
        if (date.Date == now.Date) return "Heute, " + time;
        if (date.Date == now.Date.AddDays(-1)) return "Gestern, " + time;
        var year = date.Year == now.Year ? "" : " " + date.Year;
        return $"{date.Day}. {Months[date.Month - 1]}{year}, {time}";
    }
}

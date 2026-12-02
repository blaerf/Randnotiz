using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Alle Koordinaten sind Seiteneinheiten (1/96 Zoll), Ursprung oben links.</summary>
public readonly record struct InkPoint(float X, float Y, float Pressure);

/// <summary>Ein unveränderlicher Strich. Änderungen erzeugen neue Striche, das hält Undo einfach.</summary>
public sealed record InkStroke(Guid Id, uint Argb, float Width, ImmutableArray<InkPoint> Points)
{
    public static InkStroke Create(uint argb, float width, IEnumerable<InkPoint> points)
        => new(Guid.NewGuid(), argb, width, [.. points]);

    /// <summary>Halbe Strichbreite am Punkt. Formel wie in WPF (Druck 0..1 ergibt Faktor 0,25..1,75),
    /// damit Export und Bildschirm zusammenpassen.</summary>
    public float RadiusAt(InkPoint p) => Width * (0.25f + 1.5f * p.Pressure) / 2f;
}

public enum BackgroundKind { Pdf, Image }

public sealed record PageBackground(BackgroundKind Kind, string Asset, int PageIndex);

public sealed class NotePage
{
    public const double A4Width = 210 / 25.4 * 96, A4Height = 297 / 25.4 * 96;

    public Guid Id { get; init; } = Guid.NewGuid();
    public double Width { get; init; } = A4Width;
    public double Height { get; init; } = A4Height;
    public PageBackground? Background { get; init; }
    /// <summary>Platzierte Bilder und PDF-Seiten; das letzte liegt oben. Striche liegen immer darüber.</summary>
    public ImmutableArray<PageObject> Objects { get; internal set; } = [];
    public ImmutableArray<InkStroke> Strokes { get; internal set; } = [];
}

public sealed class Note
{
    public const int MaxTitleLength = 200;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public DateTimeOffset Created { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.Now;
    public List<NotePage> Pages { get; init; } = [];
}

/// <summary>Eintrag der Übersicht. Error ist gesetzt, wenn die Notiz nicht lesbar ist.</summary>
public sealed record NoteSummary(Guid Id, string Title, DateTimeOffset Modified, int PageCount, string? Error);

/// <summary>Fehler mit einer Meldung, die direkt angezeigt werden kann.</summary>
public sealed class RandnotizException(string message, Exception? inner = null) : Exception(message, inner);

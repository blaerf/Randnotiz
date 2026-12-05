using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Alle Koordinaten sind Seiteneinheiten (1/96 Zoll), Ursprung oben links.</summary>
public readonly record struct InkPoint(float X, float Y, float Pressure);

/// <summary>Womit ein Strich geschrieben wurde. Bestimmt Spitze, Druckverhalten und Reihenfolge auf dem Blatt.
/// Striche aus Versionen vor 0.7.0 sind alle „Pen“.</summary>
public enum InkKind { Pen, Pencil, Fountain, Highlighter }

/// <summary>Form der Spitze in Seiteneinheiten bei mittlerem Druck. Rund heißt Kreis mit Durchmesser Width.
/// Sonst ein Rechteck Width × Height, um Angle Grad gedreht (im Uhrzeigersinn auf dem Bildschirm).</summary>
public readonly record struct InkTip(bool Round, float Width, float Height, float Angle);

/// <summary>Ein unveränderlicher Strich. Änderungen erzeugen neue Striche, das hält Undo einfach.
/// Der Druck der Punkte ist schon auf das Werkzeug umgerechnet (siehe InkTools.EffectivePressure).</summary>
public sealed record InkStroke(Guid Id, uint Argb, float Width, ImmutableArray<InkPoint> Points, InkKind Kind = InkKind.Pen)
{
    public static InkStroke Create(uint argb, float width, IEnumerable<InkPoint> points, InkKind kind = InkKind.Pen)
        => new(Guid.NewGuid(), argb, width, [.. points], kind);

    /// <summary>Druckfaktor am Punkt. Formel wie in WPF (Druck 0..1 ergibt Faktor 0,25..1,75),
    /// damit Export und Bildschirm zusammenpassen.</summary>
    public static float Factor(InkPoint p) => 0.25f + 1.5f * p.Pressure;

    /// <summary>Halbe Strichbreite am Punkt; bei flacher Spitze die halbe lange Seite.</summary>
    public float RadiusAt(InkPoint p) => Width * Factor(p) / 2f;

    public InkTip Tip => InkTools.Tip(Kind, Width);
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
    /// <summary>Papiermuster hinter allen Inhalten. Nur für Seiten ohne importierte Vorlage (Background).</summary>
    public PaperPattern Paper { get; internal set; } = PaperPattern.Plain;

    /// <summary>Neue leere Seite mit dem Papier einer vorhandenen, etwa der gerade angezeigten.</summary>
    public static NotePage Blank(PaperPattern paper) => new() { Paper = paper };

    /// <summary>Vollständige Kopie mit neuen Ids für Seite, Striche und Objekte; so teilen sich Original und Kopie keine Identität.
    /// Striche, Objekte, Vorlage und Papier sind unveränderlich, ihre Werte dürfen geteilt werden: Jede Änderung an einer Seite
    /// ersetzt sie dort durch neue. Vorlagen (PDF/Bild) sind Dateien, die nach ihrer Prüfsumme heißen und nie geändert werden.</summary>
    public NotePage Duplicate() => new()
    {
        Width = Width,
        Height = Height,
        Background = Background,
        Paper = Paper,
        Objects = [.. Objects.Select(o => o with { Id = Guid.NewGuid() })],
        Strokes = [.. Strokes.Select(s => s with { Id = Guid.NewGuid() })],
    };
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

/// <summary>Eintrag der Übersicht. Error ist gesetzt, wenn die Notiz nicht lesbar ist.
/// HasPaper: mindestens eine Seite hat ein Papiermuster.</summary>
public sealed record NoteSummary(Guid Id, string Title, DateTimeOffset Modified, int PageCount, string? Error, bool HasPaper = false);

/// <summary>Fehler mit einer Meldung, die direkt angezeigt werden kann.</summary>
public sealed class RandnotizException(string message, Exception? inner = null) : Exception(message, inner);

using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Lage und Größe auf dem Notizblatt, in Seiteneinheiten.</summary>
public readonly record struct ObjectBounds(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>Ein Bild oder eine PDF-Seite, frei auf einem Notizblatt platziert.
/// Unveränderlich wie ein Strich: Verschieben und Skalieren erzeugen ein neues Objekt mit gleicher Id.</summary>
public sealed record PageObject(Guid Id, PageBackground Source, ObjectBounds Bounds)
{
    public static PageObject Create(PageBackground source, ObjectBounds bounds) => new(Guid.NewGuid(), source, bounds);
}

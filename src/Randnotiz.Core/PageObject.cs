using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Lage und Größe auf dem Notizblatt, in Seiteneinheiten.</summary>
public readonly record struct ObjectBounds(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore] public double CenterX => X + Width / 2;
    [JsonIgnore] public double CenterY => Y + Height / 2;

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>Sichtbarer Ausschnitt eines Bildes in Anteilen des ganzen Bildes: (0, 0, 1, 1) ist das ganze Bild.
/// Das Bild selbst bleibt immer vollständig gespeichert; der Ausschnitt blendet nur aus (ab 0.14.0).</summary>
public readonly record struct ObjectCrop(double X, double Y, double Width, double Height)
{
    public static readonly ObjectCrop Full = new(0, 0, 1, 1);

    /// <summary>Kleine Rechenfehler am Rand gelten noch als innerhalb.</summary>
    private const double Tolerance = 1e-9;

    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;

    [JsonIgnore]
    public bool IsValid => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height)
                           && X >= 0 && Y >= 0 && Width > 0 && Height > 0
                           && Right <= 1 + Tolerance && Bottom <= 1 + Tolerance;
}

/// <summary>Ein Bild oder eine PDF-Seite, frei auf einem Notizblatt platziert.
/// Unveränderlich wie ein Strich: Verschieben, Skalieren, Drehen und Zuschneiden erzeugen ein neues Objekt mit gleicher Id.
/// Bounds ist das ungedrehte Rechteck des sichtbaren Ausschnitts; gedreht wird um seine Mitte (ab 0.14.0, nur Bilder).</summary>
public sealed record PageObject(Guid Id, PageBackground Source, ObjectBounds Bounds)
{
    /// <summary>Drehung in Grad im Uhrzeigersinn auf dem Bildschirm, 0 bis unter 360. Wird mit 0 nicht gespeichert,
    /// damit Notizen ohne Drehung Byte für Byte wie vor 0.14.0 bleiben.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Rotation { get; init; }

    /// <summary>Sichtbarer Ausschnitt; null heißt ganzes Bild und wird nicht gespeichert.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectCrop? Crop { get; init; }

    [JsonIgnore] public ObjectCrop Visible => Crop ?? ObjectCrop.Full;

    /// <summary>Gedreht oder zugeschnitten; solche Notizen brauchen Dateiversion 4.</summary>
    [JsonIgnore] public bool IsEdited => Rotation != 0 || Crop is not null;

    public static PageObject Create(PageBackground source, ObjectBounds bounds) => new(Guid.NewGuid(), source, bounds);
}

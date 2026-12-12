using System.Text.Json;
using System.Text.Json.Serialization;

namespace Randnotiz.Core;

/// <summary>Einstellung eines Schreibwerkzeugs. Rgb ohne Deckkraft; Opacity in Prozent.</summary>
public sealed record ToolSetting(uint Rgb, double WidthMm, int Opacity, bool Pressure)
{
    public uint Argb => (uint)Math.Round(Opacity * 2.55) << 24 | Rgb & 0xFFFFFF;
}

/// <summary>Grenzen und Startwerte je Werkzeug.</summary>
public sealed record ToolRange(double MinWidthMm, double MaxWidthMm, ToolSetting Default);

/// <summary>Helles oder dunkles Design der App (ab 0.21.0). <see cref="System"/> folgt der Windows-Einstellung „App-Modus“.</summary>
public enum AppTheme { System, Light, Dark }

/// <summary>Merkt sich die letzten Einstellungen je Schreibwerkzeug und das zuletzt benutzte Werkzeug in einer kleinen JSON-Datei.
/// Eine fehlende oder unlesbare Datei ergibt die Startwerte; Notizen sind davon nie betroffen.
/// Ab 0.17.0 steht dort auch, ob die Formerkennung an ist (fehlt der Eintrag, ist sie an; ältere Versionen überlesen ihn).
/// Ab 0.20.0 außerdem, ob die normale Ansicht mit Werkzeugleiste oder mit Werkzeugrad arbeitet (fehlt der Eintrag: Leiste).
/// Ältere Versionen überlesen ihn; speichern sie danach etwas, fällt er weg, und es gilt wieder die Leiste.
/// Ab 0.21.0 steht dort das Design (hell, dunkel, wie Windows); fehlt der Eintrag, gilt „wie Windows“.</summary>
public sealed class ToolSettings
{
    public const int MinOpacity = 10, MaxOpacity = 100;

    public static readonly IReadOnlyDictionary<InkKind, ToolRange> Ranges = new Dictionary<InkKind, ToolRange>
    {
        [InkKind.Pen] = new(0.2, 5, new(0x000000, 0.5, 100, true)),
        [InkKind.Pencil] = new(0.1, 2, new(0x000000, 0.3, 75, true)),
        [InkKind.Fountain] = new(0.3, 5, new(0x0B47D9, 1.0, 100, true)),
        [InkKind.Highlighter] = new(2, 12, new(0xFFDD00, 5, 40, false)),
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Converters = { new JsonStringEnumConverter() },
    };

    private sealed record FileContent(int Schema, InkKind Current, Dictionary<InkKind, ToolSetting> Tools, bool? Shapes = null, bool? Wheel = null, AppTheme? Theme = null);

    private readonly string _path;
    private readonly Dictionary<InkKind, ToolSetting> _tools = [];

    public InkKind Current { get; private set; } = InkKind.Pen;

    /// <summary>Formerkennung an (Startwert, Entscheidung des Nutzers vom 11.12.2026) oder aus.</summary>
    public bool Shapes { get; private set; } = true;

    /// <summary>Normale Ansicht ohne Werkzeugleiste, nur mit Werkzeugrad (ab 0.20.0). Anfangs aus: Die Leiste bleibt, wie sie war.</summary>
    public bool UseWheel { get; private set; }

    /// <summary>Design der App (ab 0.21.0). Anfangs wie Windows (Entscheidung des Nutzers vom 12.12.2026).</summary>
    public AppTheme Theme { get; private set; } = AppTheme.System;

    /// <summary>Letzter Fehler beim Schreiben; die Einstellungen gelten dann nur bis zum Beenden.</summary>
    public string? SaveError { get; private set; }

    public ToolSettings(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<FileContent>(File.ReadAllBytes(path), Json) is { Schema: 1 } file)
            {
                if (Enum.IsDefined(file.Current)) Current = file.Current;
                Shapes = file.Shapes ?? true;
                UseWheel = file.Wheel ?? false;
                Theme = file.Theme is { } theme && Enum.IsDefined(theme) ? theme : AppTheme.System;
                foreach (var (kind, setting) in file.Tools ?? [])
                    if (Ranges.ContainsKey(kind) && setting is not null) _tools[kind] = Clamp(kind, setting);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { /* Startwerte */ }
    }

    public ToolSetting this[InkKind kind] => _tools.GetValueOrDefault(kind) ?? Ranges[kind].Default;

    public void Set(InkKind kind, ToolSetting setting)
    {
        _tools[kind] = Clamp(kind, setting);
        Save();
    }

    public void Choose(InkKind kind)
    {
        if (Current == kind) return;
        Current = kind;
        Save();
    }

    public void SetShapes(bool on)
    {
        if (Shapes == on) return;
        Shapes = on;
        Save();
    }

    public void SetUseWheel(bool on)
    {
        if (UseWheel == on) return;
        UseWheel = on;
        Save();
    }

    public void SetTheme(AppTheme theme)
    {
        if (Theme == theme || !Enum.IsDefined(theme)) return;
        Theme = theme;
        Save();
    }

    private static ToolSetting Clamp(InkKind kind, ToolSetting s)
    {
        var range = Ranges[kind];
        var width = double.IsFinite(s.WidthMm) ? Math.Clamp(s.WidthMm, range.MinWidthMm, range.MaxWidthMm) : range.Default.WidthMm;
        return new(s.Rgb & 0xFFFFFF, width, Math.Clamp(s.Opacity, MinOpacity, MaxOpacity), s.Pressure);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var all = Ranges.Keys.ToDictionary(k => k, k => this[k]);
            NoteStore.AtomicWrite(_path, JsonSerializer.SerializeToUtf8Bytes(new FileContent(1, Current, all, Shapes, UseWheel, Theme), Json));
            SaveError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveError = e.Message; }
    }
}

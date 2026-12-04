namespace Randnotiz.Core;

/// <summary>Version der laufenden App, gelesen aus der Angabe, die der Build in das Programm schreibt
/// (AssemblyInformationalVersion, z. B. „0.8.0+3f2a…“). Die Nummer selbst kommt aus Directory.Build.props.</summary>
public sealed record AppVersion(string Number, string? Commit)
{
    /// <summary>Zerlegt „0.8.0+abcdef…“ in Nummer und kurzen Commit. Ohne „+“ gibt es keinen Commit.</summary>
    public static AppVersion Parse(string informational)
    {
        var parts = informational.Trim().Split('+', 2);
        var commit = parts.Length > 1 && parts[1].Length > 0 ? parts[1][..Math.Min(7, parts[1].Length)] : null;
        return new(parts[0], commit);
    }

    /// <summary>Für die Anzeige, z. B. „Version 0.8.0“.</summary>
    public override string ToString() => "Version " + Number;
}

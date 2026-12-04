namespace Randnotiz.Core;

/// <summary>Eine Notiz mit ihrer Zieldatei. Overwrite nur, wenn dem Ersetzen zugestimmt wurde.</summary>
public sealed record ExportTarget(NoteSummary Note, string Path, bool Overwrite);

public sealed record ExportFailure(string Title, string Message);

/// <summary>Was beim Export wirklich entstanden ist.</summary>
public sealed record ExportResult(IReadOnlyList<string> Created, IReadOnlyList<ExportFailure> Failed, bool Cancelled);

/// <summary>Exportiert mehrere gespeicherte Notizen. Liest sie nur und ändert nichts an ihnen.</summary>
public static class NoteExport
{
    /// <summary>Eine gemeinsame PDF: entweder vollständig oder gar nicht.</summary>
    /// <param name="withPaper">false: ohne Papiermuster. Gilt für die PDF, nicht für die Notizen.</param>
    public static ExportResult Together(NoteStore store, IReadOnlyList<NoteSummary> notes, string path, bool overwrite, CancellationToken stop, bool withPaper = true)
    {
        var loaded = new List<Note>();
        foreach (var summary in notes)
        {
            if (stop.IsCancellationRequested) return new([], [], true);
            try { loaded.Add(LoadForExport(store, summary.Id)); }
            catch (Exception e) { return new([], [Failure(summary, e)], false); }
        }
        try
        {
            EnsureOutside(store, path);
            var pdf = PdfExporter.Build(store, loaded, stop, withPaper);
            stop.ThrowIfCancellationRequested();
            ExportFile.Write(path, pdf, overwrite);
            return new([path], [], false);
        }
        catch (OperationCanceledException) { return new([], [], true); }
        catch (Exception e) { return new([], [new(Path.GetFileName(path), Message(e))], false); }
    }

    /// <summary>Je Notiz eine PDF. Ein Fehler bei einer Notiz hält die anderen nicht auf.</summary>
    public static ExportResult Separately(NoteStore store, IReadOnlyList<ExportTarget> targets, Action<int> starting, CancellationToken stop, bool withPaper = true)
    {
        var created = new List<string>();
        var failed = new List<ExportFailure>();
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            starting(i);
            try
            {
                stop.ThrowIfCancellationRequested();
                EnsureOutside(store, target.Path);
                var pdf = PdfExporter.Build(store, [LoadForExport(store, target.Note.Id)], stop, withPaper);
                stop.ThrowIfCancellationRequested();
                ExportFile.Write(target.Path, pdf, target.Overwrite);
                created.Add(target.Path);
            }
            catch (OperationCanceledException) { return new(created, failed, true); }
            catch (Exception e) { failed.Add(Failure(target.Note, e)); }
        }
        return new(created, failed, false);
    }

    /// <summary>Plant die Dateien in einem Ordner. Ohne replaceExisting weichen sie vorhandenen Dateien aus.</summary>
    public static IReadOnlyList<ExportTarget> Plan(IReadOnlyList<NoteSummary> notes, string folder, bool replaceExisting)
    {
        bool Exists(string name) => Path.Exists(Path.Combine(folder, name));
        var names = ExportFile.UniqueNames(notes.Select(n => n.Title), name => !replaceExisting && Exists(name));
        return [.. notes.Zip(names, (note, name) => new ExportTarget(note, Path.Combine(folder, name), replaceExisting && Exists(name)))];
    }

    private static Note LoadForExport(NoteStore store, Guid id)
    {
        var note = store.Load(id);
        return note.Pages.Count > 0 ? note : throw new RandnotizException("Die Notiz hat keine Seiten.");
    }

    /// <summary>Im Notizordner könnte ein Export die Vorlage einer Notiz ersetzen.</summary>
    private static void EnsureOutside(NoteStore store, string path)
    {
        var root = Path.GetFullPath(store.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new RandnotizException("In den Notizordner von Randnotiz kann nicht exportiert werden. Bitte einen anderen Ordner wählen.");
    }

    private static ExportFailure Failure(NoteSummary note, Exception e) => new(note.Title, Message(e));

    private static string Message(Exception e) => e is RandnotizException ? e.Message : "Die Notiz konnte nicht als PDF erstellt werden.";
}

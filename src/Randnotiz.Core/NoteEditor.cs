using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Bearbeitet eine geöffnete Notiz und führt die Undo-Liste. Undo betrifft nur Striche.</summary>
public sealed class NoteEditor(Note note)
{
    private const int MaxUndo = 300;
    private readonly LinkedList<(Guid PageId, ImmutableArray<InkStroke> Before)> _undo = new();
    private (NotePage Page, ImmutableArray<InkStroke> Before)? _erase;

    public Note Note { get; } = note;
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Wird bei jeder Änderung ausgelöst; null heißt: nur Metadaten/Seitenliste.</summary>
    public event Action<NotePage?>? Changed;

    public void AddStroke(NotePage page, InkStroke stroke)
    {
        if (stroke.Points.IsDefaultOrEmpty) return;
        EndErase();
        PushUndo(page, page.Strokes);
        page.Strokes = page.Strokes.Add(stroke);
        Touch(page);
    }

    public void BeginErase(NotePage page)
    {
        EndErase();
        _erase = (page, page.Strokes);
    }

    /// <summary>Radiert entlang a→b. Liefert true, wenn sich etwas geändert hat.</summary>
    public bool Erase(InkPoint a, InkPoint b, float radius)
    {
        if (_erase is not { } session) return false;
        var builder = ImmutableArray.CreateBuilder<InkStroke>();
        var changed = false;
        foreach (var stroke in session.Page.Strokes)
        {
            var rest = StrokeEraser.Erase(stroke, a, b, radius);
            if (rest is null) builder.Add(stroke);
            else { changed = true; builder.AddRange(rest); }
        }
        if (!changed) return false;
        session.Page.Strokes = builder.ToImmutable();
        Touch(session.Page);
        return true;
    }

    /// <summary>Beendet eine Radierbewegung. Die ganze Bewegung ist ein Undo-Schritt.</summary>
    public void EndErase()
    {
        if (_erase is not { } session) return;
        _erase = null;
        if (session.Page.Strokes != session.Before) PushUndo(session.Page, session.Before);
    }

    /// <summary>Macht den letzten Schritt rückgängig und liefert die betroffene Seite.</summary>
    public NotePage? Undo()
    {
        EndErase();
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        var page = Note.Pages.First(p => p.Id == last.Value.PageId);
        page.Strokes = last.Value.Before;
        Touch(page);
        return page;
    }

    public void InsertPages(int index, IReadOnlyList<NotePage> pages)
    {
        Note.Pages.InsertRange(index, pages);
        foreach (var page in pages) Changed?.Invoke(page);
        Touch(null);
    }

    public void Rename(string title)
    {
        title = title.Trim();
        if (title.Length == 0 || title == Note.Title) return;
        Note.Title = title;
        Touch(null);
    }

    private void PushUndo(NotePage page, ImmutableArray<InkStroke> before)
    {
        _undo.AddLast((page.Id, before));
        if (_undo.Count > MaxUndo) _undo.RemoveFirst();
    }

    private void Touch(NotePage? page)
    {
        Note.Modified = DateTimeOffset.Now;
        Changed?.Invoke(page);
    }
}

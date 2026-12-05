using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Bearbeitet eine geöffnete Notiz und führt die Undo-Liste. Undo betrifft Striche und Objekte.
/// Jeder Schritt merkt sich Striche und Objekte einer Seite davor; Radieren, Verschieben und Einfügen sind je ein Schritt.</summary>
public sealed class NoteEditor(Note note)
{
    private const int MaxUndo = 300;

    /// <summary>Zustand einer Seite vor einer Änderung.</summary>
    private sealed record UndoStep(Guid PageId, ImmutableArray<InkStroke> Strokes, ImmutableArray<PageObject> Objects);

    private readonly LinkedList<UndoStep> _undo = new();
    private (NotePage Page, ImmutableArray<InkStroke> Before)? _erase;
    private MoveSession? _move;

    /// <summary>Laufendes Verschieben ausgewählter Striche: Zustand vorher, gewählte Ids, sichtbare Ausdehnung vorher.</summary>
    private sealed record MoveSession(NotePage Page, ImmutableArray<InkStroke> Before, IReadOnlySet<Guid> Ids, ObjectBounds Bounds);

    public Note Note { get; } = note;
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Wird bei jeder Änderung ausgelöst; null heißt: nur Metadaten/Seitenliste.</summary>
    public event Action<NotePage?>? Changed;

    public void AddStroke(NotePage page, InkStroke stroke)
    {
        if (stroke.Points.IsDefaultOrEmpty) return;
        AddStrokes(page, [stroke]);
    }

    /// <summary>Fügt Striche oben auf der Seite an, etwa eingefügte Kopien. Alle zusammen sind ein Undo-Schritt.</summary>
    public void AddStrokes(NotePage page, IReadOnlyList<InkStroke> strokes)
    {
        if (strokes.Count == 0) return;
        EndGestures();
        PushUndo(page);
        page.Strokes = page.Strokes.AddRange(strokes);
        Touch(page);
    }

    /// <summary>Beginnt das Verschieben der Striche mit diesen Ids. Die ganze Bewegung bis EndMove ist ein Undo-Schritt.</summary>
    public void BeginMove(NotePage page, IReadOnlyCollection<Guid> strokeIds)
    {
        EndGestures();
        var ids = strokeIds.ToHashSet();
        if (InkSelection.Bounds(page.Strokes.Where(s => ids.Contains(s.Id))) is not { } bounds) return;
        _move = new MoveSession(page, page.Strokes, ids, bounds);
    }

    /// <summary>Verschiebt die gewählten Striche um dx, dy gegenüber ihrer Lage bei BeginMove, aber nie über den Blattrand hinaus.
    /// Gerechnet wird immer von der Ausgangslage aus; so bleibt beim Zurückziehen nichts an Rundung hängen.
    /// Liefert die tatsächlich angewandte Verschiebung.</summary>
    public (double Dx, double Dy) Move(double dx, double dy)
    {
        if (_move is not { } session) return (0, 0);
        (dx, dy) = InkSelection.KeepOnPage(session.Bounds, dx, dy, session.Page.Width, session.Page.Height);
        var moved = dx == 0 && dy == 0
            ? session.Before
            : [.. session.Before.Select(s => session.Ids.Contains(s.Id) ? InkSelection.Moved(s, dx, dy) : s)];
        if (moved != session.Page.Strokes)
        {
            session.Page.Strokes = moved;
            Touch(session.Page);
        }
        return (dx, dy);
    }

    /// <summary>Beendet das Verschieben. Hat es etwas bewegt, ist das ein Undo-Schritt.</summary>
    public void EndMove()
    {
        if (_move is not { } session) return;
        _move = null;
        if (session.Page.Strokes != session.Before) PushUndo(new UndoStep(session.Page.Id, session.Before, session.Page.Objects));
    }

    private void EndGestures()
    {
        EndErase();
        EndMove();
    }

    public void BeginErase(NotePage page)
    {
        EndGestures();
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
        if (session.Page.Strokes != session.Before) PushUndo(new UndoStep(session.Page.Id, session.Before, session.Page.Objects));
    }

    /// <summary>Platziert Objekte über den vorhandenen. Alle zusammen sind ein Undo-Schritt.</summary>
    public void AddObjects(NotePage page, IReadOnlyList<PageObject> objects)
    {
        if (objects.Count > 0) ChangeObjects(page, page.Objects.AddRange(objects));
    }

    /// <summary>Verschiebt oder skaliert genau ein Objekt.</summary>
    public void SetObjectBounds(NotePage page, Guid objectId, ObjectBounds bounds)
    {
        if (FindObject(page, objectId) is not { } existing || existing.Bounds == bounds) return;
        ChangeObjects(page, page.Objects.Replace(existing, existing with { Bounds = bounds }));
    }

    public void RemoveObject(NotePage page, Guid objectId)
    {
        if (FindObject(page, objectId) is { } existing) ChangeObjects(page, page.Objects.Remove(existing));
    }

    private static PageObject? FindObject(NotePage page, Guid objectId) => page.Objects.FirstOrDefault(o => o.Id == objectId);

    private void ChangeObjects(NotePage page, ImmutableArray<PageObject> objects)
    {
        EndGestures();
        PushUndo(page);
        page.Objects = objects;
        Touch(page);
    }

    /// <summary>Macht den letzten Schritt rückgängig und liefert die betroffene Seite.</summary>
    public NotePage? Undo()
    {
        EndGestures();
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        var page = Note.Pages.First(p => p.Id == last.Value.PageId);
        page.Strokes = last.Value.Strokes;
        page.Objects = last.Value.Objects;
        Touch(page);
        return page;
    }

    /// <summary>Ändert das Papiermuster einer Seite. Striche und Objekte bleiben unverändert.
    /// Kein Undo-Schritt: das Muster lässt sich genauso schnell zurückstellen, und Rückgängig betrifft weiter nur Geschriebenes.</summary>
    public void SetPaper(NotePage page, PaperPattern paper)
    {
        if (page.Paper == paper || page.Background is not null) return;
        EndGestures();
        page.Paper = paper;
        Touch(page);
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

    private void PushUndo(NotePage page) => PushUndo(new UndoStep(page.Id, page.Strokes, page.Objects));

    private void PushUndo(UndoStep step)
    {
        _undo.AddLast(step);
        if (_undo.Count > MaxUndo) _undo.RemoveFirst();
    }

    private void Touch(NotePage? page)
    {
        Note.Modified = DateTimeOffset.Now;
        Changed?.Invoke(page);
    }
}

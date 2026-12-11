using System.Collections.Immutable;

namespace Randnotiz.Core;

/// <summary>Bearbeitet eine geöffnete Notiz und führt die Undo-Liste. Undo betrifft Striche, Objekte,
/// das Umsortieren und das Duplizieren von Seiten. Radieren, Verschieben, Einfügen und jeder Seitenknopf sind je ein Schritt.
/// Schritte merken sich Seiten über ihre Id, nie über die Position: Umsortieren ändert daran nichts.</summary>
public sealed class NoteEditor(Note note)
{
    private const int MaxUndo = 300;

    /// <summary>Ein Schritt der Undo-Liste. Undo stellt den Zustand davor her und liefert die Seite, die danach zu sehen sein soll.
    /// Die Liste wird nur von hinten abgebaut; jeder Schritt findet daher die Seiten vor, die es bei ihm gab.</summary>
    private abstract record UndoStep
    {
        public abstract NotePage Undo(Note note);

        /// <summary>Der Schritt, nachdem die Seite removed die Notiz verlassen hat (Papierkorb); null: Schritt entfällt.
        /// order: Seitenfolge, bevor sie entfernt wurde.</summary>
        public abstract UndoStep? WithoutPage(Guid removed, IReadOnlyList<Guid> order);
    }

    /// <summary>Striche und Objekte einer Seite vor einer Änderung.</summary>
    private sealed record ContentStep(Guid PageId, ImmutableArray<InkStroke> Strokes, ImmutableArray<PageObject> Objects) : UndoStep
    {
        public override NotePage Undo(Note note)
        {
            var page = PageById(note, PageId);
            page.Strokes = Strokes;
            page.Objects = Objects;
            return page;
        }

        public override UndoStep? WithoutPage(Guid removed, IReadOnlyList<Guid> order) => PageId == removed ? null : this;
    }

    /// <summary>Eine Seite wurde umsortiert. Vorher stand sie hinter PreviousPageId (null: ganz vorn).
    /// Zurück geht sie wieder hinter diese Seite, damit später eingefügte Seiten ihren Platz behalten.</summary>
    private sealed record MoveStep(Guid PageId, Guid? PreviousPageId) : UndoStep
    {
        public override NotePage Undo(Note note)
        {
            var page = PageById(note, PageId);
            note.Pages.Remove(page);
            var previous = PreviousPageId is { } id ? note.Pages.FindIndex(p => p.Id == id) : -1;
            note.Pages.Insert(previous + 1, page);
            return page;
        }

        /// <summary>Stand die Seite hinter der entfernten, gilt jetzt die nächste Seite davor, die noch da ist.</summary>
        public override UndoStep? WithoutPage(Guid removed, IReadOnlyList<Guid> order)
        {
            if (PageId == removed) return null;
            if (PreviousPageId != removed) return this;
            var earlier = order.TakeWhile(id => id != removed).Where(id => id != PageId).Select(id => (Guid?)id).LastOrDefault();
            return this with { PreviousPageId = earlier };
        }
    }

    /// <summary>Eine Seite wurde dupliziert. Zurück wird genau die Kopie entfernt, nie das Original oder eine andere Seite.</summary>
    private sealed record DuplicateStep(Guid OriginalId, Guid CopyId) : UndoStep
    {
        public override NotePage Undo(Note note)
        {
            note.Pages.Remove(PageById(note, CopyId));
            return PageById(note, OriginalId);
        }

        /// <summary>Ohne Original oder ohne Kopie entfällt der Schritt: Er würde sonst eine Seite ohne Papierkorb entfernen.</summary>
        public override UndoStep? WithoutPage(Guid removed, IReadOnlyList<Guid> order)
            => OriginalId == removed || CopyId == removed ? null : this;
    }

    private static NotePage PageById(Note note, Guid id) => note.Pages.First(p => p.Id == id);

    private readonly LinkedList<UndoStep> _undo = new();
    private (NotePage Page, ImmutableArray<InkStroke> Before)? _erase;
    private MoveSession? _move;

    /// <summary>Laufendes Verschieben ausgewählter Striche: Zustand vorher, gewählte Ids, sichtbare Ausdehnung vorher.</summary>
    private sealed record MoveSession(NotePage Page, ImmutableArray<InkStroke> Before, IReadOnlySet<Guid> Ids, ObjectBounds Bounds);

    public Note Note { get; } = note;
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Wird bei jeder Änderung ausgelöst; null heißt: nur Metadaten/Seitenliste.</summary>
    public event Action<NotePage?>? Changed;

    /// <summary>Reihenfolge oder Anzahl der Seiten hat sich geändert, auch durch Undo.</summary>
    public event Action? PagesChanged;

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

    /// <summary>Ersetzt einen Strich an seiner Stelle in der Reihenfolge durch einen anderen, als eigener Undo-Schritt.
    /// Für die Formerkennung (ab 0.17.0): Rückgängig bringt den freihändigen Strich zurück. Fehlt der Strich, geschieht nichts.</summary>
    public void ReplaceStroke(NotePage page, Guid strokeId, InkStroke replacement)
    {
        var index = -1;
        for (var i = 0; i < page.Strokes.Length && index < 0; i++)
            if (page.Strokes[i].Id == strokeId) index = i;
        if (index < 0) return;
        EndGestures();
        PushUndo(page);
        page.Strokes = page.Strokes.SetItem(index, replacement);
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
        if (session.Page.Strokes != session.Before) PushUndo(new ContentStep(session.Page.Id, session.Before, session.Page.Objects));
    }

    private void EndGestures()
    {
        EndErase();
        EndMove();
    }

    /// <summary>Bricht Radieren oder Verschieben ab, als hätte es nie begonnen: Die Striche sind wieder genau die von vorher,
    /// und es entsteht kein Undo-Schritt. Für den langen Druck, der im Whiteboard Mode das Werkzeugrad öffnet (ab 0.13.0).</summary>
    public void CancelGestures()
    {
        if (_erase is { } erase)
        {
            _erase = null;
            Restore(erase.Page, erase.Before);
        }
        if (_move is { } move)
        {
            _move = null;
            Restore(move.Page, move.Before);
        }
    }

    private void Restore(NotePage page, ImmutableArray<InkStroke> before)
    {
        if (page.Strokes == before) return;
        page.Strokes = before;
        Touch(page);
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
        if (session.Page.Strokes != session.Before) PushUndo(new ContentStep(session.Page.Id, session.Before, session.Page.Objects));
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

    /// <summary>Ersetzt genau ein Objekt durch seine geänderte Fassung (gleiche Id), etwa nach Drehen oder Zuschneiden.
    /// Ein Undo-Schritt; Striche und andere Objekte bleiben unberührt. Drehung und Ausschnitt gibt es nur für Bilder.</summary>
    public void ReplaceObject(NotePage page, PageObject changed)
    {
        if (changed.IsEdited && changed.Source.Kind != BackgroundKind.Image)
            throw new ArgumentException("Nur Bilder lassen sich drehen und zuschneiden.", nameof(changed));
        if (FindObject(page, changed.Id) is not { } existing || existing == changed) return;
        if (existing.Source != changed.Source) throw new ArgumentException("Das Objekt zeigt eine andere Vorlage.", nameof(changed));
        ChangeObjects(page, page.Objects.Replace(existing, changed));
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
        var page = last.Value.Undo(Note);
        if (last.Value is ContentStep) Touch(page);
        else PagesTouched();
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
        PagesTouched();
    }

    /// <summary>Stellt eine Seite an die Position newIndex (0 = erste Seite; Werte außerhalb werden begrenzt).
    /// Ihr Inhalt reist mit, keine andere Seite ändert sich. Ein Undo-Schritt.
    /// Liefert false und ändert nichts, wenn die Seite schon dort steht, etwa „Hoch“ auf der ersten Seite.</summary>
    public bool MovePage(NotePage page, int newIndex)
    {
        EndGestures();
        var oldIndex = Note.Pages.IndexOf(page);
        if (oldIndex < 0) throw new ArgumentException("Die Seite gehört nicht zu dieser Notiz.", nameof(page));
        newIndex = Math.Clamp(newIndex, 0, Note.Pages.Count - 1);
        if (newIndex == oldIndex) return false;
        var previous = oldIndex > 0 ? Note.Pages[oldIndex - 1].Id : (Guid?)null;
        Note.Pages.RemoveAt(oldIndex);
        Note.Pages.Insert(newIndex, page);
        PushUndo(new MoveStep(page.Id, previous));
        PagesTouched();
        return true;
    }

    /// <summary>Legt direkt hinter der Seite eine vollständige, unabhängige Kopie an und liefert sie. Ein Undo-Schritt.</summary>
    public NotePage DuplicatePage(NotePage page)
    {
        EndGestures();
        var index = Note.Pages.IndexOf(page);
        if (index < 0) throw new ArgumentException("Die Seite gehört nicht zu dieser Notiz.", nameof(page));
        var copy = page.Duplicate();
        Note.Pages.Insert(index + 1, copy);
        PushUndo(new DuplicateStep(page.Id, copy.Id));
        Changed?.Invoke(copy); // die Kopie braucht eine eigene Strichdatei
        PagesTouched();
        return copy;
    }

    /// <summary>Die Seite liegt jetzt im Papierkorb (Trash.TrashPage) und verlässt die geöffnete Notiz; bei der letzten Seite
    /// tritt replacement an ihre Stelle. Kein Undo-Schritt: Zurück geht es über den Papierkorb.
    /// Rückgängig-Schritte dieser Seite entfallen, damit Rückgängig sie weder bearbeitet noch zurückholt; alle übrigen bleiben.</summary>
    public void RemoveTrashedPage(NotePage page, NotePage? replacement)
    {
        EndGestures();
        var index = Note.Pages.IndexOf(page);
        if (index < 0) throw new ArgumentException("Die Seite gehört nicht zu dieser Notiz.", nameof(page));
        var order = Note.Pages.Select(p => p.Id).ToList();
        Note.Pages.RemoveAt(index);
        if (replacement is not null) Note.Pages.Insert(index, replacement);
        for (var node = _undo.First; node is not null;)
        {
            var next = node.Next;
            if (node.Value.WithoutPage(page.Id, order) is { } kept) node.Value = kept;
            else _undo.Remove(node);
            node = next;
        }
        if (replacement is not null) Changed?.Invoke(replacement);
        PagesTouched();
    }

    public void Rename(string title)
    {
        title = title.Trim();
        if (title.Length == 0 || title == Note.Title) return;
        Note.Title = title;
        Touch(null);
    }

    private void PushUndo(NotePage page) => PushUndo(new ContentStep(page.Id, page.Strokes, page.Objects));

    private void PushUndo(UndoStep step)
    {
        _undo.AddLast(step);
        if (_undo.Count > MaxUndo) _undo.RemoveFirst();
    }

    /// <summary>Die Seitenliste hat sich geändert: note.json speichern und die Anzeige neu aufbauen.</summary>
    private void PagesTouched()
    {
        Touch(null);
        PagesChanged?.Invoke();
    }

    private void Touch(NotePage? page)
    {
        Note.Modified = DateTimeOffset.Now;
        Changed?.Invoke(page);
    }
}

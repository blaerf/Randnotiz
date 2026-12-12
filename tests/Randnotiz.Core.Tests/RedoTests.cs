using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>„Wiederholen“ (ab 0.20.0): holt zurückgenommene Schritte in umgekehrter Reihenfolge wieder.</summary>
public class RedoTests
{
    private static NoteEditor New(int pages = 3)
    {
        var note = new Note();
        for (var i = 0; i < pages; i++) note.Pages.Add(new NotePage());
        return new NoteEditor(note);
    }

    [Fact]
    public void Redo_brings_back_strokes_in_order_across_pages()
    {
        var ed = New();
        var (p1, p2) = (ed.Note.Pages[0], ed.Note.Pages[1]);
        var a = Line(0, 0, 10, 10);
        var b = Line(0, 0, 20, 20);
        ed.AddStroke(p1, a);
        ed.AddStroke(p2, b);
        Assert.False(ed.CanRedo);

        ed.Undo();
        ed.Undo();
        Assert.True(ed.CanRedo);
        Assert.Empty(p1.Strokes);

        Assert.Same(p1, ed.Redo());
        Assert.Same(a, Assert.Single(p1.Strokes));
        Assert.Empty(p2.Strokes);
        Assert.Same(p2, ed.Redo());
        Assert.Same(b, Assert.Single(p2.Strokes));
        Assert.False(ed.CanRedo);
        Assert.Null(ed.Redo());

        // Und wieder zurück: Rückgängig arbeitet mit den wiederholten Schritten wie vorher
        Assert.Same(p2, ed.Undo());
        Assert.Empty(p2.Strokes);
    }

    [Fact]
    public void Redo_after_erasing_erases_again()
    {
        var ed = New();
        var p = ed.Note.Pages[0];
        ed.AddStroke(p, Line(0, 50, 200, 50, 2));
        ed.BeginErase(p);
        ed.Erase(new(100, 0, 0), new(100, 100, 0), 10);
        ed.EndErase();
        var erased = p.Strokes;
        ed.Undo();
        Assert.Single(p.Strokes);
        ed.Redo();
        Assert.Equal(erased, p.Strokes);
    }

    [Fact]
    public void Any_new_change_clears_redo()
    {
        var ed = New();
        var p = ed.Note.Pages[0];
        ed.AddStroke(p, Line(0, 0, 10, 10));
        ed.Undo();
        Assert.True(ed.CanRedo);
        ed.AddStroke(p, Line(5, 5, 50, 50));
        Assert.False(ed.CanRedo);
        Assert.Null(ed.Redo());
        Assert.Single(p.Strokes);
    }

    [Fact]
    public void Paper_change_keeps_redo()
    {
        var ed = New();
        var p = ed.Note.Pages[0];
        ed.AddStroke(p, Line(0, 0, 10, 10));
        ed.Undo();
        ed.SetPaper(p, p.Paper with { Kind = PaperKind.Lined });
        Assert.True(ed.CanRedo);
    }

    [Fact]
    public void Redo_moves_a_page_again()
    {
        var ed = New(4);
        var pages = ed.Note.Pages.ToList();
        Assert.True(ed.MovePage(pages[3], 0));
        ed.Undo();
        Assert.Equal(pages, ed.Note.Pages);
        Assert.Same(pages[3], ed.Redo());
        Assert.Equal([pages[3], pages[0], pages[1], pages[2]], ed.Note.Pages);
        ed.Undo();
        Assert.Equal(pages, ed.Note.Pages);
    }

    [Fact]
    public void Redo_brings_back_the_same_copy_behind_its_original()
    {
        var ed = New();
        var original = ed.Note.Pages[1];
        ed.AddStroke(original, Line(0, 0, 10, 10));
        var copy = ed.DuplicatePage(original);
        ed.Undo();
        Assert.DoesNotContain(copy, ed.Note.Pages);

        var changed = new List<NotePage?>();
        var pagesChanged = 0;
        ed.Changed += changed.Add;
        ed.PagesChanged += () => pagesChanged++;
        Assert.Same(copy, ed.Redo());
        Assert.Equal(2, ed.Note.Pages.IndexOf(copy));
        Assert.Contains(copy, changed);  // die Kopie bekommt wieder ihre Strichdatei
        Assert.Equal(1, pagesChanged);

        ed.Undo();
        Assert.DoesNotContain(copy, ed.Note.Pages);
        Assert.Equal(3, ed.Note.Pages.Count);
    }

    [Fact]
    public void Trashed_page_takes_its_redo_steps_along()
    {
        var ed = New();
        var (p1, p2) = (ed.Note.Pages[0], ed.Note.Pages[1]);
        ed.AddStroke(p1, Line(0, 0, 10, 10));
        ed.AddStroke(p2, Line(0, 0, 10, 10));
        ed.Undo();
        ed.Undo();
        ed.RemoveTrashedPage(p2, null);
        Assert.Same(p1, ed.Redo());
        Assert.False(ed.CanRedo);  // der Schritt auf der Seite im Papierkorb ist weg
        Assert.Empty(p2.Strokes);
    }

    [Fact]
    public void Redo_of_a_copy_is_dropped_when_its_original_goes_to_the_trash()
    {
        var ed = New();
        var original = ed.Note.Pages[0];
        ed.DuplicatePage(original);
        ed.Undo();
        ed.RemoveTrashedPage(original, null);
        Assert.False(ed.CanRedo);
    }
}

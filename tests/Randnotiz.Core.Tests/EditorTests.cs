using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class EditorTests
{
    private static (NoteEditor, NotePage) New()
    {
        var note = new Note { Pages = { new NotePage(), new NotePage() } };
        return (new NoteEditor(note), note.Pages[0]);
    }

    [Fact]
    public void Undo_removes_strokes_in_reverse_order_across_pages()
    {
        var (ed, p) = New();
        var p2 = ed.Note.Pages[1];
        ed.AddStroke(p, Line(0, 0, 10, 10));
        ed.AddStroke(p2, Line(0, 0, 10, 10));
        Assert.Same(p2, ed.Undo());
        Assert.Empty(p2.Strokes);
        Assert.Single(p.Strokes);
        Assert.Same(p, ed.Undo());
        Assert.Empty(p.Strokes);
        Assert.Null(ed.Undo());
    }

    [Fact]
    public void Erasing_the_middle_leaves_two_parts_and_is_one_undo_step()
    {
        var (ed, p) = New();
        var line = Line(0, 50, 200, 50, 2);
        ed.AddStroke(p, line);
        ed.BeginErase(p);
        Assert.True(ed.Erase(new(100, 0, 0), new(100, 40, 0), 10) | ed.Erase(new(100, 40, 0), new(100, 100, 0), 10));
        ed.EndErase();
        Assert.Equal(2, p.Strokes.Length);
        Assert.InRange(p.Strokes[0].Points[^1].X, 85, 91);
        Assert.InRange(p.Strokes[1].Points[0].X, 109, 115);
        ed.Undo();
        Assert.Same(line, Assert.Single(p.Strokes));
    }

    [Fact]
    public void Eraser_between_sparse_points_hits_and_misses_correctly()
    {
        var s = InkStroke.Create(0xFF000000, 2, [new(0, 0, .5f), new(1000, 0, .5f)]);
        Assert.Equal(2, StrokeEraser.Erase(s, new(500, 0, 0), new(500, 0, 0), 5)!.Count);
        Assert.Null(StrokeEraser.Erase(s, new(500, 30, 0), new(500, 30, 0), 5));
        Assert.Empty(StrokeEraser.Erase(s, new(0, 0, 0), new(1000, 0, 0), 5)!);
    }

    [Fact]
    public void Erase_without_hit_adds_no_undo_step()
    {
        var (ed, p) = New();
        ed.BeginErase(p);
        Assert.False(ed.Erase(new(0, 0, 0), new(5, 5, 0), 10));
        ed.EndErase();
        Assert.False(ed.CanUndo);
    }

    [Fact]
    public void Pressure_changes_outline_width()
    {
        static double Height(float pressure) => StrokeOutline.Polygons(Line(0, 0, 100, 0, 10, pressure: pressure)).SelectMany(x => x).Max(q => q.Y);
        Assert.True(Height(1f) > 2 * Height(0.2f));
    }
}

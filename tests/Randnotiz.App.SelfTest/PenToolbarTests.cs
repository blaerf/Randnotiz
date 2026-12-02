using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Randnotiz.App;
using Randnotiz.Core;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Nach einem Strich mit dem Stift muss schon der erste Tipp auf die Werkzeugleiste wirken (Fehler bis 0.2.0).</summary>
internal static class PenToolbarTests
{
    /// <summary>Auf diesen Wegen erfährt WPF beim Zeichnen von einem gedrückten Stift.</summary>
    private enum PressSignal { None, MouseMessage, DragGesture, Both }

    public static async Task Run(string dir)
    {
        foreach (var signal in Enum.GetValues<PressSignal>())
            foreach (var leaveRange in new[] { false, true })
                await DrawThenTap(Path.Combine(dir, $"pen-{signal}-{leaveRange}"), signal, leaveRange);
        await StrokeEndingOnButton(Path.Combine(dir, "pen-on-button"));
        await InterruptedStrokeThenTap(Path.Combine(dir, "pen-interrupted"));
    }

    private static async Task DrawThenTap(string root, PressSignal signal, bool leaveRange)
    {
        var name = $"Stift ({signal}, {(leaveRange ? "entfernt" : "schwebt")}): ";
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        var id = editor.Note.Id;
        using (var pen = new FakePen(win))
        {
            Draw(pen, surface, 150, signal);
            if (leaveRange) pen.LeaveRange();
            Check(Page(editor).Strokes.Length == 1, name + "Strich gezeichnet");
            Check(Mouse.Captured is null && Stylus.Captured is null, name + "Fläche hält die Eingabe nicht fest");
            await Task.Delay(300); // Pause wie beim echten Bedienen

            pen.Tap(Find<RadioButton>(editor, "EraserTool"));
            Check(surface.Tool == InkTool.Eraser, name + "ein Tipp wählt den Radierer");

            // Auch nach einem Wisch mit dem Radierer, der hier nichts trifft
            Draw(pen, surface, 500, signal);
            if (leaveRange) pen.LeaveRange();
            pen.Tap(Find<RadioButton>(editor, "PenTool"));
            Check(surface.Tool == InkTool.Pen, name + "ein Tipp wählt den Stift");

            Draw(pen, surface, 300, signal);
            if (leaveRange) pen.LeaveRange();
            pen.Tap(Find<Button>(editor, "UndoButton"));
            Check(Page(editor).Strokes.Length == 1, name + "ein Tipp macht rückgängig");

            Draw(pen, surface, 400, signal);
            if (leaveRange) pen.LeaveRange();
            pen.Tap(Find<Button>(editor, "BackButton"));
            await WaitFor(() => win.Library is not null);
            Check(true, name + "ein Tipp führt zur Übersicht");
        }
        win.OpenNote(id);
        Check(win.Editor!.Note.Pages[0].Strokes.Length == 2, name + "letzter Strich ist nach dem Öffnen da");
        await win.CloseEditorAsync();
        win.Close();
    }

    /// <summary>Wer beim Zeichnen über die Leiste rutscht und dort abhebt, darf nichts auslösen.</summary>
    private static async Task StrokeEndingOnButton(string root)
    {
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        var eraser = Find<RadioButton>(editor, "EraserTool");
        using (var pen = new FakePen(win))
        {
            var start = pen.Position(surface, new Point(100, 150));
            var end = pen.Position(eraser, new Point(20, 20));
            pen.Down(start);
            pen.PressMessage(start);
            pen.Move(end);
            pen.Up(end);
            Check(Page(editor).Strokes.Length == 1, "Strich bis auf die Leiste gezeichnet");
            Check(surface.Tool == InkTool.Pen, "Abheben auf einem Knopf löst ihn nicht aus");
            pen.Tap(eraser);
            Check(surface.Tool == InkTool.Eraser, "ein Tipp auf denselben Knopf wirkt danach");
        }
        await win.CloseEditorAsync();
        win.Close();
    }

    /// <summary>Endet ein Strich vorzeitig, darf die Fläche die Eingabe danach nicht festhalten.</summary>
    private static async Task InterruptedStrokeThenTap(string root)
    {
        var (win, editor) = await OpenNewNote(root);
        var surface = Find<InkSurface>(editor, "Surface");
        using (var pen = new FakePen(win))
        {
            var start = pen.Position(surface, new Point(100, 150));
            pen.Down(start);
            pen.PressMessage(start);
            editor.FinishInput(); // wie Strg+Z während des Schreibens
            pen.Up(start);
            Check(Mouse.Captured is null && Stylus.Captured is null, "abgebrochener Strich gibt die Eingabe frei");
            pen.Tap(Find<RadioButton>(editor, "EraserTool"));
            Check(surface.Tool == InkTool.Eraser, "ein Tipp wirkt auch nach abgebrochenem Strich");
        }
        await win.CloseEditorAsync();
        win.Close();
    }

    private static void Draw(FakePen pen, InkSurface surface, double y, PressSignal signal)
    {
        var start = pen.Position(surface, new Point(100, y));
        pen.Hover(start);
        pen.Down(start);
        if (signal is PressSignal.MouseMessage or PressSignal.Both) pen.PressMessage(start);
        for (var x = 110; x <= 300; x += 10)
        {
            pen.Move(pen.Position(surface, new Point(x, y)));
            if (x == 130 && signal is (PressSignal.DragGesture or PressSignal.Both)) pen.DragGesture();
        }
        pen.Up(pen.Position(surface, new Point(300, y)));
    }

    private static async Task<(MainWindow, EditorView)> OpenNewNote(string root)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1400, Height = 900, Left = 0, Top = 0 };
        win.Show();
        win.CreateNote();
        await Settle();
        return (win, win.Editor!);
    }
}

using System.Windows;
using System.Windows.Controls;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Schließen einer beschrifteten PDF-Notiz in allen Speicherzuständen.</summary>
internal static class CloseTests
{
    public static async Task Run(string dir)
    {
        var root = Path.Combine(dir, "close-data");
        var pdf = Path.Combine(dir, "Skript.pdf");

        // Beenden, wenn bereits alles gespeichert ist (Fehler aus 0.1.0)
        var (win, ed, id) = await Open(root, pdf, null);
        foreach (var i in Enumerable.Range(0, ed.Note.Pages.Count)) { ed.ShowPage(i); Wave(Find<InkSurface>(ed, "Surface"), 100); }
        await WaitFor(() => Find<TextBlock>(ed, "Status").Text == "Gespeichert");
        await Exit(win);
        Check(Strokes(root, id) == 4, "Beenden nach Autosave: alle Seiten beschriftet");
        Check(win.TryFlush() == FlushResult.NothingOpen, "nach dem Beenden gilt nichts mehr als gespeichert");

        // Rückkehr zur Übersicht nach Autosave, danach Beenden aus der Übersicht
        (win, ed, _) = await Open(root, null, id);
        Check(await win.CloseEditorAsync() && win.Library is not null, "Übersicht ohne offene Änderungen");
        Check(win.TryFlush() == FlushResult.NothingOpen, "in der Übersicht gilt nichts als gespeichert");
        await Exit(win);

        // Strich direkt vor der Übersicht
        (win, ed, _) = await Open(root, null, id);
        Wave(Find<InkSurface>(ed, "Surface"), 250);
        Check(await win.CloseEditorAsync(), "Übersicht mit offener Änderung");
        Check(Strokes(root, id) == 5, "Strich vor der Übersicht gespeichert");
        await Exit(win);

        // Strich direkt vor dem Beenden, Stift noch aufgesetzt, und doppeltes Schließen
        (win, ed, _) = await Open(root, null, id);
        ed.ShowPage(3);
        var surface = Find<InkSurface>(ed, "Surface");
        Wave(surface, 150);
        surface.Begin(InkTool.Pen, [new(50, 50, .5f), new(90, 90, .7f)], default);
        win.Close();
        win.Close();
        await Exit(win);
        Check(Strokes(root, id) == 7, "auch der nicht abgesetzte Strich ist gespeichert");

        // Zurück-Knopf und Beenden gleichzeitig
        (win, ed, _) = await Open(root, null, id);
        Wave(Find<InkSurface>(ed, "Surface"), 320);
        var back = win.CloseEditorAsync();
        await Exit(win);
        await back;
        Check(Strokes(root, id) == 8, "Übersicht und Beenden gleichzeitig");

        // Speicherfehler: Meldung darf kein „gespeichert“ behaupten, danach klappt der zweite Versuch
        (win, ed, _) = await Open(root, null, id);
        var noteDir = Path.Combine(root, id.ToString("N"));
        var blocker = Directory.CreateDirectory(Path.Combine(noteDir, "note.json.tmp"));
        Wave(Find<InkSurface>(ed, "Surface"), 380);
        await WaitFor(() => Find<TextBlock>(ed, "Status").Text == "Nicht gespeichert!");
        Check(win.TryFlush() == FlushResult.Failed, "fehlgeschlagenes Speichern wird erkannt");
        Check(!App.ErrorText(FlushResult.Failed, "").Contains("wurde gespeichert") && !App.ErrorText(FlushResult.NothingOpen, "").Contains("wurde gespeichert"), "kein falsches „gespeichert“");
        blocker.Delete();
        Check(win.TryFlush() == FlushResult.Saved && App.ErrorText(FlushResult.Saved, "").Contains("wurde gespeichert"), "„gespeichert“ nur nach Erfolg");
        Check(Strokes(root, id) == 9, "nach Erfolg wirklich auf der Platte");
        await Exit(win);

        // Abmelden bei geöffneter Notiz
        (win, ed, _) = await Open(root, null, id);
        Wave(Find<InkSurface>(ed, "Surface"), 440);
        win.PrepareSessionEnd();
        win.Close();
        Check(!win.IsVisible && Strokes(root, id) == 10, "Abmelden speichert und schließt sofort");
    }

    private static async Task<(MainWindow, EditorView, Guid)> Open(string root, string? pdf, Guid? id)
    {
        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1200, Height = 900, Left = 0, Top = 0 };
        win.Show();
        if (id is { } g) win.OpenNote(g); else await win.ImportAsNoteAsync(pdf!);
        await Settle();
        return (win, win.Editor!, win.Editor!.Note.Id);
    }

    private static async Task Exit(MainWindow win)
    {
        var closed = false;
        win.Closed += (_, _) => closed = true;
        win.Close();
        await WaitFor(() => closed);
    }

    private static int Strokes(string root, Guid id) => new NoteStore(root).Load(id).Pages.Sum(p => p.Strokes.Length);
}

using System.Security.Cryptography;
using SkiaSharp;
using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

public class ExportTests
{
    private static readonly (int, int, int) Purple = (128, 0, 128);

    private static NoteSummary Summary(TempStore t, Guid id) => t.Store.List().Single(n => n.Id == id);

    /// <summary>Notiz mit einem Strich je Seite; die Seitenbreite macht jede Seite erkennbar.</summary>
    private static NoteSummary Plain(TempStore t, string title, params double[] widths)
    {
        var note = new Note { Title = title, Pages = [.. widths.Select(w => new NotePage { Width = w, Height = 400 })] };
        var editor = new NoteEditor(note);
        foreach (var page in note.Pages) editor.AddStroke(page, Line(10, 200, (float)page.Width - 10, 200));
        editor.Rename(title);
        t.Store.Save(note);
        return Summary(t, note.Id);
    }

    private static string Folder(TempStore t) => Directory.CreateDirectory(Path.Combine(t.Dir, "Ziel")).FullName;

    private static List<int> Widths(TempStore t, string pdf)
    {
        using var check = new TempStore();
        return [.. Importer.ImportAsNote(check.Store, pdf).Pages.Select(p => (int)Math.Round(p.Width))];
    }

    private static Dictionary<string, string> Files(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static ExportResult Separately(TempStore t, IReadOnlyList<ExportTarget> targets) => NoteExport.Separately(t.Store, targets, _ => { }, default);

    [Fact]
    public void Together_follows_the_given_note_order_and_keeps_page_order()
    {
        using var t = new TempStore();
        var a = Plain(t, "A", 300, 320, 340);
        var b = Plain(t, "B", 500, 520);
        var c = Plain(t, "C", 700);
        var path = Path.Combine(Folder(t), "x.pdf");
        Assert.Equal([path], NoteExport.Together(t.Store, [a, b, c], path, false, default).Created);
        Assert.Equal([300, 320, 340, 500, 520, 700], Widths(t, path));
        Assert.Equal([path], NoteExport.Together(t.Store, [c, a, b], path, true, default).Created);
        Assert.Equal([700, 300, 320, 340, 500, 520], Widths(t, path));
        Assert.Equal([path], Directory.GetFiles(Folder(t)));
    }

    [Fact]
    public void Separately_creates_one_file_per_note()
    {
        using var t = new TempStore();
        var targets = NoteExport.Plan([Plain(t, "A", 300, 320), Plain(t, "B", 500)], Folder(t), false);
        var result = Separately(t, targets);
        Assert.Equal(["A.pdf", "B.pdf"], result.Created.Select(Path.GetFileName));
        Assert.Equal([300, 320], Widths(t, result.Created[0]));
        Assert.Equal([500], Widths(t, result.Created[1]));
    }

    [Fact]
    public void Export_changes_neither_notes_nor_folders()
    {
        using var t = new TempStore();
        var rich = Importer.ImportAsNote(t.Store, t.Write("a.pdf", Pdf()));
        var folders = new FolderStore(t.Store);
        folders.MoveNote(rich.Id, folders.Create("Mathe", null).Id);
        var notes = new[] { Summary(t, rich.Id), Plain(t, "B", 500) };
        var before = Files(t.Store.Root);
        NoteExport.Together(t.Store, notes, Path.Combine(Folder(t), "x.pdf"), false, default);
        Separately(t, NoteExport.Plan(notes, Folder(t), false));
        Assert.Equal(before, Files(t.Store.Root));
    }

    /// <summary>Jede Seite der gemeinsamen PDF muss genauso aussehen wie im Einzelexport.</summary>
    [Fact]
    public void Together_looks_like_the_single_exports()
    {
        using var t = new TempStore();
        Guid Rich(string title)
        {
            var note = Importer.ImportAsNote(t.Store, t.Write(title + ".pdf", Pdf()));
            var editor = new NoteEditor(note);
            editor.Rename(title);
            editor.InsertPages(4, [new NotePage { Width = 900, Height = 500 }]);
            editor.InsertPages(5, Importer.Import(t.Store, note.Id, t.Write("f.jpg", Image(400, 300, SKEncodedImageFormat.Jpeg))));
            editor.InsertPages(6, Importer.Import(t.Store, note.Id, t.Write("f.png", Image(300, 400, SKEncodedImageFormat.Png))));
            foreach (var page in note.Pages)
            {
                editor.AddObjects(page, [PageObject.Create(note.Pages[0].Background!, new(20, 20, 60, 85)), PageObject.Create(note.Pages[5].Background!, new(90, 120, 80, 60))]);
                editor.AddStroke(page, InkStroke.Create(0xFF800080, 12, Enumerable.Range(0, 21).Select(i => new InkPoint(30 + i * 10, 220, i / 20f))));
            }
            t.Store.Save(note);
            return note.Id;
        }
        var notes = new[] { Summary(t, Rich("Eins")), Plain(t, "Zwei", 500), Summary(t, Rich("Drei")) };
        var together = Path.Combine(Folder(t), "alle.pdf");
        Assert.Empty(NoteExport.Together(t.Store, notes, together, false, default).Failed);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_TOGETHER") is { } keep) File.Copy(together, keep, true);
        var single = Separately(t, NoteExport.Plan(notes, Folder(t), false));

        using var check = new TempStore();
        var all = Importer.ImportAsNote(check.Store, together);
        using var renderer = new BackgroundRenderer(check.Store);
        var index = 0;
        foreach (var file in single.Created)
        {
            var note = Importer.ImportAsNote(check.Store, file);
            foreach (var page in note.Pages)
                Assert.Equal(renderer.Render(note.Id, page, 1)!.Bgra, renderer.Render(all.Id, all.Pages[index++], 1)!.Bgra);
        }
        Assert.Equal(15, index);
        // Druck: am Anfang dünn, am Ende dick (Zeile knapp neben der Strichmitte).
        var plainPage = all.Pages[4];
        var image = renderer.Render(all.Id, plainPage, 1)!;
        Assert.True(Near(Purple, At(image, 225 / 900.0, 226 / 500.0)));
        Assert.False(Near(Purple, At(image, 45 / 900.0, 226 / 500.0)));
    }

    /// <summary>Den Text liest danach ein zweites Programm aus der abgelegten Datei.</summary>
    [Fact]
    public void Text_from_pdf_sources_stays_text()
    {
        using var t = new TempStore();
        var notes = new[] { "Alpha", "Beta" }.Select(word => Summary(t, Importer.ImportAsNote(t.Store, t.Write(word + ".pdf", TextPdf(word))).Id)).ToList();
        var path = Path.Combine(Folder(t), "x.pdf");
        NoteExport.Together(t.Store, notes, path, false, default);
        Assert.Equal(2, Widths(t, path).Count);
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_KEEP_TEXT") is { } keep) File.Copy(path, keep, true);
    }

    [Theory]
    [InlineData("Mathe: Übung 1/2", "Mathe_ Übung 1_2")]
    [InlineData("a<b>c\"d\\e|f?g*h\ti", "a_b_c_d_e_f_g_h_i")]
    [InlineData("Ende...  ", "Ende")]
    [InlineData("   ", "Notiz")]
    [InlineData("...", "Notiz")]
    [InlineData("con", "_con")]
    [InlineData("NUL.alt", "_NUL.alt")]
    [InlineData("LPT¹", "_LPT¹")]
    [InlineData("Kapitel 1.5", "Kapitel 1.5")]
    [InlineData("../../x", ".._.._x")]
    public void Names_are_valid_on_windows(string title, string expected) => Assert.Equal(expected, ExportFile.NameFor(title));

    [Fact]
    public void Long_names_are_cut_without_splitting_a_character()
    {
        var name = ExportFile.NameFor("x" + string.Concat(Enumerable.Repeat("😀", 99)));
        Assert.Equal(99, name.Length);
        Assert.False(char.IsHighSurrogate(name[^1]));
        Assert.Equal("a�b", ExportFile.NameFor("a\uD800b"));
    }

    [Fact]
    public void Same_titles_get_different_names()
    {
        Assert.Equal(["A.pdf", "a (2).pdf", "A (2) (2).pdf", "A (3).pdf"], ExportFile.UniqueNames(["A", "a", "A (2)", "A"], _ => false));
        Assert.Equal(["A_.pdf", "A_ (2).pdf"], ExportFile.UniqueNames(["A?", "A*"], _ => false));
    }

    [Fact]
    public void Existing_files_are_kept_unless_replacing_was_agreed()
    {
        using var t = new TempStore();
        var folder = Folder(t);
        var existing = t.Write(Path.Combine("Ziel", "A.pdf"), [1, 2, 3]);
        NoteSummary[] notes = [Plain(t, "A", 300), Plain(t, "A", 500)];
        var result = Separately(t, NoteExport.Plan(notes, folder, false));
        Assert.Equal(["A (2).pdf", "A (3).pdf"], result.Created.Select(Path.GetFileName));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(existing));

        var plan = NoteExport.Plan(notes, folder, true);
        Assert.Equal([true, true], plan.Select(x => x.Overwrite));
        Assert.Equal(["A.pdf", "A (2).pdf"], Separately(t, plan).Created.Select(Path.GetFileName));
        Assert.Equal([300], Widths(t, existing));
    }

    [Fact]
    public void A_file_that_appears_later_is_not_replaced()
    {
        using var t = new TempStore();
        var plan = NoteExport.Plan([Plain(t, "A", 300)], Folder(t), true);
        var late = t.Write(Path.Combine("Ziel", "A.pdf"), [9]);
        var result = Separately(t, plan);
        Assert.Empty(result.Created);
        Assert.Contains("nicht ersetzt", Assert.Single(result.Failed).Message);
        Assert.Equal([9], File.ReadAllBytes(late));
        Assert.Single(Directory.GetFiles(Folder(t)));
    }

    [Fact]
    public void One_broken_note_stops_a_common_pdf_but_not_single_ones()
    {
        using var t = new TempStore();
        NoteSummary[] notes = [Plain(t, "A", 300), Plain(t, "B", 400), Plain(t, "C", 500)];
        Directory.Delete(Path.Combine(t.Store.Root, notes[1].Id.ToString("N"), "ink"), true);
        var path = t.Write("alt.pdf", [7]);
        var together = NoteExport.Together(t.Store, notes, path, true, default);
        Assert.Empty(together.Created);
        Assert.Equal("B", Assert.Single(together.Failed).Title);
        Assert.Equal([7], File.ReadAllBytes(path));
        var single = Separately(t, NoteExport.Plan(notes, Folder(t), false));
        Assert.Equal(["A.pdf", "C.pdf"], single.Created.Select(Path.GetFileName));
        Assert.Equal("B", Assert.Single(single.Failed).Title);
    }

    [Fact]
    public void Cancelling_reports_only_finished_files()
    {
        using var t = new TempStore();
        NoteSummary[] notes = [Plain(t, "A", 300), Plain(t, "B", 400)];
        using var stop = new CancellationTokenSource();
        var single = NoteExport.Separately(t.Store, NoteExport.Plan(notes, Folder(t), false), i => { if (i == 1) stop.Cancel(); }, stop.Token);
        Assert.True(single.Cancelled);
        Assert.Equal(["A.pdf"], single.Created.Select(Path.GetFileName));
        Assert.Equal(single.Created, Directory.GetFiles(Folder(t)));
        var together = NoteExport.Together(t.Store, notes, Path.Combine(Folder(t), "x.pdf"), false, stop.Token);
        Assert.True(together.Cancelled);
        Assert.Equal(single.Created, Directory.GetFiles(Folder(t)));
    }

    [Fact]
    public void Write_errors_leave_old_files_and_no_rubbish()
    {
        using var t = new TempStore();
        NoteSummary[] notes = [Plain(t, "A", 300)];
        var missing = Path.Combine(t.Dir, "weg", "x.pdf");
        Assert.Contains("nicht erreichbar", NoteExport.Together(t.Store, notes, missing, false, default).Failed[0].Message);

        // Ein Ordner mit dem Namen der Zieldatei lässt sich nicht ersetzen.
        var blocked = Path.Combine(Folder(t), "x.pdf");
        Directory.CreateDirectory(blocked);
        Assert.Single(NoteExport.Together(t.Store, notes, blocked, true, default).Failed);
        Assert.Empty(Directory.GetFiles(Folder(t), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Read_only_target_is_reported()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var t = new TempStore();
        var note = Plain(t, "A", 300);
        var folder = Folder(t);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Assert.Contains("darf nicht geschrieben werden", Separately(t, NoteExport.Plan([note], folder, false)).Failed[0].Message); }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>Für einen Lauf mit winzigem Datenträger: RANDNOTIZ_FULL zeigt auf dessen Ordner.</summary>
    [Fact]
    public void Full_disk_is_reported()
    {
        if (Environment.GetEnvironmentVariable("RANDNOTIZ_FULL") is not { } folder) return;
        using var t = new TempStore();
        var result = NoteExport.Together(t.Store, [Plain(t, "A", 300)], Path.Combine(folder, "x.pdf"), false, default);
        Assert.Contains("Speicherplatz", result.Failed[0].Message);
        Assert.DoesNotContain(Directory.GetFiles(folder), f => f.EndsWith(".tmp") || f.EndsWith(".pdf"));
    }

    [Fact]
    public void Note_folder_is_no_target()
    {
        using var t = new TempStore();
        var note = Plain(t, "A", 300);
        var before = Files(t.Store.Root);
        Assert.Contains("Notizordner", Separately(t, NoteExport.Plan([note], t.Store.Root, false)).Failed[0].Message);
        Assert.Equal(before, Files(t.Store.Root));
    }
}

using System.IO.Compression;

namespace Randnotiz.Core.Tests;

/// <summary>Whiteboard Mode (ab 0.11.0): Andocken, Lage auf dem Bildschirm und gemerkter Zustand der Leiste.</summary>
public class WhiteboardTests
{
    // Surface Pro 9 bei 200 %: 1440 × 960 DIP quer, 960 × 1440 hochkant. Die Leiste ist waagerecht etwa 435 × 68 DIP.
    private const double W = 1440, H = 960, BarW = 435, BarH = 68;

    // --- Andocken beim Ziehen ---

    [Theory]
    [InlineData(700, 30, BarDock.Top)]
    [InlineData(700, 930, BarDock.Bottom)]
    [InlineData(30, 480, BarDock.Left)]
    [InlineData(1410, 480, BarDock.Right)]
    [InlineData(700, 480, BarDock.None)]
    public void Docks_at_the_nearest_edge(double x, double y, BarDock expected)
        => Assert.Equal(expected, BarLayout.DockWhileDragging(x, y, W, H, BarDock.None));

    [Fact]
    public void Snaps_exactly_at_the_snap_distance_and_not_beyond()
    {
        Assert.Equal(BarDock.Top, BarLayout.DockWhileDragging(700, BarLayout.SnapDistance, W, H, BarDock.None));
        Assert.Equal(BarDock.None, BarLayout.DockWhileDragging(700, BarLayout.SnapDistance + 0.5, W, H, BarDock.None));
        Assert.Equal(BarDock.Right, BarLayout.DockWhileDragging(W - BarLayout.SnapDistance, 480, W, H, BarDock.None));
    }

    [Fact]
    public void In_a_corner_the_nearer_edge_wins_and_a_tie_prefers_top_then_bottom()
    {
        Assert.Equal(BarDock.Left, BarLayout.DockWhileDragging(10, 40, W, H, BarDock.None));
        Assert.Equal(BarDock.Top, BarLayout.DockWhileDragging(40, 10, W, H, BarDock.None));
        Assert.Equal(BarDock.Top, BarLayout.DockWhileDragging(20, 20, W, H, BarDock.None));
        Assert.Equal(BarDock.Top, BarLayout.DockWhileDragging(W - 20, 20, W, H, BarDock.None));
        Assert.Equal(BarDock.Bottom, BarLayout.DockWhileDragging(20, H - 20, W, H, BarDock.None));
        Assert.Equal(BarDock.Bottom, BarLayout.DockWhileDragging(W - 20, H - 20, W, H, BarDock.None));
    }

    [Fact]
    public void A_docked_bar_stays_until_the_pen_is_clearly_away_and_does_not_flicker_in_corners()
    {
        // Angedockt links, der Stift wandert in die Ecke oben links: bleibt links, auch wenn oben näher ist.
        Assert.Equal(BarDock.Left, BarLayout.DockWhileDragging(30, 10, W, H, BarDock.Left));
        // Zittern an der Grenze ändert nichts.
        foreach (var x in new[] { 63.0, 65, 70, 90, 96 })
            Assert.Equal(BarDock.Left, BarLayout.DockWhileDragging(x, 480, W, H, BarDock.Left));
        // Erst jenseits des Lösabstands ist die Leiste wieder frei.
        Assert.Equal(BarDock.None, BarLayout.DockWhileDragging(97, 480, W, H, BarDock.Left));
        // Und von dort aus braucht es wieder den kleineren Einrastabstand.
        Assert.Equal(BarDock.None, BarLayout.DockWhileDragging(90, 480, W, H, BarDock.None));
        Assert.Equal(BarDock.Left, BarLayout.DockWhileDragging(64, 480, W, H, BarDock.None));
    }

    [Fact]
    public void From_one_edge_the_bar_moves_to_another_after_leaving_the_first()
    {
        // Oben angedockt, Stift fährt nach unten an den Rand: Oben ist weit weg, unten nah.
        Assert.Equal(BarDock.Bottom, BarLayout.DockWhileDragging(700, H - 10, W, H, BarDock.Top));
        // Ecke oben rechts aus „oben“: bleibt oben, solange der Stift oben nah ist.
        Assert.Equal(BarDock.Top, BarLayout.DockWhileDragging(W - 5, 50, W, H, BarDock.Top));
        Assert.Equal(BarDock.Right, BarLayout.DockWhileDragging(W - 5, 200, W, H, BarDock.Top));
    }

    // --- Lage auf dem Bildschirm ---

    [Fact]
    public void Docked_bars_sit_at_their_edge_with_a_small_gap()
    {
        Assert.Equal((300, BarLayout.Gap), BarLayout.Place(BarDock.Top, 300, 500, BarW, BarH, W, H));
        Assert.Equal((300, H - BarH - BarLayout.Gap), BarLayout.Place(BarDock.Bottom, 300, 10, BarW, BarH, W, H));
        Assert.Equal((BarLayout.Gap, 200), BarLayout.Place(BarDock.Left, 900, 200, BarH, BarW, W, H));
        Assert.Equal((W - BarH - BarLayout.Gap, 200), BarLayout.Place(BarDock.Right, 0, 200, BarH, BarW, W, H));
    }

    [Theory]
    [InlineData(BarDock.None, -500, -500)]
    [InlineData(BarDock.None, 5000, 5000)]
    [InlineData(BarDock.Top, 5000, 0)]
    [InlineData(BarDock.Bottom, -5000, 0)]
    [InlineData(BarDock.Left, 0, 5000)]
    [InlineData(BarDock.Right, 0, -5000)]
    public void The_whole_bar_always_stays_on_screen(BarDock dock, double x, double y)
    {
        var vertical = BarLayout.IsVertical(dock);
        var (w, h) = vertical ? (BarH, BarW) : (BarW, BarH);
        foreach (var (sw, sh) in new[] { (W, H), (H, W), (1152.0, 768.0), (1920.0, 1280.0), (640.0, 560.0) })
        {
            var (left, top) = BarLayout.Place(dock, x, y, w, h, sw, sh);
            Assert.InRange(left, BarLayout.Gap, sw - w - BarLayout.Gap);
            Assert.InRange(top, BarLayout.Gap, sh - h - BarLayout.Gap);
        }
    }

    [Fact]
    public void After_rotating_the_screen_a_saved_position_is_pulled_back_on_screen()
    {
        // Quer rechts unten frei abgelegt, dann hochkant: Die Leiste rückt so weit nach links, wie nötig.
        var (left, top) = BarLayout.Place(BarDock.None, 1000, 800, BarW, BarH, H, W);
        Assert.Equal((H - BarW - BarLayout.Gap, 800), (left, top));
        // Rechts angedockt bleibt rechts, am neuen rechten Rand.
        Assert.Equal(H - BarH - BarLayout.Gap, BarLayout.Place(BarDock.Right, 1364, 300, BarH, BarW, H, W).X);
    }

    [Fact]
    public void A_screen_smaller_than_the_bar_centres_it_instead_of_throwing()
    {
        var (left, _) = BarLayout.Place(BarDock.Top, 0, 0, 500, BarH, 400, 300);
        Assert.Equal(0, left);
        Assert.Equal((BarLayout.Gap, BarLayout.Gap), BarLayout.Place(BarDock.None, double.NaN, double.NaN, BarW, BarH, W, H));
    }

    [Fact]
    public void Start_position_is_docked_on_top_in_the_middle()
    {
        Assert.Equal(new BarState(BarDock.Top, (W - BarW) / 2, BarLayout.Gap, false), BarLayout.Start(BarW, W));
    }

    // --- Gemerkter Zustand ---

    [Fact]
    public void State_is_kept_after_restart_and_missing_or_broken_files_mean_start_position()
    {
        using var t = new TempStore();
        var path = Path.Combine(t.Dir, "whiteboard.json");
        Assert.Null(new WhiteboardSettings(path).Bar);

        new WhiteboardSettings(path).Save(new BarState(BarDock.Right, 1364, 212.345, true));
        Assert.Equal(new BarState(BarDock.Right, 1364, 212.3, true), new WhiteboardSettings(path).Bar);

        File.WriteAllText(path, "{ kaputt");
        Assert.Null(new WhiteboardSettings(path).Bar);
        File.WriteAllText(path, """{"schema":2,"dock":"Left","x":1,"y":2,"collapsed":false}""");
        Assert.Null(new WhiteboardSettings(path).Bar);
        File.WriteAllText(path, """{"schema":1,"dock":"Mitte","x":1,"y":2,"collapsed":false}""");
        Assert.Null(new WhiteboardSettings(path).Bar);
        File.WriteAllText(path, """{"schema":1,"dock":"Left","x":1,"y":2,"collapsed":false}""");
        Assert.Equal(new BarState(BarDock.Left, 1, 2, false), new WhiteboardSettings(path).Bar);
    }

    [Fact]
    public void An_unwritable_settings_file_only_reports_an_error()
    {
        using var t = new TempStore();
        var path = Path.Combine(t.Dir, "whiteboard.json");
        Directory.CreateDirectory(path); // an der Stelle liegt ein Ordner
        var settings = new WhiteboardSettings(path);
        settings.Save(new BarState(BarDock.Top, 10, 8, false));
        Assert.NotNull(settings.SaveError);
        Assert.Equal(new BarState(BarDock.Top, 10, 8, false), settings.Bar);
    }

    [Fact]
    public void The_settings_file_is_not_part_of_a_backup_and_survives_a_restore()
    {
        using var t = new TempStore();
        var folders = new FolderStore(t.Store);
        var note = new Note { Title = "Tafel", Pages = { new NotePage() } };
        t.Store.Save(note);
        var path = Path.Combine(t.Store.Root, "whiteboard.json");
        new WhiteboardSettings(path).Save(new BarState(BarDock.Left, 8, 300, true));
        var before = File.ReadAllBytes(path);

        var backup = Path.Combine(t.Dir, "sicherung.zip");
        BackupWriter.Write(t.Store, folders, backup);
        using (var zip = ZipFile.OpenRead(backup))
            Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("whiteboard", StringComparison.OrdinalIgnoreCase));

        using (var session = RestoreSession.Open(t.Store, folders, backup))
            session.Apply(session.Conflicts.ToDictionary(c => c.Current.Id, _ => true));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(t.Store.List());
    }
}

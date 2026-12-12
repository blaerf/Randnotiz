using static Randnotiz.Core.Tests.TestFiles;

namespace Randnotiz.Core.Tests;

/// <summary>Werkzeugrad im Whiteboard Mode (ab 0.13.0): Aufbau, Platzierung am Bildschirmrand, langer Druck.</summary>
public class ToolWheelTests
{
    private const double W = 1440, H = 960; // Surface Pro 9 bei 200 % in DIP
    private const double R = WheelGeometry.Radius, M = WheelGeometry.Margin;

    private static WheelHit At(double angle, double radius)
    {
        var (x, y) = WheelGeometry.PointAt(angle, radius);
        return WheelGeometry.HitTest(x, y);
    }

    [Fact]
    public void Six_tool_segments_clockwise_from_top_left()
    {
        foreach (var tool in WheelGeometry.ToolOrder)
        {
            var mid = (WheelGeometry.ToolInner + WheelGeometry.ToolOuter) / 2;
            var expected = new WheelHit(WheelPart.Tool, (int)tool);
            Assert.Equal(expected, At(WheelGeometry.ToolAngle(tool), mid));
            // Auch nahe den Segmentgrenzen trifft man das richtige Segment.
            Assert.Equal(expected, At(WheelGeometry.ToolAngle(tool) - 28, mid));
            Assert.Equal(expected, At(WheelGeometry.ToolAngle(tool) + 28, mid));
        }
        Assert.Equal((int)WheelTool.Pen, At(330, 120).Index);
        Assert.Equal((int)WheelTool.Fountain, At(90, 120).Index);
        Assert.Equal((int)WheelTool.Eraser, At(270, 120).Index); // ab 0.13.2 links (kurzer Name)
        Assert.Equal((int)WheelTool.Lasso, At(210, 120).Index);  // ab 0.13.2 unten links
        Assert.Equal(6, WheelGeometry.ToolOrder.Distinct().Count());
    }

    [Fact]
    public void Eight_tool_segments_in_the_normal_view()
    {
        var order = WheelGeometry.EditorToolOrder;
        Assert.Equal(Enum.GetValues<WheelTool>().Order(), order.Order());
        var mid = (WheelGeometry.ToolInner + WheelGeometry.ToolOuter) / 2;
        foreach (var tool in order)
        {
            var angle = WheelGeometry.ToolAngle(tool, order);
            var expected = new WheelHit(WheelPart.Tool, (int)tool);
            foreach (var offset in new[] { 0, -21, 21 })
            {
                var (x, y) = WheelGeometry.PointAt(angle + offset, mid);
                Assert.Equal(expected, WheelGeometry.HitTest(x, y, order));
            }
        }
        Assert.Equal(337.5, WheelGeometry.ToolAngle(WheelTool.Pen, order));
        Assert.Equal(157.5, WheelGeometry.ToolAngle(WheelTool.Highlighter, order));
        Assert.Equal(202.5, WheelGeometry.ToolAngle(WheelTool.Lasso, order));
        Assert.Equal(292.5, WheelGeometry.ToolAngle(WheelTool.Hand, order));
        // Das Rad des Whiteboard Mode bleibt, wie es ist
        Assert.Equal(330, WheelGeometry.ToolAngle(WheelTool.Pen));
    }

    [Fact]
    public void Undo_and_redo_at_the_bottom_of_the_outer_ring()
    {
        Assert.Equal(WheelPart.Undo, At(WheelGeometry.UndoAngle, WheelGeometry.OuterMid).Part);
        Assert.Equal(WheelPart.Redo, At(WheelGeometry.RedoAngle, WheelGeometry.OuterMid).Part);
        // Nachbarn bleiben erreichbar: erste Farbe, letzte Stärke
        Assert.Equal(new WheelHit(WheelPart.Color, 0), At(WheelGeometry.ColorAngle(0), WheelGeometry.OuterMid));
        Assert.Equal(new WheelHit(WheelPart.Width, WheelGeometry.WidthCount - 1), At(WheelGeometry.WidthAngle(WheelGeometry.WidthCount - 1), WheelGeometry.OuterMid));
        // Mitte zwischen beiden: nichts, damit ein Tipp nicht das Falsche trifft
        Assert.Equal(WheelPart.Ring, At(180, WheelGeometry.OuterMid).Part);
        var pitch = 2 * Math.PI * WheelGeometry.OuterMid * (WheelGeometry.UndoAngle - WheelGeometry.RedoAngle) / 360;
        Assert.InRange(pitch, 2 * WheelGeometry.CloseHitRadius, 90);
    }

    [Fact]
    public void Wheel_instead_of_toolbar_is_off_at_first_and_remembered()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "werkzeuge.json");
            Assert.False(new ToolSettings(path).UseWheel);
            // Datei einer älteren Version ohne Eintrag: Leiste
            File.WriteAllText(path, """{"schema":1,"current":"Fountain","tools":{},"shapes":false}""");
            var tools = new ToolSettings(path);
            Assert.False(tools.UseWheel);
            tools.SetUseWheel(true);
            var reread = new ToolSettings(path);
            Assert.True(reread.UseWheel);
            Assert.False(reread.Shapes);                    // nichts anderes verändert
            Assert.Equal(InkKind.Fountain, reread.Current);
            reread.SetUseWheel(false);
            Assert.False(new ToolSettings(path).UseWheel);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Center_arc_colors_widths_and_close()
    {
        Assert.Equal(WheelPart.Center, WheelGeometry.HitTest(0, 0).Part);
        Assert.Equal(WheelPart.Center, At(123, WheelGeometry.CenterRadius - 1).Part);
        Assert.Equal(WheelPart.Arc, At(0, WheelGeometry.ArcTrack).Part);
        Assert.Equal(WheelPart.Arc, At(-149, WheelGeometry.ArcTrack).Part);
        Assert.Equal(WheelPart.Ring, At(180, WheelGeometry.ArcTrack).Part); // Lücke unten
        for (var i = 0; i < WheelGeometry.ColorCount; i++)
            Assert.Equal(new WheelHit(WheelPart.Color, i), At(WheelGeometry.ColorAngle(i), WheelGeometry.OuterMid));
        for (var i = 0; i < WheelGeometry.WidthCount; i++)
            Assert.Equal(new WheelHit(WheelPart.Width, i), At(WheelGeometry.WidthAngle(i), WheelGeometry.OuterMid));
        Assert.Equal(WheelPart.Close, At(0, WheelGeometry.OuterMid).Part);
        Assert.Equal(WheelPart.Ring, At(180, WheelGeometry.OuterMid).Part);
        Assert.Equal(WheelPart.Outside, At(45, R + 1).Part);
    }

    [Fact]
    public void Targets_are_big_enough_for_the_pen()
    {
        // Abstand benachbarter Ziele auf dem Außenring und Dicke der Ringe in DIP (9 mm ≈ 47 DIP auf dem Surface Pro 9 bei 200 %)
        var colorPitch = 2 * Math.PI * WheelGeometry.OuterMid * WheelGeometry.ColorStep / 360;
        var widthPitch = 2 * Math.PI * WheelGeometry.OuterMid * WheelGeometry.WidthStep / 360;
        Assert.InRange(colorPitch, 44, 50);
        Assert.InRange(widthPitch, 70, 80);
        Assert.InRange(R - WheelGeometry.OuterInner, 44, 50);
        Assert.InRange(WheelGeometry.ToolOuter - WheelGeometry.ToolInner, 60, 70);
        Assert.InRange(WheelGeometry.ArcOuter - WheelGeometry.CenterRadius, 28, 32);
        // Keine Farbe liegt im Treffbereich des X.
        var (cx, cy) = WheelGeometry.PointAt(WheelGeometry.CloseAngle, WheelGeometry.OuterMid);
        for (var i = 0; i < WheelGeometry.ColorCount; i++)
        {
            var (x, y) = WheelGeometry.PointAt(WheelGeometry.ColorAngle(i), WheelGeometry.OuterMid);
            Assert.True(Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) > WheelGeometry.CloseHitRadius + 20);
        }
    }

    [Theory]
    [InlineData(InkKind.Pen)]
    [InlineData(InkKind.Pencil)]
    [InlineData(InkKind.Fountain)]
    [InlineData(InkKind.Highlighter)]
    public void Arc_covers_the_whole_range_in_tenth_millimetres(InkKind kind)
    {
        var range = ToolSettings.Ranges[kind];
        Assert.Equal(range.MinWidthMm, WheelGeometry.WidthAtArc(kind, WheelGeometry.ArcStart));
        Assert.Equal(range.MaxWidthMm, WheelGeometry.WidthAtArc(kind, WheelGeometry.ArcEnd));
        // In der Lücke unten bleibt der Regler am näheren Ende.
        Assert.Equal(range.MinWidthMm, WheelGeometry.WidthAtArc(kind, 200));
        Assert.Equal(range.MaxWidthMm, WheelGeometry.WidthAtArc(kind, 170));
        for (var width = range.MinWidthMm; width <= range.MaxWidthMm; width = Math.Round(width + 0.1, 1))
            Assert.Equal(width, WheelGeometry.WidthAtArc(kind, WheelGeometry.ArcAngleForWidth(kind, width)));
        var steps = WheelGeometry.WidthSteps(kind);
        Assert.Equal(WheelGeometry.WidthCount, steps.Count);
        Assert.Contains(range.Default.WidthMm, steps);
        Assert.All(steps, s => Assert.InRange(s, range.MinWidthMm, range.MaxWidthMm));
        Assert.Equal(steps.Order(), steps);
    }

    [Fact]
    public void Wheel_stays_where_called_in_the_middle()
        => Assert.Equal(new WheelPlacement(700, 480, 1), WheelGeometry.Place(700, 480, W, H));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(W, 0)]
    [InlineData(0, H)]
    [InlineData(W, H)]
    [InlineData(W / 2, 3)]
    [InlineData(W / 2, H - 3)]
    [InlineData(3, H / 2)]
    [InlineData(W - 3, H / 2)]
    public void Near_edges_and_corners_the_whole_wheel_stays_on_screen(double x, double y)
    {
        foreach (var (w, h) in new[] { (W, H), (H, W), (1280.0, 800.0), (1920.0, 1280.0) })
        {
            var p = WheelGeometry.Place(x * w / W, y * h / H, w, h);
            Assert.Equal(1, p.Scale);
            Assert.InRange(p.CenterX - R, M - 1e-9, double.MaxValue);
            Assert.InRange(p.CenterY - R, M - 1e-9, double.MaxValue);
            Assert.InRange(p.CenterX + R, 0, w - M + 1e-9);
            Assert.InRange(p.CenterY + R, 0, h - M + 1e-9);
            // Nur so weit verschoben wie nötig: die Achse ohne Randnähe bleibt.
            if (x == W / 2) Assert.Equal(w / 2, p.CenterX);
            if (y == H / 2) Assert.Equal(h / 2, p.CenterY);
            var (left, top) = WheelGeometry.PlacePanel(p, 330, 230, w, h);
            Assert.InRange(left, M, w - M - 330);
            Assert.InRange(top, M, h - M - 230);
            Assert.True(left >= p.CenterX + R || left + 330 <= p.CenterX - R || top >= p.CenterY + R || top + 230 <= p.CenterY - R,
                $"Feld neben dem Rad ({left}, {top}) bei {w} × {h}");
        }
    }

    [Fact]
    public void On_a_tiny_screen_the_wheel_shrinks_to_fit()
    {
        var p = WheelGeometry.Place(10, 10, 300, 600);
        Assert.Equal((300 - 2 * M) / (2 * R), p.Scale, 6);
        Assert.Equal(150, p.CenterX, 6);
        Assert.InRange(p.CenterY - R * p.Scale, M - 1e-9, 600);
    }

    [Fact]
    public void Panel_goes_right_then_left()
    {
        Assert.Equal(700 + R + WheelGeometry.PanelGap, WheelGeometry.PlacePanel(new(700, 480, 1), 330, 230, W, H).Left);
        Assert.Equal(W - M - R - R - WheelGeometry.PanelGap - 330, WheelGeometry.PlacePanel(WheelGeometry.Place(W, 480, W, H), 330, 230, W, H).Left);
    }

    [Fact]
    public void Long_press_allows_landing_slip_and_tremor()
    {
        var hold = new PressAndHold();
        Assert.False(hold.Armed);
        hold.Start(100, 100, 0);
        // Rutscher beim Aufsetzen (wie gemessen: in den ersten 50 ms bis gut 10 DIP)
        Assert.True(hold.Move(106, 108, 40));
        Assert.True(hold.Move(108, 109, 90));
        // Ruhelage ist der erste Punkt nach der Aufsetzphase; Zittern bis zur Toleranz bleibt ein langer Druck
        Assert.True(hold.Move(109, 109, 110));
        Assert.True(hold.Move(109 - 5, 109 - 2, 300));
        Assert.True(hold.Move(109, 100 + 1, 450)); // 8 DIP von der Ruhelage
        Assert.False(hold.Move(109 + 3, 109 + PressAndHold.Tolerance, 480));
        // Einmal überschritten bleibt der Kontakt ein Strich, auch zurück an der Ruhelage
        Assert.False(hold.Move(109, 109, 490));
    }

    [Fact]
    public void Short_stroke_then_pause_stays_a_stroke()
    {
        var hold = new PressAndHold();
        // Gemessen (#64): 15 DIP in 190 ms, dann still – kein Rad
        hold.Start(0, 0, 0);
        Assert.True(hold.Move(7, 4, 94));
        Assert.True(hold.Move(10, 1, 141));
        Assert.True(hold.Move(14, -3, 188));
        Assert.False(hold.Move(15, -4, 422)); // 15,5 DIP vom Aufsetzpunkt
        // Gemessen (#78): stetig wandernd – kein Rad
        hold.Start(0, 0, 0);
        Assert.True(hold.Move(-1, 3, 141));
        Assert.True(hold.Move(6, 3, 234));
        Assert.False(hold.Move(10 + 2, 8, 281));
        // Schneller Strich: sofort vorbei
        hold.Start(0, 0, 0);
        Assert.False(hold.Move(PressAndHold.Limit + 1, 0, 20));
        hold.Start(0, 0, 0);
        hold.Stop();
        Assert.False(hold.Armed);
        Assert.Equal(600, PressAndHold.HoldTime.TotalMilliseconds);
        Assert.Equal(100, PressAndHold.Settle.TotalMilliseconds);
    }

    [Fact]
    public void Cancelled_erase_restores_the_exact_strokes_without_undo_step()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        editor.AddStroke(page, Line(0, 50, 200, 50, 2));
        var before = page.Strokes;
        var changes = 0;
        editor.Changed += _ => changes++;
        editor.BeginErase(page);
        Assert.True(editor.Erase(new(100, 50, .5f), new(100, 50, .5f), 9));
        Assert.NotEqual(before, page.Strokes);
        editor.CancelGestures();
        Assert.Equal(before, page.Strokes);
        Assert.True(changes >= 2);
        editor.EndErase(); // nichts mehr offen
        Assert.Same(page, editor.Undo()); // nur das Hinzufügen
        Assert.Empty(page.Strokes);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Cancelled_move_puts_the_strokes_back_without_undo_step()
    {
        var note = new Note { Pages = { new NotePage() } };
        var editor = new NoteEditor(note);
        var page = note.Pages[0];
        editor.AddStroke(page, Line(100, 100, 200, 100, 2));
        var before = page.Strokes;
        editor.BeginMove(page, [before[0].Id]);
        editor.Move(0.4, 0.3);
        editor.CancelGestures();
        editor.EndMove();
        Assert.Equal(before, page.Strokes);
        editor.Undo();
        Assert.False(editor.CanUndo);
    }
}

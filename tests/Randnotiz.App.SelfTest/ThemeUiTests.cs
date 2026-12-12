using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Randnotiz.App;
using Randnotiz.Core;
using Randnotiz.Core.Tests;
using static Randnotiz.App.SelfTest.Program;

namespace Randnotiz.App.SelfTest;

/// <summary>Fluent-Design hell und dunkel (ab 0.21.0): Einstellung, sofortiger Wechsel, gemerkt in werkzeuge.json, Blatt bleibt weiß,
/// Mindestgröße 48 px. Macht Fotos von Übersicht, Notiz, Menüs, Rad, Einstellungen und Dialog in beiden Designs zum Ansehen.
/// Unter Wine fehlt der Windows-Eintrag „App-Modus“, „Wie Windows“ ergibt dort hell. Kein Nachweis für Windows oder das Surface.</summary>
internal static class ThemeUiTests
{
    public static async Task Run(string dir)
    {
        EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => e.Handled = true));
        var root = Path.Combine(dir, "aussehen");
        var sources = Directory.CreateDirectory(Path.Combine(dir, "aussehen-quellen")).FullName;
        var store = new NoteStore(root);
        var note = TestNotes.Mixed(store, sources);
        var second = TestNotes.Mixed(store, sources);
        var folders = new FolderStore(store);
        folders.MoveNote(second.Id, folders.Create("Arbeit", null).Id); // zeigt die Anzahl in der Leiste (ab 0.22.0)
        folders.Create("Privat", null);

        var win = new MainWindow(new NoteStore(root)) { WindowState = WindowState.Normal, Width = 1440, Height = 940, Left = 0, Top = 0 };
        win.Show();
        await Settle();
        var pen = new FakePen(win, onlyWhileSending: true);

        Check(!ThemeManager.IsDark && Color(win, "Frame") == System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3), "anfangs hell (Wie Windows; Wine hat keinen App-Modus)");
        Check(Color(win, "Accent") == System.Windows.Media.Color.FromRgb(0x00, 0x5F, 0xB8), "Akzent Windows-Blau");
        Check(Find<Button>(win.Library!, "NewButton").ActualHeight is >= 48 and < 56, $"Knöpfe 48 px hoch ({Find<Button>(win.Library!, "NewButton").ActualHeight:0})");
        var import = Find<Button>(win.Library!, "ImportButton");
        var search = Find<TextBox>(win.Library!, "SearchBox");
        Check(((Border)import.Template.FindName("Back", import)).BorderBrush == win.FindResource("ButtonBorder")
            && ((Border)search.Template.FindName("Bottom", search)).BorderBrush == win.FindResource("ControlStrokeBottom"),
            "Knopf mit Rand nach WinUI (ControlElevationBorder), nur das Eingabefeld hat die kräftige Unterkante");
        await Photos(win, pen, note.Id, "hell");

        // --- Dunkel wählen: gilt sofort ---
        var settings = await OpenSettings(win);
        var system = Find<RadioButton>(settings, "SystemChoice");
        var dark = Find<RadioButton>(settings, "DarkChoice");
        var light = Find<RadioButton>(settings, "LightChoice");
        Check(system.IsChecked == true && dark.IsChecked != true && light.IsChecked != true, "Einstellungen: anfangs „Wie Windows“");
        pen.Tap(dark);
        await Settle();
        var file = Path.Combine(root, "werkzeuge.json");
        Check(ThemeManager.IsDark && Color(win, "Frame") == System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20) && File.ReadAllText(file).Contains("\"theme\": \"Dark\""),
            "Tipp auf „Dunkel“: sofort dunkel und in werkzeuge.json gemerkt");
        var section = (Border)VisualTreeHelper.GetParent(Find<ContentControl>(win.Browse, "Section"));
        Check(((SolidColorBrush)section.Background).Color.R < 0x60, "Inhaltsfläche ist dunkel");
        await Photos(win, pen, note.Id, "dunkel");

        // Blatt bleibt weiß
        win.OpenNote(note.Id);
        await Settle();
        var paper = Find<InkSurface>(win.Editor!, "Surface").Background;
        Check(paper is not SolidColorBrush plain || plain.Color == Colors.White, $"dunkel: Blatt bleibt weiß (Hintergrund {paper?.GetType().Name})");
        win.ShowLibrary();
        await Settle();

        // --- Wie beim Neustart: Einstellung aus der Datei lesen und anwenden ---
        ThemeManager.Apply(AppTheme.Light);
        ThemeManager.Apply(new ToolSettings(file).Theme);
        Check(ThemeManager.IsDark, "aus werkzeuge.json gelesen: weiter dunkel (wie nach Neustart; ein zweites Fenster verträgt der Teststift nicht)");

        // --- Zurück zu hell ---
        settings = await OpenSettings(win);
        Check(Find<RadioButton>(settings, "DarkChoice").IsChecked == true, "Einstellungen zeigen „Dunkel“");
        pen.Tap(Find<RadioButton>(settings, "LightChoice"));
        await Settle();
        Check(!ThemeManager.IsDark && File.ReadAllText(file).Contains("\"theme\": \"Light\""), "Tipp auf „Hell“: sofort hell und gemerkt");
        pen.Tap(Find<RadioButton>(settings, "SystemChoice"));
        await Settle();
        Check(!ThemeManager.IsDark && File.ReadAllText(file).Contains("\"theme\": \"System\""), "Tipp auf „Wie Windows“: gemerkt (unter Wine hell)");
        win.Close();
        await Settle();
    }

    /// <summary>Fotos aller Hauptansichten im gerade gültigen Design. Menüs sind eigene Fenster: dafür Bildschirmfotos.</summary>
    private static async Task Photos(MainWindow win, FakePen pen, Guid noteId, string theme)
    {
        win.ShowLibrary();
        Find<RadioButton>(win.Browse, "AllItem").IsChecked = true;
        await Settle();
        Shot(win, $"aussehen-{theme}-1-uebersicht");
        Find<RadioButton>(win.Library!, "ListChoice").IsChecked = true;
        await Settle();
        Shot(win, $"aussehen-{theme}-2-liste");
        Find<RadioButton>(win.Library!, "GridChoice").IsChecked = true;

        var settings = await OpenSettings(win);
        Shot(win, $"aussehen-{theme}-3-einstellungen");
        Find<RadioButton>(settings, "ToolbarChoice").IsChecked = true;
        await Settle();

        win.ShowLibrary();
        await Settle();
        pen.Tap(Find<Button>(win.Browse, "NewFolderButton"));
        await Settle();
        Shot(win, $"aussehen-{theme}-4-dialog");
        pen.Tap(Find<Button>(win.Browse.Actions.OpenDialog ?? throw new Exception("Kein Dialog offen"), "CancelButton"));
        await Settle();
        await Settle();

        // Notiz mit Leiste, Stiftmenü offen
        win.OpenNote(noteId);
        await Settle();
        var editor = win.Editor!;
        editor.ShowPage(1);
        await Settle();
        Shot(win, $"aussehen-{theme}-5-notiz");
        // Menüs direkt öffnen: Unter Wine scheitert ein Popup, das während einer nachgebauten Stifteingabe entsteht (PenContexts.Enable)
        Find<Popup>(editor, "PenMenu").IsOpen = true;
        await Settle();
        await ScreenPhoto($"aussehen-{theme}-6-stiftmenue");
        Find<Popup>(editor, "PenMenu").IsOpen = false;
        Find<Popup>(editor, "PaperMenu").IsOpen = true;
        await Settle();
        await ScreenPhoto($"aussehen-{theme}-7-papier");
        Find<Popup>(editor, "PaperMenu").IsOpen = false;
        await Settle();

        // Werkzeugrad statt Leiste
        win.ShowLibrary();
        await Settle();
        settings = await OpenSettings(win);
        Find<RadioButton>(settings, "WheelChoice").IsChecked = true;
        await Settle();
        win.OpenNote(noteId);
        await Settle();
        editor = win.Editor!;
        editor.ShowPage(1);
        await Settle();
        pen.Tap(Find<Button>(editor, "ToolKnob"));
        await Settle();
        Check(editor.IsWheelOpen, $"{theme}: Werkzeugknopf öffnet das Rad");
        Shot(win, $"aussehen-{theme}-8-rad");
        win.ShowLibrary();
        await Settle();
        settings = await OpenSettings(win);
        Find<RadioButton>(settings, "ToolbarChoice").IsChecked = true;
        await Settle();
        win.ShowLibrary();
        await Settle();
    }

    private static Color Color(Window win, string key) => ((SolidColorBrush)win.FindResource(key)).Color;

    private static async Task<SettingsView> OpenSettings(MainWindow win)
    {
        Find<RadioButton>(win.Browse, "SettingsItem").IsChecked = true;
        await Settle();
        return (SettingsView)Find<ContentControl>(win.Browse, "Section").Content;
    }
}

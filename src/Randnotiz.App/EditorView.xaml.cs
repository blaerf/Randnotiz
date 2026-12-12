using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Randnotiz.Core;

namespace Randnotiz.App;

public partial class EditorView : UserControl
{
    private static readonly (uint Argb, string Name)[] Colors =
    [
        (0xFF000000, "Schwarz"), (0xFF0B47D9, "Blau"), (0xFF05695F, "Dunkelgrün"), (0xFF5B3CC4, "Violett"), (0xFFE5383B, "Rot"),
        (0xFFEE7D23, "Orange"), (0xFFFFDD00, "Gelb"), (0xFF7CC61F, "Hellgrün"), (0xFF8F9296, "Grau"),
    ];
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private const double UnitsPerMillimeter = 96 / 25.4;

    private enum Fit { Page, Width, Free }

    private readonly NoteEditor _editor;
    private readonly AutoSaver _saver;
    private readonly BackgroundRenderer _renderer;
    private readonly DispatcherTimer _saveTimer, _renderTimer;
    private readonly PagePreviews _previews;
    private readonly Dictionary<Popup, DateTime> _menuClosed = [];
    private readonly ToolSettings _tools;
    /// <summary>Kopierte Handschrift; gehört dem Hauptfenster und bleibt beim Wechsel der Notiz erhalten.</summary>
    private readonly InkClipboard _clipboard;
    /// <summary>Meldung nach Kopieren oder Einfügen; verschwindet bei der nächsten Auswahl.</summary>
    private string? _selectionMessage;
    /// <summary>Werkzeug, das beim Aufsetzen des Stifts auf seinen Knopf schon gewählt war.</summary>
    private RadioButton? _chosenAtPress;
    /// <summary>Das Menü zeigt gerade die Werte eines anderen Werkzeugs an; das ist keine Bedienung.</summary>
    private bool _showingTool;
    /// <summary>Das Papiermenü zeigt gerade die Werte der Seite an; das ist keine Bedienung.</summary>
    private bool _showingPaper;
    /// <summary>Wir schließen selbst; das ist kein Tipp, der ein Menü zugemacht hat.</summary>
    private bool _closingMenus;
    private int _page, _renderVersion;
    private double _zoom = 1;
    private Fit _fit = Fit.Page;
    /// <summary>Seite und Maßstab, für die der Hintergrund schon gezeichnet ist.</summary>
    private (NotePage Page, double Scale)? _drawnBackground;
    private bool _closed, _saveFailed, _updatingPageList;
    private bool _whiteboard;
    /// <summary>Werkzeugrad statt Werkzeugleiste in der normalen Ansicht (Einstellung, ab 0.20.0). Gilt für die ganze Lebenszeit der Ansicht;
    /// die Einstellung lässt sich nur in der Übersicht ändern und wirkt beim nächsten Öffnen einer Notiz.</summary>
    private readonly bool _useWheel;
    /// <summary>Langer Druck mit der Stiftspitze neben dem Blatt (grauer Bereich) im Whiteboard Mode.</summary>
    private readonly HoldWatcher _deskHold = new();

    /// <summary>Seiten in der Leiste umsortieren (ab 0.18.0).</summary>
    public HoldDrag PageDrag { get; }

    public event Action? BackRequested, ImportRequested, PlaceRequested, TrashPageRequested;
    /// <summary>PDF-Export der Notiz; true heißt mit Papiermuster.</summary>
    public event Action<bool>? ExportRequested;
    /// <summary>Whiteboard Mode an (true) oder aus; das Hauptfenster füllt dann den Bildschirm bzw. gibt ihn wieder frei.</summary>
    public event Action<bool>? WhiteboardChanged;
    public Note Note => _editor.Note;
    public int PageIndex => _page;
    public bool IsClosed => _closed;
    public bool BackgroundReady { get; private set; }
    public bool IsWhiteboard => _whiteboard;
    public bool UsesWheel => _useWheel;

    public EditorView(NoteStore store, Note note, ToolSettings tools, InkClipboard clipboard)
    {
        InitializeComponent();
        _tools = tools;
        _useWheel = tools.UseWheel;
        _clipboard = clipboard;
        _editor = new NoteEditor(note);
        _saver = new AutoSaver(store, _editor);
        _renderer = new BackgroundRenderer(store);
        _previews = new PagePreviews(store, note.Id);
        // Höchstens 0,7 s nach der ersten ungespeicherten Änderung wird geschrieben, auch bei Dauerschreiben.
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.7) };
        _saveTimer.Tick += async (_, _) => await SaveAsync();
        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _renderTimer.Tick += async (_, _) => { _renderTimer.Stop(); await RenderBackgroundAsync(); };

        _editor.Changed += page =>
        {
            Status.Text = "Wird gespeichert …";
            _saveTimer.Start();
            ShowHistory();
            if (page is null) return;
            if (page == Surface.Page)
            {
                Surface.Refresh();
                // Neue oder skalierte Objekte brauchen ein passendes Bild.
                if (ObjectsNeedPicture()) ScheduleRender();
            }
            if (PageItems.FirstOrDefault(i => i.Page == page) is { } item) _previews.PageChanged(item);
        };
        _editor.PagesChanged += OnPagesChanged;
        Surface.Editor = _editor;
        Surface.GestureStarted += CloseMenus;
        Surface.DismissRequested += CloseMenus;
        Surface.SelectedObjectChanged += ShowObjectHint;
        Surface.SelectedStrokesChanged += () => { _selectionMessage = null; ShowSelectionHint(); };
        Surface.GestureEnded += ShowHistory;
        Surface.PanRequested += d =>
        {
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - d.X);
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - d.Y);
        };
        Surface.ViewportElement = Scroller;
        WireToolWheel();
        WireRuler();
        WireShapes();
        if (_useWheel) UseWheelInsteadOfToolbar();

        TitleBox.Text = note.Title;
        CreateSwatches();
        RememberMenuClosing();
        ToolButton(_tools.Current).IsChecked = true; // wählt über OnTool auch die gemerkten Einstellungen
        ListPages();
        Loaded += (_, _) => ApplyFit();
        PageDrag = new HoldDrag(Sidebar, PickPage, AimPage, DropPage, () => HoldDrag.ScrollerIn(PageList) is { } list ? [list] : []);
        Unloaded += (_, _) => Close();
        ShowPage(0);
    }

    // --- Speichern ---

    /// <summary>Während eine Seite in den Papierkorb kommt, darf nichts anderes die Notiz schreiben.</summary>
    private bool _savingPaused;

    public void PauseSaving(bool paused)
    {
        _savingPaused = paused;
        if (paused) _saveTimer.Stop();
        else if (_saver.IsDirty) _saveTimer.Start();
    }

    public async Task<bool> SaveAsync()
    {
        _saveTimer.Stop();
        if (_savingPaused) return false;
        CommitTitle();
        _saveTimer.Stop();
        try
        {
            await _saver.SaveAsync();
            _saveFailed = false;
            Whiteboard.ShowSaveProblem(false);
            if (_saver.IsDirty) _saveTimer.Start();
            else Status.Text = "Gespeichert";
            return !_saver.IsDirty;
        }
        catch (Exception e)
        {
            _saveFailed = true;
            Whiteboard.ShowSaveProblem(_whiteboard); // im Whiteboard Mode ist die Statuszeile ausgeblendet
            Status.Text = "Nicht gespeichert!";
            Status.ToolTip = e.Message;
            if (!_closed) _saveTimer.Start(); // erneut versuchen
            return false;
        }
    }

    /// <summary>Speichert, bis nichts mehr offen ist. false heißt: Schreiben ist fehlgeschlagen.</summary>
    public async Task<bool> SaveAllAsync()
    {
        do
        {
            await SaveAsync();
            if (_saveFailed) return false;
        } while (_saver.IsDirty);
        return true;
    }

    public void Flush()
    {
        FinishInput();
        CommitTitle();
        _saver.Flush();
    }

    public void FinishInput() => Surface.FinishInput();

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _saveTimer.Stop();
        _renderTimer.Stop();
        _renderVersion++;
        _renderer.Dispose();
        _previews.Dispose();
        CloseMenus();
    }

    private void CommitTitle()
    {
        _editor.Rename(TitleBox.Text);
    }

    // --- Seiten ---

    public void ShowPage(int index)
    {
        FinishInput();
        _page = Math.Clamp(index, 0, Note.Pages.Count - 1);
        Surface.Page = Note.Pages[_page];
        Surface.Background = Brushes.White;
        SelectInPageList();
        ShowPageActions();
        BackgroundReady = false;
        _drawnBackground = null;
        Scroller.ScrollToTop();
        ApplyFit();
        ScheduleRender();
    }

    public void InsertAfterCurrent(IReadOnlyList<NotePage> pages)
    {
        FinishInput();
        _editor.InsertPages(_page + 1, pages);
        ListPages();
        ShowPage(_page + 1);
    }

    /// <summary>Platziert Bilder und PDF-Seiten auf dem angezeigten Blatt und wechselt in den Objektmodus.</summary>
    public void PlaceOnCurrent(IReadOnlyList<ImportedPage> contents)
    {
        FinishInput();
        var page = Note.Pages[_page];
        var wholePage = new ObjectBounds(0, 0, page.Width, page.Height);
        // Ein einzelnes Objekt soll auch bei vergrößertem Blatt gleich zu sehen sein.
        var area = contents.Count == 1 ? VisibleArea() ?? wholePage : wholePage;
        var bounds = ObjectGeometry.Arrange([.. contents.Select(c => (c.Width, c.Height))], area);
        var objects = contents.Select((c, i) => PageObject.Create(c.Source, bounds[i])).ToList();
        _editor.AddObjects(page, objects);
        ObjectTool.IsChecked = true;
        Surface.SelectObject(objects[^1].Id);
    }

    /// <summary>Der sichtbare Ausschnitt des Blatts, oder null, wenn er zu klein ist.</summary>
    private ObjectBounds? VisibleArea(double smallest = 100)
    {
        var viewport = new Rect(0, 0, Scroller.ViewportWidth, Scroller.ViewportHeight);
        var visible = Scroller.TransformToDescendant(Surface).TransformBounds(viewport);
        visible.Intersect(new Rect(0, 0, Surface.Width, Surface.Height));
        if (visible.IsEmpty || visible.Width < smallest || visible.Height < smallest) return null;
        return new ObjectBounds(visible.X, visible.Y, visible.Width, visible.Height);
    }

    // --- Seiten umsortieren und duplizieren (ab 0.10.0) ---

    private void OnDuplicatePage(object s, RoutedEventArgs e) => DuplicateCurrentPage();

    private void OnTrashPage(object s, RoutedEventArgs e)
    {
        FinishInput(); // ein Strich, der gerade entsteht, gehört noch zu dieser Seite und kommt mit in den Papierkorb
        CloseMenus();
        TrashPageRequested?.Invoke();
    }

    /// <summary>Die Seite liegt im Papierkorb (MainWindow.TrashCurrentPageAsync): aus der Anzeige nehmen und die Seite an ihrer Stelle zeigen.</summary>
    public void RemoveTrashedPage(NotePage page, NotePage? replacement, TrashEntry entry)
    {
        var index = Note.Pages.IndexOf(page);
        Surface.ClearSelection();
        _editor.RemoveTrashedPage(page, replacement);
        ShowHistory();
        ShowPage(Math.Min(index, Note.Pages.Count - 1));
        TrashHint.Text = replacement is null
            ? $"Seite {entry.PageNumber} liegt im Papierkorb. Wiederherstellen: Übersicht › Papierkorb."
            : "Die Seite liegt im Papierkorb. Die Notiz hat dafür eine neue leere Seite. Wiederherstellen: Übersicht › Papierkorb.";
        TrashBar.Visibility = Visibility.Visible;
    }

    private void OnHideTrashHint(object s, RoutedEventArgs e) => TrashBar.Visibility = Visibility.Collapsed;

    /// <summary>Stellt eine Seite an eine neue Stelle (ab 0.18.0 per Ziehen in der Seitenleiste) und zeigt sie. Ein Rückgängig-Schritt.</summary>
    public void MovePage(NotePage page, int newIndex)
    {
        FinishInput(); // ein Strich, der gerade entsteht, gehört noch zur angezeigten Seite
        CloseMenus();
        if (!_editor.MovePage(page, newIndex)) return;
        if (Surface.Page != page) ShowPage(Note.Pages.IndexOf(page));
    }

    // --- Seiten ziehen (ab 0.18.0): Seite in der Leiste kurz halten, an die neue Stelle ziehen ---

    /// <summary>Höhe des Eintrags der gezogenen Seite in der Leiste: so viel Platz machen die anderen.</summary>
    private double _draggedPageHeight;

    private DragItem? PickPage(Point at)
    {
        if (HoldDrag.FindAt(Sidebar, at, e => e as ListBoxItem) is not { DataContext: PageItem item } entry || PageRing(entry) is not { } ring) return null;
        _draggedPageHeight = entry.ActualHeight;
        // Die Leiste verwendet Einträge beim Rollen wieder: blass bleibt der Eintrag, der gerade diese Seite zeigt.
        return new DragItem(item.Page, ring, CurrentSource: () => PageList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem shown ? PageRing(shown) : null);
    }

    /// <summary>Das Vorschaubild mit Rahmen in einem Eintrag der Seitenleiste; daraus wird die Miniatur.</summary>
    private static FrameworkElement? PageRing(ListBoxItem entry) => entry.Template?.FindName("Ring", entry) as FrameworkElement;

    /// <summary>Lücke zwischen den sichtbaren Seiten der Leiste; außerhalb der Liste kein Ziel.</summary>
    private DropSpot? AimPage(object payload, Point at)
    {
        if (!HoldDrag.BoundsIn(Sidebar, PageList).Contains(at)) return null;
        var page = (NotePage)payload;
        var from = Note.Pages.IndexOf(page);
        var rows = Enumerable.Range(0, Note.Pages.Count)
            .Select(i => (Index: i, Row: PageList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement))
            .Where(r => r.Row is { IsVisible: true })
            .Select(r => (r.Index, r.Row!));
        var visible = rows.ToList();
        if (from < 0 || HoldDrag.GapAt(Sidebar, at, visible, _draggedPageHeight) is not { } gap || !Reorder.Changes(from, gap.Gap)) return null;
        return new DropSpot(gap.Gap, gap.Slot, IsGap: true, visible, gap.Gap);
    }

    private void DropPage(object payload, object target)
    {
        var page = (NotePage)payload;
        var from = Note.Pages.IndexOf(page);
        if (from >= 0) MovePage(page, Reorder.IndexForGap(from, (int)target));
    }

    /// <summary>Legt eine vollständige Kopie direkt hinter der angezeigten Seite an und öffnet sie.</summary>
    public void DuplicateCurrentPage()
    {
        FinishInput();
        CloseMenus();
        var copy = _editor.DuplicatePage(Note.Pages[_page]);
        ShowPage(Note.Pages.IndexOf(copy));
    }

    /// <summary>Reihenfolge oder Anzahl der Seiten hat sich geändert: Leiste, Nummern und Knöpfe anpassen.
    /// Ist die angezeigte Seite weg (Undo einer Kopie), wechselt der Aufrufer die Seite.</summary>
    private void OnPagesChanged()
    {
        ListPages();
        if (Surface.Page is not { } shown || !Note.Pages.Contains(shown)) return;
        _page = Note.Pages.IndexOf(shown);
        SelectInPageList();
        ShowPageActions();
    }

    /// <summary>Überschrift über den Seitenknöpfen und ihre Hinweise.</summary>
    private void ShowPageActions()
    {
        var count = Note.Pages.Count;
        var number = _page + 1;
        PageActionsTitle.Text = $"Seite {number} von {count}";
        TrashPageButton.ToolTip = count == 1
            ? "Diese Seite in den Papierkorb legen. Die Notiz bleibt und bekommt eine neue leere Seite."
            : $"Seite {number} in den Papierkorb legen. Wiederherstellen über Übersicht › Papierkorb.";
    }

    private IReadOnlyList<PageItem> PageItems => PageList.ItemsSource as IReadOnlyList<PageItem> ?? [];

    /// <summary>Baut die Seitenleiste neu auf. Schon bekannte Seiten behalten ihre Vorschau.</summary>
    private void ListPages()
    {
        var known = PageItems.ToDictionary(i => i.Page);
        var items = Note.Pages.Select(page => known.GetValueOrDefault(page) ?? new PageItem(page)).ToList();
        for (var i = 0; i < items.Count; i++) items[i].Number = i + 1;
        _updatingPageList = true;
        PageList.ItemsSource = items;
        _updatingPageList = false;
    }

    private void SelectInPageList()
    {
        _updatingPageList = true;
        PageList.SelectedIndex = _page;
        PageList.ScrollIntoView(PageList.SelectedItem);
        _updatingPageList = false;
    }

    private void OnPageSelected(object s, SelectionChangedEventArgs e)
    {
        if (!_updatingPageList && PageList.SelectedIndex >= 0) ShowPage(PageList.SelectedIndex);
    }

    // Nur sichtbare Einträge haben ein Bild; erst dann wird ihre Vorschau gezeichnet.
    private void OnPreviewLoaded(object s, RoutedEventArgs e) => RequestPreview(s);
    private void OnPreviewItemChanged(object s, DependencyPropertyChangedEventArgs e) => RequestPreview(s);

    private void RequestPreview(object image)
    {
        if (!_closed && ((FrameworkElement)image).DataContext is PageItem item) _previews.Request(item);
    }

    private void ApplyFit()
    {
        double w = Scroller.ActualWidth, h = Scroller.ActualHeight;
        if (_fit == Fit.Free || w < 100 || h < 100 || Surface.Page is not { } p) { SetZoom(_zoom); return; }
        // Rand ums Blatt 2 × 24 (ab 0.21.0, vorher 16) und 2 × 1 Rahmen, dazu Luft; in der Breite zusätzlich die Bildlaufleiste (32).
        // Passt die Seite sonst nicht ganz, erscheint eine Bildlaufleiste, die Fläche wird schmaler, und die Ansicht pendelt.
        double byWidth = (w - 86) / p.Width, byHeight = (h - 54) / p.Height;
        SetZoom(_fit == Fit.Width ? byWidth : Math.Min(byWidth, byHeight));
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.1, 6);
        Surface.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        Surface.SetZoom(_zoom);
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (_closed) return;
        _renderVersion++; // laufende Ergebnisse verwerfen
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private async Task RenderBackgroundAsync()
    {
        var version = _renderVersion;
        var page = Surface.Page!;
        var scale = PixelsPerUnit;
        try
        {
            if (_drawnBackground != (page, scale))
            {
                var r = await Task.Run(() => _renderer.Render(Note.Id, page, scale));
                if (version != _renderVersion || _closed) return;
                if (r is not null)
                {
                    Surface.Background = new ImageBrush(Bitmaps.Create(r)) { Stretch = Stretch.Fill };
                }
                _drawnBackground = (page, scale);
            }
            foreach (var stored in page.Objects)
            {
                // Beim Zuschneiden das ganze Bild, sonst nur den sichtbaren Ausschnitt in passender Auflösung.
                var pageObject = Surface.PictureOf(stored);
                var pixelWidth = PixelWidth(pageObject);
                if (!Surface.ObjectNeedsPicture(pageObject, pixelWidth)) continue;
                var (width, height, crop) = (pageObject.Bounds.Width, pageObject.Bounds.Height, pageObject.Visible);
                var picture = await Task.Run(() => Bitmaps.Create(_renderer.Render(Note.Id, pageObject.Source, width, height, scale, crop)));
                if (version != _renderVersion || _closed) return;
                Surface.SetObjectPicture(pageObject, picture, pixelWidth);
            }
            BackgroundReady = true;
        }
        catch (Exception e)
        {
            if (version == _renderVersion && !_closed) Status.Text = "Vorlage nicht lesbar: " + e.Message;
        }
    }

    private double PixelsPerUnit => _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;

    private int PixelWidth(PageObject pageObject) => (int)Math.Round(pageObject.Bounds.Width * PixelsPerUnit);

    private bool ObjectsNeedPicture() => Surface.Page!.Objects.Select(Surface.PictureOf).Any(o => Surface.ObjectNeedsPicture(o, PixelWidth(o)));

    // --- Bedienung ---

    private RadioButton ToolButton(InkKind kind) => kind switch
    {
        InkKind.Pencil => PencilTool,
        InkKind.Fountain => FountainTool,
        InkKind.Highlighter => HighlighterTool,
        _ => PenTool,
    };

    private InkKind? CheckedWritingTool()
        => Enum.GetValues<InkKind>().Select(k => (InkKind?)k).FirstOrDefault(k => ToolButton(k!.Value).IsChecked == true);

    public static string ToolName(InkKind kind) => kind switch
    {
        InkKind.Pencil => "Bleistift",
        InkKind.Fountain => "Füller",
        InkKind.Highlighter => "Textmarker",
        _ => "Stift",
    };

    private void CreateSwatches()
    {
        foreach (var (argb, name) in Colors)
        {
            var swatch = new RadioButton
            {
                GroupName = "Color", Style = (Style)FindResource("Swatch"), ToolTip = name, Tag = argb & 0xFFFFFF,
                Background = new SolidColorBrush(InkSurface.ToColor(argb)),
            };
            AutomationProperties.SetName(swatch, name);
            swatch.Checked += (_, _) => ChangeSetting(s => s with { Rgb = argb & 0xFFFFFF });
            // Eine Farbe ist eine fertige Auswahl, auch wenn es die schon gewählte war.
            swatch.Click += (_, _) => CloseMenus();
            Swatches.Children.Add(swatch);
        }
    }

    /// <summary>Gibt das Werkzeug an die Schreibfläche und zeigt seine Werte im Menü.</summary>
    private void ShowTool(InkKind kind)
    {
        var setting = _tools[kind];
        var range = ToolSettings.Ranges[kind];
        Surface.SetPen(kind, setting.Argb, (float)(setting.WidthMm * UnitsPerMillimeter), setting.Pressure);
        _showingTool = true;
        try
        {
            PenMenuTitle.Text = ToolName(kind) + " einstellen";
            PlacePenMenu(kind);
            foreach (RadioButton swatch in Swatches.Children) swatch.IsChecked = (uint)swatch.Tag == setting.Rgb;
            WidthSlider.Minimum = range.MinWidthMm;
            WidthSlider.Maximum = range.MaxWidthMm;
            WidthSlider.Value = setting.WidthMm;
            OpacitySlider.Value = setting.Opacity;
            PressureSwitch.IsChecked = setting.Pressure;
            ShowValues(setting);
        }
        finally { _showingTool = false; }
        ShowWheel();
    }

    private void ShowValues(ToolSetting setting)
    {
        WidthText.Text = setting.WidthMm.ToString("0.0", German) + " mm";
        OpacityText.Text = setting.Opacity + " %";
    }

    /// <summary>Ändert eine Einstellung des gewählten Werkzeugs. Bereits geschriebene Striche bleiben, wie sie sind.</summary>
    private void ChangeSetting(Func<ToolSetting, ToolSetting> change)
    {
        if (_showingTool || Surface is null || CheckedWritingTool() is not { } kind) return;
        _tools.Set(kind, change(_tools[kind]));
        var setting = _tools[kind];
        Surface.SetPen(kind, setting.Argb, (float)(setting.WidthMm * UnitsPerMillimeter), setting.Pressure);
        ShowValues(setting);
        ShowWheel();
        ShowToolKnob();
    }

    // Regler lassen das Menü offen: Man stellt oft Stärke und Deckkraft nacheinander ein.
    private void OnWidth(object s, RoutedPropertyChangedEventArgs<double> e) => ChangeSetting(t => t with { WidthMm = Math.Round(e.NewValue, 1) });
    private void OnOpacity(object s, RoutedPropertyChangedEventArgs<double> e) => ChangeSetting(t => t with { Opacity = (int)Math.Round(e.NewValue) });
    private void OnPressure(object s, RoutedEventArgs e) => ChangeSetting(t => t with { Pressure = PressureSwitch.IsChecked == true });

    /// <summary>Stiftdruck an oder aus ist eine fertige Auswahl.</summary>
    private void OnPressureClick(object s, RoutedEventArgs e) => CloseMenus();

    // --- Menüs ---

    private Popup[] Menus => [PenMenu, InsertMenu, PaperMenu, ExportMenu, MoreMenu];

    /// <summary>Popup.Closed kommt verzögert und damit zu spät für denselben Tipp; IsOpen ändert sich sofort.</summary>
    private void RememberMenuClosing()
    {
        var isOpen = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup));
        foreach (var menu in Menus)
            isOpen.AddValueChanged(menu, (_, _) =>
            {
                if (!menu.IsOpen && !_closingMenus) _menuClosed[menu] = DateTime.UtcNow;
                // Auch wenn das Menü sich selbst schließt, etwa nach einem Tipp daneben.
                Surface.MenuOpen = Menus.Any(m => m.IsOpen);
            });
    }

    private void CloseMenus()
    {
        _closingMenus = true;
        try { foreach (var menu in Menus) menu.IsOpen = false; }
        finally { _closingMenus = false; }
        Surface.MenuOpen = false;
    }

    /// <summary>Öffnet ein Menü. Hat derselbe Tipp es gerade geschlossen, bleibt es zu.</summary>
    private void ToggleMenu(Popup menu)
    {
        var justClosed = _menuClosed.TryGetValue(menu, out var closed) && DateTime.UtcNow - closed < TimeSpan.FromMilliseconds(500);
        var open = !menu.IsOpen && !justClosed;
        CloseMenus();
        menu.IsOpen = open;
        Surface.MenuOpen = open;
    }

    private void OnInsertMenu(object s, RoutedEventArgs e) => ToggleMenu(InsertMenu);
    private void OnMoreMenu(object s, RoutedEventArgs e) => ToggleMenu(MoreMenu);

    // Der erste Tipp wählt ein Schreibwerkzeug, der zweite öffnet seine Einstellungen.
    private void OnWritingToolPress(object s, MouseButtonEventArgs e)
    {
        var button = (RadioButton)s;
        _chosenAtPress = button.IsChecked == true ? button : null;
    }

    private void OnWritingToolClick(object s, RoutedEventArgs e)
    {
        var button = (RadioButton)s;
        if (_chosenAtPress == button) ToggleMenu(PenMenu);
        _chosenAtPress = button; // ein Klick ohne Aufsetzen (Tastatur) öffnet beim nächsten Mal
    }

    private void OnTool(object s, RoutedEventArgs e)
    {
        if (Surface is null || PenMenu is null) return; // während InitializeComponent
        var writing = CheckedWritingTool();
        if (writing is { } kind)
        {
            _tools.Choose(kind);
            ShowTool(kind);
        }
        Surface.Tool = EraserTool.IsChecked == true ? InkTool.Eraser
            : HandTool.IsChecked == true ? InkTool.Hand
            : ObjectTool.IsChecked == true ? InkTool.Objects
            : SelectTool.IsChecked == true ? InkTool.Select
            : InkTool.Pen;
        ShowHintBars();
        ShowWheel();
        ShowToolKnob();
        ShowObjectHint();
        _selectionMessage = null;
        ShowSelectionHint();
    }

    /// <summary>Hinweisleisten für Objekte und Auswahl; im Whiteboard Mode nie.</summary>
    private void ShowHintBars()
    {
        ObjectBar.Visibility = !_whiteboard && Surface.Tool == InkTool.Objects ? Visibility.Visible : Visibility.Collapsed;
        if (_whiteboard) TrashBar.Visibility = Visibility.Collapsed;
        SelectionBar.Visibility = !_whiteboard && Surface.Tool == InkTool.Select ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- Whiteboard Mode (ab 0.11.0; Werkzeugrad statt Leiste ab 0.13.0) ---
    // Nur eine andere Ansicht derselben Notiz: Seite, Maße, Striche, Objekte und Vorlagen bleiben unverändert.
    // Das Blatt passt sich wie sonst an die nun größere Fläche an; außerhalb des Blatts wird nicht geschrieben.
    // Keine dauerhafte Leiste: Ein langer Druck mit der Stiftspitze öffnet das Werkzeugrad an dieser Stelle.

    private void OnWhiteboard(object s, RoutedEventArgs e) => EnterWhiteboard();

    public void EnterWhiteboard()
    {
        if (_whiteboard || _closed) return;
        FinishInput();
        CommitTitle();
        CloseMenus();
        _whiteboard = true;
        // Das Rad kennt die vier Schreibwerkzeuge, den Radierer und „Auswählen“. War „Blatt bewegen“ oder „Objekte“ gewählt,
        // gilt das zuletzt benutzte Schreibwerkzeug.
        if (HandTool.IsChecked == true || ObjectTool.IsChecked == true) ToolButton(_tools.Current).IsChecked = true;
        if (TitleBox.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        Header.Visibility = Visibility.Collapsed;
        Sidebar.Visibility = Visibility.Collapsed;
        WheelDock.Visibility = Visibility.Collapsed; // die Zeichenfläche bleibt frei
        ShowHintBars();
        Whiteboard.Close();
        Whiteboard.ShowSaveProblem(_saveFailed);
        Whiteboard.Visibility = Visibility.Visible;
        Surface.HoldOpensWheel = true;
        // Kein Rechtsklick-Halten von Windows neben dem Blatt; auf dem Blatt ist es seit jeher aus. Nur im Whiteboard Mode.
        Stylus.SetIsPressAndHoldEnabled(Desk, false);
        WhiteboardChanged?.Invoke(true);
    }

    /// <summary>Zurück zur normalen Ansicht derselben Notiz und Seite. Ein Strich, der gerade entsteht, wird noch übernommen;
    /// Einstellungen aus dem Rad sind schon übernommen (wie beim Tipp daneben).</summary>
    public void LeaveWhiteboard()
    {
        if (!_whiteboard) return;
        FinishInput();
        CloseWheel();
        CloseMenus();
        _whiteboard = false;
        _deskHold.Stop();
        Whiteboard.ShowSaveProblem(false); // die Statuszeile ist wieder zu sehen
        if (_useWheel) UseWheelInsteadOfToolbar();
        else
        {
            Surface.HoldOpensWheel = false;
            Desk.ClearValue(Stylus.IsPressAndHoldEnabledProperty);
            Whiteboard.Visibility = Visibility.Collapsed;
        }
        Header.Visibility = Visibility.Visible;
        Sidebar.Visibility = Visibility.Visible;
        ShowHintBars();
        if (CheckedWritingTool() is { } kind) PlacePenMenu(kind);
        SelectInPageList();
        ShowPageActions();
        WhiteboardChanged?.Invoke(false);
    }

    /// <summary>Das Einstellungsmenü der normalen Ansicht hängt am Werkzeugknopf.</summary>
    private void PlacePenMenu(InkKind kind)
    {
        PenMenu.PlacementTarget = ToolButton(kind);
        PenMenu.Placement = PlacementMode.Bottom;
    }

    /// <summary>Grauer Bereich um das Blatt, darüber liegt die Ebene des Werkzeugrads.</summary>
    private Grid Desk => (Grid)Scroller.Parent;

    public bool IsWheelOpen => Whiteboard.IsOpen;

    /// <summary>Im Whiteboard Mode gibt es das Rad immer, in der normalen Ansicht nur mit Werkzeugrad statt Leiste.</summary>
    private bool WheelAvailable => _whiteboard || _useWheel;

    // --- Werkzeugrad statt Werkzeugleiste (ab 0.20.0) ---
    // Die Titelzeile mit allem, was die Notiz betrifft (Einfügen, Papier, Exportieren, Ansicht, Whiteboard Mode), bleibt.
    // Es entfällt nur die Werkzeugzeile: Werkzeuge und ihre Einstellungen stecken im Rad, das hier acht Werkzeuge hat
    // (zusätzlich „Bewegen“ und „Objekte“). Hinweisleisten für Auswahl und Objekte erscheinen wie bisher, mit Kopieren, Zuschneiden usw.
    // Unten rechts bleiben Rückgängig, Wiederholen und der Werkzeugknopf, der das Rad öffnet.

    private void UseWheelInsteadOfToolbar()
    {
        ToolRow.Visibility = Visibility.Collapsed;
        WheelDock.Visibility = Visibility.Visible;
        Whiteboard.Close();
        Whiteboard.Visibility = Visibility.Visible;
        Surface.HoldOpensWheel = true;
        // Kein Rechtsklick-Halten von Windows neben dem Blatt, damit der lange Druck dort das Rad öffnet (wie im Whiteboard Mode).
        Stylus.SetIsPressAndHoldEnabled(Desk, false);
        ShowToolKnob();
    }

    /// <summary>Der Werkzeugknopf zeigt das Symbol des aktiven Werkzeugs und bei Schreibwerkzeugen daneben dessen Farbe.</summary>
    private void ShowToolKnob()
    {
        if (ToolKnob is null || !_useWheel) return;
        var tool = CurrentWheelTool();
        ToolKnob.Tag = FindResource(ToolWheel.Tools[(int)tool].Icon);
        AutomationProperties.SetName(ToolKnob, "Werkzeugrad, " + ToolWheel.NameOf(tool));
        if (CheckedWritingTool() is { } kind)
        {
            ToolKnobColor.Fill = new SolidColorBrush(InkSurface.ToColor(0xFF000000 | _tools[kind].Rgb));
            ToolKnob.Content = ToolKnobColor;
        }
        else ToolKnob.Content = null;
    }

    /// <summary>Werkzeugknopf: öffnet das Rad über dem Knopf (es rückt so weit nach innen, dass es ganz zu sehen ist).</summary>
    private void OnToolKnob(object s, RoutedEventArgs e)
    {
        FinishInput();
        var center = ToolKnob.TranslatePoint(new Point(ToolKnob.ActualWidth / 2, ToolKnob.ActualHeight / 2), Whiteboard);
        OpenWheel(center);
    }

    /// <summary>Für Tests: Mitte des Werkzeugknopfs.</summary>
    public FrameworkElement ToolKnobButton => ToolKnob;

    /// <summary>Rückgängig und Wiederholen: Knöpfe in Leiste und Werkzeugblock sowie im Rad.</summary>
    private void ShowHistory()
    {
        UndoButton.IsEnabled = DockUndoButton.IsEnabled = _editor.CanUndo;
        RedoButton.IsEnabled = DockRedoButton.IsEnabled = _editor.CanRedo;
        Whiteboard.Wheel.SetHistory(_editor.CanUndo, _editor.CanRedo);
    }

    private void WireToolWheel()
    {
        var wheel = Whiteboard.Wheel;
        wheel.SetColors([.. Colors.Select(c => (c.Argb & 0xFFFFFF, c.Name))]);
        Surface.HoldDetected += OpenWheel;
        wheel.ToolChosen += ChooseFromWheel;
        // Farbe und Stärke gelten sofort für das aktive Werkzeug und werden gespeichert; das Rad bleibt offen.
        wheel.ColorChosen += rgb => ChangeSetting(s => s with { Rgb = rgb });
        wheel.WidthChosen += mm => ChangeSetting(s => s with { WidthMm = mm });
        wheel.CenterTapped += () =>
        {
            Whiteboard.ShowDetails(!Whiteboard.DetailsOpen);
            ShowWheel();
        };
        // X: im Whiteboard Mode zurück zur normalen Ansicht, dort schließt es nur das Rad.
        wheel.CloseTapped += () =>
        {
            if (_whiteboard) LeaveWhiteboard();
            else CloseWheel();
        };
        // Rückgängig und Wiederholen lassen das Rad offen: Man tippt oft mehrmals.
        wheel.UndoTapped += () => { Undo(); ShowWheel(); };
        wheel.RedoTapped += () => { Redo(); ShowWheel(); };
        Whiteboard.Dismissed += CloseWheel;
        Whiteboard.OpacitySlider.ValueChanged += (_, e) => ChangeSetting(t => t with { Opacity = (int)Math.Round(e.NewValue) });
        Whiteboard.PressureSwitch.Checked += (_, _) => ChangeSetting(t => t with { Pressure = true });
        Whiteboard.PressureSwitch.Unchecked += (_, _) => ChangeSetting(t => t with { Pressure = false });
        // Linealschalter: ändert weder Werkzeug noch Einstellungen; Rad und Feld bleiben offen wie bei den übrigen Reglern im Feld.
        Whiteboard.RulerSwitch.Checked += (_, _) => { if (!_showingTool) ShowRuler(true); };
        Whiteboard.RulerSwitch.Unchecked += (_, _) => { if (!_showingTool) ShowRuler(false); };
        Whiteboard.ShapesSwitch.Checked += (_, _) => { if (!_showingTool) SetShapes(true); };
        Whiteboard.ShapesSwitch.Unchecked += (_, _) => { if (!_showingTool) SetShapes(false); };

        // Neben dem Blatt öffnet ein langer Druck das Rad ebenfalls; schreiben kann man dort ohnehin nicht.
        _deskHold.Held += OpenWheel;
        Desk.AddHandler(StylusDownEvent, new StylusDownEventHandler(OnDeskStylusDown), true);
        Desk.AddHandler(StylusMoveEvent, new StylusEventHandler(OnDeskStylusMove), true);
        Desk.AddHandler(StylusUpEvent, new StylusEventHandler((_, _) => _deskHold.Stop()), true);
        // Maus: Rechtsklick öffnet das Rad (nur echte Maus; beim Stift ist das Rechtsklick-Halten von Windows im Modus aus).
        Desk.PreviewMouseRightButtonUp += OnDeskRightClick;
    }

    /// <summary>Kontakte auf dem Blatt wertet die Schreibfläche selbst aus, solche auf dem offenen Rad dessen Ebene,
    /// solche auf einem Griff des Lineals das Lineal (ein ruhig gehaltener Griff öffnet also kein Rad).</summary>
    private bool OnDesk(object source) => source is DependencyObject d && !Surface.IsAncestorOf(d) && d != Surface && !Whiteboard.IsAncestorOf(d) && d != Whiteboard && d != Ruler
        && !WheelDock.IsAncestorOf(d) && d != WheelDock && !InScrollBar(d);

    /// <summary>Bildlaufleisten bedient man mit gehaltenem Stift; dort öffnet ein langer Druck kein Rad.</summary>
    private static bool InScrollBar(DependencyObject d)
    {
        for (var current = d; current is not null; current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is ScrollBar) return true;
        return false;
    }

    private void OnDeskStylusDown(object s, StylusDownEventArgs e)
    {
        if (!WheelAvailable || Whiteboard.IsOpen || e.Inverted || e.StylusDevice?.TabletDevice?.Type != TabletDeviceType.Stylus || !OnDesk(e.OriginalSource)) return;
        _deskHold.Start(e.GetPosition(Whiteboard));
    }

    private void OnDeskStylusMove(object s, StylusEventArgs e)
    {
        if (_deskHold.Armed && !e.InAir) _deskHold.Move(e.GetStylusPoints(Whiteboard).Select(p => new Point(p.X, p.Y)));
    }

    private void OnDeskRightClick(object s, MouseButtonEventArgs e)
    {
        if (!WheelAvailable || e.StylusDevice is not null || Whiteboard.IsOpen) return;
        // Auf dem Werkzeugblock und den Bildlaufleisten bleibt der Rechtsklick, was er ist.
        if (e.OriginalSource is DependencyObject d && (WheelDock.IsAncestorOf(d) || InScrollBar(d))) return;
        FinishInput();
        OpenWheel(e.GetPosition(Whiteboard));
        e.Handled = true;
    }

    /// <summary>Öffnet das Rad möglichst mit der Mitte an dieser Stelle (Koordinaten der Radebene).</summary>
    public void OpenWheel(Point at)
    {
        if (!WheelAvailable || _closed) return;
        CloseMenus();
        // Sechs Werkzeuge im Whiteboard Mode (Entscheidung vom 05.12.2026), acht in der normalen Ansicht ohne Leiste.
        Whiteboard.Wheel.SetTools(_whiteboard ? WheelGeometry.ToolOrder : WheelGeometry.EditorToolOrder);
        Whiteboard.Open(at);
        ShowWheel();
    }

    /// <summary>Tipp neben das Rad: Alle Änderungen sind schon übernommen; das Werkzeug bleibt gewählt.</summary>
    private void CloseWheel()
    {
        if (Whiteboard.IsOpen) Whiteboard.Close();
    }

    private WheelTool CurrentWheelTool()
        => EraserTool.IsChecked == true ? WheelTool.Eraser
            : SelectTool.IsChecked == true ? WheelTool.Lasso
            : HandTool.IsChecked == true ? WheelTool.Hand
            : ObjectTool.IsChecked == true ? WheelTool.Objects
            : CheckedWritingTool() switch
            {
                InkKind.Pencil => WheelTool.Pencil,
                InkKind.Fountain => WheelTool.Fountain,
                InkKind.Highlighter => WheelTool.Highlighter,
                _ => WheelTool.Pen,
            };

    /// <summary>Zeigt im offenen Rad das aktive Werkzeug mit seinen gespeicherten Werten.</summary>
    private void ShowWheel()
    {
        if (Whiteboard is null || !Whiteboard.IsOpen) return;
        var kind = CheckedWritingTool();
        var setting = kind is { } k ? _tools[k] : null;
        Whiteboard.Wheel.Show(CurrentWheelTool(), kind, setting, Whiteboard.DetailsOpen);
        Whiteboard.Wheel.SetHistory(_editor.CanUndo, _editor.CanRedo);
        _showingTool = true;
        try
        {
            Whiteboard.RulerSwitch.IsChecked = Ruler.IsShown;
            Whiteboard.ShapesSwitch.IsChecked = _tools.Shapes;
            // Radierer, Auswählen, Bewegen und Objekte haben keine Einstellungen; ihr Feld zeigt nur Lineal und Formerkennung.
            Whiteboard.ToolRows.Visibility = setting is null ? Visibility.Collapsed : Visibility.Visible;
            if (setting is null)
            {
                Whiteboard.DetailsTitle.Text = ToolWheel.NameOf(CurrentWheelTool()) + ": keine Einstellungen";
                return;
            }
            Whiteboard.DetailsTitle.Text = ToolName(kind!.Value) + ": Deckkraft und Druck";
            Whiteboard.OpacitySlider.Value = setting.Opacity;
            Whiteboard.OpacityText.Text = setting.Opacity + " %";
            Whiteboard.PressureSwitch.IsChecked = setting.Pressure;
        }
        finally { _showingTool = false; }
    }

    /// <summary>Werkzeug antippen wählt es und schließt das Rad. Änderungen am vorigen Werkzeug bleiben bei diesem
    /// (Entscheidung des Nutzers vom 05.12.2026); das neue schreibt mit seinen eigenen Werten.</summary>
    private void ChooseFromWheel(WheelTool tool)
    {
        CloseWheel();
        var button = tool switch
        {
            WheelTool.Eraser => EraserTool,
            WheelTool.Lasso => SelectTool,
            WheelTool.Hand => HandTool,
            WheelTool.Objects => ObjectTool,
            WheelTool.Pencil => PencilTool,
            WheelTool.Fountain => FountainTool,
            WheelTool.Highlighter => HighlighterTool,
            _ => PenTool,
        };
        button.IsChecked = true;
    }

    // --- Lineal (ab 0.16.0) ---
    // Ein Hilfsmittel der Ansicht, kein Notizinhalt: Ein- und Ausblenden ändert keine Datei. Es gilt für die geöffnete Notiz,
    // auf allen Seiten und in beiden Ansichten, und wird nicht gemerkt (nach dem Schließen der Notiz ist es aus).

    public bool IsRulerShown => Ruler.IsShown;

    private void WireRuler()
    {
        Ruler.Attach(Surface);
        Ruler.Changed += () => Surface.Ruler = Ruler.View;
        Ruler.GripPressed += () =>
        {
            CloseMenus();
            Surface.FinishInput();
        };
    }

    /// <summary>Blendet das Lineal ein oder aus. Werkzeug und Einstellungen bleiben, wie sie sind.</summary>
    public void ShowRuler(bool show)
    {
        if (_closed) return;
        if (show) Ruler.Show();
        else Ruler.Hide();
        Surface.Ruler = Ruler.View;
        RulerMenuSwitch.IsChecked = show;
        ShowWheel();
    }

    private void OnRulerMenu(object s, RoutedEventArgs e)
    {
        CloseMenus();
        ShowRuler(!Ruler.IsShown);
    }

    // --- Formerkennung (ab 0.17.0) ---
    // Eine Einstellung wie Farbe und Stärke: gilt für alle Notizen und wird in der Werkzeugdatei gemerkt (anfangs an).

    public bool RecognizesShapes => Surface.RecognizeShapes;

    private void WireShapes()
    {
        Surface.RecognizeShapes = _tools.Shapes;
        ShapesMenuSwitch.IsChecked = _tools.Shapes;
    }

    /// <summary>Schaltet die Formerkennung ein oder aus und merkt sich das. Werkzeug und Lineal bleiben, wie sie sind.</summary>
    public void SetShapes(bool on)
    {
        if (_closed) return;
        Surface.FinishInput();
        _tools.SetShapes(on);
        Surface.RecognizeShapes = on;
        ShapesMenuSwitch.IsChecked = on;
        ShowWheel();
    }

    private void OnShapesMenu(object s, RoutedEventArgs e)
    {
        CloseMenus();
        SetShapes(!_tools.Shapes);
    }

    // --- Handschrift auswählen, kopieren, einfügen ---

    private void ShowSelectionHint()
    {
        var count = Surface.SelectedStrokes.Count;
        CopyButton.IsEnabled = count > 0;
        PasteButton.IsEnabled = !_clipboard.IsEmpty;
        SelectionHint.Text = _selectionMessage ?? (count > 0
            ? $"{Strokes(count)} ausgewählt: im Rahmen ziehen verschiebt. Daneben tippen hebt die Auswahl auf."
            : "Mit dem Stift einen Kreis um Handschrift ziehen. Gewählt wird, was ganz im Kreis liegt.");
    }

    private static string Strokes(int count) => count == 1 ? "1 Strich" : $"{count} Striche";

    private void OnCopyInk(object s, RoutedEventArgs e) => CopySelection();

    public void CopySelection()
    {
        FinishInput();
        var strokes = Surface.SelectedStrokes;
        if (strokes.Count == 0) return;
        _clipboard.Copy(strokes);
        _selectionMessage = $"{Strokes(strokes.Count)} kopiert. „Einfügen“ setzt die Kopie hier, auf einer anderen Seite oder in einer anderen Notiz ein.";
        ShowSelectionHint();
    }

    private void OnPasteInk(object s, RoutedEventArgs e) => PasteInk();

    /// <summary>Setzt die Kopie in die Mitte des sichtbaren Blattbereichs, ganz auf der Seite, und wählt sie aus.
    /// Ist sie größer als die Seite, wird sie passend verkleinert und ein Hinweis erscheint (ab 0.15.0).</summary>
    public void PasteInk()
    {
        FinishInput();
        var page = Note.Pages[_page];
        var area = VisibleArea(smallest: 1) ?? new ObjectBounds(0, 0, page.Width, page.Height);
        var shrinks = !_clipboard.IsEmpty && !_clipboard.FitsOn(page);
        if (_clipboard.PlaceOn(page, area.X + area.Width / 2, area.Y + area.Height / 2) is not { } copy) return;
        _editor.AddStrokes(page, copy);
        SelectTool.IsChecked = true;
        Surface.SelectStrokes(copy.Select(c => c.Id));
        ShowHistory();
        if (!shrinks) return;
        _selectionMessage = "Die Kopie war größer als diese Seite und wurde verkleinert eingefügt.";
        ShowSelectionHint();
    }

    private void ShowObjectHint()
    {
        var hasSelection = Surface.SelectedObjectId is not null;
        var cropping = Surface.IsCropping;
        DeleteObjectButton.IsEnabled = hasSelection;
        DeleteObjectButton.Visibility = cropping ? Visibility.Collapsed : Visibility.Visible;
        CropButton.Visibility = !cropping && Surface.SelectedObjectIsImage ? Visibility.Visible : Visibility.Collapsed;
        CropApplyButton.Visibility = CropCancelButton.Visibility = CropWholeButton.Visibility = cropping ? Visibility.Visible : Visibility.Collapsed;
        ObjectHint.Text = cropping
            ? "Zuschneiden: Griffe an Ecken und Kanten ziehen, in der Mitte ziehen verschiebt den Ausschnitt. Ausgeblendetes bleibt erhalten."
            : Surface.SelectedObjectIsImage
                ? $"Bild gewählt ({Math.Round(Surface.SelectedObjectRotation ?? 0) % 360}°): ziehen verschiebt, Ecken ändern die Größe, der runde Griff dreht (rastet bei 0°, 90°, 180°, 270° ein)."
                : hasSelection
                    ? "Objekt gewählt: ziehen verschiebt, Ecken ändern die Größe. Zum Schreiben „Stift“ wählen."
                    : Surface.Page?.Objects.IsEmpty == false
                        ? "Objekt antippen, um es auszuwählen. Zum Schreiben „Stift“ wählen."
                        : "Auf diesem Blatt gibt es noch keine Objekte. Über „Einfügen“ kommen welche dazu.";
        // Beim Zuschneiden braucht der Rahmen das ganze Bild, danach wieder den Ausschnitt.
        if (Surface.Page is not null && ObjectsNeedPicture()) ScheduleRender();
    }

    // --- Bilder zuschneiden (ab 0.14.0) ---

    private void OnCrop(object s, RoutedEventArgs e)
    {
        if (Surface.SelectedObject is not { Source.Kind: BackgroundKind.Image } image) return;
        (int, int)? pixels = null;
        try { pixels = _renderer.ImageSize(Note.Id, image.Source); }
        catch (Exception ex) when (ex is RandnotizException or System.IO.IOException) { /* ohne Bildpunkte geht es auch, nur ohne Einrasten auf ganze Punkte */ }
        Surface.BeginCrop(pixels);
    }

    private void OnCropApply(object s, RoutedEventArgs e) => Surface.ApplyCrop();
    private void OnCropCancel(object s, RoutedEventArgs e) => Surface.CancelCrop();
    private void OnCropWhole(object s, RoutedEventArgs e) => Surface.ShowWholeImage();

    private void OnDeleteObject(object s, RoutedEventArgs e) => DeleteSelectedObject();

    private void DeleteSelectedObject()
    {
        FinishInput();
        Surface.DeleteSelectedObject();
    }

    private void OnUndo(object s, RoutedEventArgs e) => Undo();

    public void Undo()
    {
        FinishInput();
        // Während des Zuschneidens nimmt Rückgängig nur das Zuschneiden zurück; frühere Schritte bleiben.
        if (Surface.IsCropping)
        {
            Surface.CancelCrop();
            return;
        }
        Surface.ClearSelection();
        if (_editor.Undo() is { } page && page != Surface.Page) ShowPage(Note.Pages.IndexOf(page));
        ShowHistory();
    }

    private void OnRedo(object s, RoutedEventArgs e) => Redo();

    /// <summary>Holt den zuletzt zurückgenommenen Schritt wieder (ab 0.20.0) und zeigt seine Seite. Während des Zuschneidens nichts.</summary>
    public void Redo()
    {
        FinishInput();
        if (Surface.IsCropping) return;
        Surface.ClearSelection();
        if (_editor.Redo() is { } page && page != Surface.Page) ShowPage(Note.Pages.IndexOf(page));
        ShowHistory();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        HandleKey(e);
    }

    /// <summary>Tasten der Notizansicht. Das Hauptfenster reicht sie auch weiter, wenn kein Element den Tastaturfokus hat
    /// (etwa im Whiteboard Mode, der den Fokus abgibt); sonst käme Esc hier nie an.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Surface.CancelCrop();
            CloseWheel();
            CloseMenus();
            Surface.ClearSelection();
        }
        if (e.Key == Key.Delete && Surface.Tool == InkTool.Objects && !TitleBox.IsKeyboardFocused)
        {
            DeleteSelectedObject();
            e.Handled = true;
            return;
        }
        if (TitleBox.IsKeyboardFocused) return;
        // Strg+Z: Rückgängig; Strg+Y oder Strg+Umschalt+Z: Wiederholen (ab 0.20.0)
        var redo = e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control
            || e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        if (redo) Redo();
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) Undo();
        else return;
        e.Handled = true;
    }

    private void OnTitleDone(object s, RoutedEventArgs e)
    {
        CommitTitle();
        TitleBox.Text = Note.Title;
    }

    private void OnTitleKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Scroller.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    private void OnBack(object s, RoutedEventArgs e) => BackRequested?.Invoke();

    private void OnImport(object s, RoutedEventArgs e)
    {
        CloseMenus();
        ImportRequested?.Invoke();
    }

    private void OnPlace(object s, RoutedEventArgs e)
    {
        CloseMenus();
        PlaceRequested?.Invoke();
    }

    // Hat die Notiz ein Papiermuster, fragt ein kleines Menü „mit“ oder „ohne“. Sonst gibt es nichts zu fragen.
    private void OnExport(object s, RoutedEventArgs e)
    {
        if (Note.Pages.Any(p => PaperDrawing.For(p) != PaperDrawing.Empty)) ToggleMenu(ExportMenu);
        else ExportRequested?.Invoke(true);
    }

    private void OnExportWithPaper(object s, RoutedEventArgs e) { CloseMenus(); ExportRequested?.Invoke(true); }
    private void OnExportWithoutPaper(object s, RoutedEventArgs e) { CloseMenus(); ExportRequested?.Invoke(false); }

    /// <summary>Neue leere Seite mit Muster und Abstand der angezeigten Seite.</summary>
    private void OnAddPage(object s, RoutedEventArgs e)
    {
        CloseMenus();
        InsertAfterCurrent([NotePage.Blank(Note.Pages[_page].Paper)]);
    }

    // --- Papier ---

    private void OnPaperMenu(object s, RoutedEventArgs e)
    {
        ShowPaper();
        ToggleMenu(PaperMenu);
    }

    private RadioButton PaperButtonFor(PaperKind kind) => kind switch
    {
        PaperKind.Lined => PaperLined,
        PaperKind.Grid => PaperGrid,
        PaperKind.Dots => PaperDots,
        _ => PaperNone,
    };

    /// <summary>Zeigt Muster und Abstand der angezeigten Seite im Papiermenü.</summary>
    private void ShowPaper()
    {
        var page = Note.Pages[_page];
        var paper = page.Paper;
        var imported = page.Background is not null;
        _showingPaper = true;
        try
        {
            PaperMenuTitle.Text = $"Papier von Seite {_page + 1}";
            PaperChoices.IsEnabled = !imported;
            foreach (var kind in Enum.GetValues<PaperKind>()) PaperButtonFor(kind).IsChecked = !imported && paper.Kind == kind;
            SpacingPanel.Visibility = imported || paper.Kind == PaperKind.None ? Visibility.Collapsed : Visibility.Visible;
            SpacingLabel.Text = paper.Kind switch { PaperKind.Grid => "Kästchengröße", PaperKind.Dots => "Punktabstand", _ => "Zeilenabstand" };
            SpacingSlider.Value = paper.SpacingMm;
            SpacingText.Text = paper.SpacingMm.ToString("0.0", German) + " mm";
            SpacingDown.IsEnabled = paper.SpacingMm > PaperPattern.MinSpacingMm;
            SpacingUp.IsEnabled = paper.SpacingMm < PaperPattern.MaxSpacingMm;
            PaperHint.Text = imported
                ? "Importierte PDF- und Bildseiten haben kein Papiermuster."
                : "Neue leere Seiten übernehmen Muster und Abstand dieser Seite.";
        }
        finally { _showingPaper = false; }
    }

    /// <summary>Ein Muster ist eine fertige Auswahl und schließt das Menü, wie Farben im Stiftmenü.</summary>
    private void OnPaperKind(object s, RoutedEventArgs e)
    {
        var kind = Enum.GetValues<PaperKind>().First(k => PaperButtonFor(k) == s);
        var page = Note.Pages[_page];
        _editor.SetPaper(page, page.Paper with { Kind = kind });
        CloseMenus();
    }

    // Abstand ändern lässt das Menü offen: man probiert oft mehrere Werte nacheinander.
    private void OnSpacing(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        // Während InitializeComponent gibt es den Editor noch nicht.
        if (!_showingPaper && _editor is not null) SetSpacing(e.NewValue);
    }

    private void OnSpacingDown(object s, RoutedEventArgs e) => SetSpacing(Note.Pages[_page].Paper.SpacingMm - PaperPattern.SpacingStepMm);
    private void OnSpacingUp(object s, RoutedEventArgs e) => SetSpacing(Note.Pages[_page].Paper.SpacingMm + PaperPattern.SpacingStepMm);

    /// <summary>Ändert nur das Muster; Striche und Objekte bleiben, wo sie sind.</summary>
    private void SetSpacing(double mm)
    {
        var page = Note.Pages[_page];
        _editor.SetPaper(page, page.Paper.WithSpacing(mm));
        ShowPaper();
    }

    // Jeder Eintrag im Ansichtsmenü ist eine fertige Auswahl und schließt das Menü.
    private void OnZoomIn(object s, RoutedEventArgs e) { CloseMenus(); _fit = Fit.Free; SetZoom(_zoom * 1.25); }
    private void OnZoomOut(object s, RoutedEventArgs e) { CloseMenus(); _fit = Fit.Free; SetZoom(_zoom / 1.25); }
    private void OnFitPage(object s, RoutedEventArgs e) { CloseMenus(); _fit = Fit.Page; ApplyFit(); }
    private void OnFitWidth(object s, RoutedEventArgs e) { CloseMenus(); _fit = Fit.Width; ApplyFit(); }
    private void OnScrollerSize(object s, SizeChangedEventArgs e) => ApplyFit();
}

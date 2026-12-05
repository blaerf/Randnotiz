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
    /// <summary>Gemerkte Lage der schwebenden Leiste; gehört wie die Werkzeuge zum Gerät.</summary>
    private readonly WhiteboardSettings _whiteboardSettings;
    private bool _whiteboard;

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

    public EditorView(NoteStore store, Note note, ToolSettings tools, InkClipboard clipboard, WhiteboardSettings whiteboard)
    {
        InitializeComponent();
        _tools = tools;
        _whiteboardSettings = whiteboard;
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
            UndoButton.IsEnabled = _editor.CanUndo;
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
        Surface.GestureEnded += () => UndoButton.IsEnabled = _editor.CanUndo;
        Surface.PanRequested += d =>
        {
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - d.X);
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - d.Y);
        };
        Surface.ViewportElement = Scroller;
        Whiteboard.Bar.ToolTapped += OnWhiteboardTool;
        Whiteboard.Bar.ArrowTapped += OnWhiteboardArrow;
        Whiteboard.Bar.CloseRequested += LeaveWhiteboard;
        Whiteboard.DragStarted += CloseMenus;
        Whiteboard.CollapsedChanged += CloseMenus;
        Whiteboard.StateChosen += state => _whiteboardSettings.Save(state);

        TitleBox.Text = note.Title;
        CreateSwatches();
        RememberMenuClosing();
        ToolButton(_tools.Current).IsChecked = true; // wählt über OnTool auch die gemerkten Einstellungen
        ListPages();
        Loaded += (_, _) => ApplyFit();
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
            Whiteboard.Bar.ShowSaveProblem(false);
            if (_saver.IsDirty) _saveTimer.Start();
            else Status.Text = "Gespeichert";
            return !_saver.IsDirty;
        }
        catch (Exception e)
        {
            _saveFailed = true;
            Whiteboard.Bar.ShowSaveProblem(true); // im Whiteboard Mode ist die Statuszeile ausgeblendet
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

    private void OnPageFirst(object s, RoutedEventArgs e) => MoveCurrentPage(0);
    private void OnPageUp(object s, RoutedEventArgs e) => MoveCurrentPage(_page - 1);
    private void OnPageDown(object s, RoutedEventArgs e) => MoveCurrentPage(_page + 1);
    private void OnPageLast(object s, RoutedEventArgs e) => MoveCurrentPage(Note.Pages.Count - 1);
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
        UndoButton.IsEnabled = _editor.CanUndo;
        ShowPage(Math.Min(index, Note.Pages.Count - 1));
        TrashHint.Text = replacement is null
            ? $"Seite {entry.PageNumber} liegt im Papierkorb. Wiederherstellen: Übersicht › Papierkorb."
            : "Die Seite liegt im Papierkorb. Die Notiz hat dafür eine neue leere Seite. Wiederherstellen: Übersicht › Papierkorb.";
        TrashBar.Visibility = Visibility.Visible;
    }

    private void OnHideTrashHint(object s, RoutedEventArgs e) => TrashBar.Visibility = Visibility.Collapsed;

    /// <summary>Stellt die angezeigte Seite an eine neue Stelle; sie bleibt angezeigt.
    /// Am Rand (etwa „Hoch“ auf der ersten Seite) ändert sich nichts; die Knöpfe sind dort ohnehin gesperrt.</summary>
    public void MoveCurrentPage(int newIndex)
    {
        FinishInput(); // ein Strich, der gerade entsteht, gehört noch zu dieser Seite
        CloseMenus();
        _editor.MovePage(Note.Pages[_page], newIndex);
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

    /// <summary>Überschrift und gesperrte Randknöpfe. Ein gesperrter Knopf sagt im Hinweis, warum.</summary>
    private void ShowPageActions()
    {
        var count = Note.Pages.Count;
        var number = _page + 1;
        PageActionsTitle.Text = $"Seite {number} von {count}";
        var isFirst = _page == 0;
        var isLast = _page == count - 1;
        PageFirstButton.IsEnabled = PageUpButton.IsEnabled = !isFirst;
        PageDownButton.IsEnabled = PageLastButton.IsEnabled = !isLast;
        var alone = count == 1 ? "Die Notiz hat nur diese eine Seite." : null;
        PageFirstButton.ToolTip = alone ?? (isFirst ? "Diese Seite steht schon am Anfang." : $"Seite {number} an den Anfang stellen");
        PageUpButton.ToolTip = alone ?? (isFirst ? "Diese Seite steht schon am Anfang." : $"Seite {number} eine Stelle nach oben");
        PageDownButton.ToolTip = alone ?? (isLast ? "Diese Seite steht schon am Ende." : $"Seite {number} eine Stelle nach unten");
        PageLastButton.ToolTip = alone ?? (isLast ? "Diese Seite steht schon am Ende." : $"Seite {number} ans Ende stellen");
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
        double byWidth = (w - 70) / p.Width, byHeight = (h - 38) / p.Height;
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
            foreach (var pageObject in page.Objects)
            {
                var pixelWidth = PixelWidth(pageObject);
                if (!Surface.ObjectNeedsPicture(pageObject.Id, pixelWidth)) continue;
                var (width, height) = (pageObject.Bounds.Width, pageObject.Bounds.Height);
                var picture = await Task.Run(() => Bitmaps.Create(_renderer.Render(Note.Id, pageObject.Source, width, height, scale)));
                if (version != _renderVersion || _closed) return;
                Surface.SetObjectPicture(pageObject.Id, picture, pixelWidth);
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

    private bool ObjectsNeedPicture() => Surface.Page!.Objects.Any(o => Surface.ObjectNeedsPicture(o.Id, PixelWidth(o)));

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
            Whiteboard.Bar.ShowColor(kind, setting.Argb);
            foreach (RadioButton swatch in Swatches.Children) swatch.IsChecked = (uint)swatch.Tag == setting.Rgb;
            WidthSlider.Minimum = range.MinWidthMm;
            WidthSlider.Maximum = range.MaxWidthMm;
            WidthSlider.Value = setting.WidthMm;
            OpacitySlider.Value = setting.Opacity;
            PressureSwitch.IsChecked = setting.Pressure;
            ShowValues(setting);
        }
        finally { _showingTool = false; }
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
        Whiteboard.Bar.ShowColor(kind, setting.Argb);
        ShowValues(setting);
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
        Whiteboard.Bar.Select(writing);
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

    // --- Whiteboard Mode (ab 0.11.0) ---
    // Nur eine andere Ansicht derselben Notiz: Seite, Maße, Striche, Objekte und Vorlagen bleiben unverändert.
    // Das Blatt passt sich wie sonst an die nun größere Fläche an; außerhalb des Blatts wird nicht geschrieben.

    private void OnWhiteboard(object s, RoutedEventArgs e) => EnterWhiteboard();

    public void EnterWhiteboard()
    {
        if (_whiteboard || _closed) return;
        FinishInput();
        CommitTitle();
        CloseMenus();
        _whiteboard = true;
        // Die Leiste kennt nur die vier Schreibwerkzeuge. War ein anderes gewählt, gilt das zuletzt benutzte Schreibwerkzeug.
        if (CheckedWritingTool() is null) ToolButton(_tools.Current).IsChecked = true;
        if (TitleBox.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        Header.Visibility = Visibility.Collapsed;
        Sidebar.Visibility = Visibility.Collapsed;
        ShowHintBars();
        foreach (var kind in Enum.GetValues<InkKind>()) Whiteboard.Bar.ShowColor(kind, _tools[kind].Argb);
        Whiteboard.Bar.Select(CheckedWritingTool());
        Whiteboard.Bar.ShowSaveProblem(_saveFailed);
        Whiteboard.Visibility = Visibility.Visible;
        Whiteboard.Restore(_whiteboardSettings.Bar);
        WhiteboardChanged?.Invoke(true);
    }

    /// <summary>Zurück zur normalen Ansicht derselben Notiz und Seite. Ein Strich, der gerade entsteht, wird noch übernommen.</summary>
    public void LeaveWhiteboard()
    {
        if (!_whiteboard) return;
        FinishInput();
        CloseMenus();
        _whiteboard = false;
        Whiteboard.Visibility = Visibility.Collapsed;
        Header.Visibility = Visibility.Visible;
        Sidebar.Visibility = Visibility.Visible;
        ShowHintBars();
        if (CheckedWritingTool() is { } kind) PlacePenMenu(kind);
        SelectInPageList();
        ShowPageActions();
        WhiteboardChanged?.Invoke(false);
    }

    /// <summary>Das Einstellungsmenü hängt am Werkzeugknopf; im Whiteboard Mode am Feld der Leiste, zur Bildschirmmitte hin.</summary>
    private void PlacePenMenu(InkKind kind)
    {
        if (!_whiteboard)
        {
            PenMenu.PlacementTarget = ToolButton(kind);
            PenMenu.Placement = PlacementMode.Bottom;
            return;
        }
        PenMenu.PlacementTarget = Whiteboard.Bar.FieldFor(kind);
        PenMenu.Placement = Whiteboard.Dock switch
        {
            BarDock.Bottom => PlacementMode.Top,
            BarDock.Left => PlacementMode.Right,
            BarDock.Right => PlacementMode.Left,
            _ => PlacementMode.Bottom,
        };
    }

    /// <summary>Wie in der normalen Leiste: Der erste Tipp wählt das Werkzeug, der zweite öffnet seine Einstellungen.</summary>
    private void OnWhiteboardTool(InkKind kind)
    {
        if (CheckedWritingTool() == kind)
        {
            PlacePenMenu(kind);
            ToggleMenu(PenMenu);
            return;
        }
        CloseMenus();
        ToolButton(kind).IsChecked = true;
    }

    /// <summary>Der Pfeil öffnet die Einstellungen sofort, auch für ein noch nicht gewähltes Werkzeug (und wählt es dabei).</summary>
    private void OnWhiteboardArrow(InkKind kind)
    {
        PlacePenMenu(kind);
        if (CheckedWritingTool() == kind)
        {
            ToggleMenu(PenMenu);
            return;
        }
        // Derselbe Tipp hat das Menü eines anderen Werkzeugs vielleicht gerade geschlossen; dieses hier soll trotzdem aufgehen.
        CloseMenus();
        ToolButton(kind).IsChecked = true;
        PenMenu.IsOpen = true;
        Surface.MenuOpen = true;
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
    /// Ist sie größer als die Seite, wird nichts eingefügt (Entscheidung „Am Rand anhalten“).</summary>
    public void PasteInk()
    {
        FinishInput();
        var page = Note.Pages[_page];
        var area = VisibleArea(smallest: 1) ?? new ObjectBounds(0, 0, page.Width, page.Height);
        if (_clipboard.PlaceOn(page, area.X + area.Width / 2, area.Y + area.Height / 2) is not { } copy)
        {
            if (_clipboard.IsEmpty) return;
            Surface.ClearSelection();
            _selectionMessage = "Die Kopie ist größer als diese Seite und wurde nicht eingefügt.";
            ShowSelectionHint();
            return;
        }
        _editor.AddStrokes(page, copy);
        SelectTool.IsChecked = true;
        Surface.SelectStrokes(copy.Select(c => c.Id));
        UndoButton.IsEnabled = _editor.CanUndo;
    }

    private void ShowObjectHint()
    {
        var hasSelection = Surface.SelectedObjectId is not null;
        DeleteObjectButton.IsEnabled = hasSelection;
        ObjectHint.Text = hasSelection
            ? "Objekt gewählt: ziehen verschiebt, Ecken ändern die Größe. Zum Schreiben „Stift“ wählen."
            : Surface.Page?.Objects.IsEmpty == false
                ? "Objekt antippen, um es auszuwählen. Zum Schreiben „Stift“ wählen."
                : "Auf diesem Blatt gibt es noch keine Objekte. Über „Einfügen“ kommen welche dazu.";
    }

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
        Surface.ClearSelection();
        if (_editor.Undo() is { } page && page != Surface.Page) ShowPage(Note.Pages.IndexOf(page));
        UndoButton.IsEnabled = _editor.CanUndo;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            CloseMenus();
            Surface.ClearSelection();
        }
        if (e.Key == Key.Delete && Surface.Tool == InkTool.Objects && !TitleBox.IsKeyboardFocused)
        {
            DeleteSelectedObject();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control || TitleBox.IsKeyboardFocused) return;
        Undo();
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
                ? "Importierte PDF- und Bildseiten haben kein Papiermuster. Es läge ganz unter der importierten Seite."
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

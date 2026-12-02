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
    private int _page, _renderVersion;
    private double _zoom = 1;
    private Fit _fit = Fit.Page;
    private bool _closed, _saveFailed, _penWasChosen, _updatingPageList;

    public event Action? BackRequested, ImportRequested, ExportRequested;
    public Note Note => _editor.Note;
    public int PageIndex => _page;
    public bool IsClosed => _closed;
    public bool BackgroundReady { get; private set; }

    public EditorView(NoteStore store, Note note)
    {
        InitializeComponent();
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
            if (page == Surface.Page) Surface.Refresh();
            if (PageItems.FirstOrDefault(i => i.Page == page) is { } item) _previews.PageChanged(item);
        };
        Surface.Editor = _editor;
        Surface.GestureStarted += CloseMenus;
        Surface.GestureEnded += () => UndoButton.IsEnabled = _editor.CanUndo;
        Surface.PanRequested += d =>
        {
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - d.X);
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - d.Y);
        };
        Surface.ViewportElement = Scroller;

        TitleBox.Text = note.Title;
        CreateSwatches();
        ApplyWidth();
        RememberMenuClosing();
        ListPages();
        Loaded += (_, _) => ApplyFit();
        Unloaded += (_, _) => Close();
        ShowPage(0);
    }

    // --- Speichern ---

    public async Task<bool> SaveAsync()
    {
        _saveTimer.Stop();
        CommitTitle();
        _saveTimer.Stop();
        try
        {
            await _saver.SaveAsync();
            _saveFailed = false;
            if (_saver.IsDirty) _saveTimer.Start();
            else Status.Text = "Gespeichert";
            return !_saver.IsDirty;
        }
        catch (Exception e)
        {
            _saveFailed = true;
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
        BackgroundReady = false;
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
        var scale = _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
        try
        {
            var r = await Task.Run(() => _renderer.Render(Note.Id, page, scale));
            if (version != _renderVersion || _closed) return;
            if (r is not null)
            {
                Surface.Background = new ImageBrush(Bitmaps.Create(r)) { Stretch = Stretch.Fill };
            }
            BackgroundReady = true;
        }
        catch (Exception e)
        {
            if (version == _renderVersion && !_closed) Status.Text = "Vorlage nicht lesbar: " + e.Message;
        }
    }

    // --- Bedienung ---

    private void CreateSwatches()
    {
        foreach (var (argb, name) in Colors)
        {
            var swatch = new RadioButton
            {
                GroupName = "Color", Style = (Style)FindResource("Swatch"), ToolTip = name,
                Background = new SolidColorBrush(InkSurface.ToColor(argb)),
            };
            AutomationProperties.SetName(swatch, name);
            swatch.Checked += (_, _) => Surface.Argb = argb;
            Swatches.Children.Add(swatch);
        }
        ((RadioButton)Swatches.Children[0]).IsChecked = true;
    }

    private void ApplyWidth()
    {
        Surface.StrokeWidth = (float)(WidthSlider.Value * UnitsPerMillimeter);
        WidthText.Text = WidthSlider.Value.ToString("0.0", German) + " mm";
    }

    private void OnWidth(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidthText is not null && Surface is not null) ApplyWidth(); // nicht während InitializeComponent
    }

    private void OnPressure(object s, RoutedEventArgs e)
    {
        if (Surface is not null) Surface.UsePressure = PressureSwitch.IsChecked == true;
    }

    // --- Menüs ---

    private Popup[] Menus => [PenMenu, InsertMenu, MoreMenu];

    /// <summary>Popup.Closed kommt verzögert und damit zu spät für denselben Tipp; IsOpen ändert sich sofort.</summary>
    private void RememberMenuClosing()
    {
        var isOpen = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup));
        foreach (var menu in Menus)
            isOpen.AddValueChanged(menu, (_, _) => { if (!menu.IsOpen) _menuClosed[menu] = DateTime.UtcNow; });
    }

    private void CloseMenus()
    {
        foreach (var menu in Menus) menu.IsOpen = false;
    }

    /// <summary>Öffnet ein Menü. Hat derselbe Tipp es gerade geschlossen, bleibt es zu.</summary>
    private void ToggleMenu(Popup menu)
    {
        var justClosed = _menuClosed.TryGetValue(menu, out var closed) && DateTime.UtcNow - closed < TimeSpan.FromMilliseconds(500);
        var open = !menu.IsOpen && !justClosed;
        CloseMenus();
        menu.IsOpen = open;
    }

    private void OnInsertMenu(object s, RoutedEventArgs e) => ToggleMenu(InsertMenu);
    private void OnMoreMenu(object s, RoutedEventArgs e) => ToggleMenu(MoreMenu);

    // Der erste Tipp wählt den Stift, der zweite öffnet seine Einstellungen.
    private void OnPenPress(object s, MouseButtonEventArgs e) => _penWasChosen = PenTool.IsChecked == true;

    private void OnPenClick(object s, RoutedEventArgs e)
    {
        if (_penWasChosen) ToggleMenu(PenMenu);
        _penWasChosen = true;
    }

    private void OnTool(object s, RoutedEventArgs e)
    {
        if (Surface is null) return; // während InitializeComponent
        Surface.Tool = EraserTool.IsChecked == true ? InkTool.Eraser : HandTool.IsChecked == true ? InkTool.Hand : InkTool.Pen;
    }

    private void OnUndo(object s, RoutedEventArgs e) => Undo();

    public void Undo()
    {
        FinishInput();
        if (_editor.Undo() is { } page && page != Surface.Page) ShowPage(Note.Pages.IndexOf(page));
        UndoButton.IsEnabled = _editor.CanUndo;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape) CloseMenus();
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

    private void OnExport(object s, RoutedEventArgs e) => ExportRequested?.Invoke();

    private void OnAddPage(object s, RoutedEventArgs e)
    {
        CloseMenus();
        InsertAfterCurrent([new NotePage()]);
    }

    private void OnZoomIn(object s, RoutedEventArgs e) { _fit = Fit.Free; SetZoom(_zoom * 1.25); }
    private void OnZoomOut(object s, RoutedEventArgs e) { _fit = Fit.Free; SetZoom(_zoom / 1.25); }
    private void OnFitPage(object s, RoutedEventArgs e) { _fit = Fit.Page; ApplyFit(); }
    private void OnFitWidth(object s, RoutedEventArgs e) { _fit = Fit.Width; ApplyFit(); }
    private void OnScrollerSize(object s, SizeChangedEventArgs e) => ApplyFit();
}

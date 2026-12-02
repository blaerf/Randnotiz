using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Randnotiz.Core;

namespace Randnotiz.App;

public partial class EditorView : UserControl
{
    private static readonly uint[] Colors = [0xFF000000, 0xFF1D4ED8, 0xFFC81E1E, 0xFF15803D, 0xFF7E22CE, 0xFFD9480F];
    private static readonly float[] Widths = [1, 1.5f, 2, 3, 4, 6, 8, 12, 18];

    private enum Fit { Page, Width, Free }

    private readonly NoteEditor _editor;
    private readonly AutoSaver _saver;
    private readonly BackgroundRenderer _renderer;
    private readonly DispatcherTimer _saveTimer, _renderTimer;
    private int _page, _width = 2, _renderVersion;
    private double _zoom = 1;
    private Fit _fit = Fit.Page;
    private bool _closed, _saveFailed;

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
            if (page is not null && page == Surface.Page) Surface.Refresh();
        };
        Surface.Editor = _editor;
        Surface.GestureEnded += () => UndoButton.IsEnabled = _editor.CanUndo;
        Surface.PanRequested += d =>
        {
            Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - d.X);
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - d.Y);
        };
        Surface.ViewportElement = Scroller;

        TitleBox.Text = note.Title;
        foreach (var c in Colors)
        {
            var swatch = new RadioButton { GroupName = "Color", Style = (Style)FindResource("Swatch"), Background = new SolidColorBrush(InkSurface.ToColor(c)) };
            swatch.Checked += (_, _) => { Surface.Argb = c; PenTool.IsChecked = true; ShowWidth(); };
            Swatches.Children.Add(swatch);
        }
        ((RadioButton)Swatches.Children[0]).IsChecked = true;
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
        PageText.Text = $"Seite {_page + 1} von {Note.Pages.Count}";
        PrevButton.IsEnabled = _page > 0;
        NextButton.IsEnabled = _page < Note.Pages.Count - 1;
        BackgroundReady = false;
        Scroller.ScrollToTop();
        ApplyFit();
        ScheduleRender();
    }

    public void InsertAfterCurrent(IReadOnlyList<NotePage> pages)
    {
        FinishInput();
        _editor.InsertPages(_page + 1, pages);
        ShowPage(_page + 1);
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
                var bmp = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, r.Bgra, r.Stride);
                bmp.Freeze();
                Surface.Background = new ImageBrush(bmp) { Stretch = Stretch.Fill };
            }
            BackgroundReady = true;
        }
        catch (Exception e)
        {
            if (version == _renderVersion && !_closed) Status.Text = "Vorlage nicht lesbar: " + e.Message;
        }
    }

    // --- Bedienung ---

    private void ShowWidth()
    {
        Surface.StrokeWidth = Widths[_width];
        WidthText.Text = Widths[_width].ToString("0.#") + " px";
        WidthDot.Width = WidthDot.Height = Widths[_width];
        WidthDot.Fill = new SolidColorBrush(InkSurface.ToColor(Surface.Argb));
    }

    private void ChangeWidth(int delta)
    {
        _width = Math.Clamp(_width + delta, 0, Widths.Length - 1);
        ShowWidth();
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
    private void OnImport(object s, RoutedEventArgs e) => ImportRequested?.Invoke();
    private void OnExport(object s, RoutedEventArgs e) => ExportRequested?.Invoke();
    private void OnThinner(object s, RoutedEventArgs e) => ChangeWidth(-1);
    private void OnThicker(object s, RoutedEventArgs e) => ChangeWidth(1);
    private void OnPrev(object s, RoutedEventArgs e) => ShowPage(_page - 1);
    private void OnNext(object s, RoutedEventArgs e) => ShowPage(_page + 1);
    private void OnAddPage(object s, RoutedEventArgs e) => InsertAfterCurrent([new NotePage()]);
    private void OnZoomIn(object s, RoutedEventArgs e) { _fit = Fit.Free; SetZoom(_zoom * 1.25); }
    private void OnZoomOut(object s, RoutedEventArgs e) { _fit = Fit.Free; SetZoom(_zoom / 1.25); }
    private void OnFitPage(object s, RoutedEventArgs e) { _fit = Fit.Page; ApplyFit(); }
    private void OnFitWidth(object s, RoutedEventArgs e) { _fit = Fit.Width; ApplyFit(); }
    private void OnScrollerSize(object s, SizeChangedEventArgs e) => ApplyFit();
}

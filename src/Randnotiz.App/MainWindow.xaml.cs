using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Randnotiz.Core;

namespace Randnotiz.App;

public enum FlushResult { NothingOpen, Saved, Failed }

public partial class MainWindow : Window
{
    private readonly NoteStore _store;
    /// <summary>Gemerkte Werkzeugeinstellungen; liegen neben den Notizen, gehören aber zu diesem Gerät und nicht in die Sicherung.</summary>
    private readonly ToolSettings _tools;
    private readonly FolderStore _folders;
    private readonly Trash _trash;
    /// <summary>Fensterzustand vor dem Whiteboard Mode; null, solange er nicht aktiv ist.</summary>
    private (WindowState State, WindowStyle Style, ResizeMode Resize)? _beforeWhiteboard;
    /// <summary>Kopierte Handschrift für alle Notizen dieses Programmlaufs.</summary>
    private readonly InkClipboard _clipboard = new();
    private readonly BrowseView _browse;
    private Task<bool> _leaveTask = Task.FromResult(true);
    private CancellationTokenSource? _busyStop;
    private bool _closeNow, _busy, _leaving, _exitQueued;

    public EditorView? Editor => Host.Content as EditorView;
    public PagePicker? Picker => PickerHost.Content as PagePicker;
    public LibraryView? Library => (Host.Content as BrowseView)?.Library;

    public BackupFlow Backup { get; }
    public ExportFlow Export { get; }
    public TrashFlow TrashActions { get; }
    public BrowseView Browse => _browse;

    public MainWindow(NoteStore store)
    {
        KeyboardFocusFrame.Enable();
        TouchKeyboard.Register();
        InitializeComponent();
        _store = store;
        _tools = new ToolSettings(Path.Combine(store.Root, "werkzeuge.json"));
        _folders = new FolderStore(store);
        _trash = new Trash(store);
        _browse = new BrowseView(store, _folders, _trash, _tools);
        _browse.Library.NewRequested += CreateNote;
        _browse.Library.ImportRequested += async () => { if (PickImport() is { } file) await ImportAsNoteAsync(file); };
        _browse.Library.OpenRequested += OpenNote;
        Backup = new BackupFlow(this, store, _folders, _browse);
        _browse.BackupRequested += async () => await Backup.BackupAsync();
        _browse.RestoreRequested += async () => await Backup.RestoreAsync();
        Export = new ExportFlow(this, store, _browse);
        _browse.Library.ExportRequested += async notes => await Export.ExportAsync(notes);
        TrashActions = new TrashFlow(this, _trash, _folders, _browse);
        _browse.TrashView.RestoreRequested += async item => await TrashActions.RestoreAsync(item);
        _browse.TrashView.DeleteRequested += async item => await TrashActions.DeleteAsync(item);
        _browse.TrashView.EmptyRequested += async items => await TrashActions.EmptyAsync(items);
        ShowLibrary();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TitleBar.SetColors(this, (SolidColorBrush)FindResource("Frame"), (SolidColorBrush)FindResource("Ink"));
    }

    /// <summary>Ohne Tastaturfokus (Whiteboard Mode) landen Tasten nur beim Fenster; die offene Notiz bekommt sie trotzdem.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Editor is { } editor && !editor.IsKeyboardFocusWithin && (Keyboard.FocusedElement is null || Keyboard.FocusedElement == this))
            editor.HandleKey(e);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        // Erst jetzt hat WPF die Textdienste angelegt.
        WindowsHandwriting.TryEnable();
    }

    public void ShowLibrary()
    {
        SetFullScreen(false);
        _browse.ShowNotes();
        _browse.Reload();
        Host.Content = _browse;
    }

    public void CreateNote()
    {
        var note = new Note { Title = "Notiz vom " + DateTime.Now.ToString("dd.MM.yyyy, HH:mm"), Pages = { new NotePage() } };
        Guard(() => { _store.Save(note); PutIntoOpenFolder(note); ShowEditor(note); });
    }

    /// <summary>Neue Notizen landen im geöffneten Ordner. Gelingt das nicht, stehen sie unter „Alle Notizen“.</summary>
    private void PutIntoOpenFolder(Note note)
    {
        if (_browse.Library.Scope.FolderId is { } folder) Guard(() => _folders.MoveNote(note.Id, folder));
    }

    public void OpenNote(Guid id) => Guard(() => ShowEditor(_store.Load(id)));

    public async Task ImportAsNoteAsync(string file)
    {
        var note = await RunBusyAsync("Datei wird importiert …", () => Importer.ImportAsNote(_store, file));
        if (note is null) return;
        PutIntoOpenFolder(note);
        ShowEditor(note);
    }

    /// <summary>Fügt eine Grafik oder ausgewählte PDF-Seiten als neue Notizseiten hinter der angezeigten ein.</summary>
    public async Task ImportIntoOpenAsync(string path)
    {
        if (Editor is not { } editor) return;
        var pages = await ImportSelectionAsync(path, "Tippe die Seiten an, die als Notizseiten hinzukommen sollen.",
            (file, selection) => Importer.Import(_store, editor.Note.Id, file, selection));
        if (pages is not null && !editor.IsClosed) editor.InsertAfterCurrent(pages);
    }

    /// <summary>Platziert eine Grafik oder ausgewählte PDF-Seiten als Objekte auf dem angezeigten Blatt.</summary>
    public async Task PlaceOnOpenAsync(string path)
    {
        if (Editor is not { } editor) return;
        var contents = await ImportSelectionAsync(path, "Tippe die Seiten an, die du auf dem Notizblatt einfügen möchtest.",
            (file, selection) => file.Store(_store, editor.Note.Id, selection));
        if (contents is not null && !editor.IsClosed) editor.PlaceOnCurrent(contents);
    }

    /// <summary>Liest die Datei, lässt Seiten auswählen und übernimmt sie. null heißt: abgebrochen oder fehlgeschlagen.</summary>
    private async Task<T?> ImportSelectionAsync<T>(string path, string hint, Func<ImportFile, IReadOnlyList<int>, T> import) where T : class
    {
        using var file = await RunBusyAsync("Datei wird gelesen …", () => ImportFile.Open(path));
        if (file is null || await PickPagesAsync(file, hint) is not { Count: > 0 } selection) return null;
        return await RunBusyAsync("Wird eingefügt …", () => import(file, selection));
    }

    /// <summary>Fragt bei mehreren Seiten, welche gemeint sind. null heißt: abgebrochen.</summary>
    private async Task<IReadOnlyList<int>?> PickPagesAsync(ImportFile file, string hint)
    {
        if (file.PageSizes.Count == 1) return [0];
        var picker = new PagePicker(file, hint);
        PickerHost.Content = picker;
        Host.IsEnabled = false;
        try { return await picker.Result; }
        finally
        {
            PickerHost.Content = null;
            Host.IsEnabled = true;
        }
    }

    /// <param name="withPaper">false: PDF ohne Papiermuster; die Notiz bleibt unverändert.</param>
    public async Task<bool> ExportOpenAsync(string file, bool withPaper = true)
    {
        if (Editor is not { } editor) return false;
        editor.FinishInput();
        return await RunBusyAsync("PDF wird erstellt …", () => { PdfExporter.Export(_store, editor.Note, file, withPaper); return "ok"; }) is not null;
    }

    /// <summary>Speichert und kehrt zur Übersicht zurück; bei einem Fehler bleibt die Notiz offen.</summary>
    public async Task<bool> CloseEditorAsync()
    {
        if (!await SaveAndReleaseEditorAsync()) return false;
        if (!_closeNow) ShowLibrary();
        return true;
    }

    /// <summary>Läuft das Schließen schon, warten alle weiteren Aufrufer auf dasselbe Ergebnis.</summary>
    private Task<bool> SaveAndReleaseEditorAsync()
    {
        if (Editor is not { IsClosed: false } editor) return Task.FromResult(true);
        if (_busy) return Task.FromResult(false);
        return _leaving ? _leaveTask : _leaveTask = LeaveAsync(editor);
    }

    private async Task<bool> LeaveAsync(EditorView editor)
    {
        _leaving = true;
        IsEnabled = false;
        try
        {
            // Auch einen noch nicht abgesetzten Strich übernehmen.
            editor.FinishInput();
            if (!await editor.SaveAllAsync() && MessageBox.Show(this,
                    "Die letzten Änderungen konnten nicht gespeichert werden.\nTrotzdem schließen und diese Änderungen verlieren?",
                    "Randnotiz", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
            editor.Close();
            return true;
        }
        finally
        {
            _leaving = false;
            IsEnabled = true;
        }
    }

    /// <summary>Sofortiges Speichern nach einem Fehler oder beim Abmelden.</summary>
    public FlushResult TryFlush()
    {
        if (Editor is not { IsClosed: false } editor) return FlushResult.NothingOpen;
        try { editor.Flush(); return FlushResult.Saved; }
        catch { return FlushResult.Failed; }
    }

    /// <summary>Beim Abmelden ist schon gespeichert; das Fenster darf dann ohne Umweg schließen.</summary>
    public void PrepareSessionEnd()
    {
        if (TryFlush() != FlushResult.Failed) _closeNow = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeNow || (Editor is null && !_busy)) return;
        e.Cancel = true;
        if (_busy || _exitQueued) return;
        Picker?.Cancel();
        _exitQueued = true;
        // Erst nach dem Ende von OnClosing weitermachen: Ist alles schon gespeichert, läuft der
        // Ablauf ohne Pause durch, und Close() wäre hier noch verboten.
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (!await SaveAndReleaseEditorAsync()) return;
                _closeNow = true;
                Close();
            }
            finally { _exitQueued = false; }
        });
    }

    private void ShowEditor(Note note)
    {
        SetFullScreen(false);
        var editor = new EditorView(_store, note, _tools, _clipboard);
        editor.WhiteboardChanged += SetFullScreen;
        editor.TrashPageRequested += async () => await TrashCurrentPageAsync(editor);
        editor.BackRequested += async () => await CloseEditorAsync();
        editor.ImportRequested += async () => { if (PickImport() is { } file) await ImportIntoOpenAsync(file); };
        editor.PlaceRequested += async () => { if (PickImport() is { } file) await PlaceOnOpenAsync(file); };
        editor.ExportRequested += async withPaper =>
        {
            var dialog = new SaveFileDialog { Filter = "PDF-Dokument|*.pdf", DefaultExt = ".pdf", AddExtension = true, FileName = ExportFile.NameFor(editor.Note.Title) + ExportFile.Extension };
            if (dialog.ShowDialog(this) == true && await ExportOpenAsync(dialog.FileName, withPaper))
                MessageBox.Show(this, "Die PDF wurde gespeichert:\n" + dialog.FileName, "Randnotiz");
        };
        _browse.Library.StopLoading();
        Host.Content = editor;
    }

    /// <summary>Legt die angezeigte Seite in den Papierkorb. Vorher wird alles gespeichert, auch ein Strich, der gerade entsteht;
    /// klappt das nicht, bleibt die Seite. Die letzte Seite bekommt eine leere Ersatzseite mit ihrem Papier, die Notiz bleibt.</summary>
    public async Task TrashCurrentPageAsync(EditorView editor)
    {
        if (_busy || editor.IsClosed) return;
        editor.FinishInput();
        if (!await editor.SaveAllAsync())
        {
            MessageBox.Show(this, "Die Notiz konnte nicht gespeichert werden. Die Seite bleibt deshalb, wo sie ist.", "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var note = editor.Note;
        var page = note.Pages[editor.PageIndex];
        var replacement = note.Pages.Count == 1 ? NotePage.Blank(page.Background is null ? page.Paper : PaperPattern.Plain) : null;
        editor.PauseSaving(true);
        TrashEntry? entry;
        try { entry = await RunBusyAsync("Seite wird in den Papierkorb gelegt …", () => _trash.TrashPage(note, page, _folders, replacement)); }
        finally { editor.PauseSaving(false); }
        if (entry is not null && !editor.IsClosed) editor.RemoveTrashedPage(page, replacement, entry);
    }

    /// <summary>Whiteboard Mode: Fenster ohne Rahmen und Titelzeile über den ganzen Bildschirm, auch über die Taskleiste.
    /// Danach wieder genau wie vorher. Erst „Normal“, sonst bleibt ein schon maximiertes Fenster unter der Taskleiste.</summary>
    private void SetFullScreen(bool on)
    {
        if (on && _beforeWhiteboard is null)
        {
            _beforeWhiteboard = (WindowState, WindowStyle, ResizeMode);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else if (!on && _beforeWhiteboard is { } before)
        {
            _beforeWhiteboard = null;
            WindowState = WindowState.Normal;
            WindowStyle = before.Style;
            ResizeMode = before.Resize;
            WindowState = before.State;
        }
    }

    private string? PickImport()
    {
        var pattern = string.Join(';', Importer.Extensions.Select(x => "*" + x));
        var dialog = new OpenFileDialog { Title = "PDF oder Grafik importieren", Filter = $"PDF und Grafiken|{pattern}|Alle Dateien|*.*" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>Arbeitet im Hintergrund und sperrt so lange die Bedienung. Mit stop erscheint ein Knopf zum Abbrechen.</summary>
    internal async Task<T?> RunBusyAsync<T>(string text, Func<T?> work, CancellationTokenSource? stop = null) where T : class
    {
        if (_busy || _leaving) return null;
        _busy = true;
        _busyStop = stop;
        BusyCancelButton.IsEnabled = true;
        BusyCancelButton.Visibility = stop is null ? Visibility.Collapsed : Visibility.Visible;
        Editor?.FinishInput();
        BusyText.Text = text;
        Busy.Visibility = Visibility.Visible;
        Host.IsEnabled = false;
        try { return await Task.Run(work); }
        catch (Exception e) { ShowError(e); return null; }
        finally
        {
            _busy = false;
            _busyStop = null;
            Host.IsEnabled = true;
            Busy.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Darf aus jedem Thread kommen.</summary>
    internal void ReportBusy(string text) => Dispatcher.BeginInvoke(() =>
    {
        if (_busyStop is { IsCancellationRequested: false }) BusyText.Text = text;
    });

    private void OnBusyCancel(object s, RoutedEventArgs e)
    {
        BusyCancelButton.IsEnabled = false;
        BusyText.Text = "Wird abgebrochen …";
        _busyStop?.Cancel();
    }

    private void Guard(Action action)
    {
        try { action(); } catch (Exception e) { ShowError(e); }
    }

    private void ShowError(Exception e) => MessageBox.Show(this, e.Message, "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Warning);
}

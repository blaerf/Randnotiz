using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Randnotiz.Core;

namespace Randnotiz.App;

public partial class MainWindow : Window
{
    private readonly NoteStore _store;
    private bool _closeNow, _busy;

    public EditorView? Editor => Host.Content as EditorView;
    public LibraryView? Library => Host.Content as LibraryView;

    public MainWindow(NoteStore store)
    {
        InitializeComponent();
        _store = store;
        ShowLibrary();
    }

    public void ShowLibrary()
    {
        var view = new LibraryView(_store.List());
        view.NewRequested += CreateNote;
        view.ImportRequested += async () => { if (PickImport() is { } file) await ImportAsNoteAsync(file); };
        view.OpenRequested += OpenNote;
        Host.Content = view;
    }

    public void CreateNote()
    {
        var note = new Note { Title = "Notiz vom " + DateTime.Now.ToString("dd.MM.yyyy, HH:mm"), Pages = { new NotePage() } };
        Guard(() => { _store.Save(note); ShowEditor(note); });
    }

    public void OpenNote(Guid id) => Guard(() => ShowEditor(_store.Load(id)));

    public async Task ImportAsNoteAsync(string file)
    {
        var note = await RunBusyAsync("Datei wird importiert …", () => Importer.ImportAsNote(_store, file));
        if (note is not null) ShowEditor(note);
    }

    public async Task ImportIntoOpenAsync(string file)
    {
        if (Editor is not { } editor) return;
        var pages = await RunBusyAsync("Datei wird importiert …", () => Importer.Import(_store, editor.Note.Id, file));
        if (pages is not null) editor.InsertAfterCurrent(pages);
    }

    public async Task<bool> ExportOpenAsync(string file)
    {
        if (Editor is not { } editor) return false;
        editor.FinishInput();
        return await RunBusyAsync("PDF wird erstellt …", () => { PdfExporter.Export(_store, editor.Note, file); return "ok"; }) is not null;
    }

    /// <summary>Speichert und kehrt zur Übersicht zurück; bei einem Fehler bleibt die Notiz offen.</summary>
    public async Task<bool> CloseEditorAsync()
    {
        if (Editor is not { } editor || _busy) return Editor is null;
        // Während des Speicherns keine weiteren Striche annehmen.
        IsEnabled = false;
        try
        {
            if (!await editor.SaveAsync() && MessageBox.Show(this,
                    "Die letzten Änderungen konnten nicht gespeichert werden.\nTrotzdem schließen und diese Änderungen verlieren?",
                    "Randnotiz", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        }
        finally { IsEnabled = true; }
        editor.Close();
        ShowLibrary();
        return true;
    }

    public bool TryFlush()
    {
        try { Editor?.Flush(); return true; }
        catch { return false; }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeNow) return;
        if (_busy) { e.Cancel = true; return; }
        if (Editor is null) return;
        e.Cancel = true;
        if (!await CloseEditorAsync()) return;
        _closeNow = true;
        Close();
    }

    private void ShowEditor(Note note)
    {
        var editor = new EditorView(_store, note);
        editor.BackRequested += async () => await CloseEditorAsync();
        editor.ImportRequested += async () => { if (PickImport() is { } file) await ImportIntoOpenAsync(file); };
        editor.ExportRequested += async () =>
        {
            var dialog = new SaveFileDialog { Filter = "PDF-Dokument|*.pdf", DefaultExt = ".pdf", AddExtension = true, FileName = SafeName(editor.Note.Title) };
            if (dialog.ShowDialog(this) == true && await ExportOpenAsync(dialog.FileName))
                MessageBox.Show(this, "Die PDF wurde gespeichert:\n" + dialog.FileName, "Randnotiz");
        };
        Host.Content = editor;
    }

    private string? PickImport()
    {
        var pattern = string.Join(';', Importer.Extensions.Select(x => "*" + x));
        var dialog = new OpenFileDialog { Title = "PDF oder Grafik importieren", Filter = $"PDF und Grafiken|{pattern}|Alle Dateien|*.*" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private static string SafeName(string title) => string.Join('_', title.Split(Path.GetInvalidFileNameChars()));

    private async Task<T?> RunBusyAsync<T>(string text, Func<T> work) where T : class
    {
        if (_busy) return null;
        _busy = true;
        Editor?.FinishInput();
        BusyText.Text = text;
        Busy.Visibility = Visibility.Visible;
        Host.IsEnabled = false;
        try { return await Task.Run(work); }
        catch (Exception e) { ShowError(e); return null; }
        finally
        {
            _busy = false;
            Host.IsEnabled = true;
            Busy.Visibility = Visibility.Collapsed;
        }
    }

    private void Guard(Action action)
    {
        try { action(); } catch (Exception e) { ShowError(e); }
    }

    private void ShowError(Exception e) => MessageBox.Show(this, e.Message, "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Warning);
}

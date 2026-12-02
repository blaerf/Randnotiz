namespace Randnotiz.Core;

/// <summary>Sammelt Änderungen eines Editors und schreibt nur geänderte Seiten.
/// MarkDirty und SaveAsync laufen im selben (UI-)Thread; geschrieben wird im Hintergrund.</summary>
public sealed class AutoSaver
{
    private readonly NoteStore _store;
    private readonly NoteEditor _editor;
    private readonly HashSet<Guid> _dirty = [];
    private bool _metaDirty;
    private Task _last = Task.CompletedTask;

    public AutoSaver(NoteStore store, NoteEditor editor)
    {
        (_store, _editor) = (store, editor);
        editor.Changed += page =>
        {
            if (page is not null) _dirty.Add(page.Id);
            _metaDirty = true;
        };
    }

    public bool IsDirty => _metaDirty || _dirty.Count > 0;

    /// <summary>Speichert alles Offene. Bei einem Fehler bleiben die Änderungen vorgemerkt.</summary>
    public async Task SaveAsync()
    {
        while (!_last.IsCompleted)
            try { await _last; } catch { /* der Auslöser meldet den Fehler */ }
        if (!IsDirty) return;
        var pages = _dirty.ToList();
        var snapshot = _store.Capture(_editor.Note, pages);
        _dirty.Clear();
        _metaDirty = false;
        _last = WriteAsync(snapshot, pages);
        await _last;
    }

    /// <summary>Sofortiges Speichern beim Abmelden oder nach einem Fehler; blockiert kurz.</summary>
    public void Flush()
    {
        if (!IsDirty && _last.IsCompleted) return;
        _store.Save(_editor.Note);
    }

    private async Task WriteAsync(NoteStore.Snapshot snapshot, List<Guid> pages)
    {
        try { await Task.Run(() => _store.Write(snapshot)); }
        catch
        {
            _dirty.UnionWith(pages);
            _metaDirty = true;
            throw;
        }
    }
}

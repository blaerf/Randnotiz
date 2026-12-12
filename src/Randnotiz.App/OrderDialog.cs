using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Liste der Notizen für eine gemeinsame PDF. Ab 0.18.0: eine Notiz kurz halten und an die neue Stelle ziehen.</summary>
public sealed class OrderDialog : LibraryDialog<IReadOnlyList<NoteSummary>>
{
    private readonly List<NoteSummary> _notes;
    private readonly StackPanel _list = new();
    private readonly Dictionary<Guid, Border> _rows = [];

    public OrderDialog(IReadOnlyList<NoteSummary> notes) : base("Reihenfolge in der PDF", 780)
    {
        _notes = [.. notes];
        AddParagraph("Halte eine Notiz kurz und ziehe sie an die neue Stelle.");
        AddContent(_list);
        foreach (var note in _notes) _rows[note.Id] = CreateRow(note);
        AddButton("CancelButton", "Abbrechen", Cancel);
        AddButton("ConfirmButton", "Weiter", () => Finish(_notes), isPrimary: true);
        Drag = new HoldDrag(this, Pick, Aim, DropNote, () => HoldDrag.ScrollerIn(this) is { } scroller ? [scroller] : []);
        ShowOrder();
    }

    /// <summary>Titel in der jetzigen Reihenfolge.</summary>
    public IReadOnlyList<string> Titles => [.. _notes.Select(n => n.Title)];

    public HoldDrag Drag { get; }

    public static string RowName(Guid id) => "Note" + id.ToString("N");

    private Border CreateRow(NoteSummary note)
    {
        var row = new Border
        {
            MinHeight = 56, Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(16, 8, 16, 8), CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), DataContext = note,
        };
        row.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        row.SetResourceReference(Border.BackgroundProperty, "Surface");
        RegisterPart(RowName(note.Id), row);
        return row;
    }

    private DragItem? Pick(Point at)
        => HoldDrag.FindAt(this, at, e => e is Border row && _rows.ContainsValue(row) ? row : null) is { DataContext: NoteSummary note } row
            ? new DragItem(note, row)
            : null;

    private DropSpot? Aim(object payload, Point at)
    {
        if (!HoldDrag.BoundsIn(this, _list).Contains(at)) return null;
        var from = _notes.IndexOf((NoteSummary)payload);
        var rows = _notes.Select((n, i) => (i, (FrameworkElement)_rows[n.Id])).ToList();
        var dragged = _rows[((NoteSummary)payload).Id];
        var height = dragged.ActualHeight + dragged.Margin.Top + dragged.Margin.Bottom;
        if (HoldDrag.GapAt(this, at, rows, height) is not { } gap || !Reorder.Changes(from, gap.Gap)) return null;
        return new DropSpot(gap.Gap, gap.Slot, IsGap: true, rows, gap.Gap);
    }

    private void DropNote(object payload, object target)
    {
        var note = (NoteSummary)payload;
        Reorder.Move(_notes, _notes.IndexOf(note), (int)target);
        ShowOrder();
    }

    private void ShowOrder()
    {
        _list.Children.Clear();
        for (var i = 0; i < _notes.Count; i++)
        {
            var note = _notes[i];
            var row = _rows[note.Id];
            var pages = note.PageCount == 1 ? "1 Seite" : $"{note.PageCount} Seiten";
            var text = $"{i + 1}.  {note.Title}  ·  {pages}";
            row.Child = new TextBlock { Text = text, FontSize = 20, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(row, text);
            _list.Children.Add(row);
        }
    }
}

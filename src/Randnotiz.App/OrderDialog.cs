using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Liste der Notizen für eine gemeinsame PDF. Eine Notiz antippen, dann mit den Pfeilen verschieben.</summary>
public sealed class OrderDialog : LibraryDialog<IReadOnlyList<NoteSummary>>
{
    private readonly List<NoteSummary> _notes;
    private readonly StackPanel _list = new();
    private readonly Dictionary<Guid, RadioButton> _rows = [];
    private readonly Button _first, _up, _down, _last;
    private NoteSummary _chosen;

    public OrderDialog(IReadOnlyList<NoteSummary> notes) : base("Reihenfolge in der PDF", 780)
    {
        _notes = [.. notes];
        _chosen = _notes[0];
        AddParagraph("Tippe eine Notiz an und verschiebe sie mit den Knöpfen unten.");
        AddContent(_list);
        foreach (var note in _notes) _rows[note.Id] = CreateRow(note);
        _first = AddMoveButton("FirstButton", "Anfang", "IconFirst", _ => 0);
        _up = AddMoveButton("UpButton", "Hoch", "IconUp", index => index - 1);
        _down = AddMoveButton("DownButton", "Runter", "IconDown", index => index + 1);
        _last = AddMoveButton("LastButton", "Ende", "IconLast", _ => _notes.Count - 1);
        AddButton("CancelButton", "Abbrechen", Cancel);
        AddButton("ConfirmButton", "Weiter", () => Finish(_notes), isPrimary: true);
        ShowOrder();
    }

    /// <summary>Titel in der jetzigen Reihenfolge.</summary>
    public IReadOnlyList<string> Titles => [.. _notes.Select(n => n.Title)];

    public static string RowName(Guid id) => "Note" + id.ToString("N");

    private Button AddMoveButton(string name, string label, string icon, Func<int, int> newIndex)
        => AddToolButton(name, label, icon, () => MoveChosen(newIndex));

    private RadioButton CreateRow(NoteSummary note)
    {
        var row = new RadioButton
        {
            GroupName = "Order", Style = (Style)Application.Current.FindResource("Choice"), MinHeight = 64, FontSize = 20,
            HorizontalContentAlignment = HorizontalAlignment.Left, BorderBrush = (Brush)Application.Current.FindResource("Line"),
            IsChecked = note == _chosen,
        };
        row.Checked += (_, _) =>
        {
            _chosen = note;
            ShowOrder();
        };
        RegisterPart(RowName(note.Id), row);
        return row;
    }

    private void MoveChosen(Func<int, int> newIndex)
    {
        var target = newIndex(_notes.IndexOf(_chosen));
        _notes.Remove(_chosen);
        _notes.Insert(target, _chosen);
        ShowOrder();
        _list.UpdateLayout();
        _rows[_chosen.Id].BringIntoView();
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
            row.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 660 };
            AutomationProperties.SetName(row, text);
            _list.Children.Add(row);
        }
        var index = _notes.IndexOf(_chosen);
        _first.IsEnabled = _up.IsEnabled = index > 0;
        _down.IsEnabled = _last.IsEnabled = index < _notes.Count - 1;
    }
}

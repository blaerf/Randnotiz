using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Randnotiz.Core;

namespace Randnotiz.App;

public enum ConflictAnswer { Keep, Replace, Back }

/// <summary>Zeigt beide Fassungen einer Notiz und fragt, welche gelten soll. Nichts ist vorgewählt.
/// Auswahl und „Weiter“ sind getrennt, damit ein doppelter Tipp nicht die nächste Notiz entscheidet.</summary>
public sealed class ConflictDialog : LibraryDialog<ConflictAnswer?>
{
    private readonly Button _confirm;
    private ConflictAnswer? _chosen;

    public ConflictDialog(RestoreConflict conflict, int number, int count, ConflictAnswer? earlierAnswer)
        : base($"Notiz {number} von {count}: welche Fassung?", 780)
    {
        AddParagraph(conflict.HasSameContent
            ? "Diese Notiz gibt es schon. Beide Fassungen haben denselben Inhalt."
            : "Diese Notiz gibt es schon. Vergleiche Titel und Änderungsdatum.");
        AddChoice("KeepChoice", "Aktuelle behalten", "IconNote", conflict.Current, ConflictAnswer.Keep, earlierAnswer);
        AddChoice("ReplaceChoice", "Aus Sicherung ersetzen", "IconCloudDown", conflict.Backup, ConflictAnswer.Replace, earlierAnswer);
        AddButton("CancelButton", "Abbrechen", Cancel);
        AddButton("BackButton", "Zurück", () => Finish(ConflictAnswer.Back)).IsEnabled = number > 1;
        _confirm = AddButton("ConfirmButton", "Weiter", () => Finish(_chosen), isPrimary: true);
        _confirm.IsEnabled = _chosen is not null;
    }

    private void AddChoice(string name, string label, string icon, NoteSummary note, ConflictAnswer answer, ConflictAnswer? earlierAnswer)
    {
        var text = new StackPanel { Margin = new Thickness(8, 6, 0, 6) };
        text.Children.Add(new TextBlock { Text = label, FontSize = 22, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = note.Title, FontSize = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        text.Children.Add(new TextBlock { Text = Describe(note), FontSize = 18, TextWrapping = TextWrapping.Wrap });
        var choice = new RadioButton
        {
            GroupName = "Version", Style = (Style)Application.Current.FindResource("Choice"), MinHeight = 110, Margin = new Thickness(3, 4, 3, 4),
            Content = text, Tag = Application.Current.FindResource(icon), HorizontalContentAlignment = HorizontalAlignment.Left,
            BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("Line"),
        };
        AutomationProperties.SetName(choice, $"{label}: {note.Title}, {Describe(note)}");
        choice.Checked += (_, _) =>
        {
            _chosen = answer;
            _confirm?.IsEnabled = true;
        };
        RegisterPart(name, choice);
        AddContent(choice);
        choice.IsChecked = earlierAnswer == answer;
    }

    private static string Describe(NoteSummary note)
    {
        if (note.Error is { } error) return "Nicht lesbar: " + error;
        var pages = note.PageCount == 1 ? "1 Seite" : $"{note.PageCount} Seiten";
        return $"Geändert am {note.Modified.LocalDateTime:dd.MM.yyyy, HH:mm:ss} · {pages}";
    }
}

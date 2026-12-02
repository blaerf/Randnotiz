using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Randnotiz.App;

/// <summary>Deutsche Bildschirmtastatur. Sie schreibt in Target; das Textfeld behält dabei die Eingabemarke.</summary>
public sealed class ScreenKeyboard : StackPanel
{
    private static readonly string[] Rows = ["1234567890ß", "qwertzuiopü", "asdfghjklöä", "yxcvbnm,.-"];
    private const double KeyHeight = 56;

    private readonly List<Button> _letters = [];
    private bool _shift;

    public TextBox? Target { get; set; }

    public ScreenKeyboard()
    {
        foreach (var row in Rows)
        {
            var keys = new UniformGrid { Rows = 1 };
            foreach (var character in row) keys.Children.Add(CreateLetter(character));
            Children.Add(keys);
        }
        var bottom = new UniformGrid { Rows = 1 };
        bottom.Children.Add(CreateKey("Groß", "Großbuchstabe", () => SetShift(!_shift)));
        bottom.Children.Add(CreateKey("Leerzeichen", "Leerzeichen", () => Insert(" ")));
        bottom.Children.Add(CreateArrow("IconLeft", "Nach links", -1));
        bottom.Children.Add(CreateArrow("IconRight", "Nach rechts", 1));
        bottom.Children.Add(CreateKey("Löschen", "Zeichen löschen", DeleteBack));
        Children.Add(bottom);
    }

    private Button CreateLetter(char character)
    {
        Button key = null!;
        key = CreateKey(character.ToString(), character.ToString(), () =>
        {
            Insert((string)key.Content);
            SetShift(false);
        });
        if (char.IsLetter(character)) _letters.Add(key);
        return key;
    }

    private Button CreateKey(string? label, string name, Action action)
    {
        var key = new Button { Content = label, MinHeight = KeyHeight, MinWidth = 0, Padding = new Thickness(2), Margin = new Thickness(2), FontSize = 20, Focusable = false };
        AutomationProperties.SetName(key, name);
        key.Click += (_, _) => action();
        return key;
    }

    /// <summary>Gezeichneter Pfeil, weil nicht jede Schrift Pfeile enthält.</summary>
    private Button CreateArrow(string icon, string name, int step)
    {
        var key = CreateKey(null, name, () => MoveCaret(step));
        key.Tag = Application.Current.FindResource(icon);
        return key;
    }

    private void SetShift(bool shift)
    {
        _shift = shift;
        foreach (var key in _letters)
        {
            var letter = (string)key.Content;
            key.Content = letter == "ß" || letter == "ẞ" ? "ß" : shift ? letter.ToUpper() : letter.ToLower();
        }
    }

    private void Insert(string text)
    {
        if (Target is not { } box) return;
        var length = box.Text.Length - box.SelectionLength + text.Length;
        if (box.MaxLength > 0 && length > box.MaxLength) return;
        ReplaceSelection(box, text);
    }

    private void DeleteBack()
    {
        if (Target is not { } box) return;
        if (box.SelectionLength == 0)
        {
            if (box.CaretIndex == 0) return;
            box.Select(box.CaretIndex - 1, 1);
        }
        ReplaceSelection(box, "");
    }

    private static void ReplaceSelection(TextBox box, string text)
    {
        var start = box.SelectionStart;
        box.SelectedText = text;
        box.Select(start + text.Length, 0);
        box.Focus();
    }

    private void MoveCaret(int step)
    {
        if (Target is not { } box) return;
        box.Select(Math.Clamp(box.CaretIndex + step, 0, box.Text.Length), 0);
        box.Focus();
    }
}

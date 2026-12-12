using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Ein großer Dialog über der Übersicht, mit Überschrift, Inhalt und Knopfzeile. Esc bricht ab.</summary>
public abstract class LibraryDialog<T> : UserControl
{
    private readonly TaskCompletionSource<T?> _result = new();
    private readonly StackPanel _content = new();
    /// <summary>Knöpfe, die den Inhalt bearbeiten; sie stehen in einer eigenen Zeile über „Abbrechen“ und „Weiter“.</summary>
    private readonly WrapPanel _tools = new();
    private readonly WrapPanel _buttons = new() { HorizontalAlignment = HorizontalAlignment.Right };

    /// <summary>Das Ergebnis; der leere Wert heißt: abgebrochen.</summary>
    public Task<T?> Result => _result.Task;

    protected LibraryDialog(string title, double width)
    {
        Focusable = true;
        FocusVisualStyle = null;
        // Aufbau wie ein ContentDialog (ab 0.21.0): Titel und Inhalt oben, Knöpfe in einer abgesetzten Fußzeile.
        var heading = new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("Subtitle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 12) };
        var body = new DockPanel { Margin = new Thickness(20, 24, 20, 16) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(_tools, Dock.Bottom);
        body.Children.Add(heading);
        body.Children.Add(_tools);
        body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly, Focusable = false, Content = _content });
        var footer = new Border { Padding = new Thickness(20, 16, 20, 16), BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 8, 8), Child = _buttons };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceAlt");
        footer.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        var panel = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(body);
        var card = new Border { Style = (Style)Application.Current.FindResource("DialogCard"), Width = width, Child = panel };
        // Auf schmalen Fenstern und bei wenig Höhe bleibt der Dialog ganz sichtbar.
        Content = new Grid { Margin = new Thickness(12), Children = { card } };
        card.VerticalAlignment = VerticalAlignment.Center;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        SizeChanged += (_, e) => card.Width = Math.Min(width, Math.Max(100, e.NewSize.Width - 24));
        Loaded += (_, _) => OnShown();
    }

    public void Cancel() => Finish(default);

    protected virtual void OnShown() => Focus();
    protected void Finish(T? result) => _result.TrySetResult(result);
    protected void AddContent(UIElement element) => _content.Children.Add(element);

    protected Button AddButton(string name, string label, Action action, bool isPrimary = false) => CreateButton(_buttons, name, label, action, isPrimary);

    protected Button AddToolButton(string name, string label, string icon, Action action)
    {
        var button = CreateButton(_tools, name, label, action, isPrimary: false);
        button.Tag = Application.Current.FindResource(icon);
        button.MinWidth = 120;
        _tools.Margin = new Thickness(0, 12, 0, 0);
        return button;
    }

    private Button CreateButton(Panel row, string name, string label, Action action, bool isPrimary)
    {
        var button = new Button { Name = name, Content = label, MinWidth = 150 };
        if (isPrimary) button.Style = (Style)Application.Current.FindResource("Primary");
        button.Click += (_, _) => action();
        RegisterPart(name, button);
        row.Children.Add(button);
        return button;
    }

    protected void AddParagraph(string text)
        => AddContent(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 8) });

    /// <summary>Macht ein Element über FindName erreichbar.</summary>
    protected void RegisterPart(string name, object element)
    {
        if (NameScope.GetNameScope(this) is null) NameScope.SetNameScope(this, new NameScope());
        RegisterName(name, element);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        Cancel();
        e.Handled = true;
    }
}

/// <summary>Auswahl aus großen Knöpfen. Das Ergebnis ist die Kennung des Knopfs.</summary>
public sealed class ActionDialog : LibraryDialog<string>
{
    public sealed record Choice(string Id, string Label, string Icon);

    public ActionDialog(string title, IEnumerable<Choice> choices, string? text = null) : base(title, 520)
    {
        if (text is not null) AddParagraph(text);
        foreach (var choice in choices)
        {
            var button = new Button
            {
                Name = choice.Id, Content = choice.Label, Tag = Application.Current.FindResource(choice.Icon), MinHeight = 56,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            button.Click += (_, _) => Finish(choice.Id);
            RegisterPart(choice.Id, button);
            AddContent(button);
        }
        AddButton("CancelButton", "Abbrechen", Cancel);
    }
}

/// <summary>Hinweis oder Rückfrage. Ein Ergebnis gibt es nur, wenn zugestimmt wurde.</summary>
public sealed class MessageDialog : LibraryDialog<string>
{
    public const string Confirmed = "ja";

    public MessageDialog(string title, string text, string? confirmLabel = null) : base(title, 560)
    {
        AddParagraph(text);
        AddButton("CancelButton", confirmLabel is null ? "OK" : "Abbrechen", Cancel);
        if (confirmLabel is not null) AddButton("ConfirmButton", confirmLabel, () => Finish(Confirmed), isPrimary: true);
    }
}

/// <summary>Eingabe eines Namens mit Tastatur, Handschrift oder der Bildschirmtastatur von Windows (siehe <see cref="TouchKeyboard"/>). apply übernimmt den Namen;
/// lehnt es ihn ab, bleibt der Dialog mit der Meldung offen.</summary>
public sealed class NameDialog : LibraryDialog<string>
{
    private readonly TextBox _name;
    private readonly TextBlock _problem;
    private readonly Action<string> _apply;

    public NameDialog(string title, string name, int maxLength, string confirmLabel, Action<string> apply) : base(title, 780)
    {
        _apply = apply;
        _name = new TextBox { Text = name, MaxLength = maxLength, FontSize = 20, Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetName(_name, "Name");
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Confirm(); };
        _problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 8) };
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "Problem");
        _name.TextChanged += (_, _) => _problem.Text = "";
        RegisterPart("NameBox", _name);
        RegisterPart("Problem", _problem);
        AddContent(_name);
        AddContent(_problem);
        AddButton("CancelButton", "Abbrechen", Cancel);
        AddButton("ConfirmButton", confirmLabel, Confirm, isPrimary: true);
    }

    protected override void OnShown()
    {
        _name.Focus();
        _name.SelectAll();
    }

    private void Confirm()
    {
        try
        {
            _apply(_name.Text);
            Finish(_name.Text.Trim());
        }
        catch (RandnotizException e)
        {
            _problem.Text = e.Message;
            _name.Focus();
        }
    }
}

/// <summary>Einrückung von Unterordnern. Sehr tiefe Ebenen rücken nicht weiter ein, damit der Name lesbar bleibt.</summary>
internal static class FolderIndent
{
    private const double Step = 22;
    private const int MaxSteps = 5;

    public static double Of(int depth) => Step * Math.Min(depth, MaxSteps);
}

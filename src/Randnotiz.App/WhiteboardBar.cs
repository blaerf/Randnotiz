using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Schwebende Leiste des Whiteboard Mode (ab 0.11.0). Von vorn nach hinten: Lasche (ziehen verschiebt, antippen klappt
/// ein und aus), die vier Schreibwerkzeuge mit je einem Pfeil für ihre Einstellungen, das X zum Verlassen.
/// Eingeklappt bleiben nur Lasche und X. Waagerecht oder senkrecht, je nach Andockseite.
/// Die Leiste weiß nichts von Notizen; sie meldet nur, was angetippt wurde.</summary>
public sealed class WhiteboardBar : Border
{
    /// <summary>Höhe der waagerechten Leiste ohne Rahmen; senkrecht ist es die Breite. 60 DIP sind auf dem Surface rund 11 mm.</summary>
    public const double Thickness = 60;
    private const double GripLength = 40, ToolLength = 50, ArrowLength = 30, CloseLength = 52;

    private sealed record Field(Border Back, StackPanel Panel, Button Tool, Button Arrow, Border Stripe);

    private readonly StackPanel _row = new();
    private readonly StackPanel _tools = new();
    private readonly StackPanel _gripContent = new();
    private readonly Path _gripChevron;
    private readonly Border _divider = new() { Background = Brush("Line") };
    private readonly Border _saveProblem;
    private readonly Dictionary<InkKind, Field> _fields = [];
    private bool _vertical, _collapsed;

    /// <summary>Ein Werkzeugfeld wurde angetippt (nicht sein Pfeil).</summary>
    public event Action<InkKind>? ToolTapped;

    /// <summary>Der Pfeil eines Werkzeugfelds wurde angetippt.</summary>
    public event Action<InkKind>? ArrowTapped;
    public event Action? CloseRequested;

    /// <summary>Lasche: Ziehfläche und Knopf zum Ein- und Ausklappen in einem.</summary>
    public Button Grip { get; }
    public Button CloseButton { get; }
    public InkKind? Selected { get; private set; }

    public WhiteboardBar()
    {
        Background = Brush("Surface");
        BorderBrush = Brush("Line");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(3);
        Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.25 };
        Stylus.SetIsPressAndHoldEnabled(this, false);
        AutomationProperties.SetName(this, "Whiteboard-Leiste");

        _gripChevron = IconPath("IconChevron");
        _gripChevron.RenderTransformOrigin = new Point(0.5, 0.5);
        _gripContent.Children.Add(new Path
        {
            Data = DotGrid(), Fill = Brush("MutedInk"), Width = 12, Height = 18, Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        _gripContent.Children.Add(_gripChevron);
        Grip = new Button { Style = BarStyle(), Background = Brush("Frame"), Content = _gripContent };
        Grip.Cursor = Cursors.SizeAll;

        foreach (var kind in Enum.GetValues<InkKind>()) _fields[kind] = CreateField(kind);

        _saveProblem = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)),
            Margin = new Thickness(4), Visibility = Visibility.Collapsed, ToolTip = "Nicht gespeichert! Es wird weiter versucht.",
            Child = new TextBlock { Text = "!", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(_saveProblem, "Nicht gespeichert");

        CloseButton = new Button { Style = BarStyle(), Content = IconPath("IconClose"), ToolTip = "Whiteboard Mode verlassen" };
        AutomationProperties.SetName(CloseButton, "Whiteboard Mode verlassen");
        CloseButton.Click += (_, _) => CloseRequested?.Invoke();

        _row.Children.Add(Grip);
        _row.Children.Add(_tools);
        _row.Children.Add(_saveProblem);
        _row.Children.Add(_divider);
        _row.Children.Add(CloseButton);
        Child = _row;
        ApplyLayout();
    }

    public bool IsVertical
    {
        get => _vertical;
        set { _vertical = value; ApplyLayout(); }
    }

    /// <summary>Eingeklappt: nur Lasche und X. Werkzeugwahl und Einstellungen bleiben, wie sie sind.</summary>
    public bool Collapsed
    {
        get => _collapsed;
        set { _collapsed = value; ApplyLayout(); }
    }

    /// <summary>Bereich der Lasche, von der linken oberen Ecke der Leiste aus gemessen.</summary>
    public Size GripExtent => new(Padding.Left + BorderThickness.Left + Grip.Width, Padding.Top + BorderThickness.Top + Grip.Height);

    /// <summary>Werkzeugfeld samt Pfeil; daran hängt das Einstellungsmenü.</summary>
    public FrameworkElement FieldFor(InkKind kind) => _fields[kind].Back;
    public Button ToolButton(InkKind kind) => _fields[kind].Tool;
    public Button ArrowButton(InkKind kind) => _fields[kind].Arrow;

    /// <summary>Hebt das gewählte Werkzeug hervor; null, wenn gerade kein Schreibwerkzeug gewählt ist.</summary>
    public void Select(InkKind? kind)
    {
        Selected = kind;
        foreach (var (k, field) in _fields)
        {
            if (k == kind) field.Back.Background = Brush("AccentSoft");
            else field.Back.ClearValue(BackgroundProperty);
        }
    }

    /// <summary>Farbstreifen unter dem Symbol: zeigt Farbe und Deckkraft, mit der das Werkzeug schreibt.</summary>
    public void ShowColor(InkKind kind, uint argb) => _fields[kind].Stripe.Background = new SolidColorBrush(InkSurface.ToColor(argb));

    public void ShowSaveProblem(bool problem) => _saveProblem.Visibility = problem ? Visibility.Visible : Visibility.Collapsed;

    private Field CreateField(InkKind kind)
    {
        var name = EditorView.ToolName(kind);
        var stripe = new Border { Height = 4, Width = 26, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 7), VerticalAlignment = VerticalAlignment.Bottom };
        var tool = new Button
        {
            Style = BarStyle(), ToolTip = name + " (noch einmal tippen: einstellen)",
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        // Das Gitter füllt den Knopf, damit der Streifen unten sitzt.
        tool.Content = new Grid { Children = { IconPath(IconKey(kind)), stripe } };
        AutomationProperties.SetName(tool, name);
        tool.Click += (_, _) => ToolTapped?.Invoke(kind);

        var arrow = new Button { Style = BarStyle(), Content = IconPath("IconChevron"), ToolTip = name + " einstellen" };
        AutomationProperties.SetName(arrow, name + " einstellen");
        arrow.Click += (_, _) => ArrowTapped?.Invoke(kind);

        var panel = new StackPanel { Children = { tool, arrow } };
        var back = new Border { CornerRadius = new CornerRadius(7), Child = panel, Margin = new Thickness(1) };
        _tools.Children.Add(back);
        return new Field(back, panel, tool, arrow, stripe);
    }

    private void ApplyLayout()
    {
        var orientation = _vertical ? Orientation.Vertical : Orientation.Horizontal;
        _row.Orientation = orientation;
        _tools.Orientation = orientation;
        _tools.Visibility = _collapsed ? Visibility.Collapsed : Visibility.Visible;
        // In der Lasche liegen Punkte und Pfeil quer zur Leiste.
        _gripContent.Orientation = _vertical ? Orientation.Horizontal : Orientation.Vertical;
        SetLength(Grip, GripLength);
        SetLength(CloseButton, CloseLength);
        foreach (var field in _fields.Values)
        {
            field.Panel.Orientation = orientation;
            SetLength(field.Tool, ToolLength);
            SetLength(field.Arrow, ArrowLength);
        }
        (_divider.Width, _divider.Height) = _vertical ? (36.0, 1.0) : (1.0, 36.0);
        _divider.Margin = _vertical ? new Thickness(12, 3, 12, 3) : new Thickness(3, 12, 3, 12);
        // Der Pfeil der Lasche zeigt, wohin sie klappt: ausgeklappt zurück zur Lasche, eingeklappt in die Leiste hinein.
        var angle = (_vertical, _collapsed) switch
        {
            (false, false) => 90.0,  // nach links
            (false, true) => -90.0,  // nach rechts
            (true, false) => 180.0,  // nach oben
            (true, true) => 0.0,     // nach unten
        };
        _gripChevron.RenderTransform = new RotateTransform(angle);
        var action = _collapsed ? "antippen zum Ausklappen" : "antippen zum Einklappen";
        Grip.ToolTip = "Ziehen verschiebt die Leiste, " + action;
        AutomationProperties.SetName(Grip, _collapsed ? "Werkzeuge ausklappen" : "Werkzeuge einklappen");
    }

    private void SetLength(FrameworkElement element, double length)
    {
        if (_vertical) (element.Width, element.Height) = (Thickness, length);
        else (element.Width, element.Height) = (length, Thickness);
    }

    private static string IconKey(InkKind kind) => kind switch
    {
        InkKind.Pencil => "IconPencil",
        InkKind.Fountain => "IconFountain",
        InkKind.Highlighter => "IconMarker",
        _ => "IconPen",
    };

    /// <summary>Sechs Punkte, das übliche Zeichen für „hier anfassen und ziehen“.</summary>
    private static Geometry DotGrid()
    {
        var dots = new GeometryGroup();
        foreach (var x in new[] { 3.0, 9.0 })
            foreach (var y in new[] { 3.0, 9.0, 15.0 })
                dots.Children.Add(new EllipseGeometry(new Point(x, y), 1.8, 1.8));
        dots.Freeze();
        return dots;
    }

    /// <summary>Symbol aus Icons.xaml in Originalgröße (24 × 24).</summary>
    private static Path IconPath(string key) => new()
    {
        Style = (Style)Application.Current.FindResource("Icon"), Data = (Geometry)Application.Current.FindResource(key),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private static Style BarStyle() => (Style)Application.Current.FindResource("BarButton");
    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
}

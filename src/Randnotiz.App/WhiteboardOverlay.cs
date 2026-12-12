using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Ebene über der Notiz im Whiteboard Mode (ab 0.13.0 mit Werkzeugrad statt Leiste).
/// Geschlossen ist sie durchsichtig und nimmt keine Berührung an: Die Zeichenfläche bleibt frei.
/// Offen trägt sie das Werkzeugrad und bei Bedarf daneben das Feld für Deckkraft und Stiftdruck. Dann fängt sie alles ab:
/// Ein Tipp mit Stift oder Maus neben das Rad meldet <see cref="Dismissed"/> (beim Abheben, damit er nirgends schreibt),
/// Finger und Handballen bewirken nichts.</summary>
public sealed class WhiteboardOverlay : Canvas
{
    public const double PanelWidth = 330;

    private readonly Border _saveProblem;
    private Point _requested;
    private WheelPlacement _placement;
    private bool _outsidePress;

    public ToolWheel Wheel { get; } = new();
    /// <summary>Feld für Deckkraft, Stiftdruck und (ab 0.16.0) Lineal; öffnet sich mit einem Tipp auf die Mitte des Rads.</summary>
    public Border Details { get; }
    public TextBlock DetailsTitle { get; } = new() { FontSize = 19, FontWeight = FontWeights.SemiBold };
    public Slider OpacitySlider { get; } = new() { Minimum = 10, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true, SmallChange = 5, LargeChange = 10 };
    public TextBlock OpacityText { get; } = new() { Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 17 };
    public CheckBox PressureSwitch { get; } = new();
    /// <summary>Lineal ein/aus (ab 0.16.0). Ändert kein Werkzeug und keine Werkzeugeinstellung; das Rad bleibt offen.</summary>
    public CheckBox RulerSwitch { get; } = new();
    /// <summary>Formerkennung ein/aus (ab 0.17.0). Wird gemerkt; das Rad bleibt offen.</summary>
    public CheckBox ShapesSwitch { get; } = new();
    /// <summary>Deckkraft und Stiftdruck; bei Radierer und Auswählen ausgeblendet, dann zeigt das Feld nur den Linealschalter.</summary>
    public FrameworkElement ToolRows { get; }

    public bool IsOpen { get; private set; }
    public bool DetailsOpen => Details.Visibility == Visibility.Visible;
    public WheelPlacement Placement => _placement;

    /// <summary>Tipp mit Stift oder Maus neben Rad und Feld: Werte übernehmen, Rad schließen.</summary>
    public event Action? Dismissed;

    /// <summary>Trennlinie in der Farbe des gültigen Designs (ab 0.21.0).</summary>
    private static Border Divider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        return line;
    }

    public WhiteboardOverlay()
    {
        Background = null;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        Stylus.SetIsTouchFeedbackEnabled(this, false);

        Wheel.Visibility = Visibility.Collapsed;
        Children.Add(Wheel);

        AutomationProperties.SetName(OpacitySlider, "Deckkraft in Prozent");
        AutomationProperties.SetName(PressureSwitch, "Stiftdruck");
        AutomationProperties.SetName(RulerSwitch, "Lineal");
        AutomationProperties.SetName(ShapesSwitch, "Formen erkennen");
        ShapesSwitch.Style = (Style)Application.Current.FindResource("Switch");
        PressureSwitch.Style = (Style)Application.Current.FindResource("Switch");
        RulerSwitch.Style = (Style)Application.Current.FindResource("Switch");
        var opacityRow = new DockPanel();
        DockPanel.SetDock(OpacityText, Dock.Right);
        opacityRow.Children.Add(OpacityText);
        opacityRow.Children.Add(OpacitySlider);
        var pressureRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(PressureSwitch, Dock.Right);
        pressureRow.Children.Add(PressureSwitch);
        pressureRow.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Stiftdruck", FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Linienstärke an den Druck anpassen", Style = (Style)Application.Current.FindResource("SmallText"), TextWrapping = TextWrapping.Wrap },
            },
        });
        var rulerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 0) };
        DockPanel.SetDock(RulerSwitch, Dock.Right);
        rulerRow.Children.Add(RulerSwitch);
        rulerRow.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Lineal", FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Gerade Linien an der Kante; Hilfsmittel, nicht im PDF", Style = (Style)Application.Current.FindResource("SmallText"), TextWrapping = TextWrapping.Wrap },
            },
        });
        var shapesRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(ShapesSwitch, Dock.Right);
        shapesRow.Children.Add(ShapesSwitch);
        shapesRow.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Formen erkennen", FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Form zeichnen, Stift am Ende kurz ruhig halten", Style = (Style)Application.Current.FindResource("SmallText"), TextWrapping = TextWrapping.Wrap },
            },
        });
        ToolRows = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Deckkraft", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) },
                opacityRow,
                Divider(),
                pressureRow,
            },
        };
        Details = new Border
        {
            Style = (Style)Application.Current.FindResource("PopupCard"),
            Margin = new Thickness(0),
            Padding = new Thickness(16, 12, 16, 12),
            Width = PanelWidth,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Children =
                {
                    DetailsTitle,
                    ToolRows,
                    Divider(),
                    rulerRow,
                    shapesRow,
                },
            },
        };
        AutomationProperties.SetName(Details, "Deckkraft, Stiftdruck, Lineal und Formen");
        Children.Add(Details);

        // Rotes „!“ oben rechts, solange nicht gespeichert werden kann (die Statuszeile ist ausgeblendet). Nimmt keine Berührung an.
        _saveProblem = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)), // auf dem weißen Blatt, darum fest
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new TextBlock { Text = "!", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(_saveProblem, "Nicht gespeichert");
        Children.Add(_saveProblem);

        SizeChanged += (_, _) => Arrange();
        Details.SizeChanged += (_, _) => Arrange();
    }

    public void ShowSaveProblem(bool show) => _saveProblem.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Öffnet das Rad möglichst mit der Mitte an dieser Stelle (Koordinaten der Ebene).</summary>
    public void Open(Point at)
    {
        _requested = at;
        IsOpen = true;
        _outsidePress = false;
        Background = Brushes.Transparent; // fängt jetzt alles ab, was nicht Rad oder Feld trifft
        Wheel.Visibility = Visibility.Visible;
        Details.Visibility = Visibility.Collapsed;
        Arrange();
    }

    public void Close()
    {
        IsOpen = false;
        _outsidePress = false;
        Background = null;
        Wheel.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Collapsed;
        if (IsStylusCaptured) ReleaseStylusCapture();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    public void ShowDetails(bool show)
    {
        Details.Visibility = show && IsOpen ? Visibility.Visible : Visibility.Collapsed;
        Arrange();
    }

    /// <summary>Hält Rad und Feld ganz auf dem Bildschirm, auch nach Drehen oder anderer Skalierung. Die Aufrufstelle bleibt gemerkt.</summary>
    private void Arrange()
    {
        if (ActualWidth >= 1) SetLeft(_saveProblem, ActualWidth - 30 - WheelGeometry.Margin);
        SetTop(_saveProblem, WheelGeometry.Margin);
        if (!IsOpen || ActualWidth < 1 || ActualHeight < 1) return;
        _placement = WheelGeometry.Place(_requested.X, _requested.Y, ActualWidth, ActualHeight);
        var r = WheelGeometry.Radius * _placement.Scale;
        Wheel.RenderTransform = _placement.Scale < 1 ? new ScaleTransform(_placement.Scale, _placement.Scale) : Transform.Identity;
        SetLeft(Wheel, _placement.CenterX - r);
        SetTop(Wheel, _placement.CenterY - r);
        if (!DetailsOpen) return;
        Details.Measure(new Size(PanelWidth, double.PositiveInfinity));
        var (left, top) = WheelGeometry.PlacePanel(_placement, PanelWidth, Details.DesiredSize.Height, ActualWidth, ActualHeight);
        SetLeft(Details, left);
        SetTop(Details, top);
    }

    // --- Tipp daneben; Finger sperren ---

    private static bool IsTouch(StylusDevice? d) => d?.TabletDevice?.Type == TabletDeviceType.Touch;

    protected override void OnPreviewStylusDown(StylusDownEventArgs e)
    {
        // Finger und Handballen: weder Rad noch Feld bedienen, nichts schließen, die Ansicht nicht verschieben.
        if (IsOpen && IsTouch(e.StylusDevice)) e.Handled = true;
        base.OnPreviewStylusDown(e);
    }

    protected override void OnPreviewStylusMove(StylusEventArgs e)
    {
        if (IsOpen && IsTouch(e.StylusDevice)) e.Handled = true;
        base.OnPreviewStylusMove(e);
    }

    protected override void OnPreviewStylusUp(StylusEventArgs e)
    {
        if (IsOpen && IsTouch(e.StylusDevice)) e.Handled = true;
        base.OnPreviewStylusUp(e);
    }

    protected override void OnPreviewTouchDown(TouchEventArgs e) { if (IsOpen) e.Handled = true; base.OnPreviewTouchDown(e); }
    protected override void OnPreviewTouchMove(TouchEventArgs e) { if (IsOpen) e.Handled = true; base.OnPreviewTouchMove(e); }
    protected override void OnPreviewTouchUp(TouchEventArgs e) { if (IsOpen) e.Handled = true; base.OnPreviewTouchUp(e); }

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        if (!IsOpen || e.OriginalSource != this || IsTouch(e.StylusDevice)) return;
        _outsidePress = true;
        CaptureStylus();
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (IsTouch(e.StylusDevice)) return;
        if (IsStylusCaptured) ReleaseStylusCapture();
        FinishOutside();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.StylusDevice is not null || !IsOpen || e.OriginalSource != this) return;
        _outsidePress = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (e.StylusDevice is not null) return;
        if (IsMouseCaptured) ReleaseMouseCapture();
        FinishOutside();
    }

    private void FinishOutside()
    {
        if (!_outsidePress) return;
        _outsidePress = false;
        if (IsOpen) Dismissed?.Invoke();
    }
}

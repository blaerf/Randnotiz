using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Randnotiz.App;

/// <summary>
/// Zeigt einen dunklen Rahmen um das Bedienelement mit dem Tastaturfokus, aber nur, wenn der Fokus
/// mit der Tastatur dorthin kam (Tab, Pfeiltasten). Nach einem Tipp mit Stift, Finger oder Maus
/// bleibt er aus, obwohl das angetippte Element dabei ebenfalls den Fokus bekommt.
/// Den eingebauten Fokusrahmen von WPF (FocusVisualStyle) nutzen wir nicht: Den zeigt WPF auch nach
/// einem Tipp, wenn in Windows „Zugriffstasten unterstreichen“ eingeschaltet ist.
/// </summary>
public static class KeyboardFocusFrame
{
    private static bool _enabled;
    private static FrameAdorner? _frame;

    /// <summary>Das Element, das gerade den Rahmen trägt, oder null.</summary>
    public static UIElement? Target => _frame?.AdornedElement;

    /// <summary>Einmal beim Start aufrufen. Weitere Aufrufe tun nichts.</summary>
    public static void Enable()
    {
        if (_enabled) return;
        _enabled = true;
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotFocus), true);
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnLostFocus), true);
        // Wer tippt oder klickt, braucht keinen Tastaturrahmen mehr.
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => Hide()), true);
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.PreviewStylusDownEvent, new StylusDownEventHandler((_, _) => Hide()), true);
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.PreviewTouchDownEvent, new EventHandler<TouchEventArgs>((_, _) => Hide()), true);
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Das Ereignis läuft durch alle Elternelemente; nur das Element selbst zählt.
        if (sender != e.NewFocus) return;
        Hide();
        if (InputManager.Current.MostRecentInputDevice is not KeyboardDevice) return;
        if (e.NewFocus is not (ButtonBase or ListBoxItem or Slider)) return; // Textfelder zeigen ihren Cursor
        var element = (UIElement)e.NewFocus;
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer is null) return;
        _frame = new FrameAdorner(element);
        layer.Add(_frame);
    }

    private static void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender == e.OldFocus && _frame?.AdornedElement == sender) Hide();
    }

    private static void Hide()
    {
        if (_frame is null) return;
        AdornerLayer.GetAdornerLayer(_frame.AdornedElement)?.Remove(_frame);
        _frame = null;
    }

    /// <summary>Abgerundetes Rechteck knapp außerhalb des Elements, im Abstand seines Außenrands.</summary>
    private sealed class FrameAdorner : Adorner
    {
        private const double Gap = 3, Thickness = 2, Corner = 9;

        public FrameAdorner(UIElement element) : base(element) => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            var ink = Application.Current?.TryFindResource("Ink") as Brush ?? Brushes.Black;
            var area = new Rect(AdornedElement.RenderSize);
            area.Inflate(Gap, Gap);
            dc.DrawRoundedRectangle(null, new Pen(ink, Thickness), area, Corner, Corner);
        }
    }
}

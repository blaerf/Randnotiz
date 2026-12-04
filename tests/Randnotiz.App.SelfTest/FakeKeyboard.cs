using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Randnotiz.App.SelfTest;

/// <summary>Nachgebaute Tastatur: Tasten kommen an derselben Stelle an wie von Windows. So setzt WPF die
/// Tastatur als zuletzt benutztes Gerät und bewegt den Fokus mit Tab selbst. Interna, deshalb Reflection.</summary>
internal static class FakeKeyboard
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Assembly Core = typeof(Keyboard).Assembly;

    public static void Press(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window)!;
        Send(source, "Activate", key);
        Send(source, "KeyDown", key);
        Send(source, "KeyUp", key);
    }

    private static void Send(PresentationSource source, string action, Key key)
    {
        var actions = Enum.Parse(Core.GetType("System.Windows.Input.RawKeyboardActions", true)!, action);
        var report = Activator.CreateInstance(Core.GetType("System.Windows.Input.RawKeyboardInputReport", true)!, Any, null,
            [source, InputMode.Foreground, Environment.TickCount, actions, 0, false, false, KeyInterop.VirtualKeyFromKey(key), IntPtr.Zero], null)!;
        var args = (InputEventArgs)Activator.CreateInstance(Core.GetType("System.Windows.Input.InputReportEventArgs", true)!, Any, null,
            [Keyboard.PrimaryDevice, report], null)!;
        args.RoutedEvent = (RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
        InputManager.Current.ProcessInput(args);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Randnotiz.App;

/// <summary>Öffnet die Bildschirmtastatur von Windows, sobald ein Textfeld mit Finger oder Stift angetippt wird (ab 0.15.0).
/// WPF tut das nicht zuverlässig von sich aus; die App hat deshalb früher eine eigene Tastatur mitgebracht.
/// Mit angestecktem Type Cover tippt man mit der Maus oder gar nicht ins Feld, dann geschieht nichts.</summary>
public static class TouchKeyboard
{
    /// <summary>Zählt die Aufrufe, auch wenn Windows (etwa unter Wine) keine Tastatur bietet. Für den Selbsttest.</summary>
    public static int Requests { get; private set; }

    private static bool _registered;

    /// <summary>Einmal beim Start: gilt für alle Textfelder der App, auch in Dialogen. Weitere Aufrufe tun nichts.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.StylusUpEvent, new StylusEventHandler(OnStylusUp), handledEventsToo: true);
    }

    private static void OnStylusUp(object sender, StylusEventArgs e)
    {
        if (sender is not TextBox { IsEnabled: true, IsReadOnly: false } box) return;
        // Erst wenn das Feld den Fokus hat, sonst landen die Tasten anderswo.
        box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!box.IsKeyboardFocusWithin) return;
            Requests++;
            if (Window.GetWindow(box) is { } window) TryShow(new WindowInteropHelper(window).Handle);
        });
    }

    // Aus dem Windows SDK (inputpaneinterop.h, Windows.UI.ViewManagement.InputPane). Beide erben von IInspectable;
    // dessen drei Methoden stehen deshalb vorn, damit die Reihenfolge in der Tabelle stimmt.
    [ComImport, Guid("75CF2C57-9195-4931-8332-F0B409E916AF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputPaneInterop
    {
        void GetIids(out int count, out IntPtr ids);
        void GetRuntimeClassName(out IntPtr name);
        void GetTrustLevel(out int level);
        [PreserveSig] int GetForWindow(IntPtr window, in Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object? pane);
    }

    [ComImport, Guid("8A6B3F26-7090-4793-944C-C3F2CDE26276"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputPane2
    {
        void GetIids(out int count, out IntPtr ids);
        void GetRuntimeClassName(out IntPtr name);
        void GetTrustLevel(out int level);
        [PreserveSig] int TryShow([MarshalAs(UnmanagedType.U1)] out bool shown);
        [PreserveSig] int TryHide([MarshalAs(UnmanagedType.U1)] out bool hidden);
    }

    private const string InputPaneClass = "Windows.UI.ViewManagement.InputPane";

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, int length, out IntPtr handle);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr handle);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr classId, in Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object? factory);

    /// <summary>false: Windows hat keine Tastatur gezeigt (kein Tablet-Windows, Wine, Fehler). Dann bleibt alles wie vorher.</summary>
    private static bool TryShow(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        var name = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(InputPaneClass, InputPaneClass.Length, out name) != 0) return false;
            if (RoGetActivationFactory(name, typeof(IInputPaneInterop).GUID, out var factory) != 0 || factory is not IInputPaneInterop interop) return false;
            if (interop.GetForWindow(window, typeof(IInputPane2).GUID, out var pane) != 0 || pane is not IInputPane2 inputPane) return false;
            return inputPane.TryShow(out var shown) == 0 && shown;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }
}

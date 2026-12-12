using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Randnotiz.App;

/// <summary>Färbt die normale Windows-Titelleiste passend zur App. Das geht ab Windows 11; ältere Versionen ignorieren es.</summary>
internal static class TitleBar
{
    private const int DarkMode = 20, CaptionColor = 35, TextColor = 36; // DWMWA_USE_IMMERSIVE_DARK_MODE, DWMWA_CAPTION_COLOR, DWMWA_TEXT_COLOR

    /// <summary>Ab 0.21.0 auch dunkel: Dann zeichnet Windows die Fensterknöpfe hell.</summary>
    public static void SetColors(Window window, SolidColorBrush background, SolidColorBrush text, bool dark)
    {
        if (SystemParameters.HighContrast) return; // Kontrastfarben des Nutzers behalten
        var handle = new WindowInteropHelper(window).Handle;
        var on = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DarkMode, ref on, sizeof(int));
        Set(handle, CaptionColor, background.Color);
        Set(handle, TextColor, text.Color);
    }

    private static void Set(IntPtr window, int attribute, Color color)
    {
        var value = color.R | color.G << 8 | color.B << 16;
        _ = DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

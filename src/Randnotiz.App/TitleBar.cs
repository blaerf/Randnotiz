using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Randnotiz.App;

/// <summary>Färbt die normale Windows-Titelleiste passend zur App. Das geht ab Windows 11; ältere Versionen ignorieren es.</summary>
internal static class TitleBar
{
    private const int CaptionColor = 35, TextColor = 36; // DWMWA_CAPTION_COLOR, DWMWA_TEXT_COLOR

    public static void SetColors(Window window, SolidColorBrush background, SolidColorBrush text)
    {
        if (SystemParameters.HighContrast) return; // Kontrastfarben des Nutzers behalten
        var handle = new WindowInteropHelper(window).Handle;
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

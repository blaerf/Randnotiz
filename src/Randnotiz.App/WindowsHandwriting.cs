using System.Runtime.InteropServices;

namespace Randnotiz.App;

/// <summary>Schaltet die direkte Windows-Handschrift in Textfeldern ein (Windows 11). Windows sperrt sie für
/// WPF-Programme von sich aus, bis das Programm sie anfordert. Die Erkennung selbst macht Windows.</summary>
internal static class WindowsHandwriting
{
    private enum HandwritingState { Auto = 0, Disabled = 1, Enabled = 2, PointerDelivery = 3 }

    // Aus dem Windows SDK (ShellHandwriting.idl). Die Reihenfolge der Methoden ist wichtig.
    [ComImport, Guid("59714133-8E20-5101-B1AE-D2CD9BAD8CE5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfHandwriting
    {
        [PreserveSig] int GetHandwritingState(out HandwritingState state);
        [PreserveSig] int SetHandwritingState(HandwritingState state);
    }

    private static readonly Guid ThreadManagerClass = new("529A9E6B-6587-4F23-AB9E-9C7D683E3C50");
    private static object? _threadManager; // bleibt am Leben, solange die App läuft

    [DllImport("msctf.dll")]
    private static extern int TF_GetThreadMgr([MarshalAs(UnmanagedType.IUnknown)] out object? manager);

    /// <summary>Im Thread der Oberfläche aufrufen. false: Dieses Windows bietet keine direkte Handschrift;
    /// Textfelder funktionieren dann wie bisher.</summary>
    public static bool TryEnable()
    {
        const int ok = 0;
        try
        {
            _threadManager = GetThreadManager();
            return _threadManager is ITfHandwriting handwriting && handwriting.SetHandwritingState(HandwritingState.Enabled) == ok;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Die Textdienste dieses Threads. WPF hat sie meist schon angelegt.</summary>
    private static object? GetThreadManager()
    {
        if (TF_GetThreadMgr(out var manager) == 0 && manager is not null) return manager;
        return Activator.CreateInstance(Type.GetTypeFromCLSID(ThreadManagerClass, throwOnError: true)!);
    }
}

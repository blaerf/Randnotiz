using System.Runtime.InteropServices;

namespace Randnotiz.HandwritingProbe;

// Aus dem Windows SDK 10.0.28000: ShellHandwriting.idl und msctf.idl. Die Reihenfolge der Methoden ist wichtig.

internal enum HandwritingState { Auto = 0, Disabled = 1, Enabled = 2, PointerDelivery = 3 }
internal enum TargetResponse { None = 0, Proximate = 1, UseSystem = 2, UsePointerDelivery = 3 }
internal enum FocusResponse { None = 0, Focused = 1, FocusedNoCorrections = 2, UseSystem = 3 }

[StructLayout(LayoutKind.Sequential)]
internal struct NativeSize { public int Width, Height; }

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint { public int X, Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect { public int Left, Top, Right, Bottom; }

[ComImport, Guid("59714133-8E20-5101-B1AE-D2CD9BAD8CE5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfHandwriting
{
    [PreserveSig] int GetHandwritingState(out HandwritingState state);
    [PreserveSig] int SetHandwritingState(HandwritingState state);
    [PreserveSig] int RequestHandwritingForPointer(uint pointerId, ulong strokeId, out int accepted, out nint request);
    [PreserveSig] int GetHandwritingDistanceThreshold(out NativeSize pixels);
}

[ComImport, Guid("8E676F4B-1951-530C-74D2-0DFDB76F17EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfDetermineProximateHandwritingTargetArgs
{
    [PreserveSig] int GetPointerTargetInfo(out nint window, out NativePoint screenPoint, out NativeSize threshold);
    [PreserveSig] int SetResponse(TargetResponse response);
}

[ComImport, Guid("5C4EC0E8-E7EE-51C7-6B7A-1CABBEE700E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfFocusHandwritingTargetArgs
{
    [PreserveSig] int GetPointerTargetInfo(out nint window, out NativeRect screenArea, out NativeSize threshold);
    [PreserveSig] int SetResponse(FocusResponse response);
}

[ComVisible(true), Guid("3575A140-A10F-555F-35F9-45C865EB93BE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ITfHandwritingSink
{
    [PreserveSig] int DetermineProximateHandwritingTarget([MarshalAs(UnmanagedType.IUnknown)] object args);
    [PreserveSig] int FocusHandwritingTarget([MarshalAs(UnmanagedType.IUnknown)] object args);
}

[ComImport, Guid("4EA48A35-60AE-446F-8FD6-E6A8D82459F7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ITfSource
{
    [PreserveSig] int AdviseSink(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] object sink, out uint cookie);
    [PreserveSig] int UnadviseSink(uint cookie);
}

internal static class TextServices
{
    private static readonly Guid ThreadManagerClass = new("529A9E6B-6587-4F23-AB9E-9C7D683E3C50");

    [DllImport("msctf.dll")]
    private static extern int TF_GetThreadMgr([MarshalAs(UnmanagedType.IUnknown)] out object? manager);

    /// <summary>Die Textdienste dieses Threads. WPF hat sie meist schon angelegt.</summary>
    public static object GetThreadManager()
    {
        if (TF_GetThreadMgr(out var manager) == 0 && manager is not null) return manager;
        return Activator.CreateInstance(Type.GetTypeFromCLSID(ThreadManagerClass, true)!)!;
    }
}

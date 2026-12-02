using System.Runtime.InteropServices;

namespace Randnotiz.Core;

/// <summary>Schmale Anbindung an PDFium. PDFium ist nicht threadsicher: alles läuft unter Gate.</summary>
internal static unsafe partial class Pdfium
{
    private const string Lib = "pdfium";
    public static readonly Lock Gate = new();
    private static bool _ready;

    public static void EnsureReady()
    {
        if (_ready) return;
        FPDF_InitLibrary();
        _ready = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccess
    {
        public CULong Length;
        public delegate* unmanaged[Cdecl]<void*, CULong, byte*, CULong, int> GetBlock;
        public void* Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, void*, CULong, int> WriteBlock;
        public nint Target; // eigener Zusatz hinter der PDFium-Struktur: GCHandle auf den Stream
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix { public float A, B, C, D, E, F; }

    [LibraryImport(Lib)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial nint FPDF_LoadMemDocument64(byte* data, nuint size, byte* password);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetLastError();
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint doc);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint doc, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Lib)] public static partial int FPDF_DeviceToPage(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int dx, int dy, out double px, out double py);
    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int w, int h, int format, byte* buffer, int stride);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_FillRect(nint bmp, int l, int t, int w, int h, CULong argb);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bmp);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPageBitmap(nint bmp, nint page, int x, int y, int w, int h, int rotate, int flags);
    [LibraryImport(Lib)] public static partial nint FPDF_CreateNewDocument();
    [LibraryImport(Lib)] public static partial int FPDF_ImportPagesByIndex(nint dest, nint src, int* indices, CULong count, int index);
    [LibraryImport(Lib)] public static partial nint FPDFPage_New(nint doc, int index, double w, double h);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotCount(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPage_GetAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetSubtype(nint annot);
    [LibraryImport(Lib)] public static partial void FPDFPage_CloseAnnot(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFPage_Flatten(nint page, int flag);
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_CreateNewPath(float x, float y);
    [LibraryImport(Lib)] public static partial int FPDFPath_MoveTo(nint path, float x, float y);
    [LibraryImport(Lib)] public static partial int FPDFPath_LineTo(nint path, float x, float y);
    [LibraryImport(Lib)] public static partial int FPDFPath_Close(nint path);
    [LibraryImport(Lib)] public static partial int FPDFPath_SetDrawMode(nint path, int fillMode, int stroke);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetFillColor(nint obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetMatrix(nint obj, Matrix* m);
    [LibraryImport(Lib)] public static partial void FPDFPage_InsertObject(nint page, nint obj);
    [LibraryImport(Lib)] public static partial int FPDFPage_GenerateContent(nint page);
    [LibraryImport(Lib)] public static partial nint FPDF_NewXObjectFromPage(nint dest, nint src, int index);
    [LibraryImport(Lib)] public static partial void FPDF_CloseXObject(nint xobject);
    [LibraryImport(Lib)] public static partial nint FPDF_NewFormObjectFromXObject(nint xobject);
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_NewImageObj(nint doc);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_LoadJpegFileInline(nint* pages, int count, nint img, FileAccess* access);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_SetBitmap(nint* pages, int count, nint img, nint bmp);
    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(nint doc, FileWrite* writer, CULong flags);

    /// <summary>Im Speicher gehaltenes PDF-Dokument. Nur unter Gate benutzen.</summary>
    public sealed class Document : IDisposable
    {
        private readonly byte* _data;
        public nint Handle { get; private set; }

        public Document(byte[] bytes)
        {
            EnsureReady();
            _data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, bytes.Length));
            bytes.CopyTo(new Span<byte>(_data, bytes.Length));
            Handle = FPDF_LoadMemDocument64(_data, (nuint)bytes.Length, null);
            if (Handle != 0) return;
            var error = FPDF_GetLastError().Value;
            NativeMemory.Free(_data);
            throw new RandnotizException(error == 4
                ? "Die PDF ist mit einem Passwort geschützt. Bitte zuerst eine ungeschützte Kopie speichern."
                : "Die PDF kann nicht gelesen werden. Die Datei ist beschädigt oder kein gültiges PDF.");
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            FPDF_CloseDocument(Handle);
            NativeMemory.Free(_data);
            Handle = 0;
        }
    }
}

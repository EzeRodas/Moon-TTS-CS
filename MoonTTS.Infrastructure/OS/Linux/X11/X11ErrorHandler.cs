using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MoonTTS.Infrastructure.OS.Linux.X11;

/* File Structure:
        - X11ErrorHandler (Class)
            - EnsureInstalled() : void
            - HandleError(nint display, XErrorEvent* errorEvent) : int
            - XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> handler) : nint
*/

/* Installs a single process-wide, AOT-safe X11 error handler shared by shortcut and overlay clients
   so competing XSetErrorHandler registrations never overwrite each other */
internal static partial class X11ErrorHandler
{
    private static int s_installed;

    /* Installs the shared non-fatal X11 error handler exactly once per process */
    public static unsafe void EnsureInstalled()
    {
        if (Interlocked.Exchange(ref s_installed, 1) == 0)
            _ = XSetErrorHandler(&HandleError);
    }

    /* Logs non-fatal X11 protocol errors (e.g. BadAccess / BadWindow) without aborting the process */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int HandleError(nint display, XErrorEvent* errorEvent)
    {
        if (errorEvent != null)
            Console.Error.WriteLine($"[X11] error code={errorEvent->error_code}, request={errorEvent->request_code}");

        return 0;
    }

    [LibraryImport("libX11.so.6")]
    private static unsafe partial nint XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> handler);

    [StructLayout(LayoutKind.Sequential)]
    private struct XErrorEvent
    {
        public int type;
        public nint display;
        public ulong resourceid;
        public ulong serial;
        public byte error_code;
        public byte request_code;
        public byte minor_code;
    }
}

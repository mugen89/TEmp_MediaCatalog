using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Windows' own thumbnails of files, as Explorer shows them: a frame of a video, the picture itself, a song's cover.
/// They come from the shell (<c>IShellItemImageFactory</c>) on two background STA threads. The newest requests are
/// served first, so the tiles in view come before those scrolled past, and cancelled requests are skipped. The app
/// writes nothing: Windows keeps its own thumbnail cache. Files Windows makes no thumbnail for (unknown types, some
/// codecs) give null, and the caller shows its placeholder.
/// </summary>
internal static class ShellThumbs
{
    private static readonly BlockingCollection<Action> Queue = new(new ConcurrentStack<Action>());

    static ShellThumbs()
    {
        for (var i = 0; i < 2; i++)
        {
            var t = new Thread(() => { foreach (var work in Queue.GetConsumingEnumerable()) work(); })
            {
                IsBackground = true, Name = "Shell thumbnails", Priority = ThreadPriority.BelowNormal,
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    /// <summary>The file's thumbnail, at least <paramref name="size"/> pixels on its longer side when Windows has one that big.</summary>
    public static Task<BitmapSource?> GetAsync(string file, int size, CancellationToken ct)
    {
        var done = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(() =>
        {
            if (ct.IsCancellationRequested) { done.TrySetCanceled(ct); return; }
            try { done.TrySetResult(Make(file, size)); }
            catch { done.TrySetResult(null); }
        });
        return done.Task;
    }

    private static BitmapSource? Make(string file, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null) return null;
        try
        {
            var side = Math.Clamp(size, 32, 1024);
            if (factory.GetImage(new NativeSize(side, side), ThumbnailOnly | BiggerSizeOk, out var bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            try
            {
                var img = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                return img;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    // SIIGBF flags: a size above the one asked is fine; a thumbnail only, never the file type's icon.
    private const int BiggerSizeOk = 0x1, ThumbnailOnly = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int cx, int cy)
    {
        public readonly int Cx = cx, Cy = cy;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// True fullscreen for a window with <c>WindowChrome</c>: a maximized chrome window stops at the work area, so the
/// Windows taskbar stays on top of the bottom of the video (and its timeline can't be reached). This sizes the window
/// to the whole monitor instead and keeps it above the taskbar while it is the active window.
/// </summary>
public sealed class FullscreenHelper(Window window)
{
    private Rect _bounds;
    private WindowState _state;
    private WindowStyle _style;
    private ResizeMode _resize;
    private bool _on;

    public bool IsOn => _on;

    public void Enter()
    {
        if (_on) return;
        _on = true;
        _state = window.WindowState;
        _style = window.WindowStyle;
        _resize = window.ResizeMode;
        _bounds = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        var hwnd = new WindowInteropHelper(window).Handle;
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.WindowState = WindowState.Normal;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            var r = info.rcMonitor;
            SetWindowPos(hwnd, HWND_TOPMOST, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }
        else window.WindowState = WindowState.Maximized; // no monitor info: the old way
        window.Topmost = true;
        window.Activated += OnActivated;
        window.Deactivated += OnDeactivated;
    }

    public void Exit()
    {
        if (!_on) return;
        _on = false;
        window.Activated -= OnActivated;
        window.Deactivated -= OnDeactivated;
        window.Topmost = false;
        window.WindowStyle = _style == WindowStyle.None ? WindowStyle.SingleBorderWindow : _style;
        window.ResizeMode = _resize == ResizeMode.NoResize ? ResizeMode.CanResize : _resize;
        window.WindowState = WindowState.Normal;
        if (!_bounds.IsEmpty && _bounds.Width > 0)
        {
            window.Left = _bounds.Left;
            window.Top = _bounds.Top;
            window.Width = _bounds.Width;
            window.Height = _bounds.Height;
        }
        if (_state == WindowState.Maximized) window.WindowState = WindowState.Maximized;
    }

    // Above the taskbar only while active, so switching to another app (Alt+Tab) still works normally.
    private void OnActivated(object? sender, EventArgs e) => window.Topmost = true;
    private void OnDeactivated(object? sender, EventArgs e) => window.Topmost = false;

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

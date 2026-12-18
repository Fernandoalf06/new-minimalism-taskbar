using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassShell.Win32Interop;

public sealed class AppBarHelper : IDisposable
{
    private readonly Window _window;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private int _callbackMessage;
    private bool _isRegistered;
    private double _desiredHeightDip;
    private bool _syncWpfBoundsOnPosChanged = true;
    private readonly Dictionary<IntPtr, int> _pushedSnappedOriginalTopPx = new();

    public event Action<bool>? FullscreenStateChanged;
    public bool IsFullscreenActive { get; private set; }

    public AppBarHelper(Window window)
    {
        _window = window;
    }

    public void RegisterTopBar(double heightDip, bool syncWpfWindowBounds = true)
    {
        _desiredHeightDip = heightDip;
        _syncWpfBoundsOnPosChanged = syncWpfWindowBounds;
        _hwnd = new WindowInteropHelper(_window).Handle;
        if (_hwnd == IntPtr.Zero) return;

        if (_hwndSource == null)
        {
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }

        if (!_isRegistered)
        {
            _callbackMessage = NativeMethods.RegisterWindowMessage("GlassShell_AppBar_Callback");
            var abd = CreateAppBarData();
            abd.uCallbackMessage = _callbackMessage;
            NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref abd);
            _isRegistered = true;
        }

        UpdateTopBarPosition(heightDip, syncWpfWindowBounds);
    }

    public void UpdateTopBarPosition(double heightDip, bool syncWpfWindowBounds = true)
    {
        _desiredHeightDip = heightDip;
        if (!_isRegistered || _hwnd == IntPtr.Zero)
        {
            if (syncWpfWindowBounds)
                PositionWindowWithoutAppBar(heightDip);
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(_window);
        int screenWidthPx = (int)Math.Round(SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX);
        int heightPx = Math.Max(20, (int)Math.Round(heightDip * dpi.DpiScaleY));

        var abd = CreateAppBarData();
        abd.uEdge = NativeMethods.ABE_TOP;
        abd.rc = new RECT
        {
            Left = 0,
            Top = 0,
            Right = screenWidthPx,
            Bottom = heightPx
        };

        NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref abd);
        abd.rc.Bottom = abd.rc.Top + heightPx;
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref abd);

        if (syncWpfWindowBounds)
        {
            _window.Left = abd.rc.Left / dpi.DpiScaleX;
            _window.Top = abd.rc.Top / dpi.DpiScaleY;
            _window.Width = abd.rc.Width / dpi.DpiScaleX;
            _window.Height = abd.rc.Height / dpi.DpiScaleY;

            NativeMethods.SetWindowPos(
                _hwnd,
                IsFullscreenActive ? NativeMethods.HWND_BOTTOM : NativeMethods.HWND_TOPMOST,
                abd.rc.Left,
                abd.rc.Top,
                abd.rc.Width,
                abd.rc.Height,
                NativeMethods.SWP_NOACTIVATE);
        }
    }

    public void PositionWindowWithoutAppBar(double heightDip)
    {
        _desiredHeightDip = heightDip;
        _window.Left = 0;
        _window.Top = 0;
        _window.Width = SystemParameters.PrimaryScreenWidth;
        _window.Height = heightDip;
    }

    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero || IsFullscreenActive) return;

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public void Unregister()
    {
        if (_isRegistered && _hwnd != IntPtr.Zero)
        {
            var abd = CreateAppBarData();
            NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
            _isRegistered = false;
        }
    }

    /// <summary>
    /// Ensures all visible maximized AND top-snapped split-screen windows (including Electron/Chromium apps)
    /// snap cleanly below TopBar on hover reveal and return cleanly to Y=0 when TopBar hides.
    /// </summary>
    public void SyncMaximizedWindowsToCurrentWorkArea(bool pushingDown)
    {
        SyncMaximizedAndSnappedOnce(pushingDown, clearSnappedMapAfterRestore: false);

        // Schedule a brief follow-up pass so Chromium/Electron windows finish settling after SPI_GETWORKAREA updates
        _window.Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(65);
            SyncMaximizedAndSnappedOnce(pushingDown, clearSnappedMapAfterRestore: true);
        });
    }

    private void SyncMaximizedAndSnappedOnce(bool pushingDown, bool clearSnappedMapAfterRestore)
    {
        try
        {
            if (!NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETWORKAREA, 0, out var workArea, 0))
                return;

            if (workArea.Width <= 100 || workArea.Height <= 100)
                return;

            uint ownPid = (uint)Environment.ProcessId;
            var primaryMon = NativeMethods.MonitorFromPoint(new POINT { X = 1, Y = 1 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            bool hasMi = NativeMethods.GetMonitorInfo(primaryMon, ref mi);
            int monHeight = hasMi ? mi.rcMonitor.Height : 1080;

            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                    return true;

                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 && (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
                    return true;

                if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0 || pid == ownPid)
                    return true;

                var clsSb = new StringBuilder(128);
                NativeMethods.GetClassName(hwnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (!NativeMethods.GetWindowRect(hwnd, out var winRc))
                    return true;

                var winMon = NativeMethods.MonitorFromPoint(
                    new POINT { X = winRc.Left + (winRc.Width / 2), Y = winRc.Top + (winRc.Height / 2) },
                    NativeMethods.MONITOR_DEFAULTTOPRIMARY);
                if (winMon != primaryMon)
                    return true;

                if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out RECT extRc, Marshal.SizeOf<RECT>()) != 0)
                    extRc = winRc;

                int padL = Math.Max(0, extRc.Left - winRc.Left);
                int padT = Math.Max(0, extRc.Top - winRc.Top);
                int padR = Math.Max(0, winRc.Right - extRc.Right);
                int padB = Math.Max(0, winRc.Bottom - extRc.Bottom);

                if (NativeMethods.IsZoomed(hwnd))
                {
                    if (Math.Abs(extRc.Top - workArea.Top) > 1 || Math.Abs(extRc.Bottom - workArea.Bottom) > 1)
                    {
                        NativeMethods.SetWindowPos(
                            hwnd,
                            IntPtr.Zero,
                            workArea.Left - padL,
                            workArea.Top - padT,
                            workArea.Width + padL + padR,
                            workArea.Height + padT + padB,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
                    }
                    return true;
                }

                // Handle non-zoomed snapped/split-screen windows touching the top edge
                if (pushingDown)
                {
                    if (extRc.Top < workArea.Top - 1 && extRc.Height >= monHeight * 0.42)
                    {
                        _pushedSnappedOriginalTopPx.TryAdd(hwnd, extRc.Top);
                        int newExtHeight = Math.Max(120, extRc.Bottom - workArea.Top);
                        NativeMethods.SetWindowPos(
                            hwnd,
                            IntPtr.Zero,
                            extRc.Left - padL,
                            workArea.Top - padT,
                            extRc.Width + padL + padR,
                            newExtHeight + padT + padB,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
                    }
                }
                else if (_pushedSnappedOriginalTopPx.TryGetValue(hwnd, out int origTopPx))
                {
                    if (Math.Abs(extRc.Top - origTopPx) > 1)
                    {
                        int newExtHeight = Math.Max(120, extRc.Bottom - origTopPx);
                        NativeMethods.SetWindowPos(
                            hwnd,
                            IntPtr.Zero,
                            extRc.Left - padL,
                            origTopPx - padT,
                            extRc.Width + padL + padR,
                            newExtHeight + padT + padB,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
                    }
                }

                return true;
            }, IntPtr.Zero);

            if (!pushingDown && clearSnappedMapAfterRestore)
            {
                _pushedSnappedOriginalTopPx.Clear();
            }
        }
        catch { }
    }

    private APPBARDATA CreateAppBarData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_isRegistered && msg == _callbackMessage)
        {
            int code = wParam.ToInt32();
            if (code == NativeMethods.ABN_POSCHANGED)
            {
                _window.Dispatcher.BeginInvoke(() => UpdateTopBarPosition(_desiredHeightDip, _syncWpfBoundsOnPosChanged));
            }
            else if (code == NativeMethods.ABN_FULLSCREENAPP)
            {
                bool requestedFullscreen = lParam != IntPtr.Zero;
                bool verifiedFullscreen = requestedFullscreen && IsForegroundTrulyFullscreen();

                if (IsFullscreenActive != verifiedFullscreen)
                {
                    IsFullscreenActive = verifiedFullscreen;
                    NativeMethods.SetWindowPos(
                        _hwnd,
                        verifiedFullscreen ? NativeMethods.HWND_BOTTOM : NativeMethods.HWND_TOPMOST,
                        0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    FullscreenStateChanged?.Invoke(verifiedFullscreen);
                }
            }
        }
        return IntPtr.Zero;
    }

    private static bool IsForegroundTrulyFullscreen()
    {
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || !NativeMethods.IsWindowVisible(fg))
                return false;

            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId)
                return false;

            var sb = new StringBuilder(128);
            NativeMethods.GetClassName(fg, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!NativeMethods.GetWindowRect(fg, out var rc))
                return false;

            var mon = NativeMethods.MonitorFromPoint(new POINT { X = rc.Left + 10, Y = rc.Top + 10 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(mon, ref mi))
                return false;

            // Only treat as fullscreen if the window actually covers the primary monitor's full monitor rect
            return rc.Left <= mi.rcMonitor.Left + 2 &&
                   rc.Top <= mi.rcMonitor.Top + 2 &&
                   rc.Right >= mi.rcMonitor.Right - 2 &&
                   rc.Bottom >= mi.rcMonitor.Bottom - 2;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        Unregister();
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}

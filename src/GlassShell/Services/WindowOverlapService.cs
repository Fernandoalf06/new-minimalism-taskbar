using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public sealed class WindowOverlapService : IDisposable
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelOverflowForXamlIsland",
        "Xaml_WindowedPopupClass",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass",
        "Windows.UI.Core.CoreWindow"
    };

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _reconcileTimer;
    private readonly List<IntPtr> _hooks = new();
    private NativeMethods.WinEventDelegate? _winEventDelegate;

    private volatile bool _dirty;
    private volatile bool _isMoveSizeActive;
    private DateTime _moveSizeStartUtc = DateTime.MinValue;
    private bool _renderHooked;
    private string _lastSignature = string.Empty;

    public bool HasTopDockingWindow { get; private set; }
    public bool HasBottomDockingWindow { get; private set; }
    public bool IsFullscreenActive { get; private set; }
    public bool HasMaximizedWindow => HasTopDockingWindow || HasBottomDockingWindow;
    public IReadOnlyList<RECT> VisibleWindowRectsPx { get; private set; } = Array.Empty<RECT>();

    public event Action? StateChanged;

    public WindowOverlapService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _reconcileTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(320)
        };
        _reconcileTimer.Tick += (_, _) => ScanNow(forceNotify: false);
    }

    public void Start()
    {
        InstallHooks();
        ScanNow(forceNotify: true);
        _reconcileTimer.Start();
    }

    public void RefreshNow() => ScanNow(forceNotify: true);

    public List<RECT> ComputeLocalOverlaps(RECT barScreenRectPx)
    {
        var result = new List<RECT>();
        int barW = barScreenRectPx.Width;
        int barH = barScreenRectPx.Height;
        if (barW <= 0 || barH <= 0) return result;

        foreach (var win in VisibleWindowRectsPx)
        {
            int left = Math.Max(barScreenRectPx.Left, win.Left);
            int top = Math.Max(barScreenRectPx.Top, win.Top);
            int right = Math.Min(barScreenRectPx.Right, win.Right);
            int bottom = Math.Min(barScreenRectPx.Bottom, win.Bottom);

            if (right > left && bottom > top)
            {
                result.Add(new RECT
                {
                    Left = left - barScreenRectPx.Left,
                    Top = top - barScreenRectPx.Top,
                    Right = right - barScreenRectPx.Left,
                    Bottom = bottom - barScreenRectPx.Top
                });
            }
        }

        return result;
    }

    private void InstallHooks()
    {
        _winEventDelegate = OnWinEvent;
        uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;

        TryHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, flags);
        TryHook(NativeMethods.EVENT_SYSTEM_MOVESIZESTART, NativeMethods.EVENT_SYSTEM_MOVESIZEEND, flags);
        TryHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND, flags);
        TryHook(NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_HIDE, flags);
        TryHook(NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, flags);
    }

    private void TryHook(uint min, uint max, uint flags)
    {
        if (_winEventDelegate == null) return;
        IntPtr hook = NativeMethods.SetWinEventHook(min, max, IntPtr.Zero, _winEventDelegate, 0, 0, flags);
        if (hook != IntPtr.Zero)
            _hooks.Add(hook);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;

        if (eventType == NativeMethods.EVENT_SYSTEM_MOVESIZESTART)
        {
            _isMoveSizeActive = true;
            _moveSizeStartUtc = DateTime.UtcNow;
        }
        else if (eventType == NativeMethods.EVENT_SYSTEM_MOVESIZEEND)
        {
            _isMoveSizeActive = false;
            _moveSizeStartUtc = DateTime.MinValue;
        }

        _dirty = true;
        if (!_renderHooked)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Send, EnsureRenderTickHooked);
        }
    }

    private void EnsureRenderTickHooked()
    {
        if (_renderHooked) return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderHooked = true;
    }

    private void StopRenderTick()
    {
        if (!_renderHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_isMoveSizeActive &&
            (DateTime.UtcNow - _moveSizeStartUtc).TotalMilliseconds > 300 &&
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0)
        {
            _isMoveSizeActive = false;
            _dirty = true;
        }

        if (_dirty || _isMoveSizeActive)
        {
            _dirty = false;
            ScanNow(forceNotify: false);
        }

        if (!_dirty && !_isMoveSizeActive)
        {
            StopRenderTick();
        }
    }

    private void ScanNow(bool forceNotify)
    {
        try
        {
            if (_isMoveSizeActive &&
                (DateTime.UtcNow - _moveSizeStartUtc).TotalMilliseconds > 300 &&
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0)
            {
                _isMoveSizeActive = false;
            }
            var rects = new List<RECT>(16);
            bool anyTopDock = false;
            bool anyBottomDock = false;

            var primaryMon = NativeMethods.MonitorFromPoint(new POINT { X = 1, Y = 1 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            bool hasPrimaryMi = NativeMethods.GetMonitorInfo(primaryMon, ref mi);

            int topThresholdPx = hasPrimaryMi ? Math.Max(mi.rcMonitor.Top + 6, mi.rcWork.Top + 6) : 6;
            int bottomThresholdPx = hasPrimaryMi ? mi.rcMonitor.Bottom - 68 : 1012;
            int monWidth = hasPrimaryMi ? mi.rcMonitor.Width : 1920;
            int monHeight = hasPrimaryMi ? mi.rcMonitor.Height : 1080;

            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                    return true;

                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
                bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
                if (isToolWindow && !isAppWindow)
                    return true;

                IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
                if (owner != IntPtr.Zero && !isAppWindow)
                    return true;

                if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0 || pid == _ownPid)
                    return true;

                var clsSb = new StringBuilder(128);
                NativeMethods.GetClassName(hwnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (IgnoredClasses.Contains(cls))
                    return true;

                if (!TryGetVisibleWindowRect(hwnd, out var rc))
                    return true;

                if (rc.Width < 24 || rc.Height < 24)
                    return true;

                rects.Add(rc);

                bool onPrimary = !hasPrimaryMi || IntersectsMonitor(rc, mi.rcMonitor);
                if (onPrimary)
                {
                    if (NativeMethods.IsZoomed(hwnd))
                    {
                        anyTopDock = true;
                        anyBottomDock = true;
                    }
                    else if (!_isMoveSizeActive)
                    {
                        bool touchesTop = rc.Top <= topThresholdPx;
                        bool touchesBottom = rc.Bottom >= bottomThresholdPx;
                        bool fullHeightSnap = touchesTop && touchesBottom;
                        bool largeTileSnap = rc.Width >= monWidth * 0.42 && rc.Height >= monHeight * 0.42;

                        if (fullHeightSnap || (largeTileSnap && touchesTop))
                            anyTopDock = true;
                        if (fullHeightSnap || (largeTileSnap && touchesBottom))
                            anyBottomDock = true;
                    }
                }

                return true;
            }, IntPtr.Zero);

            if (_isMoveSizeActive)
            {
                // Keep existing dock/auto-hide state steady mid-drag so dragging doesn't flicker
                anyTopDock = HasTopDockingWindow;
                anyBottomDock = HasBottomDockingWindow;
            }

            bool isFullscreen = ComputeIsForegroundFullscreen(primaryMon, mi, hasPrimaryMi);

            var sbSig = new StringBuilder(256);
            sbSig.Append(anyTopDock ? '1' : '0')
                 .Append(anyBottomDock ? '1' : '0')
                 .Append(isFullscreen ? '1' : '0');
            foreach (var r in rects)
            {
                sbSig.Append('|').Append(r.Left).Append(',').Append(r.Top).Append(',').Append(r.Right).Append(',').Append(r.Bottom);
            }

            string sig = sbSig.ToString();
            if (forceNotify || sig != _lastSignature)
            {
                _lastSignature = sig;
                HasTopDockingWindow = anyTopDock;
                HasBottomDockingWindow = anyBottomDock;
                IsFullscreenActive = isFullscreen;
                VisibleWindowRectsPx = rects;
                StateChanged?.Invoke();
            }
        }
        catch { }
    }

    private bool ComputeIsForegroundFullscreen(IntPtr primaryMon, MONITORINFO primaryMi, bool hasPrimaryMi)
    {
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || !NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
                return false;

            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == _ownPid)
                return false;

            var clsSb = new StringBuilder(128);
            NativeMethods.GetClassName(fg, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (IgnoredClasses.Contains(cls))
                return false;

            if (!NativeMethods.GetWindowRect(fg, out var rc))
                return false;

            if (hasPrimaryMi)
            {
                var fgMon = NativeMethods.MonitorFromPoint(
                    new POINT { X = rc.Left + (rc.Width / 2), Y = rc.Top + (rc.Height / 2) },
                    NativeMethods.MONITOR_DEFAULTTOPRIMARY);
                if (fgMon != primaryMon)
                    return false;

                bool coversMonitor = rc.Left <= primaryMi.rcMonitor.Left + 2 &&
                                     rc.Top <= primaryMi.rcMonitor.Top + 2 &&
                                     rc.Right >= primaryMi.rcMonitor.Right - 2 &&
                                     rc.Bottom >= primaryMi.rcMonitor.Bottom - 2;
                if (!coversMonitor)
                    return false;
            }

            bool isZoomed = NativeMethods.IsZoomed(fg);
            long style = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_STYLE).ToInt64();
            if (isZoomed && (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION)
                return false;

            if (NativeMethods.SHQueryUserNotificationState(out int quns) == 0 &&
                (quns == NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN || quns == NativeMethods.QUNS_BUSY))
            {
                return true;
            }

            return !isZoomed &&
                   (style & NativeMethods.WS_CAPTION) != NativeMethods.WS_CAPTION &&
                   (style & NativeMethods.WS_THICKFRAME) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetVisibleWindowRect(IntPtr hwnd, out RECT rc)
    {
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rc, Marshal.SizeOf<RECT>()) == 0)
            return true;
        return NativeMethods.GetWindowRect(hwnd, out rc);
    }

    private static bool IntersectsMonitor(RECT a, RECT b)
        => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    public void Dispose()
    {
        StopRenderTick();
        _reconcileTimer.Stop();
        foreach (var h in _hooks)
        {
            NativeMethods.UnhookWinEvent(h);
        }
        _hooks.Clear();
    }
}

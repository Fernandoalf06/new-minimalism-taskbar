using System.Timers;
using Timer = System.Timers.Timer;

namespace GlassShell.Win32Interop;

public static class TaskbarHider
{
    private static readonly object SyncLock = new();
    private static Timer? _watchdogTimer;
    private static bool _isHidden;

    public static void Hide()
    {
        lock (SyncLock)
        {
            _isHidden = true;
            SetTaskbarVisibility(show: false);

            if (_watchdogTimer == null)
            {
                _watchdogTimer = new Timer(2500)
                {
                    AutoReset = true
                };
                _watchdogTimer.Elapsed += (_, _) =>
                {
                    lock (SyncLock)
                    {
                        if (_isHidden)
                            SetTaskbarVisibility(show: false);
                    }
                };
                _watchdogTimer.Start();
            }
        }
    }

    public static void Restore()
    {
        lock (SyncLock)
        {
            _isHidden = false;
            if (_watchdogTimer != null)
            {
                _watchdogTimer.Stop();
                _watchdogTimer.Dispose();
                _watchdogTimer = null;
            }

            SetTaskbarVisibility(show: true);
        }
    }

    private static void SetTaskbarVisibility(bool show)
    {
        int cmd = show ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE;

        IntPtr primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            if (show || NativeMethods.IsWindowVisible(primary))
                NativeMethods.ShowWindow(primary, cmd);
        }

        // Secondary monitors use Shell_SecondaryTrayWnd
        IntPtr secondary = IntPtr.Zero;
        while ((secondary = NativeMethods.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (show || NativeMethods.IsWindowVisible(secondary))
                NativeMethods.ShowWindow(secondary, cmd);
        }
    }
}

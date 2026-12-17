using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using GlassShell.Models;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public sealed class WindowTrackerService : IDisposable
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "NotifyIconOverflowWindow",
        "TopLevelOverflowForXamlIsland",
        "Xaml_WindowedPopupClass",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass"
    };

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "GlassShell",
        "TextInputHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "LockApp",
        "SystemSettingsBroker"
    };

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _debounceTimer;
    private readonly List<IntPtr> _hooks = new();
    private NativeMethods.WinEventDelegate? _winEventDelegate;

    private readonly Dictionary<uint, (string ProcName, string ExePath)> _procCache = new();
    private string _lastForegroundSummary = string.Empty;
    private string _lastRunningSignature = string.Empty;

    public IReadOnlyList<RunningAppInfo> RunningApps { get; private set; } = Array.Empty<RunningAppInfo>();
    public ForegroundAppChangedEventArgs CurrentForeground { get; private set; } = new();

    public event Action<IReadOnlyList<RunningAppInfo>>? RunningAppsChanged;
    public event Action<ForegroundAppChangedEventArgs>? ForegroundAppChanged;

    public WindowTrackerService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(90)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            ScanNow(forceNotify: false);
        };

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _pollTimer.Tick += (_, _) => ScanNow(forceNotify: false);
    }

    public void Start()
    {
        InstallWinEventHooks();
        ScanNow(forceNotify: true);
        _pollTimer.Start();
    }

    public void RefreshNow() => ScanNow(forceNotify: true);

    private void InstallWinEventHooks()
    {
        _winEventDelegate = OnWinEvent;
        uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;

        TryHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, flags);
        TryHook(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_DESTROY, flags);
        TryHook(NativeMethods.EVENT_OBJECT_SHOW, NativeMethods.EVENT_OBJECT_HIDE, flags);
        TryHook(NativeMethods.EVENT_OBJECT_NAMECHANGE, NativeMethods.EVENT_OBJECT_NAMECHANGE, flags);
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
        // Only respond to top-level window events
        if (idObject != 0 || hwnd == IntPtr.Zero) return;

        if (!_debounceTimer.IsEnabled)
            _debounceTimer.Start();
    }

    private void ScanNow(bool forceNotify)
    {
        try
        {
            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
            var grouped = new Dictionary<string, RunningAppInfo>(StringComparer.OrdinalIgnoreCase);
            var activePids = new HashSet<uint>();

            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!IsUserTaskbarWindow(hwnd, out string className, out string title, out uint pid, out string procName, out string exePath))
                    return true;

                activePids.Add(pid);
                string key = BuildAppGroupKey(procName, exePath, className);

                if (!grouped.TryGetValue(key, out var appInfo))
                {
                    string displayName = GetFriendlyAppName(procName, exePath, className, title);
                    appInfo = new RunningAppInfo
                    {
                        Key = key,
                        ProcessId = pid,
                        ProcessName = procName,
                        ExecutablePath = exePath,
                        DisplayName = displayName,
                        ActiveTitle = title,
                        WindowClass = className,
                        ActiveHandle = hwnd,
                        IsForeground = hwnd == fgHwnd
                    };
                    grouped[key] = appInfo;
                }

                appInfo.WindowHandles.Add(hwnd);
                if (hwnd == fgHwnd)
                {
                    appInfo.IsForeground = true;
                    appInfo.ActiveHandle = hwnd;
                }

                return true;
            }, IntPtr.Zero);

            // Prune dead PIDs from cache occasionally
            if (_procCache.Count > 128)
            {
                foreach (var cachedPid in _procCache.Keys.ToList())
                {
                    if (!activePids.Contains(cachedPid))
                        _procCache.Remove(cachedPid);
                }
            }

            // Extract icons lazily for discovered windows
            var list = grouped.Values.ToList();
            foreach (var app in list)
            {
                app.Icon = ShellIconExtractor.GetAppIcon(null, app.ExecutablePath, null, app.ActiveHandle, app.DisplayName);
            }

            // Compute signature so we only raise RunningAppsChanged when membership or foreground changes
            string sig = string.Join("|", list.Select(a => $"{a.Key}:{a.IsForeground}:{a.WindowHandles.Count}"));
            if (forceNotify || sig != _lastRunningSignature)
            {
                _lastRunningSignature = sig;
                RunningApps = list;
                RunningAppsChanged?.Invoke(list);
            }

            // Foreground app summary for TopBar
            var fgArgs = ResolveForegroundSummary(fgHwnd, list);
            string fgSig = $"{fgArgs.AppName}|{fgArgs.WindowTitle}|{fgArgs.WindowHandle}";
            if (forceNotify || fgSig != _lastForegroundSummary)
            {
                _lastForegroundSummary = fgSig;
                CurrentForeground = fgArgs;
                ForegroundAppChanged?.Invoke(fgArgs);
            }
        }
        catch
        {
            // Keep window tracking resilient
        }
    }

    private ForegroundAppChangedEventArgs ResolveForegroundSummary(IntPtr fgHwnd, List<RunningAppInfo> running)
    {
        if (fgHwnd == IntPtr.Zero)
            return new ForegroundAppChangedEventArgs { AppName = "Desktop", WindowTitle = string.Empty, WindowHandle = IntPtr.Zero };

        string cls = GetWindowClassName(fgHwnd);
        if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
        {
            return new ForegroundAppChangedEventArgs { AppName = "Desktop", WindowTitle = string.Empty, WindowHandle = fgHwnd };
        }

        NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPid);
        if (fgPid == _ownPid)
        {
            // Keep existing app name when user opens TopBar/SystemMenu popup
            return CurrentForeground.WindowHandle != IntPtr.Zero
                ? CurrentForeground
                : new ForegroundAppChangedEventArgs { AppName = "GlassShell", WindowTitle = string.Empty, WindowHandle = fgHwnd };
        }

        var match = running.FirstOrDefault(a => a.WindowHandles.Contains(fgHwnd));
        if (match != null)
        {
            return new ForegroundAppChangedEventArgs
            {
                AppName = match.DisplayName,
                WindowTitle = GetWindowTitle(fgHwnd),
                WindowHandle = fgHwnd
            };
        }

        var (procName, exePath) = GetProcessInfo(fgPid, fgHwnd, cls);
        string title = GetWindowTitle(fgHwnd);
        return new ForegroundAppChangedEventArgs
        {
            AppName = GetFriendlyAppName(procName, exePath, cls, title),
            WindowTitle = title,
            WindowHandle = fgHwnd
        };
    }

    private bool IsUserTaskbarWindow(
        IntPtr hwnd,
        out string className,
        out string title,
        out uint pid,
        out string procName,
        out string exePath)
    {
        className = string.Empty;
        title = string.Empty;
        pid = 0;
        procName = string.Empty;
        exePath = string.Empty;

        if (!NativeMethods.IsWindowVisible(hwnd))
            return false;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;

        if (isToolWindow && !isAppWindow)
            return false;

        IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
        if (owner != IntPtr.Zero && !isAppWindow)
            return false;

        // Skip cloaked UWP/virtual-desktop background windows
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        className = GetWindowClassName(hwnd);
        if (IgnoredClasses.Contains(className))
            return false;

        title = GetWindowTitle(hwnd);
        if (string.IsNullOrWhiteSpace(title))
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0 || pid == _ownPid)
            return false;

        (procName, exePath) = GetProcessInfo(pid, hwnd, className);
        if (string.IsNullOrWhiteSpace(procName) || IgnoredProcesses.Contains(procName))
            return false;

        // Explorer hosts desktop/tray internals; only File Explorer (CabinetWClass) belongs in dock
        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            !className.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    private (string ProcName, string ExePath) GetProcessInfo(uint pid, IntPtr hwnd, string className)
    {
        if (_procCache.TryGetValue(pid, out var cached))
        {
            // UWP apps are wrapped inside ApplicationFrameHost; resolve real child core process
            if (!cached.ProcName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                return cached;
        }

        string procName = string.Empty;
        string exePath = string.Empty;

        try
        {
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(512);
                    int size = sb.Capacity;
                    if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size))
                    {
                        exePath = sb.ToString();
                        procName = Path.GetFileNameWithoutExtension(exePath);
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(hProc);
                }
            }
        }
        catch { }

        if (string.IsNullOrEmpty(procName))
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                procName = p.ProcessName;
            }
            catch { }
        }

        if (procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
            className.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
        {
            var uwp = ResolveUwpChildProcess(hwnd, pid);
            if (!string.IsNullOrEmpty(uwp.ProcName))
                return uwp;
        }

        if (pid != 0 && !string.IsNullOrEmpty(procName))
            _procCache[pid] = (procName, exePath);

        return (procName, exePath);
    }

    private (string ProcName, string ExePath) ResolveUwpChildProcess(IntPtr frameHwnd, uint framePid)
    {
        string foundName = string.Empty;
        string foundPath = string.Empty;

        NativeMethods.EnumChildWindows(frameHwnd, (childHwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(childHwnd, out uint childPid);
            if (childPid != 0 && childPid != framePid)
            {
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, childPid);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        var sb = new StringBuilder(512);
                        int size = sb.Capacity;
                        if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size))
                        {
                            foundPath = sb.ToString();
                            foundName = Path.GetFileNameWithoutExtension(foundPath);
                            return false;
                        }
                    }
                    finally
                    {
                        NativeMethods.CloseHandle(hProc);
                    }
                }
            }
            return true;
        }, IntPtr.Zero);

        return (foundName, foundPath);
    }

    private static string BuildAppGroupKey(string procName, string exePath, string className)
    {
        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            className.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
            return "explorer:CabinetWClass";

        if (procName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))
            return "steam";

        return procName.ToLowerInvariant();
    }

    private static string GetFriendlyAppName(string procName, string exePath, string className, string title)
    {
        if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            className.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
            return "File Explorer";

        if (procName.Equals("msedge", StringComparison.OrdinalIgnoreCase))
            return "Microsoft Edge";

        if (procName.Equals("WhatsApp.Root", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
            return "WhatsApp";

        if (procName.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))
            return "Steam";

        if (procName.Equals("CyberSpace", StringComparison.OrdinalIgnoreCase))
            return "Cyberspace";

        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var ver = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(ver.FileDescription) &&
                    !ver.FileDescription.Contains("Application Frame", StringComparison.OrdinalIgnoreCase))
                    return ver.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(ver.ProductName))
                    return ver.ProductName.Trim();
            }
            catch { }
        }

        return string.IsNullOrWhiteSpace(procName) ? title : procName;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public void Dispose()
    {
        _pollTimer.Stop();
        _debounceTimer.Stop();
        foreach (var h in _hooks)
        {
            NativeMethods.UnhookWinEvent(h);
        }
        _hooks.Clear();
    }
}

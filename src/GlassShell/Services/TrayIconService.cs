using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GlassShell.Models;
using GlassShell.Win32Interop;
using Microsoft.Win32;

namespace GlassShell.Services;

public sealed class TrayIconService : IDisposable
{
    private static readonly Dictionary<string, string> KnownFriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vgtray"] = "Riot Vanguard",
        ["RiotClientServices"] = "Riot Client",
        ["nvcontainer"] = "NVIDIA Settings",
        ["NVIDIA Share"] = "NVIDIA Overlay",
        ["Discord"] = "Discord",
        ["steam"] = "Steam",
        ["Spotify"] = "Spotify",
        ["WhatsApp.Root"] = "WhatsApp",
        ["WhatsApp"] = "WhatsApp",
        ["OneDrive"] = "Microsoft OneDrive",
        ["SecurityHealthSystray"] = "Windows Security",
        ["Motrix"] = "Motrix",
        ["handy"] = "Handy",
        ["obs64"] = "OBS Studio",
        ["wallpaper32"] = "Wallpaper Engine",
        ["wallpaper64"] = "Wallpaper Engine",
        ["Overwolf"] = "Overwolf",
        ["CyberSpace"] = "Cyberspace",
        ["GeminiAppLauncher"] = "Google Gemini"
    };

    private static readonly HashSet<string> KnownTrayProcessNames = new(KnownFriendlyNames.Keys, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "GlassShell",
        "powershell",
        "pwsh",
        "cmd",
        "conhost",
        "svchost",
        "dwm",
        "csrss",
        "RuntimeBroker",
        "ApplicationFrameHost",
        "msedgewebview2",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "TextInputHost"
    };

    private readonly WindowTrackerService _windowTracker;
    private readonly DispatcherTimer _refreshTimer;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, string> _registryTooltipsByExeName = new(StringComparer.OrdinalIgnoreCase);
    private string _lastSignature = string.Empty;

    public IReadOnlyList<TrayAppInfo> TrayApps { get; private set; } = Array.Empty<TrayAppInfo>();
    public IReadOnlySet<string> RunningTrayProcessNames { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public event Action<IReadOnlyList<TrayAppInfo>>? TrayAppsChanged;

    public TrayIconService(Dispatcher dispatcher, WindowTrackerService windowTracker)
    {
        _dispatcher = dispatcher;
        _windowTracker = windowTracker;

        LoadRegistryNotifyIconHints();

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _refreshTimer.Tick += (_, _) => ScanNow(forceNotify: false);
    }

    public void Start()
    {
        ScanNow(forceNotify: true);
        _refreshTimer.Start();
    }

    public void RefreshNow() => ScanNow(forceNotify: true);

    private void LoadRegistryNotifyIconHints()
    {
        _registryTooltipsByExeName.Clear();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
            if (root == null) return;

            foreach (string subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = root.OpenSubKey(subName, writable: false);
                    string? exeRaw = sub?.GetValue("ExecutablePath") as string;
                    if (string.IsNullOrWhiteSpace(exeRaw)) continue;

                    string resolved = ResolveKnownFolderPrefix(exeRaw);
                    string fileName = Path.GetFileNameWithoutExtension(resolved);
                    if (string.IsNullOrWhiteSpace(fileName) || ExcludedProcessNames.Contains(fileName))
                        continue;

                    string? tooltip = sub?.GetValue("InitialTooltip") as string;
                    if (!_registryTooltipsByExeName.ContainsKey(fileName) || !string.IsNullOrWhiteSpace(tooltip))
                    {
                        _registryTooltipsByExeName[fileName] = tooltip?.Trim() ?? string.Empty;
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private void ScanNow(bool forceNotify)
    {
        try
        {
            var visibleByProc = _windowTracker.RunningApps
                .GroupBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var found = new Dictionary<string, TrayAppInfo>(StringComparer.OrdinalIgnoreCase);
            var activeProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    string procName = proc.ProcessName;
                    if (string.IsNullOrWhiteSpace(procName) || ExcludedProcessNames.Contains(procName))
                        continue;

                    bool isKnownOrTray = KnownTrayProcessNames.Contains(procName) ||
                                         _registryTooltipsByExeName.ContainsKey(procName);
                    if (!isKnownOrTray)
                        continue;

                    string exePath = TryGetProcessExecutablePath((uint)proc.Id);
                    if (string.IsNullOrWhiteSpace(exePath))
                        continue;

                    activeProcNames.Add(procName);

                    string dedupKey = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
                    if (found.ContainsKey(dedupKey))
                        continue;

                    bool hasVisibleWindow = visibleByProc.TryGetValue(procName, out var visibleApp);
                    IntPtr hwnd = visibleApp?.ActiveHandle ?? IntPtr.Zero;

                    string friendly = GetFriendlyName(procName, exePath);
                    string tooltip = _registryTooltipsByExeName.TryGetValue(procName, out var tip) && !string.IsNullOrWhiteSpace(tip)
                        ? tip
                        : friendly;

                    var icon = ShellIconExtractor.GetAppIcon(null, exePath, null, hwnd, friendly);

                    found[dedupKey] = new TrayAppInfo
                    {
                        ProcessName = procName,
                        ProcessId = (uint)proc.Id,
                        ExecutablePath = exePath,
                        DisplayName = friendly,
                        Tooltip = tooltip,
                        IsBackgroundOnly = !hasVisibleWindow,
                        WindowHandle = hwnd,
                        Icon = icon
                    };
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            // Order: background-only tray apps first (like Vanguard, Riot Client, NVIDIA), then minimized/open ones
            var ordered = found.Values
                .OrderByDescending(t => t.IsBackgroundOnly)
                .ThenBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string sig = string.Join("|", ordered.Select(t => $"{t.ProcessName}:{t.IsBackgroundOnly}"));
            if (forceNotify || sig != _lastSignature)
            {
                _lastSignature = sig;
                TrayApps = ordered;
                RunningTrayProcessNames = activeProcNames;
                TrayAppsChanged?.Invoke(ordered);
            }
        }
        catch { }
    }

    public void OpenOrFocus(TrayAppInfo app)
    {
        if (app.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(app.WindowHandle))
        {
            AppLauncherService.FocusWindow(app.WindowHandle);
            return;
        }

        if (!string.IsNullOrWhiteSpace(app.ExecutablePath) && File.Exists(app.ExecutablePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = app.ExecutablePath,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    public void OpenFileLocation(TrayAppInfo app)
    {
        if (!string.IsNullOrWhiteSpace(app.ExecutablePath))
            AppLauncherService.OpenPathInExplorer(app.ExecutablePath);
    }

    public void EndBackgroundProcess(TrayAppInfo app)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(app.ProcessName))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                }
                catch
                {
                    try { p.Kill(); } catch { }
                }
                finally { p.Dispose(); }
            }
            ScanNow(forceNotify: true);
        }
        catch { }
    }

    private static string GetFriendlyName(string procName, string exePath)
    {
        if (KnownFriendlyNames.TryGetValue(procName, out var known))
            return known;

        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var ver = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(ver.FileDescription))
                    return ver.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(ver.ProductName))
                    return ver.ProductName.Trim();
            }
            catch { }
        }
        return procName;
    }

    private static string TryGetProcessExecutablePath(uint pid)
    {
        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return string.Empty;

        try
        {
            var sb = new StringBuilder(520);
            int size = sb.Capacity;
            return NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref size) ? sb.ToString() : string.Empty;
        }
        finally
        {
            NativeMethods.CloseHandle(hProc);
        }
    }

    private static string ResolveKnownFolderPrefix(string rawPath)
    {
        if (!rawPath.StartsWith("{", StringComparison.Ordinal))
            return rawPath;

        int endBrace = rawPath.IndexOf('}');
        if (endBrace <= 0) return rawPath;

        if (!Guid.TryParse(rawPath[1..endBrace], out var folderGuid))
            return rawPath;

        if (NativeMethods.SHGetKnownFolderPath(folderGuid, 0, IntPtr.Zero, out IntPtr pPath) == 0 && pPath != IntPtr.Zero)
        {
            try
            {
                string folder = Marshal.PtrToStringUni(pPath) ?? string.Empty;
                string remainder = rawPath[(endBrace + 1)..].TrimStart('\\');
                return Path.Combine(folder, remainder);
            }
            finally
            {
                Marshal.FreeCoTaskMem(pPath);
            }
        }
        return rawPath;
    }

    public void Dispose()
    {
        _refreshTimer.Stop();
    }
}

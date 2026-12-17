using System.Diagnostics;
using System.IO;
using GlassShell.Models;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public sealed class AppLauncherService
{
    public bool Launch(DockItemModel item, string? extraArguments = null)
    {
        if (item.Kind == DockItemKind.StartButton)
        {
            KeyboardHelper.SendWinKey();
            return true;
        }

        if (item.Kind == DockItemKind.RecycleBin)
        {
            LaunchShellUri("shell:RecycleBinFolder");
            return true;
        }

        string target = ResolveExecutableOrTarget(item.Target, item.FallbackTarget);
        if (string.IsNullOrWhiteSpace(target))
            return false;

        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return LaunchShellUri(target);

            string baseArgs = string.IsNullOrWhiteSpace(item.Arguments)
                ? string.Empty
                : Environment.ExpandEnvironmentVariables(item.Arguments);

            string combinedArgs = string.IsNullOrWhiteSpace(extraArguments)
                ? baseArgs
                : string.IsNullOrWhiteSpace(baseArgs)
                    ? extraArguments
                    : $"{baseArgs} {extraArguments}";

            var psi = new ProcessStartInfo
            {
                FileName = target,
                Arguments = combinedArgs,
                UseShellExecute = true
            };

            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                psi.WorkingDirectory = dir;

            Process.Start(psi);
            return true;
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(item.FallbackTarget) &&
                !string.Equals(target, item.FallbackTarget, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string fb = Environment.ExpandEnvironmentVariables(item.FallbackTarget);
                    if (fb.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                        return LaunchShellUri(fb);

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = fb,
                        Arguments = extraArguments ?? string.Empty,
                        UseShellExecute = true
                    });
                    return true;
                }
                catch { }
            }
            return false;
        }
    }

    public bool LaunchAsAdmin(DockItemModel item)
    {
        string target = ResolveExecutableOrTarget(item.Target, item.FallbackTarget);
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target,
                Arguments = string.IsNullOrWhiteSpace(item.Arguments)
                    ? string.Empty
                    : Environment.ExpandEnvironmentVariables(item.Arguments),
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void OpenFileLocation(DockItemModel item)
    {
        string target = ResolveExecutableOrTarget(item.Target, item.FallbackTarget);
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return;

        OpenPathInExplorer(target);
    }

    public static void OpenPathInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
            }
            else if (Directory.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{filePath}\"",
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    public void FocusOrToggleWindow(DockItemModel item)
    {
        if (item.RunningHandles.Count == 0)
        {
            Launch(item);
            return;
        }

        IntPtr targetHwnd = IntPtr.Zero;
        foreach (var h in item.RunningHandles)
        {
            if (NativeMethods.IsWindow(h))
            {
                targetHwnd = h;
                break;
            }
        }

        if (targetHwnd == IntPtr.Zero)
        {
            Launch(item);
            return;
        }

        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == targetHwnd && !NativeMethods.IsIconic(targetHwnd))
        {
            NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_MINIMIZE);
            return;
        }

        FocusWindow(targetHwnd);
    }

    public static void FocusWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return;

        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        NativeMethods.AllowSetForegroundWindow(-1);
        NativeMethods.SetForegroundWindow(hwnd);
    }

    public static void CloseWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public void CloseApp(DockItemModel item)
    {
        foreach (var hwnd in item.RunningHandles.ToList())
        {
            CloseWindow(hwnd);
        }
    }

    public static bool IsExplorerShellItem(DockItemModel item)
        => item.ProcessNames.Any(p => p.Equals("explorer", StringComparison.OrdinalIgnoreCase)) ||
           item.WindowClass.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase);

    public void EndTask(DockItemModel item)
    {
        // Safety: never terminate explorer.exe itself (desktop shell); close File Explorer windows instead
        if (IsExplorerShellItem(item))
        {
            CloseApp(item);
            return;
        }

        var pids = new HashSet<uint>();
        foreach (var hwnd in item.RunningHandles.ToList())
        {
            if (NativeMethods.IsWindow(hwnd))
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0 && pid != (uint)Environment.ProcessId)
                    pids.Add(pid);
            }
        }

        foreach (uint pid in pids)
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                try { proc.Kill(entireProcessTree: true); }
                catch { proc.Kill(); }
            }
            catch { }
        }

        foreach (string procName in item.ProcessNames)
        {
            if (string.IsNullOrWhiteSpace(procName) ||
                procName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                foreach (var proc in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        if (proc.Id != Environment.ProcessId)
                        {
                            try { proc.Kill(entireProcessTree: true); }
                            catch { proc.Kill(); }
                        }
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
            }
            catch { }
        }
    }

    private static bool LaunchShellUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ResolveExecutableOrTarget(string? primary, string? fallback)
    {
        if (!string.IsNullOrWhiteSpace(primary))
        {
            string expanded = Environment.ExpandEnvironmentVariables(primary.Trim());
            if (expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return expanded;

            if (Path.IsPathRooted(expanded))
            {
                if (File.Exists(expanded) || Directory.Exists(expanded))
                    return expanded;
            }
            else
            {
                return expanded;
            }
        }

        if (!string.IsNullOrWhiteSpace(fallback))
        {
            string expandedFb = Environment.ExpandEnvironmentVariables(fallback.Trim());
            if (expandedFb.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(expandedFb) ||
                Directory.Exists(expandedFb) ||
                !Path.IsPathRooted(expandedFb))
                return expandedFb;
        }

        return primary ?? string.Empty;
    }
}

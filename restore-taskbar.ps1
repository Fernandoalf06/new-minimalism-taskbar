param(
    [switch]$RestartExplorer
)

Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class TaskbarRecovery {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static void RestoreAll() {
        const int SW_SHOW = 5;
        IntPtr primary = FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero) {
            ShowWindow(primary, SW_SHOW);
        }

        IntPtr secondary = IntPtr.Zero;
        while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) {
            ShowWindow(secondary, SW_SHOW);
        }
    }
}
"@

[TaskbarRecovery]::RestoreAll()
Write-Host "Windows taskbar (Shell_TrayWnd / Shell_SecondaryTrayWnd) restored." -ForegroundColor Green

if ($RestartExplorer) {
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Start-Process explorer.exe
    Write-Host "explorer.exe restarted." -ForegroundColor Cyan
}

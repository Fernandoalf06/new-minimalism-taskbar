using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class SystemMenuPopup : Window
{
    private readonly Action _openPreferencesAction;
    private readonly Action _quitAppAction;
    private readonly GlobalMouseHook _mouseHook = new();
    private IntPtr _hwnd;

    public DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;

    public SystemMenuPopup(Action openPreferencesAction, Action quitAppAction)
    {
        InitializeComponent();
        _openPreferencesAction = openPreferencesAction;
        _quitAppAction = quitAppAction;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: false, clickThrough: false);
            ThemeManager.ApplyPopupGlass(this);
        };
        ThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _mouseHook.Dispose();
        };
    }

    private void OnThemeChanged(bool _)
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(() => ThemeManager.ApplyPopupGlass(this));
    }

    public void ShowAt(double left, double top)
    {
        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        Left = left;
        Top = top;
        Show();
        Activate();
        _mouseHook.Start(Dispatcher, IsPointInsideWindow, ClosePopup);
    }

    private bool IsPointInsideWindow(POINT pt)
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var rc))
            return false;
        return pt.X >= rc.Left && pt.X <= rc.Right && pt.Y >= rc.Top && pt.Y <= rc.Bottom;
    }

    private void ClosePopup()
    {
        if (!IsVisible) return;
        _mouseHook.Stop();
        LastClosedUtc = DateTime.UtcNow;
        Hide();
    }

    private void Window_Deactivated(object? sender, EventArgs e) => ClosePopup();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            ClosePopup();
    }

    private void SystemSettings_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        TryStart("ms-settings:");
    }

    private void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        TryStart("taskmgr.exe");
    }

    private void Preferences_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        _openPreferencesAction();
    }

    private void LockScreen_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        NativeMethods.LockWorkStation();
    }

    private void Sleep_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        NativeMethods.SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        var res = MessageBox.Show("Restart your PC now?", "Restart Windows", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (res == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    private void ShutDown_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        var res = MessageBox.Show("Shut down your PC now?", "Shut Down Windows", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (res == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    private void QuitApp_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        _quitAppAction();
    }

    private static void TryStart(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }
}

using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class ControlCenterPopup : Window
{
    private readonly ConfigService _configService;
    private readonly SystemStatusService _statusService;
    private readonly TrayIconService _trayService;
    private readonly Action _openPreferencesAction;
    private readonly Action _openTrayAction;
    private readonly GlobalMouseHook _mouseHook = new();
    private IntPtr _hwnd;
    private bool _suppressSlider;

    public DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;

    public ControlCenterPopup(
        ConfigService configService,
        SystemStatusService statusService,
        TrayIconService trayService,
        Action openPreferencesAction,
        Action openTrayAction)
    {
        InitializeComponent();
        _configService = configService;
        _statusService = statusService;
        _trayService = trayService;
        _openPreferencesAction = openPreferencesAction;
        _openTrayAction = openTrayAction;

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

        _statusService.StatusChanged += () => Dispatcher.BeginInvoke(() => { if (IsVisible) SyncUi(); });
        _trayService.TrayAppsChanged += _ => Dispatcher.BeginInvoke(() => { if (IsVisible) SyncUi(); });
    }

    private void OnThemeChanged(bool _)
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(() =>
            {
                ThemeManager.ApplyPopupGlass(this);
                if (IsVisible) SyncUi();
            });
    }

    public void ShowAt(double left, double top)
    {
        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        SyncUi();
        double maxLeft = SystemParameters.PrimaryScreenWidth - 328;
        Left = Math.Clamp(left, 8, Math.Max(8, maxLeft));
        Top = top;
        Show();
        Activate();
        _mouseHook.Start(Dispatcher, IsPointInsideWindow, ClosePopup);
    }

    private void SyncUi()
    {
        bool connected = _statusService.NetworkKind != NetworkConnectionKind.Disconnected;
        WifiBadge.Background = connected
            ? (Brush)FindResource("GlassAccentBrush")
            : new SolidColorBrush(Color.FromRgb(148, 163, 184));
        WifiIcon.Data = (Geometry)FindResource(_statusService.NetworkKind switch
        {
            NetworkConnectionKind.WiFi => "IconWifiConnected",
            NetworkConnectionKind.Ethernet => "IconEthernet",
            _ => "IconWifiOffline"
        });
        WifiStatusText.Text = _statusService.NetworkKind switch
        {
            NetworkConnectionKind.WiFi => "Wi-Fi",
            NetworkConnectionKind.Ethernet => "Ethernet",
            _ => "Off"
        };

        bool isDark = _configService.Current.Appearance.IsDarkTheme;
        ThemeLabel.Text = isDark ? "Dark Glass" : "Light Glass";
        ThemeBadge.Background = isDark
            ? (Brush)FindResource("GlassAccentBrush")
            : (Brush)FindResource("ThemeToggleOffTrack");
        ThemeIcon.Data = (Geometry)FindResource(isDark ? "IconSleep" : "IconSun");
        ThemeIcon.Fill = isDark ? Brushes.White : (Brush)FindResource("ThemePrimaryInk");

        _suppressSlider = true;
        SoundSlider.Value = _statusService.VolumePercent;
        _suppressSlider = false;

        bool muted = _statusService.IsMuted || _statusService.VolumePercent == 0;
        SoundPercentText.Text = muted ? "Muted" : $"{_statusService.VolumePercent}%";
        SoundIcon.Data = (Geometry)FindResource(muted
            ? "IconVolumeMuted"
            : _statusService.VolumePercent < 45 ? "IconVolumeLow" : "IconVolumeHigh");

        var trayApps = _trayService.TrayApps;
        if (trayApps.Count == 0)
        {
            TraySummaryText.Text = "No active tray apps";
        }
        else
        {
            string names = string.Join(", ", trayApps.Take(3).Select(t => t.DisplayName));
            if (trayApps.Count > 3) names += $" +{trayApps.Count - 3}";
            TraySummaryText.Text = names;
        }
    }

    private void Wifi_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        KeyboardHelper.SendWinChord(NativeMethods.VK_A);
    }

    private void Bluetooth_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        var updated = _configService.Current.Clone();
        updated.Appearance.Theme = updated.Appearance.IsDarkTheme ? "light" : "dark";
        _configService.Save(updated);
        SyncUi();
    }

    private void Notifications_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        KeyboardHelper.SendWinChord(NativeMethods.VK_N);
    }

    private void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
    }

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        NativeMethods.LockWorkStation();
    }

    private void Preferences_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        _openPreferencesAction();
    }

    private void Mute_Click(object sender, RoutedEventArgs e) => _statusService.ToggleMute();

    private void SoundSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSlider || !IsLoaded) return;
        _statusService.SetVolume((int)Math.Round(e.NewValue));
    }

    private void OpenTray_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        _openTrayAction();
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
}

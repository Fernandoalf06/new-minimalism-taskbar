using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class VolumePopup : Window
{
    private readonly SystemStatusService _statusService;
    private readonly GlobalMouseHook _mouseHook = new();
    private IntPtr _hwnd;
    private bool _suppressSliderEvent;

    public DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;

    public VolumePopup(SystemStatusService statusService)
    {
        InitializeComponent();
        _statusService = statusService;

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

        _statusService.StatusChanged += () => Dispatcher.BeginInvoke(SyncFromService);
        SyncFromService();
    }

    private void OnThemeChanged(bool _)
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(() => ThemeManager.ApplyPopupGlass(this));
    }

    public void ShowAt(double left, double top)
    {
        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        SyncFromService();
        double maxLeft = SystemParameters.PrimaryScreenWidth - 260;
        Left = Math.Clamp(left, 8, Math.Max(8, maxLeft));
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

    private void SyncFromService()
    {
        _suppressSliderEvent = true;
        VolumeSlider.Value = _statusService.VolumePercent;
        _suppressSliderEvent = false;

        bool muted = _statusService.IsMuted || _statusService.VolumePercent == 0;
        PercentLabel.Text = muted ? "Muted" : $"{_statusService.VolumePercent}%";

        string iconKey = muted
            ? "IconVolumeMuted"
            : _statusService.VolumePercent < 45 ? "IconVolumeLow" : "IconVolumeHigh";
        VolumeIconPath.Data = (Geometry)FindResource(iconKey);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvent || !IsLoaded) return;
        _statusService.SetVolume((int)Math.Round(e.NewValue));
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e) => _statusService.ToggleMute();

    private void SoundSettings_Click(object sender, RoutedEventArgs e)
    {
        ClosePopup();
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); } catch { }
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

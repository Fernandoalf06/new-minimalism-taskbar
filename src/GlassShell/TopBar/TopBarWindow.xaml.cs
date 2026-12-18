using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GlassShell.Models;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class TopBarWindow : Window, IDisposable
{
    private readonly ConfigService _configService;
    private readonly SystemStatusService _statusService;
    private readonly WindowTrackerService _windowTracker;
    private readonly TrayIconService _trayService;
    private readonly WindowOverlapService _overlapService;
    private readonly Action _openPreferencesAction;
    private readonly Action _quitAppAction;
    private readonly TopBarBackdropWindow _backdropWindow;
    private readonly DispatcherTimer _edgePollTimer;
    private readonly bool _registerAppBarOnSourceInit;
    private readonly bool _isSelfTest;

    private AppBarHelper? _appBarHelper;
    private SystemMenuPopup? _systemMenuPopup;
    private VolumePopup? _volumePopup;
    private TrayPopup? _trayPopup;
    private ControlCenterPopup? _controlCenterPopup;
    private IntPtr _hwnd;

    // Auto-hide & 165Hz slide animation state
    private double _slideProgress = 1.0; // 1 = visible (Top=0), 0 = hidden (Top=-Height)
    private double _targetSlide = 1.0;
    private bool _hoverRevealed;
    private DateTime _hoverLeaveStartUtc = DateTime.MaxValue;
    private bool _isAnimHooked;
    private long _lastAnimTicks = Stopwatch.GetTimestamp();
    private bool _isFullscreen;
    private bool _isWorkAreaPushedDown;

    public TopBarWindow(
        ConfigService configService,
        SystemStatusService statusService,
        WindowTrackerService windowTracker,
        TrayIconService trayService,
        WindowOverlapService overlapService,
        Action openPreferencesAction,
        Action quitAppAction,
        bool isSelfTest = false)
    {
        InitializeComponent();

        _configService = configService;
        _statusService = statusService;
        _windowTracker = windowTracker;
        _trayService = trayService;
        _overlapService = overlapService;
        _openPreferencesAction = openPreferencesAction;
        _quitAppAction = quitAppAction;
        _isSelfTest = isSelfTest;
        _registerAppBarOnSourceInit = !isSelfTest;
        _backdropWindow = new TopBarBackdropWindow();

        _edgePollTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _edgePollTimer.Tick += EdgePollTimer_Tick;

        SourceInitialized += OnSourceInitialized;

        _statusService.StatusChanged += () => Dispatcher.BeginInvoke(UpdateSystemStatusUi);
        _windowTracker.ForegroundAppChanged += fg => Dispatcher.BeginInvoke(() => UpdateForegroundUi(fg));
        _trayService.TrayAppsChanged += _ => Dispatcher.BeginInvoke(UpdateTrayUi);
        _overlapService.StateChanged += () => Dispatcher.BeginInvoke(EvaluateAutoHideAndOverlap);
        _configService.ConfigChanged += cfg => Dispatcher.BeginInvoke(() => ApplyConfig(cfg));

        ApplyConfig(_configService.Current);
        UpdateSystemStatusUi();
        UpdateForegroundUi(_windowTracker.CurrentForeground);
        UpdateTrayUi();
    }

    public bool IsBackdropVisibleForSelfTest => _backdropWindow.IsVisible;
    public bool IsBackdropReadyForSelfTest => _backdropWindow.IsCompositionReady;

    public void ShowWithBackdrop()
    {
        if (_isSelfTest) return;
        _backdropWindow.EnsureCreated();
        Show();
        EvaluateAutoHideAndOverlap();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: true, clickThrough: false);

        _appBarHelper = new AppBarHelper(this);
        _appBarHelper.FullscreenHintReceived += () => Dispatcher.BeginInvoke(_overlapService.RefreshNow);

        if (_registerAppBarOnSourceInit)
            SyncAppBarRegistration(_configService.Current);
    }

    public void EnsureTopmostIfNotFullscreen()
    {
        _isFullscreen = _overlapService.IsFullscreenActive;
        if (_isFullscreen || _hwnd == IntPtr.Zero) return;

        bool shouldBeAutoHidden = _configService.Current.General.AutoHideOnMaximize && _overlapService.HasTopDockingWindow;
        if (!shouldBeAutoHidden && (_targetSlide < 0.99 || _slideProgress < 0.99))
        {
            EvaluateAutoHideAndOverlap();
        }

        if (_slideProgress < 0.05) return;

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSENDCHANGING);

        UpdateOverlapVisualsAndBackdrop();
    }

    public void HandleDisplayOrSessionChange()
    {
        if (_isSelfTest || _hwnd == IntPtr.Zero) return;
        if (_registerAppBarOnSourceInit)
            SyncAppBarRegistration(_configService.Current);
        EvaluateAutoHideAndOverlap();
        ApplySlidePosition();
        EnsureTopmostIfNotFullscreen();
    }

    public void ApplyConfig(AppConfig cfg)
    {
        bool isDark = cfg.Appearance.IsDarkTheme;

        // Smoothly scale base glass tint opacity according to user preference slider
        byte baseAlpha = isDark
            ? (byte)Math.Clamp((int)Math.Round((cfg.Appearance.GlassOpacity + 0.06) * 255), 18, 210)
            : (byte)Math.Clamp((int)Math.Round(cfg.Appearance.GlassOpacity * 255), 10, 195);

        BarSurface.Background = isDark
            ? new SolidColorBrush(Color.FromArgb(baseAlpha, 18, 22, 30))
            : new SolidColorBrush(Color.FromArgb(baseAlpha, 255, 255, 255));
        BarSurface.BorderBrush = isDark
            ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(78, 255, 255, 255));

        double blurStrength = cfg.Appearance.ClampedBlurStrength;
        byte overlapTintAlpha = isDark
            ? (byte)Math.Clamp((int)Math.Round(36 + blurStrength * 52), 36, 88)
            : (byte)Math.Clamp((int)Math.Round(22 + blurStrength * 42), 22, 64);
        OverlapTintLayer.Background = isDark
            ? new SolidColorBrush(Color.FromArgb(overlapTintAlpha, 20, 24, 32))
            : new SolidColorBrush(Color.FromArgb(overlapTintAlpha, 245, 249, 255));

        NotificationButton.Visibility = cfg.General.ShowNotificationCenterButton
            ? Visibility.Visible
            : Visibility.Collapsed;

        Width = SystemParameters.PrimaryScreenWidth;
        Height = cfg.Appearance.TopBarHeight;

        if (IsLoaded && _hwnd != IntPtr.Zero)
        {
            if (_registerAppBarOnSourceInit)
                SyncAppBarRegistration(cfg);
            EvaluateAutoHideAndOverlap();
        }
        else
        {
            Left = 0;
            Top = 0;
        }

        _statusService.RefreshAll();
        UpdateSystemStatusUi();
        UpdateTrayUi();
    }

    private void SyncAppBarRegistration(AppConfig cfg)
    {
        if (_appBarHelper == null) return;

        // When AutoHideOnMaximize is active, don't reserve work area so maximized apps fill to Y=0 seamlessly
        if (cfg.General.ReserveTopBarWorkArea && !cfg.General.AutoHideOnMaximize)
        {
            _appBarHelper.RegisterTopBar(cfg.Appearance.TopBarHeight);
        }
        else
        {
            _appBarHelper.Unregister();
            _appBarHelper.PositionWindowWithoutAppBar(cfg.Appearance.TopBarHeight);
        }
    }

    private void EvaluateAutoHideAndOverlap()
    {
        if (_isSelfTest) return;

        bool wasFullscreen = _isFullscreen;
        _isFullscreen = _overlapService.IsFullscreenActive;

        bool autoHide = _configService.Current.General.AutoHideOnMaximize && _overlapService.HasTopDockingWindow;
        if (autoHide && !_isFullscreen)
        {
            if (!_edgePollTimer.IsEnabled)
                _edgePollTimer.Start();

            bool anyPopupOpen = IsAnyTopBarPopupOpen();
            bool shouldReveal = _hoverRevealed || anyPopupOpen;
            _targetSlide = shouldReveal ? 1.0 : 0.0;

            if (shouldReveal != _isWorkAreaPushedDown)
            {
                _isWorkAreaPushedDown = shouldReveal;
                if (shouldReveal)
                {
                    _appBarHelper?.RegisterTopBar(_configService.Current.Appearance.TopBarHeight, syncWpfWindowBounds: false);
                }
                else
                {
                    _appBarHelper?.Unregister();
                }
                _appBarHelper?.SyncMaximizedWindowsToCurrentWorkArea(pushingDown: shouldReveal);
            }
        }
        else
        {
            _edgePollTimer.Stop();
            _hoverRevealed = false;
            _hoverLeaveStartUtc = DateTime.MaxValue;
            _targetSlide = _isFullscreen ? 0.0 : 1.0;

            if (_isFullscreen)
            {
                if (_isWorkAreaPushedDown)
                {
                    _isWorkAreaPushedDown = false;
                    _appBarHelper?.Unregister();
                }
            }
            else if (_isWorkAreaPushedDown)
            {
                _isWorkAreaPushedDown = false;
                SyncAppBarRegistration(_configService.Current);
                _appBarHelper?.SyncMaximizedWindowsToCurrentWorkArea(pushingDown: false);
            }
        }

        if (wasFullscreen && !_isFullscreen && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSENDCHANGING);
        }

        if (Math.Abs(_slideProgress - _targetSlide) > 0.005)
        {
            EnsureSlideAnimHooked();
        }
        else
        {
            _slideProgress = _targetSlide;
            ApplySlidePosition();
        }

        UpdateOverlapVisualsAndBackdrop();
    }

    private void EdgePollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_configService.Current.General.AutoHideOnMaximize || !_overlapService.HasTopDockingWindow || _isFullscreen)
        {
            _hoverRevealed = false;
            return;
        }

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int revealThresholdPx = 2;
        int stayOpenBottomPx = (int)Math.Round((Height + 6) * dpi.DpiScaleY);

        if (!_hoverRevealed)
        {
            if (pt.Y <= revealThresholdPx)
            {
                _hoverRevealed = true;
                _hoverLeaveStartUtc = DateTime.MaxValue;
                EvaluateAutoHideAndOverlap();
            }
        }
        else
        {
            bool insideBarOrPopup = pt.Y <= stayOpenBottomPx || IsAnyTopBarPopupOpen();
            if (insideBarOrPopup)
            {
                _hoverLeaveStartUtc = DateTime.MaxValue;
            }
            else
            {
                if (_hoverLeaveStartUtc == DateTime.MaxValue)
                    _hoverLeaveStartUtc = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _hoverLeaveStartUtc).TotalMilliseconds >= 220)
                {
                    _hoverRevealed = false;
                    _hoverLeaveStartUtc = DateTime.MaxValue;
                    EvaluateAutoHideAndOverlap();
                }
            }
        }
    }

    private bool IsAnyTopBarPopupOpen() =>
        (_systemMenuPopup?.IsVisible == true) ||
        (_volumePopup?.IsVisible == true) ||
        (_trayPopup?.IsVisible == true) ||
        (_controlCenterPopup?.IsVisible == true);

    private void EnsureSlideAnimHooked()
    {
        if (_isAnimHooked) return;
        _lastAnimTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSlideRendering;
        _isAnimHooked = true;
    }

    private void StopSlideAnim()
    {
        if (!_isAnimHooked) return;
        CompositionTarget.Rendering -= OnSlideRendering;
        _isAnimHooked = false;
    }

    private void OnSlideRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((now - _lastAnimTicks) / (double)Stopwatch.Frequency, 0.0005, 0.05);
        _lastAnimTicks = now;

        double alpha = 1.0 - Math.Exp(-24.0 * dt);
        _slideProgress += (_targetSlide - _slideProgress) * alpha;

        if (Math.Abs(_slideProgress - _targetSlide) < 0.004)
        {
            _slideProgress = _targetSlide;
            StopSlideAnim();
        }

        ApplySlidePosition();
        UpdateOverlapVisualsAndBackdrop();
    }

    private void ApplySlidePosition()
    {
        double h = _configService.Current.Appearance.TopBarHeight;
        Left = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = h;
        Top = -h * (1.0 - _slideProgress);
        Opacity = Math.Clamp(_slideProgress * 1.15, 0.0, 1.0);
        IsHitTestVisible = _slideProgress > 0.25;
    }

    private void UpdateOverlapVisualsAndBackdrop()
    {
        if (_isSelfTest || _hwnd == IntPtr.Zero) return;

        var cfg = _configService.Current;
        string blurMode = cfg.Appearance.NormalizedBlurMode;
        bool enableBlur = blurMode != "off";
        double blurStrength = cfg.Appearance.ClampedBlurStrength;
        bool hidden = _isFullscreen || _slideProgress <= 0.02 || !enableBlur;

        if (hidden)
        {
            OverlapTintLayer.Clip = null;
            OverlapTintLayer.Visibility = Visibility.Collapsed;
            _backdropWindow.HideImmediate();
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        int leftPx = (int)Math.Round(Left * dpi.DpiScaleX);
        int topPx = (int)Math.Round(Top * dpi.DpiScaleY);
        int widthPx = (int)Math.Round(Width * dpi.DpiScaleX);
        int heightPx = (int)Math.Round(Height * dpi.DpiScaleY);

        var barRectPx = new RECT { Left = leftPx, Top = topPx, Right = leftPx + widthPx, Bottom = topPx + heightPx };
        bool forceFullBlur = string.Equals(blurMode, "always", StringComparison.Ordinal) ||
                             (cfg.General.AutoHideOnMaximize && _overlapService.HasTopDockingWindow && _hoverRevealed);
        var overlapsPx = forceFullBlur ? new List<RECT>() : _overlapService.ComputeLocalOverlaps(barRectPx);

        if (forceFullBlur)
        {
            OverlapTintLayer.Clip = null;
            OverlapTintLayer.Visibility = Visibility.Visible;
        }
        else if (overlapsPx.Count > 0)
        {
            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var r in overlapsPx)
            {
                group.Children.Add(new RectangleGeometry(new Rect(
                    r.Left / dpi.DpiScaleX,
                    r.Top / dpi.DpiScaleY,
                    (r.Right - r.Left) / dpi.DpiScaleX,
                    (r.Bottom - r.Top) / dpi.DpiScaleY)));
            }
            group.Freeze();
            OverlapTintLayer.Clip = group;
            OverlapTintLayer.Visibility = Visibility.Visible;
        }
        else
        {
            OverlapTintLayer.Clip = null;
            OverlapTintLayer.Visibility = Visibility.Collapsed;
        }

        _backdropWindow.SyncOverlap(
            leftPx,
            topPx,
            widthPx,
            heightPx,
            enableBlur,
            blurStrength,
            hideBackdrop: false,
            _hwnd,
            overlapsPx,
            forceFullBlur);
    }

    private void UpdateForegroundUi(ForegroundAppChangedEventArgs fg)
    {
        string appName = string.IsNullOrWhiteSpace(fg.AppName) ? "Desktop" : fg.AppName;
        ActiveAppText.Text = appName;

        if (!string.IsNullOrWhiteSpace(fg.WindowTitle) &&
            !fg.WindowTitle.Equals(appName, StringComparison.OrdinalIgnoreCase) &&
            !appName.Equals("Desktop", StringComparison.OrdinalIgnoreCase))
        {
            ActiveWindowSubtitle.Text = $"—  {fg.WindowTitle}";
            ActiveWindowSubtitle.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveWindowSubtitle.Text = string.Empty;
            ActiveWindowSubtitle.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTrayUi()
    {
        var all = _trayService.TrayApps;
        int bgCount = all.Count(t => t.IsBackgroundOnly);
        TrayCountText.Text = bgCount > 0 ? bgCount.ToString() : string.Empty;
        TrayButton.ToolTip = bgCount > 0
            ? $"Background & Tray Apps ({bgCount} in background, {all.Count} total)"
            : "Background & System Tray Apps";

        InlineTrayPanel.Children.Clear();
        if (!_configService.Current.General.ShowInlineTrayIcons)
            return;

        var inlineApps = all.Where(t => t.IsBackgroundOnly).Take(3).ToList();
        foreach (var app in inlineApps)
        {
            var img = new Image
            {
                Source = app.Icon,
                Width = 15,
                Height = 15
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);

            var btn = new Button
            {
                Style = (Style)FindResource("TopBarButtonStyle"),
                Padding = new Thickness(3, 2, 3, 2),
                Margin = new Thickness(1, 0, 1, 0),
                Content = img,
                ToolTip = $"{app.DisplayName} (Background Tray)"
            };
            btn.Click += (_, _) => OpenTrayPopupAnchoredTo(btn);
            btn.MouseRightButtonUp += (_, _) => OpenTrayPopupAnchoredTo(btn);
            InlineTrayPanel.Children.Add(btn);
        }
    }

    private void UpdateSystemStatusUi()
    {
        ClockText.Text = _statusService.ClockText;

        string netIconKey = _statusService.NetworkKind switch
        {
            NetworkConnectionKind.WiFi => "IconWifiConnected",
            NetworkConnectionKind.Ethernet => "IconEthernet",
            _ => "IconWifiOffline"
        };
        NetworkIconPath.Data = (Geometry)FindResource(netIconKey);
        NetworkButton.ToolTip = $"{_statusService.NetworkDescription} (Click for Quick Settings)";

        bool muted = _statusService.IsMuted || _statusService.VolumePercent == 0;
        string volIconKey = muted
            ? "IconVolumeMuted"
            : _statusService.VolumePercent < 45 ? "IconVolumeLow" : "IconVolumeHigh";
        VolumeIconPath.Data = (Geometry)FindResource(volIconKey);
        VolumeButton.ToolTip = muted
            ? "Volume: Muted (Click for slider, scroll to adjust)"
            : $"Volume: {_statusService.VolumePercent}% (Click for slider, scroll to adjust)";

        bool showBattery = _statusService.HasBattery || _configService.Current.General.ShowBatteryWhenDesktop;
        BatteryButton.Visibility = showBattery ? Visibility.Visible : Visibility.Collapsed;
        if (showBattery)
        {
            int pct = Math.Clamp(_statusService.BatteryPercent, 0, 100);
            BatteryText.Text = $"{pct}%";
            BatteryFillBar.Width = Math.Max(1.5, 13.5 * (pct / 100.0));
            BatteryFillBar.SetResourceReference(
                Border.BackgroundProperty,
                pct <= 18 && !_statusService.IsCharging ? "GlassDangerBrush" : "ThemePrimaryInk");
            BatteryChargingBolt.Visibility = _statusService.IsCharging ? Visibility.Visible : Visibility.Collapsed;
            BatteryButton.ToolTip = _statusService.IsCharging
                ? $"Battery: {pct}% (Charging)"
                : $"Battery: {pct}%";
        }
    }

    private void SystemMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_systemMenuPopup == null)
        {
            _systemMenuPopup = new SystemMenuPopup(_openPreferencesAction, _quitAppAction);
            _systemMenuPopup.IsVisibleChanged += (_, _) => EvaluateAutoHideAndOverlap();
        }

        if ((DateTime.UtcNow - _systemMenuPopup.LastClosedUtc).TotalMilliseconds < 180)
            return;

        if (_systemMenuPopup.IsVisible)
        {
            _systemMenuPopup.Hide();
            return;
        }

        _systemMenuPopup.ShowAt(8, Height + 4);
    }

    private void TrayButton_Click(object sender, RoutedEventArgs e) => OpenTrayPopupAnchoredTo(TrayButton);

    private void OpenTrayPopupAnchoredTo(FrameworkElement anchor)
    {
        if (_trayPopup == null)
        {
            _trayPopup = new TrayPopup(_trayService);
            _trayPopup.IsVisibleChanged += (_, _) => EvaluateAutoHideAndOverlap();
        }

        if ((DateTime.UtcNow - _trayPopup.LastClosedUtc).TotalMilliseconds < 180)
            return;

        if (_trayPopup.IsVisible)
        {
            _trayPopup.Hide();
            return;
        }

        var pos = anchor.PointToScreen(new Point(0, anchor.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(this);
        double anchorLeft = (pos.X / dpi.DpiScaleX) - 140;
        _trayPopup.ShowAt(anchorLeft, Height + 4);
    }

    private void ControlCenterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controlCenterPopup == null)
        {
            _controlCenterPopup = new ControlCenterPopup(
                _configService,
                _statusService,
                _trayService,
                _openPreferencesAction,
                () => OpenTrayPopupAnchoredTo(TrayButton));
            _controlCenterPopup.IsVisibleChanged += (_, _) => EvaluateAutoHideAndOverlap();
        }

        if ((DateTime.UtcNow - _controlCenterPopup.LastClosedUtc).TotalMilliseconds < 180)
            return;

        if (_controlCenterPopup.IsVisible)
        {
            _controlCenterPopup.Hide();
            return;
        }

        var pos = ControlCenterButton.PointToScreen(new Point(0, ControlCenterButton.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(this);
        double anchorLeft = (pos.X / dpi.DpiScaleX) - 220;
        _controlCenterPopup.ShowAt(anchorLeft, Height + 4);
    }

    private void NetworkButton_Click(object sender, RoutedEventArgs e) => KeyboardHelper.SendWinChord(NativeMethods.VK_A);

    private void NetworkButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_volumePopup == null)
        {
            _volumePopup = new VolumePopup(_statusService);
            _volumePopup.IsVisibleChanged += (_, _) => EvaluateAutoHideAndOverlap();
        }

        if ((DateTime.UtcNow - _volumePopup.LastClosedUtc).TotalMilliseconds < 180)
            return;

        if (_volumePopup.IsVisible)
        {
            _volumePopup.Hide();
            return;
        }

        var pos = VolumeButton.PointToScreen(new Point(0, VolumeButton.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(this);
        double anchorLeft = (pos.X / dpi.DpiScaleX) - 110;
        _volumePopup.ShowAt(anchorLeft, Height + 4);
    }

    private void VolumeButton_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        int delta = e.Delta > 0 ? 4 : -4;
        _statusService.AdjustVolume(delta);
    }

    private void BatteryButton_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); } catch { }
    }

    private void ClockButton_Click(object sender, RoutedEventArgs e) => KeyboardHelper.SendWinChord(NativeMethods.VK_N);
    private void NotificationButton_Click(object sender, RoutedEventArgs e) => KeyboardHelper.SendWinChord(NativeMethods.VK_N);

    public void Dispose()
    {
        StopSlideAnim();
        _edgePollTimer.Stop();
        if (_isWorkAreaPushedDown)
        {
            _isWorkAreaPushedDown = false;
            _appBarHelper?.Unregister();
            _appBarHelper?.SyncMaximizedWindowsToCurrentWorkArea(pushingDown: false);
        }
        _appBarHelper?.Dispose();
        _appBarHelper = null;
        _systemMenuPopup?.Close();
        _volumePopup?.Close();
        _trayPopup?.Close();
        _controlCenterPopup?.Close();
        _backdropWindow.Close();
    }
}

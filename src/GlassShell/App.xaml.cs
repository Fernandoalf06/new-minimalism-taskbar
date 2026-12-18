using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GlassShell.Dock;
using GlassShell.Services;
using GlassShell.TopBar;
using GlassShell.Win32Interop;
using Microsoft.Win32;

namespace GlassShell;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private ConfigService? _configService;
    private CoreAudioHelper? _audioHelper;
    private SystemStatusService? _statusService;
    private RecycleBinService? _recycleBinService;
    private WindowTrackerService? _windowTracker;
    private TrayIconService? _trayService;
    private WindowOverlapService? _overlapService;
    private AppLauncherService? _launcherService;
    private TopBarWindow? _topBarWindow;
    private DockWindow? _dockWindow;
    private PreferencesWindow? _preferencesWindow;
    private DispatcherTimer? _topmostGuardTimer;
    private bool _cleanedUp;
    private bool _hidTaskbar;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Sync WPF Timeline/Composition frame pacing to native display Hz (e.g. 165Hz)
        DisplayHelper.ApplyNativeFrameRateMetadata();

        if (e.Args.Any(a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase)))
        {
            TaskbarHider.Restore();
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            int code = RunSelfTest();
            Shutdown(code);
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Global\GlassShell_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "GlassShell is already running.",
                "GlassShell",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        RegisterSafetyCleanupHandlers();

        _configService = new ConfigService();
        ThemeManager.ApplyTheme(_configService.Current.Appearance.IsDarkTheme);
        StartupService.SetEnabled(_configService.Current.General.LaunchAtStartup);

        _audioHelper = new CoreAudioHelper();
        _statusService = new SystemStatusService(_configService, _audioHelper);
        _recycleBinService = new RecycleBinService();
        _windowTracker = new WindowTrackerService(Dispatcher);
        _trayService = new TrayIconService(Dispatcher, _windowTracker);
        _overlapService = new WindowOverlapService(Dispatcher);
        _launcherService = new AppLauncherService();

        _topBarWindow = new TopBarWindow(
            _configService,
            _statusService,
            _windowTracker,
            _trayService,
            _overlapService,
            OpenPreferences,
            ShutdownGracefully);

        _dockWindow = new DockWindow(
            _configService,
            _windowTracker,
            _recycleBinService,
            _overlapService,
            _launcherService,
            OpenPreferences,
            ShutdownGracefully);

        _configService.ConfigChanged += cfg => Dispatcher.BeginInvoke(() =>
        {
            ThemeManager.ApplyTheme(cfg.Appearance.IsDarkTheme);
            SyncTaskbarVisibility(cfg.General.HideWindowsTaskbar);
        });

        _windowTracker.Start();
        _trayService.Start();
        _overlapService.Start();
        SyncTaskbarVisibility(_configService.Current.General.HideWindowsTaskbar);

        _topBarWindow.ShowWithBackdrop();
        _dockWindow.ShowWithBackdrop();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _topmostGuardTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _topmostGuardTimer.Tick += (_, _) =>
        {
            _overlapService?.RefreshNow();
            _topBarWindow?.EnsureTopmostIfNotFullscreen();
            _dockWindow?.EnsureTopmostIfNotFullscreen();
            if (_configService?.Current.General.HideWindowsTaskbar == true)
            {
                TaskbarHider.Hide();
                _hidTaskbar = true;
            }
        };
        _topmostGuardTimer.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => RecoverShellUiState();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            RecoverShellUiState();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.SessionLogon)
            RecoverShellUiState();
    }

    private void RecoverShellUiState()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_configService?.Current.General.HideWindowsTaskbar == true)
            {
                TaskbarHider.Hide();
                _hidTaskbar = true;
            }
            _overlapService?.RefreshNow();
            _topBarWindow?.HandleDisplayOrSessionChange();
            _dockWindow?.HandleDisplayOrSessionChange();
        });
    }

    private void SyncTaskbarVisibility(bool hide)
    {
        if (hide)
        {
            TaskbarHider.Hide();
            _hidTaskbar = true;
        }
        else if (_hidTaskbar)
        {
            TaskbarHider.Restore();
            _hidTaskbar = false;
        }
    }

    private void OpenPreferences()
    {
        if (_configService == null) return;

        if (_preferencesWindow == null || !_preferencesWindow.IsLoaded)
        {
            _preferencesWindow = new PreferencesWindow(_configService, ShutdownGracefully);
            _preferencesWindow.Closed += (_, _) => _preferencesWindow = null;
            _preferencesWindow.Show();
        }
        else
        {
            _preferencesWindow.LoadFromConfig();
            if (_preferencesWindow.WindowState == WindowState.Minimized)
                _preferencesWindow.WindowState = WindowState.Normal;
            _preferencesWindow.Activate();
        }
    }

    private void RegisterSafetyCleanupHandlers()
    {
        Exit += (_, _) => CleanupShell();
        DispatcherUnhandledException += (_, args) =>
        {
            CleanupShell();
            MessageBox.Show(
                $"GlassShell encountered an unexpected error and restored the Windows taskbar.\n\n{args.Exception.Message}",
                "GlassShell Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => CleanupShell();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
        SystemEvents.SessionEnding += (_, _) => CleanupShell();
    }

    public void ShutdownGracefully()
    {
        CleanupShell();
        Shutdown(0);
    }

    private void CleanupShell()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try { _topmostGuardTimer?.Stop(); } catch { }
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }

        try
        {
            if (_hidTaskbar)
                TaskbarHider.Restore();
        }
        catch { }

        try { _preferencesWindow?.Close(); } catch { }
        try { _dockWindow?.Dispose(); } catch { }
        try { _dockWindow?.Close(); } catch { }
        try { _topBarWindow?.Dispose(); } catch { }
        try { _topBarWindow?.Close(); } catch { }
        try { _overlapService?.Dispose(); } catch { }
        try { _trayService?.Dispose(); } catch { }
        try { _windowTracker?.Dispose(); } catch { }
        try { _recycleBinService?.Dispose(); } catch { }
        try { _statusService?.Dispose(); } catch { }
        try { _audioHelper?.Dispose(); } catch { }
        try { _configService?.Dispose(); } catch { }

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
    }

    private int RunSelfTest()
    {
        string reportPath = Path.Combine(AppContext.BaseDirectory, "selftest-report.json");
        try
        {
            int hz = DisplayHelper.GetNativeRefreshRateHz();
            using var config = new ConfigService();
            ThemeManager.ApplyTheme(config.Current.Appearance.IsDarkTheme);

            using var audio = new CoreAudioHelper();
            using var status = new SystemStatusService(config, audio);
            using var recycle = new RecycleBinService();
            using var tracker = new WindowTrackerService(Dispatcher);
            using var tray = new TrayIconService(Dispatcher, tracker);
            using var overlap = new WindowOverlapService(Dispatcher);
            var launcher = new AppLauncherService();

            tracker.Start();
            tray.Start();
            overlap.Start();

            using var topBar = new TopBarWindow(config, status, tracker, tray, overlap, () => { }, () => { }, isSelfTest: true);
            using var dock = new DockWindow(config, tracker, recycle, overlap, launcher, () => { }, () => { }, isSelfTest: true);
            var sysMenu = new SystemMenuPopup(() => { }, () => { });
            var volPopup = new VolumePopup(status);
            var trayPopup = new TrayPopup(tray);
            var ccPopup = new ControlCenterPopup(config, status, tray, () => { }, () => { });
            var prefs = new PreferencesWindow(config, () => { });

            ThemeManager.ApplyTheme(true);
            ThemeManager.ApplyTheme(false);
            ThemeManager.ApplyTheme(config.Current.Appearance.IsDarkTheme);

            sysMenu.Close();
            volPopup.Close();
            trayPopup.Close();
            ccPopup.Close();
            prefs.Close();

            var pinnedChecks = config.Current.PinnedApps.Select(p =>
            {
                var icon = ShellIconExtractor.GetAppIcon(p.IconPath, p.Target, p.FallbackTarget, IntPtr.Zero, p.Name);
                var bmp = icon as BitmapSource;
                return new
                {
                    p.Id,
                    p.Name,
                    IconExtracted = icon != null,
                    PixelWidth = bmp?.PixelWidth ?? 0,
                    PixelHeight = bmp?.PixelHeight ?? 0
                };
            }).ToList();

            var rbEmpty = ShellIconExtractor.GetRecycleBinIcon(true) as BitmapSource;
            var rbFull = ShellIconExtractor.GetRecycleBinIcon(false) as BitmapSource;

            bool compositionReady = topBar.IsBackdropReadyForSelfTest && dock.IsBackdropReadyForSelfTest;
            bool blurSmokePass = false;
            string blurSmokeError = string.Empty;
            using (var smokeHost = new CompositionBackdropHost(useRoundedClip: true))
            {
                if (smokeHost.IsReady)
                {
                    var partialRects = new[] { new RECT { Left = 0, Top = 0, Right = 180, Bottom = 58 } };
                    smokeHost.SyncBounds(100, 100, 420, 62, 20, enableBlur: true, blurStrength: 0.25, hideBackdrop: false, IntPtr.Zero, partialRects, forceFullBlur: false);
                    smokeHost.SyncBounds(100, 100, 420, 62, 20, enableBlur: true, blurStrength: 0.60, hideBackdrop: false, IntPtr.Zero, Array.Empty<RECT>(), forceFullBlur: true);
                    smokeHost.SyncBounds(100, 100, 420, 62, 24, enableBlur: true, blurStrength: 1.00, hideBackdrop: false, IntPtr.Zero, partialRects, forceFullBlur: false);
                    bool wasVisible = smokeHost.IsVisible;
                    smokeHost.HideImmediate();
                    blurSmokePass = wasVisible && !smokeHost.IsVisible;
                }
                else
                {
                    blurSmokeError = $"{smokeHost.LastInitError} (hr=0x{smokeHost.LastInitHResult:X8})";
                }
            }

            var summary = new
            {
                Status = (compositionReady && blurSmokePass) ? "PASS" : "FAIL",
                TimestampUtc = DateTime.UtcNow,
                DetectedRefreshRateHz = hz,
                AutoHideOnMaximize = config.Current.General.AutoHideOnMaximize,
                IsFullscreenActive = overlap.IsFullscreenActive,
                BlurMode = config.Current.Appearance.NormalizedBlurMode,
                BlurStrength = config.Current.Appearance.ClampedBlurStrength,
                CompositionBackdropReady = compositionReady,
                BlurSmokeTestPass = blurSmokePass,
                BlurSmokeError = blurSmokeError,
                HasMaximizedWindow = overlap.HasMaximizedWindow,
                VisibleWindowRectCount = overlap.VisibleWindowRectsPx.Count,
                PinnedAppsCount = pinnedChecks.Count,
                PinnedChecks = pinnedChecks,
                RecycleBinEmptySize = rbEmpty != null ? $"{rbEmpty.PixelWidth}x{rbEmpty.PixelHeight}" : "null",
                RecycleBinFullSize = rbFull != null ? $"{rbFull.PixelWidth}x{rbFull.PixelHeight}" : "null",
                AudioAvailable = audio.IsAvailable,
                VolumePercent = status.VolumePercent,
                NetworkKind = status.NetworkKind.ToString(),
                ClockText = status.ClockText,
                HasBattery = status.HasBattery,
                TrackedRunningApps = tracker.RunningApps.Count,
                ForegroundApp = tracker.CurrentForeground.AppName,
                TrayAppsCount = tray.TrayApps.Count,
                TopBarBackdropStartsHidden = !topBar.IsBackdropVisibleForSelfTest,
                DockBackdropStartsHidden = !dock.IsBackdropVisibleForSelfTest
            };

            string json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(reportPath, json);
            Console.WriteLine(json);
            return (pinnedChecks.All(p => p.IconExtracted) &&
                    !topBar.IsBackdropVisibleForSelfTest &&
                    !dock.IsBackdropVisibleForSelfTest &&
                    compositionReady &&
                    blurSmokePass) ? 0 : 2;
        }
        catch (Exception ex)
        {
            File.WriteAllText(reportPath, $"FAIL: {ex}");
            Console.Error.WriteLine($"FAIL: {ex}");
            return 1;
        }
    }
}

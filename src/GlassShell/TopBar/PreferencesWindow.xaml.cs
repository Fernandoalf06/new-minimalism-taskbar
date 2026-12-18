using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class PreferencesWindow : Window
{
    private readonly ConfigService _configService;
    private readonly Action _quitAction;
    private IntPtr _hwnd;
    private bool _loading = true;

    public PreferencesWindow(ConfigService configService, Action quitAction)
    {
        InitializeComponent();
        _configService = configService;
        _quitAction = quitAction;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyOwnGlassBackdrop();
        };
        ThemeManager.ThemeChanged += OnThemeChanged;
        _configService.ConfigChanged += OnConfigChanged;
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _configService.ConfigChanged -= OnConfigChanged;
        };

        LoadFromConfig();
    }

    private void OnThemeChanged(bool _) => ApplyOwnGlassDeferred();
    private void OnConfigChanged(Models.AppConfig _) => ApplyOwnGlassDeferred();

    private void ApplyOwnGlassDeferred()
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(ApplyOwnGlassBackdrop);
    }

    private void ApplyOwnGlassBackdrop()
    {
        if (_hwnd == IntPtr.Zero) return;
        var app = _configService.Current.Appearance;
        Color tint = app.IsDarkTheme ? System.Windows.Media.Color.FromRgb(22, 26, 34) : System.Windows.Media.Colors.White;
        double opacity = app.IsDarkTheme ? 0.65 : 0.50;
        DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: true, tint, opacity, app.NormalizedBlurMode != "off", app.IsDarkTheme);
    }

    public void LoadFromConfig()
    {
        _loading = true;
        var cfg = _configService.Current;

        ChkHideTaskbar.IsChecked = cfg.General.HideWindowsTaskbar;
        ChkAutoHideOnMaximize.IsChecked = cfg.General.AutoHideOnMaximize;
        ChkReserveWorkArea.IsChecked = cfg.General.ReserveTopBarWorkArea;
        ChkInlineTrayIcons.IsChecked = cfg.General.ShowInlineTrayIcons;
        Chk24HourClock.IsChecked = cfg.General.Use24HourClock;
        ChkLaunchAtStartup.IsChecked = cfg.General.LaunchAtStartup;

        ChkDarkTheme.IsChecked = cfg.Appearance.IsDarkTheme;
        SliderGlassOpacity.Value = cfg.Appearance.GlassOpacity;
        SliderCornerRadius.Value = cfg.Appearance.DockCornerRadius;

        string blurMode = cfg.Appearance.NormalizedBlurMode;
        RbBlurAlways.IsChecked = blurMode == "always";
        RbBlurOff.IsChecked = blurMode == "off";
        RbBlurOverlap.IsChecked = blurMode != "always" && blurMode != "off";
        SliderBlurStrength.Value = cfg.Appearance.ClampedBlurStrength;

        SliderIconSize.Value = cfg.Dock.IconSize;
        SliderMagScale.Value = cfg.Dock.MagnificationScale;
        ChkMagnification.IsChecked = cfg.Dock.MagnificationEnabled;
        ChkHoverPreview.IsChecked = cfg.Dock.ShowHoverWindowPreview;
        ChkBounce.IsChecked = cfg.Dock.BounceOnLaunch;
        ChkRunningUnpinned.IsChecked = cfg.Dock.ShowRunningUnpinnedApps;

        TxtRefreshRate.Text = $"{DisplayHelper.GetNativeRefreshRateHz()} Hz";
        TxtConfigPath.Text = _configService.ConfigPath;
        UpdateLabels();
        _loading = false;
    }

    private void UpdateLabels()
    {
        LblGlassOpacity.Text = $"{Math.Round(SliderGlassOpacity.Value * 100)}%";
        LblCornerRadius.Text = $"{Math.Round(SliderCornerRadius.Value)} px";
        LblBlurStrength.Text = $"{Math.Round(SliderBlurStrength.Value * 100)}%";
        LblIconSize.Text = $"{Math.Round(SliderIconSize.Value)} px";
        LblMagScale.Text = $"{SliderMagScale.Value:0.00}x";

        string mode = GetSelectedBlurMode();
        bool blurEnabled = mode != "off";
        CardBlurStrength.IsEnabled = blurEnabled;
        CardBlurStrength.Opacity = blurEnabled ? 1.0 : 0.45;
        TxtBlurModeHint.Text = mode switch
        {
            "always" => "Full rounded frosted blur stays active continuously behind TopBar & Dock",
            "off" => "Backdrop blur disabled — TopBar & Dock render pure translucent glass tint",
            _ => "Partial blur appears smoothly only where windows pass behind TopBar or Dock"
        };
    }

    private string GetSelectedBlurMode()
    {
        if (RbBlurAlways.IsChecked == true) return "always";
        if (RbBlurOff.IsChecked == true) return "off";
        return "overlap";
    }

    private void SaveChanges()
    {
        if (_loading || !IsLoaded) return;
        UpdateLabels();

        var updated = _configService.Current.Clone();
        updated.General.HideWindowsTaskbar = ChkHideTaskbar.IsChecked == true;
        updated.General.AutoHideOnMaximize = ChkAutoHideOnMaximize.IsChecked == true;
        updated.General.ReserveTopBarWorkArea = ChkReserveWorkArea.IsChecked == true;
        updated.General.ShowInlineTrayIcons = ChkInlineTrayIcons.IsChecked == true;
        updated.General.Use24HourClock = Chk24HourClock.IsChecked == true;
        updated.General.LaunchAtStartup = ChkLaunchAtStartup.IsChecked == true;

        updated.Appearance.Theme = ChkDarkTheme.IsChecked == true ? "dark" : "light";
        updated.Appearance.GlassOpacity = Math.Round(SliderGlassOpacity.Value, 2);
        updated.Appearance.DockCornerRadius = Math.Round(SliderCornerRadius.Value, 0);
        string blurMode = GetSelectedBlurMode();
        updated.Appearance.BlurMode = blurMode;
        updated.Appearance.EnableBackdropBlur = blurMode != "off";
        updated.Appearance.BlurStrength = Math.Round(Math.Clamp(SliderBlurStrength.Value, 0.25, 1.00), 2);

        updated.Dock.IconSize = Math.Round(SliderIconSize.Value, 0);
        updated.Dock.MagnificationScale = Math.Round(SliderMagScale.Value, 2);
        updated.Dock.MagnificationEnabled = ChkMagnification.IsChecked == true;
        updated.Dock.ShowHoverWindowPreview = ChkHoverPreview.IsChecked == true;
        updated.Dock.BounceOnLaunch = ChkBounce.IsChecked == true;
        updated.Dock.ShowRunningUnpinnedApps = ChkRunningUnpinned.IsChecked == true;

        _configService.Save(updated);
    }

    private void Setting_Changed(object sender, RoutedEventArgs e) => SaveChanges();
    private void BlurMode_Changed(object sender, RoutedEventArgs e) => SaveChanges();
    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveChanges();

    private void SwitchPanel(int index)
    {
        PanelGeneral.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelAppearance.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelDock.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelConfig.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        NavGeneralBtn.FontWeight = index == 0 ? FontWeights.SemiBold : FontWeights.Normal;
        NavAppearanceBtn.FontWeight = index == 1 ? FontWeights.SemiBold : FontWeights.Normal;
        NavDockBtn.FontWeight = index == 2 ? FontWeights.SemiBold : FontWeights.Normal;
        NavConfigBtn.FontWeight = index == 3 ? FontWeights.SemiBold : FontWeights.Normal;

        (SectionTitle.Text, SectionSubtitle.Text) = index switch
        {
            0 => ("General & Docking", "Configure taskbar replacement, tray icons, work area, and startup"),
            1 => ("Appearance & Glass", "Switch Light/Dark frosted glass, tint opacity, corners, and blur"),
            2 => ("Dock & Animation", "Tune dock icon sizing, hover window previews, magnification, and refresh rate"),
            _ => ("Config & Recovery", "Open config.json directly or view drag & drop and recovery tips")
        };
    }

    private void NavGeneral_Click(object sender, RoutedEventArgs e) => SwitchPanel(0);
    private void NavAppearance_Click(object sender, RoutedEventArgs e) => SwitchPanel(1);
    private void NavDock_Click(object sender, RoutedEventArgs e) => SwitchPanel(2);
    private void NavConfig_Click(object sender, RoutedEventArgs e) => SwitchPanel(3);

    private void OpenConfig_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_configService.ConfigPath) { UseShellExecute = true }); } catch { }
    }

    private void ReloadConfig_Click(object sender, RoutedEventArgs e)
    {
        _configService.ReloadAndNotify();
        LoadFromConfig();
    }

    private void RestoreTaskbar_Click(object sender, RoutedEventArgs e)
    {
        var updated = _configService.Current.Clone();
        updated.General.HideWindowsTaskbar = false;
        _configService.Save(updated, syncStartupRegistry: false);
        TaskbarHider.Restore();
        LoadFromConfig();
    }

    private void QuitApp_Click(object sender, RoutedEventArgs e) => _quitAction();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

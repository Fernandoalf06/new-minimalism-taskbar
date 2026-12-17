using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Models;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class TrayPopup : Window
{
    private readonly TrayIconService _trayService;
    private readonly GlobalMouseHook _mouseHook = new();
    private IntPtr _hwnd;

    public DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;

    public TrayPopup(TrayIconService trayService)
    {
        InitializeComponent();
        _trayService = trayService;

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

        _trayService.TrayAppsChanged += _ => Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible) PopulateList();
        });
    }

    private void OnThemeChanged(bool _)
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(() =>
            {
                ThemeManager.ApplyPopupGlass(this);
                if (IsVisible) PopulateList();
            });
    }

    public void ShowAt(double left, double top)
    {
        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        _trayService.RefreshNow();
        PopulateList();

        double maxLeft = SystemParameters.PrimaryScreenWidth - 320;
        Left = Math.Clamp(left, 8, Math.Max(8, maxLeft));
        Top = top;
        Show();
        Activate();
        _mouseHook.Start(Dispatcher, IsPointInsideWindow, ClosePopup);
    }

    private void PopulateList()
    {
        TrayItemsHost.Children.Clear();
        var apps = _trayService.TrayApps;
        CountBadge.Text = $"{apps.Count} active";
        EmptyStateText.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var app in apps)
        {
            TrayItemsHost.Children.Add(BuildRow(app));
        }
    }

    private UIElement BuildRow(TrayAppInfo app)
    {
        var rowGrid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mainBtn = new Button
        {
            Style = (Style)FindResource("BigSurMenuItemButtonStyle"),
            Padding = new Thickness(8, 6, 8, 6),
            ToolTip = $"{app.Tooltip}\n{app.ExecutablePath}"
        };

        var mainPanel = new DockPanel();
        var iconImg = new Image
        {
            Source = app.Icon,
            Width = 22,
            Height = 22,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.Fant);
        DockPanel.SetDock(iconImg, System.Windows.Controls.Dock.Left);
        mainPanel.Children.Add(iconImg);

        bool isDark = ThemeManager.IsDarkTheme;
        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = app.IsBackgroundOnly
                ? new SolidColorBrush(Color.FromArgb(isDark ? (byte)55 : (byte)26, 0, 122, 255))
                : new SolidColorBrush(Color.FromArgb(isDark ? (byte)55 : (byte)24, 16, 185, 129))
        };
        statusPill.Child = new TextBlock
        {
            Text = app.IsBackgroundOnly ? "Tray" : "Open",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = app.IsBackgroundOnly
                ? new SolidColorBrush(isDark ? Color.FromRgb(110, 185, 255) : Color.FromRgb(0, 102, 220))
                : new SolidColorBrush(isDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(5, 150, 105))
        };
        DockPanel.SetDock(statusPill, System.Windows.Controls.Dock.Right);
        mainPanel.Children.Add(statusPill);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(app.Tooltip) &&
            !app.Tooltip.Equals(app.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = app.Tooltip,
                FontSize = 10.5,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        mainPanel.Children.Add(textStack);
        mainBtn.Content = mainPanel;
        mainBtn.Click += (_, _) =>
        {
            ClosePopup();
            _trayService.OpenOrFocus(app);
        };
        Grid.SetColumn(mainBtn, 0);
        rowGrid.Children.Add(mainBtn);

        var folderBtn = new Button
        {
            Style = (Style)FindResource("TopBarButtonStyle"),
            Width = 26,
            Height = 26,
            Padding = new Thickness(5),
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = "Open File Location",
            Content = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("IconFolder"),
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                Fill = (Brush)FindResource("ThemeSecondaryInk")
            }
        };
        folderBtn.Click += (_, _) =>
        {
            ClosePopup();
            _trayService.OpenFileLocation(app);
        };
        Grid.SetColumn(folderBtn, 1);
        rowGrid.Children.Add(folderBtn);

        var quitBtn = new Button
        {
            Style = (Style)FindResource("TopBarButtonStyle"),
            Width = 26,
            Height = 26,
            Padding = new Thickness(6),
            Margin = new Thickness(1, 0, 0, 0),
            ToolTip = $"End Task ({app.DisplayName})",
            Content = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("IconQuit"),
                Width = 10,
                Height = 10,
                Stretch = Stretch.Uniform,
                Fill = (Brush)FindResource("GlassDangerBrush")
            }
        };
        quitBtn.Click += (_, _) =>
        {
            _trayService.EndBackgroundProcess(app);
            PopulateList();
        };
        Grid.SetColumn(quitBtn, 2);
        rowGrid.Children.Add(quitBtn);

        return rowGrid;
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

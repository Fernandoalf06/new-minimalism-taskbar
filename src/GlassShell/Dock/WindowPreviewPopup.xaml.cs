using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Models;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public partial class WindowPreviewPopup : Window, IDisposable
{
    private readonly List<IntPtr> _thumbnails = new();
    private readonly List<(IntPtr TargetHwnd, Border Placeholder)> _pendingThumbs = new();
    private IntPtr _hwnd;

    public WindowPreviewPopup()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: true, clickThrough: false);
            ThemeManager.ApplyPopupGlass(this);
        };
        ThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(bool _)
    {
        if (_hwnd != IntPtr.Zero)
            Dispatcher.BeginInvoke(() => ThemeManager.ApplyPopupGlass(this));
    }

    public void ShowForItem(DockItemModel item, Point anchorCenterDip)
    {
        var handles = item.RunningHandles.Where(NativeMethods.IsWindow).Take(4).ToList();
        if (handles.Count == 0)
        {
            HidePreview();
            return;
        }

        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        ClearThumbnails();
        PreviewCardsHost.Children.Clear();
        _pendingThumbs.Clear();

        foreach (var hwnd in handles)
        {
            string title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) title = item.Name;

            var card = new Border
            {
                Width = 196,
                Margin = new Thickness(4, 0, 4, 0),
                Padding = new Thickness(7, 6, 7, 7),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "ThemeCardBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "ThemeBorderBrush");

            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };

            var closeIcon = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("IconQuit"),
                Width = 8,
                Height = 8,
                Stretch = Stretch.Uniform
            };
            closeIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ThemeSecondaryInk");

            var closeBtn = new Button
            {
                Style = (Style)FindResource("TopBarButtonStyle"),
                Width = 20,
                Height = 20,
                Padding = new Thickness(4),
                ToolTip = "Close Window",
                Content = closeIcon
            };
            var capturedHwnd = hwnd;
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                AppLauncherService.CloseWindow(capturedHwnd);
                HidePreview();
            };
            DockPanel.SetDock(closeBtn, System.Windows.Controls.Dock.Right);
            header.Children.Add(closeBtn);

            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 4, 0)
            };
            titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "ThemePrimaryInk");
            header.Children.Add(titleBlock);

            stack.Children.Add(header);

            var placeholder = new Border
            {
                Width = 180,
                Height = 104,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(20, 0, 0, 0))
            };
            stack.Children.Add(placeholder);

            card.Child = stack;
            card.MouseLeftButtonUp += (_, _) =>
            {
                AppLauncherService.FocusWindow(capturedHwnd);
                HidePreview();
            };

            PreviewCardsHost.Children.Add(card);
            _pendingThumbs.Add((hwnd, placeholder));
        }

        PreviewRoot.Measure(new Size(960, 220));
        double totalW = Math.Max(216, PreviewRoot.DesiredSize.Width);
        double totalH = PreviewRoot.DesiredSize.Height;

        double maxLeft = SystemParameters.PrimaryScreenWidth - totalW - 8;
        Left = Math.Clamp(anchorCenterDip.X - (totalW / 2.0), 8, Math.Max(8, maxLeft));
        Top = Math.Max(34, anchorCenterDip.Y - totalH - 12);

        if (!IsVisible)
            Show();

        UpdateLayout();
        RegisterThumbnails();
    }

    public bool IsCursorOverPreview()
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return false;
        if (!NativeMethods.GetCursorPos(out var pt)) return false;
        if (!NativeMethods.GetWindowRect(_hwnd, out var rc)) return false;
        return pt.X >= rc.Left && pt.X <= rc.Right && pt.Y >= rc.Top && pt.Y <= rc.Bottom;
    }

    public void HidePreview()
    {
        ClearThumbnails();
        if (IsVisible)
            Hide();
    }

    private void RegisterThumbnails()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);

        foreach (var (targetHwnd, placeholder) in _pendingThumbs)
        {
            if (!NativeMethods.IsWindow(targetHwnd)) continue;

            if (NativeMethods.DwmRegisterThumbnail(_hwnd, targetHwnd, out IntPtr thumb) != 0 || thumb == IntPtr.Zero)
                continue;

            _thumbnails.Add(thumb);

            var topLeft = placeholder.TranslatePoint(new Point(0, 0), this);
            int boxLeft = (int)Math.Round(topLeft.X * dpi.DpiScaleX);
            int boxTop = (int)Math.Round(topLeft.Y * dpi.DpiScaleY);
            int boxW = Math.Max(16, (int)Math.Round(placeholder.ActualWidth * dpi.DpiScaleX));
            int boxH = Math.Max(16, (int)Math.Round(placeholder.ActualHeight * dpi.DpiScaleY));

            RECT dest = new() { Left = boxLeft, Top = boxTop, Right = boxLeft + boxW, Bottom = boxTop + boxH };

            if (NativeMethods.DwmQueryThumbnailSourceSize(thumb, out var srcSize) == 0 &&
                srcSize.cx > 0 && srcSize.cy > 0)
            {
                double scale = Math.Min((double)boxW / srcSize.cx, (double)boxH / srcSize.cy);
                int drawW = Math.Max(16, (int)Math.Round(srcSize.cx * scale));
                int drawH = Math.Max(16, (int)Math.Round(srcSize.cy * scale));
                int dx = boxLeft + ((boxW - drawW) / 2);
                int dy = boxTop + ((boxH - drawH) / 2);
                dest = new RECT { Left = dx, Top = dy, Right = dx + drawW, Bottom = dy + drawH };
            }

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_RECTDESTINATION |
                          NativeMethods.DWM_TNP_VISIBLE |
                          NativeMethods.DWM_TNP_OPACITY |
                          NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = dest,
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };
            NativeMethods.DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void ClearThumbnails()
    {
        foreach (var t in _thumbnails)
        {
            if (t != IntPtr.Zero)
                NativeMethods.DwmUnregisterThumbnail(t);
        }
        _thumbnails.Clear();
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    public void Dispose()
    {
        ClearThumbnails();
        Close();
    }
}

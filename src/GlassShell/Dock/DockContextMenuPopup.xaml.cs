using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using GlassShell.Models;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public partial class DockContextMenuPopup : Window
{
    private readonly GlobalMouseHook _mouseHook = new();
    private IntPtr _hwnd;

    public bool IsMenuOpen => IsVisible;

    public DockContextMenuPopup()
    {
        InitializeComponent();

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

    public void ShowForItem(
        DockItemModel item,
        Point anchorScreenDip,
        AppLauncherService launcher,
        RecycleBinService recycleBin,
        ConfigService configService,
        Action<DockItemModel> triggerBounce,
        Action<DockItemModel> pinAction,
        Action<DockItemModel> unpinAction,
        Action openPreferencesAction,
        Action quitAppAction,
        IntPtr ownerHwnd)
    {
        if (_hwnd != IntPtr.Zero) ThemeManager.ApplyPopupGlass(this);
        MenuItemsHost.Children.Clear();

        if (item.Kind == DockItemKind.StartButton)
        {
            AddItem("Open Start Menu", () => launcher.Launch(item));
            AddSeparator();
            AddItem("Preferences & Config...", openPreferencesAction);
            AddItem("Reload config.json", () => configService.ReloadAndNotify());
            AddItem("Restore Windows Taskbar", () =>
            {
                var updated = configService.Current.Clone();
                updated.General.HideWindowsTaskbar = false;
                configService.Save(updated, syncStartupRegistry: false);
                TaskbarHider.Restore();
            });
            AddSeparator();
            AddItem("Quit GlassShell", quitAppAction, isBold: true);
        }
        else if (item.Kind == DockItemKind.RecycleBin)
        {
            AddItem("Open Recycle Bin", () => recycleBin.Open(), isBold: true);
            AddSeparator();
            AddItem(
                recycleBin.IsEmpty ? "Empty Recycle Bin" : $"Empty Recycle Bin ({recycleBin.ItemCount} items)",
                () => recycleBin.Empty(ownerHwnd),
                isEnabled: !recycleBin.IsEmpty,
                isDanger: !recycleBin.IsEmpty);
        }
        else if (item.Kind == DockItemKind.App)
        {
            var validHandles = item.RunningHandles.Where(NativeMethods.IsWindow).Take(5).ToList();
            if (validHandles.Count > 1)
            {
                foreach (var winHandle in validHandles)
                {
                    string title = GetWindowTitle(winHandle);
                    if (string.IsNullOrWhiteSpace(title)) title = item.Name;
                    var captured = winHandle;
                    AddItem(title, () => AppLauncherService.FocusWindow(captured));
                }
                AddSeparator();
            }

            string primaryLabel = validHandles.Count > 0 ? $"Show / Switch to {item.Name}" : $"Open {item.Name}";
            AddItem(primaryLabel, () =>
            {
                if (validHandles.Count == 0) triggerBounce(item);
                launcher.FocusOrToggleWindow(item);
            }, isBold: true);

            AddItem("Open New Window", () =>
            {
                triggerBounce(item);
                launcher.Launch(item);
            });

            string resolved = AppLauncherService.ResolveExecutableOrTarget(item.Target, item.FallbackTarget);
            bool isFileExe = !string.IsNullOrWhiteSpace(resolved) && !resolved.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

            if (isFileExe)
            {
                AddItem("Run as Administrator", () =>
                {
                    triggerBounce(item);
                    launcher.LaunchAsAdmin(item);
                });
            }

            AddSeparator();

            if (item.IsPinned)
            {
                AddItem("Unpin from Dock", () => unpinAction(item));
            }
            else
            {
                AddItem("Pin to Dock", () => pinAction(item));
            }

            if (isFileExe)
            {
                AddItem("Open File Location", () => launcher.OpenFileLocation(item));
            }

            bool hasAnyProcessRunning = validHandles.Count > 0 || HasLiveProcess(item);
            if (hasAnyProcessRunning)
            {
                AddSeparator();
                if (validHandles.Count > 0)
                {
                    AddItem($"Close {item.Name}", () => launcher.CloseApp(item));
                }

                if (!AppLauncherService.IsExplorerShellItem(item))
                {
                    AddItem($"End Task ({item.Name})", () => launcher.EndTask(item), isDanger: true);
                }
            }
        }

        MenuBorder.Measure(new Size(320, 600));
        double w = Math.Max(216, MenuBorder.DesiredSize.Width);
        double h = MenuBorder.DesiredSize.Height;

        double maxLeft = SystemParameters.PrimaryScreenWidth - w - 8;
        double left = Math.Clamp(anchorScreenDip.X - (w / 2.0), 8, Math.Max(8, maxLeft));
        double top = Math.Max(34, anchorScreenDip.Y - h - 10);

        Left = left;
        Top = top;
        Show();
        Activate();
        _mouseHook.Start(Dispatcher, IsPointInsideWindow, ClosePopup);
    }

    public void Dismiss() => ClosePopup();

    private static bool HasLiveProcess(DockItemModel item)
    {
        foreach (string procName in item.ProcessNames)
        {
            if (string.IsNullOrWhiteSpace(procName) || procName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var procs = Process.GetProcessesByName(procName);
                bool any = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (any) return true;
            }
            catch { }
        }
        return false;
    }

    private void AddItem(string text, Action action, bool isBold = false, bool isEnabled = true, bool isDanger = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontWeight = isBold ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (isDanger)
            tb.Foreground = (Brush)FindResource("GlassDangerBrush");

        var btn = new Button
        {
            Style = (Style)FindResource("BigSurMenuItemButtonStyle"),
            IsEnabled = isEnabled,
            Content = tb
        };
        btn.Click += (_, _) =>
        {
            ClosePopup();
            action();
        };
        MenuItemsHost.Children.Add(btn);
    }

    private void AddSeparator()
    {
        var rect = new Rectangle
        {
            Height = 1,
            Margin = new Thickness(8, 4, 8, 4)
        };
        rect.SetResourceReference(Shape.FillProperty, "ThemeDividerBrush");
        MenuItemsHost.Children.Add(rect);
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
        Hide();
    }

    private void Window_Deactivated(object? sender, EventArgs e) => ClosePopup();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            ClosePopup();
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        int len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }
}

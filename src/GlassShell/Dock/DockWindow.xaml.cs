using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GlassShell.Models;
using GlassShell.Services;
using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public partial class DockWindow : Window, IDisposable
{
    private readonly ConfigService _configService;
    private readonly WindowTrackerService _windowTracker;
    private readonly RecycleBinService _recycleBinService;
    private readonly WindowOverlapService _overlapService;
    private readonly AppLauncherService _launcherService;
    private readonly Action _openPreferencesAction;
    private readonly Action _quitAppAction;
    private readonly DockBackdropWindow _backdropWindow;
    private readonly DockContextMenuPopup _contextMenuPopup;
    private readonly WindowPreviewPopup _previewPopup;
    private readonly DispatcherTimer _previewHoverTimer;
    private readonly DispatcherTimer _edgePollTimer;
    private readonly bool _isSelfTest;

    private readonly List<DockItemModel> _items = new();
    private readonly List<DockItemControl> _controls = new();

    private IntPtr _hwnd;
    private bool _isMouseInside;
    private bool _isRenderingHooked;
    private long _lastRenderTicks = Stopwatch.GetTimestamp();
    private DockItemControl? _hoveredControl;
    private DockItemControl? _pendingPreviewControl;
    private bool _isFullscreen;

    // Maximize auto-hide & edge hover reveal state (1 = shown, 0 = hidden below screen)
    private double _slideProgress = 1.0;
    private double _targetSlide = 1.0;
    private bool _hoverRevealed;
    private DateTime _hoverLeaveStartUtc = DateTime.MaxValue;

    // Seamless internal drag-to-reorder & drag-out-to-unpin state
    private DockItemControl? _dragCandidate;
    private Point _dragStartScreen;
    private bool _isInternalDragging;

    private int _lastSyncLeftPx;
    private int _lastSyncTopPx;
    private int _lastSyncWidthPx;
    private int _lastSyncHeightPx;
    private bool _lastForceFullBlur;
    private string _lastBlurMode = string.Empty;
    private double _lastBlurStrength = -1;
    private double _lastCornerRadius = -1;
    private string _lastOverlapSig = string.Empty;

    public DockWindow(
        ConfigService configService,
        WindowTrackerService windowTracker,
        RecycleBinService recycleBinService,
        WindowOverlapService overlapService,
        AppLauncherService launcherService,
        Action openPreferencesAction,
        Action quitAppAction,
        bool isSelfTest = false)
    {
        InitializeComponent();

        _configService = configService;
        _windowTracker = windowTracker;
        _recycleBinService = recycleBinService;
        _overlapService = overlapService;
        _launcherService = launcherService;
        _openPreferencesAction = openPreferencesAction;
        _quitAppAction = quitAppAction;
        _isSelfTest = isSelfTest;

        _backdropWindow = new DockBackdropWindow();
        _contextMenuPopup = new DockContextMenuPopup();
        _previewPopup = new WindowPreviewPopup();

        _previewHoverTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(420)
        };
        _previewHoverTimer.Tick += PreviewHoverTimer_Tick;

        _edgePollTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _edgePollTimer.Tick += EdgePollTimer_Tick;

        SourceInitialized += OnSourceInitialized;

        _windowTracker.RunningAppsChanged += apps => Dispatcher.BeginInvoke(() => SyncRunningApps(apps));
        _recycleBinService.Changed += () => Dispatcher.BeginInvoke(UpdateRecycleBinItem);
        _overlapService.StateChanged += () => Dispatcher.BeginInvoke(EvaluateAutoHideAndOverlap);
        _configService.ConfigChanged += cfg => Dispatcher.BeginInvoke(() => ApplyConfigAndRebuild(cfg));

        PositionOverlayWindow();
        ApplyVisualTheme(_configService.Current);
        RebuildDockItems();
    }

    public bool IsBackdropVisibleForSelfTest => _backdropWindow.IsVisible;
    public bool IsBackdropReadyForSelfTest => _backdropWindow.IsCompositionReady;
    public DockContextMenuPopup ContextMenuPopupForSelfTest => _contextMenuPopup;
    public WindowPreviewPopup PreviewPopupForSelfTest => _previewPopup;

    public void ShowWithBackdrop()
    {
        if (_isSelfTest) return;

        // Ensure backdrop HWND exists without showing a stray white box at default bounds
        _backdropWindow.EnsureCreated();
        Show();
        EvaluateAutoHideAndOverlap();
    }

    public void EnsureTopmostIfNotFullscreen()
    {
        _isFullscreen = _overlapService.IsFullscreenActive;
        if (_isFullscreen || _hwnd == IntPtr.Zero) return;

        bool shouldBeAutoHidden = _configService.Current.General.AutoHideOnMaximize && _overlapService.HasBottomDockingWindow;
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

        SyncBackdropBounds(force: true);
    }

    public void HandleDisplayOrSessionChange()
    {
        if (_isSelfTest || _hwnd == IntPtr.Zero) return;
        PositionOverlayWindow();
        EvaluateAutoHideAndOverlap();
        ApplySlideTransform();
        EnsureTopmostIfNotFullscreen();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: true, clickThrough: false);
    }

    private void PositionOverlayWindow()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double overlayH = Math.Max(170, (_configService.Current.Dock.IconSize * _configService.Current.Dock.MagnificationScale) + 102);

        Left = 0;
        Top = screenH - overlayH;
        Width = screenW;
        Height = overlayH;
    }

    private void ApplyConfigAndRebuild(AppConfig cfg)
    {
        PositionOverlayWindow();
        ApplyVisualTheme(cfg);
        RebuildDockItems();
        EvaluateAutoHideAndOverlap();
    }

    private void ApplyVisualTheme(AppConfig cfg)
    {
        bool isDark = cfg.Appearance.IsDarkTheme;

        // Smoothly scale base glass tint opacity according to user preference slider
        byte baseAlpha = isDark
            ? (byte)Math.Clamp((int)Math.Round((cfg.Appearance.GlassOpacity + 0.06) * 255), 18, 210)
            : (byte)Math.Clamp((int)Math.Round(cfg.Appearance.GlassOpacity * 255), 10, 195);

        DockPillBorder.Background = isDark
            ? new SolidColorBrush(Color.FromArgb(baseAlpha, 18, 22, 30))
            : new SolidColorBrush(Color.FromArgb(baseAlpha, 255, 255, 255));
        DockPillBorder.BorderBrush = isDark
            ? new SolidColorBrush(Color.FromArgb(52, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(88, 255, 255, 255));

        double blurStrength = cfg.Appearance.ClampedBlurStrength;
        byte overlapAlpha = isDark
            ? (byte)Math.Clamp((int)Math.Round(38 + blurStrength * 54), 38, 92)
            : (byte)Math.Clamp((int)Math.Round(24 + blurStrength * 44), 24, 68);
        OverlapTintLayer.Background = isDark
            ? new SolidColorBrush(Color.FromArgb(overlapAlpha, 20, 25, 34))
            : new SolidColorBrush(Color.FromArgb(overlapAlpha, 245, 249, 255));

        double radius = cfg.Appearance.DockCornerRadius;
        DockPillBorder.CornerRadius = new CornerRadius(radius);
        DockPillBorder.Margin = new Thickness(0, 0, 0, cfg.Appearance.DockBottomMargin);
        OverlapTintLayer.CornerRadius = new CornerRadius(Math.Max(4, radius - 1));

        foreach (var ctrl in _controls)
        {
            ctrl.ApplySizing(cfg.Dock.IconSize, cfg.Dock.IconSpacing, isDark);
        }
    }

    private void EvaluateAutoHideAndOverlap()
    {
        if (_isSelfTest) return;

        bool wasFullscreen = _isFullscreen;
        _isFullscreen = _overlapService.IsFullscreenActive;
        if (_isFullscreen && !wasFullscreen)
        {
            _previewPopup.HidePreview();
            _contextMenuPopup.Dismiss();
        }

        bool autoHide = _configService.Current.General.AutoHideOnMaximize && _overlapService.HasBottomDockingWindow;
        if (autoHide && !_isFullscreen)
        {
            if (!_edgePollTimer.IsEnabled)
                _edgePollTimer.Start();

            bool keepOpen = _hoverRevealed || _isMouseInside || _contextMenuPopup.IsMenuOpen || _previewPopup.IsVisible || _isInternalDragging;
            _targetSlide = keepOpen ? 1.0 : 0.0;
        }
        else
        {
            _edgePollTimer.Stop();
            _hoverRevealed = false;
            _hoverLeaveStartUtc = DateTime.MaxValue;
            _targetSlide = _isFullscreen ? 0.0 : 1.0;
        }

        if (wasFullscreen && !_isFullscreen && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSENDCHANGING);
        }

        if (Math.Abs(_slideProgress - _targetSlide) > 0.004)
        {
            EnsureRenderLoopRunning();
        }
        else
        {
            _slideProgress = _targetSlide;
            ApplySlideTransform();
        }

        SyncBackdropBounds(force: true);
    }

    private void EdgePollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_configService.Current.General.AutoHideOnMaximize || !_overlapService.HasBottomDockingWindow || _isFullscreen)
        {
            _hoverRevealed = false;
            return;
        }

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int screenBottomPx = (int)Math.Round(SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY);

        if (!_hoverRevealed)
        {
            if (pt.Y >= screenBottomPx - 3)
            {
                _hoverRevealed = true;
                _hoverLeaveStartUtc = DateTime.MaxValue;
                EvaluateAutoHideAndOverlap();
            }
        }
        else
        {
            bool keepOpen = _isMouseInside ||
                            _contextMenuPopup.IsMenuOpen ||
                            _previewPopup.IsCursorOverPreview() ||
                            _isInternalDragging ||
                            pt.Y >= screenBottomPx - 6;

            if (keepOpen)
            {
                _hoverLeaveStartUtc = DateTime.MaxValue;
            }
            else
            {
                if (_hoverLeaveStartUtc == DateTime.MaxValue)
                    _hoverLeaveStartUtc = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _hoverLeaveStartUtc).TotalMilliseconds >= 260)
                {
                    _hoverRevealed = false;
                    _hoverLeaveStartUtc = DateTime.MaxValue;
                    EvaluateAutoHideAndOverlap();
                }
            }
        }
    }

    private void ApplySlideTransform()
    {
        double pillH = Math.Max(56, DockPillBorder.ActualHeight);
        double travel = pillH + _configService.Current.Appearance.DockBottomMargin + 36;
        DockAutoHideTransform.Y = travel * (1.0 - _slideProgress);
        RootOverlay.Opacity = Math.Clamp(_slideProgress * 1.15, 0.0, 1.0);
        IsHitTestVisible = _slideProgress > 0.25;
    }

    public void RebuildDockItems()
    {
        var cfg = _configService.Current;
        var running = _windowTracker.RunningApps;

        var activeBounces = _items
            .Where(i => i.BounceElapsed >= 0)
            .ToDictionary(i => i.Id, i => i.BounceElapsed, StringComparer.OrdinalIgnoreCase);

        _items.Clear();
        _controls.Clear();
        DockItemsPanel.Children.Clear();

        _items.Add(new DockItemModel
        {
            Kind = DockItemKind.StartButton,
            Id = "__start__",
            Name = "Start",
            TooltipText = "Start Menu"
        });

        var matchedRunningKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pinned in cfg.PinnedApps)
        {
            var icon = ShellIconExtractor.GetAppIcon(pinned.IconPath, pinned.Target, pinned.FallbackTarget, IntPtr.Zero, pinned.Name);
            var item = new DockItemModel
            {
                Kind = DockItemKind.App,
                Id = string.IsNullOrWhiteSpace(pinned.Id) ? pinned.Name.ToLowerInvariant().Replace(' ', '-') : pinned.Id,
                Name = pinned.Name,
                Target = pinned.Target,
                FallbackTarget = pinned.FallbackTarget,
                Arguments = pinned.Arguments,
                IconPath = pinned.IconPath,
                ProcessNames = new List<string>(pinned.ProcessNames),
                WindowClass = pinned.WindowClass,
                IsPinned = true,
                Icon = icon
            };

            AttachMatchingRunningState(item, running, matchedRunningKeys);
            if (activeBounces.TryGetValue(item.Id, out double elapsed))
                item.BounceElapsed = elapsed;

            _items.Add(item);
        }

        if (cfg.Dock.ShowRunningUnpinnedApps)
        {
            foreach (var app in running)
            {
                if (matchedRunningKeys.Contains(app.Key))
                    continue;

                var item = new DockItemModel
                {
                    Kind = DockItemKind.App,
                    Id = $"running:{app.Key}",
                    Name = app.DisplayName,
                    Target = app.ExecutablePath,
                    ProcessNames = new List<string> { app.ProcessName },
                    WindowClass = app.WindowClass,
                    IsPinned = false,
                    IsRunning = true,
                    IsFocused = app.IsForeground,
                    Icon = app.Icon ?? ShellIconExtractor.GetAppIcon(null, app.ExecutablePath, null, app.ActiveHandle, app.DisplayName)
                };
                item.RunningHandles.AddRange(app.WindowHandles);
                _items.Add(item);
            }
        }

        if (cfg.Dock.ShowRecycleBin)
        {
            _items.Add(new DockItemModel
            {
                Kind = DockItemKind.Divider,
                Id = "__divider__",
                Name = string.Empty
            });

            _items.Add(new DockItemModel
            {
                Kind = DockItemKind.RecycleBin,
                Id = "__recycle_bin__",
                Name = "Recycle Bin",
                Icon = _recycleBinService.CurrentIcon,
                RecycleBinItemCount = _recycleBinService.ItemCount,
                TooltipText = FormatRecycleBinTooltip(_recycleBinService.ItemCount)
            });
        }

        bool isDark = cfg.Appearance.IsDarkTheme;
        foreach (var item in _items)
        {
            var ctrl = new DockItemControl(item);
            ctrl.ApplySizing(cfg.Dock.IconSize, cfg.Dock.IconSpacing, isDark);

            if (item.Kind != DockItemKind.Divider)
            {
                ctrl.MouseLeftButtonDown += (_, e) => OnItemMouseLeftButtonDown(ctrl, e);
                ctrl.MouseMove += (_, e) => OnItemMouseMove(ctrl, e);
                ctrl.MouseLeftButtonUp += (_, e) => OnItemMouseLeftButtonUp(ctrl, e);
                ctrl.MouseUp += (_, e) =>
                {
                    if (e.ChangedButton == MouseButton.Middle && item.Kind == DockItemKind.App)
                    {
                        e.Handled = true;
                        TriggerBounce(item);
                        _launcherService.Launch(item);
                    }
                };
                ctrl.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ShowItemContextMenu(ctrl);
                };
            }

            _controls.Add(ctrl);
            DockItemsPanel.Children.Add(ctrl);
        }

        SyncBackdropBounds(force: true);
    }

    private void SyncRunningApps(IReadOnlyList<RunningAppInfo> running)
    {
        if (_isInternalDragging) return;

        var cfg = _configService.Current;
        var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _items.Where(i => i.Kind == DockItemKind.App && i.IsPinned))
        {
            AttachMatchingRunningState(item, running, matchedKeys);
        }

        var currentUnpinnedIds = _items
            .Where(i => i.Kind == DockItemKind.App && !i.IsPinned)
            .Select(i => i.Id)
            .ToList();

        var expectedUnpinned = cfg.Dock.ShowRunningUnpinnedApps
            ? running.Where(r => !matchedKeys.Contains(r.Key)).ToList()
            : new List<RunningAppInfo>();

        var expectedIds = expectedUnpinned.Select(r => $"running:{r.Key}").ToList();

        if (!currentUnpinnedIds.SequenceEqual(expectedIds, StringComparer.OrdinalIgnoreCase))
        {
            RebuildDockItems();
            return;
        }

        foreach (var app in expectedUnpinned)
        {
            var item = _items.FirstOrDefault(i => i.Id.Equals($"running:{app.Key}", StringComparison.OrdinalIgnoreCase));
            if (item != null)
            {
                item.RunningHandles.Clear();
                item.RunningHandles.AddRange(app.WindowHandles);
                item.IsRunning = true;
                item.IsFocused = app.IsForeground;
            }
        }
    }

    private static void AttachMatchingRunningState(
        DockItemModel item,
        IReadOnlyList<RunningAppInfo> running,
        HashSet<string> matchedRunningKeys)
    {
        item.RunningHandles.Clear();
        bool anyRunning = false;
        bool anyFocused = false;

        foreach (var app in running)
        {
            bool procMatch = item.ProcessNames.Any(p => p.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase));
            if (!procMatch) continue;

            if (!string.IsNullOrWhiteSpace(item.WindowClass) &&
                !item.WindowClass.Equals(app.WindowClass, StringComparison.OrdinalIgnoreCase))
                continue;

            matchedRunningKeys.Add(app.Key);
            item.RunningHandles.AddRange(app.WindowHandles);
            anyRunning = true;
            if (app.IsForeground)
                anyFocused = true;
        }

        item.IsRunning = anyRunning;
        item.IsFocused = anyFocused;
        item.IsBackgroundOnly = false;
    }

    private void UpdateRecycleBinItem()
    {
        var trash = _items.FirstOrDefault(i => i.Kind == DockItemKind.RecycleBin);
        if (trash == null) return;

        trash.Icon = _recycleBinService.CurrentIcon;
        trash.RecycleBinItemCount = _recycleBinService.ItemCount;
        trash.TooltipText = FormatRecycleBinTooltip(_recycleBinService.ItemCount);

        if (_hoveredControl?.Item == trash)
            TooltipLabel.Text = trash.TooltipText;
    }

    private static string FormatRecycleBinTooltip(long count)
        => count <= 0 ? "Recycle Bin (Empty)" : $"Recycle Bin ({count} item{(count == 1 ? "" : "s")})";

    // =========================================================================
    // Seamless Floating Ghost + Live Slot Reordering + Drag-Out Unpin
    // =========================================================================
    private void OnItemMouseLeftButtonDown(DockItemControl ctrl, MouseButtonEventArgs e)
    {
        if (ctrl.Item.Kind == DockItemKind.App && ctrl.Item.IsPinned)
        {
            _dragCandidate = ctrl;
            _dragStartScreen = ctrl.PointToScreen(e.GetPosition(ctrl));
            _isInternalDragging = false;
            ctrl.CaptureMouse();
        }
    }

    private void OnItemMouseMove(DockItemControl ctrl, MouseEventArgs e)
    {
        if (_dragCandidate != ctrl || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point curScreen = ctrl.PointToScreen(e.GetPosition(ctrl));
        double dx = curScreen.X - _dragStartScreen.X;
        double dy = curScreen.Y - _dragStartScreen.Y;

        if (!_isInternalDragging && (Math.Abs(dx) > 8 || Math.Abs(dy) > 8))
        {
            _isInternalDragging = true;
            _previewHoverTimer.Stop();
            _previewPopup.HidePreview();
            TooltipPillContainer.Visibility = Visibility.Collapsed;

            double iconSize = _configService.Current.Dock.IconSize * 1.15;
            DragGhostImage.Source = ctrl.Item.Icon;
            DragGhostImage.Width = iconSize;
            DragGhostImage.Height = iconSize;
            DragRemoveBadge.Visibility = Visibility.Collapsed;
            DragGhostContainer.Visibility = Visibility.Visible;

            ctrl.Opacity = 0.0;
        }

        if (_isInternalDragging)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point localInCanvas = PointFromScreen(curScreen);
            double dyDip = dy / dpi.DpiScaleY;
            bool willRemove = dyDip < -85;

            DragRemoveBadge.Visibility = willRemove ? Visibility.Visible : Visibility.Collapsed;
            DragGhostImage.Opacity = willRemove ? 0.65 : 0.96;

            DragGhostContainer.Measure(new Size(140, 140));
            double ghostW = DragGhostContainer.DesiredSize.Width;
            double ghostH = DragGhostContainer.DesiredSize.Height;

            Canvas.SetLeft(DragGhostContainer, localInCanvas.X - (ghostW / 2.0));
            Canvas.SetTop(DragGhostContainer, Math.Max(2, localInCanvas.Y - (ghostH / 2.0)));

            if (!willRemove)
            {
                Point localInPanel = DockItemsPanel.PointFromScreen(curScreen);
                SwapDraggedSlotLive(ctrl, localInPanel.X);
            }

            EnsureRenderLoopRunning();
        }
    }

    private void OnItemMouseLeftButtonUp(DockItemControl ctrl, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (_dragCandidate == ctrl)
        {
            ctrl.ReleaseMouseCapture();
            ctrl.Opacity = 1.0;
            DragGhostContainer.Visibility = Visibility.Collapsed;
            DragRemoveBadge.Visibility = Visibility.Collapsed;
            DropInsertBar.Visibility = Visibility.Collapsed;

            if (_isInternalDragging)
            {
                Point endScreen = ctrl.PointToScreen(e.GetPosition(ctrl));
                var dpi = VisualTreeHelper.GetDpi(this);
                double dyDip = (endScreen.Y - _dragStartScreen.Y) / dpi.DpiScaleY;

                _dragCandidate = null;
                _isInternalDragging = false;

                if (dyDip < -85)
                    UnpinItem(ctrl.Item);
                else
                    CommitLivePinnedOrderToConfig();
                return;
            }

            _dragCandidate = null;
            _isInternalDragging = false;
        }

        HandleLeftClick(ctrl);
    }

    private void SwapDraggedSlotLive(DockItemControl draggedCtrl, double cursorXInPanel)
    {
        int currentListIdx = _controls.IndexOf(draggedCtrl);
        if (currentListIdx < 0) return;

        int firstPinnedIdx = _controls.FindIndex(c => c.Item.Kind == DockItemKind.App && c.Item.IsPinned);
        int lastPinnedIdx = _controls.FindLastIndex(c => c.Item.Kind == DockItemKind.App && c.Item.IsPinned);
        if (firstPinnedIdx < 0 || lastPinnedIdx < firstPinnedIdx) return;

        int targetListIdx = currentListIdx;
        double x = 0;
        for (int i = 0; i < _controls.Count; i++)
        {
            double w = _controls[i].ActualWidth;
            if (i >= firstPinnedIdx && i <= lastPinnedIdx)
            {
                double mid = x + (w / 2.0);
                if (i < currentListIdx && cursorXInPanel < mid)
                {
                    targetListIdx = i;
                    break;
                }
                if (i > currentListIdx && cursorXInPanel > mid)
                {
                    targetListIdx = i;
                }
            }
            x += w;
        }

        if (targetListIdx != currentListIdx)
        {
            var itemModel = _items[currentListIdx];
            _items.RemoveAt(currentListIdx);
            _items.Insert(targetListIdx, itemModel);

            _controls.RemoveAt(currentListIdx);
            _controls.Insert(targetListIdx, draggedCtrl);

            DockItemsPanel.Children.RemoveAt(currentListIdx);
            DockItemsPanel.Children.Insert(targetListIdx, draggedCtrl);
        }
    }

    private void CommitLivePinnedOrderToConfig()
    {
        var updated = _configService.Current.Clone();
        var reordered = new List<PinnedAppConfig>();

        foreach (var item in _items.Where(i => i.Kind == DockItemKind.App && i.IsPinned))
        {
            var existing = updated.PinnedApps.FirstOrDefault(p =>
                p.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                reordered.Add(existing);
        }

        if (reordered.Count == updated.PinnedApps.Count &&
            !reordered.Select(p => p.Id).SequenceEqual(updated.PinnedApps.Select(p => p.Id), StringComparer.OrdinalIgnoreCase))
        {
            updated.PinnedApps = reordered;
            _configService.Save(updated);
        }
    }

    // =========================================================================
    // External Drag & Drop
    // =========================================================================
    private void DockWindow_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files == null || files.Length == 0)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var hitCtrl = HitTestControlAt(e.GetPosition(DockItemsPanel));
        if (hitCtrl != null && hitCtrl.Item.Kind == DockItemKind.RecycleBin)
        {
            e.Effects = DragDropEffects.Move;
            DropInsertBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (hitCtrl != null && hitCtrl.Item.Kind == DockItemKind.App && !AreAllPinnableTargets(files))
        {
            e.Effects = DragDropEffects.Copy;
            DropInsertBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }

        if (AreAllPinnableTargets(files))
        {
            e.Effects = DragDropEffects.Link;
            ShowDropInsertIndicatorAt(e.GetPosition(DockPillBorder).X);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            DropInsertBar.Visibility = Visibility.Collapsed;
        }
        e.Handled = true;
    }

    private void DockWindow_DragLeave(object sender, DragEventArgs e)
    {
        DropInsertBar.Visibility = Visibility.Collapsed;
    }

    private void DockWindow_Drop(object sender, DragEventArgs e)
    {
        DropInsertBar.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files == null || files.Length == 0) return;

        var hitCtrl = HitTestControlAt(e.GetPosition(DockItemsPanel));
        if (hitCtrl != null && hitCtrl.Item.Kind == DockItemKind.RecycleBin)
        {
            _recycleBinService.SendToRecycleBin(files, _hwnd);
            e.Handled = true;
            return;
        }

        if (hitCtrl != null && hitCtrl.Item.Kind == DockItemKind.App && !AreAllPinnableTargets(files))
        {
            string quoted = string.Join(" ", files.Select(f => $"\"{f}\""));
            TriggerBounce(hitCtrl.Item);
            _launcherService.Launch(hitCtrl.Item, quoted);
            e.Handled = true;
            return;
        }

        int insertAt = CalculatePinnedInsertionIndex(e.GetPosition(DockItemsPanel).X);
        PinDroppedPaths(files, insertAt);
        e.Handled = true;
    }

    private static bool AreAllPinnableTargets(string[] paths)
    {
        return paths.All(p =>
        {
            if (Directory.Exists(p)) return true;
            string ext = Path.GetExtension(p);
            return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
        });
    }

    private void PinDroppedPaths(string[] paths, int insertIndex)
    {
        var updated = _configService.Current.Clone();
        bool changed = false;

        foreach (string raw in paths)
        {
            string target = raw;
            string args = string.Empty;
            string iconPath = string.Empty;
            string name = Directory.Exists(raw)
                ? new DirectoryInfo(raw).Name
                : Path.GetFileNameWithoutExtension(raw);

            if (Path.GetExtension(raw).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = ShellIconExtractor.ResolveShortcut(raw);
                if (resolved != null && !string.IsNullOrWhiteSpace(resolved.TargetPath))
                {
                    target = resolved.TargetPath;
                    args = resolved.Arguments;
                    iconPath = resolved.IconPath;
                    if (!string.IsNullOrWhiteSpace(resolved.DisplayName))
                        name = resolved.DisplayName;
                }
            }

            if (string.IsNullOrWhiteSpace(target)) continue;

            if (updated.PinnedApps.Any(p =>
                p.Target.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string procName = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(target)
                : string.Empty;

            var newPin = new PinnedAppConfig
            {
                Id = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid().ToString("N")[..4]}",
                Name = name,
                Target = target,
                Arguments = args,
                IconPath = iconPath,
                ProcessNames = string.IsNullOrEmpty(procName) ? new List<string>() : new List<string> { procName }
            };

            int idx = Math.Clamp(insertIndex, 0, updated.PinnedApps.Count);
            updated.PinnedApps.Insert(idx, newPin);
            insertIndex++;
            changed = true;
        }

        if (changed)
            _configService.Save(updated);
    }

    private DockItemControl? HitTestControlAt(Point pointInPanel)
    {
        double x = 0;
        foreach (var ctrl in _controls)
        {
            double w = ctrl.ActualWidth;
            if (pointInPanel.X >= x && pointInPanel.X <= x + w)
                return ctrl;
            x += w;
        }
        return null;
    }

    private int CalculatePinnedInsertionIndex(double xInPanel)
    {
        int pinnedSeen = 0;
        double x = 0;
        foreach (var ctrl in _controls)
        {
            double mid = x + (ctrl.ActualWidth / 2.0);
            if (ctrl.Item.Kind == DockItemKind.App && ctrl.Item.IsPinned)
            {
                if (xInPanel < mid)
                    return pinnedSeen;
                pinnedSeen++;
            }
            else if (ctrl.Item.Kind == DockItemKind.Divider || (ctrl.Item.Kind == DockItemKind.App && !ctrl.Item.IsPinned))
            {
                return pinnedSeen;
            }
            x += ctrl.ActualWidth;
        }
        return pinnedSeen;
    }

    private void ShowDropInsertIndicatorAt(double xInPill)
    {
        DropInsertBar.Height = _configService.Current.Dock.IconSize;
        Canvas.SetLeft(DropInsertBar, Math.Clamp(xInPill - 1.5, 6, Math.Max(10, DockPillBorder.ActualWidth - 10)));
        DropInsertBar.Visibility = Visibility.Visible;
    }

    // =========================================================================
    // Click, Context Menu & Live Window Preview
    // =========================================================================
    private void HandleLeftClick(DockItemControl ctrl)
    {
        _previewHoverTimer.Stop();
        _previewPopup.HidePreview();

        var item = ctrl.Item;

        if (item.Kind == DockItemKind.StartButton)
        {
            TriggerBounce(item);
            _launcherService.Launch(item);
            return;
        }

        if (item.Kind == DockItemKind.RecycleBin)
        {
            TriggerBounce(item);
            _recycleBinService.Open();
            return;
        }

        if (item.IsRunning && item.RunningHandles.Count > 0)
        {
            _launcherService.FocusOrToggleWindow(item);
        }
        else
        {
            TriggerBounce(item);
            _launcherService.Launch(item);
        }
    }

    private void TriggerBounce(DockItemModel item)
    {
        if (!_configService.Current.Dock.BounceOnLaunch)
            return;

        item.BounceElapsed = 0.0;
        EnsureRenderLoopRunning();
    }

    private void ShowItemContextMenu(DockItemControl ctrl)
    {
        _previewHoverTimer.Stop();
        _previewPopup.HidePreview();
        TooltipPillContainer.Visibility = Visibility.Collapsed;

        var dpi = VisualTreeHelper.GetDpi(this);
        Point topCenterScreenPx = ctrl.PointToScreen(new Point(ctrl.ActualWidth / 2.0, 0));
        Point anchorDip = new(topCenterScreenPx.X / dpi.DpiScaleX, topCenterScreenPx.Y / dpi.DpiScaleY);

        _contextMenuPopup.ShowForItem(
            ctrl.Item,
            anchorDip,
            _launcherService,
            _recycleBinService,
            _configService,
            TriggerBounce,
            PinItem,
            UnpinItem,
            _openPreferencesAction,
            _quitAppAction,
            _hwnd);
    }

    private void PinItem(DockItemModel item)
    {
        var updated = _configService.Current.Clone();
        if (updated.PinnedApps.Any(p => p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            return;

        updated.PinnedApps.Add(new PinnedAppConfig
        {
            Id = item.Name.ToLowerInvariant().Replace(' ', '-'),
            Name = item.Name,
            Target = item.Target,
            FallbackTarget = item.FallbackTarget,
            Arguments = item.Arguments,
            IconPath = item.IconPath,
            ProcessNames = new List<string>(item.ProcessNames),
            WindowClass = item.WindowClass
        });
        _configService.Save(updated);
    }

    private void UnpinItem(DockItemModel item)
    {
        var updated = _configService.Current.Clone();
        updated.PinnedApps.RemoveAll(p =>
            p.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        _configService.Save(updated);
    }

    private void PreviewHoverTimer_Tick(object? sender, EventArgs e)
    {
        _previewHoverTimer.Stop();
        if (!_configService.Current.Dock.ShowHoverWindowPreview || _contextMenuPopup.IsMenuOpen || _isInternalDragging)
            return;

        if (_pendingPreviewControl != null &&
            _pendingPreviewControl == _hoveredControl &&
            _pendingPreviewControl.Item.Kind == DockItemKind.App &&
            _pendingPreviewControl.Item.IsRunning &&
            _pendingPreviewControl.Item.RunningHandles.Count > 0)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Point topCenterPx = _pendingPreviewControl.PointToScreen(new Point(_pendingPreviewControl.ActualWidth / 2.0, 0));
            Point anchorDip = new(topCenterPx.X / dpi.DpiScaleX, topCenterPx.Y / dpi.DpiScaleY);
            _previewPopup.ShowForItem(_pendingPreviewControl.Item, anchorDip);
        }
    }

    // =========================================================================
    // Native Refresh-Synced (60..165+ Hz) Magnification, Bounce & Slide Loop
    // =========================================================================
    private void DockPill_MouseEnter(object sender, MouseEventArgs e)
    {
        _isMouseInside = true;
        EnsureRenderLoopRunning();
    }

    private void DockPill_MouseMove(object sender, MouseEventArgs e)
    {
        _isMouseInside = true;
        EnsureRenderLoopRunning();
    }

    private void DockPill_MouseLeave(object sender, MouseEventArgs e)
    {
        _isMouseInside = false;
        _hoveredControl = null;
        _pendingPreviewControl = null;
        _previewHoverTimer.Stop();
        TooltipPillContainer.Visibility = Visibility.Collapsed;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            await Task.Delay(120);
            if (!_isMouseInside && !_previewPopup.IsCursorOverPreview())
                _previewPopup.HidePreview();
        });

        EnsureRenderLoopRunning();
    }

    private void EnsureRenderLoopRunning()
    {
        if (_isRenderingHooked) return;
        _lastRenderTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnCompositionRendering;
        _isRenderingHooked = true;
    }

    private void StopRenderLoop()
    {
        if (!_isRenderingHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _isRenderingHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long nowTicks = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((nowTicks - _lastRenderTicks) / (double)Stopwatch.Frequency, 0.0005, 0.05);
        _lastRenderTicks = nowTicks;

        double alpha = 1.0 - Math.Exp(-24.0 * dt);
        bool anyAnimating = _isMouseInside || _isInternalDragging;

        // 1. Auto-hide slide interpolation
        if (Math.Abs(_slideProgress - _targetSlide) > 0.003)
        {
            _slideProgress += (_targetSlide - _slideProgress) * alpha;
            if (Math.Abs(_slideProgress - _targetSlide) <= 0.003)
                _slideProgress = _targetSlide;
            else
                anyAnimating = true;

            ApplySlideTransform();
        }
        else
        {
            _slideProgress = _targetSlide;
            ApplySlideTransform();
        }

        // 2. Magnification & Tooltip
        var dockCfg = _configService.Current.Dock;
        bool magEnabled = dockCfg.MagnificationEnabled;
        double maxScale = Math.Max(1.0, dockCfg.MagnificationScale);
        double radius = Math.Max(40, dockCfg.MagnificationRadius);

        double cursorX = -1;
        DockItemControl? nearestCtrl = null;
        double nearestDist = double.MaxValue;

        if ((_isMouseInside || _isInternalDragging) && NativeMethods.GetCursorPos(out var pt))
        {
            var localCursor = PointFromScreen(new Point(pt.X, pt.Y));
            cursorX = localCursor.X;
        }

        foreach (var ctrl in _controls)
        {
            if (ctrl.Item.Kind == DockItemKind.Divider)
                continue;

            double center = ctrl.GetSlotCenterXRelativeTo(this);
            double dist = (_isMouseInside && !_isInternalDragging) ? Math.Abs(cursorX - center) : double.MaxValue;

            if (_isMouseInside && !_isInternalDragging && dist < nearestDist)
            {
                nearestDist = dist;
                nearestCtrl = ctrl;
            }

            if (_isMouseInside && !_isInternalDragging && magEnabled && dist < radius)
            {
                double t = (1.0 + Math.Cos(Math.PI * dist / radius)) * 0.5;
                ctrl.Item.TargetScale = 1.0 + ((maxScale - 1.0) * t);
            }
            else
            {
                ctrl.Item.TargetScale = 1.0;
            }
        }

        if (_isMouseInside && !_isInternalDragging && _slideProgress > 0.7 && nearestCtrl != null && nearestDist < (dockCfg.IconSize * 0.95) && !_contextMenuPopup.IsMenuOpen)
        {
            if (_hoveredControl != nearestCtrl)
            {
                _hoveredControl = nearestCtrl;
                _pendingPreviewControl = nearestCtrl;
                _previewPopup.HidePreview();
                _previewHoverTimer.Stop();
                if (dockCfg.ShowHoverWindowPreview && nearestCtrl.Item.Kind == DockItemKind.App && nearestCtrl.Item.IsRunning)
                    _previewHoverTimer.Start();
            }

            if (!_previewPopup.IsVisible)
            {
                TooltipLabel.Text = nearestCtrl.Item.TooltipText;
                TooltipPillContainer.Visibility = Visibility.Visible;
                TooltipPillContainer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

                double centerX = nearestCtrl.GetSlotCenterXRelativeTo(TooltipCanvas);
                double pillLeft = centerX - (TooltipPillContainer.DesiredSize.Width / 2.0);
                double iconTopY = Height - _configService.Current.Appearance.DockBottomMargin - 18 - (dockCfg.IconSize * nearestCtrl.Item.CurrentScale) - ((nearestCtrl.Item.CurrentScale - 1.0) * dockCfg.IconSize * 0.16) + nearestCtrl.Item.BounceOffsetY;
                double pillTop = Math.Max(4, iconTopY - TooltipPillContainer.DesiredSize.Height - 8);

                Canvas.SetLeft(TooltipPillContainer, pillLeft);
                Canvas.SetTop(TooltipPillContainer, pillTop);
            }
            else
            {
                TooltipPillContainer.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            _hoveredControl = null;
            _pendingPreviewControl = null;
            _previewHoverTimer.Stop();
            TooltipPillContainer.Visibility = Visibility.Collapsed;
        }

        // 3. Spring scale & launch bounce
        foreach (var ctrl in _controls)
        {
            if (ctrl.Item.Kind == DockItemKind.Divider)
                continue;

            double scale = ctrl.Item.CurrentScale + ((ctrl.Item.TargetScale - ctrl.Item.CurrentScale) * alpha);
            if (Math.Abs(scale - ctrl.Item.TargetScale) < 0.0015)
                scale = ctrl.Item.TargetScale;
            else
                anyAnimating = true;

            double bounceY = 0;
            if (ctrl.Item.BounceElapsed >= 0)
            {
                ctrl.Item.BounceElapsed += dt;
                const double duration = 1.25;
                if (ctrl.Item.BounceElapsed >= duration)
                {
                    ctrl.Item.BounceElapsed = -1.0;
                    bounceY = 0;
                }
                else
                {
                    double p = ctrl.Item.BounceElapsed / duration;
                    double damping = Math.Pow(1.0 - p, 1.35);
                    bounceY = -Math.Abs(Math.Sin(p * Math.PI * 3.0)) * 22.0 * damping;
                    anyAnimating = true;
                }
            }

            ctrl.UpdateAnimatedTransform(scale, bounceY);
        }

        SyncBackdropBounds(force: false);

        if (!anyAnimating)
        {
            StopRenderLoop();
        }
    }

    private void DockPill_SizeChanged(object sender, SizeChangedEventArgs e) => SyncBackdropBounds(force: true);
    private void DockPill_LayoutUpdated(object? sender, EventArgs e) => SyncBackdropBounds(force: false);

    private void SyncBackdropBounds(bool force)
    {
        if (_isSelfTest || !IsVisible || DockPillBorder.ActualWidth <= 4 || DockPillBorder.ActualHeight <= 4)
            return;

        try
        {
            var cfg = _configService.Current;
            var appCfg = cfg.Appearance;
            string blurMode = appCfg.NormalizedBlurMode;
            bool enableBlur = blurMode != "off";
            double blurStrength = appCfg.ClampedBlurStrength;
            bool hideBackdrop = _isFullscreen || _slideProgress <= 0.04 || !enableBlur;

            if (hideBackdrop)
            {
                OverlapTintLayer.Clip = null;
                OverlapTintLayer.Visibility = Visibility.Collapsed;
                _backdropWindow.HideImmediate();
                _lastOverlapSig = "HIDDEN";
                return;
            }

            var topLeftPx = DockPillBorder.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(this);

            int leftPx = (int)Math.Round(topLeftPx.X) + 1;
            int topPx = (int)Math.Round(topLeftPx.Y) + 1;
            int widthPx = Math.Max(4, (int)Math.Round(DockPillBorder.ActualWidth * dpi.DpiScaleX) - 2);
            int heightPx = Math.Max(4, (int)Math.Round(DockPillBorder.ActualHeight * dpi.DpiScaleY) - 2);

            var pillRectPx = new RECT { Left = leftPx, Top = topPx, Right = leftPx + widthPx, Bottom = topPx + heightPx };
            bool forceFullBlur = string.Equals(blurMode, "always", StringComparison.Ordinal) ||
                                 (cfg.General.AutoHideOnMaximize && _overlapService.HasBottomDockingWindow && _hoverRevealed);
            var overlapsPx = forceFullBlur ? new List<RECT>() : _overlapService.ComputeLocalOverlaps(pillRectPx);

            string overlapSig = forceFullBlur
                ? "FULL"
                : string.Join("|", overlapsPx.Select(r => $"{r.Left},{r.Top},{r.Right},{r.Bottom}"));

            if (!force &&
                leftPx == _lastSyncLeftPx &&
                topPx == _lastSyncTopPx &&
                widthPx == _lastSyncWidthPx &&
                heightPx == _lastSyncHeightPx &&
                forceFullBlur == _lastForceFullBlur &&
                blurMode == _lastBlurMode &&
                Math.Abs(blurStrength - _lastBlurStrength) < 0.005 &&
                Math.Abs(appCfg.DockCornerRadius - _lastCornerRadius) < 0.05 &&
                overlapSig == _lastOverlapSig)
            {
                return;
            }

            _lastSyncLeftPx = leftPx;
            _lastSyncTopPx = topPx;
            _lastSyncWidthPx = widthPx;
            _lastSyncHeightPx = heightPx;
            _lastForceFullBlur = forceFullBlur;
            _lastBlurMode = blurMode;
            _lastBlurStrength = blurStrength;
            _lastCornerRadius = appCfg.DockCornerRadius;
            _lastOverlapSig = overlapSig;

            // Clip partial frosted tint layer strictly to overlapping windows with Nonzero fill rule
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

            _backdropWindow.SyncOverlapBounds(
                leftPx,
                topPx,
                widthPx,
                heightPx,
                Math.Max(4, appCfg.DockCornerRadius - 1.0),
                dpi.DpiScaleX,
                enableBlur,
                blurStrength,
                hideBackdrop: false,
                _hwnd,
                overlapsPx,
                forceFullBlur);
        }
        catch { }
    }

    public void Dispose()
    {
        StopRenderLoop();
        _edgePollTimer.Stop();
        _previewHoverTimer.Stop();
        _previewPopup.Dispose();
        _contextMenuPopup.Close();
        _backdropWindow.Close();
    }
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public partial class DockBackdropWindow : Window
{
    private IntPtr _hwnd;
    private bool _isCurrentlyShown;
    private bool _lastBlurEnabled = true;
    private bool _lastDarkTheme;
    private bool _lastFullBlur;
    private double _lastTintOpacity = 0.26;
    private string _lastRegionSig = string.Empty;

    public DockBackdropWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: true, clickThrough: true);
            DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: false, Colors.White, 0.36, enableBackdrop: true);
        };
    }

    public void SyncOverlapBounds(
        int leftPx,
        int topPx,
        int widthPx,
        int heightPx,
        double cornerRadiusDip,
        bool enableBlur,
        double tintOpacity,
        bool isDarkTheme,
        bool hideBackdrop,
        IntPtr dockHwnd,
        IReadOnlyList<RECT> localOverlapsPx,
        bool forceFullBlur)
    {
        if (_hwnd == IntPtr.Zero || widthPx <= 4 || heightPx <= 4)
            return;

        bool shouldShow = !hideBackdrop && enableBlur && (forceFullBlur || localOverlapsPx.Count > 0);
        if (!shouldShow)
        {
            if (_isCurrentlyShown)
            {
                NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
                _isCurrentlyShown = false;
                _lastRegionSig = string.Empty;
            }
            return;
        }

        if (_lastBlurEnabled != enableBlur ||
            _lastDarkTheme != isDarkTheme ||
            _lastFullBlur != forceFullBlur ||
            Math.Abs(_lastTintOpacity - tintOpacity) > 0.01)
        {
            _lastBlurEnabled = enableBlur;
            _lastDarkTheme = isDarkTheme;
            _lastFullBlur = forceFullBlur;
            _lastTintOpacity = tintOpacity;

            Color tint = isDarkTheme ? Color.FromRgb(20, 24, 32) : Colors.White;
            double effectiveAlpha = forceFullBlur
                ? (isDarkTheme ? Math.Max(0.68, tintOpacity + 0.28) : Math.Max(0.54, tintOpacity + 0.24))
                : (isDarkTheme ? Math.Max(0.50, tintOpacity + 0.16) : Math.Max(0.36, tintOpacity + 0.12));

            DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: false, tint, effectiveAlpha, enableBlur, isDarkTheme);
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        int radiusPx = Math.Max(4, (int)Math.Round(cornerRadiusDip * dpi.DpiScaleX));

        string sig = forceFullBlur
            ? $"FULL:{widthPx}x{heightPx}:{radiusPx}"
            : $"{widthPx}x{heightPx}:{radiusPx}:" + string.Join("|", localOverlapsPx.Select(r => $"{r.Left},{r.Top},{r.Right},{r.Bottom}"));

        if (sig != _lastRegionSig)
        {
            _lastRegionSig = sig;
            if (forceFullBlur)
            {
                DwmGlassHelper.ApplyRoundedRegion(_hwnd, widthPx, heightPx, radiusPx);
            }
            else
            {
                if (!DwmGlassHelper.ApplyPartialBlurRegion(_hwnd, widthPx, heightPx, radiusPx, localOverlapsPx))
                {
                    if (_isCurrentlyShown)
                    {
                        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
                        _isCurrentlyShown = false;
                    }
                    return;
                }
            }
        }

        IntPtr insertAfter = dockHwnd != IntPtr.Zero ? dockHwnd : NativeMethods.HWND_TOPMOST;
        NativeMethods.SetWindowPos(
            _hwnd,
            insertAfter,
            leftPx,
            topPx,
            widthPx,
            heightPx,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSENDCHANGING);
        _isCurrentlyShown = true;
    }
}

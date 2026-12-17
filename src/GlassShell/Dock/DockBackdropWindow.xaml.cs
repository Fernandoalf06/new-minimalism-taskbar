using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public partial class DockBackdropWindow : Window
{
    private IntPtr _hwnd;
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
            DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: false, Colors.White, 0.24, enableBackdrop: true);
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
        };
    }

    public void EnsureCreated()
    {
        if (_hwnd != IntPtr.Zero) return;
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(_hwnd))
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
    }

    public void HideImmediate()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(_hwnd))
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
        _lastRegionSig = string.Empty;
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
        {
            HideImmediate();
            return;
        }

        bool shouldShow = !hideBackdrop && enableBlur && (forceFullBlur || localOverlapsPx.Count > 0);
        if (!shouldShow)
        {
            HideImmediate();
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
                ? (isDarkTheme ? Math.Clamp(tintOpacity + 0.22, 0.44, 0.58) : Math.Clamp(tintOpacity + 0.14, 0.26, 0.42))
                : (isDarkTheme ? Math.Clamp(tintOpacity + 0.14, 0.36, 0.52) : Math.Clamp(tintOpacity + 0.06, 0.20, 0.34));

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
            else if (!DwmGlassHelper.ApplyPartialBlurRegion(_hwnd, widthPx, heightPx, radiusPx, localOverlapsPx))
            {
                HideImmediate();
                return;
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
    }
}

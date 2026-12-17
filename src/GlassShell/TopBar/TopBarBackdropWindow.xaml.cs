using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public partial class TopBarBackdropWindow : Window
{
    private IntPtr _hwnd;
    private bool _isCurrentlyShown;
    private bool _lastBlurEnabled = true;
    private bool _lastDarkTheme;
    private bool _lastFullBlur;
    private double _lastTintOpacity = 0.28;
    private string _lastRegionSig = string.Empty;

    public TopBarBackdropWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            DwmGlassHelper.ApplyToolWindowExStyle(_hwnd, noActivate: true, clickThrough: true);
            DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: false, Colors.White, 0.36, enableBackdrop: true);
        };
    }

    public void SyncOverlap(
        int leftPx,
        int topPx,
        int widthPx,
        int heightPx,
        bool enableBlur,
        double tintOpacity,
        bool isDarkTheme,
        bool hideBackdrop,
        IntPtr topBarHwnd,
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
                ? (isDarkTheme ? Math.Max(0.68, tintOpacity + 0.26) : Math.Max(0.55, tintOpacity + 0.24))
                : (isDarkTheme ? Math.Max(0.50, tintOpacity + 0.14) : Math.Max(0.36, tintOpacity + 0.10));

            DwmGlassHelper.ApplyLiveAcrylic(this, roundedCorners: false, tint, effectiveAlpha, enableBlur, isDarkTheme);
        }

        string sig = forceFullBlur
            ? $"FULL:{widthPx}x{heightPx}"
            : $"{widthPx}x{heightPx}:" + string.Join("|", localOverlapsPx.Select(r => $"{r.Left},{r.Top},{r.Right},{r.Bottom}"));

        if (sig != _lastRegionSig)
        {
            _lastRegionSig = sig;
            if (forceFullBlur)
            {
                DwmGlassHelper.ClearRegion(_hwnd);
            }
            else
            {
                if (!DwmGlassHelper.ApplyPartialBlurRegion(_hwnd, widthPx, heightPx, 0, localOverlapsPx))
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

        IntPtr insertAfter = topBarHwnd != IntPtr.Zero ? topBarHwnd : NativeMethods.HWND_TOPMOST;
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

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassShell.Win32Interop;

public static class DwmGlassHelper
{
    public static void ApplyLightAcrylic(Window window, bool roundedCorners, double tintOpacity = 0.28, bool enableBackdrop = true)
    {
        ApplyLiveAcrylic(window, roundedCorners, Colors.White, tintOpacity, enableBackdrop, isDarkTheme: false);
    }

    public static void ApplyLiveAcrylic(
        Window window,
        bool roundedCorners,
        Color tintColor,
        double tintOpacity = 0.28,
        bool enableBackdrop = true,
        bool isDarkTheme = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Extend frame across entire client area so DWM/Accent renders behind WPF
        var margins = new MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1
        };
        NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // Explicitly disable DWMWA_SYSTEMBACKDROP_TYPE so Windows 11 does NOT turn
        // WS_EX_NOACTIVATE / unfocused windows into solid opaque white!
        int backdropNone = NativeMethods.DWMSBT_NONE;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropNone, sizeof(int));

        int darkMode = isDarkTheme ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

        int cornerPref = roundedCorners ? NativeMethods.DWMWCP_ROUND : NativeMethods.DWMWCP_DONOTROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        uint noBorder = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));

        if (!enableBackdrop)
        {
            ApplyCompositionAccent(hwnd, NativeMethods.ACCENT_DISABLED, tintColor, 0);
            return;
        }

        // Live real-time blur via SetWindowCompositionAttribute (always stays translucent even when unfocused)
        byte alpha = (byte)Math.Clamp((int)Math.Round(tintOpacity * 255), 0x22, 0xB8);
        int hr = ApplyCompositionAccent(hwnd, NativeMethods.ACCENT_ENABLE_ACRYLICBLURBEHIND, tintColor, alpha);
        if (hr == 0)
        {
            // Fallback to classic blurbehind if acrylic policy fails on some GPU drivers
            ApplyCompositionAccent(hwnd, NativeMethods.ACCENT_ENABLE_BLURBEHIND, tintColor, alpha);
        }
    }

    private static int ApplyCompositionAccent(IntPtr hwnd, int accentState, Color tintColor, byte alpha)
    {
        // GradientColor format is ABGR
        uint gradientColor = ((uint)alpha << 24) |
                             ((uint)tintColor.B << 16) |
                             ((uint)tintColor.G << 8) |
                             tintColor.R;

        var accent = new ACCENT_POLICY
        {
            AccentState = accentState,
            AccentFlags = accentState == NativeMethods.ACCENT_DISABLED ? 0 : 2,
            GradientColor = gradientColor,
            AnimationId = 0
        };

        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = NativeMethods.WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            return NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static void ApplyToolWindowExStyle(IntPtr hwnd, bool noActivate, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;

        if (noActivate)
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;

        if (clickThrough)
            exStyle |= NativeMethods.WS_EX_TRANSPARENT;

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static void ApplyRoundedRegion(IntPtr hwnd, int widthPx, int heightPx, int radiusPx)
    {
        if (hwnd == IntPtr.Zero || widthPx <= 2 || heightPx <= 2) return;

        int diameter = Math.Max(2, radiusPx * 2);
        IntPtr hRgn = NativeMethods.CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, diameter, diameter);
        if (hRgn != IntPtr.Zero)
        {
            int result = NativeMethods.SetWindowRgn(hwnd, hRgn, true);
            if (result == 0)
            {
                NativeMethods.DeleteObject(hRgn);
            }
        }
    }

    public static bool ApplyPartialBlurRegion(
        IntPtr hwnd,
        int widthPx,
        int heightPx,
        int radiusPx,
        IReadOnlyList<RECT> localOverlapRectsPx)
    {
        if (hwnd == IntPtr.Zero || widthPx <= 2 || heightPx <= 2 || localOverlapRectsPx.Count == 0)
            return false;

        IntPtr baseRgn = radiusPx > 0
            ? NativeMethods.CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, Math.Max(2, radiusPx * 2), Math.Max(2, radiusPx * 2))
            : NativeMethods.CreateRectRgn(0, 0, widthPx, heightPx);

        if (baseRgn == IntPtr.Zero) return false;

        IntPtr unionRgn = IntPtr.Zero;
        IntPtr finalRgn = IntPtr.Zero;

        try
        {
            unionRgn = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            if (unionRgn == IntPtr.Zero) return false;

            foreach (var r in localOverlapRectsPx)
            {
                if (r.Right <= r.Left || r.Bottom <= r.Top) continue;
                IntPtr rectRgn = NativeMethods.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
                if (rectRgn != IntPtr.Zero)
                {
                    NativeMethods.CombineRgn(unionRgn, unionRgn, rectRgn, NativeMethods.RGN_OR);
                    NativeMethods.DeleteObject(rectRgn);
                }
            }

            finalRgn = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            if (finalRgn == IntPtr.Zero) return false;

            int combineRes = NativeMethods.CombineRgn(finalRgn, baseRgn, unionRgn, NativeMethods.RGN_AND);
            if (combineRes == 0 || combineRes == NativeMethods.NULLREGION)
                return false;

            int setRes = NativeMethods.SetWindowRgn(hwnd, finalRgn, true);
            if (setRes != 0)
            {
                finalRgn = IntPtr.Zero; // Ownership transferred to Windows
                return true;
            }
            return false;
        }
        finally
        {
            if (baseRgn != IntPtr.Zero) NativeMethods.DeleteObject(baseRgn);
            if (unionRgn != IntPtr.Zero) NativeMethods.DeleteObject(unionRgn);
            if (finalRgn != IntPtr.Zero) NativeMethods.DeleteObject(finalRgn);
        }
    }

    public static void ClearRegion(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowRgn(hwnd, IntPtr.Zero, true);
        }
    }
}

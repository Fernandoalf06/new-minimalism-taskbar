using System.Windows;
using System.Windows.Media;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public static class ThemeManager
{
    public static bool IsDarkTheme { get; private set; }
    public static event Action<bool>? ThemeChanged;

    public static void ApplyTheme(bool isDark)
    {
        IsDarkTheme = isDark;
        var res = Application.Current?.Resources;
        if (res != null)
        {
            if (isDark)
            {
                SetBrush(res, "ThemeSurfaceBrush", Color.FromArgb(184, 24, 29, 38));
                SetBrush(res, "ThemeCardBrush", Color.FromArgb(108, 42, 50, 64));
                SetBrush(res, "ThemeSidebarBrush", Color.FromArgb(115, 18, 22, 30));
                SetBrush(res, "ThemeBorderBrush", Color.FromArgb(62, 255, 255, 255));
                SetBrush(res, "ThemePrimaryInk", Color.FromRgb(244, 247, 252));
                SetBrush(res, "ThemeSecondaryInk", Color.FromRgb(166, 177, 194));
                SetBrush(res, "ThemeHoverBrush", Color.FromArgb(34, 255, 255, 255));
                SetBrush(res, "ThemePressedBrush", Color.FromArgb(52, 255, 255, 255));
                SetBrush(res, "ThemeDividerBrush", Color.FromArgb(42, 255, 255, 255));
                SetBrush(res, "ThemeSliderTrackBrush", Color.FromArgb(62, 255, 255, 255));
                SetBrush(res, "ThemeToggleOffTrack", Color.FromRgb(71, 85, 105));
                SetBrush(res, "ThemeTooltipBrush", Color.FromArgb(238, 27, 32, 42));
            }
            else
            {
                SetBrush(res, "ThemeSurfaceBrush", Color.FromArgb(156, 242, 247, 255));
                SetBrush(res, "ThemeCardBrush", Color.FromArgb(148, 255, 255, 255));
                SetBrush(res, "ThemeSidebarBrush", Color.FromArgb(100, 255, 255, 255));
                SetBrush(res, "ThemeBorderBrush", Color.FromArgb(148, 255, 255, 255));
                SetBrush(res, "ThemePrimaryInk", Color.FromRgb(24, 26, 32));
                SetBrush(res, "ThemeSecondaryInk", Color.FromRgb(85, 90, 102));
                SetBrush(res, "ThemeHoverBrush", Color.FromArgb(24, 0, 0, 0));
                SetBrush(res, "ThemePressedBrush", Color.FromArgb(38, 0, 0, 0));
                SetBrush(res, "ThemeDividerBrush", Color.FromArgb(30, 0, 0, 0));
                SetBrush(res, "ThemeSliderTrackBrush", Color.FromArgb(38, 0, 0, 0));
                SetBrush(res, "ThemeToggleOffTrack", Color.FromRgb(203, 213, 225));
                SetBrush(res, "ThemeTooltipBrush", Color.FromArgb(238, 250, 252, 255));
            }
        }

        ThemeChanged?.Invoke(isDark);
    }

    public static void ApplyPopupGlass(Window window, bool roundedCorners = true, double lightOpacity = 0.46, double darkOpacity = 0.62)
    {
        Color tint = IsDarkTheme ? Color.FromRgb(22, 26, 34) : Colors.White;
        double opacity = IsDarkTheme ? darkOpacity : lightOpacity;
        DwmGlassHelper.ApplyLiveAcrylic(
            window,
            roundedCorners: roundedCorners,
            tintColor: tint,
            tintOpacity: opacity,
            enableBackdrop: true,
            isDarkTheme: IsDarkTheme);
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}

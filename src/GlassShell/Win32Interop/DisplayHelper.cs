using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Animation;

namespace GlassShell.Win32Interop;

public static class DisplayHelper
{
    private static bool _metadataApplied;
    private static int _cachedHz;

    public static int GetNativeRefreshRateHz()
    {
        if (_cachedHz > 0) return _cachedHz;

        try
        {
            var dm = new DEVMODE
            {
                dmSize = (ushort)Marshal.SizeOf<DEVMODE>()
            };
            if (NativeMethods.EnumDisplaySettings(null, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm) &&
                dm.dmDisplayFrequency >= 30 &&
                dm.dmDisplayFrequency <= 360)
            {
                _cachedHz = (int)dm.dmDisplayFrequency;
                return _cachedHz;
            }
        }
        catch { }

        _cachedHz = 60;
        return _cachedHz;
    }

    public static void ApplyNativeFrameRateMetadata()
    {
        if (_metadataApplied) return;
        _metadataApplied = true;

        int hz = GetNativeRefreshRateHz();
        try
        {
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(Timeline),
                new FrameworkPropertyMetadata { DefaultValue = hz });
        }
        catch
        {
            // Already overridden in this AppDomain
        }
    }
}

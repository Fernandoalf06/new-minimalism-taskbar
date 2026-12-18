using GlassShell.Win32Interop;

namespace GlassShell.Dock;

public sealed class DockBackdropWindow : IDisposable
{
    private readonly CompositionBackdropHost _host;

    public bool IsVisible => _host.IsVisible;
    public bool IsCompositionReady => _host.IsReady;

    public DockBackdropWindow()
    {
        _host = new CompositionBackdropHost(useRoundedClip: true);
    }

    public void EnsureCreated()
    {
        // Composition host is initialized eagerly in constructor and stays hidden until SyncOverlapBounds
    }

    public void HideImmediate() => _host.HideImmediate();

    public void SyncOverlapBounds(
        int leftPx,
        int topPx,
        int widthPx,
        int heightPx,
        double cornerRadiusDip,
        double dpiScaleX,
        bool enableBlur,
        double blurStrength,
        bool hideBackdrop,
        IntPtr dockHwnd,
        IReadOnlyList<RECT> localOverlapsPx,
        bool forceFullBlur)
    {
        int radiusPx = Math.Max(2, (int)Math.Round(cornerRadiusDip * dpiScaleX));
        _host.SyncBounds(
            leftPx,
            topPx,
            widthPx,
            heightPx,
            radiusPx,
            enableBlur,
            blurStrength,
            hideBackdrop,
            dockHwnd,
            localOverlapsPx,
            forceFullBlur);
    }

    public void Close() => Dispose();

    public void Dispose() => _host.Dispose();
}

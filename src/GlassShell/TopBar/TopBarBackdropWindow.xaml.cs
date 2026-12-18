using GlassShell.Win32Interop;

namespace GlassShell.TopBar;

public sealed class TopBarBackdropWindow : IDisposable
{
    private readonly CompositionBackdropHost _host;

    public bool IsVisible => _host.IsVisible;
    public bool IsCompositionReady => _host.IsReady;

    public TopBarBackdropWindow()
    {
        _host = new CompositionBackdropHost(useRoundedClip: false);
    }

    public void EnsureCreated()
    {
        // Composition host is initialized eagerly in constructor and stays hidden until SyncOverlap
    }

    public void HideImmediate() => _host.HideImmediate();

    public void SyncOverlap(
        int leftPx,
        int topPx,
        int widthPx,
        int heightPx,
        bool enableBlur,
        double blurStrength,
        bool hideBackdrop,
        IntPtr topBarHwnd,
        IReadOnlyList<RECT> localOverlapsPx,
        bool forceFullBlur)
    {
        _host.SyncBounds(
            leftPx,
            topPx,
            widthPx,
            heightPx,
            cornerRadiusPx: 0,
            enableBlur,
            blurStrength,
            hideBackdrop,
            topBarHwnd,
            localOverlapsPx,
            forceFullBlur);
    }

    public void Close() => Dispose();

    public void Dispose() => _host.Dispose();
}

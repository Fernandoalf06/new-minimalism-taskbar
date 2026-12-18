using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GlassShell.Win32Interop;

/// <summary>
/// Native Windows 11 GPU blur host built directly on Windows.UI.Composition + HostBackdropBrush
/// + Direct2D GaussianBlur without any third-party NuGet dependencies.
/// Supports smooth rounded-rectangle geometric clipping and per-rect partial overlap blur.
/// </summary>
public sealed unsafe class CompositionBackdropHost : IDisposable
{
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    private readonly IntPtr _hwnd;
    private IntPtr _target;
    private IntPtr _rootContainer;
    private IntPtr _rootChildren;
    private IntPtr _roundedGeom;
    private IntPtr _geomClip;
    private IntPtr _effectBrush;

    private bool _disposed;
    private bool _isVisible;
    private float _lastBlurSigma = -1f;
    private int _lastGeomW = -1;
    private int _lastGeomH = -1;
    private int _lastGeomR = -1;
    private string _lastVisualSig = string.Empty;

    public bool IsReady { get; }
    public bool IsVisible => IsReady && !_disposed && _isVisible;
    public int LastInitHResult => CompositionContext.LastInitHResult;
    public string LastInitError => CompositionContext.LastInitError;

    public CompositionBackdropHost(bool useRoundedClip)
    {
        if (!CompositionContext.EnsureInitialized())
            return;

        _hwnd = CompositionContext.CreateHostHwnd();
        if (_hwnd == IntPtr.Zero)
            return;

        int disabled = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));
        int cornerNone = NativeMethods.DWMWCP_DONOTROUND;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerNone, sizeof(int));
        uint borderNone = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

        if (!CompositionContext.TryCreateDesktopTarget(_hwnd, out _target))
            return;

        if (!CompositionContext.TryCreateContainerVisual(out _rootContainer))
            return;

        // Soft border mode gives anti-aliased edges on rounded geometric clips
        CompositionContext.SetVisualBorderMode(_rootContainer, 1);

        if (!CompositionContext.TrySetTargetRoot(_target, _rootContainer))
            return;

        if (!CompositionContext.TryGetContainerChildren(_rootContainer, out _rootChildren))
            return;

        if (useRoundedClip)
        {
            if (CompositionContext.TryCreateRoundedClip(out _roundedGeom, out _geomClip))
            {
                CompositionContext.SetVisualClip(_rootContainer, _geomClip);
            }
        }

        IsReady = true;
    }

    public void HideImmediate()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;

        if (_isVisible || NativeMethods.IsWindowVisible(_hwnd))
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);

        _isVisible = false;
        _lastVisualSig = string.Empty;
    }

    public void SyncBounds(
        int leftPx,
        int topPx,
        int widthPx,
        int heightPx,
        int cornerRadiusPx,
        bool enableBlur,
        double blurStrength,
        bool hideBackdrop,
        IntPtr ownerBelowHwnd,
        IReadOnlyList<RECT> localOverlapsPx,
        bool forceFullBlur)
    {
        if (_disposed || !IsReady || _hwnd == IntPtr.Zero || widthPx <= 4 || heightPx <= 4)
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

        double clampedStrength = Math.Clamp(blurStrength <= 0 ? 0.60 : blurStrength, 0.25, 1.00);
        float blurSigma = (float)(8.0 + ((clampedStrength - 0.25) / 0.75) * 30.0);

        if (_effectBrush == IntPtr.Zero || Math.Abs(blurSigma - _lastBlurSigma) > 0.25f)
        {
            IntPtr newBrush = CompositionContext.CreateGaussianBlurBrush(blurSigma);
            if (newBrush == IntPtr.Zero)
            {
                HideImmediate();
                return;
            }

            if (_effectBrush != IntPtr.Zero)
                CompositionContext.ReleaseCom(_effectBrush);

            _effectBrush = newBrush;
            _lastBlurSigma = blurSigma;
            _lastVisualSig = string.Empty;
        }

        if (_roundedGeom != IntPtr.Zero)
        {
            int r = Math.Clamp(cornerRadiusPx, 0, Math.Min(widthPx, heightPx) / 2);
            if (widthPx != _lastGeomW || heightPx != _lastGeomH || r != _lastGeomR)
            {
                _lastGeomW = widthPx;
                _lastGeomH = heightPx;
                _lastGeomR = r;
                CompositionContext.UpdateRoundedGeometry(_roundedGeom, widthPx, heightPx, r);
            }
        }

        string sig = forceFullBlur
            ? $"FULL:{widthPx}x{heightPx}:{_lastBlurSigma:0.0}"
            : $"{widthPx}x{heightPx}:{_lastBlurSigma:0.0}:" +
              string.Join("|", localOverlapsPx.Select(r => $"{r.Left},{r.Top},{r.Right},{r.Bottom}"));

        if (sig != _lastVisualSig)
        {
            _lastVisualSig = sig;
            CompositionContext.ClearVisualChildren(_rootChildren);

            if (forceFullBlur)
            {
                CompositionContext.AddBlurSprite(_rootChildren, _effectBrush, 0, 0, widthPx, heightPx);
            }
            else
            {
                int count = 0;
                foreach (var r in localOverlapsPx)
                {
                    int x = Math.Max(0, r.Left);
                    int y = Math.Max(0, r.Top);
                    int right = Math.Min(widthPx, r.Right);
                    int bottom = Math.Min(heightPx, r.Bottom);
                    if (right <= x || bottom <= y) continue;

                    CompositionContext.AddBlurSprite(_rootChildren, _effectBrush, x, y, right - x, bottom - y);
                    count++;
                }

                if (count == 0)
                {
                    HideImmediate();
                    return;
                }
            }
        }

        IntPtr insertAfter = ownerBelowHwnd != IntPtr.Zero ? ownerBelowHwnd : NativeMethods.HWND_TOPMOST;
        NativeMethods.SetWindowPos(
            _hwnd,
            insertAfter,
            leftPx,
            topPx,
            widthPx,
            heightPx,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSENDCHANGING);
        _isVisible = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { HideImmediate(); } catch { }

        if (_rootChildren != IntPtr.Zero) CompositionContext.ClearVisualChildren(_rootChildren);
        CompositionContext.ReleaseCom(ref _effectBrush);
        CompositionContext.ReleaseCom(ref _geomClip);
        CompositionContext.ReleaseCom(ref _roundedGeom);
        CompositionContext.ReleaseCom(ref _rootChildren);
        CompositionContext.ReleaseCom(ref _rootContainer);
        CompositionContext.ReleaseCom(ref _target);

        if (_hwnd != IntPtr.Zero)
            DestroyWindow(_hwnd);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    // -----------------------------------------------------------------------
    // Internal Shared WinRT / COM Composition Context + Unmanaged BlurEffect
    // -----------------------------------------------------------------------
    private static class CompositionContext
    {
        private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IID_IInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        private static readonly Guid IID_ICompositor = new("B403CA50-7F8C-4E83-985F-CC45060036D8");
        private static readonly Guid IID_ICompositor3 = new("C9DD8EF0-6EB1-4E3C-A658-675D9C64D4AB");
        private static readonly Guid IID_ICompositor5 = new("48EA31AD-7FCD-4076-A79C-90CC4B852C9B");
        private static readonly Guid IID_ICompositor6 = new("7A38B2BD-CEC8-4EEB-830F-D8D07AEDEBC3");
        private static readonly Guid IID_ICompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
        private static readonly Guid IID_ICompositionTarget = new("A1BEA8BA-D726-4663-8129-6B5E7927FFA6");
        private static readonly Guid IID_IContainerVisual = new("02F6BC74-ED20-4773-AFE6-D49B4A93DB32");
        private static readonly Guid IID_IVisual = new("117E202D-A859-4C89-873B-C2AA566788E3");
        private static readonly Guid IID_ISpriteVisual = new("08E05581-1AD1-4F97-9757-402D76E4233B");
        private static readonly Guid IID_ICompositionRoundedRect = new("8770C822-1D50-4B8B-B013-7C9A0E46935F");
        private static readonly Guid IID_ICompositionEffectFactory = new("BE5624AF-BA7E-4510-9850-41C0B4FF74DF");
        private static readonly Guid IID_ICompositionEffectBrush = new("BF7F795E-83CC-44BF-A447-3E3C071789EC");
        private static readonly Guid IID_ICompositionEffectSourceParameterFactory = new("B3D9F276-ABA3-4724-ACF3-D0397464DB1C");
        private static readonly Guid IID_IPropertyValueStatics = new("629BDBC8-D932-4FF4-96B9-8D96C5C1E858");
        private static readonly Guid IID_IGraphicsEffect = new("CB51C0CE-8FE6-4636-B202-861FAA07D8F3");
        private static readonly Guid IID_IGraphicsEffectSource = new("2D8F9DDC-4339-4EB9-9216-F9DEB75658A2");
        private static readonly Guid IID_IGraphicsEffectD2D1Interop = new("2FC57384-A068-44D7-A331-30982FCF7177");
        private static readonly Guid CLSID_D2D1GaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");

        private static bool _attempted;
        private static bool _initialized;
        private static bool _windowClassRegistered;
        private static ushort _windowClassAtom;
        private static WndProcDelegate? _wndProcKeepAlive;

        private static IntPtr _dispatcherQueueController;
        private static IntPtr _compositor;
        private static IntPtr _compositor3;
        private static IntPtr _compositor5;
        private static IntPtr _compositor6;
        private static IntPtr _desktopInterop;
        private static IntPtr _propertyValueStatics;
        private static IntPtr _sourceParamFactory;
        private static IntPtr _hostBackdropBrush;
        private static IntPtr _backdropParamHString;

        private static IntPtr* _graphicsEffectVtbl;
        private static IntPtr* _d2dInteropVtbl;

        public static int LastInitHResult { get; private set; }
        public static string LastInitError { get; private set; } = string.Empty;

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRtVector2
        {
            public float X;
            public float Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRtVector3
        {
            public float X;
            public float Y;
            public float Z;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DispatcherQueueOptions
        {
            public int dwSize;
            public int threadType;
            public int apartmentType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBlurEffectObj
        {
            public IntPtr VtblPrimary;
            public IntPtr VtblInterop;
            public int RefCount;
            public float BlurAmount;
            public IntPtr SourceParam;
            public IntPtr NameHString;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static bool EnsureInitialized()
        {
            if (_attempted)
                return _initialized;

            _attempted = true;
            try
            {
                var opts = new DispatcherQueueOptions
                {
                    dwSize = sizeof(DispatcherQueueOptions),
                    threadType = 2,    // DQTYPE_THREAD_CURRENT
                    apartmentType = 0  // DQTAT_COM_NONE (WPF thread already initialized COM)
                };

                int hr = CreateDispatcherQueueController(opts, out _dispatcherQueueController);
                if (hr < 0 && hr != unchecked((int)0x800700B7)) // ignore already-created
                {
                    // Even if controller creation fails when one already exists, continue if compositor activates
                    LastInitHResult = hr;
                }

                hr = ActivateWinRt("Windows.UI.Composition.Compositor", out IntPtr compInspectable);
                if (hr < 0 || compInspectable == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"RoActivateInstance(Compositor) failed: 0x{hr:X8}";
                    return false;
                }

                hr = QueryCom(compInspectable, IID_ICompositor, out _compositor);
                hr |= QueryCom(compInspectable, IID_ICompositor3, out _compositor3);
                hr |= QueryCom(compInspectable, IID_ICompositor5, out _compositor5);
                hr |= QueryCom(compInspectable, IID_ICompositor6, out _compositor6);
                hr |= QueryCom(compInspectable, IID_ICompositorDesktopInterop, out _desktopInterop);
                ReleaseCom(compInspectable);

                if (hr < 0 || _compositor == IntPtr.Zero || _compositor3 == IntPtr.Zero ||
                    _compositor5 == IntPtr.Zero || _compositor6 == IntPtr.Zero || _desktopInterop == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"Compositor QueryInterface failed: 0x{hr:X8}";
                    return false;
                }

                hr = GetActivationFactory("Windows.Foundation.PropertyValue", IID_IPropertyValueStatics, out _propertyValueStatics);
                if (hr < 0 || _propertyValueStatics == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"GetActivationFactory(PropertyValue) failed: 0x{hr:X8}";
                    return false;
                }

                hr = GetActivationFactory("Windows.UI.Composition.CompositionEffectSourceParameter", IID_ICompositionEffectSourceParameterFactory, out _sourceParamFactory);
                if (hr < 0 || _sourceParamFactory == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"GetActivationFactory(CompositionEffectSourceParameter) failed: 0x{hr:X8}";
                    return false;
                }

                // ICompositor3::CreateHostBackdropBrush (slot 6)
                var createHostBackdrop = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_compositor3, 6);
                fixed (IntPtr* pBrush = &_hostBackdropBrush)
                {
                    hr = createHostBackdrop(_compositor3, pBrush);
                }
                if (hr < 0 || _hostBackdropBrush == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"CreateHostBackdropBrush failed: 0x{hr:X8}";
                    return false;
                }

                _backdropParamHString = CreateHString("backdrop");
                InitBlurEffectVtables();

                _initialized = true;
                LastInitHResult = 0;
                LastInitError = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                LastInitError = ex.Message;
                return false;
            }
        }

        public static IntPtr CreateHostHwnd()
        {
            if (!_windowClassRegistered)
            {
                _wndProcKeepAlive = DefaultWndProc;
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcKeepAlive),
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = "GlassShellCompositionBlurHost"
                };
                _windowClassAtom = RegisterClassExW(ref wc);
                _windowClassRegistered = _windowClassAtom != 0;
                if (!_windowClassRegistered)
                    return IntPtr.Zero;
            }

            uint exStyle = WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOPMOST;
            return CreateWindowExW(
                exStyle,
                "GlassShellCompositionBlurHost",
                "GlassShellBlurHost",
                WS_POPUP,
                -32000, -32000, 1, 1,
                IntPtr.Zero,
                IntPtr.Zero,
                GetModuleHandleW(null),
                IntPtr.Zero);
        }

        public static bool TryCreateDesktopTarget(IntPtr hwnd, out IntPtr target)
        {
            target = IntPtr.Zero;
            // ICompositorDesktopInterop::CreateDesktopWindowTarget (slot 3)
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Vtbl(_desktopInterop, 3);
            fixed (IntPtr* pOut = &target)
            {
                int hr = fn(_desktopInterop, hwnd, 0, pOut);
                if (hr < 0 || target == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"CreateDesktopWindowTarget failed: 0x{hr:X8}";
                    return false;
                }
            }
            return true;
        }

        public static bool TryCreateContainerVisual(out IntPtr containerVisual)
        {
            containerVisual = IntPtr.Zero;
            // ICompositor::CreateContainerVisual (slot 9)
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_compositor, 9);
            fixed (IntPtr* pOut = &containerVisual)
            {
                int hr = fn(_compositor, pOut);
                return hr >= 0 && containerVisual != IntPtr.Zero;
            }
        }

        public static bool TrySetTargetRoot(IntPtr desktopTarget, IntPtr visual)
        {
            if (QueryCom(desktopTarget, IID_ICompositionTarget, out IntPtr compTarget) < 0)
                return false;

            try
            {
                // ICompositionTarget::put_Root (slot 7)
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(compTarget, 7);
                int hr = fn(compTarget, visual);
                return hr >= 0;
            }
            finally
            {
                ReleaseCom(compTarget);
            }
        }

        public static bool TryGetContainerChildren(IntPtr containerVisual, out IntPtr children)
        {
            children = IntPtr.Zero;
            if (QueryCom(containerVisual, IID_IContainerVisual, out IntPtr cv) < 0)
                return false;

            try
            {
                // IContainerVisual::get_Children (slot 6)
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(cv, 6);
                fixed (IntPtr* pOut = &children)
                {
                    int hr = fn(cv, pOut);
                    return hr >= 0 && children != IntPtr.Zero;
                }
            }
            finally
            {
                ReleaseCom(cv);
            }
        }

        public static bool TryCreateRoundedClip(out IntPtr roundedGeom, out IntPtr geomClip)
        {
            roundedGeom = IntPtr.Zero;
            geomClip = IntPtr.Zero;

            // ICompositor5::CreateRoundedRectangleGeometry (slot 20)
            var createGeom = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_compositor5, 20);
            fixed (IntPtr* pGeom = &roundedGeom)
            {
                int hr = createGeom(_compositor5, pGeom);
                if (hr < 0 || roundedGeom == IntPtr.Zero)
                    return false;
            }

            // ICompositor6::CreateGeometricClipWithGeometry (slot 7)
            var createClip = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(_compositor6, 7);
            fixed (IntPtr* pClip = &geomClip)
            {
                int hr = createClip(_compositor6, roundedGeom, pClip);
                if (hr < 0 || geomClip == IntPtr.Zero)
                {
                    ReleaseCom(ref roundedGeom);
                    return false;
                }
            }

            return true;
        }

        public static void UpdateRoundedGeometry(IntPtr roundedGeom, float width, float height, float radius)
        {
            if (QueryCom(roundedGeom, IID_ICompositionRoundedRect, out IntPtr rr) < 0)
                return;

            try
            {
                // ICompositionRoundedRectangleGeometry::put_CornerRadius (slot 7), put_Offset (slot 9), put_Size (slot 11)
                var putCorner = (delegate* unmanaged[Stdcall]<IntPtr, WinRtVector2, int>)Vtbl(rr, 7);
                var putOffset = (delegate* unmanaged[Stdcall]<IntPtr, WinRtVector2, int>)Vtbl(rr, 9);
                var putSize = (delegate* unmanaged[Stdcall]<IntPtr, WinRtVector2, int>)Vtbl(rr, 11);

                putOffset(rr, new WinRtVector2 { X = 0f, Y = 0f });
                putSize(rr, new WinRtVector2 { X = width, Y = height });
                putCorner(rr, new WinRtVector2 { X = radius, Y = radius });
            }
            finally
            {
                ReleaseCom(rr);
            }
        }

        public static void SetVisualBorderMode(IntPtr visual, int borderMode)
        {
            if (QueryCom(visual, IID_IVisual, out IntPtr v) < 0)
                return;

            try
            {
                // IVisual::put_BorderMode (slot 11)
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtbl(v, 11);
                fn(v, borderMode);
            }
            finally
            {
                ReleaseCom(v);
            }
        }

        public static void SetVisualClip(IntPtr visual, IntPtr clip)
        {
            if (QueryCom(visual, IID_IVisual, out IntPtr v) < 0)
                return;

            try
            {
                // IVisual::put_Clip (slot 15)
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(v, 15);
                fn(v, clip);
            }
            finally
            {
                ReleaseCom(v);
            }
        }

        public static IntPtr CreateGaussianBlurBrush(float blurSigma)
        {
            // Create CompositionEffectSourceParameter("backdrop")
            IntPtr sourceParam = IntPtr.Zero;
            var createParam = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(_sourceParamFactory, 6);
            int hr = createParam(_sourceParamFactory, _backdropParamHString, &sourceParam);
            if (hr < 0 || sourceParam == IntPtr.Zero)
            {
                LastInitHResult = hr;
                LastInitError = $"Create SourceParameter failed: 0x{hr:X8}";
                return IntPtr.Zero;
            }

            if (QueryCom(sourceParam, IID_IGraphicsEffectSource, out IntPtr sourceAsEffectSrc) < 0)
            {
                ReleaseCom(sourceParam);
                return IntPtr.Zero;
            }
            ReleaseCom(sourceParam);

            IntPtr nativeEffect = CreateNativeBlurEffectObject(blurSigma, sourceAsEffectSrc);
            ReleaseCom(sourceAsEffectSrc);
            if (nativeEffect == IntPtr.Zero)
                return IntPtr.Zero;

            IntPtr effectFactory = IntPtr.Zero;
            try
            {
                // ICompositor::CreateEffectFactory (slot 11)
                var createFactory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(_compositor, 11);
                hr = createFactory(_compositor, nativeEffect, &effectFactory);
                if (hr < 0 || effectFactory == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"CreateEffectFactory failed: 0x{hr:X8}";
                    return IntPtr.Zero;
                }

                // ICompositionEffectFactory::CreateBrush (slot 6)
                IntPtr effectBrush = IntPtr.Zero;
                if (QueryCom(effectFactory, IID_ICompositionEffectFactory, out IntPtr factoryIface) < 0)
                    return IntPtr.Zero;

                try
                {
                    var createBrush = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(factoryIface, 6);
                    hr = createBrush(factoryIface, &effectBrush);
                }
                finally
                {
                    ReleaseCom(factoryIface);
                }

                if (hr < 0 || effectBrush == IntPtr.Zero)
                {
                    LastInitHResult = hr;
                    LastInitError = $"EffectFactory.CreateBrush failed: 0x{hr:X8}";
                    return IntPtr.Zero;
                }

                // ICompositionEffectBrush::SetSourceParameter (slot 7)
                if (QueryCom(effectBrush, IID_ICompositionEffectBrush, out IntPtr brushIface) < 0)
                {
                    ReleaseCom(effectBrush);
                    return IntPtr.Zero;
                }

                try
                {
                    var setSource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)Vtbl(brushIface, 7);
                    hr = setSource(brushIface, _backdropParamHString, _hostBackdropBrush);
                    if (hr < 0)
                    {
                        LastInitHResult = hr;
                        LastInitError = $"SetSourceParameter failed: 0x{hr:X8}";
                        ReleaseCom(effectBrush);
                        return IntPtr.Zero;
                    }
                }
                finally
                {
                    ReleaseCom(brushIface);
                }

                return effectBrush;
            }
            finally
            {
                ReleaseCom(effectFactory);
                ReleaseCom(nativeEffect);
            }
        }

        public static void ClearVisualChildren(IntPtr children)
        {
            if (children == IntPtr.Zero) return;
            // IVisualCollection::RemoveAll (slot 12)
            var removeAll = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(children, 12);
            removeAll(children);
        }

        public static void AddBlurSprite(IntPtr children, IntPtr brush, float x, float y, float w, float h)
        {
            IntPtr sprite = IntPtr.Zero;
            // ICompositor::CreateSpriteVisual (slot 22)
            var createSprite = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_compositor, 22);
            int hr = createSprite(_compositor, &sprite);
            if (hr < 0 || sprite == IntPtr.Zero)
                return;

            try
            {
                if (QueryCom(sprite, IID_ISpriteVisual, out IntPtr spriteIface) >= 0)
                {
                    // ISpriteVisual::put_Brush (slot 7)
                    var putBrush = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(spriteIface, 7);
                    putBrush(spriteIface, brush);
                    ReleaseCom(spriteIface);
                }

                if (QueryCom(sprite, IID_IVisual, out IntPtr visualIface) >= 0)
                {
                    // IVisual::put_Offset (slot 21), IVisual::put_Size (slot 36)
                    var putOffset = (delegate* unmanaged[Stdcall]<IntPtr, WinRtVector3, int>)Vtbl(visualIface, 21);
                    var putSize = (delegate* unmanaged[Stdcall]<IntPtr, WinRtVector2, int>)Vtbl(visualIface, 36);
                    putOffset(visualIface, new WinRtVector3 { X = x, Y = y, Z = 0f });
                    putSize(visualIface, new WinRtVector2 { X = w, Y = h });
                    ReleaseCom(visualIface);
                }

                // IVisualCollection::InsertAtTop (slot 9)
                var insertAtTop = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(children, 9);
                insertAtTop(children, sprite);
            }
            finally
            {
                ReleaseCom(sprite);
            }
        }

        // -------------------------------------------------------------------
        // Unmanaged COM Implementation for IGraphicsEffect + IGraphicsEffectD2D1Interop
        // -------------------------------------------------------------------
        private static void InitBlurEffectVtables()
        {
            if (_graphicsEffectVtbl != null) return;

            _graphicsEffectVtbl = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(CompositionContext), 8 * sizeof(IntPtr));
            _graphicsEffectVtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&Primary_QueryInterface;
            _graphicsEffectVtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Primary_AddRef;
            _graphicsEffectVtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Primary_Release;
            _graphicsEffectVtbl[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)&Primary_GetIids;
            _graphicsEffectVtbl[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&Primary_GetRuntimeClassName;
            _graphicsEffectVtbl[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&Primary_GetTrustLevel;
            _graphicsEffectVtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&Primary_GetName;
            _graphicsEffectVtbl[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&Primary_PutName;

            _d2dInteropVtbl = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(CompositionContext), 9 * sizeof(IntPtr));
            _d2dInteropVtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&Interop_QueryInterface;
            _d2dInteropVtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Interop_AddRef;
            _d2dInteropVtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Interop_Release;
            _d2dInteropVtbl[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)&Interop_GetEffectId;
            _d2dInteropVtbl[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, char*, uint*, int*, int>)&Interop_GetNamedPropertyMapping;
            _d2dInteropVtbl[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&Interop_GetPropertyCount;
            _d2dInteropVtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&Interop_GetProperty;
            _d2dInteropVtbl[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&Interop_GetSource;
            _d2dInteropVtbl[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&Interop_GetSourceCount;
        }

        private static IntPtr CreateNativeBlurEffectObject(float blurAmount, IntPtr sourceParam)
        {
            var obj = (NativeBlurEffectObj*)NativeMemory.AllocZeroed((nuint)sizeof(NativeBlurEffectObj));
            obj->VtblPrimary = (IntPtr)_graphicsEffectVtbl;
            obj->VtblInterop = (IntPtr)_d2dInteropVtbl;
            obj->RefCount = 1;
            obj->BlurAmount = blurAmount;
            AddRefCom(sourceParam);
            obj->SourceParam = sourceParam;
            obj->NameHString = CreateHString("Blur");
            return (IntPtr)obj;
        }

        private static NativeBlurEffectObj* FromInteropPtr(IntPtr interopThis) =>
            (NativeBlurEffectObj*)((byte*)interopThis - Marshal.OffsetOf<NativeBlurEffectObj>(nameof(NativeBlurEffectObj.VtblInterop)));

        private static int QueryObjInterface(NativeBlurEffectObj* obj, Guid* riid, IntPtr* ppv)
        {
            if (ppv == null || riid == null) return unchecked((int)0x80004003); // E_POINTER
            *ppv = IntPtr.Zero;

            Guid id = *riid;
            if (id == IID_IUnknown || id == IID_IInspectable || id == IID_IGraphicsEffect || id == IID_IGraphicsEffectSource)
            {
                Interlocked.Increment(ref obj->RefCount);
                *ppv = (IntPtr)obj;
                return 0;
            }
            if (id == IID_IGraphicsEffectD2D1Interop)
            {
                Interlocked.Increment(ref obj->RefCount);
                *ppv = (IntPtr)(&obj->VtblInterop);
                return 0;
            }

            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        private static uint AddRefObj(NativeBlurEffectObj* obj) =>
            (uint)Interlocked.Increment(ref obj->RefCount);

        private static uint ReleaseObj(NativeBlurEffectObj* obj)
        {
            int count = Interlocked.Decrement(ref obj->RefCount);
            if (count == 0)
            {
                if (obj->SourceParam != IntPtr.Zero) ReleaseCom(obj->SourceParam);
                if (obj->NameHString != IntPtr.Zero) WindowsDeleteString(obj->NameHString);
                NativeMemory.Free(obj);
            }
            return (uint)Math.Max(0, count);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_QueryInterface(IntPtr thisPtr, Guid* riid, IntPtr* ppv) =>
            QueryObjInterface((NativeBlurEffectObj*)thisPtr, riid, ppv);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Primary_AddRef(IntPtr thisPtr) =>
            AddRefObj((NativeBlurEffectObj*)thisPtr);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Primary_Release(IntPtr thisPtr) =>
            ReleaseObj((NativeBlurEffectObj*)thisPtr);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_GetIids(IntPtr thisPtr, uint* iidCount, IntPtr* iids)
        {
            if (iidCount == null || iids == null) return unchecked((int)0x80004003);
            *iidCount = 0;
            *iids = IntPtr.Zero;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_GetRuntimeClassName(IntPtr thisPtr, IntPtr* className)
        {
            if (className == null) return unchecked((int)0x80004003);
            *className = CreateHString("GlassShell.Composition.GaussianBlurEffect");
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_GetTrustLevel(IntPtr thisPtr, int* trustLevel)
        {
            if (trustLevel == null) return unchecked((int)0x80004003);
            *trustLevel = 0; // BaseTrust
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_GetName(IntPtr thisPtr, IntPtr* name)
        {
            if (name == null) return unchecked((int)0x80004003);
            var obj = (NativeBlurEffectObj*)thisPtr;
            return WindowsDuplicateString(obj->NameHString, name);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Primary_PutName(IntPtr thisPtr, IntPtr name)
        {
            var obj = (NativeBlurEffectObj*)thisPtr;
            if (obj->NameHString != IntPtr.Zero)
                WindowsDeleteString(obj->NameHString);
            return WindowsDuplicateString(name, &obj->NameHString);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_QueryInterface(IntPtr thisPtr, Guid* riid, IntPtr* ppv) =>
            QueryObjInterface(FromInteropPtr(thisPtr), riid, ppv);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Interop_AddRef(IntPtr thisPtr) =>
            AddRefObj(FromInteropPtr(thisPtr));

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static uint Interop_Release(IntPtr thisPtr) =>
            ReleaseObj(FromInteropPtr(thisPtr));

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetEffectId(IntPtr thisPtr, Guid* id)
        {
            if (id == null) return unchecked((int)0x80004003);
            *id = CLSID_D2D1GaussianBlur;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetNamedPropertyMapping(IntPtr thisPtr, char* name, uint* index, int* mapping)
        {
            if (name == null || index == null || mapping == null)
                return unchecked((int)0x80004003);

            string? prop = Marshal.PtrToStringUni((IntPtr)name);
            if (string.Equals(prop, "BlurAmount", StringComparison.OrdinalIgnoreCase))
            {
                *index = 0;   // D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION
                *mapping = 1; // GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT
                return 0;
            }
            return unchecked((int)0x80070057); // E_INVALIDARG
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetPropertyCount(IntPtr thisPtr, uint* count)
        {
            if (count == null) return unchecked((int)0x80004003);
            *count = 3;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetProperty(IntPtr thisPtr, uint index, IntPtr* value)
        {
            if (value == null) return unchecked((int)0x80004003);
            *value = IntPtr.Zero;
            var obj = FromInteropPtr(thisPtr);

            switch (index)
            {
                case 0: // D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION (float)
                {
                    var fn = (delegate* unmanaged[Stdcall]<IntPtr, float, IntPtr*, int>)Vtbl(_propertyValueStatics, 14);
                    return fn(_propertyValueStatics, obj->BlurAmount, value);
                }
                case 1: // D2D1_GAUSSIANBLUR_PROP_OPTIMIZATION (1 = Balanced)
                {
                    var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(_propertyValueStatics, 11);
                    return fn(_propertyValueStatics, 1u, value);
                }
                case 2: // D2D1_GAUSSIANBLUR_PROP_BORDER_MODE (1 = Hard - avoids dark edge bleed)
                {
                    var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(_propertyValueStatics, 11);
                    return fn(_propertyValueStatics, 1u, value);
                }
                default:
                    return unchecked((int)0x80070057);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetSource(IntPtr thisPtr, uint index, IntPtr* source)
        {
            if (source == null) return unchecked((int)0x80004003);
            *source = IntPtr.Zero;
            if (index != 0) return unchecked((int)0x80070057);

            var obj = FromInteropPtr(thisPtr);
            if (obj->SourceParam == IntPtr.Zero)
                return unchecked((int)0x80004005);

            AddRefCom(obj->SourceParam);
            *source = obj->SourceParam;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static int Interop_GetSourceCount(IntPtr thisPtr, uint* count)
        {
            if (count == null) return unchecked((int)0x80004003);
            *count = 1;
            return 0;
        }

        // -------------------------------------------------------------------
        // Low-Level COM & WinRT P/Invoke Helpers
        // -------------------------------------------------------------------
        private static IntPtr DefaultWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) =>
            DefWindowProcW(hWnd, msg, wParam, lParam);

        private static IntPtr Vtbl(IntPtr comPtr, int slot)
        {
            IntPtr* vtbl = *(IntPtr**)comPtr;
            return vtbl[slot];
        }

        private static int QueryCom(IntPtr comPtr, Guid iid, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (comPtr == IntPtr.Zero) return unchecked((int)0x80004003);
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Vtbl(comPtr, 0);
            fixed (IntPtr* pOut = &result)
            {
                return qi(comPtr, &iid, pOut);
            }
        }

        private static void AddRefCom(IntPtr comPtr)
        {
            if (comPtr == IntPtr.Zero) return;
            var addRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(comPtr, 1);
            addRef(comPtr);
        }

        public static void ReleaseCom(IntPtr comPtr)
        {
            if (comPtr == IntPtr.Zero) return;
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(comPtr, 2);
            release(comPtr);
        }

        public static void ReleaseCom(ref IntPtr comPtr)
        {
            if (comPtr != IntPtr.Zero)
            {
                ReleaseCom(comPtr);
                comPtr = IntPtr.Zero;
            }
        }

        private static IntPtr CreateHString(string value)
        {
            IntPtr hstring;
            fixed (char* pChars = value)
            {
                WindowsCreateString(pChars, (uint)value.Length, &hstring);
            }
            return hstring;
        }

        private static int ActivateWinRt(string className, out IntPtr instance)
        {
            IntPtr hs = CreateHString(className);
            try
            {
                return RoActivateInstance(hs, out instance);
            }
            finally
            {
                if (hs != IntPtr.Zero) WindowsDeleteString(hs);
            }
        }

        private static int GetActivationFactory(string className, Guid iid, out IntPtr factory)
        {
            IntPtr hs = CreateHString(className);
            try
            {
                return RoGetActivationFactory(hs, ref iid, out factory);
            }
            finally
            {
                if (hs != IntPtr.Zero) WindowsDeleteString(hs);
            }
        }

        [DllImport("CoreMessaging.dll")]
        private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

        [DllImport("combase.dll")]
        private static extern int WindowsCreateString(char* sourceString, uint length, IntPtr* hstring);

        [DllImport("combase.dll")]
        private static extern int WindowsDuplicateString(IntPtr sourceString, IntPtr* newString);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern int RoActivateInstance(IntPtr activatableClassId, out IntPtr instance);

        [DllImport("combase.dll")]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}

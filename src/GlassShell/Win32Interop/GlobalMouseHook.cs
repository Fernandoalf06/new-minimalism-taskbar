using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GlassShell.Win32Interop;

public sealed class GlobalMouseHook : IDisposable
{
    private IntPtr _hookHandle;
    private NativeMethods.LowLevelMouseProc? _proc;
    private Func<POINT, bool>? _isInsidePopup;
    private Action? _onOutsideClick;
    private Dispatcher? _dispatcher;

    public void Start(Dispatcher dispatcher, Func<POINT, bool> isInsidePopup, Action onOutsideClick)
    {
        Stop();

        _dispatcher = dispatcher;
        _isInsidePopup = isInsidePopup;
        _onOutsideClick = onOutsideClick;
        _proc = HookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr modHandle = curModule != null ? NativeMethods.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;

        _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _proc, modHandle, 0);
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _proc = null;
        _isInsidePopup = null;
        _onOutsideClick = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isInsidePopup != null && _onOutsideClick != null)
        {
            int msg = wParam.ToInt32();
            if (msg == NativeMethods.WM_LBUTTONDOWN ||
                msg == NativeMethods.WM_RBUTTONDOWN ||
                msg == NativeMethods.WM_MBUTTONDOWN)
            {
                var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (!_isInsidePopup(hookStruct.pt))
                {
                    var callback = _onOutsideClick;
                    _dispatcher?.BeginInvoke(callback);
                }
            }
        }
        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();
}

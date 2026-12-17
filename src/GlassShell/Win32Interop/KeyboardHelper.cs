using System.Runtime.InteropServices;

namespace GlassShell.Win32Interop;

public static class KeyboardHelper
{
    public static void SendWinKey()
    {
        var inputs = new INPUT[]
        {
            CreateKeyInput(NativeMethods.VK_LWIN, keyUp: false),
            CreateKeyInput(NativeMethods.VK_LWIN, keyUp: true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendWinChord(ushort virtualKey)
    {
        var inputs = new INPUT[]
        {
            CreateKeyInput(NativeMethods.VK_LWIN, keyUp: false),
            CreateKeyInput(virtualKey, keyUp: false),
            CreateKeyInput(virtualKey, keyUp: true),
            CreateKeyInput(NativeMethods.VK_LWIN, keyUp: true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT CreateKeyInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new INPUTUNION
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0,
                time = 0,
                dwExtraInfo = IntPtr.Zero
            }
        }
    };
}

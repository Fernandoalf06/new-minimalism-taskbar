using System.Windows.Media;

namespace GlassShell.Models;

public sealed class RunningAppInfo
{
    public string Key { get; init; } = string.Empty;
    public uint ProcessId { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string AppUserModelId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string ActiveTitle { get; init; } = string.Empty;
    public string WindowClass { get; init; } = string.Empty;
    public List<IntPtr> WindowHandles { get; } = new();
    public IntPtr ActiveHandle { get; set; }
    public bool IsForeground { get; set; }
    public ImageSource? Icon { get; set; }
}

public sealed class ForegroundAppChangedEventArgs : EventArgs
{
    public string AppName { get; init; } = "Desktop";
    public string WindowTitle { get; init; } = string.Empty;
    public IntPtr WindowHandle { get; init; }
}

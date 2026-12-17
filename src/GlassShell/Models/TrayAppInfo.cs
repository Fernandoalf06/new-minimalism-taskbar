using System.Windows.Media;

namespace GlassShell.Models;

public sealed class TrayAppInfo
{
    public string ProcessName { get; init; } = string.Empty;
    public uint ProcessId { get; init; }
    public string ExecutablePath { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
    public bool IsBackgroundOnly { get; set; }
    public IntPtr WindowHandle { get; set; }
    public ImageSource? Icon { get; set; }
}

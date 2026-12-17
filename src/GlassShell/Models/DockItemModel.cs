using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace GlassShell.Models;

public enum DockItemKind
{
    StartButton,
    App,
    Divider,
    RecycleBin
}

public sealed class DockItemModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private bool _isPinned;
    private bool _isRunning;
    private bool _isFocused;
    private bool _isBackgroundOnly;
    private ImageSource? _icon;
    private long _recycleBinItemCount;
    private string _tooltipText = string.Empty;

    public DockItemKind Kind { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string FallbackTarget { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string IconPath { get; set; } = string.Empty;
    public List<string> ProcessNames { get; set; } = new();
    public string WindowClass { get; set; } = string.Empty;
    public List<IntPtr> RunningHandles { get; } = new();

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
                OnPropertyChanged(nameof(TooltipText));
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set => SetField(ref _isPinned, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set => SetField(ref _isRunning, value);
    }

    public bool IsFocused
    {
        get => _isFocused;
        set => SetField(ref _isFocused, value);
    }

    public bool IsBackgroundOnly
    {
        get => _isBackgroundOnly;
        set => SetField(ref _isBackgroundOnly, value);
    }

    public ImageSource? Icon
    {
        get => _icon;
        set => SetField(ref _icon, value);
    }

    public long RecycleBinItemCount
    {
        get => _recycleBinItemCount;
        set
        {
            if (SetField(ref _recycleBinItemCount, value))
                OnPropertyChanged(nameof(TooltipText));
        }
    }

    public string TooltipText
    {
        get => !string.IsNullOrEmpty(_tooltipText) ? _tooltipText : Name;
        set => SetField(ref _tooltipText, value);
    }

    // Transient animation state owned by DockWindow's 60fps loop
    public double CurrentScale { get; set; } = 1.0;
    public double TargetScale { get; set; } = 1.0;
    public double BounceOffsetY { get; set; } = 0.0;
    public double BounceElapsed { get; set; } = -1.0;

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

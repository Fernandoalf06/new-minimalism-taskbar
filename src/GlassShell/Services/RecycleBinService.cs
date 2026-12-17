using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public sealed class RecycleBinService : IDisposable
{
    private readonly DispatcherTimer _timer;

    public long ItemCount { get; private set; }
    public long TotalBytes { get; private set; }
    public bool IsEmpty => ItemCount <= 0;
    public ImageSource CurrentIcon { get; private set; }

    public event Action? Changed;

    public RecycleBinService()
    {
        CurrentIcon = ShellIconExtractor.GetRecycleBinIcon(isEmpty: true);
        Refresh();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    public void Refresh()
    {
        try
        {
            var info = new SHQUERYRBINFO
            {
                cbSize = Marshal.SizeOf<SHQUERYRBINFO>()
            };
            int hr = NativeMethods.SHQueryRecycleBin(null, ref info);
            long count = hr == 0 ? info.i64NumItems : 0;
            long bytes = hr == 0 ? info.i64Size : 0;

            bool emptyChanged = (count <= 0) != IsEmpty;
            bool countChanged = count != ItemCount;

            ItemCount = count;
            TotalBytes = bytes;

            if (emptyChanged || CurrentIcon == null)
            {
                CurrentIcon = ShellIconExtractor.GetRecycleBinIcon(IsEmpty);
            }

            if (emptyChanged || countChanged)
            {
                Changed?.Invoke();
            }
        }
        catch
        {
            // Keep last known state
        }
    }

    public void Open()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public void Empty(IntPtr ownerHwnd)
    {
        try
        {
            NativeMethods.SHEmptyRecycleBin(ownerHwnd, null, 0);
            Refresh();
        }
        catch { }
    }

    public bool SendToRecycleBin(IEnumerable<string> paths, IntPtr ownerHwnd)
    {
        var valid = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (valid.Count == 0) return false;

        try
        {
            // pFrom must be double-null-terminated
            string pFrom = string.Join('\0', valid) + "\0\0";
            var op = new SHFILEOPSTRUCT
            {
                hwnd = ownerHwnd,
                wFunc = NativeMethods.FO_DELETE,
                pFrom = pFrom,
                pTo = null,
                fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION
            };

            int res = NativeMethods.SHFileOperation(ref op);
            Refresh();
            return res == 0 && !op.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}

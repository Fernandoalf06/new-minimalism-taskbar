using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassShell.Win32Interop;

public sealed record ResolvedShortcutInfo(
    string TargetPath,
    string Arguments,
    string IconPath,
    string DisplayName);

public static class ShellIconExtractor
{
    private static readonly Guid IidIShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly Guid IidIImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearCache() => Cache.Clear();

    public static ImageSource GetAppIcon(string? iconPath, string? target, string? fallbackTarget, IntPtr hwnd, string appName)
    {
        string cacheKey = $"{iconPath}|{target}|{fallbackTarget}|{appName}";
        if (Cache.TryGetValue(cacheKey, out var cached))
            return cached;

        ImageSource? result = null;

        // 1. Explicit iconPath (e.g., Discord app.ico or custom icon)
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            string expanded = Environment.ExpandEnvironmentVariables(iconPath.Trim());
            if (File.Exists(expanded))
                result = ExtractBestFromPath(expanded);
        }

        // 2. Primary target (exe path, lnk, or shell:AppsFolder\...)
        if (result == null && !string.IsNullOrWhiteSpace(target))
        {
            string expanded = ResolveTargetPath(target);
            result = ExtractBestFromPath(expanded);
        }

        // 3. Fallback target
        if (result == null && !string.IsNullOrWhiteSpace(fallbackTarget))
        {
            string expanded = ResolveTargetPath(fallbackTarget);
            result = ExtractBestFromPath(expanded);
        }

        // 4. Running window handle icon
        if (result == null && hwnd != IntPtr.Zero)
        {
            result = ExtractFromWindowHandle(hwnd);
        }

        // 5. Crisp monogram fallback
        result ??= CreateMonogramIcon(appName);

        Cache.TryAdd(cacheKey, result);
        return result;
    }

    public static ImageSource GetRecycleBinIcon(bool isEmpty)
    {
        string key = isEmpty ? "__recycle_empty_hd__" : "__recycle_full_hd__";
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        ImageSource? result = null;
        uint siid = isEmpty ? NativeMethods.SIID_RECYCLER : NativeMethods.SIID_RECYCLERFULL;

        // Primary: Jumbo 256x256 system image list via SHGetStockIconInfo(SHGSI_SYSICONINDEX)
        try
        {
            var sysInfo = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (NativeMethods.SHGetStockIconInfo(siid, NativeMethods.SHGSI_SYSICONINDEX, ref sysInfo) == 0 && sysInfo.iSysImageIndex >= 0)
            {
                result = ExtractFromSystemImageList(sysInfo.iSysImageIndex, NativeMethods.SHIL_JUMBO)
                         ?? ExtractFromSystemImageList(sysInfo.iSysImageIndex, NativeMethods.SHIL_EXTRALARGE);
            }
        }
        catch { }

        // Secondary: SHGSI_ICON
        if (result == null)
        {
            try
            {
                var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
                if (NativeMethods.SHGetStockIconInfo(siid, NativeMethods.SHGSI_ICON | NativeMethods.SHGSI_LARGEICON, ref info) == 0 &&
                    info.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        result = ConvertHIconToFrozenBitmap(info.hIcon);
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(info.hIcon);
                    }
                }
            }
            catch { }
        }

        result ??= ExtractViaShellItem("shell:RecycleBinFolder", 256);
        result ??= CreateMonogramIcon("Trash");

        Cache.TryAdd(key, result);
        return result;
    }

    public static ImageSource? ExtractBestFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        // UWP / Shell virtual folder paths (e.g., shell:AppsFolder\...)
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return ExtractViaShellItem(path, 256)
                   ?? ExtractViaShellItem(path, 128)
                   ?? ExtractViaShGetFileInfo(path);
        }

        string ext = Path.GetExtension(path);

        // .ico files: decode directly and pick largest/highest-bpp frame (up to 256x256)
        if (ext.Equals(".ico", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            var icoBmp = ExtractBestIcoFrame(path);
            if (icoBmp != null)
                return icoBmp;
        }

        // .exe / .dll: PrivateExtractIconsW at 256 -> 128 -> Jumbo ImageList -> ShellItem
        if ((ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
             ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(path))
        {
            var extracted = ExtractViaPrivateExtractIcons(path, 256)
                            ?? ExtractViaPrivateExtractIcons(path, 128);
            if (extracted != null && extracted.PixelWidth >= 64)
                return extracted;

            var jumbo = ExtractViaJumboFileIcon(path);
            if (jumbo != null && jumbo.PixelWidth >= 64)
                return jumbo;

            var shellItem = ExtractViaShellItem(path, 256);
            if (shellItem != null)
                return shellItem;

            if (extracted != null) return extracted;
            if (jumbo != null) return jumbo;
        }

        // Folders, .lnk, or other file types
        return ExtractViaShellItem(path, 256)
               ?? ExtractViaJumboFileIcon(path)
               ?? ExtractViaShGetFileInfo(path);
    }

    private static BitmapSource? ExtractBestIcoFrame(string icoPath)
    {
        try
        {
            using var fs = File.OpenRead(icoPath);
            var decoder = new IconBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = decoder.Frames
                .OrderByDescending(f => f.PixelWidth)
                .ThenByDescending(f => f.Format.BitsPerPixel)
                .FirstOrDefault();

            if (best == null) return null;

            var bmp = TrimTransparentPadding(best);
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractViaPrivateExtractIcons(string exeOrDllPath, int size)
    {
        try
        {
            var hIcons = new IntPtr[1];
            var iconIds = new uint[1];
            uint count = NativeMethods.PrivateExtractIconsW(exeOrDllPath, 0, size, size, hIcons, iconIds, 1, 0);
            if (count == 0 || count == uint.MaxValue || hIcons[0] == IntPtr.Zero)
                return null;

            try
            {
                return ConvertHIconToFrozenBitmap(hIcons[0]);
            }
            finally
            {
                NativeMethods.DestroyIcon(hIcons[0]);
            }
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractViaJumboFileIcon(string path)
    {
        try
        {
            var shfi = new SHFILEINFO();
            IntPtr res = NativeMethods.SHGetFileInfo(
                path,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<SHFILEINFO>(),
                NativeMethods.SHGFI_SYSICONINDEX);

            if (res == IntPtr.Zero)
                return null;

            return ExtractFromSystemImageList(shfi.iIcon, NativeMethods.SHIL_JUMBO)
                   ?? ExtractFromSystemImageList(shfi.iIcon, NativeMethods.SHIL_EXTRALARGE);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractFromSystemImageList(int iconIndex, int shilSize)
    {
        try
        {
            Guid iid = IidIImageList;
            int hr = NativeMethods.SHGetImageList(shilSize, ref iid, out var imageList);
            if (hr != 0 || imageList == null)
                return null;

            try
            {
                hr = imageList.GetIcon(iconIndex, NativeMethods.ILD_TRANSPARENT, out IntPtr hIcon);
                if (hr != 0 || hIcon == IntPtr.Zero)
                    return null;

                try
                {
                    return ConvertHIconToFrozenBitmap(hIcon);
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(imageList);
            }
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractViaShellItem(string path, int size)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            int hr = NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, IidIShellItemImageFactory, out var factory);
            if (hr != 0 || factory == null)
                return null;

            try
            {
                hr = factory.GetImage(
                    new SIZE(size, size),
                    NativeMethods.SIIGBF_ICONONLY | NativeMethods.SIIGBF_BIGGERSIZEOK,
                    out IntPtr hBitmap);

                if (hr != 0 || hBitmap == IntPtr.Zero)
                {
                    hr = factory.GetImage(new SIZE(size, size), NativeMethods.SIIGBF_RESIZETOFIT, out hBitmap);
                }

                if (hr != 0 || hBitmap == IntPtr.Zero)
                    return null;

                try
                {
                    var bmp = ConvertHBitmapTo32BppFrozen(hBitmap);
                    if (bmp != null)
                    {
                        bmp = TrimTransparentPadding(bmp);
                        bmp.Freeze();
                    }
                    return bmp;
                }
                finally
                {
                    NativeMethods.DeleteObject(hBitmap);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ConvertHBitmapTo32BppFrozen(IntPtr hBitmap)
    {
        try
        {
            if (NativeMethods.GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out var bm) == 0 ||
                bm.bmWidth <= 0 || bm.bmHeight <= 0)
            {
                var fallback = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                fallback.Freeze();
                return fallback;
            }

            int w = bm.bmWidth;
            int h = bm.bmHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                },
                bmiColors = new uint[1]
            };

            IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
            try
            {
                int lines = NativeMethods.GetDIBits(hdc, hBitmap, 0, (uint)h, pixels, ref bmi, 0);
                if (lines == 0)
                {
                    var fallback = Imaging.CreateBitmapSourceFromHBitmap(
                        hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    fallback.Freeze();
                    return fallback;
                }
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
            }

            // Check if alpha channel is entirely 0 (legacy non-alpha HBITMAP)
            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            var format = hasAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32;
            var bmp = BitmapSource.Create(w, h, 96, 96, format, null, pixels, stride);
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? ExtractFromWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;

        IntPtr hIcon = IntPtr.Zero;
        NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_BIG), IntPtr.Zero, 2, 120, out hIcon);
        if (hIcon == IntPtr.Zero)
            NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_SMALL2), IntPtr.Zero, 2, 120, out hIcon);
        if (hIcon == IntPtr.Zero)
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
        if (hIcon == IntPtr.Zero)
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICONSM);

        if (hIcon == IntPtr.Zero) return null;

        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            var trimmed = TrimTransparentPadding(bmp);
            trimmed.Freeze();
            return trimmed;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractViaShGetFileInfo(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var shfi = new SHFILEINFO();
            IntPtr res = NativeMethods.SHGetFileInfo(
                path,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<SHFILEINFO>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);

            if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                return null;

            try
            {
                return ConvertHIconToFrozenBitmap(shfi.hIcon);
            }
            finally
            {
                NativeMethods.DestroyIcon(shfi.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource ConvertHIconToFrozenBitmap(IntPtr hIcon)
    {
        var bmp = Imaging.CreateBitmapSourceFromHIcon(
            hIcon,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        var trimmed = TrimTransparentPadding(bmp);
        trimmed.Freeze();
        return trimmed;
    }

    /// <summary>
    /// Windows SHIL_JUMBO sometimes places small legacy 32x32/48x48 icons in the top-left corner of a 256x256 canvas.
    /// Trimming excess transparent margins keeps every icon properly centered and crisp!
    /// </summary>
    private static BitmapSource TrimTransparentPadding(BitmapSource source)
    {
        try
        {
            int w = source.PixelWidth;
            int h = source.PixelHeight;
            if (w <= 16 || h <= 16) return source;

            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            {
                int rowOffset = y * stride;
                for (int x = 0; x < w; x++)
                {
                    if (pixels[rowOffset + (x * 4) + 3] > 6)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
                return source;

            int contentW = maxX - minX + 1;
            int contentH = maxY - minY + 1;

            // Only trim when there is noticeable empty padding (e.g. legacy 48px icon in 256px frame)
            if (contentW >= w * 0.86 && contentH >= h * 0.86)
                return source;

            int pad = Math.Max(2, Math.Max(contentW, contentH) / 18);
            int cropSize = Math.Max(contentW, contentH) + (pad * 2);
            cropSize = Math.Min(cropSize, Math.Min(w, h));

            int cx = (minX + maxX) / 2;
            int cy = (minY + maxY) / 2;
            int cropX = Math.Clamp(cx - (cropSize / 2), 0, w - cropSize);
            int cropY = Math.Clamp(cy - (cropSize / 2), 0, h - cropSize);

            var cropped = new CroppedBitmap(bgra, new Int32Rect(cropX, cropY, cropSize, cropSize));
            cropped.Freeze();
            return cropped;
        }
        catch
        {
            return source;
        }
    }

    public static ResolvedShortcutInfo? ResolveShortcut(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return null;

        try
        {
            var link = (IShellLinkW)new ShellLinkCoClass();
            try
            {
                var file = (IPersistFile)link;
                if (file.Load(lnkPath, 0) != 0)
                    return null;

                var targetSb = new StringBuilder(520);
                link.GetPath(targetSb, targetSb.Capacity, out _, 0);

                var argsSb = new StringBuilder(520);
                link.GetArguments(argsSb, argsSb.Capacity);

                var iconSb = new StringBuilder(520);
                link.GetIconLocation(iconSb, iconSb.Capacity, out _);

                string target = targetSb.ToString().Trim();
                string iconLoc = iconSb.ToString().Trim();
                string displayName = Path.GetFileNameWithoutExtension(lnkPath);

                return new ResolvedShortcutInfo(
                    TargetPath: target,
                    Arguments: argsSb.ToString().Trim(),
                    IconPath: File.Exists(iconLoc) ? iconLoc : string.Empty,
                    DisplayName: displayName);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
        catch
        {
            return null;
        }
    }

    public static string ResolveTargetPath(string target)
    {
        string expanded = Environment.ExpandEnvironmentVariables(target.Trim());
        if (expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(expanded))
            return expanded;

        string inWin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), expanded);
        if (File.Exists(inWin)) return inWin;

        string inSys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), expanded);
        if (File.Exists(inSys32)) return inSys32;

        return expanded;
    }

    public static ImageSource CreateMonogramIcon(string appName)
    {
        string letter = string.IsNullOrWhiteSpace(appName) ? "A" : appName.Trim()[..1].ToUpperInvariant();
        int hash = Math.Abs(appName.GetHashCode());
        byte r = (byte)(90 + (hash % 110));
        byte g = (byte)(120 + ((hash / 7) % 100));
        byte b = (byte)(170 + ((hash / 13) % 75));

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var grad = new LinearGradientBrush(
                Color.FromRgb(r, g, b),
                Color.FromRgb((byte)Math.Max(40, r - 35), (byte)Math.Max(50, g - 35), (byte)Math.Max(60, b - 35)),
                45);
            dc.DrawRoundedRectangle(grad, new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 2), new Rect(8, 8, 240, 240), 56, 56);

            var formatted = new FormattedText(
                letter,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                120,
                Brushes.White,
                1.0);
            dc.DrawText(formatted, new Point((256 - formatted.Width) / 2, (256 - formatted.Height) / 2 - 4));
        }

        var rtb = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}

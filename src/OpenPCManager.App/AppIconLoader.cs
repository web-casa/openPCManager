using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;

namespace OpenPCManager.App;

/// <summary>
/// Safely extracts and caches frozen <see cref="ImageSource"/> icons for installed desktop and
/// Microsoft Store applications. Never follows reparse points, rejects UNC/cloud placeholder files,
/// and releases every native <c>HICON</c> immediately.
/// </summary>
public static class AppIconLoader
{
    private const int MaxCacheEntries = 256;
    private const long MaxImageBytes = 4 * 1024 * 1024;
    private const int PreferredIconSize = 48;

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearCache()
    {
        lock (CacheLock)
        {
            Cache.Clear();
        }
    }

    public static ImageSource? Load(string? iconLocation)
    {
        if (!UninstallPolicy.TryParseIconLocation(iconLocation, Environment.ExpandEnvironmentVariables, out var path, out var index))
        {
            return null;
        }

        var cacheKey = $"{path}|{index}";
        lock (CacheLock)
        {
            if (Cache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var loaded = LoadCore(path, index);
        lock (CacheLock)
        {
            if (Cache.Count >= MaxCacheEntries)
            {
                Cache.Clear();
            }

            Cache[cacheKey] = loaded;
        }

        return loaded;
    }

    private static ImageSource? LoadCore(string path, int index)
    {
        if (!InstalledAppManager.IsSafeLocalIconFile(path))
        {
            return null;
        }

        try
        {
            Span<byte> header = stackalloc byte[4];
            int read;
            using (var stream = new FileStream(
                       path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                read = stream.Read(header);
            }

            if (read >= 4 && header[0] == 0x00 && header[1] == 0x00 && header[2] == 0x01 && header[3] == 0x00)
            {
                return LoadIcoFile(path);
            }

            if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
            {
                return ExtractPeIcon(path, index);
            }

            var ext = Path.GetExtension(path);
            if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return LoadRasterImage(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or COMException or ArgumentException)
        {
        }

        return null;
    }

    private static ImageSource? LoadIcoFile(string path)
    {
        var bytes = ReadBoundedBytes(path);
        if (bytes is null)
        {
            return null;
        }

        using var ms = new MemoryStream(bytes, writable: false);
        var decoder = new IconBitmapDecoder(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var best = decoder.Frames
            .OrderByDescending(f => f.PixelWidth >= 32 && f.PixelHeight >= 32)
            .ThenBy(f => Math.Abs(f.PixelWidth - PreferredIconSize))
            .ThenByDescending(f => f.Format.BitsPerPixel)
            .FirstOrDefault();

        if (best is null)
        {
            return null;
        }

        if (!best.IsFrozen && best.CanFreeze)
        {
            best.Freeze();
        }

        return best;
    }

    private static ImageSource? LoadRasterImage(string path)
    {
        var bytes = ReadBoundedBytes(path);
        if (bytes is null)
        {
            return null;
        }

        using var ms = new MemoryStream(bytes, writable: false);
        var probe = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var naturalWidth = probe.Frames.FirstOrDefault()?.PixelWidth ?? 0;
        ms.Position = 0;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (naturalWidth > 96)
        {
            image.DecodePixelWidth = 64;
        }

        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static byte[]? ReadBoundedBytes(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is <= 0 or > MaxImageBytes)
        {
            return null;
        }

        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[info.Length];
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = stream.Read(buffer, offset, buffer.Length - offset);
            if (n == 0)
            {
                break;
            }

            offset += n;
        }

        return offset == 0 ? null : (offset == buffer.Length ? buffer : buffer[..offset]);
    }

    private static ImageSource? ExtractPeIcon(string path, int index)
    {
        var hIcon = TryExtractIconHandle(path, index);
        if (hIcon == IntPtr.Zero && index != 0)
        {
            hIcon = TryExtractIconHandle(path, 0);
        }

        if (hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static IntPtr TryExtractIconHandle(string path, int index)
    {
        var handles = new IntPtr[1];
        var ids = new uint[1];
        try
        {
            var count = PrivateExtractIconsW(path, index, PreferredIconSize, PreferredIconSize, handles, ids, 1, 0);
            if (count > 0 && count != uint.MaxValue && handles[0] != IntPtr.Zero)
            {
                return handles[0];
            }
        }
        catch (EntryPointNotFoundException)
        {
        }

        var large = new IntPtr[1];
        var extracted = ExtractIconExW(path, index, large, null, 1);
        return extracted > 0 ? large[0] : IntPtr.Zero;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIconsW(
        string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        [Out] IntPtr[] phicon, [Out] uint[] piconid, uint nIcons, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string lpszFile, int nIconIndex,
        [Out] IntPtr[]? phiconLarge, [Out] IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}

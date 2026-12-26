using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only access to the file system for the scanner. Links are never followed and cloud
/// placeholders are never opened, so nothing is downloaded.
/// </summary>
public sealed class FileReader : IFileReader
{
    // Offline, recall-on-open and recall-on-data-access: the content is not on this disk.
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private const uint ReadAttributes = 0x80;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000, OpenNoRecall = 0x00100000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IdInfo
    {
        public ulong Volume;
        public ulong IdLow, IdHigh;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string name, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out BasicInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out IdInfo info, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string path, [Out] char[] longPath, uint length);

    /// <summary>The current user's folders that rules may start from.</summary>
    public static string? KnownFolder(string token) => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "%APPDATA%" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "%USERPROFILE%" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        _ => null,
    };

    private static string Extended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    public RootState Probe(string directory)
    {
        try
        {
            // A junction anywhere on the way would lead the scan somewhere the rule did not name.
            // Extended paths keep trailing dots and spaces intact instead of normalising to a neighbour.
            var target = Path.IsPathFullyQualified(directory) ? Extended(directory) : directory;
            var attributes = FileAttributes.None;
            for (var at = new DirectoryInfo(target); at.Parent is not null; at = at.Parent)
            {
                var found = File.GetAttributes(at.FullName);
                if (found.HasFlag(FileAttributes.ReparsePoint))
                {
                    return RootState.ReparsePoint;
                }

                if (attributes == FileAttributes.None)
                {
                    attributes = found;
                }
            }

            return attributes.HasFlag(FileAttributes.Directory) ? RootState.Directory : RootState.Missing;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return RootState.Missing;
        }
        catch (UnauthorizedAccessException)
        {
            return RootState.AccessDenied;
        }
        catch (IOException)
        {
            return RootState.Unreadable;
        }
    }

    public IReadOnlyList<DirectoryEntry> List(string directory)
    {
        var target = Path.IsPathFullyQualified(directory) ? Extended(directory) : directory;
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        return new DirectoryInfo(target).EnumerateFileSystemInfos("*", options)
            .Select(e => new DirectoryEntry(e.Name, KindOf(e.Attributes), e.LastWriteTimeUtc))
            .ToList();
    }

    public FileFacts Identify(string file)
    {
        if (!Path.IsPathFullyQualified(file))
        {
            throw new ArgumentException("A full path is required.", nameof(file));
        }

        // Taken as written: normalising would drop a trailing dot or space and open another file.
        var extended = Extended(file);
        using var handle = CreateFileW(extended, ReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, OpenExisting, OpenReparsePoint | OpenNoRecall, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw Failure(file);
        }

        const int fileIdInfo = 18;
        if (!GetFileInformationByHandle(handle, out var basic)
            || !GetFileInformationByHandleEx(handle, fileIdInfo, out var id, (uint)Marshal.SizeOf<IdInfo>()))
        {
            throw Failure(file);
        }

        // The folders were checked when they were listed, but one may have been swapped for a link
        // since. The handle knows where it really is.
        if (((FileAttributes)basic.Attributes).HasFlag(FileAttributes.ReparsePoint) || !IsAt(handle, extended))
        {
            throw new LinkedPathException(file);
        }

        var written = ((long)(uint)basic.Written.dwHighDateTime << 32) | (uint)basic.Written.dwLowDateTime;
        return new(
            new FileIdentity(id.Volume, id.IdHigh, id.IdLow),
            ((long)basic.SizeHigh << 32) | basic.SizeLow,
            DateTime.FromFileTimeUtc(written),
            (int)basic.Links);
    }

    private static bool IsAt(SafeFileHandle handle, string expected)
    {
        var buffer = new char[expected.Length + 260];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return false;
        }

        var actual = buffer.AsSpan(0, (int)length);
        if (actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // The expected path may use short 8.3 names; the answer never does.
        var longer = new char[buffer.Length];
        var found = GetLongPathNameW(expected, longer, (uint)longer.Length);
        return found > 0 && found < longer.Length && actual.Equals(longer.AsSpan(0, (int)found), StringComparison.OrdinalIgnoreCase);
    }

    private static EntryKind KindOf(FileAttributes attributes) =>
        (attributes & CloudOnly) != 0 ? EntryKind.CloudOnly
        : attributes.HasFlag(FileAttributes.ReparsePoint) ? EntryKind.ReparsePoint
        : attributes.HasFlag(FileAttributes.Directory) ? EntryKind.Directory
        : EntryKind.File;

    private static Exception Failure(string path)
    {
        var error = Marshal.GetLastWin32Error();
        var message = new Win32Exception(error).Message;
        return error switch
        {
            2 => new FileNotFoundException(message, path),
            3 => new DirectoryNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            _ => new IOException(message),
        };
    }
}

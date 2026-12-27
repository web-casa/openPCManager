using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only access to the file system for the scanner. Links are never followed and cloud
/// placeholders are never opened, so nothing is downloaded.
/// </summary>
public sealed class FileReader : IFileReader
{
    /// <summary>The current user's folders that rules may start from.</summary>
    public static string? KnownFolder(string token) => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "%APPDATA%" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "%USERPROFILE%" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        _ => null,
    };

    public RootState Probe(string directory)
    {
        try
        {
            // A junction anywhere on the way would lead the scan somewhere the rule did not name.
            // Extended paths keep trailing dots and spaces intact instead of normalising to a neighbour.
            var target = Path.IsPathFullyQualified(directory) ? NativeFiles.Extended(directory) : directory;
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

            if (attributes == FileAttributes.None)
            {
                var found = File.GetAttributes(target);
                if (found.HasFlag(FileAttributes.ReparsePoint))
                {
                    return RootState.ReparsePoint;
                }

                attributes = found;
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
        var target = Path.IsPathFullyQualified(directory) ? NativeFiles.Extended(directory) : directory;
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
        var extended = NativeFiles.Extended(file);
        using var handle = NativeFiles.CreateFileW(extended, NativeFiles.FileReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, NativeFiles.OpenExisting, NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw Failure(file);
        }

        if (!NativeFiles.GetFileInformationByHandle(handle, out var basic)
            || !NativeFiles.GetFileInformationByHandleEx(handle, NativeFiles.FileIdInfoClass, out var id,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeFiles.IdInfo>()))
        {
            throw Failure(file);
        }

        // The folders were checked when they were listed, but one may have been swapped for a link
        // since. The handle knows where it really is.
        if (((FileAttributes)basic.Attributes).HasFlag(FileAttributes.ReparsePoint) || !NativeFiles.IsAt(handle, extended))
        {
            throw new LinkedPathException(file);
        }

        return new(
            new FileIdentity(id.Volume, id.IdHigh, id.IdLow),
            NativeFiles.Size(basic),
            NativeFiles.ModifiedUtc(basic),
            (int)basic.Links);
    }

    private static EntryKind KindOf(FileAttributes attributes) =>
        (attributes & NativeFiles.CloudOnly) != 0 ? EntryKind.CloudOnly
        : attributes.HasFlag(FileAttributes.ReparsePoint) ? EntryKind.ReparsePoint
        : attributes.HasFlag(FileAttributes.Directory) ? EntryKind.Directory
        : EntryKind.File;

    private static Exception Failure(string path)
    {
        var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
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

namespace OpenPCManager.Core.Tools;

/// <summary>
/// Shared strict validator ensuring a user-supplied or discovered file path refers to an existing,
/// local, non-UNC, non-device, non-reparse-point, non-cloud-placeholder regular file.
/// </summary>
public static class LocalFilePathGuard
{
    public const FileAttributes CloudPlaceholderMask =
        FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly char[] InvalidExtraChars = ['*', '?', '"', '<', '>', '|'];

    public static bool TryValidateLocalRegularFile(string? path, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "File path is empty.";
            return false;
        }

        if (HasControlOrInvalidPathChars(path))
        {
            error = "File path contains invalid or control characters.";
            return false;
        }

        if (IsUncOrDevicePath(path))
        {
            error = "UNC and device paths are not allowed.";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            error = "Only fully qualified local file paths are allowed.";
            return false;
        }

        try
        {
            var resolved = Path.GetFullPath(path);
            if (IsUncOrDevicePath(resolved) || (Uri.TryCreate(resolved, UriKind.Absolute, out var uri) && uri.IsUnc))
            {
                error = "UNC and device paths are not allowed.";
                return false;
            }

            if (HasReparsePointOnPath(resolved))
            {
                error = "Links, junctions, and reparse points are not allowed.";
                return false;
            }

            var attrs = File.GetAttributes(resolved);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                error = "Links, junctions, and reparse points are not allowed.";
                return false;
            }

            if ((attrs & FileAttributes.Directory) != 0)
            {
                error = "Path points to a directory rather than a regular file.";
                return false;
            }

            if ((attrs & CloudPlaceholderMask) != 0)
            {
                error = "Cloud placeholder or offline files are never opened.";
                return false;
            }

            fullPath = resolved;
            return true;
        }
        catch (FileNotFoundException)
        {
            error = "File not found.";
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            error = "Directory not found.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryValidateLocalPathSyntax(string? path, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Path is empty.";
            return false;
        }

        if (HasControlOrInvalidPathChars(path))
        {
            error = "Path contains invalid or control characters.";
            return false;
        }

        if (IsUncOrDevicePath(path))
        {
            error = "UNC and device paths are not allowed.";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            error = "Only fully qualified local paths are allowed.";
            return false;
        }

        try
        {
            var resolved = Path.GetFullPath(path);
            if (IsUncOrDevicePath(resolved) || (Uri.TryCreate(resolved, UriKind.Absolute, out var uri) && uri.IsUnc))
            {
                error = "UNC and device paths are not allowed.";
                return false;
            }

            fullPath = resolved;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool HasReparsePointOnPath(string fullPath)
    {
        var current = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return false;
    }

    private static bool IsUncOrDevicePath(string path)
    {
        var trimmed = path.TrimStart();
        return trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\??\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\\?\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\\.\", StringComparison.Ordinal);
    }

    private static bool HasControlOrInvalidPathChars(string path)
    {
        foreach (var ch in path)
        {
            if (ch < 0x20 || Array.IndexOf(InvalidExtraChars, ch) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}

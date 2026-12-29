namespace OpenPCManager.Core.Space;

/// <summary>
/// Independent read-only path guard for app storage analysis.
/// Does NOT modify <c>ProtectedFolderSet.CreateDefault()</c> (used by uninstall leftover removal).
/// Allows validated app-specific subdirectories inside <c>Packages</c>, <c>Microsoft</c>,
/// <c>Programs</c>, and <c>WindowsApps</c>, while rejecting shared container roots themselves.
/// </summary>
public sealed class AppStoragePathPolicy
{
    private readonly HashSet<string> _blockedRoots;
    private readonly HashSet<string> _blockedVendorNames;
    private readonly string? _windowsRoot;

    public AppStoragePathPolicy(
        IEnumerable<string> blockedContainerRoots,
        IEnumerable<string>? blockedVendorNames = null,
        string? windowsRoot = null)
    {
        _blockedRoots = new HashSet<string>(
            blockedContainerRoots
                .Select(NormalizePath)
                .Where(p => p.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        _blockedVendorNames = new HashSet<string>(
            blockedVendorNames ?? DefaultBlockedVendorNames,
            StringComparer.OrdinalIgnoreCase);

        var normWin = NormalizePath(windowsRoot);
        _windowsRoot = normWin.Length > 0 ? normWin : null;
    }

    public static IReadOnlyList<string> DefaultBlockedVendorNames { get; } =
    [
        "microsoft", "google", "adobe", "jetbrains", "tencent", "mozilla",
        "apple", "intel", "nvidia", "amd", "common files", "windows", "packages", "programs",
    ];

    public static AppStoragePathPolicy CreateDefault(
        string? programFiles = null,
        string? programFilesX86 = null,
        string? programData = null,
        string? userProfile = null,
        string? localAppData = null,
        string? appData = null,
        string? windows = null)
    {
        programFiles ??= Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        programFilesX86 ??= Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        programData ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        windows ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var roots = new List<string>();
        static void AddIf(List<string> list, string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                list.Add(path);
            }
        }

        static void AddChild(List<string> list, string? parent, string child)
        {
            if (!string.IsNullOrWhiteSpace(parent))
            {
                list.Add(Path.Combine(parent, child));
            }
        }

        AddIf(roots, programFiles);
        AddIf(roots, programFilesX86);
        AddChild(roots, programFiles, "Common Files");
        AddChild(roots, programFilesX86, "Common Files");
        AddChild(roots, programFiles, "WindowsApps");
        AddIf(roots, windows);
        AddIf(roots, userProfile);
        AddIf(roots, localAppData);
        AddChild(roots, localAppData, "Programs");
        AddChild(roots, localAppData, "Packages");
        AddChild(roots, localAppData, "Microsoft");
        AddChild(roots, localAppData, "Temp");
        AddChild(roots, localAppData, "openPCManager");
        AddIf(roots, appData);
        AddChild(roots, appData, "Microsoft");
        AddIf(roots, programData);
        AddChild(roots, programData, "Microsoft");
        AddChild(roots, programData, "openPCManager");
        AddChild(roots, userProfile, "Desktop");
        AddChild(roots, userProfile, "Documents");
        AddChild(roots, userProfile, "Downloads");
        AddChild(roots, userProfile, "Pictures");
        AddChild(roots, userProfile, "Music");
        AddChild(roots, userProfile, "Videos");
        AddChild(roots, userProfile, "OneDrive");

        return new AppStoragePathPolicy(roots, windowsRoot: windows);
    }

    public bool IsBlockedContainerRoot(string path)
    {
        var norm = NormalizePath(path);
        if (norm.Length == 0)
        {
            return true;
        }

        // Drive root itself (e.g. C:\) is never claimable.
        var root = Path.GetPathRoot(norm);
        if (!string.IsNullOrEmpty(root) && string.Equals(norm, NormalizePath(root), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return _blockedRoots.Contains(norm);
    }

    public bool IsBlockedVendorName(string name) =>
        string.IsNullOrWhiteSpace(name) || _blockedVendorNames.Contains(name.Trim());

    public bool IsClaimableAppDirectory(string path)
    {
        var norm = NormalizePath(path);
        if (norm.Length < 4 || norm.StartsWith(@"\\", StringComparison.Ordinal) || norm.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        if (IsBlockedContainerRoot(norm))
        {
            return false;
        }

        // Reject Windows directory and its descendants outright using explicit root.
        if (_windowsRoot is not null && IsStrictChildOf(norm, _windowsRoot))
        {
            return false;
        }

        return true;
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        var trimmed = path.Trim().Trim('"');
        if (trimmed.Length < 3 || trimmed.Any(char.IsControl))
        {
            return "";
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return "";
        }

        try
        {
            if (!Path.IsPathFullyQualified(trimmed))
            {
                return "";
            }

            var full = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }

            return full.TrimEnd('\\', '/');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }

    public static bool IsStrictChildOf(string candidate, string parent)
    {
        var c = NormalizePath(candidate);
        var p = NormalizePath(parent);
        if (c.Length == 0 || p.Length == 0)
        {
            return false;
        }

        var prefix = p.EndsWith('\\') ? p : p + "\\";
        return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && c.Length > prefix.Length;
    }
}

using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only Windows app-storage footprint analyzer.
/// Enforces fixed local volumes, reparse-point skipping, cloud-placeholder protection,
/// deterministic hardlink deduplication, and global scan budgets.
/// </summary>
public sealed class AppStorageAnalyzer : IAppStorageAnalyzer
{
    private const FileAttributes CloudPlaceholderAttributes =
        FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private readonly IAppStorageCatalog _catalog;
    private readonly AppStoragePathPolicy _policy;
    private readonly AppStorageEnvironmentRoots _roots;
    private readonly AppStorageScanBudget _budget;
    private readonly SafeStorageFileSystem _fs = new();

    public AppStorageAnalyzer(
        IAppStorageCatalog? catalog = null,
        AppStoragePathPolicy? policy = null,
        AppStorageEnvironmentRoots? roots = null,
        AppStorageScanBudget? budget = null)
    {
        _catalog = catalog ?? new AppStorageCatalog();
        _policy = policy ?? AppStoragePathPolicy.CreateDefault();
        _roots = roots ?? new AppStorageEnvironmentRoots(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        _budget = budget ?? new AppStorageScanBudget();
    }

    public async Task<AppStorageSnapshot> AnalyzeAsync(
        IProgress<(int Done, int Total, string CurrentApp)>? progress = null,
        CancellationToken cancel = default)
    {
        var catalog = await _catalog.ReadAsync(cancel).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var plan = AppStorageCorrelator.BuildPlan(catalog.Items, _roots, _policy, _fs);
            var scanner = new BoundedStorageScanner(_fs, _budget);
            return scanner.Scan(plan, progress, cancel);
        }, cancel).ConfigureAwait(false);
    }

    /// <summary>Re-validates that a directory is a safe, fixed-volume, non-reparse directory before opening in Explorer.</summary>
    public static bool IsSafeToRevealDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fs = new SafeStorageFileSystem();
        return fs.IsAllowedLocalVolume(path) && fs.TryCanonicalizeSafeDirectory(path, out _);
    }

    private sealed class SafeStorageFileSystem : IStorageFileSystem
    {
        private readonly FileReader _identityReader = new();

        public bool IsAllowedLocalVolume(string path)
        {
            var norm = AppStoragePathPolicy.NormalizePath(path);
            if (norm.Length < 3)
            {
                return false;
            }

            try
            {
                var root = Path.GetPathRoot(norm);
                if (string.IsNullOrEmpty(root))
                {
                    return false;
                }

                var drive = new DriveInfo(root);
                return drive.DriveType == DriveType.Fixed && drive.IsReady;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        public bool DirectoryExistsSafe(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return false;
                }

                var attrs = File.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) == 0 && (attrs & CloudPlaceholderAttributes) == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        public bool TryCanonicalizeSafeDirectory(string path, out string canonical)
        {
            canonical = "";
            var norm = AppStoragePathPolicy.NormalizePath(path);
            if (norm.Length == 0 || !DirectoryExistsSafe(norm))
            {
                return false;
            }

            try
            {
                // Standard users cannot open C:\Program Files\WindowsApps itself, so canonicalize target directly.
                var canon = NativeFiles.CanonicalPath(norm);
                if (string.IsNullOrEmpty(canon) || !DirectoryExistsSafe(canon))
                {
                    return false;
                }

                // Walk accessible ancestors checking for reparse points (stopping gracefully at AccessDenied like WindowsApps).
                var cur = Path.GetDirectoryName(canon);
                while (!string.IsNullOrEmpty(cur))
                {
                    try
                    {
                        if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
                        {
                            return false;
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        break;
                    }
                    catch (IOException)
                    {
                        return false;
                    }

                    cur = Path.GetDirectoryName(cur);
                }

                canonical = canon;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        public DirEnumerationResult EnumerateChildrenSafe(string canonicalDir, int maxEntries, CancellationToken cancel)
        {
            var accessDenied = false;
            var truncated = false;
            var results = new List<SafeDirEntry>();
            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };

                var dirInfo = new DirectoryInfo(canonicalDir);
                foreach (var fsi in dirInfo.EnumerateFileSystemInfos("*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (results.Count >= maxEntries)
                    {
                        truncated = true;
                        break;
                    }

                    FileAttributes attrs;
                    try
                    {
                        attrs = fsi.Attributes;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
                    var isCloud = (attrs & CloudPlaceholderAttributes) != 0;
                    if (isReparse || isCloud)
                    {
                        continue;
                    }

                    var isDir = (attrs & FileAttributes.Directory) != 0;
                    if (isDir)
                    {
                        results.Add(new SafeDirEntry(fsi.FullName, fsi.Name, true, false, false, 0, default));
                    }
                    else if (fsi is FileInfo fi)
                    {
                        var bytes = 0L;
                        try
                        {
                            bytes = fi.Length;
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }

                        cancel.ThrowIfCancellationRequested();
                        FileIdentity identity = default;
                        try
                        {
                            var facts = _identityReader.Identify(fi.FullName);
                            identity = facts.Identity;
                            bytes = facts.Bytes;
                        }
                        catch (LinkedPathException)
                        {
                            continue;
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                        }

                        results.Add(new SafeDirEntry(fi.FullName, fi.Name, false, false, false, bytes, identity));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                accessDenied = true;
            }
            catch (Exception e) when (e is IOException or ArgumentException)
            {
            }

            return new DirEnumerationResult(results, accessDenied, truncated);
        }
    }
}

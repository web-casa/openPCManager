using OpenPCManager.Core.Scan;
using OpenPCManager.Core.SystemClean;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only estimator for curated Windows system caches.
/// Never follows reparse points/links and reports <c>SizeUnknown = true</c> for DISM component store.
/// </summary>
public sealed class SystemCacheReader(IFileReader? fileReader = null) : ISystemCacheReader
{
    private const int MaxWalkDepth = 12;
    private readonly IFileReader _reader = fileReader ?? new FileReader();

    public SystemCacheSnapshot ReadEstimate(bool canExecuteElevated)
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var wuPath = Path.Combine(winDir, "SoftwareDistribution", "Download");
        var (wuBytes, wuFiles) = EstimateFolders([wuPath]);

        var doPaths = new[]
        {
            Path.Combine(winDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
            Path.Combine(programData, "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
        };
        var (doBytes, doFiles) = EstimateFolders(doPaths);

        var items = new List<SystemCacheItem>
        {
            new(
                SystemCacheTargetId.WindowsUpdateDownload,
                SystemCachePolicy.KeyFor(SystemCacheTargetId.WindowsUpdateDownload),
                wuBytes,
                wuFiles,
                RequiresElevation: true,
                SizeUnknown: false,
                @"%SystemRoot%\SoftwareDistribution\Download"),
            new(
                SystemCacheTargetId.DeliveryOptimization,
                SystemCachePolicy.KeyFor(SystemCacheTargetId.DeliveryOptimization),
                doBytes,
                doFiles,
                RequiresElevation: true,
                SizeUnknown: false,
                @"%ProgramData%\Microsoft\Windows\DeliveryOptimization\Cache"),
            new(
                SystemCacheTargetId.ComponentStoreCleanup,
                SystemCachePolicy.KeyFor(SystemCacheTargetId.ComponentStoreCleanup),
                EstimatedBytes: 0,
                EstimatedFiles: 0,
                RequiresElevation: true,
                SizeUnknown: true,
                @"DISM /Online /Cleanup-Image /StartComponentCleanup"),
        };

        return new SystemCacheSnapshot(DateTimeOffset.UtcNow, items, canExecuteElevated);
    }

    private (long Bytes, int Files) EstimateFolders(IReadOnlyList<string> roots)
    {
        long totalBytes = 0;
        var totalFiles = 0;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            RootState state;
            try
            {
                state = _reader.Probe(root);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (state != RootState.Directory)
            {
                continue;
            }

            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();
                IReadOnlyList<DirectoryEntry> entries;
                try
                {
                    entries = _reader.List(dir);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (entry.Kind is EntryKind.ReparsePoint or EntryKind.CloudOnly)
                    {
                        continue;
                    }

                    var entryPath = Path.Combine(dir, entry.Name);
                    if (entry.Kind == EntryKind.Directory)
                    {
                        if (depth < MaxWalkDepth)
                        {
                            stack.Push((entryPath, depth + 1));
                        }
                    }
                    else if (entry.Kind == EntryKind.File)
                    {
                        try
                        {
                            totalBytes += Math.Max(0, _reader.Identify(entryPath).Bytes);
                            totalFiles++;
                        }
                        catch (Exception e) when (e is LinkedPathException or IOException or UnauthorizedAccessException)
                        {
                        }
                    }
                }
            }
        }

        return (totalBytes, totalFiles);
    }
}

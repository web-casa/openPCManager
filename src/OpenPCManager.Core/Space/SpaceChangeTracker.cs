using System.Text;
using System.Text.Json;

namespace OpenPCManager.Core.Space;

/// <summary>Compact directory entry stored inside a historical space snapshot.</summary>
public sealed record SpaceDirSnapshotEntry(
    string Path,
    string Name,
    long Bytes,
    int FileCount,
    int Depth);

/// <summary>Persisted point-in-time snapshot of a scanned root's top directories.</summary>
public sealed record SpaceHistorySnapshot(
    string Id,
    string RootPath,
    DateTimeOffset CapturedAtUtc,
    long TotalBytes,
    int TotalFiles,
    int TotalFolders,
    IReadOnlyList<SpaceDirSnapshotEntry> Directories);

/// <summary>Size delta for a single directory between two snapshots.</summary>
public sealed record SpaceDirectoryDelta(
    string Path,
    string Name,
    long PreviousBytes,
    long CurrentBytes,
    long DeltaBytes,
    int PreviousFiles,
    int CurrentFiles);

/// <summary>Computed comparison between an earlier baseline snapshot and a newer snapshot.</summary>
public sealed record SpaceDiffReport(
    SpaceHistorySnapshot Baseline,
    SpaceHistorySnapshot Current,
    long TotalDeltaBytes,
    TimeSpan Elapsed,
    IReadOnlyList<SpaceDirectoryDelta> TopGrowing,
    IReadOnlyList<SpaceDirectoryDelta> TopShrinking);

/// <summary>
/// Persists compact directory size snapshots for change tracking with rotation, size cap,
/// reparse-point guards, and atomic write + read-back verification before replacing the store file.
/// </summary>
public sealed class SpaceSnapshotStore(string filePath)
{
    public const int MaxSnapshots = 30;
    public const long MaxStoreFileBytes = 5L * 1024 * 1024;
    public const int MaxDirectoriesPerSnapshot = 400;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; } = filePath;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "space-snapshots", "snapshots.json");

    public static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        var trimmed = path.Trim();
        var root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrEmpty(root) && string.Equals(trimmed.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return trimmed.TrimEnd('\\', '/');
    }

    public static SpaceHistorySnapshot FromScan(SpaceSnapshot snapshot, DateTimeOffset? capturedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var collected = new List<SpaceDirSnapshotEntry>();
        CollectDepthLimited(snapshot.Root, depth: 0, maxDepth: 2, collected);

        var trimmed = collected
            .OrderByDescending(d => d.Bytes)
            .ThenBy(d => d.Depth)
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .Take(MaxDirectoriesPerSnapshot)
            .ToList();

        var captured = capturedAtUtc ?? snapshot.FinishedAt;
        if (captured == default)
        {
            captured = DateTimeOffset.UtcNow;
        }

        return new SpaceHistorySnapshot(
            Id: Guid.NewGuid().ToString("N"),
            RootPath: NormalizeRoot(snapshot.RootPath),
            CapturedAtUtc: captured.ToUniversalTime(),
            TotalBytes: snapshot.Root.Bytes,
            TotalFiles: snapshot.Root.FileCount,
            TotalFolders: snapshot.Root.FolderCount,
            Directories: trimmed);
    }

    private static void CollectDepthLimited(SpaceNode node, int depth, int maxDepth, List<SpaceDirSnapshotEntry> target)
    {
        if (depth >= maxDepth)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            if (!child.IsDirectory || child.IsAggregateFiles)
            {
                continue;
            }

            var nextDepth = depth + 1;
            target.Add(new SpaceDirSnapshotEntry(
                Path: NormalizeRoot(child.FullPath),
                Name: child.Name,
                Bytes: child.Bytes,
                FileCount: child.FileCount,
                Depth: nextDepth));

            if (nextDepth < maxDepth)
            {
                CollectDepthLimited(child, nextDepth, maxDepth, target);
            }
        }
    }

    /// <summary>Loads all stored snapshots ordered newest-first. Returns empty when missing, corrupt, oversized, or linked.</summary>
    public IReadOnlyList<SpaceHistorySnapshot> LoadAll()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(dir) || IsReparsePoint(dir) || IsReparsePoint(FilePath))
            {
                return [];
            }

            if (!File.Exists(FilePath))
            {
                return [];
            }

            var info = new FileInfo(FilePath);
            if (info.Length <= 0 || info.Length > MaxStoreFileBytes)
            {
                return [];
            }

            var json = File.ReadAllText(FilePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<List<SpaceHistorySnapshot>>(json, JsonOptions);
            if (parsed is null)
            {
                return [];
            }

            return parsed
                .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Id) && !string.IsNullOrWhiteSpace(s.RootPath))
                .Select(s => s with
                {
                    Directories = (s.Directories ?? [])
                        .Where(d => d is not null && !string.IsNullOrWhiteSpace(d.Path))
                        .ToList(),
                })
                .OrderByDescending(s => s.CapturedAtUtc)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Loads snapshots matching the given root path, ordered newest-first.</summary>
    public IReadOnlyList<SpaceHistorySnapshot> LoadForRoot(string rootPath)
    {
        var norm = NormalizeRoot(rootPath);
        if (norm.Length == 0)
        {
            return [];
        }

        return LoadAll()
            .Where(s => string.Equals(NormalizeRoot(s.RootPath), norm, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// Saves a snapshot with rotation (at most <see cref="MaxSnapshots"/>) and byte-size cap (<see cref="MaxStoreFileBytes"/>),
    /// refusing reparse points and verifying read-back deserialization before replacing the store file.
    /// </summary>
    private readonly Lock _gate = new();
    private const string MutexName = @"Local\OpenPCManager.SpaceSnapshotStore";

    public bool SaveSnapshot(SpaceHistorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(snapshot.Id) || string.IsNullOrWhiteSpace(snapshot.RootPath))
        {
            return false;
        }

        lock (_gate)
        {
            Mutex? mutex = null;
            var acquired = false;
            string? tmpPath = null;
            try
            {
                mutex = new Mutex(false, MutexName);
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(2));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    return false;
                }

                var dir = Path.GetDirectoryName(FilePath);
                if (string.IsNullOrEmpty(dir))
                {
                    return false;
                }

                if (Directory.Exists(dir) && IsReparsePoint(dir))
                {
                    return false;
                }

                if (File.Exists(FilePath) && IsReparsePoint(FilePath))
                {
                    return false;
                }

                Directory.CreateDirectory(dir);
                if (IsReparsePoint(dir))
                {
                    return false;
                }

                var normRoot = NormalizeRoot(snapshot.RootPath);
                var utcTime = snapshot.CapturedAtUtc.ToUniversalTime();
                var existing = LoadAll();
                if (existing.Any(s => string.Equals(NormalizeRoot(s.RootPath), normRoot, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs((s.CapturedAtUtc.ToUniversalTime() - utcTime).TotalSeconds) < 1.0
                    && s.TotalBytes == snapshot.TotalBytes))
                {
                    return true;
                }

                var list = existing
                    .Where(s => !string.Equals(s.Id, snapshot.Id, StringComparison.Ordinal))
                    .ToList();

                list.Insert(0, snapshot with { RootPath = normRoot, CapturedAtUtc = utcTime });

                list = list
                    .OrderByDescending(s => s.CapturedAtUtc)
                    .Take(MaxSnapshots)
                    .ToList();

                byte[] payload = SerializeUtf8(list);
                while (payload.Length > MaxStoreFileBytes && list.Count > 1)
                {
                    list.RemoveAt(list.Count - 1);
                    payload = SerializeUtf8(list);
                }

                if (payload.Length > MaxStoreFileBytes)
                {
                    return false;
                }

                tmpPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmpPath, payload);

                // Verify read-back before moving over the real store file.
                var verifyInfo = new FileInfo(tmpPath);
                if (verifyInfo.Length <= 0 || verifyInfo.Length > MaxStoreFileBytes)
                {
                    return false;
                }

                var roundTrip = JsonSerializer.Deserialize<List<SpaceHistorySnapshot>>(
                    File.ReadAllText(tmpPath, Encoding.UTF8), JsonOptions);
                if (roundTrip is null || roundTrip.Count != list.Count
                    || !string.Equals(roundTrip[0].Id, list[0].Id, StringComparison.Ordinal))
                {
                    return false;
                }

                File.Move(tmpPath, FilePath, overwrite: true);
                tmpPath = null;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            finally
            {
                if (tmpPath is not null)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }

                if (acquired && mutex is not null)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }

                mutex?.Dispose();
            }
        }
    }

    private static byte[] SerializeUtf8(List<SpaceHistorySnapshot> list) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(list, JsonOptions));

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return false;
            }

            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }
}

/// <summary>Pure comparison helper computing growing and shrinking directories between two snapshots.</summary>
public static class SpaceDiffAnalyzer
{
    public static SpaceDiffReport Compare(
        SpaceHistorySnapshot baseline,
        SpaceHistorySnapshot current,
        int maxGrowing = 20,
        int maxShrinking = 15)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        var prevMap = new Dictionary<string, SpaceDirSnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in baseline.Directories)
        {
            var key = SpaceSnapshotStore.NormalizeRoot(entry.Path);
            if (key.Length > 0)
            {
                prevMap[key] = entry;
            }
        }

        var currMap = new Dictionary<string, SpaceDirSnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in current.Directories)
        {
            var key = SpaceSnapshotStore.NormalizeRoot(entry.Path);
            if (key.Length > 0)
            {
                currMap[key] = entry;
            }
        }

        var allKeys = new HashSet<string>(prevMap.Keys, StringComparer.OrdinalIgnoreCase);
        allKeys.UnionWith(currMap.Keys);

        var growing = new List<SpaceDirectoryDelta>();
        var shrinking = new List<SpaceDirectoryDelta>();

        foreach (var key in allKeys)
        {
            prevMap.TryGetValue(key, out var prev);
            currMap.TryGetValue(key, out var curr);

            var prevBytes = prev?.Bytes ?? 0;
            var currBytes = curr?.Bytes ?? 0;
            var delta = currBytes - prevBytes;
            if (delta == 0)
            {
                continue;
            }

            var name = curr?.Name ?? prev?.Name ?? key;
            var path = curr?.Path ?? prev?.Path ?? key;
            var item = new SpaceDirectoryDelta(
                Path: path,
                Name: name,
                PreviousBytes: prevBytes,
                CurrentBytes: currBytes,
                DeltaBytes: delta,
                PreviousFiles: prev?.FileCount ?? 0,
                CurrentFiles: curr?.FileCount ?? 0);

            if (delta > 0)
            {
                growing.Add(item);
            }
            else
            {
                shrinking.Add(item);
            }
        }

        var topGrowing = growing
            .OrderByDescending(d => d.DeltaBytes)
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, maxGrowing))
            .ToList();

        var topShrinking = shrinking
            .OrderBy(d => d.DeltaBytes)
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, maxShrinking))
            .ToList();

        var elapsed = current.CapturedAtUtc - baseline.CapturedAtUtc;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return new SpaceDiffReport(
            Baseline: baseline,
            Current: current,
            TotalDeltaBytes: current.TotalBytes - baseline.TotalBytes,
            Elapsed: elapsed,
            TopGrowing: topGrowing,
            TopShrinking: topShrinking);
    }
}

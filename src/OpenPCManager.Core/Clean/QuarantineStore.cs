using System.Text.Json;

namespace OpenPCManager.Core.Clean;

public enum RestoreStatus { Restored, NotFound, TargetExists, TargetIsLink, Corrupted, ScopeBlocked, InProgress, Failed }

public sealed record QuarantineEntry(
    string Id, Guid OperationId, string RuleId, string OriginalPath, long Bytes,
    DateTime OriginalModifiedUtc, string Sha256, DateTimeOffset QuarantinedAt, DateTimeOffset ExpiresAt,
    string OriginalDaclSddl);

public sealed record RestoreResult(RestoreStatus Status, string? RestoredPath = null, string? Sha256 = null);

public sealed record PurgeResult(int RemovedEntries, long FreedBytes);

/// <summary>
/// Holds quarantined files for 30 days. Entry locks live OUTSIDE the entry directory under
/// <c>.locks/&lt;id&gt;.lock</c> and remain held across directory deletion, so concurrent threads,
/// instances or processes can never delete the sole copy before the original file is removed.
/// </summary>
public sealed class QuarantineStore(
    string folder, TimeProvider clock, IFileRestorer restorer, Action<string> restrictDirectory,
    CleanScope? restoreScope = null)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly TimeSpan OrphanGrace = TimeSpan.FromHours(1);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly Action<string> _restrictDirectory = restrictDirectory ?? throw new ArgumentNullException(nameof(restrictDirectory));
    private readonly Lock _sync = new();
    private readonly HashSet<string> _activeLeases = new(StringComparer.OrdinalIgnoreCase);

    public QuarantineLease BeginEntry(string id)
    {
        ValidateId(id);
        var entryDir = EntryDir(id);
        lock (_sync)
        {
            if (!_activeLeases.Add(id))
            {
                throw new IOException("Quarantine entry is already in use.");
            }
        }

        FileStream? lockStream = null;
        try
        {
            Directory.CreateDirectory(folder);
            _restrictDirectory(folder);
            Directory.CreateDirectory(LocksDir);
            _restrictDirectory(LocksDir);
            lockStream = OpenExclusiveLock(id);
            Directory.CreateDirectory(entryDir);
            _restrictDirectory(entryDir);
            return new QuarantineLease(this, id, entryDir, lockStream);
        }
        catch
        {
            lockStream?.Dispose();
            ReleaseId(id);
            throw;
        }
    }

    public void CommitMetadata(QuarantineEntry entry)
    {
        ValidateId(entry.Id);
        var entryDir = EntryDir(entry.Id);
        Directory.CreateDirectory(entryDir);
        var temp = Path.Combine(entryDir, "meta.json.tmp");
        var target = Path.Combine(entryDir, "meta.json");
        var json = JsonSerializer.SerializeToUtf8Bytes(entry, Options);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(json);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, target, overwrite: true);
    }

    public void Abort(string id)
    {
        if (!IsValidId(id))
        {
            return;
        }

        var entryDir = EntryDir(id);
        if (!Directory.Exists(entryDir) || !TryAcquireExisting(id, entryDir, out var lockStream))
        {
            return;
        }

        try
        {
            // Keep the external lock handle OPEN across the entire directory deletion.
            TryDeleteDirectory(entryDir);
        }
        finally
        {
            lockStream?.Dispose();
            ReleaseId(id);
        }
    }

    public IReadOnlyList<QuarantineEntry> List()
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists)
        {
            return [];
        }

        var entries = new List<QuarantineEntry>();
        foreach (var dir in root.EnumerateDirectories())
        {
            if (!IsValidId(dir.Name) || IsLocked(dir.Name))
            {
                continue;
            }

            if (LoadEntry(dir.FullName) is { } entry && File.Exists(PayloadOf(dir.FullName)))
            {
                entries.Add(entry);
            }
        }

        return entries.OrderByDescending(e => e.QuarantinedAt).ToList();
    }

    public long TotalBytes()
    {
        long total = 0;
        foreach (var entry in List())
        {
            var payload = new FileInfo(PayloadOf(EntryDir(entry.Id)));
            if (payload.Exists)
            {
                total += payload.Length;
            }
        }

        return total;
    }

    public RestoreResult Restore(string id)
    {
        if (!IsValidId(id))
        {
            return new(RestoreStatus.NotFound);
        }

        var entryDir = EntryDir(id);
        if (!Directory.Exists(entryDir))
        {
            return new(RestoreStatus.NotFound);
        }

        if (!TryAcquireExisting(id, entryDir, out var lockStream))
        {
            return new(RestoreStatus.InProgress);
        }

        try
        {
            var payloadPath = PayloadOf(entryDir);
            if (LoadEntry(entryDir) is not { } entry || !File.Exists(payloadPath))
            {
                return new(RestoreStatus.NotFound);
            }

            if (restoreScope is not null && !restoreScope.Contains(entry.OriginalPath))
            {
                return new(RestoreStatus.ScopeBlocked);
            }

            var result = restorer.RestoreVerified(
                payloadPath, entry.OriginalPath, entry.Sha256, entry.OriginalModifiedUtc, entry.OriginalDaclSddl, restoreScope);
            if (result.Status == RestoreStatus.Restored)
            {
                // External lock stays held while the entry directory is removed.
                TryDeleteDirectory(entryDir);
            }

            return result;
        }
        finally
        {
            lockStream?.Dispose();
            ReleaseId(id);
        }
    }

    public PurgeResult PurgeExpired()
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists)
        {
            return new(0, 0);
        }

        var now = clock.GetUtcNow();
        var removed = 0;
        long freed = 0;
        foreach (var dir in root.EnumerateDirectories())
        {
            if (!IsValidId(dir.Name) || !TryAcquireExisting(dir.Name, dir.FullName, out var lockStream))
            {
                continue;
            }

            try
            {
                var entry = LoadEntry(dir.FullName);
                var expired = entry is not null
                    ? now > entry.ExpiresAt
                    : now.UtcDateTime - dir.LastWriteTimeUtc > OrphanGrace;
                if (!expired)
                {
                    continue;
                }

                var payload = new FileInfo(PayloadOf(dir.FullName));
                var size = entry is not null ? (payload.Exists ? payload.Length : 0) : DirectoryBytes(dir);
                // External lock stays held while the entry directory is removed.
                if (TryDeleteDirectory(dir.FullName))
                {
                    removed++;
                    freed += size;
                }
            }
            finally
            {
                lockStream?.Dispose();
                ReleaseId(dir.Name);
            }
        }

        return new(removed, freed);
    }

    public PurgeResult Empty()
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists)
        {
            return new(0, 0);
        }

        var removed = 0;
        long freed = 0;
        foreach (var dir in root.EnumerateDirectories())
        {
            if (!IsValidId(dir.Name) || !TryAcquireExisting(dir.Name, dir.FullName, out var lockStream))
            {
                continue;
            }

            try
            {
                var entry = LoadEntry(dir.FullName);
                var payload = new FileInfo(PayloadOf(dir.FullName));
                var size = entry is not null ? (payload.Exists ? payload.Length : 0) : DirectoryBytes(dir);
                // External lock stays held while the entry directory is removed.
                if (TryDeleteDirectory(dir.FullName))
                {
                    removed++;
                    freed += size;
                }
            }
            finally
            {
                lockStream?.Dispose();
                ReleaseId(dir.Name);
            }
        }

        return new(removed, freed);
    }

    public sealed class QuarantineLease : IDisposable
    {
        private readonly QuarantineStore _store;
        private readonly string _id;
        private readonly string _entryDir;
        private FileStream? _lockStream;

        internal QuarantineLease(QuarantineStore store, string id, string entryDir, FileStream lockStream)
        {
            _store = store;
            _id = id;
            _entryDir = entryDir;
            _lockStream = lockStream;
        }

        public string PayloadPath => Path.Combine(_entryDir, "payload");

        /// <summary>Deletes the entry directory while still holding the external lock, then releases the lock.</summary>
        public void AbortAndDispose()
        {
            if (Volatile.Read(ref _lockStream) is null)
            {
                return;
            }

            try
            {
                TryDeleteDirectory(_entryDir);
            }
            finally
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            var stream = Interlocked.Exchange(ref _lockStream, null);
            if (stream is null)
            {
                return;
            }

            try
            {
                stream.Dispose();
            }
            finally
            {
                _store.ReleaseId(_id);
            }
        }
    }

    private FileStream OpenExclusiveLock(string id) =>
        new(LockFileOf(id), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    private bool TryAcquireExisting(string id, string entryDir, out FileStream? lockStream)
    {
        lockStream = null;
        lock (_sync)
        {
            if (!_activeLeases.Add(id))
            {
                return false;
            }
        }

        try
        {
            Directory.CreateDirectory(LocksDir);
            lockStream = OpenExclusiveLock(id);
            if (!Directory.Exists(entryDir))
            {
                lockStream.Dispose();
                lockStream = null;
                ReleaseId(id);
                return false;
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lockStream?.Dispose();
            lockStream = null;
            ReleaseId(id);
            return false;
        }
    }

    private bool IsLocked(string id)
    {
        lock (_sync)
        {
            if (_activeLeases.Contains(id))
            {
                return true;
            }
        }

        var lockPath = LockFileOf(id);
        if (!File.Exists(lockPath))
        {
            return false;
        }

        try
        {
            // Probe without DeleteOnClose so checking does not delete a file owned by another check.
            using var probe = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private void ReleaseId(string id)
    {
        lock (_sync)
        {
            _activeLeases.Remove(id);
        }
    }

    private string LocksDir => Path.Combine(folder, ".locks");
    private string LockFileOf(string id) => Path.Combine(LocksDir, id + ".lock");
    private string EntryDir(string id) => Path.Combine(folder, id);
    private static string PayloadOf(string entryDir) => Path.Combine(entryDir, "payload");
    private static string MetaOf(string entryDir) => Path.Combine(entryDir, "meta.json");

    private static bool IsValidId(string id) => Guid.TryParseExact(id, "N", out _);

    private static void ValidateId(string id)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException("Invalid quarantine id.", nameof(id));
        }
    }

    private static QuarantineEntry? LoadEntry(string entryDir)
    {
        var metaPath = MetaOf(entryDir);
        if (!File.Exists(metaPath))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<QuarantineEntry>(File.ReadAllText(metaPath), Options);
            return entry is { Id: not null, RuleId: not null, OriginalPath: not null, Sha256: not null, OriginalDaclSddl.Length: > 0, Bytes: >= 0 }
                && IsValidId(entry.Id)
                ? entry
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static long DirectoryBytes(DirectoryInfo dir)
    {
        long total = 0;
        try
        {
            foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                total += file.Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return total;
        }

        return total;
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenPCManager.Core.Clean;

public enum RestoreStatus { Restored, NotFound, TargetExists, TargetIsLink, Corrupted, ScopeBlocked, InProgress, Cancelled, Failed }

public sealed record QuarantineEntry(
    string Id, Guid OperationId, string RuleId, string OriginalPath, long Bytes,
    DateTime OriginalModifiedUtc, string Sha256, DateTimeOffset QuarantinedAt, DateTimeOffset ExpiresAt,
    string OriginalDaclSddl);

public sealed record RestoreResult(RestoreStatus Status, string? RestoredPath = null, string? Sha256 = null);

public sealed record PurgeResult(int RemovedEntries, long FreedBytes, bool Cancelled = false, int RemainingEntries = 0);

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
    private const string MarkerFileName = ".openpcmanager-quarantine";
    private static readonly byte[] MarkerBytes = "openpcmanager-quarantine-v1"u8.ToArray();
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

        IDisposable? rootPin = null;
        IDisposable? lockHandle = null;
        IDisposable? entryPin = null;
        try
        {
            if (restoreScope is not null && !restoreScope.Contains(folder))
            {
                throw new IOException("Quarantine directory is outside the allowed scope.");
            }

            rootPin = EnsureOwnedRoot(out _);
            lockHandle = restorer.TryAcquireVerifiedLock(LocksDir, id + ".lock", restoreScope, createLocksDir: true)
                ?? throw new IOException("Quarantine entry is already in use.");
            if (restoreScope is not null && !restoreScope.Contains(entryDir))
            {
                throw new IOException("Quarantine entry directory is outside the allowed scope.");
            }

            _restrictDirectory(entryDir);
            entryPin = restorer.PinVerifiedDirectory(entryDir, restoreScope, out _, forDelete: true)
                ?? throw new IOException("Quarantine entry directory is unsafe or outside the allowed scope.");
            return new QuarantineLease(this, id, entryDir, lockHandle, rootPin, entryPin);
        }
        catch
        {
            entryPin?.Dispose();
            lockHandle?.Dispose();
            rootPin?.Dispose();
            ReleaseId(id);
            throw;
        }
    }

    public void CommitMetadata(QuarantineEntry entry)
    {
        ValidateId(entry.Id);
        var entryDir = EntryDir(entry.Id);
        bool heldByLease;
        lock (_sync)
        {
            heldByLease = _activeLeases.Contains(entry.Id);
        }

        IDisposable? tempPin = null;
        try
        {
            if (!heldByLease)
            {
                tempPin = restorer.PinVerifiedDirectory(entryDir, restoreScope, out _)
                    ?? throw new IOException("Quarantine entry directory is unsafe or outside the allowed scope.");
            }

            var json = JsonSerializer.SerializeToUtf8Bytes(entry, Options);
            restorer.WriteVerifiedNewFile(MetaOf(entryDir), json, restoreScope);
        }
        finally
        {
            tempPin?.Dispose();
        }
    }

    public void Abort(string id)
    {
        if (!IsValidId(id))
        {
            return;
        }

        using var rootPin = restorer.PinVerifiedDirectory(folder, restoreScope, out _);
        if (rootPin is null || !HasVerifiedMarker())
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
            using var entryPin = restorer.PinVerifiedDirectory(entryDir, restoreScope, out _, forDelete: true);
            if (entryPin is not null)
            {
                // Keep the external lock handle and pinned DeleteAccess handle OPEN across deletion.
                DeleteEntryDir(entryDir, entryPin);
            }
        }
        finally
        {
            lockStream?.Dispose();
            ReleaseId(id);
        }
    }

    public IReadOnlyList<QuarantineEntry> List() => List(out _);

    public IReadOnlyList<QuarantineEntry> List(out bool hasUnreadable)
    {
        hasUnreadable = false;
        using var rootPin = PinRootOrThrow(out var missing);
        if (missing)
        {
            return [];
        }

        return ListPinned(out hasUnreadable);
    }

    public long TotalBytes()
    {
        using var rootPin = PinRootOrThrow(out var missing);
        if (missing)
        {
            return 0;
        }

        long total = 0;
        foreach (var entry in ListPinned(out _))
        {
            var payload = new FileInfo(PayloadOf(EntryDir(entry.Id)));
            if (payload.Exists)
            {
                total += payload.Length;
            }
        }

        return total;
    }

    private IReadOnlyList<QuarantineEntry> ListPinned(out bool hasUnreadable)
    {
        hasUnreadable = false;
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

            using var entryPin = restorer.PinVerifiedDirectory(dir.FullName, restoreScope, out _);
            if (entryPin is null)
            {
                hasUnreadable = true;
                continue;
            }

            var entry = LoadEntryPinned(dir.FullName);
            if (entry is null)
            {
                if (HasPayloadOrMetadata(dir.FullName))
                {
                    hasUnreadable = true;
                }

                continue;
            }

            var payloadPath = PayloadOf(dir.FullName);
            try
            {
                if (!File.Exists(payloadPath) || File.GetAttributes(payloadPath).HasFlag(FileAttributes.ReparsePoint))
                {
                    hasUnreadable = true;
                    continue;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                hasUnreadable = true;
                continue;
            }

            entries.Add(entry);
        }

        return entries.OrderByDescending(e => e.QuarantinedAt).ToList();
    }

    public RestoreResult Restore(ApprovedQuarantineRestore approval, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (approval.IsConsumed
            || clock.GetUtcNow() > approval.ExpiresAt
            || !ApprovalGate.IsValidQuarantineId(approval.EntryId))
        {
            throw new InvalidOperationException("The quarantine restore approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashEntryId(approval.EntryId);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.EntryHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The quarantine restore approval is no longer valid.");
        }

        return Restore(approval.EntryId, cancel);
    }

    public RestoreResult Restore(string id) => Restore(id, CancellationToken.None);

    public RestoreResult Restore(string id, CancellationToken cancel)
    {
        if (!IsValidId(id))
        {
            return new(RestoreStatus.NotFound);
        }

        using var rootPin = restorer.PinVerifiedDirectory(folder, restoreScope, out var missing);
        if (rootPin is null)
        {
            return missing ? new(RestoreStatus.NotFound) : new(RestoreStatus.ScopeBlocked);
        }

        if (!HasVerifiedMarker())
        {
            return new(RestoreStatus.ScopeBlocked);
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

        IDisposable? entryPin = null;
        try
        {
            entryPin = restorer.PinVerifiedDirectory(entryDir, restoreScope, out var entryMissing, forDelete: true);
            if (entryPin is null)
            {
                return entryMissing ? new(RestoreStatus.NotFound) : new(RestoreStatus.ScopeBlocked);
            }

            var payloadPath = PayloadOf(entryDir);
            if (LoadEntryPinned(entryDir) is not { } entry || !File.Exists(payloadPath))
            {
                return new(RestoreStatus.NotFound);
            }

            if (restoreScope is not null && !restoreScope.AllowsRestoreTarget(entry.OriginalPath))
            {
                return new(RestoreStatus.ScopeBlocked);
            }

            var result = restorer.RestoreVerified(
                payloadPath, entry.OriginalPath, entry.Sha256, entry.OriginalModifiedUtc, entry.OriginalDaclSddl, restoreScope, cancel);
            if (result.Status == RestoreStatus.Restored)
            {
                // Delete through the exact same pinned DeleteAccess handle: zero reopen window.
                DeleteEntryDir(entryDir, entryPin);
            }

            return result;
        }
        finally
        {
            entryPin?.Dispose();
            lockStream?.Dispose();
            ReleaseId(id);
        }
    }

    public PurgeResult PurgeExpired()
    {
        using var rootPin = PinRootOrThrow(out var missing);
        if (missing)
        {
            return new(0, 0);
        }

        var marker = restorer.ReadVerifiedFile(Path.Combine(folder, MarkerFileName), restoreScope, 64);
        if (marker is null || !marker.AsSpan().SequenceEqual(MarkerBytes))
        {
            return new(0, 0);
        }

        var root = new DirectoryInfo(folder);
        var now = clock.GetUtcNow();
        var removed = 0;
        long freed = 0;
        foreach (var dir in root.EnumerateDirectories())
        {
            if (!IsValidId(dir.Name) || !TryAcquireExisting(dir.Name, dir.FullName, out var lockStream))
            {
                continue;
            }

            IDisposable? entryPin = null;
            try
            {
                entryPin = restorer.PinVerifiedDirectory(dir.FullName, restoreScope, out _, forDelete: true);
                if (entryPin is null)
                {
                    continue;
                }

                var entry = LoadEntryPinned(dir.FullName);
                // Startup purge only deletes verified, metadata-matched entries past the 30-day retention.
                // Never auto-delete unowned, metadata-less or corrupted directories.
                if (entry is null || now <= entry.ExpiresAt)
                {
                    continue;
                }

                var payload = new FileInfo(PayloadOf(dir.FullName));
                var size = payload.Exists ? payload.Length : 0;

                // Delete through the exact same pinned DeleteAccess handle: zero reopen window.
                if (DeleteEntryDir(dir.FullName, entryPin))
                {
                    removed++;
                    freed += size;
                }
            }
            finally
            {
                entryPin?.Dispose();
                lockStream?.Dispose();
                ReleaseId(dir.Name);
            }
        }

        return new(removed, freed);
    }

    public PurgeResult Empty(ApprovedQuarantinePurge approval, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (approval.IsConsumed
            || clock.GetUtcNow() > approval.ExpiresAt
            || approval.EntryIds.Count == 0
            || approval.EntryIds.Any(id => !ApprovalGate.IsValidQuarantineId(id)))
        {
            throw new InvalidOperationException("The quarantine purge approval is no longer valid.");
        }

        var recomputedHash = ApprovalGate.HashEntryIds(approval.EntryIds);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(recomputedHash), Encoding.ASCII.GetBytes(approval.EntryIdsHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The quarantine purge approval is no longer valid.");
        }

        return Empty(approval.EntryIds, cancel);
    }

    public PurgeResult Empty() => Empty(ids: null, CancellationToken.None);

    public PurgeResult Empty(IReadOnlySet<string>? ids, CancellationToken cancel = default)
    {
        using var rootPin = PinRootOrThrow(out var missing);
        if (missing)
        {
            return new(0, 0);
        }

        List<string> candidates;
        if (ids is not null)
        {
            candidates = ids.Where(IsValidId).ToList();
        }
        else
        {
            candidates = new DirectoryInfo(folder)
                .EnumerateDirectories()
                .Select(d => d.Name)
                .Where(IsValidId)
                .ToList();
        }

        var removed = 0;
        var remaining = 0;
        var cancelled = false;
        long freed = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                for (var j = i; j < candidates.Count; j++)
                {
                    if (Directory.Exists(EntryDir(candidates[j])))
                    {
                        remaining++;
                    }
                }

                break;
            }

            var id = candidates[i];
            var entryDir = EntryDir(id);
            if (!Directory.Exists(entryDir))
            {
                continue;
            }

            if (!TryAcquireExisting(id, entryDir, out var lockStream))
            {
                remaining++;
                continue;
            }

            IDisposable? entryPin = null;
            try
            {
                entryPin = restorer.PinVerifiedDirectory(entryDir, restoreScope, out _, forDelete: true);
                if (entryPin is null)
                {
                    remaining++;
                    continue;
                }

                var entry = LoadEntryPinned(entryDir);
                // Targeted deletions confirmed by the user may remove only verified metadata-matched entries.
                if (ids is not null && entry is null)
                {
                    remaining++;
                    continue;
                }

                var payload = new FileInfo(PayloadOf(entryDir));
                long size;
                if (entry is not null)
                {
                    size = payload.Exists ? payload.Length : 0;
                }
                else if (restorer.MeasureVerifiedDirectoryBytes(entryDir, restoreScope) is { } measured)
                {
                    size = measured;
                }
                else
                {
                    remaining++;
                    continue;
                }

                // Delete through the exact same pinned DeleteAccess handle: zero reopen window.
                if (DeleteEntryDir(entryDir, entryPin))
                {
                    removed++;
                    freed += size;
                }
                else
                {
                    remaining++;
                }
            }
            finally
            {
                entryPin?.Dispose();
                lockStream?.Dispose();
                ReleaseId(id);
            }
        }

        return new(removed, freed, cancelled, remaining);
    }

    public sealed class QuarantineLease : IDisposable
    {
        private readonly QuarantineStore _store;
        private readonly string _id;
        private readonly string _entryDir;
        private IDisposable? _lockHandle;
        private IDisposable? _rootPin;
        private IDisposable? _entryPin;

        internal QuarantineLease(
            QuarantineStore store, string id, string entryDir,
            IDisposable lockHandle, IDisposable rootPin, IDisposable entryPin)
        {
            _store = store;
            _id = id;
            _entryDir = entryDir;
            _lockHandle = lockHandle;
            _rootPin = rootPin;
            _entryPin = entryPin;
        }

        public string PayloadPath => Path.Combine(_entryDir, "payload");

        /// <summary>Deletes the entry directory through its already-pinned DeleteAccess handle, then releases everything.</summary>
        public void AbortAndDispose()
        {
            if (Volatile.Read(ref _lockHandle) is null)
            {
                return;
            }

            try
            {
                _store.DeleteEntryDir(_entryDir, Volatile.Read(ref _entryPin));
            }
            finally
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            var lockHandle = Interlocked.Exchange(ref _lockHandle, null);
            var entryPin = Interlocked.Exchange(ref _entryPin, null);
            var rootPin = Interlocked.Exchange(ref _rootPin, null);
            if (lockHandle is null && entryPin is null && rootPin is null)
            {
                return;
            }

            try
            {
                entryPin?.Dispose();
                lockHandle?.Dispose();
                rootPin?.Dispose();
            }
            finally
            {
                _store.ReleaseId(_id);
            }
        }
    }

    private bool TryAcquireExisting(string id, string entryDir, out IDisposable? lockHandle)
    {
        lockHandle = null;
        lock (_sync)
        {
            if (!_activeLeases.Add(id))
            {
                return false;
            }
        }

        try
        {
            lockHandle = restorer.TryAcquireVerifiedLock(LocksDir, id + ".lock", restoreScope, createLocksDir: true);
            if (lockHandle is null)
            {
                ReleaseId(id);
                return false;
            }

            if (!Directory.Exists(entryDir))
            {
                lockHandle.Dispose();
                lockHandle = null;
                ReleaseId(id);
                return false;
            }

            return true;
        }
        catch
        {
            lockHandle?.Dispose();
            lockHandle = null;
            ReleaseId(id);
            throw;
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

        return restorer.IsVerifiedLockHeld(LocksDir, id + ".lock", restoreScope);
    }

    private void ReleaseId(string id)
    {
        lock (_sync)
        {
            _activeLeases.Remove(id);
        }
    }

    private string LocksDir => Path.Combine(folder, ".locks");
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

    private IDisposable EnsureOwnedRoot(out bool missing)
    {
        var existingPin = restorer.PinVerifiedDirectory(folder, restoreScope, out missing);
        if (existingPin is not null)
        {
            var markerPath = Path.Combine(folder, MarkerFileName);
            var marker = restorer.ReadVerifiedFile(markerPath, restoreScope, 64);
            if (marker is not null && marker.AsSpan().SequenceEqual(MarkerBytes))
            {
                existingPin.Dispose();
                // Always re-apply protected ACL even when marker matches, guarding against relaxed ACLs.
                _restrictDirectory(folder);
                return restorer.PinVerifiedDirectory(folder, restoreScope, out _)
                    ?? throw new IOException("Quarantine directory is unsafe or outside the allowed scope.");
            }

            if (Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).Any())
            {
                existingPin.Dispose();
                throw new IOException("Quarantine directory already exists and is not owned by openPCManager.");
            }

            existingPin.Dispose();
            _restrictDirectory(folder);
            var pin = restorer.PinVerifiedDirectory(folder, restoreScope, out _)
                ?? throw new IOException("Quarantine directory is unsafe or outside the allowed scope.");
            try
            {
                restorer.WriteVerifiedNewFile(markerPath, MarkerBytes, restoreScope);
                return pin;
            }
            catch
            {
                pin.Dispose();
                throw;
            }
        }

        if (!missing)
        {
            throw new IOException("Quarantine directory is unsafe or outside the allowed scope.");
        }

        _restrictDirectory(folder);
        var createdPin = restorer.PinVerifiedDirectory(folder, restoreScope, out _)
            ?? throw new IOException("Quarantine directory is unsafe or outside the allowed scope.");
        try
        {
            restorer.WriteVerifiedNewFile(Path.Combine(folder, MarkerFileName), MarkerBytes, restoreScope);
            return createdPin;
        }
        catch
        {
            createdPin.Dispose();
            throw;
        }
    }

    private bool HasVerifiedMarker()
    {
        var marker = restorer.ReadVerifiedFile(Path.Combine(folder, MarkerFileName), restoreScope, 64);
        return marker is not null && marker.AsSpan().SequenceEqual(MarkerBytes);
    }

    private IDisposable? PinRootOrThrow(out bool missing)
    {
        var pin = restorer.PinVerifiedDirectory(folder, restoreScope, out missing);
        if (pin is null && !missing)
        {
            throw new IOException("Quarantine directory is unsafe or outside the allowed scope.");
        }

        if (pin is not null && !HasVerifiedMarker())
        {
            pin.Dispose();
            throw new IOException("Quarantine directory is not owned by openPCManager.");
        }

        return pin;
    }

    private bool DeleteEntryDir(string entryDir, IDisposable? entryPin = null) =>
        restorer.DeleteVerifiedEntryDirectory(entryDir, restoreScope, entryPin);

    private QuarantineEntry? LoadEntryPinned(string entryDir)
    {
        try
        {
            var bytes = restorer.ReadVerifiedFile(MetaOf(entryDir), restoreScope);
            if (bytes is null)
            {
                return null;
            }

            var dirName = Path.GetFileName(entryDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var entry = JsonSerializer.Deserialize<QuarantineEntry>(bytes, Options);
            return entry is { Id: not null, RuleId: not null, OriginalPath: not null, Sha256: not null, OriginalDaclSddl.Length: > 0, Bytes: >= 0 }
                && IsValidId(entry.Id)
                && string.Equals(entry.Id, dirName, StringComparison.OrdinalIgnoreCase)
                ? entry
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool HasPayloadOrMetadata(string entryDir)
    {
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(entryDir, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("payload", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Fail closed: if we cannot inspect the directory, do not auto-delete it.
            return true;
        }
    }
}

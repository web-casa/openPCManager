using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Re-verifies every approved large/duplicate file right before delegating to the strict
/// Windows Recycle Bin mover. Logs intent and outcome to <see cref="OperationJournal"/>.
/// </summary>
public sealed class UserFileRecycleEngine(
    IFileReader reader,
    IRecycleBinMover mover,
    OperationJournal? journal,
    TimeProvider clock,
    CleanScope? testScope = null)
{
    public UserFileRecycleSummary Execute(
        ApprovedUserFileRecycle approval,
        CancellationToken cancel = default,
        IProgress<(int Done, int Total, string Name)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || approval.Targets.Count == 0)
        {
            throw new InvalidOperationException("The recycle approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashUserFileRecycleTargets(approval.Source, approval.Targets, approval.KeptCopies);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.TargetsHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The recycle approval is no longer valid.");
        }

        var operationId = Guid.NewGuid();
        var startedAt = clock.GetUtcNow();
        var planId = approval.Source == UserFileRecycleSource.LargeFile ? "recycle-largefile" : "recycle-duplicatefile";
        var ruleId = approval.Source == UserFileRecycleSource.LargeFile ? "large_files" : "duplicate_files";
        var firstPath = approval.Targets[0].FullPath;
        var freeBefore = mover.TryGetVolumeFreeBytes(firstPath);

        OperationJournalWriter? writer = null;
        var results = new List<RecycleFileResult>(approval.Targets.Count);
        var recycledBytes = 0L;
        var estimatedReclaimedBytes = 0L;
        var cancelled = false;

        try
        {
            if (journal is not null)
            {
                writer = journal.Begin(operationId, operationId, planId, startedAt, approval.Targets.Count, [ruleId], freeBefore);
            }

            for (var i = 0; i < approval.Targets.Count; i++)
            {
                var target = approval.Targets[i];
                var fileName = Path.GetFileName(target.FullPath);
                progress?.Report((i + 1, approval.Targets.Count, fileName));

                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                writer?.RecordIntent(i, ruleId, target.FullPath, CleanAction.Delete, target.ExpectedBytes);
                var result = ProcessOne(target, approval.Source, approval.KeptCopies, out var reclaim);
                results.Add(result);
                if (result.Outcome == RecycleFileOutcome.Recycled)
                {
                    recycledBytes += result.Bytes;
                    estimatedReclaimedBytes += reclaim;
                }

                writer?.RecordResult(i, ToFileCleanResult(ruleId, result));
            }
        }
        finally
        {
            var freeAfter = mover.TryGetVolumeFreeBytes(firstPath);
            if (writer is not null)
            {
                try
                {
                    writer.RecordFinish(clock.GetUtcNow(), cancelled, recycledBytes, estimatedReclaimedBytes, freeAfter);
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        return new UserFileRecycleSummary(
            operationId,
            approval.Source,
            startedAt,
            clock.GetUtcNow(),
            cancelled,
            results,
            recycledBytes,
            estimatedReclaimedBytes,
            freeBefore,
            mover.TryGetVolumeFreeBytes(firstPath));
    }

    private RecycleFileResult ProcessOne(
        UserFileRecycleTarget target,
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget> keptCopies,
        out long reclaimedBytes)
    {
        reclaimedBytes = 0;
        if (source == UserFileRecycleSource.DuplicateFile
            && !string.IsNullOrWhiteSpace(target.DuplicateGroupId)
            && keptCopies.Count > 0)
        {
            var groupKept = keptCopies.Where(k => string.Equals(k.DuplicateGroupId, target.DuplicateGroupId, StringComparison.Ordinal)).ToList();
            if (groupKept.Count == 0 || !HasVerifiedKeptCopy(groupKept))
            {
                return new(target.FullPath, RecycleFileOutcome.Skipped, RecycleFileReason.Modified, target.ExpectedBytes, 0);
            }
        }

        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(target.FullPath, out var normalized))
        {
            return new(target.FullPath, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath, target.ExpectedBytes, 0);
        }

        if (testScope is not null && !testScope.Contains(normalized))
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath, target.ExpectedBytes, 0);
        }

        if (mover.IsProtectedUserFilePath(normalized))
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath, target.ExpectedBytes, 0);
        }

        if (mover.HasReparsePointOnPath(normalized))
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.ReparsePoint, target.ExpectedBytes, 0);
        }

        if (mover.IsCloudOnly(normalized))
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.CloudOnly, target.ExpectedBytes, 0);
        }

        FileFacts facts;
        try
        {
            facts = reader.Identify(normalized);
        }
        catch (LinkedPathException)
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.ReparsePoint, target.ExpectedBytes, 0);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.Missing, target.ExpectedBytes, 0);
        }
        catch (UnauthorizedAccessException)
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.AccessDenied, target.ExpectedBytes, 0);
        }
        catch (IOException)
        {
            return new(normalized, RecycleFileOutcome.Failed, RecycleFileReason.Unreadable, target.ExpectedBytes, 0);
        }

        if (facts.Identity != target.ExpectedIdentity)
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.IdentityMismatch, target.ExpectedBytes, 0);
        }

        if (facts.Bytes != target.ExpectedBytes || facts.ModifiedUtc != target.ExpectedModifiedUtc)
        {
            return new(normalized, RecycleFileOutcome.Skipped, RecycleFileReason.Modified, target.ExpectedBytes, 0);
        }

        var outcome = mover.TryMoveVerifiedToRecycleBin(normalized, facts, out var reason);
        if (outcome == RecycleFileOutcome.Recycled)
        {
            // Only single-link files actually free space on the volume when emptied; multi-link files still have siblings.
            reclaimedBytes = facts.Links <= 1 ? target.ExpectedBytes : 0;
        }

        return new(normalized, outcome, reason, target.ExpectedBytes, reclaimedBytes);
    }

    private bool HasVerifiedKeptCopy(IReadOnlyList<UserFileRecycleTarget> groupKept)
    {
        foreach (var copy in groupKept)
        {
            if (!UserFileSafetyPolicy.TryNormalizeLocalPath(copy.FullPath, out var normalized))
            {
                continue;
            }

            if (mover.HasReparsePointOnPath(normalized) || mover.IsCloudOnly(normalized))
            {
                continue;
            }

            try
            {
                var facts = reader.Identify(normalized);
                if (facts.Identity == copy.ExpectedIdentity
                    && facts.Bytes == copy.ExpectedBytes
                    && facts.ModifiedUtc == copy.ExpectedModifiedUtc)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is LinkedPathException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                continue;
            }
        }

        return false;
    }

    private static FileCleanResult ToFileCleanResult(string ruleId, RecycleFileResult result)
    {
        var outcome = result.Outcome switch
        {
            RecycleFileOutcome.Recycled => CleanOutcome.Deleted,
            RecycleFileOutcome.Skipped => CleanOutcome.Skipped,
            RecycleFileOutcome.Cancelled => CleanOutcome.Cancelled,
            _ => CleanOutcome.Failed,
        };
        var reason = result.Reason switch
        {
            RecycleFileReason.None => CleanReason.None,
            RecycleFileReason.Missing => CleanReason.Vanished,
            RecycleFileReason.ProtectedPath => CleanReason.ScopeBlocked,
            RecycleFileReason.ReparsePoint => CleanReason.Link,
            RecycleFileReason.CloudOnly => CleanReason.CloudOnly,
            RecycleFileReason.IdentityMismatch or RecycleFileReason.Modified => CleanReason.Changed,
            RecycleFileReason.InUse => CleanReason.InUse,
            RecycleFileReason.AccessDenied => CleanReason.AccessDenied,
            RecycleFileReason.Cancelled => CleanReason.Cancelled,
            _ => CleanReason.Unreadable,
        };
        return new(ruleId, result.FullPath, CleanAction.Delete, outcome, reason, result.Bytes, result.ReclaimedBytes, null, null);
    }
}

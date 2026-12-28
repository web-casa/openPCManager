using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Core.Tidy;

/// <summary>
/// Executes approved moves of verified empty leaf directories and broken local <c>.lnk</c> shortcuts
/// strictly to the Windows Recycle Bin, logging every action to <see cref="OperationJournal"/>.
/// </summary>
public sealed class TidyRecycleEngine(
    IFileReader reader,
    IRecycleBinMover mover,
    IShortcutTargetResolver? shortcutResolver,
    OperationJournal? journal,
    TimeProvider clock,
    CleanScope? testScope = null,
    Func<string, bool>? targetExists = null)
{
    private readonly Func<string, bool> _targetExists = targetExists ?? (p => File.Exists(p) || Directory.Exists(p));

    public TidyRecycleSummary Execute(
        ApprovedTidyRecycle approval,
        CancellationToken cancel = default,
        IProgress<(int Done, int Total, string Name)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || approval.Targets.Count == 0)
        {
            throw new InvalidOperationException("The tidy recycle approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashTidyRecycleTargets(approval.Kind, approval.Targets);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.TargetsHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The tidy recycle approval is no longer valid.");
        }

        var operationId = Guid.NewGuid();
        var startedAt = clock.GetUtcNow();
        var ruleId = approval.Kind == TidyItemKind.EmptyDirectory ? "tidy.empty_dir" : "tidy.broken_shortcut";
        var firstPath = approval.Targets[0].FullPath;
        var freeBefore = mover.TryGetVolumeFreeBytes(firstPath);

        OperationJournalWriter? writer = null;
        var results = new List<TidyRecycleResult>(approval.Targets.Count);
        var cancelled = false;

        try
        {
            writer = journal?.Begin(operationId, operationId, "tidy-recycle", startedAt, approval.Targets.Count, [ruleId], freeBefore);
            for (var i = 0; i < approval.Targets.Count; i++)
            {
                var target = approval.Targets[i];
                var name = Path.GetFileName(target.FullPath);
                progress?.Report((i + 1, approval.Targets.Count, name));

                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                writer?.RecordIntent(i, ruleId, target.FullPath, CleanAction.Delete, target.ExpectedBytes);
                var result = ProcessOne(target, approval.Kind);
                results.Add(result);
                writer?.RecordResult(i, ToFileCleanResult(ruleId, result, target.ExpectedBytes));
            }
        }
        finally
        {
            var freeAfter = mover.TryGetVolumeFreeBytes(firstPath);
            if (writer is not null)
            {
                try
                {
                    writer.RecordFinish(clock.GetUtcNow(), cancelled, 0, 0, freeAfter);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
                {
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        return new TidyRecycleSummary(operationId, approval.Kind, startedAt, clock.GetUtcNow(), cancelled, results);
    }

    private TidyRecycleResult ProcessOne(TidyRecycleTarget target, TidyItemKind expectedKind)
    {
        if (target.Kind != expectedKind || !UserFileSafetyPolicy.TryNormalizeLocalPath(target.FullPath, out var normalized))
        {
            return new(target.FullPath, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath);
        }

        if (testScope is not null && !testScope.AllowsRestoreTarget(normalized))
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath);
        }

        if (mover.IsProtectedUserFilePath(normalized))
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath);
        }

        if (mover.HasReparsePointOnPath(normalized))
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ReparsePoint);
        }

        if (mover.IsCloudOnly(normalized))
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.CloudOnly);
        }

        if (expectedKind == TidyItemKind.EmptyDirectory)
        {
            var probe = reader.Probe(normalized);
            if (probe == RootState.ReparsePoint)
            {
                return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ReparsePoint);
            }

            if (probe != RootState.Directory)
            {
                return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Missing);
            }

            try
            {
                if (reader.List(normalized).Count != 0)
                {
                    return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Modified);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Unreadable);
            }

            var outcome = mover.TryMoveEmptyDirectoryToRecycleBin(normalized, out var dirReason);
            return new(normalized, target.Kind, outcome, dirReason);
        }

        // BrokenShortcut
        if (!normalized.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ProtectedPath);
        }

        FileFacts actual;
        try
        {
            actual = reader.Identify(normalized);
        }
        catch (LinkedPathException)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.ReparsePoint);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Missing);
        }
        catch (UnauthorizedAccessException)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.AccessDenied);
        }
        catch (IOException)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Unreadable);
        }

        if (target.ExpectedIdentity is not { } expectedId || actual.Identity != expectedId)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.IdentityMismatch);
        }

        var actualModified = new DateTimeOffset(DateTime.SpecifyKind(actual.ModifiedUtc, DateTimeKind.Utc));
        if (actual.Bytes != target.ExpectedBytes || actualModified != target.ExpectedModifiedUtc)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Modified);
        }

        if (shortcutResolver is null)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Unreadable);
        }

        try
        {
            var info = shortcutResolver.Resolve(normalized);
            if (!info.IsLocalPath || info.IsUnsupportedOrSpecial || string.IsNullOrWhiteSpace(info.TargetPath) || _targetExists(info.TargetPath))
            {
                return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Modified);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new(normalized, target.Kind, RecycleFileOutcome.Skipped, RecycleFileReason.Unreadable);
        }

        var lnkOutcome = mover.TryMoveVerifiedToRecycleBin(normalized, actual, out var lnkReason);
        return new(normalized, target.Kind, lnkOutcome, lnkReason);
    }

    private static FileCleanResult ToFileCleanResult(string ruleId, TidyRecycleResult result, long bytes)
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
            RecycleFileReason.ProtectedPath or RecycleFileReason.RecycleBinUnsupported => CleanReason.ScopeBlocked,
            RecycleFileReason.ReparsePoint => CleanReason.Link,
            RecycleFileReason.CloudOnly => CleanReason.CloudOnly,
            RecycleFileReason.IdentityMismatch or RecycleFileReason.Modified => CleanReason.Changed,
            RecycleFileReason.InUse => CleanReason.InUse,
            RecycleFileReason.AccessDenied => CleanReason.AccessDenied,
            RecycleFileReason.Cancelled => CleanReason.Cancelled,
            _ => CleanReason.Unreadable,
        };
        return new FileCleanResult(ruleId, result.FullPath, CleanAction.Delete, outcome, reason, bytes, 0, null, null);
    }
}

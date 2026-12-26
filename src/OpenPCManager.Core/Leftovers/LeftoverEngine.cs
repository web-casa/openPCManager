using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Leftovers;

/// <summary>
/// Executes approved current-user leftover removals and restorations.
/// Always re-verifies that the target is still missing, persists a full registry snapshot before
/// deleting (aborting immediately if backup fails), and restores exact original keys/values.
/// </summary>
public sealed class LeftoverEngine(
    ILeftoverReader reader, IUserLeftoverWriter writer, LeftoverBackupStore backups, TimeProvider clock)
{
    public LeftoverChangeSummary RemoveApproved(ApprovedLeftoverChange approval, CancellationToken cancel = default)
    {
        var startedAt = ValidateAndConsume(approval, expectRestore: false);
        var current = reader.ListAll().ToDictionary(i => i.Id, StringComparer.Ordinal);
        var results = new List<LeftoverChangeItemResult>(approval.ItemIds.Count);
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var id in approval.ItemIds)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            if (!current.TryGetValue(id, out var item))
            {
                skipped++;
                results.Add(new(id, id, LeftoverActionStatus.NotFound));
                continue;
            }

            var status = RemoveOne(item, startedAt);
            Tally(status, ref succeeded, ref skipped, ref failed);
            results.Add(new(item.Id, item.Name, status));
        }

        return new(startedAt, clock.GetUtcNow(), succeeded, skipped, failed, results);
    }

    public LeftoverChangeSummary RestoreApproved(ApprovedLeftoverChange approval, CancellationToken cancel = default)
    {
        var startedAt = ValidateAndConsume(approval, expectRestore: true);
        var results = new List<LeftoverChangeItemResult>(approval.ItemIds.Count);
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var id in approval.ItemIds)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            var status = RestoreOne(id);
            Tally(status, ref succeeded, ref skipped, ref failed);
            results.Add(new(id, id, status));
        }

        return new(startedAt, clock.GetUtcNow(), succeeded, skipped, failed, results);
    }

    private LeftoverActionStatus RemoveOne(LeftoverItem item, DateTimeOffset now)
    {
        if (item.Scope != LeftoverScope.CurrentUser || item.RequiresElevation
            || item.Kind is not LeftoverKind.ContextMenuCurrentUser and not LeftoverKind.StartupRunCurrentUser)
        {
            return LeftoverActionStatus.RequiresElevation;
        }

        if (LeftoverPolicy.IsProtectedTargetOrName(item.Name, item.MissingTarget, item.ServiceName ?? item.TaskPath))
        {
            return LeftoverActionStatus.Protected;
        }

        if (writer.VerifyTargetStillMissing(item) != TargetCheckOutcome.ConfirmedMissing)
        {
            return LeftoverActionStatus.TargetExistsNow;
        }

        try
        {
            if (item.Kind == LeftoverKind.ContextMenuCurrentUser)
            {
                if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(item.RegistrySubKey))
                {
                    return LeftoverActionStatus.Protected;
                }

                if (!writer.TrySnapshotKey(item.RegistrySubKey, out var keySnap) || keySnap is null)
                {
                    return LeftoverActionStatus.NotFound;
                }

                var created = false;
                try
                {
                    created = backups.SaveOriginalIfAbsent(new LeftoverBackupRecord(
                        item.Id, item.Name, item.Kind, item.Scope, item.Location, item.MissingTarget,
                        item.RegistryRoot, item.RegistrySubKey, null, keySnap, null, null, null, null, null, null,
                        now, now + LeftoverPolicy.Retention));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return LeftoverActionStatus.BackupFailed;
                }

                try
                {
                    writer.DeleteKeyTree(item.RegistrySubKey);
                }
                catch
                {
                    if (created)
                    {
                        TryDeleteBackup(item.Id);
                    }

                    throw;
                }

                return !writer.KeyExists(item.RegistrySubKey)
                    ? LeftoverActionStatus.Removed
                    : LeftoverActionStatus.VerifyFailed;
            }

            // StartupRunCurrentUser
            if (!LeftoverPolicy.IsSafeUserRunSubKey(item.RegistrySubKey) || string.IsNullOrEmpty(item.ValueName))
            {
                return LeftoverActionStatus.Protected;
            }

            if (!writer.TrySnapshotRunValue(item.RegistrySubKey, item.ValueName, out var valSnap) || valSnap is null)
            {
                return LeftoverActionStatus.NotFound;
            }

            var createdVal = false;
            try
            {
                createdVal = backups.SaveOriginalIfAbsent(new LeftoverBackupRecord(
                    item.Id, item.Name, item.Kind, item.Scope, item.Location, item.MissingTarget,
                    item.RegistryRoot, item.RegistrySubKey, item.ValueName, null, valSnap, null, null, null, null, null,
                    now, now + LeftoverPolicy.Retention));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return LeftoverActionStatus.BackupFailed;
            }

            try
            {
                writer.DeleteRunValue(item.RegistrySubKey, item.ValueName);
            }
            catch
            {
                if (createdVal)
                {
                    TryDeleteBackup(item.Id);
                }

                throw;
            }

            return !writer.RunValueExists(item.RegistrySubKey, item.ValueName)
                ? LeftoverActionStatus.Removed
                : LeftoverActionStatus.VerifyFailed;
        }
        catch (UnauthorizedAccessException)
        {
            return LeftoverActionStatus.AccessDenied;
        }
        catch (IOException)
        {
            return LeftoverActionStatus.Failed;
        }
    }

    private LeftoverActionStatus RestoreOne(string id)
    {
        var backup = backups.Load(id);
        if (backup is null)
        {
            return LeftoverActionStatus.NotFound;
        }

        if (backup.Scope != LeftoverScope.CurrentUser)
        {
            return LeftoverActionStatus.RequiresElevation;
        }

        try
        {
            if (backup.Kind == LeftoverKind.ContextMenuCurrentUser)
            {
                if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(backup.RegistrySubKey) || backup.KeySnapshot is null)
                {
                    return LeftoverActionStatus.Failed;
                }

                writer.RestoreKey(backup.RegistrySubKey, backup.KeySnapshot);
                if (!writer.KeyExists(backup.RegistrySubKey))
                {
                    return LeftoverActionStatus.VerifyFailed;
                }

                backups.Delete(id);
                return LeftoverActionStatus.Restored;
            }

            if (backup.Kind == LeftoverKind.StartupRunCurrentUser)
            {
                if (!LeftoverPolicy.IsSafeUserRunSubKey(backup.RegistrySubKey)
                    || string.IsNullOrEmpty(backup.ValueName)
                    || backup.ValueSnapshot is null)
                {
                    return LeftoverActionStatus.Failed;
                }

                writer.RestoreRunValue(backup.RegistrySubKey, backup.ValueSnapshot);
                if (!writer.RunValueExists(backup.RegistrySubKey, backup.ValueName))
                {
                    return LeftoverActionStatus.VerifyFailed;
                }

                backups.Delete(id);
                return LeftoverActionStatus.Restored;
            }

            return LeftoverActionStatus.RequiresElevation;
        }
        catch (UnauthorizedAccessException)
        {
            return LeftoverActionStatus.AccessDenied;
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException)
        {
            return LeftoverActionStatus.Failed;
        }
    }

    private DateTimeOffset ValidateAndConsume(ApprovedLeftoverChange approval, bool expectRestore)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || approval.IsRestore != expectRestore || approval.ItemIds.Count == 0)
        {
            throw new InvalidOperationException("The leftover change approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashLeftoverIds(approval.ItemIds, approval.IsRestore);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The leftover change approval is no longer valid.");
        }

        return now;
    }

    private void TryDeleteBackup(string id)
    {
        try
        {
            backups.Delete(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Tally(LeftoverActionStatus status, ref int succeeded, ref int skipped, ref int failed)
    {
        if (status is LeftoverActionStatus.Removed or LeftoverActionStatus.Disabled or LeftoverActionStatus.Restored or LeftoverActionStatus.AlreadyHandled)
        {
            succeeded++;
        }
        else if (status is LeftoverActionStatus.Protected or LeftoverActionStatus.RequiresElevation or LeftoverActionStatus.TargetExistsNow or LeftoverActionStatus.NotFound)
        {
            skipped++;
        }
        else
        {
            failed++;
        }
    }
}

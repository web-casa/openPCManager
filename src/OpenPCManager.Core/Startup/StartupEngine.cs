using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Startup;

/// <summary>
/// Executes approved current-user startup changes. Always saves original state before disabling
/// (aborts if backup fails), re-reads live state after writing, and restores exact prior state.
/// </summary>
public sealed class StartupEngine(
    IStartupReader reader, IStartupWriter writer, StartupBackupStore backups, TimeProvider clock)
{
    public StartupChangeSummary Execute(ApprovedStartupChange approval, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var startedAt = clock.GetUtcNow();
        if (approval.IsConsumed || startedAt > approval.ExpiresAt || approval.Changes.Count == 0)
        {
            throw new InvalidOperationException("The startup change approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashStartupChanges(approval.Changes);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.ChangesHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The startup change approval is no longer valid.");
        }

        var current = reader.ListAll().ToDictionary(e => e.Id, StringComparer.Ordinal);
        var results = new List<StartupChangeItemResult>(approval.Changes.Count);
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var req in approval.Changes)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            if (!current.TryGetValue(req.EntryId, out var entry))
            {
                skipped++;
                results.Add(new(req.EntryId, req.EntryId, req.TargetState, StartupChangeStatus.NotFound));
                continue;
            }

            var status = ApplyOne(entry, req.TargetState);
            if (status is StartupChangeStatus.Changed or StartupChangeStatus.Restored or StartupChangeStatus.AlreadyInState)
            {
                succeeded++;
            }
            else if (status is StartupChangeStatus.Protected or StartupChangeStatus.RequiresElevation or StartupChangeStatus.NotFound)
            {
                skipped++;
            }
            else
            {
                failed++;
            }

            results.Add(new(entry.Id, entry.Name, req.TargetState, status));
        }

        return new(startedAt, clock.GetUtcNow(), succeeded, skipped, failed, results);
    }

    private StartupChangeStatus ApplyOne(StartupEntry entry, StartupEntryState targetState)
    {
        if (entry.IsProtected)
        {
            return StartupChangeStatus.Protected;
        }

        if (entry.RequiresElevation || entry.Scope != StartupScope.CurrentUser)
        {
            return StartupChangeStatus.RequiresElevation;
        }

        if (entry.State == targetState)
        {
            return StartupChangeStatus.AlreadyInState;
        }

        return targetState == StartupEntryState.Disabled
            ? Disable(entry)
            : EnableOrRestore(entry);
    }

    private StartupChangeStatus Disable(StartupEntry entry)
    {
        var now = clock.GetUtcNow();
        try
        {
            if (StartupPolicy.IsRegistryOrFolder(entry.Source))
            {
                var hadPrior = writer.TryReadApprovedBytes(entry.Source, entry.ValueName, out var priorBytes);
                try
                {
                    backups.SaveOriginalIfAbsent(new StartupBackupRecord(
                        entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, null,
                        hadPrior, priorBytes is not null ? Convert.ToBase64String(priorBytes) : null, null, now));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return StartupChangeStatus.BackupFailed;
                }

                writer.WriteApprovedBytes(entry.Source, entry.ValueName, StartupPolicy.BuildDisabledApprovedBytes(now));
                writer.TryReadApprovedBytes(entry.Source, entry.ValueName, out var readBack);
                return StartupPolicy.ParseApprovedState(readBack) == StartupEntryState.Disabled
                    ? StartupChangeStatus.Changed
                    : StartupChangeStatus.VerifyFailed;
            }

            if (entry.Source == StartupSourceKind.ScheduledTaskCurrentUser && !string.IsNullOrEmpty(entry.TaskPath))
            {
                var hasTask = writer.TryReadTaskEnabled(entry.TaskPath, out var priorEnabled);
                if (!hasTask)
                {
                    return StartupChangeStatus.NotFound;
                }

                try
                {
                    backups.SaveOriginalIfAbsent(new StartupBackupRecord(
                        entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, entry.TaskPath,
                        false, null, priorEnabled, now));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return StartupChangeStatus.BackupFailed;
                }

                writer.WriteTaskEnabled(entry.TaskPath, false);
                return writer.TryReadTaskEnabled(entry.TaskPath, out var readBack) && !readBack
                    ? StartupChangeStatus.Changed
                    : StartupChangeStatus.VerifyFailed;
            }

            return StartupChangeStatus.RequiresElevation;
        }
        catch (UnauthorizedAccessException)
        {
            return StartupChangeStatus.AccessDenied;
        }
        catch (IOException)
        {
            return StartupChangeStatus.Failed;
        }
    }

    private StartupChangeStatus EnableOrRestore(StartupEntry entry)
    {
        var backup = backups.Load(entry.Id);
        try
        {
            if (StartupPolicy.IsRegistryOrFolder(entry.Source))
            {
                byte[]? restoreBytes = backup is not null
                    ? (backup.HadPriorApprovedValue && backup.PriorApprovedBase64 is not null
                        ? Convert.FromBase64String(backup.PriorApprovedBase64)
                        : null)
                    : StartupPolicy.BuildEnabledApprovedBytes();
                writer.WriteApprovedBytes(entry.Source, entry.ValueName, restoreBytes);
                writer.TryReadApprovedBytes(entry.Source, entry.ValueName, out var readBack);
                var expectedState = backup is not null ? StartupPolicy.ParseApprovedState(restoreBytes) : StartupEntryState.Enabled;
                if (StartupPolicy.ParseApprovedState(readBack) != expectedState)
                {
                    return StartupChangeStatus.VerifyFailed;
                }

                if (backup is not null)
                {
                    backups.Delete(entry.Id);
                    return StartupChangeStatus.Restored;
                }

                return StartupChangeStatus.Changed;
            }

            if (entry.Source == StartupSourceKind.ScheduledTaskCurrentUser && !string.IsNullOrEmpty(entry.TaskPath))
            {
                var targetEnabled = backup?.PriorTaskEnabled ?? true;
                writer.WriteTaskEnabled(entry.TaskPath, targetEnabled);
                if (!writer.TryReadTaskEnabled(entry.TaskPath, out var readBack) || readBack != targetEnabled)
                {
                    return StartupChangeStatus.VerifyFailed;
                }

                if (backup is not null)
                {
                    backups.Delete(entry.Id);
                    return StartupChangeStatus.Restored;
                }

                return StartupChangeStatus.Changed;
            }

            return StartupChangeStatus.RequiresElevation;
        }
        catch (UnauthorizedAccessException)
        {
            return StartupChangeStatus.AccessDenied;
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            return StartupChangeStatus.Failed;
        }
    }
}

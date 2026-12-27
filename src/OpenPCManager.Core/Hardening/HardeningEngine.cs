using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Hardening;

/// <summary>Executes approved current-user hardening changes with backup-before-write and read-back verification.</summary>
public sealed class HardeningEngine(IUserHardeningWriter writer, HardeningBackupStore backups, TimeProvider clock)
{
    public HardeningChangeResult ExecuteUserChange(ApprovedHardeningChange approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt)
        {
            throw new InvalidOperationException("The hardening approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashHardeningChange(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The hardening approval is no longer valid.");
        }

        var req = approval.Request;
        if (!HardeningCatalog.IsUserItem(req.Id))
        {
            return new(req.Id, HardeningActionStatus.RequiresInstalledBuild, "Not a current-user hardening item.");
        }

        try
        {
            if (!req.Restore)
            {
                if (!writer.TryReadUserDword(req.Id, out var hadPrior, out var priorValue))
                {
                    return new(req.Id, HardeningActionStatus.Failed, "Could not read current registry value.");
                }

                if (HardeningCatalog.IsHardenedRawValue(req.Id, hadPrior, priorValue))
                {
                    return new(req.Id, HardeningActionStatus.AlreadyInState);
                }

                bool createdBackup;
                try
                {
                    createdBackup = backups.SaveOriginalIfAbsent(new HardeningBackupRecord(
                        req.Id, HardeningScope.CurrentUser, hadPrior, priorValue, now));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new(req.Id, HardeningActionStatus.BackupFailed, e.Message);
                }

                var target = HardeningCatalog.TargetDwordFor(req.Id);
                try
                {
                    writer.WriteUserDword(req.Id, target);
                }
                catch
                {
                    if (createdBackup
                        && writer.TryReadUserDword(req.Id, out var checkHad, out var checkVal)
                        && checkHad == hadPrior
                        && (!hadPrior || checkVal == priorValue))
                    {
                        TryDeleteBackup(req.Id);
                    }

                    throw;
                }

                if (!writer.TryReadUserDword(req.Id, out var afterHad, out var afterValue)
                    || !afterHad
                    || afterValue != target)
                {
                    if (createdBackup
                        && writer.TryReadUserDword(req.Id, out var verifyHad, out var verifyVal)
                        && verifyHad == hadPrior
                        && (!hadPrior || verifyVal == priorValue))
                    {
                        TryDeleteBackup(req.Id);
                    }

                    return new(req.Id, HardeningActionStatus.VerifyFailed);
                }

                return new(req.Id, HardeningActionStatus.Applied);
            }

            var backup = backups.Load(req.Id);
            if (backup is null || backup.Scope != HardeningScope.CurrentUser)
            {
                return new(req.Id, HardeningActionStatus.Failed, "No backup exists for this hardening item.");
            }

            int? restoreVal = backup.HadPriorValue ? backup.PriorDwordValue : null;
            writer.WriteUserDword(req.Id, restoreVal);
            if (!writer.TryReadUserDword(req.Id, out var restoredHad, out var restoredValue)
                || restoredHad != backup.HadPriorValue
                || (backup.HadPriorValue && restoredValue != backup.PriorDwordValue))
            {
                return new(req.Id, HardeningActionStatus.VerifyFailed);
            }

            TryDeleteBackup(req.Id);
            return new(req.Id, HardeningActionStatus.Restored);
        }
        catch (UnauthorizedAccessException)
        {
            return new(req.Id, HardeningActionStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException)
        {
            return new(req.Id, HardeningActionStatus.Failed, e.Message);
        }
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
}

using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.ContextMenu;

/// <summary>Executes approved current-user context-menu disable/enable operations using <c>LegacyDisable</c>.</summary>
public sealed class ContextMenuEngine(IUserContextMenuWriter writer, ContextMenuBackupStore backups, TimeProvider clock)
{
    public ContextMenuChangeResult ExecuteUserChange(ApprovedContextMenuChange approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt)
        {
            throw new InvalidOperationException("The context-menu approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashContextMenuChange(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The context-menu approval is no longer valid.");
        }

        var req = approval.Request;
        if (req.Scope != ContextMenuScope.CurrentUser)
        {
            return new(req.Id, req.RegistrySubKey, ContextMenuActionStatus.RequiresInstalledBuild);
        }

        if (!ContextMenuPolicy.IsSafeSubKey(req.RegistrySubKey)
            || req.Id != ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, req.RegistrySubKey))
        {
            return new(req.Id, req.RegistrySubKey, ContextMenuActionStatus.Failed, "Invalid registry subkey.");
        }

        try
        {
            if (!writer.TryReadEntry(req.RegistrySubKey, out var verb, out var display, out var command, out var hadLegacy, out var kind, out var base64))
            {
                return new(req.Id, req.RegistrySubKey, ContextMenuActionStatus.NotFound);
            }

            if (ContextMenuPolicy.IsProtected(verb, display, command))
            {
                return new(req.Id, display, ContextMenuActionStatus.Protected);
            }

            if (req.Disable)
            {
                if (hadLegacy)
                {
                    return new(req.Id, display, ContextMenuActionStatus.AlreadyInState);
                }

                bool createdBackup;
                try
                {
                    createdBackup = backups.SaveOriginalIfAbsent(new ContextMenuBackupRecord(
                        req.Id, display, ContextMenuScope.CurrentUser, req.RegistrySubKey, hadLegacy, kind, base64, now));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new(req.Id, display, ContextMenuActionStatus.BackupFailed, e.Message);
                }

                try
                {
                    writer.WriteLegacyDisable(req.RegistrySubKey, setEmpty: true);
                }
                catch
                {
                    if (createdBackup
                        && writer.TryReadEntry(req.RegistrySubKey, out _, out _, out _, out var checkHad, out _, out _)
                        && !checkHad)
                    {
                        TryDeleteBackup(req.Id);
                    }

                    throw;
                }

                if (!writer.TryReadEntry(req.RegistrySubKey, out _, out _, out _, out var afterHad, out _, out _) || !afterHad)
                {
                    // Only discard the backup when read-back positively confirms LegacyDisable is still absent.
                    if (createdBackup
                        && writer.TryReadEntry(req.RegistrySubKey, out _, out _, out _, out var confirmHad, out _, out _)
                        && !confirmHad)
                    {
                        TryDeleteBackup(req.Id);
                    }

                    return new(req.Id, display, ContextMenuActionStatus.VerifyFailed);
                }

                return new(req.Id, display, ContextMenuActionStatus.Disabled);
            }

            var backup = backups.Load(req.Id);
            if (!hadLegacy && (backup is null || !backup.PriorHadLegacyDisable))
            {
                TryDeleteBackup(req.Id);
                return new(req.Id, display, ContextMenuActionStatus.AlreadyInState);
            }

            if (backup is { PriorHadLegacyDisable: true })
            {
                if (string.IsNullOrEmpty(backup.PriorValueKind) || backup.PriorValueBase64 is null)
                {
                    return new(req.Id, display, ContextMenuActionStatus.Failed, "Backup is missing original LegacyDisable value metadata.");
                }

                writer.WriteLegacyDisable(req.RegistrySubKey, setEmpty: false, backup.PriorValueKind, backup.PriorValueBase64);
                if (!writer.TryReadEntry(req.RegistrySubKey, out _, out _, out _, out var restoredHad, out var restoredKind, out var restoredBase64)
                    || !restoredHad
                    || !string.Equals(restoredKind, backup.PriorValueKind, StringComparison.Ordinal)
                    || !string.Equals(restoredBase64, backup.PriorValueBase64, StringComparison.Ordinal))
                {
                    return new(req.Id, display, ContextMenuActionStatus.VerifyFailed);
                }
            }
            else
            {
                writer.WriteLegacyDisable(req.RegistrySubKey, setEmpty: false);
                if (!writer.TryReadEntry(req.RegistrySubKey, out _, out _, out _, out var restoredHad, out _, out _)
                    || restoredHad)
                {
                    return new(req.Id, display, ContextMenuActionStatus.VerifyFailed);
                }
            }

            TryDeleteBackup(req.Id);
            return new(req.Id, display, ContextMenuActionStatus.Enabled);
        }
        catch (UnauthorizedAccessException)
        {
            return new(req.Id, req.RegistrySubKey, ContextMenuActionStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            return new(req.Id, req.RegistrySubKey, ContextMenuActionStatus.Failed, e.Message);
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

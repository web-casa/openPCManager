using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Core.Helper;

/// <summary>
/// Coordinates approved privileged helper operations with local backup-before-write guarantees.
/// Never invokes the helper when unavailable (e.g. portable builds) or when backup fails.
/// </summary>
public sealed class HelperEngine
{
    private readonly IHelperTransport _transport;
    private readonly StartupBackupStore? _startupBackups;
    private readonly TimeProvider _clock;

    public HelperEngine(
        IHelperTransport transport,
        DefenderPuaBackupStore? puaBackups,
        StartupBackupStore? startupBackups,
        TimeProvider clock)
    {
        _transport = transport;
        _ = puaBackups;
        _startupBackups = startupBackups;
        _clock = clock;
    }

    public bool IsAvailable => _transport.IsAvailable;

    public HelperResponse ExecutePuaChange(
        ApprovedHelperAction approval, ProtectionMode? currentObservedMode, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        _ = currentObservedMode;
        var request = approval.Request;
        if (request.Operation is not HelperOperation.EnableDefenderPua and not HelperOperation.RestoreDefenderPua)
        {
            return new(HelperStatus.Rejected, "Expected a Defender PUA operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        // Authoritative Defender PUA backup, verification, and cleanup live inside the elevated helper
        // under %ProgramData%\openPCManager\pua-backup so standard users cannot forge restore state.
        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteMachineStartupChange(
        ApprovedHelperAction approval,
        StartupEntry entry,
        Func<StartupSourceKind, string, (bool HadValue, byte[]? Bytes)> readMachineApproved,
        Func<string, (bool Exists, bool Enabled)> readTaskEnabled,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(readMachineApproved);
        ArgumentNullException.ThrowIfNull(readTaskEnabled);

        var now = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not HelperOperation.DisableMachineStartup and not HelperOperation.RestoreMachineStartup)
        {
            return new(HelperStatus.Rejected, "Expected a machine startup operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        if (!MatchesRequestTarget(request, entry))
        {
            return new(HelperStatus.Rejected, "Target startup entry does not match approved helper request.");
        }

        if (request.Operation == HelperOperation.DisableMachineStartup)
        {
            if (_startupBackups is null)
            {
                return new(HelperStatus.Failed, "Startup backup store is unavailable.");
            }

            var createdBackup = false;
            try
            {
                if (StartupPolicy.IsMachineRegistryOrFolder(entry.Source))
                {
                    var (hadValue, priorBytes) = readMachineApproved(entry.Source, entry.ValueName);
                    createdBackup = _startupBackups.SaveOriginalIfAbsent(new StartupBackupRecord(
                        entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, null,
                        hadValue, priorBytes is not null ? Convert.ToBase64String(priorBytes) : null, null, now));
                }
                else if (entry.Source == StartupSourceKind.ScheduledTaskMachine && !string.IsNullOrEmpty(entry.TaskPath))
                {
                    var (exists, priorEnabled) = readTaskEnabled(entry.TaskPath);
                    if (!exists)
                    {
                        return new(HelperStatus.NotFound);
                    }

                    createdBackup = _startupBackups.SaveOriginalIfAbsent(new StartupBackupRecord(
                        entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, entry.TaskPath,
                        false, null, priorEnabled, now));
                }
                else
                {
                    return new(HelperStatus.Rejected, "Unsupported startup source.");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(HelperStatus.Failed, "Backup failed.");
            }

            var response = _transport.Send(request, cancel);
            if (createdBackup && response.Status != HelperStatus.Succeeded)
            {
                TryDeleteStartupBackup(entry.Id);
            }

            return response;
        }

        var restoreResponse = _transport.Send(request, cancel);
        if (restoreResponse.Status is HelperStatus.Succeeded or HelperStatus.AlreadyInState)
        {
            TryDeleteStartupBackup(entry.Id);
        }

        return restoreResponse;
    }

    public HelperResponse ExecuteLeftoverHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (
            HelperOperation.RemoveMachineLeftover
            or HelperOperation.RestoreMachineLeftover
            or HelperOperation.DisableBrokenService
            or HelperOperation.RestoreServiceStart))
        {
            return new(HelperStatus.Rejected, "Expected a machine leftover or service helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        // Authoritative machine leftover and service backups live inside the elevated helper under
        // %ProgramData%\openPCManager\leftover-backups so standard users cannot forge restore state.
        return _transport.Send(request, cancel);
    }

    private static bool MatchesRequestTarget(HelperRequest request, StartupEntry entry)
    {
        if (entry.Scope != StartupScope.Machine || entry.Source != request.StartupSource)
        {
            return false;
        }

        return StartupPolicy.IsMachineRegistryOrFolder(entry.Source)
            ? string.Equals(entry.ValueName, request.ValueName, StringComparison.OrdinalIgnoreCase)
            : string.Equals(entry.TaskPath, request.TaskPath, StringComparison.OrdinalIgnoreCase);
    }

    private DateTimeOffset ValidateAndConsume(ApprovedHelperAction approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = _clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || !approval.Request.Validate(out _))
        {
            throw new InvalidOperationException("The helper action approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashHelperRequest(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The helper action approval is no longer valid.");
        }

        return now;
    }

    private void TryDeleteStartupBackup(string entryId)
    {
        try
        {
            _startupBackups?.Delete(entryId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

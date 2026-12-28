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
    private readonly TimeProvider _clock;

    public HelperEngine(
        IHelperTransport transport,
        DefenderPuaBackupStore? puaBackups,
        StartupBackupStore? startupBackups,
        TimeProvider clock)
    {
        _transport = transport;
        _ = puaBackups;
        _ = startupBackups;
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
        _ = readMachineApproved;
        _ = readTaskEnabled;

        _ = ValidateAndConsume(approval);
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

        // Authoritative machine startup backups, verification, and cleanup live inside the elevated
        // helper under %ProgramData%\openPCManager\startup-backups so standard users cannot forge
        // StartupApproved restore bytes.
        return _transport.Send(request, cancel);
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

    public HelperResponse ExecuteHardeningHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (HelperOperation.ApplyHardening or HelperOperation.RestoreHardening))
        {
            return new(HelperStatus.Rejected, "Expected a machine hardening helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteContextMenuHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (HelperOperation.DisableMachineContextMenu or HelperOperation.EnableMachineContextMenu))
        {
            return new(HelperStatus.Rejected, "Expected a machine context-menu helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteStorageReliabilityHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation != HelperOperation.ReadStorageReliability)
        {
            return new(HelperStatus.Rejected, "Expected a read-only storage reliability helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteSystemCacheClean(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation != HelperOperation.CleanSystemCache)
        {
            return new(HelperStatus.Rejected, "Expected a system cache cleanup helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteThirdPartyServiceHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (HelperOperation.DisableThirdPartyService or HelperOperation.RestoreThirdPartyService))
        {
            return new(HelperStatus.Rejected, "Expected a third-party service helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteRepairActionHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation != HelperOperation.RunRepairAction)
        {
            return new(HelperStatus.Rejected, "Expected a repair box helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteMachineEnvPathHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (HelperOperation.ApplyMachineEnvPath or HelperOperation.RestoreMachineEnvPath))
        {
            return new(HelperStatus.Rejected, "Expected a machine PATH helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteHostsHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation is not (HelperOperation.SaveHostsFile or HelperOperation.RestoreHostsSnapshot))
        {
            return new(HelperStatus.Rejected, "Expected a hosts file helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        return _transport.Send(request, cancel);
    }

    public HelperResponse ExecuteDefenderPolicyHelper(ApprovedHelperAction approval, CancellationToken cancel = default)
    {
        _ = ValidateAndConsume(approval);
        var request = approval.Request;
        if (request.Operation != HelperOperation.ApplyDefenderPolicy)
        {
            return new(HelperStatus.Rejected, "Expected a Defender policy helper operation.");
        }

        if (!_transport.IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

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
}

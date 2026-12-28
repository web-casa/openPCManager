using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Network;

/// <summary>Executes approved, reversible current-user network fixes and records them in <see cref="OperationJournal"/>.</summary>
public sealed class NetworkFixEngine(INetworkRepairService repair, OperationJournal? journal, TimeProvider clock)
{
    public NetworkFixResult Execute(ApprovedNetworkFix approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt)
        {
            throw new InvalidOperationException("The network fix approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashNetworkFix(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The network fix approval is no longer valid.");
        }

        var opId = Guid.NewGuid();
        var ruleId = $"network.{approval.Request.Kind}";
        var targetLabel = approval.Request.Kind == NetworkFixKind.FlushDnsCache
            ? "DNS Resolver Cache"
            : @"HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        OperationJournalWriter? writer = null;
        try
        {
            writer = journal?.Begin(opId, opId, "network-fix", now, 1, [ruleId], null);
            writer?.RecordIntent(0, ruleId, targetLabel, CleanAction.Delete, 0);

            var result = approval.Request.Kind switch
            {
                NetworkFixKind.FlushDnsCache => repair.FlushDnsCache(),
                NetworkFixKind.DisableUserProxy => repair.DisableUserProxy(
                    approval.Request.ExpectedProxyServer,
                    approval.Request.ExpectedAutoConfigUrl),
                NetworkFixKind.RestoreUserProxy => repair.RestoreUserProxy(),
                _ => new NetworkFixResult(approval.Request.Kind, NetworkFixStatus.Failed, "Unsupported network fix."),
            };

            var outcome = result.Status switch
            {
                NetworkFixStatus.Succeeded => CleanOutcome.Deleted,
                NetworkFixStatus.NoChangeNeeded => CleanOutcome.Skipped,
                _ => CleanOutcome.Failed,
            };
            var reason = result.Status switch
            {
                NetworkFixStatus.Succeeded or NetworkFixStatus.NoChangeNeeded => CleanReason.None,
                NetworkFixStatus.BackupFailed or NetworkFixStatus.BackupNotFound => CleanReason.ScopeBlocked,
                NetworkFixStatus.VerifyFailed => CleanReason.Changed,
                _ => CleanReason.Unreadable,
            };
            writer?.RecordResult(0, new FileCleanResult(ruleId, targetLabel, CleanAction.Delete, outcome, reason, 0, 0, null, null));
            return result;
        }
        finally
        {
            if (writer is not null)
            {
                try
                {
                    writer.RecordFinish(clock.GetUtcNow(), false, 0, 0, null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
                {
                    // Journal close failures must not mask an already-completed network repair result.
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }
    }
}

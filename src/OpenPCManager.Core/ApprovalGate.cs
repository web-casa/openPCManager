using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Tidy;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Core;

/// <summary>
/// A one-time capability minted exclusively by <see cref="ApprovalGate"/> for a bound plan and
/// snapshot. Any change to the plan, snapshot or clock invalidates it.
/// </summary>
public sealed class ApprovedExecution
{
    private int _consumed;

    internal ApprovedExecution(
        OperationPlan plan, ScanSnapshot snapshot, string planHash, string snapshotHash,
        DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Plan = plan;
        Snapshot = snapshot;
        PlanHash = planHash;
        SnapshotHash = snapshotHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public OperationPlan Plan { get; }
    public ScanSnapshot Snapshot { get; }
    public string PlanHash { get; }
    public string SnapshotHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to purge specific quarantine IDs.</summary>
public sealed class ApprovedQuarantinePurge
{
    private readonly FrozenSet<string> _entryIds;
    private int _consumed;

    internal ApprovedQuarantinePurge(
        FrozenSet<string> entryIds, string entryIdsHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        _entryIds = entryIds;
        EntryIdsHash = entryIdsHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public IReadOnlySet<string> EntryIds => _entryIds;
    public string EntryIdsHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to restore one quarantine entry.</summary>
public sealed class ApprovedQuarantineRestore
{
    private int _consumed;

    internal ApprovedQuarantineRestore(string entryId, string entryHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        EntryId = entryId;
        EntryHash = entryHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public string EntryId { get; }
    public string EntryHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to gracefully close specific user processes.</summary>
public sealed class ApprovedProcessClose
{
    private readonly ReadOnlyCollection<ProcessTarget> _targets;
    private int _consumed;

    internal ApprovedProcessClose(
        ReadOnlyCollection<ProcessTarget> targets, string targetsHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        _targets = targets;
        TargetsHash = targetsHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public IReadOnlyList<ProcessTarget> Targets => _targets;
    public string TargetsHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to change specific current-user startup entries.</summary>
public sealed class ApprovedStartupChange
{
    private readonly ReadOnlyCollection<StartupChangeRequest> _changes;
    private int _consumed;

    internal ApprovedStartupChange(
        ReadOnlyCollection<StartupChangeRequest> changes, string changesHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        _changes = changes;
        ChangesHash = changesHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public IReadOnlyList<StartupChangeRequest> Changes => _changes;
    public string ChangesHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> for a fixed privileged helper operation.</summary>
public sealed class ApprovedHelperAction
{
    private int _consumed;

    internal ApprovedHelperAction(HelperRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public HelperRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to recycle verified empty dirs or broken shortcuts.</summary>
public sealed class ApprovedTidyRecycle
{
    private readonly ReadOnlyCollection<TidyRecycleTarget> _targets;
    private int _consumed;

    internal ApprovedTidyRecycle(
        TidyItemKind kind,
        ReadOnlyCollection<TidyRecycleTarget> targets,
        string targetsHash,
        DateTimeOffset approvedAt,
        DateTimeOffset expiresAt)
    {
        Kind = kind;
        _targets = targets;
        TargetsHash = targetsHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public TidyItemKind Kind { get; }
    public IReadOnlyList<TidyRecycleTarget> Targets => _targets;
    public string TargetsHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to launch one vendor uninstaller.</summary>
public sealed class ApprovedUninstall
{
    private int _consumed;

    internal ApprovedUninstall(
        string appId, string appName, string expectedCommandOrPackage, string requestHash,
        DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        AppId = appId;
        AppName = appName;
        ExpectedCommandOrPackage = expectedCommandOrPackage;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public string AppId { get; }
    public string AppName { get; }
    public string ExpectedCommandOrPackage { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to remove or restore specific leftovers.</summary>
public sealed class ApprovedLeftoverChange
{
    private readonly ReadOnlyCollection<string> _itemIds;
    private int _consumed;

    internal ApprovedLeftoverChange(
        ReadOnlyCollection<string> itemIds, bool isRestore, string requestHash,
        DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        _itemIds = itemIds;
        IsRestore = isRestore;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public IReadOnlyList<string> ItemIds => _itemIds;
    public bool IsRestore { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to add or remove a popup blocking rule.</summary>
public sealed class ApprovedPopupRuleChange
{
    private int _consumed;

    internal ApprovedPopupRuleChange(
        PopupRuleChangeRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public PopupRuleChangeRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to apply or restore a user hardening setting.</summary>
public sealed class ApprovedHardeningChange
{
    private int _consumed;

    internal ApprovedHardeningChange(
        HardeningChangeRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public HardeningChangeRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to disable or enable a user context-menu entry.</summary>
public sealed class ApprovedContextMenuChange
{
    private int _consumed;

    internal ApprovedContextMenuChange(
        ContextMenuChangeRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public ContextMenuChangeRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to recycle specific large or duplicate files.</summary>
public sealed class ApprovedUserFileRecycle
{
    private readonly ReadOnlyCollection<UserFileRecycleTarget> _targets;
    private int _consumed;

    internal ApprovedUserFileRecycle(
        UserFileRecycleSource source,
        ReadOnlyCollection<UserFileRecycleTarget> targets,
        string targetsHash,
        DateTimeOffset approvedAt,
        DateTimeOffset expiresAt,
        ReadOnlyCollection<UserFileRecycleTarget>? keptCopies = null)
    {
        Source = source;
        _targets = targets;
        KeptCopies = keptCopies ?? ReadOnlyCollection<UserFileRecycleTarget>.Empty;
        TargetsHash = targetsHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public UserFileRecycleSource Source { get; }
    public IReadOnlyList<UserFileRecycleTarget> Targets => _targets;
    public IReadOnlyList<UserFileRecycleTarget> KeptCopies { get; }
    public string TargetsHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> for a reversible current-user network fix.</summary>
public sealed class ApprovedNetworkFix
{
    private int _consumed;

    internal ApprovedNetworkFix(NetworkFixRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public NetworkFixRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to execute one WinGet install or upgrade action.</summary>
public sealed class ApprovedWinGetAction
{
    private int _consumed;

    internal ApprovedWinGetAction(WinGetActionRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public WinGetActionRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>One-time capability minted exclusively by <see cref="ApprovalGate"/> to update or restore the current-user <c>PATH</c> variable.</summary>
public sealed class ApprovedUserEnvPathChange
{
    private int _consumed;

    internal ApprovedUserEnvPathChange(UserEnvPathChangeRequest request, string requestHash, DateTimeOffset approvedAt, DateTimeOffset expiresAt)
    {
        Request = request;
        RequestHash = requestHash;
        ApprovedAt = approvedAt;
        ExpiresAt = expiresAt;
    }

    public UserEnvPathChangeRequest Request { get; }
    public string RequestHash { get; }
    public DateTimeOffset ApprovedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
}

/// <summary>
/// The one way from a plan to execution, used by every flow. A plan is proposed with a snapshot
/// hash and lifetime, shown to the user, and approved at most once. Any change invalidates it.
/// </summary>
public sealed class ApprovalGate
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lifetime;
    private readonly Risk _maxRisk;
    private Proposal? _pending;
    private PurgeProposal? _pendingPurge;
    private RestoreProposal? _pendingRestore;
    private ProcessCloseProposal? _pendingProcessClose;
    private StartupChangeProposal? _pendingStartupChange;
    private HelperActionProposal? _pendingHelperAction;
    private UninstallProposal? _pendingUninstall;
    private LeftoverProposal? _pendingLeftover;
    private PopupRuleProposal? _pendingPopupRule;
    private HardeningProposal? _pendingHardening;
    private ContextMenuProposal? _pendingContextMenu;
    private UserFileRecycleProposal? _pendingUserFileRecycle;
    private NetworkFixProposal? _pendingNetworkFix;
    private TidyRecycleProposal? _pendingTidyRecycle;
    private WinGetActionProposal? _pendingWinGetAction;
    private UserEnvPathProposal? _pendingUserEnvPath;

    public ApprovalGate(TimeProvider? clock = null, TimeSpan? lifetime = null, Risk maxRisk = Risk.Review)
    {
        _clock = clock ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
        if (_lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Approval lifetime must be positive.");
        }

        if (maxRisk == Risk.Protected)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRisk), "Protected items can never be approved.");
        }

        _maxRisk = maxRisk;
    }

    public OperationPlan? Pending
    {
        get
        {
            lock (_lock)
            {
                if (_pending is not null && _clock.GetUtcNow() > _pending.ExpiresAt)
                {
                    _pending = null;
                }

                return _pending?.Plan;
            }
        }
    }

    /// <summary>
    /// Replaces whatever was pending. Protected items are always refused. When a snapshot is
    /// supplied, the plan must match that snapshot's id, content hash and candidate risks.
    /// </summary>
    public bool Propose(OperationPlan plan, ScanSnapshot? snapshot = null)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (HasProtected(plan, snapshot))
            {
                throw new InvalidOperationException("A protected item cannot be proposed.");
            }

            if (plan.Entries.Count == 0 || ExceedsMaxRisk(plan, snapshot))
            {
                return false;
            }

            string? snapshotHash = plan.SnapshotHash;
            if (snapshot is not null)
            {
                snapshotHash = snapshot.ContentHash();
                if (plan.ScanId != snapshot.ScanId || plan.SnapshotHash != snapshotHash || !MatchesSnapshot(plan, snapshot))
                {
                    return false;
                }
            }

            var copy = plan with { Entries = [.. plan.Entries] };
            var now = _clock.GetUtcNow();
            _pending = new(copy, copy.ContentHash(), snapshotHash, now, now + _lifetime);
            return true;
        }
    }

    public bool ProposeQuarantinePurge(IReadOnlySet<string> ids, long bytes)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (ids is null || ids.Count == 0 || bytes < 0 || ids.Any(id => !IsValidQuarantineId(id)))
            {
                return false;
            }

            var frozen = ids.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
            var now = _clock.GetUtcNow();
            _pendingPurge = new(frozen, HashEntryIds(frozen), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedQuarantinePurge? ApproveQuarantinePurge(IReadOnlySet<string> ids)
    {
        lock (_lock)
        {
            var pending = _pendingPurge;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || ids is null || ids.Count == 0 || ids.Any(id => !IsValidQuarantineId(id)))
            {
                return null;
            }

            var frozen = ids.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
            var hash = HashEntryIds(frozen);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.EntryIdsHash)))
            {
                return null;
            }

            return new ApprovedQuarantinePurge(frozen, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeQuarantineRestore(string entryId, long bytes)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!IsValidQuarantineId(entryId) || bytes < 0)
            {
                return false;
            }

            var now = _clock.GetUtcNow();
            _pendingRestore = new(entryId, HashEntryId(entryId), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedQuarantineRestore? ApproveQuarantineRestore(string entryId)
    {
        lock (_lock)
        {
            var pending = _pendingRestore;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !IsValidQuarantineId(entryId))
            {
                return null;
            }

            var hash = HashEntryId(entryId);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.EntryHash)))
            {
                return null;
            }

            return new ApprovedQuarantineRestore(entryId, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeProcessClose(IReadOnlyList<ProcessTarget> targets)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (targets is null || targets.Count == 0 || targets.Any(t => t.Pid <= 4 || string.IsNullOrWhiteSpace(t.ImageName)))
            {
                return false;
            }

            var frozen = targets
                .OrderBy(t => t.Pid)
                .ThenBy(t => t.StartTimeUtc.Ticks)
                .ToList()
                .AsReadOnly();
            var now = _clock.GetUtcNow();
            _pendingProcessClose = new(frozen, HashProcessTargets(frozen), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedProcessClose? ApproveProcessClose(IReadOnlyList<ProcessTarget> targets)
    {
        lock (_lock)
        {
            var pending = _pendingProcessClose;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || targets is null || targets.Count == 0)
            {
                return null;
            }

            var frozen = targets
                .OrderBy(t => t.Pid)
                .ThenBy(t => t.StartTimeUtc.Ticks)
                .ToList()
                .AsReadOnly();
            var hash = HashProcessTargets(frozen);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.TargetsHash)))
            {
                return null;
            }

            return new ApprovedProcessClose(frozen, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeStartupChange(IReadOnlyList<StartupChangeRequest> changes)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (changes is null || changes.Count == 0
                || changes.Any(c => !StartupPolicy.IsValidEntryId(c.EntryId) || !Enum.IsDefined(c.TargetState)))
            {
                return false;
            }

            var frozen = changes
                .OrderBy(c => c.EntryId, StringComparer.Ordinal)
                .ThenBy(c => c.TargetState)
                .ToList()
                .AsReadOnly();
            var now = _clock.GetUtcNow();
            _pendingStartupChange = new(frozen, HashStartupChanges(frozen), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedStartupChange? ApproveStartupChange(IReadOnlyList<StartupChangeRequest> changes)
    {
        lock (_lock)
        {
            var pending = _pendingStartupChange;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || changes is null || changes.Count == 0
                || changes.Any(c => !StartupPolicy.IsValidEntryId(c.EntryId) || !Enum.IsDefined(c.TargetState)))
            {
                return null;
            }

            var frozen = changes
                .OrderBy(c => c.EntryId, StringComparer.Ordinal)
                .ThenBy(c => c.TargetState)
                .ToList()
                .AsReadOnly();
            var hash = HashStartupChanges(frozen);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.ChangesHash)))
            {
                return null;
            }

            return new ApprovedStartupChange(frozen, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeHelperAction(HelperRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (request is null || !request.Validate(out _))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingHelperAction = new(copy, HashHelperRequest(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedHelperAction? ApproveHelperAction(HelperRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingHelperAction;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || request is null || !request.Validate(out _))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashHelperRequest(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedHelperAction(copy, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeUninstall(InstalledSoftware app)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (app is null || app.IsProtected || !UninstallPolicy.IsValidAppId(app.Id))
            {
                return false;
            }

            var token = app.Kind == AppInstallKind.Store ? (app.PackageFullName ?? "") : (app.UninstallCommand ?? "");
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            var now = _clock.GetUtcNow();
            _pendingUninstall = new(app.Id, app.Name, token, HashUninstallTarget(app.Id, token), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedUninstall? ApproveUninstall(InstalledSoftware app)
    {
        lock (_lock)
        {
            var pending = _pendingUninstall;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || app is null || app.IsProtected || !UninstallPolicy.IsValidAppId(app.Id))
            {
                return null;
            }

            var token = app.Kind == AppInstallKind.Store ? (app.PackageFullName ?? "") : (app.UninstallCommand ?? "");
            var hash = HashUninstallTarget(app.Id, token);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedUninstall(app.Id, app.Name, token, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeLeftoverChange(IReadOnlyList<string> itemIds, bool isRestore)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (itemIds is null || itemIds.Count == 0 || itemIds.Any(id => !LeftoverPolicy.IsValidLeftoverId(id)))
            {
                return false;
            }

            var frozen = itemIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList().AsReadOnly();
            var now = _clock.GetUtcNow();
            _pendingLeftover = new(frozen, isRestore, HashLeftoverIds(frozen, isRestore), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedLeftoverChange? ApproveLeftoverChange(IReadOnlyList<string> itemIds, bool isRestore)
    {
        lock (_lock)
        {
            var pending = _pendingLeftover;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || pending.IsRestore != isRestore
                || itemIds is null || itemIds.Count == 0 || itemIds.Any(id => !LeftoverPolicy.IsValidLeftoverId(id)))
            {
                return null;
            }

            var frozen = itemIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList().AsReadOnly();
            var hash = HashLeftoverIds(frozen, isRestore);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedLeftoverChange(frozen, isRestore, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposePopupRuleChange(PopupRuleChangeRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!IsValidPopupRuleRequest(request))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingPopupRule = new(copy, HashPopupRuleChange(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedPopupRuleChange? ApprovePopupRuleChange(PopupRuleChangeRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingPopupRule;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !IsValidPopupRuleRequest(request))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashPopupRuleChange(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedPopupRuleChange(copy, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeHardeningChange(HardeningChangeRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (request is null || !HardeningCatalog.IsUserItem(request.Id))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingHardening = new(copy, HashHardeningChange(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedHardeningChange? ApproveHardeningChange(HardeningChangeRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingHardening;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || request is null || !HardeningCatalog.IsUserItem(request.Id))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashHardeningChange(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedHardeningChange(copy, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeContextMenuChange(ContextMenuChangeRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!IsValidUserContextMenuRequest(request))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingContextMenu = new(copy, HashContextMenuChange(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedContextMenuChange? ApproveContextMenuChange(ContextMenuChangeRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingContextMenu;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !IsValidUserContextMenuRequest(request))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashContextMenuChange(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedContextMenuChange(copy, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeUserFileRecycle(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget> targets,
        IReadOnlyDictionary<string, int>? duplicateGroupTotalCounts = null,
        IReadOnlyList<UserFileRecycleTarget>? keptCopies = null)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!TryNormalizeRecycleTargets(source, targets, duplicateGroupTotalCounts, out var frozen))
            {
                return false;
            }

            if (!TryNormalizeKeptCopies(source, keptCopies, frozen, out var frozenKept))
            {
                return false;
            }

            var now = _clock.GetUtcNow();
            _pendingUserFileRecycle = new(source, frozen, frozenKept, HashUserFileRecycleTargets(source, frozen, frozenKept), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedUserFileRecycle? ApproveUserFileRecycle(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget> targets)
    {
        lock (_lock)
        {
            var pending = _pendingUserFileRecycle;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || pending.Source != source || targets is null || targets.Count == 0)
            {
                return null;
            }

            if (!TryNormalizeRecycleTargets(source, targets, duplicateGroupTotalCounts: null, out var frozen, enforceGroupCounts: false))
            {
                return null;
            }

            var hash = HashUserFileRecycleTargets(source, frozen, pending.KeptCopies);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.TargetsHash)))
            {
                return null;
            }

            return new ApprovedUserFileRecycle(source, frozen, hash, now, pending.ExpiresAt, pending.KeptCopies);
        }
    }

    public bool ProposeNetworkFix(NetworkFixRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!NetworkPolicy.IsValidRequest(request))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingNetworkFix = new(copy, HashNetworkFix(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedNetworkFix? ApproveNetworkFix(NetworkFixRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingNetworkFix;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !NetworkPolicy.IsValidRequest(request))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashNetworkFix(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedNetworkFix(copy, hash, now, pending.ExpiresAt);
        }
    }

    public void Cancel()
    {
        lock (_lock)
        {
            ClearPendingLocked();
        }
    }

    /// <summary>Returns the approved plan for sample/legacy flows, or null when missing or expired.</summary>
    public OperationPlan? Approve()
    {
        lock (_lock)
        {
            var pending = _pending;
            ClearPendingLocked();
            return pending is not null && _clock.GetUtcNow() <= pending.ExpiresAt ? pending.Plan : null;
        }
    }

    /// <summary>
    /// Consumes the pending proposal and returns a bound one-time execution capability, or null
    /// if there is no pending proposal, it expired, or the plan/snapshot no longer matches.
    /// </summary>
    public ApprovedExecution? Approve(OperationPlan plan, ScanSnapshot snapshot)
    {
        lock (_lock)
        {
            var pending = _pending;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || pending.SnapshotHash is null)
            {
                return null;
            }

            if (HasProtected(plan, snapshot) || ExceedsMaxRisk(plan, snapshot))
            {
                return null;
            }

            var snapshotHash = snapshot.ContentHash();
            var planCopy = plan with { Entries = [.. plan.Entries] };
            var planHash = planCopy.ContentHash();
            if (planCopy.ScanId != snapshot.ScanId
                || planCopy.SnapshotHash != snapshotHash
                || snapshotHash != pending.SnapshotHash
                || planHash != pending.PlanHash
                || !MatchesSnapshot(planCopy, snapshot))
            {
                return null;
            }

            return new ApprovedExecution(planCopy, snapshot, planHash, snapshotHash, now, pending.ExpiresAt);
        }
    }

    private void ClearPendingLocked()
    {
        _pending = null;
        _pendingPurge = null;
        _pendingRestore = null;
        _pendingProcessClose = null;
        _pendingStartupChange = null;
        _pendingHelperAction = null;
        _pendingUninstall = null;
        _pendingLeftover = null;
        _pendingPopupRule = null;
        _pendingHardening = null;
        _pendingContextMenu = null;
        _pendingUserFileRecycle = null;
        _pendingNetworkFix = null;
        _pendingTidyRecycle = null;
        _pendingWinGetAction = null;
        _pendingUserEnvPath = null;
    }

    private bool ExceedsMaxRisk(OperationPlan plan, ScanSnapshot? snapshot) =>
        plan.Entries.Any(e =>
            (e.Risk is { } r && r > _maxRisk)
            || (e.Kind == ActionKind.Clean
                && snapshot is not null
                && snapshot.Candidates.Any(c => c.Rule.Id == e.Id && c.Rule.Risk > _maxRisk)));

    internal static bool IsValidQuarantineId(string? id) => Guid.TryParseExact(id, "N", out _);

    internal static string HashEntryIds(IReadOnlySet<string> ids)
    {
        var ordered = ids.Select(id => id.ToLowerInvariant()).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ordered)));
    }

    internal static string HashEntryId(string id) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToLowerInvariant())));

    internal static string HashProcessTargets(IReadOnlyList<ProcessTarget> targets)
    {
        var ordered = targets
            .OrderBy(t => t.Pid)
            .ThenBy(t => t.StartTimeUtc.Ticks)
            .Select(t => new { t.Pid, StartTicks = t.StartTimeUtc.Ticks, Image = t.ImageName.ToLowerInvariant(), Path = t.ExecutablePath.ToLowerInvariant() })
            .ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ordered)));
    }

    internal static string HashStartupChanges(IReadOnlyList<StartupChangeRequest> changes)
    {
        var ordered = changes
            .OrderBy(c => c.EntryId, StringComparer.Ordinal)
            .ThenBy(c => c.TargetState)
            .Select(c => new { c.EntryId, State = c.TargetState.ToString() })
            .ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ordered)));
    }

    internal static string HashHelperRequest(HelperRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(HelperPipeProtocol.SerializeRequest(request)));

    internal static string HashUninstallTarget(string appId, string expectedCommandOrPackage) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { appId, expectedCommandOrPackage })));

    internal static string HashLeftoverIds(IReadOnlyList<string> itemIds, bool isRestore)
    {
        var ordered = itemIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ordered, isRestore })));
    }

    internal static string HashPopupRuleChange(PopupRuleChangeRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Kind = request.Kind.ToString(),
            request.RuleId,
            Image = (request.ImageName ?? "").Trim().ToLowerInvariant(),
            Path = (request.ExecutablePath ?? "").Trim().ToLowerInvariant(),
            Class = (request.WindowClass ?? "").Trim().ToLowerInvariant(),
        })));

    internal static string HashHardeningChange(HardeningChangeRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Id,
            request.Restore,
        })));

    internal static string HashContextMenuChange(ContextMenuChangeRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Id,
            Scope = request.Scope.ToString(),
            SubKey = (request.RegistrySubKey ?? "").Trim().ToLowerInvariant(),
            request.Disable,
        })));

    internal static string HashUserFileRecycleTargets(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget> targets,
        IReadOnlyList<UserFileRecycleTarget>? keptCopies = null)
    {
        static object[] Project(IReadOnlyList<UserFileRecycleTarget> items) =>
            items
                .OrderBy(t => t.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(t => (object)new
                {
                    Path = t.FullPath.ToLowerInvariant(),
                    t.ExpectedIdentity.Volume,
                    t.ExpectedIdentity.IdHigh,
                    t.ExpectedIdentity.IdLow,
                    t.ExpectedBytes,
                    ModifiedTicks = t.ExpectedModifiedUtc.UtcTicks,
                    Group = t.DuplicateGroupId ?? "",
                })
                .ToArray();

        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Source = source.ToString(),
            Targets = Project(targets),
            KeptCopies = Project(keptCopies ?? []),
        })));
    }

    private static bool TryNormalizeKeptCopies(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget>? keptCopies,
        ReadOnlyCollection<UserFileRecycleTarget> frozenTargets,
        out ReadOnlyCollection<UserFileRecycleTarget> frozenKept)
    {
        frozenKept = ReadOnlyCollection<UserFileRecycleTarget>.Empty;
        if (keptCopies is null || keptCopies.Count == 0)
        {
            return true;
        }

        if (source != UserFileRecycleSource.DuplicateFile)
        {
            return false;
        }

        var targetPaths = new HashSet<string>(frozenTargets.Select(t => t.FullPath), StringComparer.OrdinalIgnoreCase);
        var seenKept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<UserFileRecycleTarget>(keptCopies.Count);
        foreach (var copy in keptCopies)
        {
            if (copy is null
                || copy.ExpectedBytes < 0
                || string.IsNullOrWhiteSpace(copy.DuplicateGroupId)
                || !UserFileSafetyPolicy.TryNormalizeLocalPath(copy.FullPath, out var path)
                || !seenKept.Add(path)
                || targetPaths.Contains(path))
            {
                return false;
            }

            normalized.Add(copy with { FullPath = path });
        }

        var keptGroups = new HashSet<string>(normalized.Select(k => k.DuplicateGroupId!), StringComparer.Ordinal);
        if (frozenTargets.Any(t => !keptGroups.Contains(t.DuplicateGroupId!)))
        {
            return false;
        }

        frozenKept = normalized
            .OrderBy(t => t.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList()
            .AsReadOnly();
        return true;
    }

    private static bool TryNormalizeRecycleTargets(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget>? targets,
        IReadOnlyDictionary<string, int>? duplicateGroupTotalCounts,
        out ReadOnlyCollection<UserFileRecycleTarget> frozen,
        bool enforceGroupCounts = true)
    {
        frozen = ReadOnlyCollection<UserFileRecycleTarget>.Empty;
        if (!Enum.IsDefined(source) || targets is null || targets.Count == 0)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<UserFileRecycleTarget>(targets.Count);
        foreach (var target in targets)
        {
            if (target is null
                || target.ExpectedBytes < 0
                || !UserFileSafetyPolicy.TryNormalizeLocalPath(target.FullPath, out var path)
                || !seen.Add(path))
            {
                return false;
            }

            if (source == UserFileRecycleSource.DuplicateFile && string.IsNullOrWhiteSpace(target.DuplicateGroupId))
            {
                return false;
            }

            normalized.Add(target with { FullPath = path });
        }

        if (source == UserFileRecycleSource.DuplicateFile && enforceGroupCounts)
        {
            if (duplicateGroupTotalCounts is null)
            {
                return false;
            }

            foreach (var group in normalized.GroupBy(t => t.DuplicateGroupId!, StringComparer.Ordinal))
            {
                if (!duplicateGroupTotalCounts.TryGetValue(group.Key, out var totalCount)
                    || totalCount < 2
                    || group.Count() >= totalCount)
                {
                    return false;
                }
            }
        }

        frozen = normalized
            .OrderBy(t => t.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList()
            .AsReadOnly();
        return true;
    }

    internal static string HashNetworkFix(NetworkFixRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Kind = request.Kind.ToString(),
            Server = (request.ExpectedProxyServer ?? "").Trim(),
            Pac = (request.ExpectedAutoConfigUrl ?? "").Trim(),
        })));

    private static bool IsValidUserContextMenuRequest(ContextMenuChangeRequest? request) =>
        request is not null
        && request.Scope == ContextMenuScope.CurrentUser
        && ContextMenuPolicy.IsSafeSubKey(request.RegistrySubKey)
        && ContextMenuPolicy.IsValidId(request.Id)
        && request.Id == ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, request.RegistrySubKey);

    private static bool IsValidPopupRuleRequest(PopupRuleChangeRequest? request)
    {
        if (request is null || !Enum.IsDefined(request.Kind) || !PopupPolicy.IsValidRuleId(request.RuleId))
        {
            return false;
        }

        if (request.Kind == PopupRuleChangeKind.Add)
        {
            return !string.IsNullOrWhiteSpace(request.ImageName)
                && !string.IsNullOrWhiteSpace(request.ExecutablePath)
                && Path.IsPathFullyQualified(request.ExecutablePath)
                && request.RuleId == PopupPolicy.MakeRuleId(request.ExecutablePath, request.WindowClass)
                && !PopupPolicy.IsProtectedRuleTarget(request.ImageName, request.ExecutablePath, request.WindowClass);
        }

        return true;
    }

    private static bool HasProtected(OperationPlan plan, ScanSnapshot? snapshot) =>
        plan.Entries.Any(e =>
            e.Risk == Risk.Protected
            || (e.Kind == ActionKind.Clean && e.Risk is null && SampleCatalog.Candidates.Any(c => c.Id == e.Id && c.Risk == Risk.Protected))
            || (e.Kind == ActionKind.Clean && snapshot is not null && snapshot.Candidates.Any(c => c.Rule.Id == e.Id && c.Rule.Risk == Risk.Protected)));

    private static bool MatchesSnapshot(OperationPlan plan, ScanSnapshot snapshot)
    {
        var byRule = snapshot.Candidates.ToDictionary(c => c.Rule.Id, StringComparer.Ordinal);
        return plan.Entries
            .Where(e => e.Kind == ActionKind.Clean)
            .All(e => byRule.TryGetValue(e.Id, out var candidate) && e.Risk == candidate.Rule.Risk);
    }

    private sealed record Proposal(OperationPlan Plan, string PlanHash, string? SnapshotHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record PurgeProposal(FrozenSet<string> EntryIds, string EntryIdsHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record RestoreProposal(string EntryId, string EntryHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record ProcessCloseProposal(ReadOnlyCollection<ProcessTarget> Targets, string TargetsHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record StartupChangeProposal(ReadOnlyCollection<StartupChangeRequest> Changes, string ChangesHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record HelperActionProposal(HelperRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record UninstallProposal(string AppId, string AppName, string ExpectedCommandOrPackage, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record LeftoverProposal(ReadOnlyCollection<string> ItemIds, bool IsRestore, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record PopupRuleProposal(PopupRuleChangeRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record HardeningProposal(HardeningChangeRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record ContextMenuProposal(ContextMenuChangeRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record UserFileRecycleProposal(UserFileRecycleSource Source, ReadOnlyCollection<UserFileRecycleTarget> Targets, ReadOnlyCollection<UserFileRecycleTarget> KeptCopies, string TargetsHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    public bool ProposeTidyRecycle(TidyItemKind kind, IReadOnlyList<TidyRecycleTarget> targets)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!Enum.IsDefined(kind) || targets is null || targets.Count == 0 || targets.Count > TidyScanner.MaxResults)
            {
                return false;
            }

            if (targets.Any(t => t is null || t.Kind != kind || !UserFileSafetyPolicy.TryNormalizeLocalPath(t.FullPath, out _)))
            {
                return false;
            }

            var copy = targets.Select(t => t with { }).ToList().AsReadOnly();
            var now = _clock.GetUtcNow();
            _pendingTidyRecycle = new(kind, copy, HashTidyRecycleTargets(kind, copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedTidyRecycle? ApproveTidyRecycle(TidyItemKind kind, IReadOnlyList<TidyRecycleTarget> targets)
    {
        lock (_lock)
        {
            var pending = _pendingTidyRecycle;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !Enum.IsDefined(kind) || targets is null || targets.Count == 0)
            {
                return null;
            }

            if (pending.Kind != kind || targets.Any(t => t is null || t.Kind != kind || !UserFileSafetyPolicy.TryNormalizeLocalPath(t.FullPath, out _)))
            {
                return null;
            }

            var copy = targets.Select(t => t with { }).ToList().AsReadOnly();
            var hash = HashTidyRecycleTargets(kind, copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.TargetsHash)))
            {
                return null;
            }

            return new ApprovedTidyRecycle(kind, copy, hash, now, pending.ExpiresAt);
        }
    }

    internal static string HashTidyRecycleTargets(TidyItemKind kind, IReadOnlyList<TidyRecycleTarget> targets)
    {
        var projected = targets
            .OrderBy(t => t.FullPath, StringComparer.OrdinalIgnoreCase)
            .Select(t => new
            {
                Kind = t.Kind.ToString(),
                Path = t.FullPath.ToLowerInvariant(),
                Volume = t.ExpectedIdentity?.Volume,
                IdHigh = t.ExpectedIdentity?.IdHigh,
                IdLow = t.ExpectedIdentity?.IdLow,
                Bytes = t.ExpectedBytes,
                Modified = t.ExpectedModifiedUtc.UtcTicks,
            })
            .ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Kind = kind.ToString(), Targets = projected })));
    }

    public bool ProposeWinGetAction(WinGetActionRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!IsValidWinGetActionRequest(request))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingWinGetAction = new(copy, HashWinGetAction(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedWinGetAction? ApproveWinGetAction(WinGetActionRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingWinGetAction;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !IsValidWinGetActionRequest(request))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashWinGetAction(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedWinGetAction(copy, hash, now, pending.ExpiresAt);
        }
    }

    public bool ProposeUserEnvPathChange(UserEnvPathChangeRequest request)
    {
        lock (_lock)
        {
            ClearPendingLocked();
            if (!UserEnvPathEngine.IsValidRequest(request))
            {
                return false;
            }

            var copy = request with { };
            var now = _clock.GetUtcNow();
            _pendingUserEnvPath = new(copy, HashUserEnvPathChange(copy), now, now + _lifetime);
            return true;
        }
    }

    public ApprovedUserEnvPathChange? ApproveUserEnvPathChange(UserEnvPathChangeRequest request)
    {
        lock (_lock)
        {
            var pending = _pendingUserEnvPath;
            ClearPendingLocked();
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || !UserEnvPathEngine.IsValidRequest(request))
            {
                return null;
            }

            var copy = request with { };
            var hash = HashUserEnvPathChange(copy);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(pending.RequestHash)))
            {
                return null;
            }

            return new ApprovedUserEnvPathChange(copy, hash, now, pending.ExpiresAt);
        }
    }

    internal static bool IsValidWinGetActionRequest(WinGetActionRequest? request) =>
        request is not null
        && Enum.IsDefined(request.Kind)
        && WinGetPolicy.IsValidPackageId(request.PackageId)
        && !string.IsNullOrWhiteSpace(request.DisplayName)
        && request.DisplayName.Length <= 256
        && !request.DisplayName.Any(char.IsControl);

    internal static string HashWinGetAction(WinGetActionRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Kind = request.Kind.ToString(),
            request.PackageId,
            request.DisplayName,
            request.AcceptPackageAgreements,
            request.AcceptSourceAgreements,
        })));

    internal static string HashUserEnvPathChange(UserEnvPathChangeRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.NewRawPath,
            request.RestoreBackupId,
            request.Note,
            request.ExpectedOriginalRawHash,
        })));

    private sealed record NetworkFixProposal(NetworkFixRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record TidyRecycleProposal(TidyItemKind Kind, ReadOnlyCollection<TidyRecycleTarget> Targets, string TargetsHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record WinGetActionProposal(WinGetActionRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
    private sealed record UserEnvPathProposal(UserEnvPathChangeRequest Request, string RequestHash, DateTimeOffset ProposedAt, DateTimeOffset ExpiresAt);
}

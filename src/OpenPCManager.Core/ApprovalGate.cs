using OpenPCManager.Core.Scan;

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
    private Proposal? _pending;

    public ApprovalGate(TimeProvider? clock = null, TimeSpan? lifetime = null)
    {
        _clock = clock ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
        if (_lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Approval lifetime must be positive.");
        }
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
            _pending = null;
            if (HasProtected(plan, snapshot))
            {
                throw new InvalidOperationException("A protected item cannot be proposed.");
            }

            if (plan.Entries.Count == 0)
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

    public void Cancel()
    {
        lock (_lock)
        {
            _pending = null;
        }
    }

    /// <summary>Returns the approved plan for sample/legacy flows, or null when missing or expired.</summary>
    public OperationPlan? Approve()
    {
        lock (_lock)
        {
            var pending = _pending;
            _pending = null;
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
            _pending = null;
            var now = _clock.GetUtcNow();
            if (pending is null || now > pending.ExpiresAt || pending.SnapshotHash is null)
            {
                return null;
            }

            if (HasProtected(plan, snapshot))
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
}

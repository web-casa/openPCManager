namespace OpenPCManager.Core;

/// <summary>
/// The one way from a plan to (in this prototype, simulated) execution, used by every flow.
/// A plan is proposed, shown to the user, and approved at most once.
/// </summary>
public sealed class ApprovalGate
{
    public OperationPlan? Pending { get; private set; }

    /// <summary>Replaces whatever was pending. Protected items are refused here too.</summary>
    public bool Propose(OperationPlan plan)
    {
        Pending = null;
        var isProtected = plan.Entries.Any(e => e.Kind == ActionKind.Clean
            && SampleCatalog.Candidates.Any(c => c.Id == e.Id && c.Risk == Risk.Protected));
        if (isProtected)
        {
            throw new InvalidOperationException("A protected item cannot be proposed.");
        }

        Pending = plan.Entries.Count > 0 ? plan with { Entries = [.. plan.Entries] } : null;
        return Pending is not null;
    }

    public void Cancel() => Pending = null;

    /// <summary>Returns the approved plan, or null when there is nothing left to approve.</summary>
    public OperationPlan? Approve()
    {
        var plan = Pending;
        Pending = null;
        return plan;
    }
}

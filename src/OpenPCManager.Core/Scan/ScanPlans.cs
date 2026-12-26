namespace OpenPCManager.Core.Scan;

/// <summary>Turns a scan into what the plan screens show, in whole bytes.</summary>
public static class ScanPlans
{
    public static IReadOnlyList<CleanupCandidate> Candidates(ScanSnapshot snapshot) =>
    [
        .. snapshot.Candidates.Select(c => new CleanupCandidate(
            c.Rule.Id, (double)c.ReclaimableBytes / OperationPlan.BytesPerGb, c.Rule.Risk, c.Rule.NeedsNetwork,
            string.Join(Environment.NewLine, c.Rule.Targets.Select(t => t.Root).Distinct()), c.Rule.Id, c.Files.Count)
        {
            Bytes = c.ReclaimableBytes,
        }),
    ];

    /// <summary>A plan bound to this scan. The total counts hard links across the chosen rules as a whole.</summary>
    public static OperationPlan Plan(ScanSnapshot snapshot, IReadOnlySet<string> ruleIds)
    {
        var plan = Planner.FromSelection(Candidates(snapshot), ruleIds);
        return plan with
        {
            ScanId = snapshot.ScanId,
            SnapshotHash = snapshot.ContentHash(),
            ScanStatus = snapshot.Status,
            ExactBytes = ScanCandidate.Reclaimable(snapshot.Candidates.Where(c => ruleIds.Contains(c.Rule.Id))),
        };
    }
}

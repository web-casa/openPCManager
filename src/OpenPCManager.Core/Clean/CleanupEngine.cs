using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Clean;

/// <summary>
/// Executes an <see cref="ApprovedExecution"/> once. Every file is logged before it is touched,
/// checked against the active scope and rule, deleted or quarantined by handle, and logged after.
/// </summary>
public sealed class CleanupEngine(
    IFileCleaner cleaner, Func<string, string?> knownFolder, OperationJournal journal,
    QuarantineStore quarantine, CleanScope scope, TimeProvider clock, Risk maxAllowedRisk = Risk.Review)
{
    public CleanSummary Execute(
        ApprovedExecution approval, IReadOnlyList<ScanRule> currentRules,
        CancellationToken cancel = default, IProgress<CleanProgress>? progress = null,
        IReadOnlyList<CleanupExclusionEntry>? userExclusions = null)
    {
        var startedAt = clock.GetUtcNow();
        if (approval.IsConsumed
            || startedAt > approval.ExpiresAt
            || approval.Plan.ScanId != approval.Snapshot.ScanId
            || approval.Plan.ContentHash() != approval.PlanHash
            || approval.Snapshot.ContentHash() != approval.SnapshotHash)
        {
            throw new InvalidOperationException("The approval is no longer valid.");
        }

        if (!approval.TryConsume())
        {
            throw new InvalidOperationException("The approval has already been used.");
        }

        var chosenIds = approval.Plan.Entries
            .Where(e => e.Kind == ActionKind.Clean)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var byId = currentRules.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var planned = new List<(ScanCandidate Candidate, ScannedFile File)>();
        var plannedRules = new List<string>();
        foreach (var candidate in approval.Snapshot.Candidates.Where(c => chosenIds.Contains(c.Rule.Id)))
        {
            if (candidate.Rule.Risk == Risk.Protected
                || candidate.Rule.Risk > maxAllowedRisk
                || !byId.TryGetValue(candidate.Rule.Id, out var currentRule)
                || !candidate.Rule.Equals(currentRule))
            {
                throw new InvalidOperationException($"Rule '{candidate.Rule.Id}' cannot be executed.");
            }

            plannedRules.Add(candidate.Rule.Id);
            foreach (var file in candidate.Files)
            {
                planned.Add((candidate, file));
            }
        }

        var operationId = Guid.NewGuid();
        var planId = approval.Plan.Id;
        var diskProbePath = scope.AllowedRoot;
        var diskFreeBefore = cleaner.AvailableFreeBytes(diskProbePath);
        var results = new List<FileCleanResult>(planned.Count);
        var deletedLinks = new Dictionary<FileIdentity, int>();
        long processedBytes = 0;
        long reclaimedBytes = 0;
        var cancelled = false;

        using (var writer = journal.Begin(operationId, approval.Snapshot.ScanId, planId, startedAt, planned.Count, plannedRules, diskFreeBefore))
        {
            for (var i = 0; i < planned.Count; i++)
            {
                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var (candidate, file) = planned[i];
                var rule = candidate.Rule;
                var quarantineId = rule.Action == CleanAction.Quarantine ? Guid.NewGuid().ToString("N") : null;
                writer.RecordIntent(i, rule.Id, file.Path, rule.Action, file.Facts.Bytes, quarantineId);

                FileCleanResult result;
                if (!scope.Contains(file.Path) || scope.IsInternalStorePath(file.Path))
                {
                    result = new(rule.Id, file.Path, rule.Action, CleanOutcome.Skipped,
                        scope.IsInternalStorePath(file.Path) ? CleanReason.OutsideRule : CleanReason.ScopeBlocked,
                        file.Facts.Bytes, 0);
                }
                else if (!Scanner.Reaches(rule, knownFolder, file.Path))
                {
                    result = new(rule.Id, file.Path, rule.Action, CleanOutcome.Skipped, CleanReason.OutsideRule, file.Facts.Bytes, 0);
                }
                else if (userExclusions is { Count: > 0 } && CleanupExclusionMatcher.IsExcluded(userExclusions, file.Path, rule.Id))
                {
                    result = new(rule.Id, file.Path, rule.Action, CleanOutcome.Skipped, CleanReason.OutsideRule, file.Facts.Bytes, 0);
                }
                else
                {
                    DateTime? maxModifiedUtc = rule.MinAgeDays > 0 ? clock.GetUtcNow().UtcDateTime.AddDays(-rule.MinAgeDays) : null;
                    // Deleting or quarantining an earlier hard link of the same file drops the kernel link count by 1.
                    var priorDeleted = deletedLinks.GetValueOrDefault(file.Facts.Identity);
                    var expectedFacts = priorDeleted > 0 && file.Facts.Links > priorDeleted
                        ? file.Facts with { Links = file.Facts.Links - priorDeleted }
                        : file.Facts;
                    if (rule.Action == CleanAction.Delete)
                    {
                        var outcome = cleaner.DeleteVerified(file.Path, expectedFacts, maxModifiedUtc);
                        long reclaimed = 0;
                        if (outcome.Outcome == CleanOutcome.Deleted)
                        {
                            deletedLinks[file.Facts.Identity] = priorDeleted + 1;
                            var bytes = outcome.ActualBytes > 0 ? outcome.ActualBytes : file.Facts.Bytes;
                            if (outcome.ActualLinks == 1)
                            {
                                reclaimed = bytes;
                            }

                            processedBytes += bytes;
                            reclaimedBytes += reclaimed;
                            result = new(rule.Id, file.Path, rule.Action, outcome.Outcome, outcome.Reason, bytes, reclaimed);
                        }
                        else
                        {
                            result = new(rule.Id, file.Path, rule.Action, outcome.Outcome, outcome.Reason, file.Facts.Bytes, 0);
                        }
                    }
                    else
                    {
                        result = QuarantineOne(operationId, rule.Id, file, expectedFacts, maxModifiedUtc, quarantineId!);
                        if (result.Outcome == CleanOutcome.Quarantined)
                        {
                            deletedLinks[file.Facts.Identity] = priorDeleted + 1;
                            processedBytes += result.Bytes;
                        }
                    }
                }

                results.Add(result);
                writer.RecordResult(i, result);
                progress?.Report(new(rule.Id, results.Count, planned.Count, processedBytes));
            }

            var diskFreeAfter = cleaner.AvailableFreeBytes(diskProbePath);
            var finishedAt = clock.GetUtcNow();
            writer.RecordFinish(finishedAt, cancelled, processedBytes, reclaimedBytes, diskFreeAfter);
            return new CleanSummary(
                operationId, approval.Snapshot.ScanId, planId, startedAt, finishedAt,
                cancelled, processedBytes, reclaimedBytes, diskFreeBefore, diskFreeAfter, results);
        }
    }

    private FileCleanResult QuarantineOne(
        Guid operationId, string ruleId, ScannedFile file, FileFacts expectedFacts, DateTime? maxModifiedUtc, string quarantineId)
    {
        QuarantineStore.QuarantineLease? lease = null;
        try
        {
            lease = quarantine.BeginEntry(quarantineId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lease?.Dispose();
            quarantine.Abort(quarantineId);
            var reason = IsDiskFull(e) ? CleanReason.InsufficientSpace : CleanReason.QuarantineFailed;
            return new(ruleId, file.Path, CleanAction.Quarantine, CleanOutcome.Failed, reason, file.Facts.Bytes, 0);
        }

        QuarantineFileOutcome outcome;
        using (lease)
        {
            outcome = cleaner.QuarantineVerified(file.Path, expectedFacts, maxModifiedUtc, lease.PayloadPath, (sha256, daclSddl) =>
            {
                var now = clock.GetUtcNow();
                quarantine.CommitMetadata(new QuarantineEntry(
                    quarantineId, operationId, ruleId, file.Path, file.Facts.Bytes,
                    file.Facts.ModifiedUtc, sha256, now, now + QuarantineStore.Retention, daclSddl));
            });

            if (outcome.Outcome != CleanOutcome.Quarantined)
            {
                // Delete the entry directory while the external lock is still held.
                lease.AbortAndDispose();
                return new(ruleId, file.Path, CleanAction.Quarantine, outcome.Outcome, outcome.Reason, file.Facts.Bytes, 0);
            }
        }

        // Quarantined files still occupy disk space until the quarantine is emptied.
        var bytes = outcome.ActualBytes > 0 ? outcome.ActualBytes : file.Facts.Bytes;
        return new(ruleId, file.Path, CleanAction.Quarantine, CleanOutcome.Quarantined, CleanReason.None,
            bytes, 0, quarantineId, outcome.Sha256);
    }

    private static bool IsDiskFull(Exception e) => (e.HResult & 0xFFFF) is 112 or 39;
}

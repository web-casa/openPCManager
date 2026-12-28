using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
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

namespace OpenPCManager.App.ViewModels;

public sealed partial class OverlayViewModel
{
    public void RequestReal(OperationPlan plan, ScanSnapshot snapshot, bool fromFile = false)
    {
        if (!CanExecutePlan(plan))
        {
            Preview(plan, fromFile, alphaLowOnly: CanExecuteReal);
            return;
        }

        var chosen = plan.Entries.Where(e => e.Kind == ActionKind.Clean).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        if (snapshot.Candidates.Any(c => chosen.Contains(c.Rule.Id) && c.Rule.Risk > MaxExecutableRisk))
        {
            Preview(plan, fromFile, alphaLowOnly: true);
            return;
        }

        if (IsRunning || plan.Entries.Count == 0)
        {
            return;
        }

        ClearPending();
        if (!_gate.Propose(plan, snapshot))
        {
            return;
        }

        _pendingPlan = plan;
        _pendingSnapshot = snapshot;
        _fromFile = fromFile;
        _alphaLowOnly = false;
        HasQuarantineWarning = snapshot.Candidates.Any(c => chosen.Contains(c.Rule.Id) && c.Rule.Action == CleanAction.Quarantine);
        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        Summary = Describe("Confirm_Summary", plan);
        NeedsNetwork = plan.NeedsNetwork;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = false;
        Warning = ScanWarning(plan.ScanStatus);
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    /// <summary>Proposes emptying the exact confirmed quarantine entries via a one-time purge capability.</summary>
    public void RequestEmptyQuarantine(
        IReadOnlySet<string> ids, long bytes, Func<ApprovedQuarantinePurge, CancellationToken, PurgeResult> emptyAction)
    {
        if (IsRunning || ids.Count == 0)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeQuarantinePurge(ids, bytes))
        {
            return;
        }

        _pendingEmptyQuarantine = (ids, bytes, emptyAction);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", "quarantine-purge");
        var text = Loc.Format("History_QuarantineSize", ids.Count, Text.Size(bytes));
        Lines = [new ResultLine(Loc.Get("History_EmptyQuarantine"), Text.Size(bytes))];
        Summary = text;
        NeedsNetwork = false;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = false;
        Warning = "";
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    /// <summary>Proposes restoring one quarantined item via a one-time restore capability, executed off the UI thread.</summary>
    public void RequestRestoreQuarantine(
        string entryId, string title, long bytes,
        Func<ApprovedQuarantineRestore, CancellationToken, RestoreResult> restoreAction,
        Action<string>? onResultMessage = null)
    {
        if (IsRunning || string.IsNullOrWhiteSpace(entryId))
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeQuarantineRestore(entryId, bytes))
        {
            return;
        }

        _pendingRestoreQuarantine = (entryId, title, bytes, restoreAction, onResultMessage);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", entryId[..Math.Min(8, entryId.Length)]);
        Lines = [new ResultLine(title, Text.Size(bytes))];
        Summary = title;
        NeedsNetwork = false;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = false;
        Warning = "";
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }


    public void RequestUserFileRecycle(
        UserFileRecycleSource source,
        IReadOnlyList<UserFileRecycleTarget> targets,
        Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary> action,
        Action<UserFileRecycleSummary>? onFinished = null,
        IReadOnlyDictionary<string, int>? duplicateGroupTotalCounts = null,
        IReadOnlyList<UserFileRecycleTarget>? keptCopies = null)
    {
        if (IsRunning || targets.Count == 0)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeUserFileRecycle(source, targets, duplicateGroupTotalCounts, keptCopies))
        {
            return;
        }

        _pendingUserFileRecycle = (source, targets.ToList(), action, onFinished);
        _lastWasRecycle = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", source == UserFileRecycleSource.LargeFile ? "recycle-largefile" : "recycle-duplicatefile");
        var totalBytes = targets.Sum(t => t.ExpectedBytes);
        Summary = Loc.Format("LargeFiles_ConfirmSummary", targets.Count, Text.Size(totalBytes));
        var previewLines = targets
            .Take(50)
            .Select(t => new ResultLine(
                $"{Path.GetFileName(t.FullPath)}  ·  {Path.GetDirectoryName(t.FullPath)}",
                Text.Size(t.ExpectedBytes)))
            .ToList();
        if (targets.Count > 50)
        {
            previewLines.Add(new ResultLine(Loc.Format("LargeFiles_MoreFiles", targets.Count - 50), ""));
        }

        Lines = previewLines;
        NeedsNetwork = false;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = false;
        Warning = "";
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    /// <summary>Proposes moving verified empty leaf directories or broken local shortcuts strictly to the Recycle Bin.</summary>
    public void RequestTidyRecycle(
        TidyItemKind kind,
        IReadOnlyList<TidyRecycleTarget> targets,
        Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary> action,
        Action<TidyRecycleSummary>? onFinished = null)
    {
        if (IsRunning || targets.Count == 0)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeTidyRecycle(kind, targets))
        {
            return;
        }

        _pendingTidyRecycle = (kind, targets.ToList(), action, onFinished);
        _lastWasRecycle = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", kind == TidyItemKind.EmptyDirectory ? "tidy-empty-dirs" : "tidy-broken-shortcuts");
        Summary = Loc.Format(
            kind == TidyItemKind.EmptyDirectory ? "Tidy_ConfirmDirsSummary" : "Tidy_ConfirmShortcutsSummary",
            targets.Count);
        var previewLines = targets
            .Take(50)
            .Select(t => new ResultLine(
                $"{Path.GetFileName(t.FullPath)}  ·  {Path.GetDirectoryName(t.FullPath)}",
                Loc.Get("Tidy_ToRecycleBin")))
            .ToList();
        if (targets.Count > 50)
        {
            previewLines.Add(new ResultLine(Loc.Format("LargeFiles_MoreFiles", targets.Count - 50), ""));
        }

        Lines = previewLines;
        NeedsNetwork = false;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = false;
        Warning = "";
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }


    private async Task<bool> TryConfirmCleanupAsync()
    {
        if (_pendingSnapshot is { } snapshot && _pendingPlan is { } pendingPlan && _executeClean is { } execute)
        {
            ClearPending();
            var approval = _gate.Approve(pendingPlan, snapshot);
            if (approval is null)
            {
                ShowExpired();
                return true;
            }

            var chosen = pendingPlan.Entries.Where(e => e.Kind == ActionKind.Clean).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            var totalFiles = snapshot.Candidates.Where(c => chosen.Contains(c.Rule.Id)).Sum(c => c.Files.Count);
            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Format("Clean_Progress", 0, totalFiles, Text.Size(0));
            var progress = new Progress<CleanProgress>(p =>
            {
                ProgressText = Loc.Format("Clean_Progress", p.Completed, p.Total, Text.Size(p.ProcessedBytes));
            });

            try
            {
                var run = Task.Run(() => execute(approval, progress, cts.Token));
                _activeTask = run;
                var summary = await run;
                Loc.Use();
                ShowCleanResult(summary);
                NotifyRealCleanFinished();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                NotifyRealCleanFinished();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return true;
        }

        if (_pendingEmptyQuarantine is { } empty)
        {
            ClearPending();
            var approvedPurge = _gate.ApproveQuarantinePurge(empty.Ids);
            if (approvedPurge is null)
            {
                ShowExpired();
                return true;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("History_EmptyQuarantine");
            try
            {
                var run = Task.Run(() => empty.EmptyAction(approvedPurge, cts.Token));
                _activeTask = run;
                var purged = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsFailedResult = false;
                IsRealResult = true;
                IsCancelledResult = purged.Cancelled;
                Summary = purged.Cancelled || purged.RemainingEntries > 0
                    ? Loc.Format("History_EmptiedPartial", purged.RemovedEntries, Text.Size(purged.FreedBytes), purged.RemainingEntries)
                    : Loc.Format("History_Emptied", purged.RemovedEntries, Text.Size(purged.FreedBytes));
                Lines = [];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                NotifyRealCleanFinished();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("History_EmptyFailed");
                NotifyRealCleanFinished();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return true;
        }

        if (_pendingRestoreQuarantine is { } restore)
        {
            ClearPending();
            var approvedRestore = _gate.ApproveQuarantineRestore(restore.EntryId);
            if (approvedRestore is null)
            {
                ShowExpired();
                return true;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("History_Restoring");
            try
            {
                var run = Task.Run(() => restore.RestoreAction(approvedRestore, cts.Token));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                var message = result.Status switch
                {
                    RestoreStatus.Restored => Loc.Get("History_RestoreOk"),
                    RestoreStatus.TargetExists => Loc.Get("History_RestoreExists"),
                    RestoreStatus.Cancelled => Loc.Get("History_RestoreCancelled"),
                    _ => Loc.Get("History_RestoreFailed"),
                };
                restore.OnResultMessage?.Invoke(message);
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = result.Status == RestoreStatus.Cancelled;
                IsFailedResult = result.Status is not RestoreStatus.Restored and not RestoreStatus.TargetExists and not RestoreStatus.Cancelled;
                Summary = message;
                Lines = [new ResultLine(restore.Title, Text.Size(restore.Bytes))];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                var failMsg = Loc.Get("History_RestoreFailed");
                restore.OnResultMessage?.Invoke(failMsg);
                ShowIoFailed("History_RestoreFailed");
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return true;
        }

        if (_pendingUserFileRecycle is { } recycleJob)
        {
            ClearPending();
            var approvedRecycle = _gate.ApproveUserFileRecycle(recycleJob.Source, recycleJob.Targets);
            if (approvedRecycle is null)
            {
                ShowExpired();
                return true;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Format("LargeFiles_RecycleProgress", 0, recycleJob.Targets.Count);
            var progress = new Progress<(int Done, int Total, string Name)>(p =>
            {
                ProgressText = Loc.Format("LargeFiles_RecycleProgress", p.Done, p.Total);
            });
            try
            {
                var run = Task.Run(() => recycleJob.Action(approvedRecycle, cts.Token, progress));
                _activeTask = run;
                var summary = await run;
                Loc.Use();
                var recycledCount = summary.Files.Count(f => f.Outcome == RecycleFileOutcome.Recycled);
                var lines = new List<ResultLine>();
                if (recycledCount > 0)
                {
                    lines.Add(new ResultLine(
                        Loc.Format("LargeFiles_RecycledLine", recycledCount), Text.Size(summary.RecycledBytes)));
                }

                foreach (var group in summary.Files.Where(f => f.Outcome == RecycleFileOutcome.Skipped).GroupBy(f => f.Reason))
                {
                    lines.Add(new ResultLine(
                        Loc.Format("Clean_SkippedCount", group.Count(), Loc.Get("RecycleReason_" + group.Key)), ""));
                }

                foreach (var group in summary.Files.Where(f => f.Outcome == RecycleFileOutcome.Failed).GroupBy(f => f.Reason))
                {
                    lines.Add(new ResultLine(
                        Loc.Format("Clean_FailedCount", group.Count(), Loc.Get("RecycleReason_" + group.Key)), ""));
                }

                _lastWasRecycle = true;
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = summary.Cancelled;
                IsFailedResult = recycledCount == 0 && summary.Files.Any(f => f.Outcome == RecycleFileOutcome.Failed);
                Summary = Loc.Format("LargeFiles_RecycleResultSummary", recycledCount, Text.Size(summary.RecycledBytes));
                Lines = lines;
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                recycleJob.OnFinished?.Invoke(summary);
                NotifyRealCleanFinished();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                _lastWasRecycle = false;
                ShowIoFailed("Clean_IoFailed");
                NotifyRealCleanFinished();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return true;
        }

        if (_pendingTidyRecycle is { } tidyJob)
        {
            ClearPending();
            var approvedTidy = _gate.ApproveTidyRecycle(tidyJob.Kind, tidyJob.Targets);
            if (approvedTidy is null)
            {
                ShowExpired();
                return true;
            }

            IsRunning = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            ProgressText = Loc.Format("Tidy_Progress", 0, tidyJob.Targets.Count);
            var progress = new Progress<(int Done, int Total, string Name)>(p =>
            {
                ProgressText = Loc.Format("Tidy_Progress", p.Done, p.Total);
            });
            try
            {
                var run = Task.Run(() => tidyJob.Action(approvedTidy, token, progress));
                _activeTask = run;
                var summary = await run;
                Loc.Use();
                var recycled = summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Recycled);
                var skipped = summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Skipped);
                var failed = summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Failed);
                _lastWasRecycle = true;
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = summary.Cancelled;
                IsFailedResult = failed > 0 && recycled == 0;
                Summary = Loc.Format("Tidy_RecycleDone", recycled, skipped, failed);
                Lines = summary.Items
                    .Take(50)
                    .Select(i => new ResultLine(
                        Path.GetFileName(i.FullPath),
                        Loc.Get("RecycleOutcome_" + i.Outcome)))
                    .ToList();
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                OnPropertyChanged(nameof(Note));
                tidyJob.OnFinished?.Invoke(summary);
                NotifyRealCleanFinished();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Tidy_RecycleFailed");
                NotifyRealCleanFinished();
            }
            finally
            {
                _activeTask = null;
                _cts?.Dispose();
                _cts = null;
                IsRunning = false;
            }

            return true;
        }


        return false;
    }
}

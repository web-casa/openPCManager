using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

public sealed record ResultLine(string Name, string SizeText)
{
    public override string ToString() => Name;
}

/// <summary>
/// The one confirm-then-execute path shared by every flow. Sample actions only simulate results;
/// real cleanup runs only when an executor is supplied (strictly scoped to a test root in Stage 3)
/// and always goes through <see cref="ApprovalGate"/>.
/// </summary>
public sealed partial class OverlayViewModel : ObservableObject
{
    private readonly ApprovalGate _gate = new();
    private readonly Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? _executeClean;
    private readonly Action? _onRealCleanFinished;
    private OperationPlan? _pendingPlan;
    private ScanSnapshot? _pendingSnapshot;
    private (IReadOnlySet<string> Ids, long Bytes, Func<IReadOnlySet<string>, CancellationToken, PurgeResult> EmptyAction)? _pendingEmptyQuarantine;
    private CancellationTokenSource? _cts;
    private Task? _activeTask;
    private bool _fromFile;

    public OverlayViewModel(
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? executeClean = null,
        Action? onRealCleanFinished = null)
    {
        _executeClean = executeClean;
        _onRealCleanFinished = onRealCleanFinished;
    }

    public bool CanExecuteReal => _executeClean is not null;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial bool IsResult { get; private set; }

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    /// <summary>A list to look at. There is nothing to approve, only to close.</summary>
    [ObservableProperty]
    public partial bool IsPreview { get; private set; }

    public bool IsConfirm => !IsResult && !IsPreview && !IsRunning;

    public bool CanClose => IsResult || IsPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultHeading))]
    public partial bool IsRealResult { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultHeading))]
    public partial bool IsCancelledResult { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultHeading))]
    [NotifyPropertyChangedFor(nameof(Weather))]
    public partial bool IsFailedResult { get; private set; }

    public string ResultHeading => Loc.Get(
        IsFailedResult ? "Clean_FailedTitle"
        : IsCancelledResult ? "Clean_CancelledTitle"
        : IsRealResult ? "Clean_ResultTitle"
        : "Result_Title");

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpaceDetail))]
    public partial string SpaceDetail { get; private set; } = "";

    public bool HasSpaceDetail => SpaceDetail.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    public partial bool HasQuarantineWarning { get; private set; }

    /// <summary>Said with a list that came from a scan which did not read everything.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string Warning { get; private set; } = "";

    public bool HasWarning => Warning.Length > 0;

    public string Note =>
        IsRunning ? ""
        : IsPreview ? Loc.Get(_fromFile ? "Preview_FromFile" : "Preview_Note")
        : IsResult ? Loc.Get(IsRealResult && HasQuarantineWarning ? "Clean_QuarantineSpaceNote" : "Result_Note")
        : _pendingSnapshot is not null ? Loc.Get(HasQuarantineWarning ? "Confirm_QuarantineNote" : "Confirm_RealNote")
        : _pendingEmptyQuarantine is not null ? Loc.Get("History_QuarantineNote")
        : Loc.Get("Result_Note");

    /// <summary>The sky over the dialog clears once the work is done.</summary>
    public Weather Weather => IsResult && !IsFailedResult ? Weather.Clear : HealthSnapshot.Sample.Weather;

    [ObservableProperty]
    public partial string PlanId { get; private set; } = "";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial bool NeedsNetwork { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ResultLine> Lines { get; private set; } = [];

    partial void OnIsResultChanged(bool value)
    {
        OnPropertyChanged(nameof(IsConfirm));
        OnPropertyChanged(nameof(CanClose));
        OnPropertyChanged(nameof(Weather));
        OnPropertyChanged(nameof(Note));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsConfirm));
        OnPropertyChanged(nameof(CanClose));
        OnPropertyChanged(nameof(Weather));
        OnPropertyChanged(nameof(Note));
    }

    partial void OnIsPreviewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsConfirm));
        OnPropertyChanged(nameof(CanClose));
        OnPropertyChanged(nameof(Note));
    }

    /// <summary>
    /// Shows what a plan from a real scan contains. It never reaches the approval gate, so
    /// preview-only builds cannot clean and never look as if they had.
    /// </summary>
    public void Preview(OperationPlan plan, bool fromFile = false)
    {
        if (IsRunning || plan.Entries.Count == 0)
        {
            return;
        }

        _gate.Cancel();
        ClearPending();
        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        Summary = Describe("Confirm_Summary", plan);
        NeedsNetwork = plan.NeedsNetwork;
        HasQuarantineWarning = false;
        SpaceDetail = "";
        ProgressText = "";
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        IsResult = false;
        IsPreview = true;
        _fromFile = fromFile;
        Warning = ScanWarning(plan.ScanStatus);
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    /// <summary>
    /// Proposes a real cleanup plan bound to its snapshot. Falls back to read-only preview when
    /// no executor is attached.
    /// </summary>
    public void RequestReal(OperationPlan plan, ScanSnapshot snapshot, bool fromFile = false)
    {
        if (_executeClean is null)
        {
            Preview(plan, fromFile);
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
        var chosen = plan.Entries.Where(e => e.Kind == ActionKind.Clean).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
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

    /// <summary>Proposes emptying the exact confirmed quarantine entries through the shared approval gate.</summary>
    public void RequestEmptyQuarantine(
        IReadOnlySet<string> ids, long bytes, Func<IReadOnlySet<string>, CancellationToken, PurgeResult> emptyAction)
    {
        if (IsRunning || ids.Count == 0)
        {
            return;
        }

        ClearPending();
        var entries = ids
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .Select(id => new PlanEntry(id, ActionKind.Clean))
            .ToList();
        var plan = new OperationPlan(entries) { ExactBytes = bytes };
        if (!_gate.Propose(plan))
        {
            return;
        }

        _pendingEmptyQuarantine = (ids, bytes, emptyAction);
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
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

    public void Request(OperationPlan plan)
    {
        if (IsRunning)
        {
            return;
        }

        ClearPending();
        if (!_gate.Propose(plan))
        {
            return;
        }

        HasQuarantineWarning = false;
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
        Warning = "";
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsRunning)
        {
            return;
        }

        if (_pendingSnapshot is { } snapshot && _pendingPlan is { } pendingPlan && _executeClean is { } execute)
        {
            ClearPending();
            var approval = _gate.Approve(pendingPlan, snapshot);
            if (approval is null)
            {
                ShowExpired();
                return;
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
            catch (InvalidOperationException)
            {
                Loc.Use();
                ShowExpired();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

            return;
        }

        if (_pendingEmptyQuarantine is { } empty)
        {
            ClearPending();
            if (_gate.Approve() is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("History_EmptyQuarantine");
            try
            {
                var run = Task.Run(() => empty.EmptyAction(empty.Ids, cts.Token));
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

            return;
        }

        if (_gate.Approve() is { } plan)
        {
            ShowResult(plan);
        }
    }

    [RelayCommand]
    private void CancelRun() => _cts?.Cancel();

    /// <summary>Requests cancellation and briefly waits for any active background operation during exit.</summary>
    public void CancelAndWait(TimeSpan timeout)
    {
        _cts?.Cancel();
        try
        {
            _activeTask?.Wait(timeout);
        }
        catch (AggregateException)
        {
            // Exit path: background operation failure is already recorded in its journal.
        }
    }

    /// <summary>Draws the result screen for screenshots. Nothing is proposed or approved.</summary>
    public void PreviewResult(OperationPlan plan)
    {
        _gate.Cancel();
        ClearPending();
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        IsPreview = false;
        IsRealResult = false;
        IsCancelledResult = false;
        IsFailedResult = false;
        SpaceDetail = "";
        Warning = "";
        ShowResult(plan);
        IsOpen = true;
    }

    private void ShowCleanResult(CleanSummary summary)
    {
        var lines = new List<ResultLine>();
        foreach (var group in summary.Files.GroupBy(f => f.RuleId))
        {
            var deleted = group.Where(f => f.Outcome == CleanOutcome.Deleted).ToList();
            if (deleted.Count > 0)
            {
                lines.Add(new ResultLine(Loc.Format("Clean_LineDone", Loc.Get("Item_" + group.Key), deleted.Count),
                    Text.Size(deleted.Sum(f => f.Bytes))));
            }

            var quarantined = group.Where(f => f.Outcome == CleanOutcome.Quarantined).ToList();
            if (quarantined.Count > 0)
            {
                lines.Add(new ResultLine(Loc.Format("Clean_LineQuarantined", Loc.Get("Item_" + group.Key), quarantined.Count),
                    Text.Size(quarantined.Sum(f => f.Bytes))));
            }
        }

        // Report skip and fail reasons by count only: never echo raw file paths in the summary.
        foreach (var group in summary.Files.Where(f => f.Outcome == CleanOutcome.Skipped).GroupBy(f => f.Reason))
        {
            lines.Add(new ResultLine(Loc.Format("Clean_SkippedCount", group.Count(), Loc.Get("CleanReason_" + group.Key)), ""));
        }

        foreach (var group in summary.Files.Where(f => f.Outcome == CleanOutcome.Failed).GroupBy(f => f.Reason))
        {
            lines.Add(new ResultLine(Loc.Format("Clean_FailedCount", group.Count(), Loc.Get("CleanReason_" + group.Key)), ""));
        }

        var processedCount = summary.Files.Count(f => f.Outcome is CleanOutcome.Deleted or CleanOutcome.Quarantined);
        HasQuarantineWarning = summary.Files.Any(f => f.Outcome == CleanOutcome.Quarantined);
        Summary = Loc.Format("Clean_ResultSummary", processedCount, Text.Size(summary.ProcessedBytes));
        Lines = lines;
        SpaceDetail = summary.DiskFreeGain is { } gain ? Loc.Format("Clean_DiskGain", Text.Size(gain)) : "";
        NeedsNetwork = false;
        IsRealResult = true;
        IsCancelledResult = summary.Cancelled;
        IsFailedResult = false;
        IsResult = true;
    }

    private void ShowIoFailed(string warningKey)
    {
        HasQuarantineWarning = false;
        IsRealResult = true;
        IsCancelledResult = false;
        IsFailedResult = true;
        Summary = Loc.Get("Clean_FailedTitle");
        Lines = [];
        SpaceDetail = "";
        Warning = Loc.Get(warningKey);
        NeedsNetwork = false;
        IsResult = true;
    }

    private void NotifyRealCleanFinished()
    {
        try
        {
            _onRealCleanFinished?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // History.Load() also handles IO errors; never let a refresh failure crash the dialog.
        }
    }

    private void ShowExpired()
    {
        Warning = Loc.Get("Clean_Expired");
        IsRunning = false;
        IsResult = false;
        IsFailedResult = false;
        IsPreview = true;
        OnPropertyChanged(nameof(Note));
    }

    private void ShowResult(OperationPlan plan)
    {
        Summary = Describe("Result_Text", plan);
        NeedsNetwork = false;
        IsResult = true;
    }

    [RelayCommand]
    private void Close()
    {
        if (IsRunning)
        {
            return;
        }

        _gate.Cancel();
        ClearPending();
        IsOpen = false;
    }

    private void ClearPending()
    {
        _pendingPlan = null;
        _pendingSnapshot = null;
        _pendingEmptyQuarantine = null;
    }

    private static string ScanWarning(ScanStatus? status) => status switch
    {
        ScanStatus.Cancelled => Loc.Get("Scan_Cancelled"),
        ScanStatus.Partial => Loc.Get("Scan_Partial"),
        _ => "",
    };

    // Only plans that free disk space mention a size.
    private static string Describe(string key, OperationPlan plan) =>
        plan.ExactBytes is { } bytes ? Loc.Format(key, plan.Entries.Count, Text.Size(bytes))
        : plan.TotalGb > 0 ? Loc.Format(key, plan.Entries.Count, Text.Gb(plan.TotalGb))
        : Loc.Format(key + "Plain", plan.Entries.Count);

    private static List<ResultLine> Describe(OperationPlan plan) => plan.Entries
        .Select(e => new ResultLine(Text.NameOf(e),
            e.Kind != ActionKind.Clean ? "" : plan.ScanId is null ? Text.Gb(e.SizeGb) : Text.Size(e.Bytes)))
        .ToList();
}

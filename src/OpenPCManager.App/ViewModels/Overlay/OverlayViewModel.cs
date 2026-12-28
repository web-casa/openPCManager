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

public sealed record ResultLine(string Name, string SizeText)
{
    public override string ToString() => Name;
}

/// <summary>
/// The one confirm-then-execute path shared by every flow. Sample actions only simulate results;
/// real cleanup always goes through <see cref="ApprovalGate"/> and is capped at
/// <see cref="MaxExecutableRisk"/>.
/// </summary>
public sealed partial class OverlayViewModel : ObservableObject
{
    private readonly ApprovalGate _gate;
    private readonly Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? _executeClean;
    private readonly Action? _onRealCleanFinished;
    private OperationPlan? _pendingPlan;
    private ScanSnapshot? _pendingSnapshot;
    private (IReadOnlySet<string> Ids, long Bytes, Func<ApprovedQuarantinePurge, CancellationToken, PurgeResult> EmptyAction)? _pendingEmptyQuarantine;
    private (string EntryId, string Title, long Bytes, Func<ApprovedQuarantineRestore, CancellationToken, RestoreResult> RestoreAction, Action<string>? OnResultMessage)? _pendingRestoreQuarantine;
    private (IReadOnlyList<ProcessTarget> Targets, IReadOnlyList<BackgroundAppGroup> Groups, Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary> Action, Action? OnFinished)? _pendingProcessClose;
    private (IReadOnlyList<StartupChangeRequest> Changes, StartupEntryState TargetState, Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary> Action, Action? OnFinished)? _pendingStartupChange;
    private (HelperRequest Request, string ConfirmNoteKey, Func<ApprovedHelperAction, CancellationToken, HelperResponse> Action, Action? OnFinished, Action<HelperResponse>? OnResult)? _pendingHelperAction;
    private (InstalledSoftware App, Func<ApprovedUninstall, CancellationToken, UninstallResult> Action, Action? OnFinished, Action<UninstallResult>? OnResult)? _pendingUninstall;
    private (IReadOnlyList<string> ItemIds, bool IsRestore, Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary> Action, Action? OnFinished)? _pendingLeftover;
    private (PopupRuleChangeRequest Request, string DisplayName, Func<ApprovedPopupRuleChange, PopupRuleChangeResult> Action, Action? OnFinished)? _pendingPopupRule;
    private (HardeningChangeRequest Request, string DisplayName, Func<ApprovedHardeningChange, HardeningChangeResult> Action, Action? OnFinished)? _pendingHardening;
    private (ContextMenuChangeRequest Request, string DisplayName, Func<ApprovedContextMenuChange, ContextMenuChangeResult> Action, Action? OnFinished)? _pendingContextMenu;
    private (UserFileRecycleSource Source, IReadOnlyList<UserFileRecycleTarget> Targets, Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary> Action, Action<UserFileRecycleSummary>? OnFinished)? _pendingUserFileRecycle;
    private (NetworkFixRequest Request, string Title, string Summary, Func<ApprovedNetworkFix, NetworkFixResult> Action, Action<NetworkFixResult>? OnFinished)? _pendingNetworkFix;
    private (TidyItemKind Kind, List<TidyRecycleTarget> Targets, Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary> Action, Action<TidyRecycleSummary>? OnFinished)? _pendingTidyRecycle;
    private (WinGetActionRequest Request, Func<ApprovedWinGetAction, CancellationToken, Task<WinGetUpgradeResult>> Action, Action? OnFinished, Action<WinGetUpgradeResult>? OnResult)? _pendingWinGetAction;
    private (UserEnvPathChangeRequest Request, Func<ApprovedUserEnvPathChange, UserEnvPathChangeResult> Action, Action? OnFinished, Action<UserEnvPathChangeResult>? OnResult)? _pendingUserEnvPath;
    private CancellationTokenSource? _cts;
    private Task? _activeTask;
    private bool _fromFile;
    private bool _alphaLowOnly;

    public OverlayViewModel(
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? executeClean = null,
        Action? onRealCleanFinished = null,
        Risk maxExecutableRisk = Risk.Review,
        bool isTestRoot = true)
    {
        _executeClean = executeClean;
        _onRealCleanFinished = onRealCleanFinished;
        MaxExecutableRisk = maxExecutableRisk;
        IsTestRoot = isTestRoot;
        _gate = new ApprovalGate(maxRisk: maxExecutableRisk);
    }

    public bool CanExecuteReal => _executeClean is not null;
    public Risk MaxExecutableRisk { get; }
    public bool IsTestRoot { get; }

    public bool CanExecutePlan(OperationPlan? plan) =>
        CanExecuteReal
        && plan is { Entries.Count: > 0 }
        && plan.Entries.All(e => e.Kind != ActionKind.Clean || (e.Risk is { } r && r <= MaxExecutableRisk));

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
        : IsPreview ? Loc.Get(_alphaLowOnly ? "Preview_AlphaLowOnly" : _fromFile ? "Preview_FromFile" : "Preview_Note")
        : IsResult ? Loc.Get(IsRealResult && _lastWasRecycle ? "LargeFiles_ResultRecycleNote" : IsRealResult && HasQuarantineWarning ? "Clean_QuarantineSpaceNote" : "Result_Note")
        : _pendingSnapshot is not null ? Loc.Get(HasQuarantineWarning ? "Confirm_QuarantineNote" : IsTestRoot ? "Confirm_RealNote" : "Confirm_RealUserNote")
        : _pendingEmptyQuarantine is not null ? Loc.Get("History_QuarantineNote")
        : _pendingRestoreQuarantine is not null ? Loc.Get("History_RestoreConfirmNote")
        : _pendingProcessClose is not null ? Loc.Get("Boost_ConfirmNote")
        : _pendingStartupChange is { TargetState: StartupEntryState.Disabled } ? Loc.Get("Startup_ConfirmDisableNote")
        : _pendingStartupChange is not null ? Loc.Get("Startup_ConfirmEnableNote")
        : _pendingHelperAction is { } helperPending ? Loc.Get(helperPending.ConfirmNoteKey)
        : _pendingUninstall is not null ? Loc.Get("Uninstall_ConfirmNote")
        : _pendingLeftover is { IsRestore: true } ? Loc.Get("Leftovers_RestoreConfirmNote")
        : _pendingLeftover is not null ? Loc.Get("Leftovers_RemoveConfirmNote")
        : _pendingPopupRule is { Request.Kind: PopupRuleChangeKind.Add } ? Loc.Get("Popups_ConfirmAddNote")
        : _pendingPopupRule is not null ? Loc.Get("Popups_ConfirmRemoveNote")
        : _pendingHardening is { Request.Restore: true } ? Loc.Get("Hardening_ConfirmRestoreNote")
        : _pendingHardening is not null ? Loc.Get("Hardening_ConfirmApplyNote")
        : _pendingContextMenu is { Request.Disable: true } ? Loc.Get("ContextMenu_ConfirmDisableNote")
        : _pendingContextMenu is not null ? Loc.Get("ContextMenu_ConfirmEnableNote")
        : _pendingUserFileRecycle is { Source: UserFileRecycleSource.DuplicateFile } ? Loc.Get("Duplicates_ConfirmRecycleNote")
        : _pendingUserFileRecycle is not null ? Loc.Get("LargeFiles_ConfirmRecycleNote")
        : _pendingNetworkFix is { Request.Kind: NetworkFixKind.DisableUserProxy } ? Loc.Get("Network_ConfirmDisableProxyNote")
        : _pendingNetworkFix is { Request.Kind: NetworkFixKind.RestoreUserProxy } ? Loc.Get("Network_ConfirmRestoreProxyNote")
        : _pendingNetworkFix is not null ? Loc.Get("Network_ConfirmFlushDnsNote")
        : _pendingTidyRecycle is not null ? Loc.Get("Tidy_ConfirmRecycleNote")
        : _pendingWinGetAction is not null ? Loc.Get("Uninstall_WinGetConfirmNote")
        : _pendingUserEnvPath is not null ? Loc.Get("Toolbox_EnvConfirmNote")
        : Loc.Get("Result_Note");

    private bool _lastWasRecycle;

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
    public void Preview(OperationPlan plan, bool fromFile = false, bool alphaLowOnly = false)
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
        _alphaLowOnly = alphaLowOnly;
        Warning = ScanWarning(plan.ScanStatus);
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    /// <summary>
    /// Proposes a real cleanup plan bound to its snapshot. Falls back to read-only preview when
    /// no executor is attached or the plan exceeds <see cref="MaxExecutableRisk"/>.
    /// </summary>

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

        if (await TryConfirmCleanupAsync())
        {
            return;
        }

        if (await TryConfirmHelperAsync())
        {
            return;
        }

        if (await TryConfirmSystemAsync())
        {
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
        _pendingRestoreQuarantine = null;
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
        _lastWasRecycle = false;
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

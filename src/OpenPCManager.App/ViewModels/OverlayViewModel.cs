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

    /// <summary>Proposes gracefully closing the selected user background app groups via a one-time capability.</summary>
    public void RequestProcessClose(
        IReadOnlyList<BackgroundAppGroup> selectedGroups,
        Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int Completed, int Total, string Name)>, ProcessCloseSummary> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || selectedGroups.Count == 0)
        {
            return;
        }

        var targets = selectedGroups
            .SelectMany(g => g.Instances)
            .Select(i => new ProcessTarget(i.Pid, i.StartTimeUtc, i.ImageName, i.ExecutablePath))
            .ToList();
        ClearPending();
        if (!_gate.ProposeProcessClose(targets))
        {
            return;
        }

        _pendingProcessClose = (targets, selectedGroups, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", "boost-close");
        Lines = selectedGroups.Select(g => new ResultLine(g.DisplayName, Text.Size(g.TotalWorkingSetBytes))).ToList();
        Summary = Loc.Format("Confirm_Summary", selectedGroups.Count, Text.Size(selectedGroups.Sum(g => g.TotalWorkingSetBytes)));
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

    /// <summary>Proposes disabling or restoring specific current-user startup entries via a one-time capability.</summary>
    public void RequestStartupChange(
        IReadOnlyList<StartupEntry> entries, StartupEntryState targetState,
        Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || entries.Count == 0)
        {
            return;
        }

        var changes = entries.Select(e => new StartupChangeRequest(e.Id, targetState)).ToList();
        ClearPending();
        if (!_gate.ProposeStartupChange(changes))
        {
            return;
        }

        _pendingStartupChange = (changes, targetState, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", targetState == StartupEntryState.Disabled ? "startup-disable" : "startup-restore");
        Lines = entries.Select(e => new ResultLine(e.Name, "")).ToList();
        Summary = Loc.Format(
            targetState == StartupEntryState.Disabled ? "Startup_Disable" : "Startup_RestoreSummary",
            entries.Count);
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

    /// <summary>Proposes one fixed privileged helper operation (machine startup or Defender PUA) via a one-time capability.</summary>
    public void RequestHelperAction(
        HelperRequest request,
        string planIdLabel,
        string summary,
        IReadOnlyList<ResultLine> lines,
        string confirmNoteKey,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse> executeAction,
        Action? onFinished = null,
        Action<HelperResponse>? onResult = null)
    {
        if (IsRunning || !request.Validate(out _))
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeHelperAction(request))
        {
            return;
        }

        _pendingHelperAction = (request, confirmNoteKey, executeAction, onFinished, onResult);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", planIdLabel);
        Lines = lines;
        Summary = summary;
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

    /// <summary>Proposes an explicit WinGet install or upgrade via a one-time capability (never auto-accepts agreements).</summary>
    public void RequestWinGetAction(
        WinGetActionRequest request,
        Func<ApprovedWinGetAction, CancellationToken, Task<WinGetUpgradeResult>> executeAction,
        Action? onFinished = null,
        Action<WinGetUpgradeResult>? onResult = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(executeAction);
        if (IsRunning || !WinGetPolicy.IsValidPackageId(request.PackageId))
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeWinGetAction(request))
        {
            return;
        }

        _pendingWinGetAction = (request, executeAction, onFinished, onResult);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", request.Kind == WinGetActionKind.Install ? "winget-install" : "winget-upgrade");
        Lines = [new ResultLine(request.DisplayName, request.PackageId)];
        Summary = Loc.Format(
            request.Kind == WinGetActionKind.Install ? "Uninstall_WinGetConfirmInstall" : "Uninstall_WinGetConfirmUpgrade",
            request.DisplayName);
        NeedsNetwork = true;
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

    /// <summary>Proposes a current-user PATH edit or backup restore via a one-time capability.</summary>
    public void RequestUserEnvPathChange(
        UserEnvPathChangeRequest request,
        string summary,
        IReadOnlyList<ResultLine> lines,
        Func<ApprovedUserEnvPathChange, UserEnvPathChangeResult> executeAction,
        Action? onFinished = null,
        Action<UserEnvPathChangeResult>? onResult = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(executeAction);
        if (IsRunning || !UserEnvPathEngine.IsValidRequest(request))
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeUserEnvPathChange(request))
        {
            return;
        }

        _pendingUserEnvPath = (request, executeAction, onFinished, onResult);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", request.RestoreBackupId is not null ? "envpath-restore" : "envpath-edit");
        Lines = lines;
        Summary = summary;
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

    /// <summary>Proposes launching a single vendor uninstaller or Store removal via a one-time capability.</summary>
    public void RequestUninstall(
        InstalledSoftware app,
        Func<ApprovedUninstall, CancellationToken, UninstallResult> executeAction,
        Action? onFinished = null,
        Action<UninstallResult>? onResult = null)
    {
        if (IsRunning || app.IsProtected)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeUninstall(app))
        {
            return;
        }

        _pendingUninstall = (app, executeAction, onFinished, onResult);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", "uninstall");
        Lines = [new ResultLine(app.Name, app.Version)];
        Summary = Loc.Format("Uninstall_ConfirmSummary", app.Name);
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

    /// <summary>Proposes removing selected current-user leftovers with backup-before-delete via a one-time capability.</summary>
    public void RequestLeftoverChange(
        IReadOnlyList<LeftoverItem> items,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || items.Count == 0)
        {
            return;
        }

        var ids = items.Select(i => i.Id).ToList();
        ClearPending();
        if (!_gate.ProposeLeftoverChange(ids, isRestore: false))
        {
            return;
        }

        _pendingLeftover = (ids, false, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", "leftover-remove");
        Lines = items.Select(i => new ResultLine(i.Name, "")).ToList();
        Summary = Loc.Format("Leftovers_Remove", items.Count);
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

    /// <summary>Proposes restoring one backed-up leftover entry via a one-time capability.</summary>
    public void RequestLeftoverRestore(
        LeftoverBackupRecord backup,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning)
        {
            return;
        }

        var ids = new[] { backup.Id };
        ClearPending();
        if (!_gate.ProposeLeftoverChange(ids, isRestore: true))
        {
            return;
        }

        _pendingLeftover = (ids, true, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", "leftover-restore");
        Lines = [new ResultLine(backup.Name, "")];
        Summary = Loc.Format("Leftovers_RestoreSummary", backup.Name);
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

    /// <summary>Proposes adding or removing a popup blocking rule via a one-time capability.</summary>
    public void RequestPopupRuleChange(
        PopupRuleChangeRequest request,
        string displayName,
        Func<ApprovedPopupRuleChange, PopupRuleChangeResult> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || request is null)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposePopupRuleChange(request))
        {
            return;
        }

        _pendingPopupRule = (request, displayName, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", request.Kind == PopupRuleChangeKind.Add ? "popup-block" : "popup-remove");
        Lines = [new ResultLine(displayName, request.WindowClass ?? Loc.Get("Popups_ScopeProcess"))];
        Summary = Loc.Format(
            request.Kind == PopupRuleChangeKind.Add ? "Popups_ConfirmAddSummary" : "Popups_ConfirmRemoveSummary",
            displayName);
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

    /// <summary>Proposes applying or restoring one current-user hardening item via a one-time capability.</summary>
    public void RequestHardeningChange(
        HardeningChangeRequest request,
        string displayName,
        Func<ApprovedHardeningChange, HardeningChangeResult> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || request is null)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeHardeningChange(request))
        {
            return;
        }

        _pendingHardening = (request, displayName, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", request.Restore ? "hardening-restore" : "hardening-apply");
        Lines = [new ResultLine(displayName, "")];
        Summary = Loc.Format(
            request.Restore ? "Hardening_ConfirmRestoreSummary" : "Hardening_ConfirmApplySummary",
            displayName);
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

    /// <summary>Proposes disabling or enabling one current-user context-menu entry via a one-time capability.</summary>
    public void RequestContextMenuChange(
        ContextMenuChangeRequest request,
        string displayName,
        Func<ApprovedContextMenuChange, ContextMenuChangeResult> executeAction,
        Action? onFinished = null)
    {
        if (IsRunning || request is null)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeContextMenuChange(request))
        {
            return;
        }

        _pendingContextMenu = (request, displayName, executeAction, onFinished);
        _alphaLowOnly = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", request.Disable ? "contextmenu-disable" : "contextmenu-enable");
        Lines = [new ResultLine(displayName, "")];
        Summary = Loc.Format(
            request.Disable ? "ContextMenu_ConfirmDisableSummary" : "ContextMenu_ConfirmEnableSummary",
            displayName);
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

    /// <summary>Proposes moving specific large or duplicate files strictly to the Windows Recycle Bin.</summary>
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

    /// <summary>Proposes a reversible current-user network fix through <see cref="ApprovalGate"/>.</summary>
    public void RequestNetworkFix(
        NetworkFixRequest request,
        string title,
        string summary,
        Func<ApprovedNetworkFix, NetworkFixResult> action,
        Action<NetworkFixResult>? onFinished = null)
    {
        if (IsRunning)
        {
            return;
        }

        ClearPending();
        if (!_gate.ProposeNetworkFix(request))
        {
            return;
        }

        _pendingNetworkFix = (request, title, summary, action, onFinished);
        _lastWasRecycle = false;
        HasQuarantineWarning = false;
        PlanId = Loc.Format("Confirm_PlanId", $"network-{request.Kind.ToString().ToLowerInvariant()}");
        Summary = summary;
        Lines = [new ResultLine(title, "")];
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

            return;
        }

        if (_pendingEmptyQuarantine is { } empty)
        {
            ClearPending();
            var approvedPurge = _gate.ApproveQuarantinePurge(empty.Ids);
            if (approvedPurge is null)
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

            return;
        }

        if (_pendingRestoreQuarantine is { } restore)
        {
            ClearPending();
            var approvedRestore = _gate.ApproveQuarantineRestore(restore.EntryId);
            if (approvedRestore is null)
            {
                ShowExpired();
                return;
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

            return;
        }

        if (_pendingProcessClose is { } closeJob)
        {
            ClearPending();
            var approvedClose = _gate.ApproveProcessClose(closeJob.Targets);
            if (approvedClose is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Format("Boost_Progress", 0, closeJob.Targets.Count);
            var progress = new Progress<(int Completed, int Total, string Name)>(p =>
            {
                ProgressText = Loc.Format("Boost_Progress", p.Completed, p.Total);
            });
            try
            {
                var run = Task.Run(() => closeJob.Action(approvedClose, closeJob.Groups, cts.Token, progress));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = result.Cancelled;
                IsFailedResult = result.ClosedGroups == 0 && result.StillRunningGroups > 0;
                Summary = Loc.Format("Boost_ResultSummary", result.ClosedGroups, result.StillRunningGroups, Text.Size(result.EstimatedFreedBytes));
                Lines = result.Results
                    .Select(r => new ResultLine(
                        $"{r.DisplayName} · {Loc.Get("BoostStatus_" + r.Status)}",
                        r.FreedBytes > 0 ? Text.Size(r.FreedBytes) : ""))
                    .ToList();
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                closeJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                closeJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingStartupChange is { } startupJob)
        {
            ClearPending();
            var approvedStartup = _gate.ApproveStartupChange(startupJob.Changes);
            if (approvedStartup is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Startup_Applying");
            try
            {
                var run = Task.Run(() => startupJob.Action(approvedStartup, cts.Token));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = cts.IsCancellationRequested;
                IsFailedResult = result.SucceededCount == 0 && result.FailedCount > 0;
                Summary = Loc.Format("Startup_ResultSummary", result.SucceededCount, result.SkippedCount, result.FailedCount);
                Lines = result.Results
                    .Select(r => new ResultLine($"{r.Name} · {Loc.Get("StartupStatus_" + r.Status)}", ""))
                    .ToList();
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                startupJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                startupJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingHelperAction is { } helperJob)
        {
            ClearPending();
            var approvedHelper = _gate.ApproveHelperAction(helperJob.Request);
            if (approvedHelper is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Helper_Running");
            try
            {
                var run = Task.Run(() => helperJob.Action(approvedHelper, cts.Token));
                _activeTask = run;
                var response = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = response.Status == HelperStatus.Cancelled;
                IsFailedResult = response.Status is not HelperStatus.Succeeded and not HelperStatus.AlreadyInState and not HelperStatus.Cancelled;
                Summary = Loc.Get("HelperStatus_" + response.Status);
                var lines = new List<ResultLine>();
                if (response.ActualPuaMode is { } actual)
                {
                    lines.Add(new ResultLine(Loc.Format("Helper_ActualPua", Loc.Get("PuaMode_" + actual)), ""));
                }

                if (response.StorageReliability is { Count: > 0 } reliabilities)
                {
                    lines.Add(new ResultLine(Loc.Format("Hardware_DeepDiskResultCount", reliabilities.Count), ""));
                }

                if (response.RepairResult is { } repairResult)
                {
                    lines.Add(new ResultLine(
                        repairResult.Summary,
                        repairResult.RebootAdvised ? Loc.Get("Toolbox_RebootAdvised") : ""));
                }

                if (response.DefenderPolicyResult is { } defResult)
                {
                    var defStatus = Loc.Get("DefenderPolicyStatus_" + defResult.Status);
                    lines.Add(new ResultLine(string.IsNullOrWhiteSpace(defResult.TargetId) ? defStatus : defResult.TargetId, defStatus));
                }

                if (response.HostsResult is { } hostsResult)
                {
                    lines.Add(new ResultLine(
                        hostsResult.Succeeded ? Loc.Get("Toolbox_HostsSavedOk") : (hostsResult.Error ?? Loc.Get("Toolbox_HostsSaveFailed")),
                        hostsResult.BackupSnapshot?.SnapshotId ?? ""));
                }

                if (response.EnvPathResult is { } envResult)
                {
                    lines.Add(new ResultLine(
                        envResult.Succeeded ? Loc.Get("Toolbox_EnvSavedOk") : (envResult.Error ?? Loc.Get("Toolbox_EnvSaveFailed")),
                        response.BackupId ?? ""));
                }

                Lines = lines;
                SpaceDetail = "";
                Warning = response.Status == HelperStatus.TamperProtected ? Loc.Get("Helper_TamperHint") : "";
                NeedsNetwork = false;
                IsResult = true;
                helperJob.OnResult?.Invoke(response);
                helperJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                helperJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingWinGetAction is { } wingetJob)
        {
            ClearPending();
            var approvedWinGet = _gate.ApproveWinGetAction(wingetJob.Request);
            if (approvedWinGet is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Uninstall_WinGetRunning");
            try
            {
                var run = wingetJob.Action(approvedWinGet, cts.Token);
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = result.Cancelled;
                IsFailedResult = !result.Succeeded && !result.Cancelled;
                Summary = result.Succeeded
                    ? Loc.Format("Uninstall_WinGetDoneOk", wingetJob.Request.DisplayName)
                    : result.Cancelled
                        ? Loc.Get("DefenderScan_Cancelled")
                        : Loc.Format("Uninstall_WinGetError", result.Detail ?? result.Error);
                Lines = [new ResultLine(wingetJob.Request.DisplayName, result.PackageId)];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                wingetJob.OnResult?.Invoke(result);
                wingetJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                wingetJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingUserEnvPath is { } envJob)
        {
            ClearPending();
            var approvedEnv = _gate.ApproveUserEnvPathChange(envJob.Request);
            if (approvedEnv is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Helper_Running");
            try
            {
                var run = Task.Run(() => envJob.Action(approvedEnv));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = false;
                IsFailedResult = !result.Succeeded;
                Summary = result.Succeeded
                    ? Loc.Get("Toolbox_EnvSavedOk")
                    : (result.Error ?? Loc.Get("Toolbox_EnvSaveFailed"));
                Lines = result.BackupId is { Length: > 0 } bid
                    ? [new ResultLine(Loc.Get("Toolbox_EnvBackupId"), bid)]
                    : [];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                envJob.OnResult?.Invoke(result);
                envJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                envJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingUninstall is { } uninstallJob)
        {
            ClearPending();
            var approvedUninstall = _gate.ApproveUninstall(uninstallJob.App);
            if (approvedUninstall is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Uninstall_Launching");
            try
            {
                var run = Task.Run(() => uninstallJob.Action(approvedUninstall, cts.Token));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = result.Status == UninstallStatus.Cancelled;
                IsFailedResult = result.Status is not UninstallStatus.Launched and not UninstallStatus.Completed and not UninstallStatus.Cancelled;
                Summary = Loc.Get("UninstallStatus_" + result.Status);
                Lines = [new ResultLine(result.Name, "")];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                uninstallJob.OnResult?.Invoke(result);
                uninstallJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                uninstallJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingLeftover is { } leftoverJob)
        {
            ClearPending();
            var approvedLeftover = _gate.ApproveLeftoverChange(leftoverJob.ItemIds, leftoverJob.IsRestore);
            if (approvedLeftover is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get(leftoverJob.IsRestore ? "Leftovers_Restoring" : "Leftovers_Removing");
            try
            {
                var run = Task.Run(() => leftoverJob.Action(approvedLeftover, cts.Token));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = cts.IsCancellationRequested;
                IsFailedResult = result.SucceededCount == 0 && result.FailedCount > 0;
                Summary = Loc.Format("Leftovers_ResultSummary", result.SucceededCount, result.SkippedCount, result.FailedCount);
                Lines = result.Results
                    .Select(r => new ResultLine($"{r.Name} · {Loc.Get("LeftoverStatus_" + r.Status)}", ""))
                    .ToList();
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                leftoverJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                leftoverJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingPopupRule is { } popupJob)
        {
            ClearPending();
            var approvedRule = _gate.ApprovePopupRuleChange(popupJob.Request);
            if (approvedRule is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Popups_Applying");
            try
            {
                var run = Task.Run(() => popupJob.Action(approvedRule));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = false;
                IsFailedResult = !result.Succeeded;
                Summary = result.Succeeded
                    ? Loc.Format(result.Kind == PopupRuleChangeKind.Add ? "Popups_ResultAdded" : "Popups_ResultRemoved", result.DisplayName)
                    : Loc.Get("Popups_ResultFailed");
                Lines = [new ResultLine(result.DisplayName, "")];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                popupJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Popups_ResultFailed");
                popupJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingHardening is { } hardeningJob)
        {
            ClearPending();
            var approvedHardening = _gate.ApproveHardeningChange(hardeningJob.Request);
            if (approvedHardening is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("Hardening_Applying");
            try
            {
                var run = Task.Run(() => hardeningJob.Action(approvedHardening));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = false;
                IsFailedResult = result.Status is not HardeningActionStatus.Applied and not HardeningActionStatus.Restored and not HardeningActionStatus.AlreadyInState;
                Summary = Loc.Get("HardeningStatus_" + result.Status);
                Lines = [new ResultLine(hardeningJob.DisplayName, "")];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                hardeningJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                hardeningJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingContextMenu is { } menuJob)
        {
            ClearPending();
            var approvedMenu = _gate.ApproveContextMenuChange(menuJob.Request);
            if (approvedMenu is null)
            {
                ShowExpired();
                return;
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            ProgressText = Loc.Get("ContextMenu_Applying");
            try
            {
                var run = Task.Run(() => menuJob.Action(approvedMenu));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = false;
                IsFailedResult = result.Status is not ContextMenuActionStatus.Disabled and not ContextMenuActionStatus.Enabled and not ContextMenuActionStatus.AlreadyInState;
                Summary = Loc.Get("ContextMenuStatus_" + result.Status);
                Lines = [new ResultLine(result.Name, "")];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                menuJob.OnFinished?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Clean_IoFailed");
                menuJob.OnFinished?.Invoke();
            }
            finally
            {
                _activeTask = null;
                _cts = null;
                IsRunning = false;
            }

            return;
        }

        if (_pendingUserFileRecycle is { } recycleJob)
        {
            ClearPending();
            var approvedRecycle = _gate.ApproveUserFileRecycle(recycleJob.Source, recycleJob.Targets);
            if (approvedRecycle is null)
            {
                ShowExpired();
                return;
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

            return;
        }

        if (_pendingNetworkFix is { } netJob)
        {
            ClearPending();
            var approvedNet = _gate.ApproveNetworkFix(netJob.Request);
            if (approvedNet is null)
            {
                ShowExpired();
                return;
            }

            IsRunning = true;
            ProgressText = netJob.Title;
            try
            {
                var run = Task.Run(() => netJob.Action(approvedNet));
                _activeTask = run;
                var result = await run;
                Loc.Use();
                HasQuarantineWarning = false;
                IsRealResult = true;
                IsCancelledResult = false;
                IsFailedResult = result.Status is not NetworkFixStatus.Succeeded and not NetworkFixStatus.NoChangeNeeded;
                var statusText = Loc.Get("NetworkFixStatus_" + result.Status);
                Summary = $"{netJob.Title} · {statusText}";
                Lines = string.IsNullOrWhiteSpace(result.Detail)
                    ? [new ResultLine(netJob.Title, statusText)]
                    : [new ResultLine(result.Detail, statusText)];
                SpaceDetail = "";
                Warning = "";
                NeedsNetwork = false;
                IsResult = true;
                netJob.OnFinished?.Invoke(result);
                NotifyRealCleanFinished();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
            {
                Loc.Use();
                ShowIoFailed("Network_FixFailed");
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

        if (_pendingTidyRecycle is { } tidyJob)
        {
            ClearPending();
            var approvedTidy = _gate.ApproveTidyRecycle(tidyJob.Kind, tidyJob.Targets);
            if (approvedTidy is null)
            {
                ShowExpired();
                return;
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

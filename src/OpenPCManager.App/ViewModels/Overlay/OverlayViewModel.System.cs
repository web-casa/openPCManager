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


    private async Task<bool> TryConfirmSystemAsync()
    {
        if (_pendingProcessClose is { } closeJob)
        {
            ClearPending();
            var approvedClose = _gate.ApproveProcessClose(closeJob.Targets);
            if (approvedClose is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingStartupChange is { } startupJob)
        {
            ClearPending();
            var approvedStartup = _gate.ApproveStartupChange(startupJob.Changes);
            if (approvedStartup is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingUninstall is { } uninstallJob)
        {
            ClearPending();
            var approvedUninstall = _gate.ApproveUninstall(uninstallJob.App);
            if (approvedUninstall is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingLeftover is { } leftoverJob)
        {
            ClearPending();
            var approvedLeftover = _gate.ApproveLeftoverChange(leftoverJob.ItemIds, leftoverJob.IsRestore);
            if (approvedLeftover is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingPopupRule is { } popupJob)
        {
            ClearPending();
            var approvedRule = _gate.ApprovePopupRuleChange(popupJob.Request);
            if (approvedRule is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingHardening is { } hardeningJob)
        {
            ClearPending();
            var approvedHardening = _gate.ApproveHardeningChange(hardeningJob.Request);
            if (approvedHardening is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingContextMenu is { } menuJob)
        {
            ClearPending();
            var approvedMenu = _gate.ApproveContextMenuChange(menuJob.Request);
            if (approvedMenu is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingNetworkFix is { } netJob)
        {
            ClearPending();
            var approvedNet = _gate.ApproveNetworkFix(netJob.Request);
            if (approvedNet is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        return false;
    }
}

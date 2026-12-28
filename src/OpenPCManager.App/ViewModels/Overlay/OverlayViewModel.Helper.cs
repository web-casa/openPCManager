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


    private async Task<bool> TryConfirmHelperAsync()
    {
        if (_pendingHelperAction is { } helperJob)
        {
            ClearPending();
            var approvedHelper = _gate.ApproveHelperAction(helperJob.Request);
            if (approvedHelper is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingWinGetAction is { } wingetJob)
        {
            ClearPending();
            var approvedWinGet = _gate.ApproveWinGetAction(wingetJob.Request);
            if (approvedWinGet is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        if (_pendingUserEnvPath is { } envJob)
        {
            ClearPending();
            var approvedEnv = _gate.ApproveUserEnvPathChange(envJob.Request);
            if (approvedEnv is null)
            {
                ShowExpired();
                return true;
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

            return true;
        }

        return false;
    }
}

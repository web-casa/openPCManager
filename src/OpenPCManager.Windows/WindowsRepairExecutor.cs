using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Repair;

namespace OpenPCManager.Windows;

public sealed record RepairCommandSpec(string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout);

public sealed record RepairCommandOutput(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut = false,
    bool Cancelled = false,
    string? Error = null);

public interface IRepairCommandRunner
{
    Task<RepairCommandOutput> RunAsync(RepairCommandSpec spec, CancellationToken cancel);
}

public interface IRepairServiceController
{
    (bool ReadyToClean, bool WasRunning, string? Error) StopVerified(string serviceName, TimeSpan timeout);
    string? StartVerified(string serviceName, TimeSpan timeout);
}

public sealed record RepairExecutorPaths(
    string SystemDirectory,
    string ExplorerCacheDirectory,
    string FontCacheDirectory,
    string PrintSpoolerDirectory,
    string? LegacyIconCacheFile = null,
    string? LegacyFontCacheFile = null)
{
    public static RepairExecutorPaths Default
    {
        get
        {
            var systemDir = Environment.SystemDirectory;
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return new RepairExecutorPaths(
                SystemDirectory: systemDir,
                ExplorerCacheDirectory: Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"),
                FontCacheDirectory: Path.Combine(windowsDir, "ServiceProfiles", "LocalService", "AppData", "Local", "FontCache"),
                PrintSpoolerDirectory: Path.Combine(systemDir, "spool", "PRINTERS"),
                LegacyIconCacheFile: Path.Combine(localAppData, "IconCache.db"),
                LegacyFontCacheFile: Path.Combine(systemDir, "FNTCACHE.DAT"));
        }
    }
}

/// <summary>
/// Executes strictly allow-listed Windows repair box actions using fixed <c>%SystemRoot%\System32</c>
/// executable paths, hardcoded <see cref="ProcessStartInfo.ArgumentList"/> entries, verified Win32 SCM
/// stop/restart transitions, and reparse-point-safe cache cleanup.
/// </summary>
public sealed class WindowsRepairExecutor : IRepairExecutor
{
    private const int MaxCapturedOutputBytes = 256 * 1024;
    private static readonly TimeSpan ServiceTransitionTimeout = TimeSpan.FromSeconds(15);

    private static readonly HashSet<string> AllowedSystemBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "dism.exe",
        "sfc.exe",
        "netsh.exe",
    };

    private static readonly HashSet<string> AllowedManagedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "FontCache",
        "Spooler",
    };

    private readonly IRepairCommandRunner _commandRunner;
    private readonly IRepairServiceController _serviceController;
    private readonly RepairExecutorPaths _paths;

    public WindowsRepairExecutor(
        IRepairCommandRunner? commandRunner = null,
        IRepairServiceController? serviceController = null,
        RepairExecutorPaths? paths = null)
    {
        _commandRunner = commandRunner ?? new ProcessRepairCommandRunner();
        _serviceController = serviceController ?? new ScmRepairServiceController();
        _paths = paths ?? RepairExecutorPaths.Default;
    }

    public async Task<RepairExecutionResult> ExecuteAsync(RepairActionId actionId, CancellationToken cancel = default)
    {
        if (!RepairBoxCatalog.IsValidAction(actionId))
        {
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Rejected,
                -1,
                "Unsupported repair action.",
                string.Empty,
                Error: $"RepairActionId {(int)actionId} is not in the allow-list.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Cancelled,
                -1,
                "Repair action cancelled.",
                string.Empty,
                Error: "Cancelled.");
        }

        var descriptor = RepairBoxCatalog.Get(actionId);
        var timeout = TimeSpan.FromSeconds(descriptor.TimeoutSeconds);

        return actionId switch
        {
            RepairActionId.DismCheckHealth => await RunDismAsync(
                actionId,
                ["/Online", "/Cleanup-Image", "/CheckHealth"],
                isRestore: false,
                timeout,
                cancel).ConfigureAwait(false),

            RepairActionId.DismRestoreHealth => await RunDismAsync(
                actionId,
                ["/Online", "/Cleanup-Image", "/RestoreHealth", "/NoRestart"],
                isRestore: true,
                timeout,
                cancel).ConfigureAwait(false),

            RepairActionId.SfcScanNow => await RunSfcAsync(timeout, cancel).ConfigureAwait(false),

            RepairActionId.RebuildIconCache => RebuildIconCache(cancel),

            RepairActionId.RebuildFontCache => RebuildFontCache(cancel),

            RepairActionId.ResetPrintSpooler => ResetPrintSpooler(cancel),

            RepairActionId.ResetWinsockIp => await RunResetWinsockIpAsync(timeout, cancel).ConfigureAwait(false),

            _ => new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Rejected,
                -1,
                "Unsupported repair action.",
                string.Empty,
                Error: $"RepairActionId {(int)actionId} is not handled."),
        };
    }

    private string SystemBinary(string exeName) => Path.Combine(_paths.SystemDirectory, exeName);

    private async Task<RepairExecutionResult> RunDismAsync(
        RepairActionId actionId,
        IReadOnlyList<string> args,
        bool isRestore,
        TimeSpan timeout,
        CancellationToken cancel)
    {
        var output = await _commandRunner
            .RunAsync(new RepairCommandSpec(SystemBinary("dism.exe"), args, timeout), cancel)
            .ConfigureAwait(false);
        var combined = CombineOutput(output.StdOut, output.StdErr);
        var tail = RepairBoxCatalog.BuildOutputTail(combined);

        if (output.Cancelled)
        {
            return new RepairExecutionResult(actionId, RepairExecutionStatus.Cancelled, output.ExitCode, "DISM operation cancelled.", tail, Error: output.Error ?? "Cancelled.");
        }

        if (output.TimedOut)
        {
            return new RepairExecutionResult(actionId, RepairExecutionStatus.TimedOut, output.ExitCode, "DISM operation timed out.", tail, Error: output.Error ?? "Timed out.");
        }

        if (!string.IsNullOrWhiteSpace(output.Error) && output.ExitCode < 0)
        {
            return new RepairExecutionResult(actionId, RepairExecutionStatus.Failed, output.ExitCode, "Failed to run DISM.", tail, Error: output.Error);
        }

        var parsed = RepairBoxCatalog.ParseDismOutput(output.ExitCode, combined, isRestore);
        var status = parsed.State switch
        {
            DismHealthState.RebootRequired => RepairExecutionStatus.RebootRequired,
            DismHealthState.Failed => RepairExecutionStatus.Failed,
            DismHealthState.Corrupt when isRestore => RepairExecutionStatus.Failed,
            _ when output.ExitCode == 3010 => RepairExecutionStatus.RebootRequired,
            _ when output.ExitCode != 0 => RepairExecutionStatus.Failed,
            _ => RepairExecutionStatus.Succeeded,
        };

        return new RepairExecutionResult(
            actionId,
            status,
            output.ExitCode,
            parsed.Summary,
            tail,
            RebootAdvised: parsed.RebootAdvised,
            Error: status == RepairExecutionStatus.Failed ? parsed.Summary : null);
    }

    private async Task<RepairExecutionResult> RunSfcAsync(TimeSpan timeout, CancellationToken cancel)
    {
        var output = await _commandRunner
            .RunAsync(new RepairCommandSpec(SystemBinary("sfc.exe"), ["/scannow"], timeout), cancel)
            .ConfigureAwait(false);
        var combined = CombineOutput(output.StdOut, output.StdErr);
        var tail = RepairBoxCatalog.BuildOutputTail(combined);

        if (output.Cancelled)
        {
            return new RepairExecutionResult(RepairActionId.SfcScanNow, RepairExecutionStatus.Cancelled, output.ExitCode, "SFC scan cancelled.", tail, Error: output.Error ?? "Cancelled.");
        }

        if (output.TimedOut)
        {
            return new RepairExecutionResult(RepairActionId.SfcScanNow, RepairExecutionStatus.TimedOut, output.ExitCode, "SFC scan timed out.", tail, Error: output.Error ?? "Timed out.");
        }

        if (!string.IsNullOrWhiteSpace(output.Error) && output.ExitCode < 0)
        {
            return new RepairExecutionResult(RepairActionId.SfcScanNow, RepairExecutionStatus.Failed, output.ExitCode, "Failed to run SFC.", tail, Error: output.Error);
        }

        var parsed = RepairBoxCatalog.ParseSfcOutput(output.ExitCode, combined);
        var status = parsed.State switch
        {
            SfcHealthState.PendingReboot => RepairExecutionStatus.RebootRequired,
            SfcHealthState.Unrepairable or SfcHealthState.Failed => RepairExecutionStatus.Failed,
            _ when output.ExitCode == 3010 => RepairExecutionStatus.RebootRequired,
            _ when output.ExitCode != 0 => RepairExecutionStatus.Failed,
            _ => RepairExecutionStatus.Succeeded,
        };

        return new RepairExecutionResult(
            RepairActionId.SfcScanNow,
            status,
            output.ExitCode,
            parsed.Summary,
            tail,
            RebootAdvised: parsed.RebootAdvised,
            Error: status == RepairExecutionStatus.Failed ? parsed.Summary : null);
    }

    private async Task<RepairExecutionResult> RunResetWinsockIpAsync(TimeSpan timeout, CancellationToken cancel)
    {
        var netsh = SystemBinary("netsh.exe");
        var winsock = await _commandRunner
            .RunAsync(new RepairCommandSpec(netsh, ["winsock", "reset"], timeout), cancel)
            .ConfigureAwait(false);

        var winsockCombined = CombineOutput(winsock.StdOut, winsock.StdErr);
        if (winsock.Cancelled)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.Cancelled,
                winsock.ExitCode,
                "Winsock/IP reset cancelled.",
                RepairBoxCatalog.BuildOutputTail(winsockCombined),
                RebootAdvised: false,
                Error: winsock.Error ?? "Cancelled.");
        }

        if (winsock.TimedOut)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.TimedOut,
                winsock.ExitCode,
                "Winsock reset timed out.",
                RepairBoxCatalog.BuildOutputTail(winsockCombined),
                RebootAdvised: false,
                Error: winsock.Error ?? "Timed out.");
        }

        if (!string.IsNullOrWhiteSpace(winsock.Error) && winsock.ExitCode < 0)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.Failed,
                winsock.ExitCode,
                "Failed to run netsh winsock reset.",
                RepairBoxCatalog.BuildOutputTail(winsockCombined),
                RebootAdvised: false,
                Error: winsock.Error);
        }

        var ip = await _commandRunner
            .RunAsync(new RepairCommandSpec(netsh, ["int", "ip", "reset"], timeout), cancel)
            .ConfigureAwait(false);

        var ipCombined = CombineOutput(ip.StdOut, ip.StdErr);
        var combinedAll = CombineOutput(
            $"[winsock reset (exit {winsock.ExitCode})]\n{winsockCombined}",
            $"[int ip reset (exit {ip.ExitCode})]\n{ipCombined}");
        var tail = RepairBoxCatalog.BuildOutputTail(combinedAll);
        var winsockOk = winsock.ExitCode == 0;

        if (ip.Cancelled)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.Cancelled,
                ip.ExitCode,
                "IP stack reset cancelled after Winsock reset.",
                tail,
                RebootAdvised: winsockOk,
                Error: ip.Error ?? "Cancelled.");
        }

        if (ip.TimedOut)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.TimedOut,
                ip.ExitCode,
                "IP stack reset timed out.",
                tail,
                RebootAdvised: winsockOk,
                Error: ip.Error ?? "Timed out.");
        }

        if (!string.IsNullOrWhiteSpace(ip.Error) && ip.ExitCode < 0)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.Failed,
                ip.ExitCode,
                "Failed to run netsh int ip reset.",
                tail,
                RebootAdvised: winsockOk,
                Error: ip.Error);
        }

        var ipOk = ip.ExitCode == 0;
        if (winsockOk && ipOk)
        {
            return new RepairExecutionResult(
                RepairActionId.ResetWinsockIp,
                RepairExecutionStatus.RebootRequired,
                0,
                "Winsock and IP stack reset succeeded. Restart your PC to finish applying changes.",
                tail,
                RebootAdvised: true);
        }

        var firstFailCode = !winsockOk ? winsock.ExitCode : ip.ExitCode;
        var summary = $"Network reset incomplete (winsock={winsock.ExitCode}, int ip={ip.ExitCode}).";
        return new RepairExecutionResult(
            RepairActionId.ResetWinsockIp,
            RepairExecutionStatus.Failed,
            firstFailCode,
            summary,
            tail,
            RebootAdvised: true,
            Error: summary);
    }

    private RepairExecutionResult RebuildIconCache(CancellationToken cancel)
    {
        try
        {
            var (deleted, skipped, errors, rejectedReason) = DeleteMatchingFilesSafe(
                _paths.ExplorerCacheDirectory,
                IsIconCacheFileName,
                _paths.LegacyIconCacheFile,
                cancel);

            if (rejectedReason is not null)
            {
                return new RepairExecutionResult(
                    RepairActionId.RebuildIconCache,
                    RepairExecutionStatus.Rejected,
                    -1,
                    "Icon cache cleanup refused.",
                    string.Empty,
                    Error: rejectedReason);
            }

            var summary = $"Icon cache cleanup finished: removed {deleted} file(s), skipped {skipped}.";
            var failed = deleted == 0 && errors > 0;
            return new RepairExecutionResult(
                RepairActionId.RebuildIconCache,
                failed ? RepairExecutionStatus.Failed : RepairExecutionStatus.Succeeded,
                failed ? -1 : 0,
                summary,
                summary,
                Error: failed ? "No icon cache files could be removed." : null);
        }
        catch (OperationCanceledException)
        {
            return new RepairExecutionResult(
                RepairActionId.RebuildIconCache,
                RepairExecutionStatus.Cancelled,
                -1,
                "Icon cache cleanup cancelled.",
                string.Empty,
                Error: "Cancelled.");
        }
    }

    private RepairExecutionResult RebuildFontCache(CancellationToken cancel)
    {
        return RunServiceBackedCacheCleanup(
            RepairActionId.RebuildFontCache,
            serviceName: "FontCache",
            directory: _paths.FontCacheDirectory,
            matcher: IsFontCacheFileName,
            legacyFile: _paths.LegacyFontCacheFile,
            label: "Font cache",
            rebootOnRestartFailure: true,
            cancel);
    }

    private RepairExecutionResult ResetPrintSpooler(CancellationToken cancel)
    {
        return RunServiceBackedCacheCleanup(
            RepairActionId.ResetPrintSpooler,
            serviceName: "Spooler",
            directory: _paths.PrintSpoolerDirectory,
            matcher: static _ => true,
            legacyFile: null,
            label: "Print spooler",
            rebootOnRestartFailure: false,
            cancel);
    }

    private RepairExecutionResult RunServiceBackedCacheCleanup(
        RepairActionId actionId,
        string serviceName,
        string directory,
        Func<string, bool> matcher,
        string? legacyFile,
        string label,
        bool rebootOnRestartFailure,
        CancellationToken cancel)
    {
        if (FileCleaner.HasReparsePointOnPath(directory))
        {
            var msg = $"{label} directory is or sits beneath a reparse point.";
            return new RepairExecutionResult(actionId, RepairExecutionStatus.Rejected, -1, $"{label} cleanup refused.", string.Empty, Error: msg);
        }

        if (!string.IsNullOrWhiteSpace(legacyFile) && FileCleaner.HasReparsePointOnPath(legacyFile))
        {
            var msg = $"{label} file path is or sits beneath a reparse point.";
            return new RepairExecutionResult(actionId, RepairExecutionStatus.Rejected, -1, $"{label} cleanup refused.", string.Empty, Error: msg);
        }

        var (readyToClean, wasRunning, stopError) = _serviceController.StopVerified(serviceName, ServiceTransitionTimeout);
        if (!readyToClean)
        {
            var msg = stopError ?? $"Could not stop service '{serviceName}'; cleanup aborted.";
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Failed,
                -1,
                $"{label} cleanup aborted because '{serviceName}' was not stopped.",
                msg,
                Error: msg);
        }

        int deleted = 0;
        int skipped = 0;
        int errors = 0;
        string? rejectedReason = null;
        var cancelled = false;
        string? restartError = null;

        try
        {
            (deleted, skipped, errors, rejectedReason) = DeleteMatchingFilesSafe(directory, matcher, legacyFile, cancel);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            if (wasRunning)
            {
                restartError = _serviceController.StartVerified(serviceName, ServiceTransitionTimeout);
            }
        }

        if (rejectedReason is not null)
        {
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Rejected,
                -1,
                $"{label} cleanup refused.",
                rejectedReason,
                RebootAdvised: restartError is not null && rebootOnRestartFailure,
                Error: restartError is null ? rejectedReason : $"{rejectedReason} Restart error: {restartError}");
        }

        if (cancelled)
        {
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Cancelled,
                -1,
                $"{label} cleanup cancelled.",
                restartError ?? string.Empty,
                RebootAdvised: restartError is not null && rebootOnRestartFailure,
                Error: restartError is null ? "Cancelled." : $"Cancelled. Restart error: {restartError}");
        }

        if (restartError is not null)
        {
            var summary = $"{label} removed {deleted} file(s) (skipped {skipped}), but '{serviceName}' failed to restart.";
            return new RepairExecutionResult(
                actionId,
                RepairExecutionStatus.Failed,
                -1,
                summary,
                restartError,
                RebootAdvised: rebootOnRestartFailure,
                Error: restartError);
        }

        var okSummary = $"{label} reset finished: removed {deleted} file(s), skipped {skipped}.";
        var failed = deleted == 0 && errors > 0;
        return new RepairExecutionResult(
            actionId,
            failed ? RepairExecutionStatus.Failed : RepairExecutionStatus.Succeeded,
            failed ? -1 : 0,
            okSummary,
            okSummary,
            Error: failed ? $"No {label.ToLowerInvariant()} files could be removed." : null);
    }

    private static (int Deleted, int Skipped, int Errors, string? RejectedReason) DeleteMatchingFilesSafe(
        string directory,
        Func<string, bool> matcher,
        string? legacyFile,
        CancellationToken cancel)
    {
        var deleted = 0;
        var skipped = 0;
        var errors = 0;

        if (!string.IsNullOrWhiteSpace(legacyFile))
        {
            cancel.ThrowIfCancellationRequested();
            var legacyParent = Path.GetDirectoryName(legacyFile);
            var legacyName = Path.GetFileName(legacyFile);
            if (!string.IsNullOrWhiteSpace(legacyParent) && !string.IsNullOrWhiteSpace(legacyName))
            {
                var openLegacyParent = OpenDirectoryNoFollow(legacyParent, out var legacyParentHandle, out var legacyReject);
                if (openLegacyParent == DirOpenOutcome.ReparsePoint)
                {
                    skipped++;
                }
                else if (openLegacyParent == DirOpenOutcome.Opened && legacyParentHandle is not null)
                {
                    using (legacyParentHandle)
                    {
                        TryDeleteRelativeFileByHandle(legacyParentHandle, legacyName, ref deleted, ref skipped, ref errors);
                    }
                }
                else if (openLegacyParent == DirOpenOutcome.Error)
                {
                    _ = legacyReject;
                    skipped++;
                    errors++;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(directory))
        {
            return (deleted, skipped, errors, null);
        }

        var openOutcome = OpenDirectoryNoFollow(directory, out var dirHandle, out var rejectedReason);
        if (openOutcome == DirOpenOutcome.ReparsePoint)
        {
            return (deleted, skipped, errors, rejectedReason ?? $"Target cache directory '{directory}' is or sits beneath a reparse point.");
        }

        if (openOutcome == DirOpenOutcome.NotFound || dirHandle is null)
        {
            return (deleted, skipped, errors, null);
        }

        if (openOutcome == DirOpenOutcome.Error)
        {
            return (deleted, skipped + 1, errors + 1, null);
        }

        using (dirHandle)
        {
            var children = NativeFiles.EnumerateDirectoryChildren(dirHandle);
            if (children is null)
            {
                return (deleted, skipped + 1, errors + 1, null);
            }

            foreach (var (name, attributes) in children)
            {
                cancel.ThrowIfCancellationRequested();
                if (!matcher(name))
                {
                    continue;
                }

                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | NativeFiles.CloudOnly)) != 0)
                {
                    skipped++;
                    continue;
                }

                TryDeleteRelativeFileByHandle(dirHandle, name, ref deleted, ref skipped, ref errors);
            }
        }

        return (deleted, skipped, errors, null);
    }

    private enum DirOpenOutcome { Opened, NotFound, ReparsePoint, Error }

    private static DirOpenOutcome OpenDirectoryNoFollow(string directoryPath, out SafeFileHandle? handle, out string? reason)
    {
        handle = null;
        reason = null;

        if (string.IsNullOrWhiteSpace(directoryPath)
            || directoryPath.StartsWith(@"\\", StringComparison.Ordinal)
            || directoryPath.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(directoryPath))
        {
            reason = "Only local fully qualified cache directories are allowed.";
            return DirOpenOutcome.ReparsePoint;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = ex.Message;
            return DirOpenOutcome.Error;
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return DirOpenOutcome.Error;
        }

        var current = NativeFiles.CreateFileW(
            NativeFiles.Extended(root),
            NativeFiles.FileReadData | NativeFiles.FileReadAttributes | NativeFiles.Synchronize,
            FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
            IntPtr.Zero);
        if (current.IsInvalid)
        {
            current.Dispose();
            var err = Marshal.GetLastWin32Error();
            return err is 2 or 3 ? DirOpenOutcome.NotFound : DirOpenOutcome.Error;
        }

        if (!NativeFiles.GetFileInformationByHandle(current, out var rootInfo)
            || ((FileAttributes)rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            current.Dispose();
            reason = $"Root path '{root}' is or contains a reparse point.";
            return DirOpenOutcome.ReparsePoint;
        }

        var relative = fullPath[root.Length..];
        if (relative.Length == 0)
        {
            handle = current;
            return DirOpenOutcome.Opened;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            var ntStatus = NativeFiles.OpenRelative(
                current,
                seg,
                NativeFiles.FileReadData | NativeFiles.FileReadAttributes | NativeFiles.Synchronize,
                FileShare.ReadWrite | FileShare.Delete,
                NativeFiles.FileDirectoryFile | NativeFiles.FileOpenReparsePointNt | NativeFiles.FileOpenForBackupIntent | NativeFiles.FileSynchronousIoNonAlert,
                out var next);
            current.Dispose();

            if (ntStatus == NativeFiles.StatusObjectNameNotFound
                || ntStatus == unchecked((int)0xC000003A) // STATUS_OBJECT_PATH_NOT_FOUND
                || ntStatus == unchecked((int)0xC0000035))
            {
                next.Dispose();
                return DirOpenOutcome.NotFound;
            }

            if (ntStatus != 0 || next.IsInvalid)
            {
                next.Dispose();
                return DirOpenOutcome.Error;
            }

            if (!NativeFiles.GetFileInformationByHandle(next, out var segInfo))
            {
                next.Dispose();
                return DirOpenOutcome.Error;
            }

            var attrs = (FileAttributes)segInfo.Attributes;
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                next.Dispose();
                reason = $"Directory segment '{seg}' is a reparse point.";
                return DirOpenOutcome.ReparsePoint;
            }

            if ((attrs & FileAttributes.Directory) == 0)
            {
                next.Dispose();
                return DirOpenOutcome.NotFound;
            }

            current = next;
        }

        handle = current;
        return DirOpenOutcome.Opened;
    }

    private static void TryDeleteRelativeFileByHandle(
        SafeFileHandle parentDirHandle,
        string fileName,
        ref int deleted,
        ref int skipped,
        ref int errors)
    {
        const uint FileWriteAttributes = 0x0100;
        var ntStatus = NativeFiles.OpenRelative(
            parentDirHandle,
            fileName,
            NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes | FileWriteAttributes | NativeFiles.Synchronize,
            FileShare.ReadWrite | FileShare.Delete,
            NativeFiles.FileNonDirectoryFile | NativeFiles.FileOpenReparsePointNt | NativeFiles.FileOpenNoRecallNt | NativeFiles.FileSynchronousIoNonAlert,
            out var fileHandle);

        if (ntStatus == NativeFiles.StatusObjectNameNotFound || ntStatus == NativeFiles.StatusDeletePending)
        {
            fileHandle.Dispose();
            return;
        }

        if (ntStatus != 0 || fileHandle.IsInvalid)
        {
            fileHandle.Dispose();
            // Retry without write-attributes in case caller lacks attribute-clear permission on a non-readonly file.
            ntStatus = NativeFiles.OpenRelative(
                parentDirHandle,
                fileName,
                NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes | NativeFiles.Synchronize,
                FileShare.ReadWrite | FileShare.Delete,
                NativeFiles.FileNonDirectoryFile | NativeFiles.FileOpenReparsePointNt | NativeFiles.FileOpenNoRecallNt | NativeFiles.FileSynchronousIoNonAlert,
                out fileHandle);
            if (ntStatus == NativeFiles.StatusObjectNameNotFound || ntStatus == NativeFiles.StatusDeletePending)
            {
                fileHandle.Dispose();
                return;
            }

            if (ntStatus != 0 || fileHandle.IsInvalid)
            {
                fileHandle.Dispose();
                skipped++;
                errors++;
                return;
            }
        }

        using (fileHandle)
        {
            if (!NativeFiles.GetFileInformationByHandle(fileHandle, out var info))
            {
                skipped++;
                errors++;
                return;
            }

            var attrs = (FileAttributes)info.Attributes;
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | NativeFiles.CloudOnly)) != 0)
            {
                skipped++;
                return;
            }

            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                // Clear ReadOnly strictly by handle using SetFileInformationByHandle(FileBasicInfo).
                var basic = new FileBasicInfoNative
                {
                    FileAttributes = (uint)(attrs & ~FileAttributes.ReadOnly),
                };
                _ = SetFileBasicInfoByHandle(fileHandle, 0 /* FileBasicInfo */, ref basic, (uint)Marshal.SizeOf<FileBasicInfoNative>());
            }

            var ex = new NativeFiles.DispositionInfoEx
            {
                Flags = NativeFiles.FileDispositionFlagDelete | NativeFiles.FileDispositionFlagPosixSemantics,
            };
            if (NativeFiles.SetFileInformationByHandle(fileHandle, NativeFiles.FileDispositionInfoExClass, ref ex,
                    (uint)Marshal.SizeOf<NativeFiles.DispositionInfoEx>()))
            {
                deleted++;
                return;
            }

            var err = Marshal.GetLastWin32Error();
            if (err is 1 or 50 or 87) // ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED, ERROR_INVALID_PARAMETER
            {
                var basicDisp = new NativeFiles.DispositionInfo { DeleteFile = 1 };
                if (NativeFiles.SetFileInformationByHandle(fileHandle, NativeFiles.FileDispositionInfoClass, ref basicDisp,
                        (uint)Marshal.SizeOf<NativeFiles.DispositionInfo>()))
                {
                    deleted++;
                    return;
                }
            }

            skipped++;
            errors++;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfoNative
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileBasicInfoByHandle(
        SafeFileHandle file, int fileInfoClass, ref FileBasicInfoNative info, uint size);

    internal static bool IsIconCacheFileName(string fileName) =>
        fileName.Equals("IconCache.db", StringComparison.OrdinalIgnoreCase)
        || (fileName.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase));

    internal static bool IsFontCacheFileName(string fileName) =>
        fileName.Equals("FNTCACHE.DAT", StringComparison.OrdinalIgnoreCase)
        || ((fileName.StartsWith("FontCache", StringComparison.OrdinalIgnoreCase)
             || fileName.StartsWith("~FontCache", StringComparison.OrdinalIgnoreCase))
            && fileName.EndsWith(".dat", StringComparison.OrdinalIgnoreCase));

    private static string CombineOutput(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first))
        {
            return second ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(second))
        {
            return first;
        }

        return first.TrimEnd() + Environment.NewLine + second.TrimStart();
    }

    private sealed class ProcessRepairCommandRunner : IRepairCommandRunner
    {
        public async Task<RepairCommandOutput> RunAsync(RepairCommandSpec spec, CancellationToken cancel)
        {
            var systemDir = Path.GetFullPath(Environment.SystemDirectory);
            var fullExe = Path.GetFullPath(spec.FileName);
            var exeDir = Path.GetDirectoryName(fullExe);
            var exeName = Path.GetFileName(fullExe);

            if (!string.Equals(exeDir, systemDir, StringComparison.OrdinalIgnoreCase)
                || !AllowedSystemBinaries.Contains(exeName))
            {
                return new RepairCommandOutput(-1, string.Empty, string.Empty, Error: $"Rejected executable path: {exeName}");
            }

            if (!File.Exists(fullExe) || FileCleaner.HasReparsePointOnPath(fullExe))
            {
                return new RepairCommandOutput(-1, string.Empty, string.Empty, Error: $"{exeName} is unavailable in System32.");
            }

            var psi = new ProcessStartInfo(fullExe)
            {
                WorkingDirectory = systemDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in spec.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeoutCts.CancelAfter(spec.Timeout);

            Process? process = null;
            try
            {
                process = Process.Start(psi);
                if (process is null)
                {
                    return new RepairCommandOutput(-1, string.Empty, string.Empty, Error: $"Failed to start {exeName}.");
                }

                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                }

                var stdoutTask = DrainBoundedTailAsync(process.StandardOutput.BaseStream, MaxCapturedOutputBytes, timeoutCts.Token);
                var stderrTask = DrainBoundedTailAsync(process.StandardError.BaseStream, 64 * 1024, timeoutCts.Token);

                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                var stdoutBytes = await stdoutTask.ConfigureAwait(false);
                var stderrBytes = await stderrTask.ConfigureAwait(false);

                return new RepairCommandOutput(
                    process.ExitCode,
                    RepairBoxCatalog.DecodeCommandOutput(stdoutBytes),
                    RepairBoxCatalog.DecodeCommandOutput(stderrBytes));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                TryKillTree(process);
                return new RepairCommandOutput(-1, string.Empty, string.Empty, Cancelled: true, Error: "Cancelled.");
            }
            catch (OperationCanceledException)
            {
                TryKillTree(process);
                return new RepairCommandOutput(-1, string.Empty, string.Empty, TimedOut: true, Error: $"{exeName} timed out.");
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                TryKillTree(process);
                return new RepairCommandOutput(-1, string.Empty, string.Empty, Error: ex.Message);
            }
            finally
            {
                process?.Dispose();
            }
        }

        private static void TryKillTree(Process? process)
        {
            if (process is null)
            {
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
            }
        }

        private static async Task<byte[]> DrainBoundedTailAsync(Stream stream, int maxBytes, CancellationToken cancel)
        {
            var chunk = new byte[4096];
            var ring = new byte[maxBytes];
            var writePos = 0;
            var totalWritten = 0L;

            while (true)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(), cancel).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (read >= maxBytes)
                {
                    var skip = read - maxBytes;
                    if ((skip & 1) != 0 && skip + 1 < read)
                    {
                        skip++;
                    }

                    var copyLen = read - skip;
                    Array.Copy(chunk, skip, ring, 0, copyLen);
                    writePos = copyLen % maxBytes;
                    totalWritten += read;
                    continue;
                }

                var firstPart = Math.Min(read, maxBytes - writePos);
                Array.Copy(chunk, 0, ring, writePos, firstPart);
                if (firstPart < read)
                {
                    Array.Copy(chunk, firstPart, ring, 0, read - firstPart);
                }

                writePos = (writePos + read) % maxBytes;
                totalWritten += read;
            }

            if (totalWritten == 0)
            {
                return [];
            }

            if (totalWritten <= maxBytes)
            {
                var result = new byte[(int)totalWritten];
                Array.Copy(ring, 0, result, 0, (int)totalWritten);
                return result;
            }

            // Output wrapped: start at writePos (align even when UTF-16LE bytes were truncated).
            var alignedStart = writePos;
            var len = maxBytes;
            if ((alignedStart & 1) != 0)
            {
                alignedStart = (alignedStart + 1) % maxBytes;
                len = maxBytes - 1;
            }

            var ordered = new byte[len];
            var tailLen = Math.Min(len, maxBytes - alignedStart);
            Array.Copy(ring, alignedStart, ordered, 0, tailLen);
            if (tailLen < len)
            {
                Array.Copy(ring, 0, ordered, tailLen, len - tailLen);
            }

            return ordered;
        }
    }

    private sealed class ScmRepairServiceController : IRepairServiceController
    {
        private const uint ScManagerConnect = 0x0001;
        private const uint ServiceQueryStatus = 0x0004;
        private const uint ServiceStartAccess = 0x0010;
        private const uint ServiceStopAccess = 0x0020;
        private const uint ServiceControlStop = 0x00000001;
        private const uint ServiceStateStopped = 0x00000001;
        private const uint ServiceStateStartPending = 0x00000002;
        private const uint ServiceStateRunning = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatus
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool StartServiceW(IntPtr service, uint numServiceArgs, IntPtr serviceArgVectors);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        public (bool ReadyToClean, bool WasRunning, string? Error) StopVerified(string serviceName, TimeSpan timeout)
        {
            if (!AllowedManagedServices.Contains(serviceName))
            {
                return (false, false, $"Service '{serviceName}' is not in the repair box allow-list.");
            }

            var scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
            {
                return (false, false, $"Cannot open Service Control Manager to inspect '{serviceName}'.");
            }

            try
            {
                var svc = OpenServiceW(scm, serviceName, ServiceQueryStatus | ServiceStopAccess);
                if (svc == IntPtr.Zero)
                {
                    var err = Marshal.GetLastWin32Error();
                    // 1060 = ERROR_SERVICE_DOES_NOT_EXIST
                    return err == 1060
                        ? (true, false, null)
                        : (false, false, $"Cannot open service '{serviceName}' (error {err}).");
                }

                try
                {
                    if (!QueryServiceStatus(svc, out var status))
                    {
                        return (false, false, $"Cannot query status of service '{serviceName}'.");
                    }

                    if (status.CurrentState == ServiceStateStopped)
                    {
                        return (true, false, null);
                    }

                    var wasRunning = status.CurrentState == ServiceStateRunning;
                    if (wasRunning && !ControlService(svc, ServiceControlStop, out _))
                    {
                        return (false, true, $"Failed to send stop control to service '{serviceName}'.");
                    }

                    var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                    while (Environment.TickCount64 < deadline)
                    {
                        if (!QueryServiceStatus(svc, out status))
                        {
                            return (false, wasRunning, $"Lost status while stopping service '{serviceName}'.");
                        }

                        if (status.CurrentState == ServiceStateStopped)
                        {
                            return (true, wasRunning, null);
                        }

                        Thread.Sleep(200);
                    }

                    return (false, wasRunning, $"Timed out waiting for service '{serviceName}' to stop.");
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        }

        public string? StartVerified(string serviceName, TimeSpan timeout)
        {
            if (!AllowedManagedServices.Contains(serviceName))
            {
                return $"Service '{serviceName}' is not in the repair box allow-list.";
            }

            var scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
            {
                return $"Failed to open SCM to restart service '{serviceName}'.";
            }

            try
            {
                var svc = OpenServiceW(scm, serviceName, ServiceQueryStatus | ServiceStartAccess);
                if (svc == IntPtr.Zero)
                {
                    return $"Failed to open service '{serviceName}' for restart.";
                }

                try
                {
                    var waitStopDeadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                    while (Environment.TickCount64 < waitStopDeadline)
                    {
                        if (!QueryServiceStatus(svc, out var cur))
                        {
                            break;
                        }

                        if (cur.CurrentState is ServiceStateRunning or ServiceStateStartPending)
                        {
                            return null;
                        }

                        if (cur.CurrentState == ServiceStateStopped)
                        {
                            break;
                        }

                        Thread.Sleep(200);
                    }

                    if (!StartServiceW(svc, 0, IntPtr.Zero))
                    {
                        var err = Marshal.GetLastWin32Error();
                        // 1056 = ERROR_SERVICE_ALREADY_RUNNING
                        if (err == 1056)
                        {
                            return null;
                        }

                        return $"Failed to restart service '{serviceName}' (error {err}).";
                    }

                    var startDeadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                    while (Environment.TickCount64 < startDeadline)
                    {
                        if (QueryServiceStatus(svc, out var status)
                            && status.CurrentState is ServiceStateRunning or ServiceStateStartPending)
                        {
                            return null;
                        }

                        Thread.Sleep(200);
                    }

                    return $"Service '{serviceName}' did not return to running state after cleanup.";
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        }
    }
}

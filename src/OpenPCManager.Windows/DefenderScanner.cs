using System.Diagnostics;
using OpenPCManager.Core;

namespace OpenPCManager.Windows;

/// <summary>
/// Launches Microsoft Defender's documented <c>MpCmdRun.exe</c> scanner with strict path
/// validation and cooperative cancellation (terminating the scan tree on cancel).
/// </summary>
public sealed class DefenderScanner : IDefenderScanner
{
    private static string ResolveExePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");

    public bool IsAvailable
    {
        get
        {
            var exe = ResolveExePath();
            return File.Exists(exe) && !FileCleaner.HasReparsePointOnPath(exe);
        }
    }

    public async Task<DefenderScanResult> RunAsync(
        DefenderScanType scanType, string? customPath = null, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        var exe = ResolveExePath();
        if (!File.Exists(exe) || FileCleaner.HasReparsePointOnPath(exe))
        {
            return new(scanType, DefenderScanStatus.Unavailable, -1, started, DateTimeOffset.UtcNow, customPath, "MpCmdRun.exe not found.");
        }

        string? validatedTarget = null;
        if (scanType == DefenderScanType.CustomPath)
        {
            if (string.IsNullOrWhiteSpace(customPath)
                || customPath.StartsWith(@"\\", StringComparison.Ordinal)
                || customPath.StartsWith("//", StringComparison.Ordinal)
                || !Path.IsPathFullyQualified(customPath))
            {
                return new(scanType, DefenderScanStatus.InvalidPath, -1, started, DateTimeOffset.UtcNow, customPath);
            }

            var full = Path.GetFullPath(customPath);
            if ((Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.IsUnc)
                || (!Directory.Exists(full) && !File.Exists(full))
                || FileCleaner.HasReparsePointOnPath(full))
            {
                return new(scanType, DefenderScanStatus.InvalidPath, -1, started, DateTimeOffset.UtcNow, customPath);
            }

            validatedTarget = full;
        }

        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-Scan");
        startInfo.ArgumentList.Add("-ScanType");
        startInfo.ArgumentList.Add(((int)scanType).ToString());
        if (validatedTarget is not null)
        {
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(validatedTarget);
        }

        try
        {
            using var proc = Process.Start(startInfo);
            if (proc is null)
            {
                return new(scanType, DefenderScanStatus.Failed, -1, started, DateTimeOffset.UtcNow, validatedTarget);
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await proc.WaitForExitAsync(cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                await DrainQuietly(stdoutTask, stderrTask).ConfigureAwait(false);
                return new(scanType, DefenderScanStatus.Cancelled, -1, started, DateTimeOffset.UtcNow, validatedTarget);
            }

            await DrainQuietly(stdoutTask, stderrTask).ConfigureAwait(false);
            var code = proc.ExitCode;
            var status = code switch
            {
                0 => DefenderScanStatus.Clean,
                2 => DefenderScanStatus.ThreatsFound,
                _ => DefenderScanStatus.Failed,
            };
            return new(scanType, status, code, started, DateTimeOffset.UtcNow, validatedTarget);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(scanType, DefenderScanStatus.Failed, -1, started, DateTimeOffset.UtcNow, validatedTarget, e.Message);
        }
    }

    private static async Task DrainQuietly(Task<string> stdoutTask, Task<string> stderrTask)
    {
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }
}

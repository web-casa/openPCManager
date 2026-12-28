using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenPCManager.Core.Hardware;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only Windows power diagnostics reader using <c>powrprof.dll</c>
/// (<c>PowerGetActiveScheme</c> / <c>PowerReadFriendlyName</c>) and fixed-path
/// <c>System32\powercfg.exe</c> (<c>/lastwake</c> and <c>/a</c> only).
/// </summary>
public sealed class PowerDiagReader : IPowerDiagReader
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint MaxFriendlyNameBytes = 4096;
    private const int MaxCommandOutputChars = 64 * 1024;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    private readonly TimeProvider _clock;

    public PowerDiagReader(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<PowerDiagnosticsSnapshot> ReadAsync(CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();

        var (scheme, schemeReadable) = await Task.Run(ReadActiveScheme, cancel).ConfigureAwait(false);
        var lastWakeTask = RunReadOnlyPowerCfgAsync("/lastwake", cancel);
        var sleepStatesTask = RunReadOnlyPowerCfgAsync("/a", cancel);

        await Task.WhenAll(lastWakeTask, sleepStatesTask).ConfigureAwait(false);

        var lastWake = lastWakeTask.Result;
        var sleepStates = sleepStatesTask.Result;

        var lastWakeLines = lastWake.Succeeded ? ParseLastWakeLines(lastWake.Output) : [];
        var parsedSleepStates = sleepStates.Succeeded ? ParseSleepStates(sleepStates.Output) : [];

        string? error = null;
        if (!lastWake.Succeeded && !sleepStates.Succeeded)
        {
            error = lastWake.Error ?? sleepStates.Error;
        }

        return new PowerDiagnosticsSnapshot(
            ReadAtUtc: now,
            ActiveScheme: scheme,
            ActiveSchemeReadable: schemeReadable,
            LastWakeLines: lastWakeLines,
            LastWakeRaw: lastWake.Succeeded ? lastWake.Output : null,
            LastWakeReadable: lastWake.Succeeded,
            SleepStates: parsedSleepStates,
            SleepStatesRaw: sleepStates.Succeeded ? sleepStates.Output : null,
            SleepStatesReadable: sleepStates.Succeeded,
            Error: error);
    }

    internal static IReadOnlyList<string> ParseLastWakeLines(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return [];
        }

        var lines = new List<string>();
        using var reader = new StringReader(rawOutput);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                lines.Add(trimmed);
            }
        }

        return lines;
    }

    internal static IReadOnlyList<SleepStateInfo> ParseSleepStates(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return [];
        }

        var states = new List<SleepStateInfo>();
        bool? currentSectionAvailable = null;
        var lastUnavailableIndex = -1;
        var pendingReason = new StringBuilder();

        void FlushReason()
        {
            if (lastUnavailableIndex >= 0 && pendingReason.Length > 0)
            {
                var existing = states[lastUnavailableIndex];
                states[lastUnavailableIndex] = existing with { UnavailableReason = pendingReason.ToString().Trim() };
                pendingReason.Clear();
            }
        }

        using var reader = new StringReader(rawOutput);
        while (reader.ReadLine() is { } rawLine)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (IsAvailableHeader(trimmed))
            {
                FlushReason();
                currentSectionAvailable = true;
                lastUnavailableIndex = -1;
                continue;
            }

            if (IsUnavailableHeader(trimmed))
            {
                FlushReason();
                currentSectionAvailable = false;
                lastUnavailableIndex = -1;
                continue;
            }

            if (currentSectionAvailable is null)
            {
                continue;
            }

            var leadingSpaces = CountLeadingWhitespace(rawLine);

            if (currentSectionAvailable == true)
            {
                states.Add(new SleepStateInfo(trimmed, Available: true));
            }
            else
            {
                // In powercfg /a, state names sit at shallow indent (typically 4 spaces) while reasons are deeper (8+ spaces).
                if (lastUnavailableIndex >= 0 && (leadingSpaces >= 8 || IsLikelyReasonLine(trimmed)))
                {
                    if (pendingReason.Length > 0)
                    {
                        pendingReason.Append(' ');
                    }

                    pendingReason.Append(trimmed);
                }
                else
                {
                    FlushReason();
                    states.Add(new SleepStateInfo(trimmed, Available: false));
                    lastUnavailableIndex = states.Count - 1;
                }
            }
        }

        FlushReason();
        return states;
    }

    private static bool IsAvailableHeader(string trimmed) =>
        trimmed.Contains("sleep states are available on this system", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("此系统上有以下睡眠状态", StringComparison.Ordinal);

    private static bool IsUnavailableHeader(string trimmed) =>
        trimmed.Contains("sleep states are not available on this system", StringComparison.OrdinalIgnoreCase)
        || trimmed.Contains("此系统上没有以下睡眠状态", StringComparison.Ordinal);

    private static bool IsLikelyReasonLine(string trimmed) =>
        trimmed.StartsWith("The ", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith("An ", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith("This ", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith("Your ", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith("Standby (S0", StringComparison.OrdinalIgnoreCase) && trimmed.Contains("supported", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith("系统固件", StringComparison.Ordinal)
        || trimmed.StartsWith("当 ", StringComparison.Ordinal)
        || trimmed.StartsWith("休眠", StringComparison.Ordinal) && trimmed.Contains("启用", StringComparison.Ordinal);

    private static int CountLeadingWhitespace(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                count++;
            }
            else if (c == '\t')
            {
                count += 4;
            }
            else
            {
                break;
            }
        }

        return count;
    }

    private static (PowerSchemeInfo? Scheme, bool Readable) ReadActiveScheme()
    {
        var guidPtr = IntPtr.Zero;
        try
        {
            var status = PowerGetActiveScheme(IntPtr.Zero, out guidPtr);
            if (status != ErrorSuccess || guidPtr == IntPtr.Zero)
            {
                return (null, false);
            }

            var schemeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
            var friendlyName = ReadFriendlyName(ref schemeGuid) ?? schemeGuid.ToString("D");
            return (new PowerSchemeInfo(schemeGuid, friendlyName, IsActive: true), true);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return (null, false);
        }
        finally
        {
            if (guidPtr != IntPtr.Zero)
            {
                LocalFree(guidPtr);
            }
        }
    }

    private static string? ReadFriendlyName(ref Guid schemeGuid)
    {
        uint size = 0;
        var probe = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        if ((probe != ErrorSuccess && probe != ErrorMoreData) || size == 0 || size > MaxFriendlyNameBytes)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            var read = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
            if (read != ErrorSuccess || size < 2)
            {
                return null;
            }

            var charCount = (int)(size / 2);
            var text = Marshal.PtrToStringUni(buffer, charCount);
            return text?.TrimEnd('\0').Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private readonly record struct PowerCfgResult(bool Succeeded, string Output, string? Error);

    private static async Task<PowerCfgResult> RunReadOnlyPowerCfgAsync(string flag, CancellationToken cancel)
    {
        // Strict allowlist: only read-only diagnostic flags are permitted.
        if (flag is not ("/lastwake" or "/a"))
        {
            throw new ArgumentException("Only read-only powercfg flags are allowed.", nameof(flag));
        }

        var exePath = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        if (!File.Exists(exePath))
        {
            return new PowerCfgResult(false, string.Empty, "powercfg.exe was not found in System32.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(flag);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeoutCts.CancelAfter(CommandTimeout);

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return new PowerCfgResult(false, string.Empty, "Failed to start powercfg.exe.");
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxCommandOutputChars, timeoutCts.Token);
            var stderrTask = ReadBoundedAsync(process.StandardError, 8192, timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                var err = string.IsNullOrWhiteSpace(stderr)
                    ? $"powercfg.exe {flag} exited with code {process.ExitCode}."
                    : stderr.Trim();
                return new PowerCfgResult(false, stdout, err);
            }

            return new PowerCfgResult(true, stdout, null);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            TryKillProcess(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            return new PowerCfgResult(false, string.Empty, $"powercfg.exe {flag} timed out.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            TryKillProcess(process);
            return new PowerCfgResult(false, string.Empty, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maxChars, CancellationToken cancel)
    {
        var sb = new StringBuilder();
        var buffer = new char[1024];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            var remaining = maxChars - sb.Length;
            if (remaining > 0)
            {
                sb.Append(buffer, 0, Math.Min(read, remaining));
            }
        }

        return sb.ToString();
    }

    private static void TryKillProcess(Process? process)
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
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}

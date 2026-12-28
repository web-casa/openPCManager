using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Offline-by-default <c>winget.exe</c> wrapper. Never performs network calls unless
/// <see cref="CheckUpgradesAsync"/> or <see cref="UpgradePackageAsync"/> is explicitly invoked.
/// All invocations use <see cref="ProcessStartInfo.ArgumentList"/> with <c>UseShellExecute = false</c>.
/// </summary>
public sealed class WinGetManager : IWinGetService
{
    private static readonly TimeSpan DefaultCheckTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DefaultUpgradeTimeout = TimeSpan.FromMinutes(10);

    private readonly string? _executablePathOverride;
    private readonly TimeSpan _checkTimeout;
    private readonly TimeSpan _upgradeTimeout;

    public WinGetManager(
        string? executablePathOverride = null,
        TimeSpan? checkTimeout = null,
        TimeSpan? upgradeTimeout = null)
    {
        _executablePathOverride = executablePathOverride;
        _checkTimeout = checkTimeout ?? DefaultCheckTimeout;
        _upgradeTimeout = upgradeTimeout ?? DefaultUpgradeTimeout;
    }

    public WinGetAvailability GetAvailability()
    {
        var path = LocateWinGetExecutable();
        if (path is null)
        {
            return new WinGetAvailability(
                WinGetAvailabilityStatus.NotInstalled,
                Detail: "winget.exe was not found in WindowsApps App Execution Alias or PATH.");
        }

        return new WinGetAvailability(WinGetAvailabilityStatus.Available, ExecutablePath: path);
    }

    public async Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested)
        {
            return new WinGetCheckResult(false, [], -1, "", Cancelled: true, Detail: "Operation cancelled.");
        }

        var availability = GetAvailability();
        if (availability.Status != WinGetAvailabilityStatus.Available || string.IsNullOrEmpty(availability.ExecutablePath))
        {
            return new WinGetCheckResult(false, [], -1, "", Detail: availability.Detail ?? "winget.exe is unavailable.");
        }

        var args = WinGetPolicy.BuildCheckUpgradesArgs();
        var run = await RunProcessAsync(availability.ExecutablePath, args, _checkTimeout, cancel).ConfigureAwait(false);
        if (run.Cancelled)
        {
            return new WinGetCheckResult(false, [], run.ExitCode, run.Error, Cancelled: true, Detail: run.Detail);
        }

        if (run.TimedOut)
        {
            return new WinGetCheckResult(false, [], run.ExitCode, run.Error, TimedOut: true, Detail: run.Detail);
        }

        var items = ParseUpgradeTable(run.Output);
        if (run.ExitCode == 0 || (items.Count == 0 && LooksLikeNoUpgradesOutput(run.Output)))
        {
            return new WinGetCheckResult(true, items, run.ExitCode, run.Error);
        }

        // WinGet can return a non-zero exit code when some packages cannot be queried while still printing valid upgrades.
        if (items.Count > 0)
        {
            return new WinGetCheckResult(true, items, run.ExitCode, run.Error, Detail: $"winget exited with code {run.ExitCode}.");
        }

        return new WinGetCheckResult(false, [], run.ExitCode, run.Error, Detail: run.Detail ?? $"winget exited with code {run.ExitCode}.");
    }

    public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default) =>
        UpgradePackageAsync(packageId, acceptPackageAgreements: false, acceptSourceAgreements: false, cancel);

    public async Task<WinGetUpgradeResult> UpgradePackageAsync(
        string packageId,
        bool acceptPackageAgreements,
        bool acceptSourceAgreements,
        CancellationToken cancel = default)
    {
        if (!WinGetPolicy.IsValidPackageId(packageId))
        {
            return new WinGetUpgradeResult(false, packageId ?? "", -1, "", "", Detail: "Invalid WinGet package ID.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new WinGetUpgradeResult(false, packageId, -1, "", "", Cancelled: true, Detail: "Operation cancelled.");
        }

        var availability = GetAvailability();
        if (availability.Status != WinGetAvailabilityStatus.Available || string.IsNullOrEmpty(availability.ExecutablePath))
        {
            return new WinGetUpgradeResult(false, packageId, -1, "", "", Detail: availability.Detail ?? "winget.exe is unavailable.");
        }

        var args = WinGetPolicy.BuildUpgradeArgs(
            packageId,
            exact: true,
            acceptPackageAgreements: acceptPackageAgreements,
            acceptSourceAgreements: acceptSourceAgreements);
        var run = await RunProcessAsync(availability.ExecutablePath, args, _upgradeTimeout, cancel).ConfigureAwait(false);
        return new WinGetUpgradeResult(
            Succeeded: !run.Cancelled && !run.TimedOut && run.ExitCode == 0,
            PackageId: packageId,
            ExitCode: run.ExitCode,
            Output: run.Output,
            Error: run.Error,
            TimedOut: run.TimedOut,
            Cancelled: run.Cancelled,
            Detail: run.Detail);
    }

    public async Task<WinGetUpgradeResult> InstallPackageAsync(
        string packageId,
        bool acceptPackageAgreements = false,
        bool acceptSourceAgreements = false,
        CancellationToken cancel = default)
    {
        if (!WinGetPolicy.IsValidPackageId(packageId))
        {
            return new WinGetUpgradeResult(false, packageId ?? "", -1, "", "", Detail: "Invalid WinGet package ID.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new WinGetUpgradeResult(false, packageId, -1, "", "", Cancelled: true, Detail: "Operation cancelled.");
        }

        var availability = GetAvailability();
        if (availability.Status != WinGetAvailabilityStatus.Available || string.IsNullOrEmpty(availability.ExecutablePath))
        {
            return new WinGetUpgradeResult(false, packageId, -1, "", "", Detail: availability.Detail ?? "winget.exe is unavailable.");
        }

        var args = WinGetPolicy.BuildInstallArgs(
            packageId,
            acceptPackageAgreements: acceptPackageAgreements,
            acceptSourceAgreements: acceptSourceAgreements);
        var run = await RunProcessAsync(availability.ExecutablePath, args, _upgradeTimeout, cancel).ConfigureAwait(false);
        return new WinGetUpgradeResult(
            Succeeded: !run.Cancelled && !run.TimedOut && run.ExitCode == 0,
            PackageId: packageId,
            ExitCode: run.ExitCode,
            Output: run.Output,
            Error: run.Error,
            TimedOut: run.TimedOut,
            Cancelled: run.Cancelled,
            Detail: run.Detail);
    }

    /// <summary>
    /// Parses the text table printed by <c>winget upgrade</c>, handling progress spinner <c>\r</c>
    /// overwrites, localized headers, optional <c>Source</c> column, CJK display widths, and summary footers.
    /// </summary>
    public static IReadOnlyList<WinGetUpgradeItem> ParseUpgradeTable(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return [];
        }

        var lines = NormalizeLines(stdout);
        var sepIndex = FindSeparatorLineIndex(lines);
        if (sepIndex <= 0)
        {
            return [];
        }

        var headerLine = lines[sepIndex - 1];
        var columns = ParseHeaderColumnOffsets(headerLine);
        if (columns.Count < 4)
        {
            return [];
        }

        var items = new List<WinGetUpgradeItem>();
        for (var i = sepIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                if (items.Count > 0)
                {
                    break;
                }

                continue;
            }

            if (LooksLikeFooterLine(line))
            {
                break;
            }

            if (TryParseDataRow(line, columns, out var item) && item is not null)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private string? LocateWinGetExecutable()
    {
        if (_executablePathOverride is not null)
        {
            return SafeFileExists(_executablePathOverride) ? _executablePathOverride : null;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var aliasPath = Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe");
            if (SafeFileExists(aliasPath))
            {
                return aliasPath;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = segment.Trim('"');
                if (string.IsNullOrWhiteSpace(dir)
                    || dir.StartsWith(@"\\", StringComparison.Ordinal)
                    || !Path.IsPathFullyQualified(dir))
                {
                    continue;
                }

                var candidate = Path.Combine(dir, "winget.exe");
                if (SafeFileExists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static async Task<ProcessRunResult> RunProcessAsync(
        string exePath,
        string[] args,
        TimeSpan timeout,
        CancellationToken cancel)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessRunResult(-1, "", "", TimedOut: false, Cancelled: false, Detail: ex.Message);
        }

        if (proc is null)
        {
            return new ProcessRunResult(-1, "", "", TimedOut: false, Cancelled: false, Detail: "Process did not start.");
        }

        using (proc)
        {
            // Start draining both pipes concurrently before waiting so large outputs cannot deadlock.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);

            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeoutCts.Token);

            var timedOut = false;
            var cancelled = false;
            try
            {
                await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                }
                else
                {
                    timedOut = true;
                }

                TryKillProcessTree(proc);
            }

            var output = await ReadTaskSafelyAsync(stdoutTask).ConfigureAwait(false);
            var error = await ReadTaskSafelyAsync(stderrTask).ConfigureAwait(false);
            var exitCode = cancelled || timedOut ? -1 : SafeExitCode(proc);
            var detail = cancelled
                ? "Operation cancelled."
                : timedOut
                    ? $"winget timed out after {timeout.TotalSeconds:0} seconds."
                    : null;

            return new ProcessRunResult(exitCode, output, error, timedOut, cancelled, detail);
        }
    }

    private static async Task<string> ReadTaskSafelyAsync(Task<string> readTask)
    {
        try
        {
            return await readTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return "";
        }
    }

    private static void TryKillProcessTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static int SafeExitCode(Process proc)
    {
        try
        {
            return proc.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static List<string> NormalizeLines(string stdout)
    {
        var rawLines = stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var result = new List<string>(rawLines.Length);
        foreach (var raw in rawLines)
        {
            // Progress spinners use bare '\r' to overwrite in place; keep the final frame only.
            var lastCr = raw.LastIndexOf('\r');
            var line = lastCr >= 0 ? raw[(lastCr + 1)..] : raw;
            result.Add(line.TrimEnd());
        }

        return result;
    }

    private static int FindSeparatorLineIndex(List<string> lines)
    {
        for (var i = 1; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length < 10)
            {
                continue;
            }

            var allDashes = true;
            foreach (var ch in trimmed)
            {
                if (ch is not '-' and not '─')
                {
                    allDashes = false;
                    break;
                }
            }

            if (allDashes && !string.IsNullOrWhiteSpace(lines[i - 1]))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<int> ParseHeaderColumnOffsets(string headerLine)
    {
        var offsets = new List<int>(5);
        var displayCol = 0;
        var inToken = false;

        foreach (var ch in headerLine)
        {
            var isSpace = char.IsWhiteSpace(ch);
            if (!isSpace && !inToken)
            {
                offsets.Add(displayCol);
                inToken = true;
            }
            else if (isSpace)
            {
                inToken = false;
            }

            displayCol += GetDisplayWidth(ch);
        }

        return offsets;
    }

    private static bool TryParseDataRow(string line, List<int> columns, out WinGetUpgradeItem? item)
    {
        item = null;
        if (columns.Count < 4)
        {
            return false;
        }

        var name = SliceByDisplayWidth(line, columns[0], columns[1]).Trim();
        var id = SliceByDisplayWidth(line, columns[1], columns[2]).Trim();
        var installed = SliceByDisplayWidth(line, columns[2], columns[3]).Trim();
        string available;
        string source;

        if (columns.Count >= 5)
        {
            available = SliceByDisplayWidth(line, columns[3], columns[4]).Trim();
            source = SliceByDisplayWidth(line, columns[4], int.MaxValue).Trim();
        }
        else
        {
            available = SliceByDisplayWidth(line, columns[3], int.MaxValue).Trim();
            source = "";
        }

        if (!WinGetPolicy.IsValidPackageId(id))
        {
            // Fall back to tokenizing from the right when narrow/wide glyphs shift console column alignment.
            if (!TryParseDataRowFromRight(line, hasSourceColumn: columns.Count >= 5, out item))
            {
                return false;
            }

            return true;
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(available))
        {
            return false;
        }

        item = new WinGetUpgradeItem(name, id, installed, available, source);
        return true;
    }

    private static bool TryParseDataRowFromRight(string line, bool hasSourceColumn, out WinGetUpgradeItem? item)
    {
        item = null;
        var tokens = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var minTokens = hasSourceColumn ? 5 : 4;
        if (tokens.Length < minTokens)
        {
            return false;
        }

        var source = hasSourceColumn ? tokens[^1] : "";
        var available = hasSourceColumn ? tokens[^2] : tokens[^1];
        var installed = hasSourceColumn ? tokens[^3] : tokens[^2];
        var id = hasSourceColumn ? tokens[^4] : tokens[^3];
        var nameEnd = tokens.Length - (hasSourceColumn ? 4 : 3);
        var name = string.Join(' ', tokens[..nameEnd]);

        if (!WinGetPolicy.IsValidPackageId(id)
            || string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(installed)
            || string.IsNullOrWhiteSpace(available))
        {
            return false;
        }

        item = new WinGetUpgradeItem(name, id, installed, available, source);
        return true;
    }

    private static string SliceByDisplayWidth(string text, int startCol, int endCol)
    {
        var sb = new StringBuilder();
        var col = 0;
        foreach (var ch in text)
        {
            var width = GetDisplayWidth(ch);
            if (col >= endCol)
            {
                break;
            }

            if (col >= startCol)
            {
                sb.Append(ch);
            }

            col += width;
        }

        return sb.ToString();
    }

    private static int GetDisplayWidth(char ch)
    {
        // East Asian Wide / Fullwidth ranges commonly emitted by localized winget output.
        if ((ch >= 0x1100 && ch <= 0x115F)
            || (ch >= 0x2E80 && ch <= 0xA4CF)
            || (ch >= 0xAC00 && ch <= 0xD7A3)
            || (ch >= 0xF900 && ch <= 0xFAFF)
            || (ch >= 0xFE10 && ch <= 0xFE19)
            || (ch >= 0xFE30 && ch <= 0xFE6F)
            || (ch >= 0xFF00 && ch <= 0xFF60)
            || (ch >= 0xFFE0 && ch <= 0xFFE6))
        {
            return 2;
        }

        return 1;
    }

    private static bool LooksLikeFooterLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Contains("upgrades available", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("upgrade available", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("个程序包", StringComparison.Ordinal)
            || trimmed.Contains("个升级", StringComparison.Ordinal)
            || trimmed.Contains("require explicit targeting", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeNoUpgradesOutput(string stdout) =>
        stdout.Contains("No installed package found matching input criteria", StringComparison.OrdinalIgnoreCase)
        || stdout.Contains("No applicable upgrade found", StringComparison.OrdinalIgnoreCase)
        || stdout.Contains("找不到与输入条件匹配的已安装程序包", StringComparison.Ordinal)
        || stdout.Contains("没有可用的升级", StringComparison.Ordinal);

    private sealed record ProcessRunResult(
        int ExitCode,
        string Output,
        string Error,
        bool TimedOut,
        bool Cancelled,
        string? Detail);
}

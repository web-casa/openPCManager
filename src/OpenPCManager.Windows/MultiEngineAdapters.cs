using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using OpenPCManager.Core;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Bounded out-of-process CLI runner shared by optional external antivirus adapters.
/// Always uses <see cref="ProcessStartInfo.ArgumentList"/> with <c>UseShellExecute = false</c>,
/// <c>CreateNoWindow = true</c>, closed stdin, concurrent bounded stdout/stderr draining,
/// timeout enforcement, and process-tree termination on cancel/timeout.
/// </summary>
internal static class ExternalEngineProcessRunner
{
    public const int DefaultMaxOutputChars = 2 * 1024 * 1024;
    private const int ReadChunkSize = 4096;

    public static async Task<CliRunResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancel,
        int maxOutputChars = DefaultMaxOutputChars)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in arguments)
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
            return new CliRunResult(-1, "", "", TimedOut: false, Cancelled: false, Truncated: false, Detail: ex.Message);
        }

        if (proc is null)
        {
            return new CliRunResult(-1, "", "", TimedOut: false, Cancelled: false, Truncated: false, Detail: "Process failed to start.");
        }

        using (proc)
        {
            try
            {
                // Close stdin immediately so CLI tools can never hang waiting for interactive input.
                proc.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }

            var stdoutTask = ReadBoundedAsync(proc.StandardOutput, maxOutputChars);
            var stderrTask = ReadBoundedAsync(proc.StandardError, maxOutputChars);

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

            var stdoutResult = await AwaitDrainSafelyAsync(stdoutTask).ConfigureAwait(false);
            var stderrResult = await AwaitDrainSafelyAsync(stderrTask).ConfigureAwait(false);
            var exitCode = cancelled || timedOut ? -1 : TryGetExitCode(proc);
            var detail = cancelled
                ? "Scan cancelled."
                : timedOut
                    ? $"Engine timed out after {timeout.TotalSeconds:0} seconds."
                    : null;

            return new CliRunResult(
                exitCode,
                stdoutResult.Text,
                stderrResult.Text,
                timedOut,
                cancelled,
                stdoutResult.Truncated || stderrResult.Truncated,
                detail);
        }
    }

    public static bool TryValidateLocalScanTarget(string? rawTarget, out string validatedPath, out string? error)
    {
        validatedPath = "";
        error = null;

        if (string.IsNullOrWhiteSpace(rawTarget)
            || rawTarget.StartsWith(@"\\", StringComparison.Ordinal)
            || rawTarget.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(rawTarget))
        {
            error = "Scan target must be a local fully qualified path.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(rawTarget);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "Scan target path is invalid.";
            return false;
        }

        if ((Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.IsUnc)
            || (!File.Exists(full) && !Directory.Exists(full))
            || FileCleaner.HasReparsePointOnPath(full))
        {
            error = "Scan target does not exist or traverses a reparse point.";
            return false;
        }

        validatedPath = full;
        return true;
    }

    private static async Task<BoundedReadResult> ReadBoundedAsync(StreamReader reader, int maxChars)
    {
        var sb = new StringBuilder(Math.Min(maxChars, 16 * 1024));
        var buffer = new char[ReadChunkSize];
        var truncated = false;

        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                var remaining = maxChars - sb.Length;
                if (remaining > 0)
                {
                    var toAppend = Math.Min(read, remaining);
                    sb.Append(buffer, 0, toAppend);
                    if (toAppend < read)
                    {
                        truncated = true;
                    }
                }
                else
                {
                    truncated = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        return new BoundedReadResult(sb.ToString(), truncated);
    }

    private static async Task<BoundedReadResult> AwaitDrainSafelyAsync(Task<BoundedReadResult> task)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return new BoundedReadResult("", Truncated: true);
        }
    }

    private static int TryGetExitCode(Process proc)
    {
        try
        {
            return proc.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return -1;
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

    internal readonly record struct BoundedReadResult(string Text, bool Truncated);

    internal sealed record CliRunResult(
        int ExitCode,
        string StdOut,
        string StdErr,
        bool TimedOut,
        bool Cancelled,
        bool Truncated,
        string? Detail);
}

/// <summary>
/// Strictly read-only CLI adapter for optional Loki-RS (<c>loki-rs.exe</c> / <c>loki.exe</c>).
/// </summary>
public sealed class LokiRsEngineAdapter : IScanEngineAdapter
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly string? _executablePathOverride;
    private readonly TimeSpan _timeout;
    private readonly IEngineSetupManager _setupManager;

    public LokiRsEngineAdapter(
        string? executablePathOverride = null,
        TimeSpan? timeout = null,
        IEngineSetupManager? setupManager = null)
    {
        _executablePathOverride = executablePathOverride;
        _timeout = timeout ?? DefaultTimeout;
        _setupManager = setupManager ?? new EngineSetupManager();
    }

    public ScanEngineKind Kind => ScanEngineKind.LokiRs;

    public EngineAvailability CheckAvailability() => _setupManager.Detect(Kind, _executablePathOverride);

    public static string[] BuildArguments(string targetPath) =>
        ["--jsonl", "-p", targetPath];

    public async Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError);
        }

        var availability = CheckAvailability();
        if (!availability.IsAvailable || string.IsNullOrWhiteSpace(availability.ExecutablePath))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Unavailable, -1, [], started, DateTimeOffset.UtcNow, availability.Detail ?? "Loki-RS is not installed.");
        }

        var args = BuildArguments(validated);
        var run = await ExternalEngineProcessRunner.RunAsync(availability.ExecutablePath, args, _timeout, cancel).ConfigureAwait(false);
        if (run.Cancelled)
        {
            return new EngineRunReport(Kind, EngineRunStatus.Cancelled, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        if (run.TimedOut)
        {
            return new EngineRunReport(Kind, EngineRunStatus.TimedOut, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        var findings = ParseLokiOutput(run.StdOut);
        var status = run.ExitCode == 0 || findings.Count > 0 ? EngineRunStatus.Completed : EngineRunStatus.Failed;
        var detail = status == EngineRunStatus.Failed
            ? (!string.IsNullOrWhiteSpace(run.StdErr) ? run.StdErr.Trim() : run.Detail ?? $"Loki-RS exited with code {run.ExitCode}.")
            : null;
        return new EngineRunReport(Kind, status, run.ExitCode, findings, started, DateTimeOffset.UtcNow, detail, run.Truncated);
    }

    public static EngineScanFinding? ParseLokiJsonLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var levelStr = TryGetString(root, "level") ?? TryGetString(root, "severity") ?? "INFO";
            var file = TryGetString(root, "file") ?? TryGetString(root, "path") ?? TryGetString(root, "file_path") ?? "";
            var message = TryGetString(root, "message") ?? TryGetString(root, "msg") ?? TryGetString(root, "reason") ?? "";
            var rule = TryGetString(root, "rule") ?? TryGetString(root, "match") ?? levelStr;
            var score = TryGetInt(root, "score");
            var reasons = TryGetStringArray(root, "reasons");

            var severity = MapLevelToSeverity(levelStr, score);
            if (string.IsNullOrWhiteSpace(file) && string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            // Skip purely informational startup/heartbeat log lines with no file target.
            if (severity == EngineFindingSeverity.Info && string.IsNullOrWhiteSpace(file) && (score is null or <= 0))
            {
                return null;
            }

            return new EngineScanFinding(
                Engine: ScanEngineKind.LokiRs,
                Severity: severity,
                TargetPath: file,
                RuleOrSignature: rule,
                Message: message,
                Score: score,
                Reasons: reasons);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<EngineScanFinding> ParseLokiOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var findings = new List<EngineScanFinding>();
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var finding = ParseLokiJsonLine(line);
            if (finding is not null)
            {
                findings.Add(finding);
            }
        }

        return findings;
    }

    private static EngineFindingSeverity MapLevelToSeverity(string level, int? score)
    {
        var upper = level.Trim().ToUpperInvariant();
        return upper switch
        {
            "ALERT" or "CRITICAL" or "MALICIOUS" => EngineFindingSeverity.Critical,
            "WARNING" or "WARN" or "HIGH" => EngineFindingSeverity.High,
            "NOTICE" or "MEDIUM" or "SUSPICIOUS" => EngineFindingSeverity.Medium,
            "LOW" => EngineFindingSeverity.Low,
            "INFO" or "INFORMATION" or "DEBUG" => score is >= 70 ? EngineFindingSeverity.High
                : score is >= 40 ? EngineFindingSeverity.Medium
                : EngineFindingSeverity.Info,
            _ => score is >= 80 ? EngineFindingSeverity.Critical
                : score is >= 60 ? EngineFindingSeverity.High
                : score is >= 40 ? EngineFindingSeverity.Medium
                : EngineFindingSeverity.Low,
        };
    }

    internal static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    internal static int? TryGetInt(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
            {
                return val;
            }
        }

        return null;
    }

    internal static IReadOnlyList<string>? TryGetStringArray(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
            }
        }

        return list.Count > 0 ? list : null;
    }
}

/// <summary>
/// Strictly read-only CLI adapter for optional Sylvode SD (<c>sd.exe</c>).
/// Never passes <c>--quarantine</c>, <c>--delete</c>, <c>--remove</c>, or any mutating option.
/// </summary>
public sealed class SylvodeSdEngineAdapter : IScanEngineAdapter
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly string? _executablePathOverride;
    private readonly TimeSpan _timeout;
    private readonly IEngineSetupManager _setupManager;

    public SylvodeSdEngineAdapter(
        string? executablePathOverride = null,
        TimeSpan? timeout = null,
        IEngineSetupManager? setupManager = null)
    {
        _executablePathOverride = executablePathOverride;
        _timeout = timeout ?? DefaultTimeout;
        _setupManager = setupManager ?? new EngineSetupManager();
    }

    public ScanEngineKind Kind => ScanEngineKind.SylvodeSd;

    public EngineAvailability CheckAvailability() => _setupManager.Detect(Kind, _executablePathOverride);

    public static string[] BuildArguments(string targetPath) =>
        ["scan", "--json", targetPath];

    public async Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError);
        }

        var availability = CheckAvailability();
        if (!availability.IsAvailable || string.IsNullOrWhiteSpace(availability.ExecutablePath))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Unavailable, -1, [], started, DateTimeOffset.UtcNow, availability.Detail ?? "Sylvode SD is not installed.");
        }

        var args = BuildArguments(validated);
        var run = await ExternalEngineProcessRunner.RunAsync(availability.ExecutablePath, args, _timeout, cancel).ConfigureAwait(false);
        if (run.Cancelled)
        {
            return new EngineRunReport(Kind, EngineRunStatus.Cancelled, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        if (run.TimedOut)
        {
            return new EngineRunReport(Kind, EngineRunStatus.TimedOut, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        var findings = ParseSylvodeSdOutput(run.StdOut);
        var status = run.ExitCode is 0 or 1 || findings.Count > 0 ? EngineRunStatus.Completed : EngineRunStatus.Failed;
        var detail = status == EngineRunStatus.Failed
            ? (!string.IsNullOrWhiteSpace(run.StdErr) ? run.StdErr.Trim() : run.Detail ?? $"sd.exe exited with code {run.ExitCode}.")
            : null;
        return new EngineRunReport(Kind, status, run.ExitCode, findings, started, DateTimeOffset.UtcNow, detail, run.Truncated);
    }

    public static IReadOnlyList<EngineScanFinding> ParseSylvodeSdOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var trimmed = output.Trim();
        var findings = new List<EngineScanFinding>();

        // 1. JSON array or object payload.
        if ((trimmed.StartsWith('[') && trimmed.EndsWith(']')) || (trimmed.StartsWith('{') && trimmed.EndsWith('}')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var finding = ParseJsonObject(item);
                        if (finding is not null)
                        {
                            findings.Add(finding);
                        }
                    }

                    return findings;
                }

                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("findings", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in arr.EnumerateArray())
                        {
                            var finding = ParseJsonObject(item);
                            if (finding is not null)
                            {
                                findings.Add(finding);
                            }
                        }

                        return findings;
                    }

                    var single = ParseJsonObject(doc.RootElement);
                    if (single is not null)
                    {
                        findings.Add(single);
                        return findings;
                    }
                }
            }
            catch (JsonException)
            {
                // Fall through to line-by-line parsing (JSONL / text).
            }
        }

        // 2. JSONL or text fallback.
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var ln = line.Trim();
            if (string.IsNullOrEmpty(ln))
            {
                continue;
            }

            if (ln.StartsWith('{') && ln.EndsWith('}'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(ln);
                    var finding = ParseJsonObject(doc.RootElement);
                    if (finding is not null)
                    {
                        findings.Add(finding);
                    }

                    continue;
                }
                catch (JsonException)
                {
                }
            }

            var textFinding = ParseTextLine(ln);
            if (textFinding is not null)
            {
                findings.Add(textFinding);
            }
        }

        return findings;
    }

    private static EngineScanFinding? ParseJsonObject(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var path = LokiRsEngineAdapter.TryGetString(obj, "path")
            ?? LokiRsEngineAdapter.TryGetString(obj, "file")
            ?? "";
        var rule = LokiRsEngineAdapter.TryGetString(obj, "rule")
            ?? LokiRsEngineAdapter.TryGetString(obj, "signature")
            ?? LokiRsEngineAdapter.TryGetString(obj, "name")
            ?? "SylvodeSdDetection";
        var message = LokiRsEngineAdapter.TryGetString(obj, "message")
            ?? LokiRsEngineAdapter.TryGetString(obj, "description")
            ?? LokiRsEngineAdapter.TryGetString(obj, "reason")
            ?? rule;
        var levelStr = LokiRsEngineAdapter.TryGetString(obj, "severity")
            ?? LokiRsEngineAdapter.TryGetString(obj, "level")
            ?? "HIGH";
        var score = LokiRsEngineAdapter.TryGetInt(obj, "score");
        var reasons = LokiRsEngineAdapter.TryGetStringArray(obj, "reasons");

        if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var severity = levelStr.Trim().ToUpperInvariant() switch
        {
            "CRITICAL" or "ALERT" => EngineFindingSeverity.Critical,
            "HIGH" or "WARNING" or "MALWARE" => EngineFindingSeverity.High,
            "MEDIUM" or "SUSPICIOUS" => EngineFindingSeverity.Medium,
            "LOW" => EngineFindingSeverity.Low,
            "INFO" => EngineFindingSeverity.Info,
            _ => EngineFindingSeverity.High,
        };

        return new EngineScanFinding(ScanEngineKind.SylvodeSd, severity, path, rule, message, score, reasons);
    }

    private static EngineScanFinding? ParseTextLine(string line)
    {
        // Supports formats such as: "[HIGH] C:\path\sample.exe - Suspicious rule" or "DETECTED: C:\path\sample.exe (RuleName)"
        if (line.StartsWith('[') && line.IndexOf(']') is var closeIdx && closeIdx > 1)
        {
            var levelTag = line[1..closeIdx].Trim().ToUpperInvariant();
            var rest = line[(closeIdx + 1)..].Trim();
            var sev = levelTag switch
            {
                "CRITICAL" => EngineFindingSeverity.Critical,
                "HIGH" or "INFECTED" or "MALWARE" => EngineFindingSeverity.High,
                "MEDIUM" or "WARN" or "WARNING" => EngineFindingSeverity.Medium,
                "LOW" => EngineFindingSeverity.Low,
                _ => (EngineFindingSeverity?)null,
            };

            if (sev is not null && !string.IsNullOrWhiteSpace(rest))
            {
                var sepIdx = rest.IndexOf(" - ", StringComparison.Ordinal);
                var path = sepIdx > 0 ? rest[..sepIdx].Trim() : rest;
                var msg = sepIdx > 0 ? rest[(sepIdx + 3)..].Trim() : "Sylvode SD finding";
                return new EngineScanFinding(ScanEngineKind.SylvodeSd, sev.Value, path, msg, msg);
            }
        }

        if (line.StartsWith("DETECTED:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("FOUND:", StringComparison.OrdinalIgnoreCase))
        {
            var colonIdx = line.IndexOf(':');
            var rest = line[(colonIdx + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(rest))
            {
                return new EngineScanFinding(ScanEngineKind.SylvodeSd, EngineFindingSeverity.High, rest, "SylvodeSdDetection", line);
            }
        }

        return null;
    }
}

/// <summary>
/// Strictly read-only out-of-process CLI adapter for ClamAV (<c>clamscan.exe</c>, GPL-2.0-only).
/// Never links ClamAV in-process and NEVER passes <c>--remove</c>, <c>--move</c>, or <c>--copy</c>.
/// </summary>
public sealed class ClamAvEngineAdapter : IScanEngineAdapter
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(15);

    private readonly string? _executablePathOverride;
    private readonly TimeSpan _timeout;
    private readonly IEngineSetupManager _setupManager;

    public ClamAvEngineAdapter(
        string? executablePathOverride = null,
        TimeSpan? timeout = null,
        IEngineSetupManager? setupManager = null)
    {
        _executablePathOverride = executablePathOverride;
        _timeout = timeout ?? DefaultTimeout;
        _setupManager = setupManager ?? new EngineSetupManager();
    }

    public ScanEngineKind Kind => ScanEngineKind.ClamAv;

    public EngineAvailability CheckAvailability() => _setupManager.Detect(Kind, _executablePathOverride);

    public static string[] BuildArguments(string targetPath, bool recursive = false)
    {
        var args = new List<string>(4)
        {
            "--no-summary",
            "--stdout",
        };
        if (recursive)
        {
            args.Add("-r");
        }

        args.Add(targetPath);
        return [.. args];
    }

    public async Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError);
        }

        var availability = CheckAvailability();
        if (!availability.IsAvailable || string.IsNullOrWhiteSpace(availability.ExecutablePath))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Unavailable, -1, [], started, DateTimeOffset.UtcNow, availability.Detail ?? "ClamAV (clamscan.exe) is not installed.");
        }

        var isDir = Directory.Exists(validated);
        var args = BuildArguments(validated, recursive: isDir);
        var run = await ExternalEngineProcessRunner.RunAsync(availability.ExecutablePath, args, _timeout, cancel).ConfigureAwait(false);
        if (run.Cancelled)
        {
            return new EngineRunReport(Kind, EngineRunStatus.Cancelled, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        if (run.TimedOut)
        {
            return new EngineRunReport(Kind, EngineRunStatus.TimedOut, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        var findings = ParseClamAvOutput(run.StdOut);
        // ClamAV exit codes: 0 = no virus found, 1 = virus(es) found, 2 = some error(s) occurred.
        var status = run.ExitCode is 0 or 1 ? EngineRunStatus.Completed : EngineRunStatus.Failed;
        var detail = status == EngineRunStatus.Failed
            ? (!string.IsNullOrWhiteSpace(run.StdErr) ? run.StdErr.Trim() : run.Detail ?? $"clamscan.exe exited with code {run.ExitCode}.")
            : null;
        return new EngineRunReport(Kind, status, run.ExitCode, findings, started, DateTimeOffset.UtcNow, detail, run.Truncated);
    }

    public static IReadOnlyList<EngineScanFinding> ParseClamAvOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var findings = new List<EngineScanFinding>();
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (!trimmed.EndsWith(" FOUND", StringComparison.Ordinal))
            {
                continue;
            }

            // Format: "<path>: <signature> FOUND" (use LastIndexOf(':') to preserve Windows drive letters like "C:\").
            var withoutSuffix = trimmed[..^" FOUND".Length];
            var colonIdx = withoutSuffix.LastIndexOf(':');
            if (colonIdx <= 0 || colonIdx + 1 >= withoutSuffix.Length)
            {
                continue;
            }

            var path = withoutSuffix[..colonIdx].Trim();
            var signature = withoutSuffix[(colonIdx + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(signature))
            {
                continue;
            }

            findings.Add(new EngineScanFinding(
                Engine: ScanEngineKind.ClamAv,
                Severity: EngineFindingSeverity.High,
                TargetPath: path,
                RuleOrSignature: signature,
                Message: $"ClamAV matched signature '{signature}'."));
        }

        return findings;
    }
}

/// <summary>
/// Strictly read-only CLI adapter for VirusTotal YARA-X (<c>yr.exe</c>).
/// </summary>
public sealed class YaraXEngineAdapter : IScanEngineAdapter
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly string? _executablePathOverride;
    private readonly string? _rulesPath;
    private readonly Func<string?>? _rulesPathProvider;
    private readonly TimeSpan _timeout;
    private readonly IEngineSetupManager _setupManager;

    public YaraXEngineAdapter(
        string? rulesPath = null,
        string? executablePathOverride = null,
        TimeSpan? timeout = null,
        IEngineSetupManager? setupManager = null,
        Func<string?>? rulesPathProvider = null)
    {
        _rulesPath = rulesPath;
        _rulesPathProvider = rulesPathProvider;
        _executablePathOverride = executablePathOverride;
        _timeout = timeout ?? DefaultTimeout;
        _setupManager = setupManager ?? new EngineSetupManager();
    }

    public ScanEngineKind Kind => ScanEngineKind.YaraX;

    public EngineAvailability CheckAvailability()
    {
        var baseAvailability = _setupManager.Detect(Kind, _executablePathOverride);
        if (!baseAvailability.IsAvailable)
        {
            return baseAvailability;
        }

        var activeRulesPath = _rulesPathProvider?.Invoke() ?? _rulesPath;
        if (string.IsNullOrWhiteSpace(activeRulesPath)
            || !ExternalEngineProcessRunner.TryValidateLocalScanTarget(activeRulesPath, out var validRules, out _))
        {
            return new EngineAvailability(
                Kind,
                IsAvailable: false,
                ExecutablePath: baseAvailability.ExecutablePath,
                Detail: "YARA-X rules path is not configured or does not exist.");
        }

        return baseAvailability with { RulesPath = validRules };
    }

    public static string[] BuildArguments(string rulesPath, string targetPath) =>
        ["scan", rulesPath, targetPath];

    public async Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError);
        }

        var availability = CheckAvailability();
        if (!availability.IsAvailable
            || string.IsNullOrWhiteSpace(availability.ExecutablePath)
            || string.IsNullOrWhiteSpace(availability.RulesPath))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Unavailable, -1, [], started, DateTimeOffset.UtcNow, availability.Detail ?? "YARA-X is not ready.");
        }

        var args = BuildArguments(availability.RulesPath, validated);
        var run = await ExternalEngineProcessRunner.RunAsync(availability.ExecutablePath, args, _timeout, cancel).ConfigureAwait(false);
        if (run.Cancelled)
        {
            return new EngineRunReport(Kind, EngineRunStatus.Cancelled, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        if (run.TimedOut)
        {
            return new EngineRunReport(Kind, EngineRunStatus.TimedOut, run.ExitCode, [], started, DateTimeOffset.UtcNow, run.Detail, run.Truncated);
        }

        var findings = ParseYaraXOutput(run.StdOut);
        var status = run.ExitCode == 0 || findings.Count > 0 ? EngineRunStatus.Completed : EngineRunStatus.Failed;
        var detail = status == EngineRunStatus.Failed
            ? (!string.IsNullOrWhiteSpace(run.StdErr) ? run.StdErr.Trim() : run.Detail ?? $"yr.exe exited with code {run.ExitCode}.")
            : null;
        return new EngineRunReport(Kind, status, run.ExitCode, findings, started, DateTimeOffset.UtcNow, detail, run.Truncated);
    }

    public static IReadOnlyList<EngineScanFinding> ParseYaraXOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var findings = new List<EngineScanFinding>();
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed)
                || trimmed.StartsWith("error[", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("warning[", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("note:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var spaceIdx = trimmed.IndexOf(' ');
            if (spaceIdx <= 0 || spaceIdx + 1 >= trimmed.Length)
            {
                continue;
            }

            var ruleName = trimmed[..spaceIdx].Trim();
            var targetPath = trimmed[(spaceIdx + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(ruleName) || string.IsNullOrWhiteSpace(targetPath))
            {
                continue;
            }

            // Skip lines whose first token looks like a sentence fragment with colons rather than a YARA rule identifier.
            if (ruleName.EndsWith(':') && !ruleName.Contains('.', StringComparison.Ordinal))
            {
                continue;
            }

            findings.Add(new EngineScanFinding(
                Engine: ScanEngineKind.YaraX,
                Severity: EngineFindingSeverity.High,
                TargetPath: targetPath,
                RuleOrSignature: ruleName,
                Message: $"YARA-X rule '{ruleName}' matched."));
        }

        return findings;
    }
}

/// <summary>
/// Built-in pure-managed advisory PE heuristic engine adapter using <see cref="PEReader"/>,
/// <see cref="PeHeuristicScorer"/> (or custom <see cref="IPeRiskScorer"/>), and offline Authenticode verification.
/// Zero external DLLs or network access.
/// </summary>
public sealed class PeHeuristicEngineAdapter : IScanEngineAdapter
{
    private const int MaxEntropySampleBytes = 4 * 1024 * 1024;
    private const int MaxFilesPerDirectoryScan = 500;
    private const int MaxImportedApis = 2048;
    private const int MaxImportDescriptors = 256;
    private const int MaxThunksPerDll = 512;

    private static readonly HashSet<string> PeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".scr", ".ocx", ".cpl",
    };

    private readonly IPeRiskScorer _scorer;
    private readonly Func<string, AuthenticodeStatus> _signatureVerifier;
    private readonly int _reportScoreThreshold;

    public PeHeuristicEngineAdapter(
        IPeRiskScorer? scorer = null,
        Func<string, AuthenticodeStatus>? signatureVerifier = null,
        int reportScoreThreshold = 25)
    {
        _scorer = scorer ?? new PeHeuristicScorer();
        _signatureVerifier = signatureVerifier ?? AuthenticodeHelper.VerifyFile;
        _reportScoreThreshold = Math.Clamp(reportScoreThreshold, 0, 100);
    }

    public ScanEngineKind Kind => ScanEngineKind.PeHeuristic;

    public EngineAvailability CheckAvailability() => new(
        Kind,
        IsAvailable: true,
        ExecutablePath: null,
        Version: _scorer.ScorerId,
        Detail: "Built-in pure-managed advisory PE scorer.");

    public Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (cancel.IsCancellationRequested)
        {
            return Task.FromResult(new EngineRunReport(Kind, EngineRunStatus.Cancelled, -1, [], started, DateTimeOffset.UtcNow, "Scan cancelled."));
        }

        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return Task.FromResult(new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError));
        }

        var findings = new List<EngineScanFinding>();
        var truncated = false;

        try
        {
            if (File.Exists(validated))
            {
                var finding = EvaluateFile(validated);
                if (finding is not null)
                {
                    findings.Add(finding);
                }
            }
            else if (Directory.Exists(validated))
            {
                var scanned = 0;
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };

                foreach (var file in Directory.EnumerateFiles(validated, "*", enumOptions))
                {
                    if (cancel.IsCancellationRequested)
                    {
                        return Task.FromResult(new EngineRunReport(Kind, EngineRunStatus.Cancelled, -1, findings, started, DateTimeOffset.UtcNow, "Scan cancelled.", truncated));
                    }

                    if (!PeExtensions.Contains(Path.GetExtension(file)))
                    {
                        continue;
                    }

                    if (scanned >= MaxFilesPerDirectoryScan)
                    {
                        truncated = true;
                        break;
                    }

                    if (FileCleaner.HasReparsePointOnPath(file))
                    {
                        continue;
                    }

                    scanned++;
                    var finding = EvaluateFile(file);
                    if (finding is not null)
                    {
                        findings.Add(finding);
                    }
                }
            }

            return Task.FromResult(new EngineRunReport(Kind, EngineRunStatus.Completed, 0, findings, started, DateTimeOffset.UtcNow, OutputTruncated: truncated));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Task.FromResult(new EngineRunReport(Kind, EngineRunStatus.Failed, -1, findings, started, DateTimeOffset.UtcNow, ex.Message, truncated));
        }
    }

    internal EngineScanFinding? EvaluateFile(string filePath)
    {
        var features = ExtractPeFeatures(filePath);
        if (features is null)
        {
            return null;
        }

        var result = _scorer.Score(features);
        if (result.Score < _reportScoreThreshold)
        {
            return null;
        }

        var severity = result.Score switch
        {
            >= 75 => EngineFindingSeverity.Critical,
            >= 50 => EngineFindingSeverity.High,
            >= 25 => EngineFindingSeverity.Medium,
            > 0 => EngineFindingSeverity.Low,
            _ => EngineFindingSeverity.Info,
        };

        var message = result.ReasonKeys.Count > 0
            ? $"Advisory PE heuristic score {result.Score}/100 ({result.Level}): {string.Join(", ", result.ReasonKeys)}."
            : $"Advisory PE heuristic score {result.Score}/100 ({result.Level}).";

        return new EngineScanFinding(
            Engine: Kind,
            Severity: severity,
            TargetPath: filePath,
            RuleOrSignature: _scorer.ScorerId,
            Message: message,
            Score: result.Score,
            Reasons: result.ReasonKeys,
            IsAdvisoryOnly: result.IsAdvisoryOnly);
    }

    internal PeFeatureInput? ExtractPeFeatures(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var fileSize = stream.Length;
            if (fileSize < 64)
            {
                return null;
            }

            using var peReader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var peHeaders = peReader.PEHeaders;
            if (peHeaders.PEHeader is null)
            {
                return null;
            }

            var sectionNames = new List<string>(peHeaders.SectionHeaders.Length);
            double maxSectionEntropy = 0.0;

            foreach (var section in peHeaders.SectionHeaders)
            {
                sectionNames.Add(section.Name);
                if (section.SizeOfRawData <= 0 || section.PointerToRawData <= 0)
                {
                    continue;
                }

                var sampleLen = (int)Math.Min(section.SizeOfRawData, MaxEntropySampleBytes);
                if (section.PointerToRawData >= fileSize)
                {
                    continue;
                }

                var available = (int)Math.Min(sampleLen, fileSize - section.PointerToRawData);
                if (available <= 0)
                {
                    continue;
                }

                stream.Position = section.PointerToRawData;
                var buffer = new byte[available];
                var totalRead = ReadFully(stream, buffer);
                if (totalRead > 0)
                {
                    var entropy = PeHeuristicScorer.CalculateShannonEntropy(buffer.AsSpan(0, totalRead));
                    if (entropy > maxSectionEntropy)
                    {
                        maxSectionEntropy = entropy;
                    }
                }
            }

            stream.Position = 0;
            var overallSampleLen = (int)Math.Min(fileSize, MaxEntropySampleBytes);
            var overallBuffer = new byte[overallSampleLen];
            var overallRead = ReadFully(stream, overallBuffer);
            var overallEntropy = overallRead > 0
                ? PeHeuristicScorer.CalculateShannonEntropy(overallBuffer.AsSpan(0, overallRead))
                : 0.0;

            var importedApis = ReadNativeImportedApis(peReader);

            bool? isSigned = null;
            bool isTrusted = false;
            var sigStatus = _signatureVerifier(filePath);
            switch (sigStatus)
            {
                case AuthenticodeStatus.Valid:
                case AuthenticodeStatus.ValidMicrosoft:
                    isSigned = true;
                    isTrusted = true;
                    break;
                case AuthenticodeStatus.Untrusted:
                    isSigned = true;
                    isTrusted = false;
                    break;
                case AuthenticodeStatus.Unsigned:
                    isSigned = false;
                    isTrusted = false;
                    break;
                default:
                    isSigned = null;
                    isTrusted = false;
                    break;
            }

            return new PeFeatureInput(
                MaxSectionEntropy: maxSectionEntropy,
                OverallEntropy: overallEntropy,
                SectionNames: sectionNames,
                ImportedApis: importedApis,
                IsSigned: isSigned,
                IsSignatureTrusted: isTrusted,
                FileSizeBytes: fileSize,
                Is64Bit: peHeaders.PEHeader.Magic == PEMagic.PE32Plus,
                IsDll: peHeaders.IsDll);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<string> ReadNativeImportedApis(PEReader peReader)
    {
        var apis = new List<string>();
        var peHeader = peReader.PEHeaders.PEHeader;
        if (peHeader is null)
        {
            return apis;
        }

        var importDir = peHeader.ImportTableDirectory;
        if (importDir.RelativeVirtualAddress <= 0 || importDir.Size <= 0)
        {
            return apis;
        }

        var isPe32Plus = peHeader.Magic == PEMagic.PE32Plus;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var dirData = peReader.GetSectionData(importDir.RelativeVirtualAddress);
            if (dirData.Length < 20)
            {
                return apis;
            }

            var reader = dirData.GetReader();
            var descriptorCount = 0;

            while (reader.RemainingBytes >= 20 && descriptorCount < MaxImportDescriptors && apis.Count < MaxImportedApis)
            {
                descriptorCount++;
                var originalFirstThunk = reader.ReadInt32();
                _ = reader.ReadInt32(); // TimeDateStamp
                _ = reader.ReadInt32(); // ForwarderChain
                var nameRva = reader.ReadInt32();
                var firstThunk = reader.ReadInt32();

                if (originalFirstThunk == 0 && nameRva == 0 && firstThunk == 0)
                {
                    break;
                }

                var thunkRva = originalFirstThunk != 0 ? originalFirstThunk : firstThunk;
                if (thunkRva <= 0)
                {
                    continue;
                }

                ReadThunks(peReader, thunkRva, isPe32Plus, apis, seen);
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            // Malformed import directory must never crash advisory scoring.
        }

        return apis;
    }

    private static void ReadThunks(
        PEReader peReader,
        int thunkRva,
        bool isPe32Plus,
        List<string> apis,
        HashSet<string> seen)
    {
        var thunkData = peReader.GetSectionData(thunkRva);
        var entrySize = isPe32Plus ? 8 : 4;
        if (thunkData.Length < entrySize)
        {
            return;
        }

        var reader = thunkData.GetReader();
        var count = 0;

        while (reader.RemainingBytes >= entrySize && count < MaxThunksPerDll && apis.Count < MaxImportedApis)
        {
            count++;
            int hintNameRva;
            if (isPe32Plus)
            {
                var entry = reader.ReadUInt64();
                if (entry == 0)
                {
                    break;
                }

                // Skip imports by ordinal (MSB set).
                if ((entry & 0x8000_0000_0000_0000UL) != 0)
                {
                    continue;
                }

                var raw = entry & 0x7FFF_FFFFUL;
                if (raw > int.MaxValue || raw == 0)
                {
                    continue;
                }

                hintNameRva = (int)raw;
            }
            else
            {
                var entry = reader.ReadUInt32();
                if (entry == 0)
                {
                    break;
                }

                if ((entry & 0x8000_0000U) != 0)
                {
                    continue;
                }

                var raw = entry & 0x7FFF_FFFFU;
                if (raw > int.MaxValue || raw == 0)
                {
                    continue;
                }

                hintNameRva = (int)raw;
            }

            var apiName = ReadAsciiHintName(peReader, hintNameRva);
            if (!string.IsNullOrEmpty(apiName) && seen.Add(apiName))
            {
                apis.Add(apiName);
            }
        }
    }

    private static string? ReadAsciiHintName(PEReader peReader, int hintNameRva)
    {
        try
        {
            var data = peReader.GetSectionData(hintNameRva);
            if (data.Length <= 2)
            {
                return null;
            }

            var reader = data.GetReader();
            _ = reader.ReadUInt16(); // Hint
            var maxLen = Math.Min(reader.RemainingBytes, 128);
            var sb = new StringBuilder(maxLen);
            for (var i = 0; i < maxLen; i++)
            {
                var b = reader.ReadByte();
                if (b == 0)
                {
                    break;
                }

                if (b is < 0x20 or > 0x7E)
                {
                    return null;
                }

                sb.Append((char)b);
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
            {
                break;
            }

            offset += read;
        }

        return offset;
    }
}

/// <summary>
/// Read-only adapter wrapping <see cref="IDefenderScanner"/> (<c>MpCmdRun.exe</c>) for
/// <see cref="ScanEngineKind.Defender"/> inside <see cref="MultiEngineScanOrchestrator"/>.
/// </summary>
public sealed class DefenderEngineAdapter : IScanEngineAdapter
{
    private readonly IDefenderScanner _scanner;

    public DefenderEngineAdapter(IDefenderScanner? scanner = null)
    {
        _scanner = scanner ?? new DefenderScanner();
    }

    public ScanEngineKind Kind => ScanEngineKind.Defender;

    public EngineAvailability CheckAvailability() => new(
        Kind,
        IsAvailable: _scanner.IsAvailable,
        Detail: _scanner.IsAvailable
            ? "Microsoft Defender (MpCmdRun.exe) is ready."
            : "Microsoft Defender scanner is unavailable.");

    public async Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        if (cancel.IsCancellationRequested)
        {
            return new EngineRunReport(Kind, EngineRunStatus.Cancelled, -1, [], started, DateTimeOffset.UtcNow, "Scan cancelled.");
        }

        if (!ExternalEngineProcessRunner.TryValidateLocalScanTarget(targetPath, out var validated, out var targetError))
        {
            return new EngineRunReport(Kind, EngineRunStatus.Failed, -1, [], started, DateTimeOffset.UtcNow, targetError);
        }

        var result = await _scanner.RunAsync(DefenderScanType.CustomPath, validated, cancel).ConfigureAwait(false);
        return result.Status switch
        {
            DefenderScanStatus.Clean => new EngineRunReport(
                Kind, EngineRunStatus.Completed, result.ExitCode, [], started, result.FinishedAt, result.Detail),
            DefenderScanStatus.ThreatsFound => new EngineRunReport(
                Kind, EngineRunStatus.Completed, result.ExitCode,
                [
                    new EngineScanFinding(
                        Kind,
                        EngineFindingSeverity.High,
                        validated,
                        "MicrosoftDefender",
                        string.IsNullOrWhiteSpace(result.Detail) ? "Microsoft Defender detected a threat." : result.Detail!,
                        IsAdvisoryOnly: false),
                ],
                started, result.FinishedAt, result.Detail),
            DefenderScanStatus.Cancelled => new EngineRunReport(
                Kind, EngineRunStatus.Cancelled, result.ExitCode, [], started, result.FinishedAt, result.Detail ?? "Scan cancelled."),
            DefenderScanStatus.Unavailable => new EngineRunReport(
                Kind, EngineRunStatus.Unavailable, result.ExitCode, [], started, result.FinishedAt, result.Detail ?? "Microsoft Defender unavailable."),
            _ => new EngineRunReport(
                Kind, EngineRunStatus.Failed, result.ExitCode, [], started, result.FinishedAt, result.Detail ?? result.Status.ToString()),
        };
    }
}

/// <summary>
/// Orchestrates selected read-only scan engine adapters.
/// Strictly honors <see cref="MultiEngineScanMode.DefenderOnly"/> by default, isolates individual
/// engine failures, and deduplicates findings across the aggregated report.
/// </summary>
public sealed class MultiEngineScanOrchestrator : IMultiEngineOrchestrator
{
    private readonly IReadOnlyDictionary<ScanEngineKind, IScanEngineAdapter> _adapters;

    public MultiEngineScanOrchestrator(IEnumerable<IScanEngineAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        var map = new Dictionary<ScanEngineKind, IScanEngineAdapter>();
        foreach (var adapter in adapters)
        {
            if (adapter is not null)
            {
                map[adapter.Kind] = adapter;
            }
        }

        _adapters = map;
    }

    public MultiEngineScanMode DefaultMode => ExternalEngineCatalog.DefaultMode;

    public async Task<MultiEngineScanReport> ScanAsync(
        string targetPath,
        MultiEngineScanMode mode = MultiEngineScanMode.DefenderOnly,
        IReadOnlyCollection<ScanEngineKind>? selectedEngines = null,
        CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        var reports = new List<EngineRunReport>();
        var allFindings = new List<EngineScanFinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<ScanEngineKind> candidates;
        if (mode == MultiEngineScanMode.DefenderOnly)
        {
            // Strictly refuse to invoke optional secondary engines when mode is DefenderOnly,
            // and never silently succeed with an empty report when Defender is not registered.
            candidates = [ScanEngineKind.Defender];
        }
        else if (selectedEngines is { Count: > 0 })
        {
            candidates = selectedEngines.Distinct();
        }
        else
        {
            candidates = _adapters.Keys;
        }

        foreach (var kind in candidates)
        {
            if (cancel.IsCancellationRequested)
            {
                reports.Add(new EngineRunReport(kind, EngineRunStatus.Cancelled, -1, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Scan cancelled."));
                continue;
            }

            if (!_adapters.TryGetValue(kind, out var adapter))
            {
                reports.Add(new EngineRunReport(kind, EngineRunStatus.Unavailable, -1, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "No adapter registered for engine."));
                continue;
            }

            try
            {
                var availability = adapter.CheckAvailability();
                if (!availability.IsAvailable)
                {
                    reports.Add(new EngineRunReport(kind, EngineRunStatus.Unavailable, -1, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, availability.Detail ?? "Engine is unavailable."));
                    continue;
                }

                var report = await adapter.ScanAsync(targetPath, cancel).ConfigureAwait(false);
                reports.Add(report);

                foreach (var finding in report.Findings)
                {
                    var key = BuildDedupeKey(finding);
                    if (seen.Add(key))
                    {
                        allFindings.Add(finding);
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                reports.Add(new EngineRunReport(kind, EngineRunStatus.Cancelled, -1, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Scan cancelled."));
            }
            catch (Exception ex)
            {
                reports.Add(new EngineRunReport(kind, EngineRunStatus.Failed, -1, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ex.Message));
            }
        }

        var note = mode == MultiEngineScanMode.DefenderOnly
            ? "Running in default DefenderOnly mode; optional secondary engines were not executed."
            : null;

        return new MultiEngineScanReport(
            Mode: mode,
            TargetPath: targetPath,
            EngineReports: reports,
            Findings: allFindings,
            StartedAtUtc: started,
            CompletedAtUtc: DateTimeOffset.UtcNow,
            Note: note);
    }

    private static string BuildDedupeKey(EngineScanFinding finding)
    {
        var normalizedPath = (finding.TargetPath ?? "").Trim().Replace('/', '\\');
        var rule = (finding.RuleOrSignature ?? "").Trim();
        return $"{finding.Engine}|{normalizedPath}|{rule}";
    }
}

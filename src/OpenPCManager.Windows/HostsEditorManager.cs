using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Tools;

namespace OpenPCManager.Windows;

/// <summary>
/// Structured Windows <c>hosts</c> file parser, serializer, critical-domain protector, and atomic
/// timestamped backup/restore manager. Accepts injectable file and backup paths for safe testing.
/// </summary>
public sealed class HostsEditorManager : IHostsEditorManager
{
    public const string DefaultHostsFilePath = @"C:\Windows\System32\drivers\etc\hosts";
    public const long MaxHostsFileBytes = 5 * 1024 * 1024;
    private const string SnapshotExtension = ".bak";
    private const string SnapshotPrefix = "hosts-";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly char[] WhitespaceSeparators = [' ', '\t'];

    private readonly string _hostsFilePath;
    private readonly string _backupDirectory;
    private readonly Func<DateTimeOffset> _clock;

    public HostsEditorManager(
        string? hostsFilePath = null,
        string? backupDirectory = null,
        Func<DateTimeOffset>? clock = null)
    {
        _hostsFilePath = string.IsNullOrWhiteSpace(hostsFilePath) ? DefaultHostsFilePath : hostsFilePath;
        _backupDirectory = string.IsNullOrWhiteSpace(backupDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "openPCManager",
                "hosts-backups")
            : backupDirectory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string HostsFilePath => _hostsFilePath;
    public string BackupDirectory => _backupDirectory;

    public HostsDocument Load()
    {
        var bytes = ReadBoundedBytes(_hostsFilePath);
        var text = Utf8NoBom.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        return Parse(text);
    }

    public static HostsDocument Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var newLine = content.Contains("\r\n", StringComparison.Ordinal)
            ? "\r\n"
            : content.Contains('\n', StringComparison.Ordinal)
                ? "\n"
                : Environment.NewLine;

        var hasTrailingNewLine = content.EndsWith("\r\n", StringComparison.Ordinal)
            || content.EndsWith('\n', StringComparison.Ordinal)
            || content.EndsWith('\r', StringComparison.Ordinal);

        if (content.Length == 0)
        {
            return new HostsDocument([], newLine, HasTrailingNewLine: false);
        }

        var rawLines = content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        var count = hasTrailingNewLine && rawLines.Length > 0 && rawLines[^1].Length == 0
            ? rawLines.Length - 1
            : rawLines.Length;

        var items = new List<HostsLineItem>(count);
        for (var i = 0; i < count; i++)
        {
            items.Add(ParseLine(i + 1, rawLines[i]));
        }

        return new HostsDocument(items.AsReadOnly(), newLine, hasTrailingNewLine);
    }

    public static string Serialize(HostsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Lines.Count == 0)
        {
            return string.Empty;
        }

        var text = string.Join(document.NewLine, document.Lines.Select(l => l.RawLine));
        return document.HasTrailingNewLine ? text + document.NewLine : text;
    }

    public static HostsDocument AddEntry(
        HostsDocument document,
        string ipAddress,
        IReadOnlyList<string> hostnames,
        string? inlineComment = null,
        bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IPAddress.TryParse(ipAddress, out _))
        {
            throw new ArgumentException($"Invalid IP address: '{ipAddress}'.", nameof(ipAddress));
        }

        if (hostnames is null || hostnames.Count == 0 || hostnames.All(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("At least one hostname is required.", nameof(hostnames));
        }

        var cleanHosts = hostnames
            .Select(h => h.Trim())
            .Where(h => h.Length > 0)
            .ToArray();

        if (cleanHosts.Length == 0)
        {
            throw new ArgumentException("At least one valid hostname is required.", nameof(hostnames));
        }

        foreach (var host in cleanHosts)
        {
            if (host.Any(static ch => ch < 0x20 || ch == 0x7F) || !IsPlausibleHostname(host))
            {
                throw new ArgumentException($"Invalid hostname: '{host}'.", nameof(hostnames));
            }
        }

        if (inlineComment is not null && inlineComment.Any(static ch => ch is '\r' or '\n' or '\0'))
        {
            throw new ArgumentException("Inline comment cannot contain newlines or NUL characters.", nameof(inlineComment));
        }

        var rawLine = FormatEntryLine(ipAddress.Trim(), cleanHosts, inlineComment, enabled);
        var lineItem = ParseLine(document.Lines.Count + 1, rawLine);

        var updated = new List<HostsLineItem>(document.Lines.Count + 1);
        updated.AddRange(document.Lines);
        updated.Add(lineItem);
        return document with { Lines = RenumberLines(updated) };
    }

    public static HostsDocument SetEntryEnabled(HostsDocument document, int lineNumber, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(document);
        var updated = new List<HostsLineItem>(document.Lines.Count);
        foreach (var item in document.Lines)
        {
            if (item.LineNumber == lineNumber && item.Kind == HostsLineKind.Entry && item.IpAddress is not null && item.Hostnames is not null)
            {
                var rawLine = FormatEntryLine(item.IpAddress, item.Hostnames, item.InlineComment, enabled);
                updated.Add(ParseLine(item.LineNumber, rawLine));
            }
            else
            {
                updated.Add(item);
            }
        }

        return document with { Lines = updated.AsReadOnly() };
    }

    public static HostsDocument RemoveEntryAt(HostsDocument document, int lineNumber)
    {
        ArgumentNullException.ThrowIfNull(document);
        var remaining = document.Lines.Where(l => l.LineNumber != lineNumber).ToList();
        return document with { Lines = RenumberLines(remaining) };
    }

    public HostsSnapshotResult CreateSnapshot()
    {
        try
        {
            var bytes = ReadBoundedBytes(_hostsFilePath);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var now = _clock().ToUniversalTime();
            var stamp = now.ToString("yyyyMMdd-HHmmss-fff'Z'", CultureInfo.InvariantCulture);

            Directory.CreateDirectory(_backupDirectory);

            var baseId = $"{SnapshotPrefix}{stamp}-{sha256[..8]}";
            var snapshotId = baseId;
            var destPath = Path.Combine(_backupDirectory, snapshotId + SnapshotExtension);
            var suffix = 1;
            while (File.Exists(destPath))
            {
                snapshotId = $"{baseId}-{suffix++}";
                destPath = Path.Combine(_backupDirectory, snapshotId + SnapshotExtension);
            }

            WriteBytesAtomic(destPath, bytes, overwrite: false);

            var info = new HostsSnapshotInfo(snapshotId, destPath, now, bytes.Length, sha256);
            return new HostsSnapshotResult(true, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new HostsSnapshotResult(false, null, ex.Message);
        }
    }

    public IReadOnlyList<HostsSnapshotInfo> ListSnapshots()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return [];
        }

        var list = new List<HostsSnapshotInfo>();
        foreach (var file in Directory.EnumerateFiles(_backupDirectory, $"{SnapshotPrefix}*{SnapshotExtension}"))
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxHostsFileBytes)
                {
                    continue;
                }

                var id = Path.GetFileNameWithoutExtension(info.Name);
                var bytes = ReadBoundedBytes(file);
                var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
                var created = TryParseSnapshotTimestamp(id) ?? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                list.Add(new HostsSnapshotInfo(id, info.FullName, created, info.Length, sha256));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return list
            .OrderByDescending(s => s.CreatedAtUtc)
            .ThenByDescending(s => s.SnapshotId, StringComparer.Ordinal)
            .ToArray();
    }

    public HostsSaveResult Save(HostsDocument document, bool createBackupFirst = true, bool allowCriticalDomains = false)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Re-serialize and re-parse so forged or stale caller-supplied Warnings metadata can never bypass policy.
        var serialized = Serialize(document);
        var reparsed = Parse(serialized);
        var hasUnparsed = reparsed.Lines.Any(l => l.Kind == HostsLineKind.Unparsed && l.Enabled);
        if (hasUnparsed && !allowCriticalDomains)
        {
            return new HostsSaveResult(
                false,
                BackupSnapshot: null,
                Warnings: ["Unparsed hosts line rejected."],
                Error: "Save blocked because the hosts document contains unparsed active lines.");
        }

        var warnings = reparsed.Lines
            .Where(l => l.Enabled && l.Warnings is { Count: > 0 })
            .SelectMany(l => l.Warnings!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (warnings.Length > 0 && !allowCriticalDomains)
        {
            return new HostsSaveResult(
                false,
                BackupSnapshot: null,
                Warnings: warnings,
                Error: "Save blocked because active entries modify critical domains. Confirm override to proceed.");
        }

        HostsSnapshotInfo? backupSnapshot = null;
        if (createBackupFirst && File.Exists(_hostsFilePath))
        {
            var snapResult = CreateSnapshot();
            if (!snapResult.Succeeded)
            {
                return new HostsSaveResult(
                    false,
                    BackupSnapshot: null,
                    Warnings: warnings,
                    Error: $"Failed to create pre-save backup snapshot: {snapResult.Error}");
            }

            backupSnapshot = snapResult.Snapshot;
        }

        try
        {
            var bytes = Utf8NoBom.GetBytes(serialized);
            if (bytes.Length > MaxHostsFileBytes)
            {
                return new HostsSaveResult(
                    false,
                    backupSnapshot,
                    warnings,
                    $"Serialized hosts content exceeds maximum allowed size of {MaxHostsFileBytes} bytes.");
            }

            WriteBytesAtomic(_hostsFilePath, bytes, overwrite: true);
            return new HostsSaveResult(true, backupSnapshot, warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new HostsSaveResult(false, backupSnapshot, warnings, ex.Message);
        }
    }

    public HostsSaveResult RestoreSnapshot(string snapshotId, bool createBackupBeforeRestore = true) =>
        RestoreSnapshot(snapshotId, createBackupBeforeRestore, allowCriticalDomains: false);

    public HostsSaveResult RestoreSnapshot(string snapshotId, bool createBackupBeforeRestore, bool allowCriticalDomains)
    {
        if (!IsSafeSnapshotId(snapshotId))
        {
            return new HostsSaveResult(false, null, [], "Invalid snapshot ID.");
        }

        string resolvedBackupDir;
        string snapshotPath;
        try
        {
            resolvedBackupDir = Path.GetFullPath(_backupDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            snapshotPath = Path.GetFullPath(Path.Combine(resolvedBackupDir, snapshotId + SnapshotExtension));
            if (!snapshotPath.StartsWith(resolvedBackupDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return new HostsSaveResult(false, null, [], "Snapshot path escapes the backup directory.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new HostsSaveResult(false, null, [], $"Invalid snapshot path: {ex.Message}");
        }

        if (!File.Exists(snapshotPath))
        {
            return new HostsSaveResult(false, null, [], $"Snapshot '{snapshotId}' was not found.");
        }

        byte[] bytes;
        string[] warnings;
        try
        {
            bytes = ReadBoundedBytes(snapshotPath);
            var parsedSnapshot = Parse(Utf8NoBom.GetString(bytes));
            warnings = parsedSnapshot.Lines
                .Where(l => l.Enabled && l.Warnings is { Count: > 0 })
                .SelectMany(l => l.Warnings!)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (parsedSnapshot.Lines.Any(l => l.Kind == HostsLineKind.Unparsed && l.Enabled) && !allowCriticalDomains)
            {
                return new HostsSaveResult(
                    false,
                    BackupSnapshot: null,
                    Warnings: warnings,
                    Error: "Restore blocked because snapshot contains active unparsed lines. Confirm override to proceed.");
            }

            if (warnings.Length > 0 && !allowCriticalDomains)
            {
                return new HostsSaveResult(
                    false,
                    BackupSnapshot: null,
                    Warnings: warnings,
                    Error: "Restore blocked because snapshot modifies critical domains. Confirm override to proceed.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new HostsSaveResult(false, null, [], ex.Message);
        }

        HostsSnapshotInfo? preRestoreSnapshot = null;
        if (createBackupBeforeRestore && File.Exists(_hostsFilePath))
        {
            var snapResult = CreateSnapshot();
            if (!snapResult.Succeeded)
            {
                return new HostsSaveResult(
                    false,
                    null,
                    [],
                    $"Failed to snapshot current hosts file before restore: {snapResult.Error}");
            }

            preRestoreSnapshot = snapResult.Snapshot;
        }

        try
        {
            WriteBytesAtomic(_hostsFilePath, bytes, overwrite: true);
            return new HostsSaveResult(true, preRestoreSnapshot, warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new HostsSaveResult(false, preRestoreSnapshot, [], ex.Message);
        }
    }

    private static HostsLineItem ParseLine(int lineNumber, string rawLine)
    {
        var trimmed = rawLine.Trim();
        if (trimmed.Length == 0)
        {
            return new HostsLineItem(lineNumber, HostsLineKind.Blank, rawLine);
        }

        if (trimmed.StartsWith('#'))
        {
            var afterHash = trimmed[1..].TrimStart();
            if (TryParseEntryBody(afterHash, out var disabledIp, out var disabledHosts, out var disabledComment))
            {
                var disabledWarnings = HostsCriticalDomainPolicy.EvaluateWarnings(disabledIp, disabledHosts);
                return new HostsLineItem(
                    lineNumber,
                    HostsLineKind.Entry,
                    rawLine,
                    Enabled: false,
                    IpAddress: disabledIp,
                    Hostnames: disabledHosts,
                    InlineComment: disabledComment,
                    HasCriticalDomainWarning: disabledWarnings.Count > 0,
                    Warnings: disabledWarnings);
            }

            return new HostsLineItem(lineNumber, HostsLineKind.Comment, rawLine);
        }

        if (TryParseEntryBody(trimmed, out var ip, out var hosts, out var inlineComment))
        {
            var warnings = HostsCriticalDomainPolicy.EvaluateWarnings(ip, hosts);
            return new HostsLineItem(
                lineNumber,
                HostsLineKind.Entry,
                rawLine,
                Enabled: true,
                IpAddress: ip,
                Hostnames: hosts,
                InlineComment: inlineComment,
                HasCriticalDomainWarning: warnings.Count > 0,
                Warnings: warnings);
        }

        return new HostsLineItem(lineNumber, HostsLineKind.Unparsed, rawLine);
    }

    private static bool TryParseEntryBody(
        string body,
        out string? ipAddress,
        out IReadOnlyList<string>? hostnames,
        out string? inlineComment)
    {
        ipAddress = null;
        hostnames = null;
        inlineComment = null;

        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        var hashIndex = body.IndexOf('#');
        string dataPart;
        if (hashIndex >= 0)
        {
            dataPart = body[..hashIndex].Trim();
            var commentText = body[(hashIndex + 1)..].Trim();
            inlineComment = commentText.Length > 0 ? commentText : null;
        }
        else
        {
            dataPart = body.Trim();
        }

        if (dataPart.Length == 0)
        {
            return false;
        }

        var tokens = dataPart.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
        {
            return false;
        }

        if (!IPAddress.TryParse(tokens[0], out _))
        {
            return false;
        }

        var hosts = tokens[1..];
        if (hosts.Any(h => !IsPlausibleHostname(h)))
        {
            return false;
        }

        ipAddress = tokens[0];
        hostnames = hosts;
        return true;
    }

    private static bool IsPlausibleHostname(string value)
    {
        if (value.Length == 0 || value.Length > 253)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatEntryLine(
        string ipAddress,
        IReadOnlyList<string> hostnames,
        string? inlineComment,
        bool enabled)
    {
        var prefix = enabled ? string.Empty : "# ";
        var hostPart = string.Join(' ', hostnames);
        var safeComment = inlineComment?.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\0", string.Empty, StringComparison.Ordinal);
        var commentPart = string.IsNullOrWhiteSpace(safeComment) ? string.Empty : $" # {safeComment.Trim()}";
        return $"{prefix}{ipAddress}\t{hostPart}{commentPart}";
    }

    private static IReadOnlyList<HostsLineItem> RenumberLines(List<HostsLineItem> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var expectedNumber = i + 1;
            if (lines[i].LineNumber != expectedNumber)
            {
                lines[i] = lines[i] with { LineNumber = expectedNumber };
            }
        }

        return lines.AsReadOnly();
    }

    private static bool IsSafeSnapshotId(string? snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId) || snapshotId.Length > 128)
        {
            return false;
        }

        if (snapshotId.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in snapshotId)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static DateTimeOffset? TryParseSnapshotTimestamp(string snapshotId)
    {
        if (!snapshotId.StartsWith(SnapshotPrefix, StringComparison.Ordinal) || snapshotId.Length < SnapshotPrefix.Length + 20)
        {
            return null;
        }

        var stampSpan = snapshotId.AsSpan(SnapshotPrefix.Length, 20);
        if (DateTimeOffset.TryParseExact(
            stampSpan,
            "yyyyMMdd-HHmmss-fff'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dto))
        {
            return dto;
        }

        return null;
    }

    private static byte[] ReadBoundedBytes(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"File not found: {path}", path);
        }

        if (info.Length > MaxHostsFileBytes)
        {
            throw new IOException($"Hosts file exceeds maximum allowed size of {MaxHostsFileBytes} bytes.");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var ms = new MemoryStream((int)Math.Min(info.Length, MaxHostsFileBytes));
        var buffer = new byte[16 * 1024];
        long totalRead = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > MaxHostsFileBytes)
            {
                throw new IOException($"Hosts file exceeds maximum allowed size of {MaxHostsFileBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static void WriteBytesAtomic(string targetPath, byte[] bytes, bool overwrite)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullTarget, overwrite);
            tempPath = null;
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}

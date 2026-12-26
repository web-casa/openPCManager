using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Clean;

public enum JournalStatus { Completed, Cancelled, Interrupted }

public enum JournalItemState { Deleted, Quarantined, Skipped, Failed, Cancelled, InProgressInterrupted }

public sealed record JournalItem(
    int Sequence, string RuleId, string Path, CleanAction RequestedAction, JournalItemState State,
    CleanReason Reason, long Bytes, long ReclaimedBytes, string? QuarantineId, string? Sha256);

public sealed record JournalOperation(
    Guid OperationId, Guid ScanId, string PlanId, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    JournalStatus Status, int PlannedFiles, IReadOnlyList<string> PlannedRules,
    long ProcessedBytes, long EstimatedReclaimedBytes, long? DiskFreeBefore, long? DiskFreeAfter,
    IReadOnlyList<JournalItem> Items)
{
    public int NotStartedFiles => Math.Max(0, PlannedFiles - Items.Count);
}

/// <summary>
/// Append-only, disk-flushed JSONL operation log. Every item records intent before touching disk
/// and outcome immediately afterwards, so a mid-process crash leaves every item accounted for.
/// </summary>
public sealed class OperationJournal(
    string folder, IFileRestorer? verifier = null, Action<string>? restrictDirectory = null, CleanScope? scope = null)
{
    private const string MarkerFileName = ".openpcmanager-journal";
    private static readonly byte[] MarkerBytes = "openpcmanager-journal-v1"u8.ToArray();

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public OperationJournalWriter Begin(
        Guid operationId, Guid scanId, string planId, DateTimeOffset startedAt,
        int plannedFiles, IReadOnlyList<string> plannedRules, long? diskFreeBefore)
    {
        if (scope is not null && verifier is null)
        {
            throw new InvalidOperationException("A directory verifier is required when a CleanScope is set.");
        }

        if (scope is not null && !scope.Contains(folder))
        {
            throw new IOException("Journal directory is outside the allowed scope.");
        }

        IDisposable? pin = null;
        FileStream? stream = null;
        try
        {
            if (verifier is not null && restrictDirectory is not null)
            {
                pin = EnsureOwnedFolder(verifier, restrictDirectory);
            }
            else
            {
                if (restrictDirectory is not null)
                {
                    restrictDirectory(folder);
                }
                else
                {
                    Directory.CreateDirectory(folder);
                }

                if (verifier is not null)
                {
                    pin = verifier.PinVerifiedDirectory(folder, scope, out _)
                        ?? throw new IOException("Journal directory is unsafe or outside the allowed scope.");
                }
            }

            var path = PathOf(operationId);
            if (scope is not null && !scope.Contains(path))
            {
                throw new IOException("Journal file is outside the allowed scope.");
            }

            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            var writer = new OperationJournalWriter(stream, Options, Utf8);
            stream = null;
            try
            {
                writer.WriteStart(operationId, scanId, planId, startedAt, plannedFiles, plannedRules, diskFreeBefore);
                return writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }
        finally
        {
            stream?.Dispose();
            pin?.Dispose();
        }
    }

    public JournalOperation? Load(Guid operationId)
    {
        using var pin = PinForRead(out var missing);
        if (missing)
        {
            return null;
        }

        var path = PathOf(operationId);
        return File.Exists(path) ? LoadFile(path, out _) : null;
    }

    public IReadOnlyList<JournalOperation> LoadAll() => LoadAll(out _);

    public IReadOnlyList<JournalOperation> LoadAll(out bool hasUnreadable)
    {
        hasUnreadable = false;
        using var pin = PinForRead(out var missing);
        if (missing)
        {
            return [];
        }

        var directory = new DirectoryInfo(folder);
        if (!directory.Exists)
        {
            return [];
        }

        var operations = new List<JournalOperation>();
        foreach (var file in directory.EnumerateFiles("*.jsonl"))
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            if (!Guid.TryParseExact(stem, "N", out _))
            {
                continue;
            }

            var op = LoadFile(file.FullName, out var unreadable);
            if (unreadable)
            {
                hasUnreadable = true;
            }
            else if (op is not null)
            {
                operations.Add(op);
            }
        }

        return operations.OrderByDescending(o => o.StartedAt).ToList();
    }

    private IDisposable EnsureOwnedFolder(IFileRestorer fileVerifier, Action<string> restrict)
    {
        var existingPin = fileVerifier.PinVerifiedDirectory(folder, scope, out var missing);
        var markerPath = Path.Combine(folder, MarkerFileName);
        if (existingPin is not null)
        {
            var marker = fileVerifier.ReadVerifiedFile(markerPath, scope, 64);
            if (marker is not null && marker.AsSpan().SequenceEqual(MarkerBytes))
            {
                existingPin.Dispose();
                // Always re-apply protected ACL even when marker matches, guarding against relaxed ACLs.
                restrict(folder);
                return fileVerifier.PinVerifiedDirectory(folder, scope, out _)
                    ?? throw new IOException("Journal directory is unsafe or outside the allowed scope.");
            }

            if (Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).Any())
            {
                existingPin.Dispose();
                throw new IOException("Journal directory already exists and is not owned by openPCManager.");
            }

            existingPin.Dispose();
            restrict(folder);
            var pin = fileVerifier.PinVerifiedDirectory(folder, scope, out _)
                ?? throw new IOException("Journal directory is unsafe or outside the allowed scope.");
            try
            {
                fileVerifier.WriteVerifiedNewFile(markerPath, MarkerBytes, scope);
                return pin;
            }
            catch
            {
                pin.Dispose();
                throw;
            }
        }

        if (!missing)
        {
            throw new IOException("Journal directory is unsafe or outside the allowed scope.");
        }

        restrict(folder);
        var createdPin = fileVerifier.PinVerifiedDirectory(folder, scope, out _)
            ?? throw new IOException("Journal directory is unsafe or outside the allowed scope.");
        try
        {
            fileVerifier.WriteVerifiedNewFile(markerPath, MarkerBytes, scope);
            return createdPin;
        }
        catch
        {
            createdPin.Dispose();
            throw;
        }
    }

    private IDisposable? PinForRead(out bool missing)
    {
        missing = false;
        if (verifier is null)
        {
            return null;
        }

        var pin = verifier.PinVerifiedDirectory(folder, scope, out missing);
        if (pin is null && !missing)
        {
            throw new IOException("Journal directory is unsafe or outside the allowed scope.");
        }

        return pin;
    }

    private string PathOf(Guid operationId) => Path.Combine(folder, operationId.ToString("N") + ".jsonl");

    private const int MaxLineChars = 64 * 1024;

    private JournalOperation? LoadFile(string path, out bool unreadable)
    {
        unreadable = false;
        Stream? stream = null;
        try
        {
            if (verifier is not null)
            {
                stream = verifier.OpenVerifiedReadStream(path, scope);
                if (stream is null)
                {
                    unreadable = true;
                    return null;
                }
            }
            else
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                {
                    unreadable = true;
                    return null;
                }

                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            unreadable = true;
            return null;
        }

        JournalRecord? start = null;
        JournalRecord? finish = null;
        var items = new Dictionary<int, JournalItem>();

        using (var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false))
        {
            while (true)
            {
                string? raw;
                try
                {
                    if (!TryReadBoundedLine(reader, MaxLineChars, out raw))
                    {
                        unreadable = true;
                        return null;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    unreadable = true;
                    return null;
                }

                if (raw is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                JournalRecord? entry;
                try
                {
                    entry = JsonSerializer.Deserialize<JournalRecord>(raw, Options);
                }
                catch (JsonException)
                {
                    // A truncated trailing line is expected if the process died mid-write.
                    break;
                }

                if (entry is null)
                {
                    continue;
                }

                switch (entry.Type)
                {
                    case "start":
                        start = entry;
                        break;
                    case "intent" when entry.Sequence is { } seq && entry.RuleId is not null && entry.Path is not null:
                        items[seq] = new JournalItem(
                            seq, entry.RuleId, entry.Path, entry.RequestedAction ?? CleanAction.Delete,
                            JournalItemState.InProgressInterrupted, CleanReason.None,
                            entry.Bytes ?? 0, 0, entry.QuarantineId, null);
                        break;
                    case "result" when entry.Sequence is { } seq && entry.RuleId is not null && entry.Path is not null:
                        var state = entry.Outcome switch
                        {
                            CleanOutcome.Deleted => JournalItemState.Deleted,
                            CleanOutcome.Quarantined => JournalItemState.Quarantined,
                            CleanOutcome.Skipped => JournalItemState.Skipped,
                            CleanOutcome.Cancelled => JournalItemState.Cancelled,
                            _ => JournalItemState.Failed,
                        };
                        items[seq] = new JournalItem(
                            seq, entry.RuleId, entry.Path, entry.RequestedAction ?? CleanAction.Delete,
                            state, entry.Reason ?? CleanReason.Unreadable,
                            entry.Bytes ?? 0, entry.ReclaimedBytes ?? 0, entry.QuarantineId, entry.Sha256);
                        break;
                    case "finish":
                        finish = entry;
                        break;
                }
            }
        }

        if (start is null || start.OperationId is not { } opId || start.ScanId is not { } scanId
            || start.PlanId is null || start.At is not { } startedAt)
        {
            unreadable = true;
            return null;
        }

        var ordered = items.OrderBy(p => p.Key).Select(p => p.Value).ToList();
        var hasInterrupted = ordered.Any(i => i.State == JournalItemState.InProgressInterrupted);
        var status = finish is null || hasInterrupted ? JournalStatus.Interrupted
            : finish.Cancelled == true ? JournalStatus.Cancelled
            : JournalStatus.Completed;
        var processed = finish?.ProcessedBytes ?? ordered
            .Where(i => i.State is JournalItemState.Deleted or JournalItemState.Quarantined)
            .Sum(i => i.Bytes);
        var reclaimed = finish?.EstimatedReclaimedBytes ?? ordered.Sum(i => i.ReclaimedBytes);

        return new JournalOperation(
            opId, scanId, start.PlanId, startedAt, finish?.At, status,
            start.PlannedFiles ?? ordered.Count, start.PlannedRules ?? [],
            processed, reclaimed, start.DiskFreeBefore, finish?.DiskFreeAfter, ordered);
    }

    private static bool TryReadBoundedLine(StreamReader reader, int maxChars, out string? line)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var next = reader.Read();
            if (next < 0)
            {
                line = sb.Length == 0 ? null : sb.ToString();
                return true;
            }

            if (next == '\n')
            {
                if (sb.Length > 0 && sb[^1] == '\r')
                {
                    sb.Length--;
                }

                line = sb.ToString();
                return true;
            }

            if (sb.Length >= maxChars)
            {
                line = null;
                return false;
            }

            sb.Append((char)next);
        }
    }

    internal sealed class JournalRecord
    {
        public string Type { get; set; } = "";
        public Guid? OperationId { get; set; }
        public Guid? ScanId { get; set; }
        public string? PlanId { get; set; }
        public DateTimeOffset? At { get; set; }
        public int? PlannedFiles { get; set; }
        public IReadOnlyList<string>? PlannedRules { get; set; }
        public int? Sequence { get; set; }
        public string? RuleId { get; set; }
        public string? Path { get; set; }
        public CleanAction? RequestedAction { get; set; }
        public CleanOutcome? Outcome { get; set; }
        public CleanReason? Reason { get; set; }
        public long? Bytes { get; set; }
        public long? ReclaimedBytes { get; set; }
        public string? QuarantineId { get; set; }
        public string? Sha256 { get; set; }
        public bool? Cancelled { get; set; }
        public long? ProcessedBytes { get; set; }
        public long? EstimatedReclaimedBytes { get; set; }
        public long? DiskFreeBefore { get; set; }
        public long? DiskFreeAfter { get; set; }
    }
}

public sealed class OperationJournalWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly JsonSerializerOptions _options;
    private readonly UTF8Encoding _encoding;

    internal OperationJournalWriter(FileStream stream, JsonSerializerOptions options, UTF8Encoding encoding)
    {
        _stream = stream;
        _options = options;
        _encoding = encoding;
    }

    internal void WriteStart(
        Guid operationId, Guid scanId, string planId, DateTimeOffset startedAt,
        int plannedFiles, IReadOnlyList<string> plannedRules, long? diskFreeBefore) =>
        Write(new OperationJournal.JournalRecord
        {
            Type = "start",
            OperationId = operationId,
            ScanId = scanId,
            PlanId = planId,
            At = startedAt,
            PlannedFiles = plannedFiles,
            PlannedRules = plannedRules,
            DiskFreeBefore = diskFreeBefore,
        });

    public void RecordIntent(int sequence, string ruleId, string path, CleanAction action, long bytes, string? quarantineId = null) =>
        Write(new OperationJournal.JournalRecord
        {
            Type = "intent",
            Sequence = sequence,
            RuleId = ruleId,
            Path = path,
            RequestedAction = action,
            Bytes = bytes,
            QuarantineId = quarantineId,
        });

    public void RecordResult(int sequence, FileCleanResult result) =>
        Write(new OperationJournal.JournalRecord
        {
            Type = "result",
            Sequence = sequence,
            RuleId = result.RuleId,
            Path = result.Path,
            RequestedAction = result.RequestedAction,
            Outcome = result.Outcome,
            Reason = result.Reason,
            Bytes = result.Bytes,
            ReclaimedBytes = result.ReclaimedBytes,
            QuarantineId = result.QuarantineId,
            Sha256 = result.Sha256,
        });

    public void RecordFinish(
        DateTimeOffset finishedAt, bool cancelled, long processedBytes, long estimatedReclaimedBytes, long? diskFreeAfter) =>
        Write(new OperationJournal.JournalRecord
        {
            Type = "finish",
            At = finishedAt,
            Cancelled = cancelled,
            ProcessedBytes = processedBytes,
            EstimatedReclaimedBytes = estimatedReclaimedBytes,
            DiskFreeAfter = diskFreeAfter,
        });

    private void Write(OperationJournal.JournalRecord record)
    {
        var line = JsonSerializer.Serialize(record, _options) + "\n";
        var bytes = _encoding.GetBytes(line);
        _stream.Write(bytes);
        _stream.Flush(flushToDisk: true);
    }

    public void Dispose() => _stream.Dispose();
}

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
public sealed class OperationJournal(string folder)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public OperationJournalWriter Begin(
        Guid operationId, Guid scanId, string planId, DateTimeOffset startedAt,
        int plannedFiles, IReadOnlyList<string> plannedRules, long? diskFreeBefore)
    {
        Directory.CreateDirectory(folder);
        var path = PathOf(operationId);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var writer = new OperationJournalWriter(stream, Options, Utf8);
        writer.WriteStart(operationId, scanId, planId, startedAt, plannedFiles, plannedRules, diskFreeBefore);
        return writer;
    }

    public JournalOperation? Load(Guid operationId)
    {
        var path = PathOf(operationId);
        return File.Exists(path) ? LoadFile(path) : null;
    }

    public IReadOnlyList<JournalOperation> LoadAll()
    {
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists)
        {
            return [];
        }

        var operations = new List<JournalOperation>();
        foreach (var file in directory.EnumerateFiles("*.jsonl"))
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            if (Guid.TryParseExact(stem, "N", out _) && LoadFile(file.FullName) is { } op)
            {
                operations.Add(op);
            }
        }

        return operations.OrderByDescending(o => o.StartedAt).ToList();
    }

    private string PathOf(Guid operationId) => Path.Combine(folder, operationId.ToString("N") + ".jsonl");

    private static JournalOperation? LoadFile(string path)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path, Utf8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        JournalRecord? start = null;
        JournalRecord? finish = null;
        var items = new Dictionary<int, JournalItem>();

        foreach (var raw in lines)
        {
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

        if (start is null || start.OperationId is not { } opId || start.ScanId is not { } scanId
            || start.PlanId is null || start.At is not { } startedAt)
        {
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

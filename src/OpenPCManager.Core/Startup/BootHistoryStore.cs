using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Startup;

internal sealed record BootHistoryEnvelope(
    int SchemaVersion,
    List<BootRecord> Records);

/// <summary>
/// Thread-safe, cross-process locked JSON store for anonymized boot duration records.
/// Stores strictly timestamp, duration, metric kind, boot kind, and source (never slow-app names, paths, or SIDs).
/// </summary>
public sealed class BootHistoryStore
{
    public const int SchemaVersion = 1;
    public const int MaxEntries = 60;
    public const long MaxFileBytes = 512 * 1024;
    private const string MutexName = @"Local\OpenPCManager.BootHistoryStore";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();

    public BootHistoryStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Boot history path cannot be empty.", nameof(filePath));
        }

        FilePath = filePath;
    }

    public string FilePath { get; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "boot-history.json");

    public IReadOnlyList<BootRecord> Load()
    {
        lock (_gate)
        {
            return LoadUnlocked();
        }
    }

    /// <summary>
    /// Merges fresh observations with persisted history under both in-process and cross-process locks,
    /// deduplicating within a 5s boot-start window and keeping the newest <see cref="MaxEntries"/> records.
    /// On any I/O error returns the merged list in memory without throwing.
    /// </summary>
    public IReadOnlyList<BootRecord> MergeAndSave(IReadOnlyList<BootRecord> fresh)
    {
        lock (_gate)
        {
            Mutex? mutex = null;
            var acquired = false;
            try
            {
                mutex = new Mutex(false, MutexName);
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(2));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    return MergeRecords(LoadUnlocked(), fresh);
                }

                var existing = LoadUnlocked();
                var merged = MergeRecords(existing, fresh);
                SaveUnlocked(merged);
                return merged;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or WaitHandleCannotBeOpenedException)
            {
                return MergeRecords(LoadUnlocked(), fresh);
            }
            finally
            {
                if (acquired && mutex is not null)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }

                mutex?.Dispose();
            }
        }
    }

    public static IReadOnlyList<BootRecord> MergeRecords(
        IReadOnlyList<BootRecord> existing,
        IReadOnlyList<BootRecord> fresh)
    {
        var combined = new List<BootRecord>();
        foreach (var candidate in existing.Concat(fresh))
        {
            if (!IsValidRecord(candidate))
            {
                continue;
            }

            var matchIndex = combined.FindIndex(r => IsSameBootObservation(r, candidate));
            if (matchIndex < 0)
            {
                combined.Add(candidate with { BootStartUtc = candidate.BootStartUtc.ToUniversalTime() });
            }
            else
            {
                var prior = combined[matchIndex];
                if (ShouldReplace(prior, candidate))
                {
                    combined[matchIndex] = candidate with { BootStartUtc = candidate.BootStartUtc.ToUniversalTime() };
                }
            }
        }

        return combined
            .OrderBy(r => r.BootStartUtc)
            .TakeLast(MaxEntries)
            .ToList();
    }

    private static bool IsSameBootObservation(BootRecord a, BootRecord b)
    {
        if (string.Equals(a.BootInstanceKey, b.BootInstanceKey, StringComparison.Ordinal))
        {
            return true;
        }

        if (a.MetricKind != b.MetricKind)
        {
            return false;
        }

        var diff = Math.Abs((a.BootStartUtc.ToUniversalTime() - b.BootStartUtc.ToUniversalTime()).TotalSeconds);
        return diff <= 5.0;
    }

    private static bool ShouldReplace(BootRecord existing, BootRecord candidate)
    {
        if (candidate.Source == BootTelemetrySource.DiagnosticsPerformance
            && existing.Source != BootTelemetrySource.DiagnosticsPerformance)
        {
            return true;
        }

        if (existing.Source == candidate.Source)
        {
            return (existing.MainPathMs is null && candidate.MainPathMs is not null)
                || (existing.Kind == BootKind.Unknown && candidate.Kind != BootKind.Unknown);
        }

        return false;
    }

    private static bool IsValidRecord(BootRecord? r) =>
        r is not null
        && !string.IsNullOrWhiteSpace(r.BootInstanceKey)
        && r.BootStartUtc != default
        && r.DurationMs is >= 100 and <= BootEventCorrelator.MaxDiagnosticsDurationMs
        && Enum.IsDefined(r.MetricKind)
        && Enum.IsDefined(r.Kind)
        && Enum.IsDefined(r.Source)
        && r.MetricKind != BootMetricKind.Unknown;

    private List<BootRecord> LoadUnlocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(dir) || IsReparsePoint(dir) || IsReparsePoint(FilePath) || !File.Exists(FilePath))
            {
                return [];
            }

            var bytes = ReadBoundedBytes(FilePath, MaxFileBytes);
            if (bytes is null || bytes.Length == 0)
            {
                return [];
            }

            var envelope = JsonSerializer.Deserialize<BootHistoryEnvelope>(bytes, JsonOptions);
            if (envelope is null || envelope.SchemaVersion != SchemaVersion || envelope.Records is null)
            {
                return [];
            }

            return envelope.Records
                .Where(IsValidRecord)
                .OrderBy(r => r.BootStartUtc)
                .TakeLast(MaxEntries)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void SaveUnlocked(IReadOnlyList<BootRecord> records)
    {
        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(dir)
                || (Directory.Exists(dir) && IsReparsePoint(dir))
                || (File.Exists(FilePath) && IsReparsePoint(FilePath)))
            {
                return;
            }

            Directory.CreateDirectory(dir);
            if (IsReparsePoint(dir))
            {
                return;
            }

            var envelope = new BootHistoryEnvelope(SchemaVersion, records.TakeLast(MaxEntries).ToList());
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonOptions));
            if (payload.Length > MaxFileBytes)
            {
                return;
            }

            tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(payload);
                fs.Flush(true);
            }

            if (IsReparsePoint(tmp))
            {
                return;
            }

            var verifyBytes = ReadBoundedBytes(tmp, MaxFileBytes);
            var verify = verifyBytes is null ? null : JsonSerializer.Deserialize<BootHistoryEnvelope>(verifyBytes, JsonOptions);
            if (verify is null || verify.SchemaVersion != SchemaVersion || verify.Records.Count != envelope.Records.Count)
            {
                return;
            }

            File.Move(tmp, FilePath, overwrite: true);
            tmp = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    private static byte[]? ReadBoundedBytes(string path, long maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length <= 0 || fs.Length > maxBytes)
        {
            return null;
        }

        var buffer = new byte[fs.Length];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = fs.Read(buffer, read, buffer.Length - read);
            if (n <= 0)
            {
                break;
            }

            read += n;
        }

        return read == buffer.Length ? buffer : buffer[..read];
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }
}

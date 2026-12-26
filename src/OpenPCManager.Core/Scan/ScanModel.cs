using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

/// <summary>Where one rule looks. The root starts with a known folder token and names at least one folder below it.</summary>
public sealed record ScanRule(
    string Id, Risk Risk, bool NeedsNetwork, string Root, string Pattern = "*", int MinAgeDays = 0, bool Recurse = true);

/// <summary>The file itself, whatever it is called: two hard links have the same identity.</summary>
public readonly record struct FileIdentity(ulong Volume, ulong IdHigh, ulong IdLow);

public sealed record FileFacts(FileIdentity Identity, long Bytes, DateTime ModifiedUtc, int Links);

public enum EntryKind { File, Directory, ReparsePoint, CloudOnly }

public sealed record DirectoryEntry(string Name, EntryKind Kind, DateTime ModifiedUtc);

public enum RootState { Directory, Missing, ReparsePoint, AccessDenied, Unreadable }

/// <summary>Reading only: the scanner has no way to change a file.</summary>
public interface IFileReader
{
    /// <summary>Looks at the folder and every folder above it without following links.</summary>
    RootState Probe(string directory);

    IReadOnlyList<DirectoryEntry> List(string directory);

    /// <exception cref="LinkedPathException">The path now leads through a link, so it is some other file.</exception>
    FileFacts Identify(string file);
}

/// <summary>A link appeared on the way to a file, for example because a folder was swapped during the scan.</summary>
public sealed class LinkedPathException(string path) : IOException("The path leads through a link.")
{
    public string Path { get; } = path;
}

/// <summary>Links and cloud-only files are left alone by design. The other reasons make a scan incomplete.</summary>
public enum SkipReason { Link, CloudOnly, AccessDenied, Vanished, Unreadable }

public sealed record Skipped(string Path, SkipReason Reason);

/// <param name="Counted">False for a further name of a file that is already in the totals.</param>
/// <param name="FreesSpace">True on one name when every name of the file is in the same candidate.</param>
public sealed record ScannedFile(string Path, FileFacts Facts, bool Counted, bool FreesSpace);

public sealed record ScanCandidate(ScanRule Rule, string Root, IReadOnlyList<ScannedFile> Files)
{
    /// <summary>The id pcctl and the app use for one rule's findings in one scan.</summary>
    public static string PublicId(Guid scanId, string ruleId) =>
        "c-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{scanId:N}|{ruleId}")))[..10];

    // Worked out on demand, so that reading an edited file does not fail before it can be checked.
    public long Bytes => Files.Where(f => f.Counted).Sum(f => f.Facts.Bytes);

    /// <summary>What deleting this candidate alone would give back.</summary>
    public long ReclaimableBytes => Files.Where(f => f.FreesSpace).Sum(f => f.Facts.Bytes);

    /// <summary>
    /// What deleting exactly these candidates would give back. A file with several names frees its
    /// space only when all of them go, and they may sit in different candidates.
    /// </summary>
    public static long Reclaimable(IEnumerable<ScanCandidate> chosen) => chosen
        .SelectMany(c => c.Files)
        .GroupBy(f => f.Facts.Identity)
        // A link count of 0 means the file system did not say, so nothing is promised.
        .Where(names => names.Max(f => f.Facts.Links) is var links && links > 0 && names.Count() >= links)
        .Sum(names => names.First().Facts.Bytes);
}

public enum ScanStatus { Complete, Partial, Cancelled }

/// <summary>What one scan saw. It never changes; a new scan makes a new snapshot.</summary>
public sealed record ScanSnapshot(
    Guid ScanId, DateTimeOffset StartedAt, string User, string RulesVersion, ScanStatus Status,
    IReadOnlyList<ScanCandidate> Candidates, IReadOnlyList<Skipped> Skipped)
{
    public long Bytes => Candidates.Sum(c => c.Bytes);
    public long ReclaimableBytes => ScanCandidate.Reclaimable(Candidates);

    /// <summary>Set when the app could not store this scan, so pcctl cannot look at it.</summary>
    [JsonIgnore]
    public bool Unsaved { get; init; }

    /// <summary>Changes when anything a plan could rely on changes.</summary>
    public string ContentHash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string line) => hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));

        Add($"{ScanId:N}|{User}|{RulesVersion}|{Status}");
        foreach (var candidate in Candidates)
        {
            foreach (var file in candidate.Files)
            {
                var (volume, high, low) = (file.Facts.Identity.Volume, file.Facts.Identity.IdHigh, file.Facts.Identity.IdLow);
                Add($"{candidate.Rule.Id}|{candidate.Rule.Risk}|{candidate.Rule.NeedsNetwork}|{file.Path}|{volume:x}:{high:x}:{low:x}|{file.Facts.Bytes}|{file.Facts.ModifiedUtc.Ticks}|{file.Facts.Links}");
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

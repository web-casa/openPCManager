using System.Security.Cryptography;
using System.Text;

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

    FileFacts Identify(string file);
}

/// <summary>Links and cloud-only files are left alone by design. The other reasons make a scan incomplete.</summary>
public enum SkipReason { Link, CloudOnly, AccessDenied, Vanished, Unreadable }

public sealed record Skipped(string Path, SkipReason Reason);

/// <param name="Counted">False for a further name of a file that is already in the totals.</param>
/// <param name="FreesSpace">True on the counted name when every name of the file was found by the scan.</param>
public sealed record ScannedFile(string Path, FileFacts Facts, bool Counted, bool FreesSpace);

public sealed record ScanCandidate(ScanRule Rule, string Root, IReadOnlyList<ScannedFile> Files)
{
    public long Bytes { get; } = Files.Where(f => f.Counted).Sum(f => f.Facts.Bytes);

    /// <summary>What deleting these files would give back.</summary>
    public long ReclaimableBytes { get; } = Files.Where(f => f.FreesSpace).Sum(f => f.Facts.Bytes);
}

public enum ScanStatus { Complete, Partial, Cancelled }

/// <summary>What one scan saw. It never changes; a new scan makes a new snapshot.</summary>
public sealed record ScanSnapshot(
    Guid ScanId, DateTimeOffset StartedAt, string User, string RulesVersion, ScanStatus Status,
    IReadOnlyList<ScanCandidate> Candidates, IReadOnlyList<Skipped> Skipped)
{
    public long Bytes => Candidates.Sum(c => c.Bytes);
    public long ReclaimableBytes => Candidates.Sum(c => c.ReclaimableBytes);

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
                Add($"{candidate.Rule.Id}|{file.Path}|{volume:x}:{high:x}:{low:x}|{file.Facts.Bytes}|{file.Facts.ModifiedUtc.Ticks}");
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

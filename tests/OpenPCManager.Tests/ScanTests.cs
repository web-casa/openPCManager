using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>Every test builds its own folder under the temp directory; no real user folder is read.</summary>
public sealed class ScanTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-scan-");
    private readonly List<string> _junctions = [];

    private string Home => Path.Combine(_root.FullName, "home");

    public void Dispose()
    {
        // Remove the links themselves first, so deleting the tree cannot reach their targets.
        foreach (var junction in _junctions)
        {
            Directory.Delete(junction);
        }

        _root.Delete(recursive: true);
    }

    private string Write(string relative, int bytes = 10, int ageDays = 3)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    private static void Mklink(string kind, string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "/c", "mklink", kind, link, target })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private ScanSnapshot Scan(IFileReader? reader, CancellationToken cancel, params ScanRule[] rules) =>
        new Scanner(reader ?? new FileReader(), token => token == "%Home%" ? Home : null, TimeProvider.System)
            .Scan(rules, "tester", "test", cancel);

    private ScanSnapshot Scan(params ScanRule[] rules) => Scan(null, TestContext.Current.CancellationToken, rules);

    private static ScanRule Rule(string folder = @"%Home%\cache", string id = "cache", string pattern = "*", int age = 0) =>
        new(id, Risk.Low, false, folder, pattern, age);

    private string[] Listing()
    {
        var entries = new List<string>();
        var pending = new Stack<string>();
        pending.Push(_root.FullName);
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    var info = new DirectoryInfo(path);
                    entries.Add($"{path}|{info.Attributes}|{info.LastWriteTimeUtc:O}|{info.LinkTarget ?? ""}");
                    if (!attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Push(path);
                    }
                }
                else
                {
                    var info = new FileInfo(path);
                    entries.Add($"{path}|{info.Length}|{info.Attributes}|{info.LastWriteTimeUtc:O}|{info.LinkTarget ?? ""}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}");
                }
            }
        }

        return [.. entries.Order()];
    }

    [Fact]
    public void A_scan_lists_files_and_changes_nothing()
    {
        Write(@"home\cache\a.bin", 100);
        Write(@"home\cache\deep\er\b.bin", 23);
        Write(@"elsewhere\private.bin", 999);
        var junction = Path.Combine(Home, "cache", "way-out");
        Mklink("/J", junction, Path.Combine(_root.FullName, "elsewhere"));
        _junctions.Add(junction);
        var before = Listing();

        var snapshot = Scan(Rule());

        Assert.Equal(ScanStatus.Complete, snapshot.Status);
        Assert.Equal(123, snapshot.Bytes);
        Assert.Equal(123, snapshot.ReclaimableBytes);
        Assert.Equal(2, Assert.Single(snapshot.Candidates).Files.Count);
        Assert.Equal(before, Listing());
    }

    [Fact]
    public void Pattern_and_age_narrow_what_a_rule_takes()
    {
        Write(@"home\cache\old.dmp", 1, ageDays: 5);
        Write(@"home\cache\new.dmp", 2, ageDays: 0);
        Write(@"home\cache\old.txt", 4, ageDays: 5);

        var snapshot = Scan(Rule(pattern: "*.dmp", age: 1));

        Assert.Equal(1, snapshot.Bytes);
    }

    [Fact]
    public void A_junction_is_not_followed()
    {
        Write(@"home\cache\mine.bin", 5);
        Write(@"elsewhere\private.bin", 999);
        var junction = Path.Combine(Home, "cache", "way-out");
        Mklink("/J", junction, Path.Combine(_root.FullName, "elsewhere"));
        _junctions.Add(junction);

        var snapshot = Scan(Rule());

        Assert.Equal(5, snapshot.Bytes);
        Assert.Equal(new Skipped(junction, SkipReason.Link), Assert.Single(snapshot.Skipped));
        Assert.Equal(ScanStatus.Complete, snapshot.Status);
    }

    [Fact]
    public void A_root_reached_through_a_junction_is_not_scanned()
    {
        Write(@"elsewhere\cache\private.bin", 999);
        Directory.CreateDirectory(Home);
        var junction = Path.Combine(Home, "linked");
        Mklink("/J", junction, Path.Combine(_root.FullName, "elsewhere"));
        _junctions.Add(junction);

        var snapshot = Scan(Rule(@"%Home%\linked\cache"));

        Assert.Empty(snapshot.Candidates);
        Assert.Equal(SkipReason.Link, Assert.Single(snapshot.Skipped).Reason);
    }

    [Fact]
    public void Two_names_of_one_file_count_once()
    {
        var first = Write(@"home\cache\one.bin", 50);
        Mklink("/H", Path.Combine(Home, "cache", "two.bin"), first);

        var snapshot = Scan(Rule());

        Assert.Equal(50, snapshot.Bytes);
        Assert.Equal(50, snapshot.ReclaimableBytes);
        Assert.Equal(2, Assert.Single(snapshot.Candidates).Files.Count);
    }

    [Fact]
    public void A_file_also_linked_from_outside_frees_nothing()
    {
        var inside = Write(@"home\cache\shared.bin", 50);
        Mklink("/H", Path.Combine(_root.FullName, "keeper.bin"), inside);

        var snapshot = Scan(Rule());

        Assert.Equal(50, snapshot.Bytes);
        Assert.Equal(0, snapshot.ReclaimableBytes);
    }

    [Fact]
    public void A_file_linked_across_candidates_frees_space_only_when_both_go()
    {
        var first = Write(@"home\cache\shared.bin", 50);
        Directory.CreateDirectory(Path.Combine(Home, "other"));
        Mklink("/H", Path.Combine(Home, "other", "shared.bin"), first);

        var snapshot = Scan(Rule(), Rule(@"%Home%\other", "other"));

        Assert.Equal(50, snapshot.Bytes);
        Assert.Equal(50, snapshot.ReclaimableBytes);
        Assert.All(snapshot.Candidates, c => Assert.Equal(0, c.ReclaimableBytes));
        Assert.Equal(0, ScanCandidate.Reclaimable([snapshot.Candidates[0]]));
        Assert.Equal(50, ScanCandidate.Reclaimable(snapshot.Candidates));
    }

    [Fact]
    public void A_folder_swapped_for_a_junction_during_the_scan_leads_nowhere()
    {
        Write(@"home\cache\sub\a.bin", 5);
        Write(@"elsewhere\a.bin", 999);
        var sub = Path.Combine(Home, "cache", "sub");
        var reader = new SwappingReader(sub, () =>
        {
            Directory.Move(sub, Path.Combine(_root.FullName, "moved"));
            Mklink("/J", sub, Path.Combine(_root.FullName, "elsewhere"));
            _junctions.Add(sub);
        });

        var snapshot = Scan(reader, TestContext.Current.CancellationToken, Rule());

        Assert.Empty(snapshot.Candidates);
        Assert.Equal(SkipReason.Link, Assert.Single(snapshot.Skipped).Reason);
    }

    // Win32 drops a trailing dot unless told not to, which would open the neighbouring file.
    [Fact]
    public void A_name_ending_in_a_dot_is_read_as_itself()
    {
        Write(@"home\cache\note", 3);
        var dotted = @"\\?\" + Path.Combine(Home, "cache", "note") + ".";
        File.WriteAllBytes(dotted, new byte[40]);
        File.SetLastWriteTimeUtc(dotted, DateTime.UtcNow.AddDays(-3));
        try
        {
            var files = Assert.Single(Scan(Rule()).Candidates).Files;

            Assert.Equal([3L, 40L], files.Select(f => f.Facts.Bytes).Order());
            Assert.Equal(2, files.Select(f => f.Facts.Identity).Distinct().Count());
        }
        finally
        {
            File.Delete(dotted);
        }
    }

    [Fact]
    public void Overlapping_rules_list_a_file_once()
    {
        Write(@"home\cache\inner\a.bin", 7);

        var snapshot = Scan(Rule(), Rule(@"%Home%\cache\inner", "inner"));

        Assert.Equal(7, snapshot.Bytes);
        Assert.Equal("cache", Assert.Single(snapshot.Candidates).Rule.Id);
    }

    [Fact]
    public void A_folder_that_may_not_be_read_makes_the_scan_partial()
    {
        Write(@"home\cache\a.bin", 3);
        Write(@"home\cache\locked\b.bin", 9);
        var locked = new DirectoryInfo(Path.Combine(Home, "cache", "locked"));
        var deny = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = locked.GetAccessControl();
        security.AddAccessRule(deny);
        locked.SetAccessControl(security);
        try
        {
            var snapshot = Scan(Rule());

            Assert.Equal(ScanStatus.Partial, snapshot.Status);
            Assert.Equal(3, snapshot.Bytes);
            Assert.Equal(SkipReason.AccessDenied, Assert.Single(snapshot.Skipped).Reason);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            locked.SetAccessControl(security);
        }
    }

    [Fact]
    public void A_missing_folder_is_simply_empty()
    {
        var snapshot = Scan(Rule());

        Assert.Equal(ScanStatus.Complete, snapshot.Status);
        Assert.Empty(snapshot.Candidates);
        Assert.Empty(snapshot.Skipped);
    }

    [Fact]
    public void A_cancelled_scan_says_so()
    {
        Write(@"home\cache\a.bin");

        var snapshot = Scan(null, new CancellationToken(canceled: true), Rule());

        Assert.Equal(ScanStatus.Cancelled, snapshot.Status);
    }

    [Fact]
    public void Vanished_and_cloud_only_files_are_reported_and_never_opened()
    {
        var reader = new FakeReader(
            new DirectoryEntry("cloud.docx", EntryKind.CloudOnly, DateTime.UtcNow),
            new DirectoryEntry("gone.tmp", EntryKind.File, DateTime.UtcNow));

        var snapshot = Scan(reader, TestContext.Current.CancellationToken, Rule());

        Assert.Equal(ScanStatus.Partial, snapshot.Status);
        Assert.Equal([SkipReason.CloudOnly, SkipReason.Vanished], snapshot.Skipped.Select(s => s.Reason).Order());
        Assert.Equal(["gone.tmp"], reader.Opened);
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData("%Home%")]
    [InlineData(@"%Home%\")]
    [InlineData(@"%Home%\..\other")]
    [InlineData(@"%Home%\a\..")]
    [InlineData(@"%Home%\*")]
    [InlineData(@"%Unknown%\cache")]
    public void A_rule_may_only_name_a_folder_inside_a_known_one(string root)
    {
        var scanner = new Scanner(new FileReader(), token => token == "%Home%" ? Home : null, TimeProvider.System);

        Assert.Null(scanner.Expand(root));
    }

    [Fact]
    public void Every_shipped_rule_has_a_valid_root_and_its_own_id()
    {
        var scanner = new Scanner(new FileReader(), FileReader.KnownFolder, TimeProvider.System);

        Assert.All(ScanRules.Default, r => Assert.NotNull(scanner.Expand(r.Root)));
        Assert.Equal(ScanRules.Default.Count, ScanRules.Default.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void The_hash_follows_the_content()
    {
        var file = Write(@"home\cache\a.bin", 10);
        var first = Scan(Rule());
        File.AppendAllText(file, "x");

        var second = first with { Candidates = Scan(Rule()).Candidates };

        Assert.NotEqual(first.ContentHash(), second.ContentHash());
    }

    [Fact]
    public void A_folder_ending_in_a_dot_does_not_open_a_neighbouring_junction()
    {
        Write(@"elsewhere\private.bin", 999);
        var cache = Directory.CreateDirectory(Path.Combine(Home, "cache")).FullName;
        var junction = Path.Combine(cache, "sub");
        Mklink("/J", junction, Path.Combine(_root.FullName, "elsewhere"));
        _junctions.Add(junction);
        var dottedDir = @"\\?\" + junction + ".";
        var dottedFile = dottedDir + @"\a.bin";
        Directory.CreateDirectory(dottedDir);
        try
        {
            File.WriteAllBytes(dottedFile, new byte[5]);
            File.SetLastWriteTimeUtc(dottedFile, DateTime.UtcNow.AddDays(-3));

            var snapshot = Scan(Rule());

            Assert.Equal(ScanStatus.Complete, snapshot.Status);
            Assert.Equal(5, snapshot.Bytes);
            var file = Assert.Single(Assert.Single(snapshot.Candidates).Files);
            Assert.EndsWith(@"sub.\a.bin", file.Path, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(new Skipped(junction, SkipReason.Link), Assert.Single(snapshot.Skipped));
        }
        finally
        {
            if (File.Exists(dottedFile))
            {
                File.Delete(dottedFile);
            }

            if (Directory.Exists(dottedDir))
            {
                Directory.Delete(dottedDir);
            }
        }
    }

    [Fact]
    public void A_file_rewritten_after_listing_is_not_kept_when_too_new()
    {
        var reader = new StaleEntryReader(
            new DirectoryEntry("rewritten.tmp", EntryKind.File, DateTime.UtcNow.AddDays(-5)),
            new FileFacts(new FileIdentity(1, 0, 1), 10, DateTime.UtcNow, 1));

        var snapshot = Scan(reader, TestContext.Current.CancellationToken, Rule(age: 1));

        Assert.Equal(ScanStatus.Complete, snapshot.Status);
        Assert.Empty(snapshot.Candidates);
    }

    /// <summary>The real reader, except that something happens right after one folder has been listed.</summary>
    private sealed class SwappingReader(string folder, Action swap) : IFileReader
    {
        private readonly FileReader _real = new();

        public RootState Probe(string directory) => _real.Probe(directory);

        public IReadOnlyList<DirectoryEntry> List(string directory)
        {
            var entries = _real.List(directory);
            if (directory == folder)
            {
                swap();
            }

            return entries;
        }

        public FileFacts Identify(string file) => _real.Identify(file);
    }

    private sealed class StaleEntryReader(DirectoryEntry entry, FileFacts facts) : IFileReader
    {
        public RootState Probe(string directory) => RootState.Directory;

        public IReadOnlyList<DirectoryEntry> List(string directory) => [entry];

        public FileFacts Identify(string file) => facts;
    }

    private sealed class FakeReader(params DirectoryEntry[] entries) : IFileReader
    {
        public List<string> Opened { get; } = [];

        public RootState Probe(string directory) => RootState.Directory;

        public IReadOnlyList<DirectoryEntry> List(string directory) => entries;

        public FileFacts Identify(string file)
        {
            Opened.Add(Path.GetFileName(file));
            throw new FileNotFoundException("gone", file);
        }
    }
}

using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 3 deletion, journal, quarantine and recovery tests. Everything runs inside throwaway
/// directories under the temp folder; no real user directory is ever touched.
/// </summary>
public sealed class CleanTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-clean-");
    private readonly List<string> _junctions = [];
    private readonly List<Action> _cleanup = [];

    private string Home => Path.Combine(_root.FullName, "local");

    public void Dispose()
    {
        foreach (var restore in _cleanup)
        {
            restore();
        }

        foreach (var junction in _junctions)
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }

        _root.Delete(recursive: true);
    }

    private string Folder(string token) => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Home,
        _ => Path.Combine(_root.FullName, "other"),
    };

    private string Write(string relative, byte[] content, int ageDays = 3)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    private string WriteSize(string relative, int bytes, int ageDays = 3, byte fill = 0x5A)
    {
        var data = new byte[bytes];
        Array.Fill(data, fill);
        return Write(relative, data, ageDays);
    }

    private static string Sha256Of(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Independent directory snapshot without following links.</summary>
    private sealed record StateEntry(
        string Path, bool IsDirectory, FileIdentity Identity, long Bytes, string Sha256,
        DateTime ModifiedUtc, FileAttributes Attributes, string LinkTarget);

    private static Dictionary<string, StateEntry> Capture(string root)
    {
        var reader = new FileReader();
        var map = new Dictionary<string, StateEntry>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.TryPop(out var dir))
        {
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                var attrs = File.GetAttributes(entryPath);
                if (attrs.HasFlag(FileAttributes.Directory))
                {
                    var info = new DirectoryInfo(entryPath);
                    map[entryPath] = new(entryPath, true, default, 0, "", info.LastWriteTimeUtc, attrs, info.LinkTarget ?? "");
                    if (!attrs.HasFlag(FileAttributes.ReparsePoint))
                    {
                        stack.Push(entryPath);
                    }
                }
                else
                {
                    var info = new FileInfo(entryPath);
                    var facts = reader.Identify(entryPath);
                    map[entryPath] = new(entryPath, false, facts.Identity, info.Length, Sha256Of(entryPath), info.LastWriteTimeUtc, attrs, info.LinkTarget ?? "");
                }
            }
        }

        return map;
    }

    private static void AssertOnlyRemoved(
        Dictionary<string, StateEntry> before, Dictionary<string, StateEntry> after,
        IEnumerable<string> removedPaths, params string[] ignorePrefixes)
    {
        static bool Ignored(string path, string[] prefixes) =>
            prefixes.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        var removed = removedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var affectedParents = removed
            .Select(Path.GetDirectoryName)
            .Where(p => !string.IsNullOrEmpty(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase!);
        var expected = before
            .Where(kv => !removed.Contains(kv.Key) && !Ignored(kv.Key, ignorePrefixes))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        var actual = after
            .Where(kv => !Ignored(kv.Key, ignorePrefixes))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (path, entry) in expected)
        {
            // Removing a file updates its direct parent directory's ModifiedUtc on NTFS.
            if (entry.IsDirectory && affectedParents.Contains(path))
            {
                Assert.Equal(entry with { ModifiedUtc = default }, actual[path] with { ModifiedUtc = default });
            }
            else
            {
                Assert.Equal(entry, actual[path]);
            }
        }
    }

    private (CleanupEngine Engine, OperationJournal Journal, QuarantineStore Quarantine, CleanScope Scope, string JournalDir, string QuarantineDir) BuildEnv(
        IFileCleaner? cleaner = null, TimeProvider? clock = null)
    {
        var time = clock ?? TimeProvider.System;
        var scope = FileCleaner.CreateScope(_root.FullName);
        var journalDir = Path.Combine(_root.FullName, "_journal");
        var quarantineDir = Path.Combine(_root.FullName, "_quarantine");
        var restorer = new FileCleaner();
        var journal = restorer.CreateOperationJournal(journalDir, scope);
        var quarantine = restorer.CreateQuarantineStore(quarantineDir, time, scope);
        var engine = new CleanupEngine(cleaner ?? restorer, Folder, journal, quarantine, scope, time);
        return (engine, journal, quarantine, scope, journalDir, quarantineDir);
    }

    private ApprovedExecution Approve(ScanSnapshot snapshot, params string[] ruleIds)
    {
        var plan = ScanPlans.Plan(snapshot, ruleIds.ToHashSet());
        var gate = new ApprovalGate();
        Assert.True(gate.Propose(plan, snapshot));
        return gate.Approve(plan, snapshot)!;
    }

    private ScanSnapshot Scan(params ScanRule[] rules) =>
        new Scanner(new FileReader(), Folder, TimeProvider.System)
            .Scan(rules, "tester", ScanRules.Version, TestContext.Current.CancellationToken);

    [Fact]
    public void Deletes_only_planned_files_and_leaves_everything_else_untouched()
    {
        var target1 = WriteSize(@"local\Temp\a.tmp", 1024, fill: 0x11);
        var target2 = WriteSize(@"local\Temp\sub\b.tmp", 2048, fill: 0x22);
        var keep = WriteSize(@"local\Keep\work.docx", 512, fill: 0x33);
        var otherRuleFile = WriteSize(@"local\Other\cache.bin", 768, fill: 0x44);

        var tempRule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp", MinAgeDays: 1);
        var otherRule = new ScanRule("other.cache", Risk.Low, false, @"%LocalAppData%\Other");
        var snapshot = Scan(tempRule, otherRule);

        var (engine, journal, _, _, journalDir, quarantineDir) = BuildEnv();
        var before = Capture(_root.FullName);

        var summary = engine.Execute(Approve(snapshot, tempRule.Id), [tempRule, otherRule], TestContext.Current.CancellationToken);
        var after = Capture(_root.FullName);

        Assert.False(summary.Cancelled);
        Assert.Equal(3072, summary.ProcessedBytes);
        Assert.Equal(3072, summary.EstimatedReclaimedBytes);
        Assert.All(summary.Files, f => Assert.Equal(CleanOutcome.Deleted, f.Outcome));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(otherRuleFile));
        Assert.True(Directory.Exists(Path.Combine(Home, "Temp", "sub"))); // alpha 1 deletes files only, not directories.
        AssertOnlyRemoved(before, after, [target1, target2], journalDir, quarantineDir);

        var logged = journal.Load(summary.OperationId)!;
        Assert.Equal(JournalStatus.Completed, logged.Status);
        Assert.Equal(2, logged.Items.Count);
        Assert.Equal(0, logged.NotStartedFiles);
    }

    [Fact]
    public void Swapping_a_folder_for_a_junction_after_scan_skips_and_leaves_outside_untouched()
    {
        var inside = WriteSize(@"local\Temp\sub\a.tmp", 128, fill: 0x11);
        var outside = WriteSize(@"elsewhere\a.tmp", 999, fill: 0x99);
        var sub = Path.Combine(Home, "Temp", "sub");
        var outsideHash = Sha256Of(outside);

        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);

        Directory.Move(sub, Path.Combine(_root.FullName, "moved"));
        Mklink("/J", sub, Path.Combine(_root.FullName, "elsewhere"));
        _junctions.Add(sub);

        var (engine, _, _, _, _, _) = BuildEnv();
        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var item = Assert.Single(summary.Files);
        Assert.Equal(CleanOutcome.Skipped, item.Outcome);
        Assert.Equal(CleanReason.Link, item.Reason);
        Assert.True(File.Exists(outside));
        Assert.Equal(outsideHash, Sha256Of(outside));
        Assert.NotNull(inside);
    }

    [Fact]
    public void Modified_in_use_readonly_and_access_denied_files_are_reported_separately_and_kept()
    {
        var modified = WriteSize(@"local\Temp\modified.tmp", 100, fill: 0x10);
        var inUse = WriteSize(@"local\Temp\inuse.tmp", 100, fill: 0x20);
        var readOnly = WriteSize(@"local\Temp\readonly.tmp", 100, fill: 0x30);
        var denied = WriteSize(@"local\Temp\denied_dir\denied.tmp", 100, fill: 0x40);

        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);

        File.AppendAllText(modified, "changed!");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        _cleanup.Add(() => File.SetAttributes(readOnly, FileAttributes.Normal));

        // On NTFS, deleting a file is allowed if the parent directory grants FILE_DELETE_CHILD,
        // so deny Delete on the file and DeleteSubdirectoriesAndFiles on its parent directory.
        var parentDir = new DirectoryInfo(Path.GetDirectoryName(denied)!);
        var parentDeny = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        var parentSecurity = parentDir.GetAccessControl();
        parentSecurity.AddAccessRule(parentDeny);
        parentDir.SetAccessControl(parentSecurity);
        _cleanup.Add(() =>
        {
            parentSecurity.RemoveAccessRule(parentDeny);
            parentDir.SetAccessControl(parentSecurity);
        });

        var info = new FileInfo(denied);
        var denyRule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.Delete, AccessControlType.Deny);
        var security = info.GetAccessControl();
        security.AddAccessRule(denyRule);
        info.SetAccessControl(security);
        _cleanup.Add(() =>
        {
            if (File.Exists(denied))
            {
                security.RemoveAccessRule(denyRule);
                info.SetAccessControl(security);
            }
        });

        using var lockHandle = new FileStream(inUse, FileMode.Open, FileAccess.Read, FileShare.Read);

        var (engine, _, _, _, _, _) = BuildEnv();
        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        CleanReason ReasonOf(string path) => summary.Files.Single(f => f.Path == path).Reason;
        Assert.Equal(CleanReason.Changed, ReasonOf(modified));
        Assert.Equal(CleanReason.InUse, ReasonOf(inUse));
        Assert.Equal(CleanReason.ReadOnly, ReasonOf(readOnly));
        Assert.Equal(CleanReason.AccessDenied, ReasonOf(denied));
        Assert.All(summary.Files, f => Assert.Equal(CleanOutcome.Skipped, f.Outcome));
        Assert.All([modified, inUse, readOnly, denied], p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void Hard_links_report_actual_reclaimed_bytes_truthfully()
    {
        var innerA = WriteSize(@"local\Temp\inner-a.tmp", 500, fill: 0x11);
        var innerB = Path.Combine(Home, "Temp", "inner-b.tmp");
        Mklink("/H", innerB, innerA);

        var shared = WriteSize(@"local\Temp\shared.tmp", 700, fill: 0x22);
        var keeper = Path.Combine(_root.FullName, "keeper.tmp");
        Mklink("/H", keeper, shared);
        var keeperHash = Sha256Of(keeper);

        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);
        var (engine, _, _, _, _, _) = BuildEnv();

        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        Assert.All(summary.Files, f => Assert.Equal(CleanOutcome.Deleted, f.Outcome));
        Assert.Equal(500, summary.EstimatedReclaimedBytes);
        Assert.True(File.Exists(keeper));
        Assert.Equal(keeperHash, Sha256Of(keeper));
    }

    [Fact]
    public void Cancellation_stops_cleanly_and_reports_already_deleted_files()
    {
        var first = WriteSize(@"local\Temp\a.tmp", 100, fill: 0x11);
        var second = WriteSize(@"local\Temp\b.tmp", 200, fill: 0x22);
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);

        using var cts = new CancellationTokenSource();
        var cleaner = new CancellingCleaner(new FileCleaner(), cts);
        var (engine, journal, _, _, _, _) = BuildEnv(cleaner);

        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], cts.Token);

        Assert.True(summary.Cancelled);
        var done = Assert.Single(summary.Files);
        Assert.Equal(CleanOutcome.Deleted, done.Outcome);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));

        var logged = journal.Load(summary.OperationId)!;
        Assert.Equal(JournalStatus.Cancelled, logged.Status);
        Assert.Equal(1, logged.NotStartedFiles);
    }

    [Fact]
    public void Scope_wall_refuses_paths_outside_constructed_root_and_real_user_roots()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        Assert.Throws<ArgumentNullException>(() => CleanScope.OnlyUnder(_root.FullName, null!));
        Assert.Throws<ArgumentNullException>(() => new QuarantineStore(Path.Combine(_root.FullName, "q-null"), TimeProvider.System, new FileCleaner(), null!));

        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(userProfile));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(localAppData));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(windows));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(@"C:\"));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.GetTempPath()));

        // Ancestors of real user/OS roots (e.g. C:\Users, %UserProfile%\AppData) must also be refused.
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.GetDirectoryName(userProfile)!));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.GetDirectoryName(localAppData)!));

        // Subdirectories under real OS/user roots must also be refused.
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(localAppData, "CrashDumps")));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(appData, "Code")));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(userProfile, "Sub")));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(documents, "Sub")));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(windows, "Temp")));
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(Path.Combine(programFiles, "Sub")));

        // A junction inside %TEMP% pointing to real %LocalAppData% must be refused.
        var junctionToLocal = Path.Combine(_root.FullName, "linked-local");
        Mklink("/J", junctionToLocal, localAppData);
        _junctions.Add(junctionToLocal);
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateScope(junctionToLocal));

        WriteSize(@"local\Temp\inside.tmp", 100);
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);

        var otherTemp = Directory.CreateTempSubdirectory("openpcmanager-other-scope-");
        try
        {
            var otherScope = FileCleaner.CreateScope(otherTemp.FullName);
            var journal = new OperationJournal(Path.Combine(otherTemp.FullName, "journal"));
            var cleaner = new FileCleaner();
            var quarantine = cleaner.CreateQuarantineStore(Path.Combine(otherTemp.FullName, "quarantine"), TimeProvider.System, otherScope);
            var engine = new CleanupEngine(cleaner, Folder, journal, quarantine, otherScope, TimeProvider.System);

            var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);
            var item = Assert.Single(summary.Files);
            Assert.Equal(CleanOutcome.Skipped, item.Outcome);
            Assert.Equal(CleanReason.ScopeBlocked, item.Reason);
            Assert.True(File.Exists(snapshot.Candidates[0].Files[0].Path));
        }
        finally
        {
            otherTemp.Delete(recursive: true);
        }
    }

    [Fact]
    public void Crashdumps_quarantine_and_restore_with_identical_hash()
    {
        var dump = Write(@"local\CrashDumps\app.dmp", Encoding.UTF8.GetBytes("crash-dump-content-12345"));
        var originalHash = Sha256Of(dump);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        var (engine, _, quarantine, _, _, _) = BuildEnv();
        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var item = Assert.Single(summary.Files);
        Assert.Equal(CleanOutcome.Quarantined, item.Outcome);
        Assert.Equal(0, summary.EstimatedReclaimedBytes);
        Assert.Equal(item.Bytes, summary.ProcessedBytes);
        Assert.False(File.Exists(dump));
        Assert.Equal(item.Bytes, quarantine.TotalBytes());

        var entry = Assert.Single(quarantine.List());
        var restored = quarantine.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.True(File.Exists(dump));
        Assert.Equal(originalHash, Sha256Of(dump));
        Assert.Equal(0, quarantine.TotalBytes());
    }

    [Fact]
    public void Restore_never_overwrites_an_existing_file()
    {
        var dump = Write(@"local\CrashDumps\app.dmp", Encoding.UTF8.GetBytes("old-dump"));
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        var (engine, _, quarantine, _, _, _) = BuildEnv();
        engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);
        var entry = Assert.Single(quarantine.List());

        File.WriteAllText(dump, "new-user-file");
        var newHash = Sha256Of(dump);

        var result = quarantine.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.TargetExists, result.Status);
        Assert.Equal(newHash, Sha256Of(dump));
        Assert.Single(quarantine.List());
    }

    [Fact]
    public void Quarantine_failure_and_insufficient_space_never_delete_the_original()
    {
        var dump = WriteSize(@"local\CrashDumps\big.dmp", 2048, fill: 0x77);
        var originalHash = Sha256Of(dump);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        // Insufficient space.
        var (lowSpaceEngine, _, q1, _, _, _) = BuildEnv(new LowSpaceCleaner(new FileCleaner(), 100));
        var s1 = lowSpaceEngine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);
        Assert.Equal(CleanOutcome.Failed, Assert.Single(s1.Files).Outcome);
        Assert.Equal(CleanReason.InsufficientSpace, Assert.Single(s1.Files).Reason);
        Assert.True(File.Exists(dump));
        Assert.Equal(originalHash, Sha256Of(dump));
        Assert.Empty(q1.List());

        // Metadata commit failure.
        var (failMetaEngine, _, q2, _, _, _) = BuildEnv(new FailingMetadataCleaner(new FileCleaner()));
        var s2 = failMetaEngine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);
        Assert.Equal(CleanOutcome.Failed, Assert.Single(s2.Files).Outcome);
        Assert.Equal(CleanReason.QuarantineFailed, Assert.Single(s2.Files).Reason);
        Assert.True(File.Exists(dump));
        Assert.Equal(originalHash, Sha256Of(dump));
        Assert.Empty(q2.List());
    }

    [Fact]
    public void Quarantine_expiry_purge_updates_occupied_bytes()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var dump1 = WriteSize(@"local\CrashDumps\old.dmp", 300, fill: 0x11);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot1 = Scan(rule);
        var (engine, _, quarantine, _, _, _) = BuildEnv(clock: clock);
        engine.Execute(Approve(snapshot1, rule.Id), [rule], TestContext.Current.CancellationToken);

        clock.Now = clock.Now.AddDays(15);
        WriteSize(@"local\CrashDumps\new.dmp", 500, fill: 0x22);
        var snapshot2 = Scan(rule);
        engine.Execute(Approve(snapshot2, rule.Id), [rule], TestContext.Current.CancellationToken);
        Assert.Equal(800, quarantine.TotalBytes());
        Assert.False(File.Exists(dump1));

        // 31 days after first entry (16 days after second entry).
        clock.Now = clock.Now.AddDays(16);
        var purged = quarantine.PurgeExpired();
        Assert.Equal(1, purged.RemovedEntries);
        Assert.Equal(300, purged.FreedBytes);
        Assert.Equal(500, quarantine.TotalBytes());
        Assert.Single(quarantine.List());
    }

    [Fact]
    public void Journal_recovers_every_item_state_after_mid_process_interruption()
    {
        var journalDir = Path.Combine(_root.FullName, "crash-journal");
        var journal = new OperationJournal(journalDir);
        var opId = Guid.NewGuid();
        var scanId = Guid.NewGuid();

        using (var writer = journal.Begin(opId, scanId, "abcd-1234", DateTimeOffset.UtcNow, 3, ["windows.temp"], 1000))
        {
            writer.RecordIntent(0, "windows.temp", @"C:\test\one.tmp", CleanAction.Delete, 100);
            writer.RecordResult(0, new("windows.temp", @"C:\test\one.tmp", CleanAction.Delete, CleanOutcome.Deleted, CleanReason.None, 100, 100));
            writer.RecordIntent(1, "windows.temp", @"C:\test\two.tmp", CleanAction.Delete, 200);
        }

        // Simulate a half-written trailing line left by a sudden process termination.
        File.AppendAllText(Path.Combine(journalDir, opId.ToString("N") + ".jsonl"), "{\"Type\":\"res");

        var recovered = journal.Load(opId)!;
        Assert.Equal(JournalStatus.Interrupted, recovered.Status);
        Assert.Equal(2, recovered.Items.Count);
        Assert.Equal(JournalItemState.Deleted, recovered.Items[0].State);
        Assert.Equal(JournalItemState.InProgressInterrupted, recovered.Items[1].State);
        Assert.Equal(1, recovered.NotStartedFiles);
    }

    [Fact]
    public void Concurrent_writer_blocks_delete_and_quarantine_and_is_locked_out_during_commit()
    {
        var tempFile = WriteSize(@"local\Temp\busy.tmp", 128, fill: 0x33);
        var dumpFile = WriteSize(@"local\CrashDumps\busy.dmp", 128, fill: 0x44);
        var tempRule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var dumpRule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(tempRule, dumpRule);

        // Existing concurrent writer blocks both delete and quarantine.
        using (var writer = new FileStream(tempFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var dumpWriter = new FileStream(dumpFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var (engine, _, _, _, _, _) = BuildEnv();
            var summary = engine.Execute(Approve(snapshot, tempRule.Id, dumpRule.Id), [tempRule, dumpRule], TestContext.Current.CancellationToken);
            Assert.All(summary.Files, f =>
            {
                Assert.Equal(CleanOutcome.Skipped, f.Outcome);
                Assert.Equal(CleanReason.InUse, f.Reason);
            });
            Assert.True(File.Exists(tempFile));
            Assert.True(File.Exists(dumpFile));
        }

        // During quarantine copy/commit, concurrent writers must be excluded.
        var writeBlocked = false;
        var hook = new CallbackCleaner(new FileCleaner(), () =>
        {
            try
            {
                using var attempt = new FileStream(dumpFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            }
            catch (IOException)
            {
                writeBlocked = true;
            }
        });
        var (engine2, _, _, _, _, _) = BuildEnv(hook);
        var s2 = engine2.Execute(Approve(snapshot, dumpRule.Id), [dumpRule], TestContext.Current.CancellationToken);
        Assert.Equal(CleanOutcome.Quarantined, Assert.Single(s2.Files).Outcome);
        Assert.True(writeBlocked);
    }

    [Fact]
    public void Empty_and_purge_cannot_delete_in_flight_quarantine_entry()
    {
        var dump = Write(@"local\CrashDumps\inflight.dmp", Encoding.UTF8.GetBytes("must-not-lose"));
        var originalHash = Sha256Of(dump);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        QuarantineStore? storeRef = null;
        QuarantineStore? otherStoreRef = null;
        PurgeResult? emptyDuring = null;
        PurgeResult? purgeDuring = null;
        RestoreResult? restoreDuring = null;
        PurgeResult? otherEmptyDuring = null;
        PurgeResult? otherPurgeDuring = null;
        RestoreResult? otherRestoreDuring = null;
        var hook = new CallbackCleaner(new FileCleaner(), () =>
        {
            var id = Directory.GetDirectories(Path.Combine(_root.FullName, "_quarantine"))
                .Select(Path.GetFileName)
                .Single(n => n != ".locks")!;
            emptyDuring = storeRef!.Empty();
            purgeDuring = storeRef.PurgeExpired();
            restoreDuring = storeRef.Restore(id);

            otherEmptyDuring = otherStoreRef!.Empty();
            otherPurgeDuring = otherStoreRef.PurgeExpired();
            otherRestoreDuring = otherStoreRef.Restore(id);
        });
        var (engine, _, quarantine, scope, _, quarantineDir) = BuildEnv(hook);
        storeRef = quarantine;
        otherStoreRef = new FileCleaner().CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);

        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        Assert.Equal(CleanOutcome.Quarantined, Assert.Single(summary.Files).Outcome);
        Assert.Equal(0, emptyDuring!.RemovedEntries);
        Assert.Equal(0, purgeDuring!.RemovedEntries);
        Assert.Equal(RestoreStatus.InProgress, restoreDuring!.Status);
        Assert.Equal(0, otherEmptyDuring!.RemovedEntries);
        Assert.Equal(0, otherPurgeDuring!.RemovedEntries);
        Assert.Equal(RestoreStatus.InProgress, otherRestoreDuring!.Status);

        var entry = Assert.Single(otherStoreRef.List());
        var restored = otherStoreRef.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.Equal(originalHash, Sha256Of(dump));
    }

    [Fact]
    public void Restore_refuses_junction_ancestors_and_rolls_back_corrupted_writes_by_handle()
    {
        var dump = Write(@"local\CrashDumps\sub\app.dmp", Encoding.UTF8.GetBytes("restore-target-content"));
        var sub = Path.GetDirectoryName(dump)!;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root.FullName, "elsewhere")).FullName;
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: true, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        var (engine, _, quarantine, scope, _, quarantineDir) = BuildEnv();
        engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);
        var entry = Assert.Single(quarantine.List());

        // Swap the parent directory for a junction pointing outside the rule.
        Directory.Delete(sub);
        Mklink("/J", sub, elsewhere);
        _junctions.Add(sub);

        var blocked = quarantine.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.TargetIsLink, blocked.Status);
        Assert.False(File.Exists(Path.Combine(elsewhere, "app.dmp")));
        Assert.Single(quarantine.List());

        // Corrupted expected hash during RestoreVerified rolls back via the exclusive handle.
        var payload = Path.Combine(quarantineDir, entry.Id, "payload");
        var badTarget = Path.Combine(Home, "bad-restore.dmp");
        var bad = new FileCleaner().RestoreVerified(payload, badTarget, new string('0', 64), entry.OriginalModifiedUtc, entry.OriginalDaclSddl, scope, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Corrupted, bad.Status);
        Assert.False(File.Exists(badTarget));
    }

    [Fact]
    public void Quarantine_skips_file_with_alternate_data_stream_and_preserves_it()
    {
        var withAds = Write(@"local\CrashDumps\with-ads.dmp", Encoding.UTF8.GetBytes("main-stream"));
        var mainHash = Sha256Of(withAds);
        File.WriteAllText(withAds + ":extra", "secret-metadata");

        var emptyDump = Write(@"local\CrashDumps\empty.dmp", []);
        var emptyHash = Sha256Of(emptyDump);

        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);
        var (engine, _, quarantine, _, _, _) = BuildEnv();

        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var adsResult = summary.Files.Single(f => f.Path == withAds);
        Assert.Equal(CleanOutcome.Skipped, adsResult.Outcome);
        Assert.Equal(CleanReason.HasExtraStreams, adsResult.Reason);
        Assert.True(File.Exists(withAds));
        Assert.Equal(mainHash, Sha256Of(withAds));
        Assert.Equal("secret-metadata", File.ReadAllText(withAds + ":extra"));

        var emptyResult = summary.Files.Single(f => f.Path == emptyDump);
        Assert.Equal(CleanOutcome.Quarantined, emptyResult.Outcome);
        Assert.False(File.Exists(emptyDump));
        var restored = quarantine.Restore(Assert.Single(quarantine.List()).Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.Equal(emptyHash, Sha256Of(emptyDump));
    }

    [Fact]
    public void Quarantine_locks_payload_against_swap_during_commit()
    {
        var dump = Write(@"local\CrashDumps\pin.dmp", Encoding.UTF8.GetBytes("immutable-during-commit"));
        var originalHash = Sha256Of(dump);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);

        var writeBlocked = false;
        var deleteBlocked = false;
        var hook = new CallbackCleaner(new FileCleaner(), () =>
        {
            var id = Directory.GetDirectories(Path.Combine(_root.FullName, "_quarantine"))
                .Select(Path.GetFileName)
                .Single(n => n != ".locks")!;
            var payload = Path.Combine(_root.FullName, "_quarantine", id, "payload");
            try
            {
                using var w = new FileStream(payload, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            }
            catch (IOException)
            {
                writeBlocked = true;
            }

            try
            {
                File.Delete(payload);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                deleteBlocked = true;
            }
        });
        var (engine, _, quarantine, _, _, _) = BuildEnv(hook);
        var summary = engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        Assert.Equal(CleanOutcome.Quarantined, Assert.Single(summary.Files).Outcome);
        Assert.True(writeBlocked);
        Assert.True(deleteBlocked);

        var restored = quarantine.Restore(Assert.Single(quarantine.List()).Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.Equal(originalHash, Sha256Of(dump));
    }

    [Fact]
    public void CleanScope_canonicalizes_aliases_and_rejects_aliased_forbidden_paths()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var aliasDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "alias-root")).FullName;
        var fakeTarget = Path.Combine(localAppData, "CrashDumps");

        Assert.Throws<InvalidOperationException>(() => CleanScope.OnlyUnder(
            aliasDir, p => string.Equals(p, aliasDir, StringComparison.OrdinalIgnoreCase) ? fakeTarget : p));

        var scope = CleanScope.OnlyUnder(_root.FullName, p =>
            p.EndsWith("escaped.tmp", StringComparison.OrdinalIgnoreCase) ? fakeTarget + @"\escaped.tmp" : p);
        Assert.False(scope.Contains(Path.Combine(_root.FullName, "escaped.tmp")));
        Assert.True(scope.Contains(Path.Combine(_root.FullName, "inside.tmp")));

        // Real NTFS canonical scope works cleanly.
        Assert.True(FileCleaner.CreateScope(_root.FullName).Contains(Path.Combine(_root.FullName, "inside.tmp")));
    }

    [Fact]
    public void Quarantine_directories_have_protected_user_only_acl()
    {
        Write(@"local\CrashDumps\secret.dmp", Encoding.UTF8.GetBytes("private-dump"));
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);
        var (engine, _, quarantine, _, _, quarantineDir) = BuildEnv();
        engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var entry = Assert.Single(quarantine.List());
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            WindowsIdentity.GetCurrent().User!.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
        };

        foreach (var dir in new[] { quarantineDir, Path.Combine(quarantineDir, entry.Id) })
        {
            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.NotEmpty(rules);
            Assert.All(rules, r => Assert.Contains(r.IdentityReference.Value, allowed));
        }
    }

    [Fact]
    public void Quarantine_and_restore_preserve_restricted_file_dacl()
    {
        var dump = Write(@"local\CrashDumps\restricted.dmp", Encoding.UTF8.GetBytes("restricted-memory-dump"));
        var originalHash = Sha256Of(dump);
        var currentUser = WindowsIdentity.GetCurrent().User!;
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(dump).SetAccessControl(security);

        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);
        var (engine, _, quarantine, _, _, _) = BuildEnv();
        engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var entry = Assert.Single(quarantine.List());
        Assert.StartsWith("D:P", entry.OriginalDaclSddl, StringComparison.Ordinal);

        var restored = quarantine.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.Equal(originalHash, Sha256Of(dump));
        var restoredAcl = new FileInfo(dump).GetAccessControl();
        Assert.True(restoredAcl.AreAccessRulesProtected);
        var rules = restoredAcl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        var onlyRule = Assert.Single(rules);
        Assert.Equal(currentUser.Value, onlyRule.IdentityReference.Value);
    }

    [Fact]
    public void Quarantine_purge_and_empty_refuse_junction_root_outside_scope()
    {
        var outside = Directory.CreateTempSubdirectory("openpcmanager-qoutside-");
        try
        {
            var expiredId = Guid.NewGuid().ToString("N");
            var expiredDir = Directory.CreateDirectory(Path.Combine(outside.FullName, expiredId)).FullName;
            var payloadPath = Path.Combine(expiredDir, "payload");
            File.WriteAllBytes(payloadPath, [1, 2, 3, 4]);
            var oldTime = DateTimeOffset.UtcNow.AddDays(-40);
            File.WriteAllText(Path.Combine(expiredDir, "meta.json"), System.Text.Json.JsonSerializer.Serialize(new QuarantineEntry(
                expiredId, Guid.NewGuid(), "windows.crashdumps", Path.Combine(outside.FullName, "x.dmp"), 4,
                oldTime.UtcDateTime, Convert.ToHexStringLower(SHA256.HashData([1, 2, 3, 4])),
                oldTime, oldTime.AddDays(30), "D:(A;;FA;;;SY)")));

            var orphanId = Guid.NewGuid().ToString("N");
            var orphanDir = Directory.CreateDirectory(Path.Combine(outside.FullName, orphanId)).FullName;
            var orphanFile = Path.Combine(orphanDir, "orphan.bin");
            File.WriteAllBytes(orphanFile, [9, 8, 7]);
            Directory.SetLastWriteTimeUtc(orphanDir, DateTime.UtcNow.AddDays(-2));

            var link = Path.Combine(_root.FullName, "q-link");
            Mklink("/J", link, outside.FullName);
            _junctions.Add(link);

            var scope = FileCleaner.CreateScope(_root.FullName);
            var quarantine = new FileCleaner().CreateQuarantineStore(link, TimeProvider.System, scope);

            Assert.Throws<IOException>(() => quarantine.PurgeExpired());
            Assert.Throws<IOException>(() => quarantine.Empty());
            Assert.Throws<IOException>(() => quarantine.List());
            Assert.Throws<IOException>(() => quarantine.BeginEntry(Guid.NewGuid().ToString("N")));

            Assert.True(File.Exists(payloadPath));
            Assert.True(File.Exists(orphanFile));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void Quarantine_ignores_entry_whose_metadata_id_differs_from_directory_name()
    {
        var (_, _, quarantine, _, _, quarantineDir) = BuildEnv();
        var idA = Guid.NewGuid().ToString("N");
        var idB = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        byte[] data = [1, 2, 3, 4, 5];
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));

        foreach (var id in new[] { idA, idB })
        {
            using var lease = quarantine.BeginEntry(id);
            File.WriteAllBytes(lease.PayloadPath, data);
            quarantine.CommitMetadata(new QuarantineEntry(
                id, Guid.NewGuid(), "windows.crashdumps", Path.Combine(Home, id + ".dmp"), data.Length,
                now.UtcDateTime.AddDays(-3), hash, now, now.AddDays(30), "D:(A;;FA;;;SY)"));
        }

        // Spoof meta.json inside idA so its Id points at idB.
        var spoofedMeta = Path.Combine(quarantineDir, idA, "meta.json");
        File.WriteAllText(spoofedMeta, System.Text.Json.JsonSerializer.Serialize(new QuarantineEntry(
            idB, Guid.NewGuid(), "windows.crashdumps", Path.Combine(Home, "spoofed.dmp"), data.Length,
            now.UtcDateTime.AddDays(-3), hash, now, now.AddDays(30), "D:(A;;FA;;;SY)")));

        var listed = quarantine.List();
        Assert.Equal(idB, Assert.Single(listed).Id);
        Assert.Equal(RestoreStatus.NotFound, quarantine.Restore(idA, TestContext.Current.CancellationToken).Status);

        var purged = quarantine.Empty(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { idA }, TestContext.Current.CancellationToken);
        Assert.Equal(0, purged.RemovedEntries);
        Assert.Equal(1, purged.RemainingEntries);
        Assert.True(Directory.Exists(Path.Combine(quarantineDir, idB)));
        Assert.Equal(idB, Assert.Single(quarantine.List()).Id);
    }

    [Fact]
    public void Quarantine_purge_preserves_corrupted_or_mismatched_metadata_entry_past_orphan_grace()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var (_, _, quarantine, _, _, quarantineDir) = BuildEnv(clock: clock);
        var idA = Guid.NewGuid().ToString("N");
        var idB = Guid.NewGuid().ToString("N");
        var idC = Guid.NewGuid().ToString("N");
        byte[] data = [10, 20, 30, 40];
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));

        using (var leaseA = quarantine.BeginEntry(idA))
        {
            File.WriteAllBytes(leaseA.PayloadPath, data);
            File.WriteAllText(Path.Combine(quarantineDir, idA, "meta.json"), "{ corrupted json");
        }

        using (var leaseB = quarantine.BeginEntry(idB))
        {
            File.WriteAllBytes(leaseB.PayloadPath, data);
            File.WriteAllText(Path.Combine(quarantineDir, idB, "meta.json"), System.Text.Json.JsonSerializer.Serialize(new QuarantineEntry(
                idA, Guid.NewGuid(), "windows.crashdumps", Path.Combine(Home, "b.dmp"), data.Length,
                clock.Now.UtcDateTime.AddDays(-3), hash, clock.Now, clock.Now.AddDays(30), "D:(A;;FA;;;SY)")));
        }

        var emptyDir = Directory.CreateDirectory(Path.Combine(quarantineDir, idC)).FullName;
        Directory.SetLastWriteTimeUtc(emptyDir, clock.Now.UtcDateTime.AddHours(-2));
        Directory.SetLastWriteTimeUtc(Path.Combine(quarantineDir, idA), clock.Now.UtcDateTime.AddHours(-2));
        Directory.SetLastWriteTimeUtc(Path.Combine(quarantineDir, idB), clock.Now.UtcDateTime.AddHours(-2));

        clock.Now = clock.Now.AddHours(2);
        var purged = quarantine.PurgeExpired();

        Assert.Equal(0, purged.RemovedEntries);
        Assert.True(Directory.Exists(emptyDir));
        Assert.True(File.Exists(Path.Combine(quarantineDir, idA, "payload")));
        Assert.True(File.Exists(Path.Combine(quarantineDir, idB, "payload")));
    }

    [Fact]
    public void Journal_refuses_junction_directory_outside_scope()
    {
        var outside = Directory.CreateTempSubdirectory("openpcmanager-joutside-");
        try
        {
            var link = Path.Combine(_root.FullName, "j-link");
            Mklink("/J", link, outside.FullName);
            _junctions.Add(link);

            var journal = new FileCleaner().CreateOperationJournal(link, FileCleaner.CreateScope(_root.FullName));
            Assert.Throws<IOException>(() =>
                journal.Begin(Guid.NewGuid(), Guid.NewGuid(), "plan-1", DateTimeOffset.UtcNow, 1, ["windows.temp"], 1000));
            Assert.Throws<IOException>(() => journal.LoadAll());
            Assert.Throws<IOException>(() => journal.Load(Guid.NewGuid()));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside.FullName));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void Empty_preserves_metadata_and_recoverability_when_payload_or_metadata_is_locked()
    {
        var dump = Write(@"local\CrashDumps\app.dmp", Encoding.UTF8.GetBytes("must-remain-recoverable"));
        var originalHash = Sha256Of(dump);
        var rule = new ScanRule("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine);
        var snapshot = Scan(rule);
        var (engine, _, quarantine, _, _, quarantineDir) = BuildEnv();
        engine.Execute(Approve(snapshot, rule.Id), [rule], TestContext.Current.CancellationToken);

        var entry = Assert.Single(quarantine.List());
        var payloadPath = Path.Combine(quarantineDir, entry.Id, "payload");
        var metaPath = Path.Combine(quarantineDir, entry.Id, "meta.json");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { entry.Id };

        // Case A: payload locked without FILE_SHARE_DELETE.
        using (new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = quarantine.Empty(ids, TestContext.Current.CancellationToken);
            Assert.Equal(0, r.RemovedEntries);
            Assert.Equal(1, r.RemainingEntries);
            Assert.True(File.Exists(payloadPath));
            Assert.True(File.Exists(metaPath));
            Assert.Equal(entry.Id, Assert.Single(quarantine.List()).Id);
        }

        // Case B: meta.json locked without FILE_SHARE_DELETE.
        using (new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = quarantine.Empty(ids, TestContext.Current.CancellationToken);
            Assert.Equal(0, r.RemovedEntries);
            Assert.Equal(1, r.RemainingEntries);
            Assert.True(File.Exists(payloadPath));
            Assert.True(File.Exists(metaPath));
        }

        var restored = quarantine.Restore(entry.Id, TestContext.Current.CancellationToken);
        Assert.Equal(RestoreStatus.Restored, restored.Status);
        Assert.Equal(originalHash, Sha256Of(dump));
    }

    [Fact]
    public void Quarantine_refuses_locks_junction_outside_scope()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var (_, _, quarantine, _, _, quarantineDir) = BuildEnv(clock: clock);
        var id = Guid.NewGuid().ToString("N");
        byte[] data = [1, 2, 3, 4];
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        using (var lease = quarantine.BeginEntry(id))
        {
            File.WriteAllBytes(lease.PayloadPath, data);
            quarantine.CommitMetadata(new QuarantineEntry(
                id, Guid.NewGuid(), "windows.crashdumps", Path.Combine(Home, "x.dmp"), data.Length,
                clock.Now.UtcDateTime.AddDays(-3), hash, clock.Now, clock.Now.AddDays(30), "D:(A;;FA;;;SY)"));
        }

        clock.Now = clock.Now.AddDays(31);
        var outside = Directory.CreateTempSubdirectory("openpcmanager-lockout-");
        var locksDir = Path.Combine(quarantineDir, ".locks");
        try
        {
            var externalLock = Path.Combine(outside.FullName, id + ".lock");
            File.WriteAllText(externalLock, "keep-me");
            if (Directory.Exists(locksDir))
            {
                Directory.Delete(locksDir, recursive: true);
            }

            Mklink("/J", locksDir, outside.FullName);
            _junctions.Add(locksDir);

            Assert.Throws<IOException>(() => quarantine.PurgeExpired());
            Assert.Throws<IOException>(() => quarantine.Empty());
            Assert.Throws<IOException>(() => quarantine.List());
            Assert.Throws<IOException>(() => quarantine.BeginEntry(Guid.NewGuid().ToString("N")));

            Assert.True(File.Exists(externalLock));
            Assert.Equal("keep-me", File.ReadAllText(externalLock));
            Assert.Single(Directory.EnumerateFileSystemEntries(outside.FullName));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void Quarantine_lease_pins_entry_directory_against_rename_until_disposed()
    {
        var (_, _, quarantine, _, _, quarantineDir) = BuildEnv();
        var id = Guid.NewGuid().ToString("N");
        var entryDir = Path.Combine(quarantineDir, id);
        var renamedDir = Path.Combine(quarantineDir, "renamed");

        using var lease = quarantine.BeginEntry(id);
        Assert.Throws<IOException>(() => Directory.Move(entryDir, renamedDir));

        lease.AbortAndDispose();
        Assert.False(Directory.Exists(entryDir));
        Assert.False(Directory.Exists(renamedDir));
    }

    [Fact]
    public void CommitMetadata_refuses_preplaced_link_at_meta_path()
    {
        var (_, _, quarantine, _, _, quarantineDir) = BuildEnv();
        var id = Guid.NewGuid().ToString("N");
        var victim = Path.Combine(_root.FullName, "outside-victim.txt");
        File.WriteAllText(victim, "untouched");
        var now = DateTimeOffset.UtcNow;

        using var lease = quarantine.BeginEntry(id);
        var metaPath = Path.Combine(quarantineDir, id, "meta.json");
        Mklink("/H", metaPath, victim);

        Assert.Throws<IOException>(() => quarantine.CommitMetadata(new QuarantineEntry(
            id, Guid.NewGuid(), "windows.crashdumps", Path.Combine(Home, "x.dmp"), 4,
            now.UtcDateTime.AddDays(-3), new string('a', 64), now, now.AddDays(30), "D:(A;;FA;;;SY)")));

        Assert.Equal("untouched", File.ReadAllText(victim));
    }

    [Fact]
    public void Quarantine_refuses_entry_directory_junction_outside_scope()
    {
        var outside = Directory.CreateTempSubdirectory("openpcmanager-qentryout-");
        try
        {
            var (_, _, quarantine, _, _, quarantineDir) = BuildEnv();
            // Create the quarantine root directory first.
            var dummyId = Guid.NewGuid().ToString("N");
            using (var dummy = quarantine.BeginEntry(dummyId))
            {
                dummy.AbortAndDispose();
            }

            var id = Guid.NewGuid().ToString("N");
            var restoredTarget = Path.Combine(Home, "CrashDumps", "evil.dmp");
            byte[] data = [5, 6, 7, 8];
            var hash = Convert.ToHexStringLower(SHA256.HashData(data));
            var now = DateTimeOffset.UtcNow;
            File.WriteAllBytes(Path.Combine(outside.FullName, "payload"), data);
            File.WriteAllText(Path.Combine(outside.FullName, "meta.json"), System.Text.Json.JsonSerializer.Serialize(new QuarantineEntry(
                id, Guid.NewGuid(), "windows.crashdumps", restoredTarget, data.Length,
                now.UtcDateTime.AddDays(-3), hash, now, now.AddDays(30), "D:(A;;FA;;;SY)")));

            var entryLink = Path.Combine(quarantineDir, id);
            Mklink("/J", entryLink, outside.FullName);
            _junctions.Add(entryLink);

            Assert.Empty(quarantine.List());
            Assert.Equal(RestoreStatus.ScopeBlocked, quarantine.Restore(id, TestContext.Current.CancellationToken).Status);
            Assert.False(File.Exists(restoredTarget));
            Assert.True(File.Exists(Path.Combine(outside.FullName, "payload")));
            Assert.True(File.Exists(Path.Combine(outside.FullName, "meta.json")));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void PurgeExpired_skips_orphan_directory_containing_junction_outside_scope()
    {
        var outside = Directory.CreateTempSubdirectory("openpcmanager-orphout-");
        var subLink = "";
        try
        {
            var secret = Path.Combine(outside.FullName, "secret.bin");
            File.WriteAllBytes(secret, [1, 2, 3, 4, 5]);
            var (_, _, quarantine, _, _, quarantineDir) = BuildEnv();
            var dummyId = Guid.NewGuid().ToString("N");
            using (var dummy = quarantine.BeginEntry(dummyId))
            {
                dummy.AbortAndDispose();
            }

            var orphanId = Guid.NewGuid().ToString("N");
            var orphanDir = Directory.CreateDirectory(Path.Combine(quarantineDir, orphanId)).FullName;
            subLink = Path.Combine(orphanDir, "sub");
            Mklink("/J", subLink, outside.FullName);
            _junctions.Add(subLink);
            Directory.SetLastWriteTimeUtc(orphanDir, DateTime.UtcNow.AddHours(-2));

            var purged = quarantine.PurgeExpired();
            Assert.Equal(0, purged.RemovedEntries);
            Assert.True(Directory.Exists(orphanDir));
            Assert.True(File.Exists(secret));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void Journal_streams_large_log_over_16mb_and_rejects_oversized_single_line()
    {
        var (_, journal, _, _, journalDir, _) = BuildEnv();
        var opId = Guid.NewGuid();
        var scanId = Guid.NewGuid();
        Directory.CreateDirectory(journalDir);
        var largePath = Path.Combine(journalDir, opId.ToString("N") + ".jsonl");
        var now = DateTimeOffset.UtcNow;
        var pad = new string('x', 500);
        using (var sw = new StreamWriter(largePath, append: false, new UTF8Encoding(false)))
        {
            sw.WriteLine($"{{\"Type\":\"start\",\"OperationId\":\"{opId}\",\"ScanId\":\"{scanId}\",\"PlanId\":\"p1\",\"At\":\"{now:O}\",\"PlannedFiles\":30000,\"PlannedRules\":[\"windows.temp\"]}}");
            for (var i = 0; i < 29000; i++)
            {
                sw.WriteLine($"{{\"Type\":\"result\",\"Sequence\":{i},\"RuleId\":\"windows.temp\",\"Path\":\"{pad}{i}\",\"RequestedAction\":\"Delete\",\"Outcome\":\"Deleted\",\"Reason\":\"None\",\"Bytes\":10,\"ReclaimedBytes\":10}}");
            }

            sw.WriteLine($"{{\"Type\":\"finish\",\"At\":\"{now:O}\",\"Cancelled\":false,\"ProcessedBytes\":290000,\"EstimatedReclaimedBytes\":290000}}");
        }

        Assert.True(new FileInfo(largePath).Length > 16 * 1024 * 1024);
        var ops = journal.LoadAll(out var hasUnreadable);
        Assert.False(hasUnreadable);
        Assert.Equal(JournalStatus.Completed, Assert.Single(ops).Status);

        var badId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(journalDir, badId.ToString("N") + ".jsonl"), new string('a', 70 * 1024) + "\n");
        var ops2 = journal.LoadAll(out var hasUnreadable2);
        Assert.True(hasUnreadable2);
        Assert.Single(ops2);
    }

    [Fact]
    public void Journal_refuses_to_overwrite_acl_of_existing_unowned_directory()
    {
        var (_, journal, _, _, journalDir, _) = BuildEnv();
        Directory.CreateDirectory(journalDir);
        var unrelated = Path.Combine(journalDir, "unrelated.txt");
        File.WriteAllText(unrelated, "keep");
        var beforeProtected = new DirectoryInfo(journalDir).GetAccessControl().AreAccessRulesProtected;

        Assert.Throws<IOException>(() =>
            journal.Begin(Guid.NewGuid(), Guid.NewGuid(), "plan-1", DateTimeOffset.UtcNow, 1, ["windows.temp"], 1000));

        Assert.Equal("keep", File.ReadAllText(unrelated));
        Assert.Equal(beforeProtected, new DirectoryInfo(journalDir).GetAccessControl().AreAccessRulesProtected);
    }

    private sealed class CallbackCleaner(IFileCleaner inner, Action afterMetadataCommitted) : IFileCleaner
    {
        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc) =>
            inner.DeleteVerified(path, expected, maxModifiedUtc);

        public QuarantineFileOutcome QuarantineVerified(string path, FileFacts expected, DateTime? maxModifiedUtc, string destinationPayloadPath, Action<string, string> onPayloadReady) =>
            inner.QuarantineVerified(path, expected, maxModifiedUtc, destinationPayloadPath, (sha, dacl) =>
            {
                onPayloadReady(sha, dacl);
                afterMetadataCommitted();
            });

        public long? AvailableFreeBytes(string path) => inner.AvailableFreeBytes(path);
    }

    private sealed class CancellingCleaner(IFileCleaner inner, CancellationTokenSource cts) : IFileCleaner
    {
        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc)
        {
            var result = inner.DeleteVerified(path, expected, maxModifiedUtc);
            cts.Cancel();
            return result;
        }

        public QuarantineFileOutcome QuarantineVerified(string path, FileFacts expected, DateTime? maxModifiedUtc, string destinationPayloadPath, Action<string, string> onPayloadReady) =>
            inner.QuarantineVerified(path, expected, maxModifiedUtc, destinationPayloadPath, onPayloadReady);

        public long? AvailableFreeBytes(string path) => inner.AvailableFreeBytes(path);
    }

    private sealed class LowSpaceCleaner(IFileCleaner inner, long fakeFreeBytes) : IFileCleaner
    {
        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc) =>
            inner.DeleteVerified(path, expected, maxModifiedUtc);

        public QuarantineFileOutcome QuarantineVerified(string path, FileFacts expected, DateTime? maxModifiedUtc, string destinationPayloadPath, Action<string, string> onPayloadReady) =>
            new(CleanOutcome.Failed, CleanReason.InsufficientSpace, null, expected.Links, expected.Bytes);

        public long? AvailableFreeBytes(string path) => fakeFreeBytes;
    }

    private sealed class FailingMetadataCleaner(IFileCleaner inner) : IFileCleaner
    {
        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc) =>
            inner.DeleteVerified(path, expected, maxModifiedUtc);

        public QuarantineFileOutcome QuarantineVerified(string path, FileFacts expected, DateTime? maxModifiedUtc, string destinationPayloadPath, Action<string, string> onPayloadReady) =>
            inner.QuarantineVerified(path, expected, maxModifiedUtc, destinationPayloadPath, (_, _) => throw new IOException("simulated metadata failure"));

        public long? AvailableFreeBytes(string path) => inner.AvailableFreeBytes(path);
    }

    [Fact]
    public void TryCreateTestScope_requires_temp_subtree_and_non_link_marker()
    {
        var goodRoot = Directory.CreateTempSubdirectory("openpcmanager-marker-ok-");
        var badNoMarker = Directory.CreateTempSubdirectory("openpcmanager-marker-miss-");
        var badWrongMarker = Directory.CreateTempSubdirectory("openpcmanager-marker-bad-");
        var markerSource = Directory.CreateTempSubdirectory("openpcmanager-marker-src-");
        var symlinkRoot = Directory.CreateTempSubdirectory("openpcmanager-marker-sym-");
        try
        {
            // Missing marker -> rejected.
            Assert.False(FileCleaner.TryCreateTestScope(badNoMarker.FullName, out _));

            // Wrong marker content -> rejected.
            File.WriteAllText(Path.Combine(badWrongMarker.FullName, CleanScope.TestRootMarkerFileName), "wrong-marker");
            Assert.False(FileCleaner.TryCreateTestScope(badWrongMarker.FullName, out _));

            // Outside trusted temp (e.g. %SystemDrive%\Windows) -> rejected.
            Assert.False(FileCleaner.TryCreateTestScope(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out _));

            // Symlinked marker -> rejected (if OS allows symlink creation without elevation).
            var realMarker = Path.Combine(markerSource.FullName, "real-marker");
            File.WriteAllBytes(realMarker, CleanScope.TestRootMarkerBytes);
            var symMarker = Path.Combine(symlinkRoot.FullName, CleanScope.TestRootMarkerFileName);
            try
            {
                File.CreateSymbolicLink(symMarker, realMarker);
                Assert.False(FileCleaner.TryCreateTestScope(symlinkRoot.FullName, out _));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Non-admin without Developer Mode cannot create file symlinks.
            }

            // Valid temp dir with exact marker -> accepted.
            File.WriteAllBytes(Path.Combine(goodRoot.FullName, CleanScope.TestRootMarkerFileName), CleanScope.TestRootMarkerBytes);
            Assert.True(FileCleaner.TryCreateTestScope(goodRoot.FullName, out var scope));
            Assert.NotNull(scope);
        }
        finally
        {
            goodRoot.Delete(recursive: true);
            badNoMarker.Delete(recursive: true);
            badWrongMarker.Delete(recursive: true);
            markerSource.Delete(recursive: true);
            symlinkRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public void Quarantine_capability_tokens_enforce_single_use_expiry_and_id_binding()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var (_, _, quarantine, _, _, _) = BuildEnv(clock: clock);
        var id = Guid.NewGuid().ToString("N");
        var otherId = Guid.NewGuid().ToString("N");
        byte[] data = [1, 2, 3, 4];
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        var original = Path.Combine(Home, "cap.dmp");
        var dacl = $"D:(A;;FA;;;{System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value})";
        using (var lease = quarantine.BeginEntry(id))
        {
            File.WriteAllBytes(lease.PayloadPath, data);
            quarantine.CommitMetadata(new QuarantineEntry(
                id, Guid.NewGuid(), "windows.crashdumps", original, data.Length,
                clock.Now.UtcDateTime.AddDays(-2), hash, clock.Now, clock.Now.AddDays(30), dacl));
        }

        var gate = new ApprovalGate(clock, TimeSpan.FromMinutes(5));
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };

        // Mismatched ID set cannot mint purge capability.
        Assert.True(gate.ProposeQuarantinePurge(ids, data.Length));
        Assert.Null(gate.ApproveQuarantinePurge(new HashSet<string> { otherId }));

        // Expired purge capability cannot be minted.
        Assert.True(gate.ProposeQuarantinePurge(ids, data.Length));
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Null(gate.ApproveQuarantinePurge(ids));

        // Valid purge capability cannot be re-used.
        Assert.True(gate.ProposeQuarantinePurge(ids, data.Length));
        var purgeCap = gate.ApproveQuarantinePurge(ids)!;
        var purged = quarantine.Empty(purgeCap, TestContext.Current.CancellationToken);
        Assert.Equal(1, purged.RemovedEntries);
        Assert.Throws<InvalidOperationException>(() => quarantine.Empty(purgeCap, TestContext.Current.CancellationToken));

        // Restore capability binding and single-use check.
        var id2 = Guid.NewGuid().ToString("N");
        using (var lease = quarantine.BeginEntry(id2))
        {
            File.WriteAllBytes(lease.PayloadPath, data);
            quarantine.CommitMetadata(new QuarantineEntry(
                id2, Guid.NewGuid(), "windows.crashdumps", original, data.Length,
                clock.Now.UtcDateTime.AddDays(-2), hash, clock.Now, clock.Now.AddDays(30), dacl));
        }

        Assert.True(gate.ProposeQuarantineRestore(id2, data.Length));
        Assert.Null(gate.ApproveQuarantineRestore(otherId));
        Assert.True(gate.ProposeQuarantineRestore(id2, data.Length));
        var restoreCap = gate.ApproveQuarantineRestore(id2)!;
        Assert.Equal(RestoreStatus.Restored, quarantine.Restore(restoreCap, TestContext.Current.CancellationToken).Status);
        Assert.Throws<InvalidOperationException>(() => quarantine.Restore(restoreCap, TestContext.Current.CancellationToken));

        // Non-GUID IDs (including delimiter collision strings) are rejected, and EntryIds cannot be mutated.
        Assert.False(gate.ProposeQuarantinePurge(new HashSet<string> { "a\nb" }, data.Length));
        Assert.False(gate.ProposeQuarantineRestore("not-a-guid", data.Length));
        Assert.True(gate.ProposeQuarantinePurge(ids, data.Length));
        var immutableCap = gate.ApproveQuarantinePurge(ids)!;
        Assert.IsNotType<HashSet<string>>(immutableCap.EntryIds);
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)immutableCap.EntryIds).Add(otherId));

        // Cancelled restore rolls back without leaving a partial target and keeps the quarantine copy.
        var id3 = Guid.NewGuid().ToString("N");
        var cancelTarget = Path.Combine(Home, "cancel-restore.dmp");
        using (var lease = quarantine.BeginEntry(id3))
        {
            File.WriteAllBytes(lease.PayloadPath, data);
            quarantine.CommitMetadata(new QuarantineEntry(
                id3, Guid.NewGuid(), "windows.crashdumps", cancelTarget, data.Length,
                clock.Now.UtcDateTime.AddDays(-2), hash, clock.Now, clock.Now.AddDays(30), dacl));
        }

        Assert.True(gate.ProposeQuarantineRestore(id3, data.Length));
        var cancelCap = gate.ApproveQuarantineRestore(id3)!;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(RestoreStatus.Cancelled, quarantine.Restore(cancelCap, cancelled.Token).Status);
        Assert.False(File.Exists(cancelTarget));
        Assert.Contains(quarantine.List(), e => e.Id == id3);
    }

    [Fact]
    public void DeleteVerifiedEntryDirectory_deletes_nested_children_by_handle_and_rejects_junction_child()
    {
        var cleaner = new FileCleaner();
        var scope = FileCleaner.CreateScope(_root.FullName);

        // Nested directory + extra file + payload + meta.json -> all removed cleanly.
        var baseDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "quarantine")).FullName;
        var entry1 = Directory.CreateDirectory(Path.Combine(baseDir, "entry-nested")).FullName;
        var subDir = Directory.CreateDirectory(Path.Combine(entry1, "sub", "deep")).FullName;
        File.WriteAllBytes(Path.Combine(subDir, "extra.bin"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(entry1, "payload"), [4, 5, 6]);
        File.WriteAllBytes(Path.Combine(entry1, "meta.json"), [7, 8, 9]);
        Assert.True(cleaner.DeleteVerifiedEntryDirectory(entry1, scope));
        Assert.False(Directory.Exists(entry1));

        // Junction child inside entry -> rejected and external target untouched.
        var outside = Directory.CreateTempSubdirectory("openpcmanager-reljunc-");
        var secret = Path.Combine(outside.FullName, "secret.txt");
        File.WriteAllText(secret, "keep-me");
        var entry2 = Directory.CreateDirectory(Path.Combine(baseDir, "entry-junction")).FullName;
        var link = Path.Combine(entry2, "trap");
        try
        {
            Mklink("/J", link, outside.FullName);
            _junctions.Add(link);
            File.WriteAllBytes(Path.Combine(entry2, "payload"), [4, 5, 6]);
            File.WriteAllBytes(Path.Combine(entry2, "meta.json"), [7, 8, 9]);

            Assert.False(cleaner.DeleteVerifiedEntryDirectory(entry2, scope));
            Assert.True(File.Exists(secret));
            Assert.True(File.Exists(Path.Combine(entry2, "payload")));
            Assert.True(File.Exists(Path.Combine(entry2, "meta.json")));
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void RealUserScope_allows_only_low_risk_rules_and_blocks_review_and_protected_paths()
    {
        var lowRules = RuleCatalog.All.Where(r => r.Risk == Risk.Low).ToList();
        var reviewRules = RuleCatalog.All.Where(r => r.Risk == Risk.Review).ToList();
        var local = FileReader.KnownFolder("%LocalAppData%")!;
        var roaming = FileReader.KnownFolder("%AppData%")!;
        var profile = FileReader.KnownFolder("%UserProfile%")!;
        var appData = Path.Combine(local, "openPCManager");
        var journalDir = Path.Combine(appData, "journal");
        var quarantineDir = Path.Combine(appData, "quarantine");

        // Must refuse any Review rule in real-user scope.
        Assert.Throws<InvalidOperationException>(() => FileCleaner.CreateRealUserScope(reviewRules, journalDir, quarantineDir));

        // Read-only path checks against real KnownFolder (never touches disk).
        var scope = FileCleaner.CreateRealUserScope(lowRules, journalDir, quarantineDir);
        Assert.True(scope.IsRealUserMode);
        Assert.True(scope.Contains(Path.Combine(local, @"Temp\old.tmp")));
        Assert.True(scope.Contains(Path.Combine(local, @"Microsoft\Edge\User Data\Default\Cache\f_0001")));
        Assert.True(scope.Contains(Path.Combine(roaming, @"Tencent\WeChat\Log\a.log")));
        Assert.True(scope.Contains(Path.Combine(journalDir, "op.jsonl")));
        Assert.True(scope.Contains(Path.Combine(quarantineDir, "abc", "payload")));
        Assert.False(scope.AllowsRestoreTarget(Path.Combine(journalDir, "op.jsonl")));
        Assert.False(scope.AllowsRestoreTarget(Path.Combine(quarantineDir, "abc", "payload")));
        Assert.True(scope.AllowsRestoreTarget(Path.Combine(local, @"Temp\old.tmp")));

        Assert.False(scope.Contains(Path.Combine(local, @"CrashDumps\app.dmp")));
        Assert.False(scope.Contains(Path.Combine(local, @"npm-cache\_cacache\pkg.tgz")));
        Assert.False(scope.Contains(Path.Combine(local, @"Microsoft\Edge\User Data\Default\Bookmarks")));
        Assert.False(scope.Contains(Path.Combine(appData, @"scans\s.json")));
        Assert.False(scope.Contains(Path.Combine(appData, "settings.json")));
        Assert.False(scope.Contains(Path.Combine(profile, @"Documents\notes.txt")));
        Assert.False(scope.Contains(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Temp\a.tmp")));
    }

    [Fact]
    public void RealUserScope_engine_and_gate_delete_low_risk_and_refuse_review_rules_in_temp()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-realmode-");
        try
        {
            var local = Directory.CreateDirectory(Path.Combine(temp.FullName, "local")).FullName;
            var roaming = Directory.CreateDirectory(Path.Combine(temp.FullName, "roaming")).FullName;
            var profile = Directory.CreateDirectory(Path.Combine(temp.FullName, "profile")).FullName;
            Func<string, string?> folder = token => token.ToUpperInvariant() switch
            {
                "%LOCALAPPDATA%" => local,
                "%APPDATA%" => roaming,
                "%USERPROFILE%" => profile,
                _ => null,
            };
            var lowTemp = Path.Combine(local, @"Temp\old.tmp");
            var reviewDump = Path.Combine(local, @"CrashDumps\app.dmp");
            Directory.CreateDirectory(Path.GetDirectoryName(lowTemp)!);
            Directory.CreateDirectory(Path.GetDirectoryName(reviewDump)!);
            File.WriteAllBytes(lowTemp, [1, 2, 3, 4]);
            File.WriteAllBytes(reviewDump, [5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(lowTemp, DateTime.UtcNow.AddDays(-3));
            File.SetLastWriteTimeUtc(reviewDump, DateTime.UtcNow.AddDays(-3));

            var appData = Path.Combine(local, "openPCManager");
            var journalDir = Path.Combine(appData, "journal");
            var quarantineDir = Path.Combine(appData, "quarantine");
            var lowRules = RuleCatalog.All.Where(r => r.Risk == Risk.Low).ToList();
            var scope = FileCleaner.CreateRealUserScope(lowRules, journalDir, quarantineDir, folder);
            var cleaner = new FileCleaner();
            var journal = cleaner.CreateOperationJournal(journalDir, scope);
            var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);
            var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System, Risk.Low);
            var snapshot = new Scanner(new FileReader(), folder, TimeProvider.System).Scan(RuleCatalog.All, "tester", ScanRules.Version, TestContext.Current.CancellationToken);

            // ApprovalGate capped at Risk.Low rejects Review plan.
            var lowGate = new ApprovalGate(TimeProvider.System, maxRisk: Risk.Low);
            var reviewPlan = ScanPlans.Plan(snapshot, new HashSet<string> { "windows.crashdumps" });
            Assert.False(lowGate.Propose(reviewPlan, snapshot));

            // Even a Review-capped engine guard rejects a Review approval minted by a wider gate.
            var widerGate = new ApprovalGate(TimeProvider.System, maxRisk: Risk.Review);
            Assert.True(widerGate.Propose(reviewPlan, snapshot));
            var reviewApproval = widerGate.Approve(reviewPlan, snapshot)!;
            Assert.Throws<InvalidOperationException>(() => engine.Execute(reviewApproval, RuleCatalog.All, TestContext.Current.CancellationToken));
            Assert.True(File.Exists(reviewDump));

            // Low-risk plan executes cleanly and leaves Review file untouched.
            var lowPlan = ScanPlans.Plan(snapshot, new HashSet<string> { "windows.temp" });
            Assert.True(lowGate.Propose(lowPlan, snapshot));
            var lowApproval = lowGate.Approve(lowPlan, snapshot)!;
            var summary = engine.Execute(lowApproval, RuleCatalog.All, TestContext.Current.CancellationToken);
            Assert.Equal(CleanOutcome.Deleted, Assert.Single(summary.Files).Outcome);
            Assert.False(File.Exists(lowTemp));
            Assert.True(File.Exists(reviewDump));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}

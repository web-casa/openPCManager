using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 3 (B6) end-to-end acceptance suite: independent DirectoryState comparison across mixed
/// cleanup/quarantine/restore flows, Classic/Simple parity, pcctl read-only boundary, and a real
/// OS Process.Kill crash-recovery test. Every test runs strictly inside throwaway temp directories.
/// </summary>
public sealed class Stage3AcceptanceTests
{
    private const string KillEnvVar = "OPENPCMANAGER_KILL_CHILD_ROOT";

    private static Func<string, string?> FolderFor(string root) => token => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Path.Combine(root, "local"),
        "%APPDATA%" => Path.Combine(root, "roaming"),
        "%USERPROFILE%" => Path.Combine(root, "profile"),
        _ => null,
    };

    private static string WriteFile(string root, string relative, byte[] content, DateTime? modifiedUtc = null)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, modifiedUtc ?? DateTime.UtcNow.AddDays(-3));
        return path;
    }

    private static string WriteSized(string root, string relative, int bytes, byte fill, DateTime? modifiedUtc = null)
    {
        var data = new byte[bytes];
        Array.Fill(data, fill);
        return WriteFile(root, relative, data, modifiedUtc);
    }

    private static string Sha256Of(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    private sealed record StateEntry(
        string Path, bool IsDirectory, FileIdentity Identity, long Bytes, string Sha256,
        DateTime ModifiedUtc, FileAttributes Attributes, string LinkTarget);

    private static class DirectoryState
    {
        public static Dictionary<string, StateEntry> Capture(string root)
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

        public static void AssertExactDelta(
            Dictionary<string, StateEntry> before,
            Dictionary<string, StateEntry> after,
            IEnumerable<string> expectedRemoved,
            params string[] ignorePrefixes)
        {
            static bool Ignored(string path, string[] prefixes) =>
                prefixes.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

            var removed = expectedRemoved.ToHashSet(StringComparer.OrdinalIgnoreCase);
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

            Assert.Equal(expected.Keys.Order(StringComparer.OrdinalIgnoreCase), actual.Keys.Order(StringComparer.OrdinalIgnoreCase));
            foreach (var (path, entry) in expected)
            {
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
    }

    private static (MainViewModel Main, ScanSession Session, OperationJournal Journal, QuarantineStore Quarantine, string JournalDir, string QuarantineDir) BuildApp(
        DirectoryInfo temp, IReadOnlyList<ScanRule> rules, ShellMode shell = ShellMode.Simple)
    {
        var folder = FolderFor(temp.FullName);
        var scope = FileCleaner.CreateScope(temp.FullName);
        var cleaner = new FileCleaner();
        var journalDir = Path.Combine(temp.FullName, "journal");
        var quarantineDir = Path.Combine(temp.FullName, "quarantine");
        var journal = cleaner.CreateOperationJournal(journalDir, scope);
        var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);
        var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System);
        var session = new ScanSession((progress, cancel) =>
            new Scanner(new FileReader(), folder, TimeProvider.System)
                .Scan(rules, "tester", ScanRules.Version, cancel, progress));
        var main = new MainViewModel(
            HealthSnapshot.Sample, new AppSettings { Shell = shell }, () => { }, Page.Cleanup,
            new StubSecurityReader(), new StubSystemMeter(), session,
            executeClean: (approval, progress, cancel) => engine.Execute(approval, rules, cancel, progress),
            journal: journal, quarantine: quarantine);
        return (main, session, journal, quarantine, journalDir, quarantineDir);
    }

    [Fact]
    public async Task Stage3_mixed_cleanup_and_quarantine_removes_only_planned_files_and_preserves_protected_lookalikes()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b6mix-");
        try
        {
            var oldTemp = WriteSized(temp.FullName, @"local\Temp\old.tmp", 16 * 1024, 0x11);
            var edgeCache = WriteSized(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Cache\data_0", 24 * 1024, 0x22);
            var thumbs = WriteSized(temp.FullName, @"local\Microsoft\Windows\Explorer\thumbcache_32.db", 12 * 1024, 0x33);
            var dump = WriteSized(temp.FullName, @"local\CrashDumps\app.dmp", 8 * 1024, 0x44);
            var npmPkg = WriteSized(temp.FullName, @"local\npm-cache\_cacache\pkg.tgz", 10 * 1024, 0x55);

            // Must-not-match / too-new / protected lookalikes.
            WriteSized(temp.FullName, @"local\Temp\fresh.tmp", 1024, 0x66, DateTime.UtcNow.AddHours(-1));
            WriteSized(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Cookies", 512, 0x77);
            WriteSized(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Login Data", 512, 0x78);
            WriteSized(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Bookmarks", 512, 0x79);
            WriteSized(temp.FullName, @"profile\Documents\WeChat Files\wxid\Msg\MSG0.db", 2048, 0x7A);
            WriteSized(temp.FullName, @"profile\Documents\project\Program.cs", 256, 0x7B);

            var before = DirectoryState.Capture(temp.FullName);
            var originalDump = before[dump];

            var (main, session, _, quarantine, journalDir, quarantineDir) = BuildApp(temp, RuleCatalog.All);
            try
            {
                await session.StartAsync();
                // Low-risk items are pre-ticked; opt into crash dumps (quarantine), leave npm cache unticked.
                main.Workbench.Rows.Single(r => r.Candidate.Id == "windows.crashdumps").IsSelected = true;
                Assert.False(main.Workbench.Rows.Single(r => r.Candidate.Id == "dev.npm.cache").IsSelected);

                main.Workbench.PreviewCommand.Execute(null);
                Assert.True(main.Overlay.IsConfirm && main.Overlay.HasQuarantineWarning);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsFailedResult);

                Assert.True(File.Exists(npmPkg));
                var afterClean = DirectoryState.Capture(temp.FullName);
                DirectoryState.AssertExactDelta(before, afterClean, [oldTemp, edgeCache, thumbs, dump], journalDir, quarantineDir);

                // Restore quarantined dump through HistoryViewModel confirm flow and verify hash & ModifiedUtc.
                var qRow = Assert.Single(main.History.QuarantineItems);
                main.History.RestoreQuarantineCommand.Execute(qRow);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsFailedResult);
                main.Overlay.CloseCommand.Execute(null);
                Assert.Equal(OpenPCManager.App.Loc.Get("History_RestoreOk"), main.History.ActionMessage);
                Assert.Empty(quarantine.List(out var qUnreadable));
                Assert.False(qUnreadable);

                var afterRestore = DirectoryState.Capture(temp.FullName);
                // Restoring creates a new NTFS file record (new FileIdentity), so verify exact delta excluding dump
                // and assert dump's content hash, size and ModifiedUtc separately.
                DirectoryState.AssertExactDelta(before, afterRestore, [oldTemp, edgeCache, thumbs, dump], journalDir, quarantineDir, dump);
                Assert.True(File.Exists(dump));
                Assert.Equal(originalDump.Bytes, afterRestore[dump].Bytes);
                Assert.Equal(originalDump.Sha256, afterRestore[dump].Sha256);
                Assert.Equal(originalDump.ModifiedUtc, afterRestore[dump].ModifiedUtc);
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void Stage3_pcctl_remains_strictly_readonly_and_cannot_approve_or_delete()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b6cli-");
        try
        {
            WriteSized(temp.FullName, @"local\Temp\old.tmp", 8 * 1024, 0x11);
            WriteSized(temp.FullName, @"local\CrashDumps\app.dmp", 4 * 1024, 0x22);
            var folder = FolderFor(temp.FullName);
            var scansDir = Path.Combine(temp.FullName, "scans");
            var store = new SnapshotStore(scansDir, TimeProvider.System, folder);
            var scanner = new Scanner(new FileReader(), folder, TimeProvider.System);
            var output = new StringWriter();
            var runner = new CliRunner(scanner, store, RuleCatalog.All, "tester", "tester", output, TextWriter.Null);

            var before = DirectoryState.Capture(temp.FullName);

            Assert.Equal(CliRunner.Ok, runner.Run(["scan"], TestContext.Current.CancellationToken));
            var scanJson = output.ToString();
            using var doc = System.Text.Json.JsonDocument.Parse(scanJson);
            var scanId = doc.RootElement.GetProperty("scanId").GetString()!;

            output.GetStringBuilder().Clear();
            Assert.Equal(CliRunner.Ok, runner.Run(["plan", "--scan-id", scanId], TestContext.Current.CancellationToken));

            var candidateId = doc.RootElement.GetProperty("candidates")[0].GetProperty("id").GetString()!;
            output.GetStringBuilder().Clear();
            Assert.Equal(CliRunner.Ok, runner.Run(["clean", "inspect", "--scan-id", scanId, "--candidate-id", candidateId], TestContext.Current.CancellationToken));

            Assert.NotEqual(CliRunner.Ok, runner.Run(["clean", "execute", "--scan-id", scanId], TestContext.Current.CancellationToken));
            Assert.NotEqual(CliRunner.Ok, runner.Run(["approve", "--scan-id", scanId], TestContext.Current.CancellationToken));

            var after = DirectoryState.Capture(temp.FullName);
            DirectoryState.AssertExactDelta(before, after, [], scansDir);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ShellMode.Simple)]
    [InlineData(ShellMode.Classic)]
    public async Task Stage3_classic_and_simple_share_same_approval_gate_and_reject_tampering(ShellMode shell)
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b6shell-");
        try
        {
            var oldTemp = WriteSized(temp.FullName, @"local\Temp\a.tmp", 6 * 1024, 0x31);
            var keep = WriteSized(temp.FullName, @"local\Temp\fresh.tmp", 2 * 1024, 0x32, DateTime.UtcNow.AddHours(-1));
            var rules = ScanRules.Default.Where(r => r.Id == "windows.temp").ToArray();
            var before = DirectoryState.Capture(temp.FullName);

            var (main, session, journal, _, journalDir, quarantineDir) = BuildApp(temp, rules, shell);
            try
            {
                await session.StartAsync();
                var snapshot = session.Snapshot!;

                // Tampered plan (modified bytes / wrong id) must be rejected without touching disk.
                var validPlan = ScanPlans.Plan(snapshot, session.Chosen);
                var tampered = validPlan with { ExactBytes = (validPlan.ExactBytes ?? 0) + 123 };
                var gate = new ApprovalGate();
                Assert.True(gate.Propose(validPlan, snapshot));
                Assert.Null(gate.Approve(tampered, snapshot));
                DirectoryState.AssertExactDelta(before, DirectoryState.Capture(temp.FullName), [], journalDir, quarantineDir);

                if (shell == ShellMode.Classic)
                {
                    main.Report.CleanupOnly = true;
                    main.Report.ProcessCommand.Execute(null);
                }
                else
                {
                    main.Workbench.PreviewCommand.Execute(null);
                }

                Assert.True(main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsFailedResult);

                var after = DirectoryState.Capture(temp.FullName);
                DirectoryState.AssertExactDelta(before, after, [oldTemp], journalDir, quarantineDir);
                Assert.True(File.Exists(keep));
                Assert.Single(journal.LoadAll(out var jUnreadable));
                Assert.False(jUnreadable);
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private const string KillTokenEnvVar = "OPENPCMANAGER_KILL_CHILD_TOKEN";

    [Fact]
    public void KillChildWorker()
    {
        var root = Environment.GetEnvironmentVariable(KillEnvVar);
        var token = Environment.GetEnvironmentVariable(KillTokenEnvVar);
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(token))
        {
            return;
        }

        // Only execute inside a freshly tagged throwaway test directory created by the parent test.
        var fullRoot = Path.GetFullPath(root);
        var tokenPath = Path.Combine(fullRoot, ".kill-token");
        if (!Path.GetFileName(fullRoot).StartsWith("openpcmanager-b6kill-", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(tokenPath)
            || !string.Equals(File.ReadAllText(tokenPath).Trim(), token, StringComparison.Ordinal))
        {
            return;
        }

        // Delete token immediately so no second run/process can ever re-enter the worker.
        File.Delete(tokenPath);
        Environment.SetEnvironmentVariable(KillEnvVar, null);
        Environment.SetEnvironmentVariable(KillTokenEnvVar, null);

        var folder = FolderFor(fullRoot);
        var scope = FileCleaner.CreateScope(fullRoot);
        var realCleaner = new FileCleaner();
        var readySignal = Path.Combine(fullRoot, "ready.sig");
        var signaling = new SignalingCleaner(realCleaner, readySignal, pauseOnQuarantineIndex: 2);
        var journal = realCleaner.CreateOperationJournal(Path.Combine(fullRoot, "journal"), scope);
        var quarantine = realCleaner.CreateQuarantineStore(Path.Combine(fullRoot, "quarantine"), TimeProvider.System, scope);
        var rules = ScanRules.Default.Where(r => r.Id is "windows.temp" or "windows.crashdumps").ToArray();
        var snapshot = new Scanner(new FileReader(), folder, TimeProvider.System)
            .Scan(rules, "tester", ScanRules.Version, CancellationToken.None);
        var plan = ScanPlans.Plan(snapshot, new HashSet<string> { "windows.temp", "windows.crashdumps" });
        var gate = new ApprovalGate();
        if (!gate.Propose(plan, snapshot))
        {
            throw new InvalidOperationException("Failed to propose kill-child plan.");
        }

        var approval = gate.Approve(plan, snapshot) ?? throw new InvalidOperationException("Failed to approve kill-child plan.");
        var engine = new CleanupEngine(signaling, folder, journal, quarantine, scope, TimeProvider.System);
        engine.Execute(approval, rules, CancellationToken.None);
    }

    [Fact]
    public void Stage3_real_process_kill_mid_cleanup_recovers_journal_quarantine_and_history()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b6kill-");
        try
        {
            WriteSized(temp.FullName, @"local\Temp\a.tmp", 1024, 0xA1);
            WriteSized(temp.FullName, @"local\Temp\b.tmp", 1024, 0xA2);
            WriteSized(temp.FullName, @"local\Temp\c.tmp", 1024, 0xA3);
            var d1 = WriteSized(temp.FullName, @"local\CrashDumps\d1.dmp", 2048, 0xB1);
            var d2 = WriteSized(temp.FullName, @"local\CrashDumps\d2.dmp", 2048, 0xB2);
            var d3 = WriteSized(temp.FullName, @"local\CrashDumps\d3.dmp", 2048, 0xB3);
            var keep = WriteSized(temp.FullName, @"local\Keep\keep.txt", 512, 0xC1);
            var cookies = WriteSized(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Cookies", 512, 0xC2);

            var before = DirectoryState.Capture(temp.FullName);
            var readySignal = Path.Combine(temp.FullName, "ready.sig");
            var tokenPath = Path.Combine(temp.FullName, ".kill-token");
            var token = Guid.NewGuid().ToString("N");
            File.WriteAllText(tokenPath, token, Encoding.UTF8);
            var journalDir = Path.Combine(temp.FullName, "journal");
            var quarantineDir = Path.Combine(temp.FullName, "quarantine");

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !Path.GetFileNameWithoutExtension(exePath).Equals("OpenPCManager.Tests", StringComparison.OrdinalIgnoreCase))
            {
                exePath = Path.Combine(AppContext.BaseDirectory, "OpenPCManager.Tests.exe");
            }

            var start = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-noLogo");
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add("OpenPCManager.Tests.Stage3AcceptanceTests.KillChildWorker");
            start.Environment[KillEnvVar] = temp.FullName;
            start.Environment[KillTokenEnvVar] = token;

            using var child = Process.Start(start)!;
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(25);
                while (!File.Exists(readySignal) && !child.HasExited && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(50);
                }

                Assert.True(File.Exists(readySignal), "Child worker never reached the in-flight quarantine intent.");
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    Assert.True(child.WaitForExit(5000));
                }
            }

            // Simulate app restart after hard crash.
            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var journal = cleaner.CreateOperationJournal(journalDir, scope);
            var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);

            var ops = journal.LoadAll(out var jUnreadable);
            Assert.False(jUnreadable);
            var op = Assert.Single(ops);
            Assert.Equal(JournalStatus.Interrupted, op.Status);
            Assert.Contains(op.Items, i => i.State == JournalItemState.Deleted);
            Assert.Contains(op.Items, i => i.State == JournalItemState.Quarantined);
            Assert.Single(op.Items, i => i.State == JournalItemState.InProgressInterrupted);
            Assert.True(op.NotStartedFiles >= 1);

            var history = new HistoryViewModel(new OverlayViewModel(), journal, quarantine);
            Assert.False(history.HistoryLoadFailed);
            Assert.False(history.QuarantineLoadFailed);
            Assert.Equal(OpenPCManager.App.Loc.Get("History_StatusInterrupted"), Assert.Single(Assert.Single(history.Days)).Status);
            Assert.Single(history.QuarantineItems);

            // Interrupted, unstarted and keeper files must remain untouched on disk.
            Assert.Equal(before[d2].Sha256, Sha256Of(d2));
            Assert.Equal(before[d3].Sha256, Sha256Of(d3));
            Assert.Equal(before[keep].Sha256, Sha256Of(keep));
            Assert.Equal(before[cookies].Sha256, Sha256Of(cookies));

            // Quarantined file d1.dmp must be recoverable with identical hash.
            var quarantined = Assert.Single(quarantine.List(out var qUnreadable));
            Assert.False(qUnreadable);
            var restored = quarantine.Restore(quarantined.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RestoreStatus.Restored, restored.Status);
            Assert.Equal(before[d1].Sha256, Sha256Of(d1));

            var deletedPaths = op.Items.Where(i => i.State == JournalItemState.Deleted).Select(i => i.Path).Append(d1).ToList();
            // Restoring d1 creates a new NTFS file record, so check d1's hash/size/ModifiedUtc explicitly.
            var afterKillRestore = DirectoryState.Capture(temp.FullName);
            DirectoryState.AssertExactDelta(before, afterKillRestore, deletedPaths, journalDir, quarantineDir, readySignal, d1);
            Assert.Equal(before[d1].Bytes, afterKillRestore[d1].Bytes);
            Assert.Equal(before[d1].Sha256, afterKillRestore[d1].Sha256);
            Assert.Equal(before[d1].ModifiedUtc, afterKillRestore[d1].ModifiedUtc);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private sealed class SignalingCleaner(IFileCleaner inner, string readySignalPath, int pauseOnQuarantineIndex) : IFileCleaner
    {
        private int _quarantineSeen;

        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc) =>
            inner.DeleteVerified(path, expected, maxModifiedUtc);

        public QuarantineFileOutcome QuarantineVerified(
            string path, FileFacts expected, DateTime? maxModifiedUtc,
            string destinationPayloadPath, Action<string, string> onPayloadReady)
        {
            var index = Interlocked.Increment(ref _quarantineSeen);
            if (index == pauseOnQuarantineIndex)
            {
                // Journal intent for this file is already flushed to disk; wait to be killed by parent.
                File.WriteAllText(readySignalPath, "ready", Encoding.UTF8);
                Thread.Sleep(30_000);
            }

            return inner.QuarantineVerified(path, expected, maxModifiedUtc, destinationPayloadPath, onPayloadReady);
        }

        public long? AvailableFreeBytes(string path) => inner.AvailableFreeBytes(path);
    }
}

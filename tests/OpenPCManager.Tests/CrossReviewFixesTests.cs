using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public class CrossReviewFixesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EnvPathEntry_DuplicateCombinedWithProtectedFlags_IsNeverAutoCleaned()
    {
        var flags = new[]
        {
            EnvPathEntryIssue.Duplicate | EnvPathEntryIssue.AccessDenied,
            EnvPathEntryIssue.Duplicate | EnvPathEntryIssue.NetworkPath,
            EnvPathEntryIssue.Duplicate | EnvPathEntryIssue.UnmountedDrive,
            EnvPathEntryIssue.Duplicate | EnvPathEntryIssue.UnexpandedVariable,
            EnvPathEntryIssue.Duplicate | EnvPathEntryIssue.RelativePath,
        };

        foreach (var issue in flags)
        {
            var entry = new EnvPathEntryInfo(0, @"%MY_TOOL%\bin", @"C:\Tools\bin", @"C:\TOOLS\BIN", issue);
            Assert.False(entry.IsSafeAutoCleanCandidate);
        }

        var pureDup = new EnvPathEntryInfo(1, @"C:\Old\bin", @"C:\Old\bin", @"C:\OLD\BIN", EnvPathEntryIssue.Duplicate);
        Assert.True(pureDup.IsSafeAutoCleanCandidate);
    }

    [Fact]
    public void EnvPathDiffLines_DetectsReordering()
    {
        var lines = ToolboxViewModel.BuildEnvPathDiffLines("HKCU", @"C:\A;C:\B", @"C:\B;C:\A");
        Assert.True(lines.Count > 1);
    }

    [Fact]
    public void UserEnvPathEngine_RejectsStaleOriginalRawHash()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-env-hash-");
        try
        {
            var backup = Path.Combine(temp.FullName, "user-path.json");
            var current = @"C:\Windows\System32;C:\OtherInstaller";
            var mgr = new EnvPathManager(
                readPath: _ => current,
                writePath: (_, val) => current = val);
            var engine = new UserEnvPathEngine(mgr, val => current = val, () => current, backup);
            var gate = new ApprovalGate();

            var staleHash = UserEnvPathEngine.ComputeRawHash(@"C:\Windows\System32");
            var req = new UserEnvPathChangeRequest(@"C:\Windows\System32;C:\NewTool", null, "test", staleHash);
            Assert.True(gate.ProposeUserEnvPathChange(req));
            var approval = gate.ApproveUserEnvPathChange(req);
            Assert.NotNull(approval);

            var res = engine.Execute(approval!);
            Assert.False(res.Succeeded);
            Assert.Equal(@"C:\Windows\System32;C:\OtherInstaller", current);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void HostsEditorManager_RestoreSnapshot_BlocksActiveUnparsedLines()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-hosts-unparsed-");
        try
        {
            var hosts = Path.Combine(temp.FullName, "hosts");
            var snaps = Path.Combine(temp.FullName, "snaps");
            File.WriteAllText(hosts, "this_is_not_valid_hosts_syntax\r\n");

            var mgr = new HostsEditorManager(hosts, snaps);
            var created = mgr.CreateSnapshot();
            Assert.True(created.Succeeded);
            Assert.NotNull(created.Snapshot);

            File.WriteAllText(hosts, "127.0.0.1 localhost\r\n");
            var blocked = mgr.RestoreSnapshot(created.Snapshot!.SnapshotId, createBackupBeforeRestore: true, allowCriticalDomains: false);
            Assert.False(blocked.Succeeded);
            Assert.Contains("blocked", blocked.Error ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Equal("127.0.0.1 localhost\r\n", File.ReadAllText(hosts));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void BoundedStorageScanner_AccessDeniedIsUnreadable_AndSharedBytesCreditBothApps()
    {
        var sharedId = new FileIdentity(7, 0, 42);
        var fs = new TestStorageFs(
            allowed: [@"C:\Apps\A", @"C:\Apps\B", @"C:\Apps\Locked"],
            denied: [@"C:\Apps\Locked"]);
        fs.AddFile(@"C:\Apps\A", "a.bin", 1000, new FileIdentity(7, 0, 1));
        fs.AddFile(@"C:\Apps\A", "shared.dll", 500, sharedId);
        fs.AddFile(@"C:\Apps\B", "b.bin", 2000, new FileIdentity(7, 0, 2));
        fs.AddFile(@"C:\Apps\B", "shared.dll", 500, sharedId);

        var apps = new List<AppCatalogItem>
        {
            new("A", "a", "AppA", "Pub", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, null, @"C:\Apps\A", null, null, null, false),
            new("B", "b", "AppB", "Pub", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, null, @"C:\Apps\B", null, null, null, false),
            new("L", "l", "Locked", "Pub", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, null, @"C:\Apps\Locked", null, null, null, false),
        };
        var policy = AppStoragePathPolicy.CreateDefault(
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData",
            @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\Windows");
        var plan = AppStorageCorrelator.BuildPlan(apps, new(@"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\ProgramData"), policy, fs);

        var snap = new BoundedStorageScanner(fs, new AppStorageScanBudget(MaxConcurrency: 1)).Scan(plan, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(3500, snap.TotalMeasuredBytes);
        Assert.Equal(500, snap.TotalSharedBytes);
        Assert.Equal(500, snap.Apps.First(a => a.InstanceKey == "A").SharedBytes);
        Assert.Equal(500, snap.Apps.First(a => a.InstanceKey == "B").SharedBytes);

        var locked = snap.Apps.First(a => a.InstanceKey == "L");
        Assert.Equal(ScanCoverage.Unreadable, locked.Coverage);
        Assert.Equal(SizeMeasurementKind.Unknown, locked.Install.Kind);
    }

    [Fact]
    public void SpaceSnapshotStore_ToleratesNullDirectories_AndDedupsIdenticalScan()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-space-null-");
        try
        {
            var path = Path.Combine(temp.FullName, "snapshots.json");
            File.WriteAllText(path, "[{\"Id\":\"s1\",\"RootPath\":\"C:\\\\\",\"CapturedAtUtc\":\"2026-12-29T00:00:00Z\",\"TotalBytes\":100,\"TotalFiles\":1,\"TotalFolders\":1,\"Directories\":null}]");
            var store = new SpaceSnapshotStore(path);
            var loaded = store.LoadAll();
            Assert.Single(loaded);
            Assert.Empty(loaded[0].Directories);

            var snap = new SpaceHistorySnapshot("s2", @"C:\", Now, 500, 10, 2, []);
            Assert.True(store.SaveSnapshot(snap));
            Assert.True(store.SaveSnapshot(snap with { Id = "s3" }));
            Assert.Equal(2, store.LoadAll().Count); // s1 + s2 (s3 skipped as duplicate!)
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void WinGetIgnoreStore_TrimsBeforeDeduplicating()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-wg-trim-");
        try
        {
            var store = new WinGetIgnoreStore(Path.Combine(temp.FullName, "ignored.json"));
            Assert.True(store.Add("Git.Git", "2.46.0"));
            Assert.True(store.Add("  Git.Git  ", " 2.46.0 "));
            Assert.Single(store.Load());
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private sealed class TestStorageFs(IEnumerable<string> allowed, IEnumerable<string> denied) : IStorageFileSystem
    {
        private readonly HashSet<string> _allowed = new(allowed.Select(AppStoragePathPolicy.NormalizePath), StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _denied = new(denied.Select(AppStoragePathPolicy.NormalizePath), StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SafeDirEntry>> _children = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string dir, string name, long bytes, FileIdentity id)
        {
            var norm = AppStoragePathPolicy.NormalizePath(dir);
            if (!_children.TryGetValue(norm, out var list))
            {
                list = [];
                _children[norm] = list;
            }

            list.Add(new SafeDirEntry(Path.Combine(norm, name), name, false, false, false, bytes, id));
        }

        public bool IsAllowedLocalVolume(string path) => true;
        public bool DirectoryExistsSafe(string path) => _allowed.Contains(AppStoragePathPolicy.NormalizePath(path));
        public bool TryCanonicalizeSafeDirectory(string path, out string canonical)
        {
            canonical = AppStoragePathPolicy.NormalizePath(path);
            return _allowed.Contains(canonical);
        }

        public DirEnumerationResult EnumerateChildrenSafe(string canonicalDir, int maxEntries, CancellationToken cancel)
        {
            var norm = AppStoragePathPolicy.NormalizePath(canonicalDir);
            if (_denied.Contains(norm))
            {
                return new DirEnumerationResult([], AccessDenied: true, Truncated: false);
            }

            var list = _children.TryGetValue(norm, out var entries) ? entries : [];
            return new DirEnumerationResult(list.Take(maxEntries).ToList(), false, list.Count > maxEntries);
        }
    }
}

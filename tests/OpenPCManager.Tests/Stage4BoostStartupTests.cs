using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 4 Milestone 1 unit tests for Boost (graceful process close) and Startup (reversible
/// current-user disable/restore). Strictly uses in-memory fakes and throwaway temp folders:
/// zero writes to this host's real Registry, Task Scheduler, or running processes.
/// </summary>
public sealed class Stage4BoostStartupTests
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeProcessReader(IReadOnlyList<ProcessInstance> items) : IProcessReader
    {
        public IReadOnlyList<ProcessInstance> ListCurrentUserProcesses() => items;
    }

    private sealed class FakeProcessCloser(Func<ProcessInstance, ProcessCloseStatus> handler) : IProcessCloser
    {
        public List<int> CalledPids { get; } = [];
        public ProcessCloseStatus CloseGracefully(ProcessInstance instance, TimeSpan timeout, CancellationToken cancel = default)
        {
            CalledPids.Add(instance.Pid);
            return handler(instance);
        }
    }

    private sealed class FakeStartupBackend : IStartupReader, IStartupWriter
    {
        public List<StartupEntry> Entries { get; } = [];
        public Dictionary<(StartupSourceKind, string), byte[]> Approved { get; } = [];
        public Dictionary<string, bool> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int WriteCalls { get; set; }
        public bool FailNextVerify { get; set; }

        public IReadOnlyList<StartupEntry> ListAll() => Entries;

        public bool TryReadApprovedBytes(StartupSourceKind source, string valueName, out byte[]? priorBytes)
        {
            if (FailNextVerify)
            {
                priorBytes = null;
                return false;
            }

            if (Approved.TryGetValue((source, valueName), out var bytes))
            {
                priorBytes = [.. bytes];
                return true;
            }

            priorBytes = null;
            return false;
        }

        public void WriteApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes)
        {
            WriteCalls++;
            if (bytes is null)
            {
                Approved.Remove((source, valueName));
            }
            else
            {
                Approved[(source, valueName)] = [.. bytes];
            }

            var match = Entries.FindIndex(e => e.Source == source && e.ValueName == valueName);
            if (match >= 0)
            {
                Entries[match] = Entries[match] with { State = StartupPolicy.ParseApprovedState(bytes) };
            }
        }

        public bool TryReadTaskEnabled(string taskPath, out bool enabled)
        {
            if (FailNextVerify)
            {
                enabled = false;
                return false;
            }

            return Tasks.TryGetValue(taskPath, out enabled);
        }

        public void WriteTaskEnabled(string taskPath, bool enabled)
        {
            WriteCalls++;
            Tasks[taskPath] = enabled;
            var match = Entries.FindIndex(e => string.Equals(e.TaskPath, taskPath, StringComparison.OrdinalIgnoreCase));
            if (match >= 0)
            {
                Entries[match] = Entries[match] with { State = enabled ? StartupEntryState.Enabled : StartupEntryState.Disabled };
            }
        }
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    [Fact]
    public void ProcessPolicy_protects_system_security_shell_self_and_ancestors()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var ancestors = new HashSet<int> { 900 };

        Assert.True(ProcessPolicy.IsProtected("System", "", 4, 1000, ancestors));
        Assert.True(ProcessPolicy.IsProtected("explorer.exe", Path.Combine(winDir, "explorer.exe"), 200, 1000, ancestors));
        Assert.True(ProcessPolicy.IsProtected("MsMpEng.exe", @"C:\ProgramData\Microsoft\Windows Defender\MsMpEng.exe", 300, 1000, ancestors));
        Assert.True(ProcessPolicy.IsProtected("openPCManager.exe", @"C:\Apps\openPCManager.exe", 1000, 1000, ancestors));
        Assert.True(ProcessPolicy.IsProtected("cmd.exe", @"C:\Apps\cmd.exe", 900, 1000, ancestors));
        Assert.True(ProcessPolicy.IsProtected("custom.exe", Path.Combine(winDir, @"System32\custom.exe"), 400, 1000, ancestors));
        Assert.False(ProcessPolicy.IsProtected("MyApp.exe", @"C:\Apps\MyApp\MyApp.exe", 1500, 1000, ancestors));

        var now = DateTime.UtcNow;
        var groups = ProcessPolicy.GroupUserApps(
        [
            new(4, now, "System", "", 100_000_000, false),
            new(900, now, "cmd.exe", @"C:\Apps\cmd.exe", 50_000_000, true),
            new(2001, now, "MyApp.exe", @"C:\Apps\MyApp\MyApp.exe", 30_000_000, false),
            new(2002, now, "MyApp.exe", @"C:\Apps\MyApp\MyApp.exe", 20_000_000, true),
            new(3001, now, "Tiny.exe", @"C:\Apps\Tiny\Tiny.exe", 1024, false),
        ], 1000, ancestors);

        var single = Assert.Single(groups);
        Assert.Equal("MyApp", single.DisplayName);
        Assert.Equal(2, single.ProcessCount);
        Assert.Equal(50_000_000, single.TotalWorkingSetBytes);
    }

    [Fact]
    public void BoostEngine_enforces_capability_single_use_expiry_and_reports_honest_results()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
        var start = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
        var instA = new ProcessInstance(2101, start, "ChatApp.exe", @"C:\Apps\Chat\ChatApp.exe", 40_000_000, true);
        var instB = new ProcessInstance(2102, start, "EditorApp.exe", @"C:\Apps\Editor\EditorApp.exe", 60_000_000, true);
        var groups = ProcessPolicy.GroupUserApps([instA, instB], 1000);
        var targets = new[]
        {
            new ProcessTarget(instA.Pid, instA.StartTimeUtc, instA.ImageName, instA.ExecutablePath),
            new ProcessTarget(instB.Pid, instB.StartTimeUtc, instB.ImageName, instB.ExecutablePath),
        };

        var gate = new ApprovalGate(clock, TimeSpan.FromMinutes(5));
        // Mismatched targets cannot mint capability.
        Assert.True(gate.ProposeProcessClose(targets));
        Assert.Null(gate.ApproveProcessClose([targets[0]]));

        // Expired proposal cannot mint capability.
        Assert.True(gate.ProposeProcessClose(targets));
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Null(gate.ApproveProcessClose(targets));

        // Valid execution closes instA, leaves instB StillRunning, sums freed bytes honestly.
        Assert.True(gate.ProposeProcessClose(targets));
        var approval = gate.ApproveProcessClose(targets)!;
        var closer = new FakeProcessCloser(i => i.Pid == 2101 ? ProcessCloseStatus.Closed : ProcessCloseStatus.StillRunning);
        var engine = new BoostEngine(closer, 1000, null, clock);
        var summary = engine.Execute(approval, groups, TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.ClosedGroups);
        Assert.Equal(1, summary.StillRunningGroups);
        Assert.Equal(40_000_000, summary.EstimatedFreedBytes);
        Assert.Throws<InvalidOperationException>(() => engine.Execute(approval, groups, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void StartupEngine_backs_up_disables_and_restores_registry_folder_and_task_entries()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-st4-bak-");
        try
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
            var backend = new FakeStartupBackend();

            var runId = StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "MyTool");
            var runPriorId = StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "PriorTool");
            var folderId = StartupPolicy.MakeId(StartupSourceKind.StartupFolderCurrentUser, @"%Startup%", "Notes.lnk");
            var taskId = StartupPolicy.MakeId(StartupSourceKind.ScheduledTaskCurrentUser, @"\", "UserSync");
            var machineId = StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "MachineAgent");
            var defenderId = StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "SecurityHealth");

            var priorBytes = new byte[] { 0x06, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 };
            backend.Approved[(StartupSourceKind.RegistryCurrentUserRun, "PriorTool")] = priorBytes;
            backend.Tasks[@"\UserSync"] = true;
            backend.Entries.AddRange(
            [
                new(runId, "MyTool", @"C:\Apps\MyTool.exe", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"HKCU\Run", "MyTool"),
                new(runPriorId, "PriorTool", @"C:\Apps\Prior.exe", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"HKCU\Run", "PriorTool"),
                new(folderId, "Notes", @"C:\Startup\Notes.lnk", StartupSourceKind.StartupFolderCurrentUser, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"%Startup%", "Notes.lnk"),
                new(taskId, "UserSync", @"\UserSync", StartupSourceKind.ScheduledTaskCurrentUser, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"\", "UserSync", @"\UserSync"),
                new(machineId, "MachineAgent", @"C:\Apps\Agent.exe", StartupSourceKind.RegistryMachineRun, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"HKLM\Run", "MachineAgent"),
                new(defenderId, "SecurityHealth", @"C:\Windows\SecurityHealthSystray.exe", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, StartupEntryState.Enabled, true, false, @"HKCU\Run", "SecurityHealth"),
            ]);

            var backups = new StartupBackupStore(Path.Combine(temp.FullName, "startup-backups"));
            var engine = new StartupEngine(backend, backend, backups, clock);
            var gate = new ApprovalGate(clock);

            var disableReqs = new[]
            {
                new StartupChangeRequest(runId, StartupEntryState.Disabled),
                new StartupChangeRequest(runPriorId, StartupEntryState.Disabled),
                new StartupChangeRequest(folderId, StartupEntryState.Disabled),
                new StartupChangeRequest(taskId, StartupEntryState.Disabled),
                new StartupChangeRequest(machineId, StartupEntryState.Disabled),
                new StartupChangeRequest(defenderId, StartupEntryState.Disabled),
            };
            Assert.True(gate.ProposeStartupChange(disableReqs));
            var disableCap = gate.ApproveStartupChange(disableReqs)!;
            var disabledSummary = engine.Execute(disableCap, TestContext.Current.CancellationToken);

            Assert.Equal(4, disabledSummary.SucceededCount);
            Assert.Equal(2, disabledSummary.SkippedCount);
            Assert.Equal(0, disabledSummary.FailedCount);
            Assert.Equal(StartupEntryState.Disabled, StartupPolicy.ParseApprovedState(backend.Approved[(StartupSourceKind.RegistryCurrentUserRun, "MyTool")]));
            Assert.False(backend.Tasks[@"\UserSync"]);
            Assert.Throws<InvalidOperationException>(() => engine.Execute(disableCap, TestContext.Current.CancellationToken));

            // Restore exact original state: MyTool value removed, PriorTool bytes restored verbatim, Task re-enabled.
            var restoreReqs = new[]
            {
                new StartupChangeRequest(runId, StartupEntryState.Enabled),
                new StartupChangeRequest(runPriorId, StartupEntryState.Enabled),
                new StartupChangeRequest(folderId, StartupEntryState.Enabled),
                new StartupChangeRequest(taskId, StartupEntryState.Enabled),
            };
            Assert.True(gate.ProposeStartupChange(restoreReqs));
            var restoreCap = gate.ApproveStartupChange(restoreReqs)!;
            var restoredSummary = engine.Execute(restoreCap, TestContext.Current.CancellationToken);

            Assert.Equal(4, restoredSummary.SucceededCount);
            Assert.All(restoredSummary.Results, r => Assert.Equal(StartupChangeStatus.Restored, r.Status));
            Assert.False(backend.Approved.ContainsKey((StartupSourceKind.RegistryCurrentUserRun, "MyTool")));
            Assert.Equal(priorBytes, backend.Approved[(StartupSourceKind.RegistryCurrentUserRun, "PriorTool")]);
            Assert.False(backend.Approved.ContainsKey((StartupSourceKind.StartupFolderCurrentUser, "Notes.lnk")));
            Assert.True(backend.Tasks[@"\UserSync"]);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void StartupEngine_aborts_write_when_backup_fails()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-st4-bakfail-");
        try
        {
            // Place a regular file where the backup directory must be so SaveOriginalIfAbsent fails with IOException.
            var blockingFile = Path.Combine(temp.FullName, "not-a-dir");
            File.WriteAllText(blockingFile, "block");
            var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
            var backend = new FakeStartupBackend();
            var id = StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "MyTool");
            backend.Entries.Add(new(id, "MyTool", @"C:\Apps\MyTool.exe", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"HKCU\Run", "MyTool"));

            var backups = new StartupBackupStore(blockingFile);
            var engine = new StartupEngine(backend, backend, backups, clock);
            var gate = new ApprovalGate(clock);
            var reqs = new[] { new StartupChangeRequest(id, StartupEntryState.Disabled) };
            Assert.True(gate.ProposeStartupChange(reqs));
            var summary = engine.Execute(gate.ApproveStartupChange(reqs)!, TestContext.Current.CancellationToken);

            Assert.Equal(0, backend.WriteCalls);
            Assert.Equal(StartupChangeStatus.BackupFailed, Assert.Single(summary.Results).Status);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Boost_startup_and_wizard_real_modes_flow_through_approval_gate()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-st4-vm-");
        try
        {
            var local = Directory.CreateDirectory(Path.Combine(temp.FullName, "local")).FullName;
            var oldTemp = Path.Combine(local, @"Temp\old.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(oldTemp)!);
            File.WriteAllBytes(oldTemp, new byte[4096]);
            File.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddDays(-3));
            Func<string, string?> folder = token => token.Equals("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase) ? local : Path.Combine(temp.FullName, token.Trim('%'));

            var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
            var start = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
            var procReader = new FakeProcessReader([new(2500, start, "Music.exe", @"C:\Apps\Music.exe", 25_000_000, true)]);
            var procCloser = new FakeProcessCloser(_ => ProcessCloseStatus.Closed);
            var boostEngine = new BoostEngine(procCloser, 1000, null, TimeProvider.System);

            var backend = new FakeStartupBackend();
            var stId = StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "HelperApp");
            backend.Entries.Add(new(stId, "HelperApp", @"C:\Apps\HelperApp.exe", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, StartupEntryState.Enabled, false, false, @"HKCU\Run", "HelperApp"));
            var backups = new StartupBackupStore(Path.Combine(temp.FullName, "startup-backups"));
            var startupEngine = new StartupEngine(backend, backend, backups, TimeProvider.System);

            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var journal = cleaner.CreateOperationJournal(Path.Combine(temp.FullName, "journal"), scope);
            var quarantine = cleaner.CreateQuarantineStore(Path.Combine(temp.FullName, "quarantine"), TimeProvider.System, scope);
            var cleanEngine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System, Risk.Low);
            var scan = new ScanSession((p, c) => new Scanner(new FileReader(), folder, TimeProvider.System).Scan(RuleCatalog.All, "tester", ScanRules.Version, c, p));

            var main = new MainViewModel(
                HealthSnapshot.Sample, new AppSettings { Shell = ShellMode.Simple }, () => { }, Page.Boost,
                new StubSecurityReader(), new StubSystemMeter(), scan,
                executeClean: (a, p, c) => cleanEngine.Execute(a, RuleCatalog.All, c, p),
                journal: journal, quarantine: quarantine, maxExecutableRisk: Risk.Low, isTestRoot: false,
                processReader: procReader,
                executeProcessClose: (a, g, c, p) => boostEngine.Execute(a, g, c, p),
                startupReader: backend,
                executeStartup: (a, c) => startupEngine.Execute(a, c));
            try
            {
                // Boost real flow through OverlayViewModel.
                var bRow = Assert.Single(main.Boost.Rows);
                bRow.IsChecked = true;
                main.Boost.ApplyCommand.Execute(null);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult);
                main.Overlay.CloseCommand.Execute(null);
                Assert.Equal([2500], procCloser.CalledPids);

                // Startup disable + restore flow through OverlayViewModel.
                var sRow = Assert.Single(main.Startup.Suggested);
                sRow.IsChecked = true;
                main.Startup.ApplyCommand.Execute(null);
                Assert.True(main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                main.Overlay.CloseCommand.Execute(null);
                var dRow = Assert.Single(main.Startup.Disabled);
                main.Startup.RestoreCommand.Execute(dRow);
                Assert.True(main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                main.Overlay.CloseCommand.Execute(null);
                Assert.Single(main.Startup.Suggested);
                Assert.Empty(main.Startup.Disabled);

                // Wizard real flow: scan -> clean low-risk -> disable startup -> Done.
                await main.Wizard.StartCommand.ExecuteAsync(null);
                Assert.Equal(1, main.Wizard.Step);
                await main.Wizard.CleanCommand.ExecuteAsync(null);
                Assert.False(File.Exists(oldTemp));
                Assert.Equal(2, main.Wizard.Step);
                Assert.Single(main.Wizard.StartupRows).IsChecked = true;
                await main.Wizard.DisableCommand.ExecuteAsync(null);
                Assert.Equal(3, main.Wizard.Step);
                Assert.Equal(Loc.Format("Wizard_DoneText", Text.Size(4096), 1), main.Wizard.DoneText);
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
}

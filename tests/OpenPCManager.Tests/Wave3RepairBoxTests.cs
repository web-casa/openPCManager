using System.Diagnostics;
using System.Text;
using OpenPCManager.Core.Repair;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3RepairBoxTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave3-wy-");

    public void Dispose()
    {
        try
        {
            if (_tempDir.Exists)
            {
                _tempDir.Delete(recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    // -------------------------------------------------------------------------
    // 1. RepairBoxCatalog validation
    // -------------------------------------------------------------------------

    [Fact]
    public void Catalog_ContainsAllSevenAllowListedActionsWithValidMetadata()
    {
        Assert.Equal(7, RepairBoxCatalog.All.Count);
        var ids = RepairBoxCatalog.All.Select(d => d.Id).ToHashSet();
        Assert.Equal(Enum.GetValues<RepairActionId>().ToHashSet(), ids);

        foreach (var descriptor in RepairBoxCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(descriptor.TitleKey));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.DescriptionKey));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.ImpactKey));
            Assert.True(descriptor.TimeoutSeconds > 0);
            Assert.Same(descriptor, RepairBoxCatalog.Get(descriptor.Id));
        }

        Assert.False(RepairBoxCatalog.Get(RepairActionId.RebuildIconCache).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.DismCheckHealth).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.DismRestoreHealth).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.SfcScanNow).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.RebuildFontCache).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.ResetPrintSpooler).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.ResetWinsockIp).RequiresElevation);
        Assert.True(RepairBoxCatalog.Get(RepairActionId.ResetWinsockIp).RebootAdvised);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(8)]
    [InlineData(999)]
    public void Catalog_RejectsUndefinedRepairActionIds(int rawId)
    {
        var invalid = (RepairActionId)rawId;
        Assert.False(RepairBoxCatalog.IsValidAction(invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => RepairBoxCatalog.Get(invalid));
    }

    // -------------------------------------------------------------------------
    // 2. Output decoding & DISM / SFC EN + zh-Hans parsers
    // -------------------------------------------------------------------------

    [Fact]
    public void DecodeCommandOutput_HandlesUtf16LeBomAndBomLessAndUtf8()
    {
        const string sample = "Windows Resource Protection did not find any integrity violations.";

        var utf16LeWithBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(sample)).ToArray();
        Assert.Equal(sample, RepairBoxCatalog.DecodeCommandOutput(utf16LeWithBom));

        // sfc.exe frequently emits UTF-16LE without a BOM.
        var utf16LeNoBom = Encoding.Unicode.GetBytes(sample);
        Assert.Equal(sample, RepairBoxCatalog.DecodeCommandOutput(utf16LeNoBom));

        var utf16BeWithBom = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(sample)).ToArray();
        Assert.Equal(sample, RepairBoxCatalog.DecodeCommandOutput(utf16BeWithBom));

        var utf8WithBom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("未找到任何完整性冲突。")).ToArray();
        Assert.Equal("未找到任何完整性冲突。", RepairBoxCatalog.DecodeCommandOutput(utf8WithBom));

        var utf8Plain = Encoding.UTF8.GetBytes("未检测到组件存储损坏。");
        Assert.Equal("未检测到组件存储损坏。", RepairBoxCatalog.DecodeCommandOutput(utf8Plain));

        Assert.Equal("abc", RepairBoxCatalog.NormalizeOutput("a\0b\0c\0"));
        Assert.Equal(string.Empty, RepairBoxCatalog.DecodeCommandOutput([]));
    }

    [Fact]
    public void BuildOutputTail_TrimsAndBoundsToSuffix()
    {
        Assert.Equal("world", RepairBoxCatalog.BuildOutputTail("hello world  \r\n", 5));
        Assert.Equal("hi", RepairBoxCatalog.BuildOutputTail("  hi  ", 100));
        Assert.Equal(string.Empty, RepairBoxCatalog.BuildOutputTail("hello", 0));
    }

    [Theory]
    [InlineData(0, "No component store corruption detected.", DismHealthState.Healthy, false)]
    [InlineData(0, "未检测到组件存储损坏。", DismHealthState.Healthy, false)]
    [InlineData(0, "The component store is repairable.", DismHealthState.Repairable, false)]
    [InlineData(0, "组件存储可以修复。", DismHealthState.Repairable, false)]
    [InlineData(0, "The restore operation completed successfully.", DismHealthState.Repaired, false)]
    [InlineData(0, "还原操作已成功完成。", DismHealthState.Repaired, false)]
    [InlineData(3010, "The restore operation completed successfully.", DismHealthState.RebootRequired, true)]
    [InlineData(0, "The restore operation completed successfully. Restart the computer to complete the operation.", DismHealthState.RebootRequired, true)]
    [InlineData(0, "还原操作已成功完成。需要重新启动计算机。", DismHealthState.RebootRequired, true)]
    [InlineData(0, "The component store is not repairable.", DismHealthState.Corrupt, false)]
    [InlineData(0, "组件存储不可修复。", DismHealthState.Corrupt, false)]
    [InlineData(unchecked((int)0x800f081f), "Error: 0x800f081f The source files could not be found.", DismHealthState.Failed, false)]
    [InlineData(0, "Completed with unrecognized text.", DismHealthState.Unknown, false)]
    public void ParseDismOutput_ParsesEnglishAndChineseResults(
        int exitCode,
        string output,
        DismHealthState expectedState,
        bool expectedReboot)
    {
        var result = RepairBoxCatalog.ParseDismOutput(exitCode, output, isRestore: true);
        Assert.Equal(expectedState, result.State);
        Assert.Equal(expectedReboot, result.RebootAdvised);
        Assert.False(string.IsNullOrWhiteSpace(result.Summary));
    }

    [Theory]
    [InlineData(0, "Windows Resource Protection did not find any integrity violations.", SfcHealthState.NoViolations, false)]
    [InlineData(0, "Windows 资源保护未找到任何完整性冲突。", SfcHealthState.NoViolations, false)]
    [InlineData(0, "Windows Resource Protection found corrupt files and successfully repaired them.", SfcHealthState.Repaired, false)]
    [InlineData(0, "Windows 资源保护找到了损坏文件并成功修复了它们。", SfcHealthState.Repaired, false)]
    [InlineData(0, "Windows Resource Protection found corrupt files and successfully repaired them. Restart is required.", SfcHealthState.PendingReboot, true)]
    [InlineData(0, "Windows Resource Protection found corrupt files but was unable to fix some of them.", SfcHealthState.Unrepairable, false)]
    [InlineData(0, "Windows 资源保护找到了损坏文件但无法修复其中的某些文件。", SfcHealthState.Unrepairable, false)]
    [InlineData(0, "There is a system repair pending which requires reboot to complete.", SfcHealthState.PendingReboot, true)]
    [InlineData(0, "有等待进行的系统修复，需要重新启动才能完成。", SfcHealthState.PendingReboot, true)]
    [InlineData(0, "Windows Resource Protection could not perform the requested operation.", SfcHealthState.Failed, false)]
    [InlineData(0, "Windows 资源保护无法执行请求的操作。", SfcHealthState.Failed, false)]
    [InlineData(3010, "Completed.", SfcHealthState.PendingReboot, true)]
    [InlineData(1, "Unexpected failure.", SfcHealthState.Failed, false)]
    public void ParseSfcOutput_ParsesEnglishAndChineseResults(
        int exitCode,
        string output,
        SfcHealthState expectedState,
        bool expectedReboot)
    {
        var result = RepairBoxCatalog.ParseSfcOutput(exitCode, output);
        Assert.Equal(expectedState, result.State);
        Assert.Equal(expectedReboot, result.RebootAdvised);
        Assert.False(string.IsNullOrWhiteSpace(result.Summary));
    }

    // -------------------------------------------------------------------------
    // 3. Fake command runner execution, allow-list enforcement, timeout & cancel
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Executor_RejectsUndefinedActionWithoutInvokingRunnerOrServices()
    {
        var runner = new FakeCommandRunner();
        var services = new FakeServiceController();
        var executor = new WindowsRepairExecutor(runner, services, CreateTestPaths());

        var result = await executor.ExecuteAsync((RepairActionId)42, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Rejected, result.Status);
        Assert.Empty(runner.Calls);
        Assert.Empty(services.Events);
    }

    [Fact]
    public async Task Executor_DismCheckAndRestoreAndSfc_PassExactSystem32PathsAndArguments()
    {
        var paths = CreateTestPaths();
        var runner = new FakeCommandRunner(
            new RepairCommandOutput(0, "No component store corruption detected.", string.Empty),
            new RepairCommandOutput(3010, "还原操作已成功完成。", string.Empty),
            new RepairCommandOutput(0, "Windows Resource Protection found corrupt files and successfully repaired them.", string.Empty));
        var executor = new WindowsRepairExecutor(runner, new FakeServiceController(), paths);

        var check = await executor.ExecuteAsync(RepairActionId.DismCheckHealth, TestContext.Current.CancellationToken);
        var restore = await executor.ExecuteAsync(RepairActionId.DismRestoreHealth, TestContext.Current.CancellationToken);
        var sfc = await executor.ExecuteAsync(RepairActionId.SfcScanNow, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Succeeded, check.Status);
        Assert.False(check.RebootAdvised);

        Assert.Equal(RepairExecutionStatus.RebootRequired, restore.Status);
        Assert.True(restore.RebootAdvised);

        Assert.Equal(RepairExecutionStatus.Succeeded, sfc.Status);

        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal(Path.Combine(paths.SystemDirectory, "dism.exe"), runner.Calls[0].FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/CheckHealth"], runner.Calls[0].Arguments);

        Assert.Equal(Path.Combine(paths.SystemDirectory, "dism.exe"), runner.Calls[1].FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/RestoreHealth", "/NoRestart"], runner.Calls[1].Arguments);

        Assert.Equal(Path.Combine(paths.SystemDirectory, "sfc.exe"), runner.Calls[2].FileName);
        Assert.Equal(["/scannow"], runner.Calls[2].Arguments);
    }

    [Fact]
    public async Task Executor_ResetWinsockIp_RunsBothNetshCommandsAndMarksRebootAdvised()
    {
        var paths = CreateTestPaths();
        var runner = new FakeCommandRunner(
            new RepairCommandOutput(0, "Successfully reset the Winsock Catalog.", string.Empty),
            new RepairCommandOutput(0, "Resetting, OK!", string.Empty));
        var executor = new WindowsRepairExecutor(runner, new FakeServiceController(), paths);

        var result = await executor.ExecuteAsync(RepairActionId.ResetWinsockIp, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.RebootRequired, result.Status);
        Assert.True(result.RebootAdvised);
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(Path.Combine(paths.SystemDirectory, "netsh.exe"), runner.Calls[0].FileName);
        Assert.Equal(["winsock", "reset"], runner.Calls[0].Arguments);
        Assert.Equal(Path.Combine(paths.SystemDirectory, "netsh.exe"), runner.Calls[1].FileName);
        Assert.Equal(["int", "ip", "reset"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task Executor_ResetWinsockIp_ReturnsFailedWithRebootAdvisedWhenSecondStepFails()
    {
        var paths = CreateTestPaths();
        var runner = new FakeCommandRunner(
            new RepairCommandOutput(0, "Winsock reset OK.", string.Empty),
            new RepairCommandOutput(1, string.Empty, "Access denied."));
        var executor = new WindowsRepairExecutor(runner, new FakeServiceController(), paths);

        var result = await executor.ExecuteAsync(RepairActionId.ResetWinsockIp, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Failed, result.Status);
        Assert.True(result.RebootAdvised);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task Executor_MapsTimedOutAndCancelledAndStartupFailure()
    {
        var paths = CreateTestPaths();
        var runner = new FakeCommandRunner(
            new RepairCommandOutput(-1, string.Empty, string.Empty, TimedOut: true, Error: "dism.exe timed out."),
            new RepairCommandOutput(-1, string.Empty, string.Empty, Cancelled: true, Error: "Cancelled."),
            new RepairCommandOutput(-1, string.Empty, string.Empty, Error: "sfc.exe is unavailable."));
        var executor = new WindowsRepairExecutor(runner, new FakeServiceController(), paths);

        var timedOut = await executor.ExecuteAsync(RepairActionId.DismCheckHealth, TestContext.Current.CancellationToken);
        var cancelled = await executor.ExecuteAsync(RepairActionId.DismRestoreHealth, TestContext.Current.CancellationToken);
        var failed = await executor.ExecuteAsync(RepairActionId.SfcScanNow, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.TimedOut, timedOut.Status);
        Assert.Equal(RepairExecutionStatus.Cancelled, cancelled.Status);
        Assert.Equal(RepairExecutionStatus.Failed, failed.Status);
    }

    [Fact]
    public async Task Executor_PreCancelledToken_ReturnsCancelledWithoutCallingRunner()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var runner = new FakeCommandRunner();
        var executor = new WindowsRepairExecutor(runner, new FakeServiceController(), CreateTestPaths());

        var result = await executor.ExecuteAsync(RepairActionId.DismCheckHealth, cts.Token);

        Assert.Equal(RepairExecutionStatus.Cancelled, result.Status);
        Assert.Empty(runner.Calls);
    }

    // -------------------------------------------------------------------------
    // 4. Temp-dir cache & SCM safety tests (zero host mutations)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task RebuildIconCache_RemovesMatchingFilesKeepsUnrelatedAndParentDirAndSkipsSymlinks()
    {
        var paths = CreateTestPaths();
        Directory.CreateDirectory(paths.ExplorerCacheDirectory);

        var legacy = Path.Combine(_tempDir.FullName, "IconCache.db");
        var iconMain = Path.Combine(paths.ExplorerCacheDirectory, "IconCache.db");
        var iconSized = Path.Combine(paths.ExplorerCacheDirectory, "iconcache_256.db");
        var unrelated = Path.Combine(paths.ExplorerCacheDirectory, "thumbcache_32.db");
        var outsideTarget = Path.Combine(_tempDir.FullName, "outside-secret.db");
        var symlinkPath = Path.Combine(paths.ExplorerCacheDirectory, "iconcache_link.db");

        File.WriteAllText(legacy, "legacy");
        File.WriteAllText(iconMain, "main");
        File.WriteAllText(iconSized, "sized");
        File.WriteAllText(unrelated, "keep");
        File.WriteAllText(outsideTarget, "do-not-delete");

        var symlinkCreated = TryCreateFileSymlink(symlinkPath, outsideTarget);

        var testPaths = paths with { LegacyIconCacheFile = legacy };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), new FakeServiceController(), testPaths);
        var result = await executor.ExecuteAsync(RepairActionId.RebuildIconCache, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Succeeded, result.Status);
        Assert.False(File.Exists(legacy));
        Assert.False(File.Exists(iconMain));
        Assert.False(File.Exists(iconSized));
        Assert.True(File.Exists(unrelated));
        Assert.True(Directory.Exists(paths.ExplorerCacheDirectory));
        Assert.True(File.Exists(outsideTarget));
        if (symlinkCreated)
        {
            Assert.True(File.Exists(symlinkPath) || File.GetAttributes(symlinkPath).HasFlag(FileAttributes.ReparsePoint));
        }
    }

    [Fact]
    public async Task RebuildIconCache_RejectsJunctionTargetDirectory()
    {
        var realTarget = _tempDir.CreateSubdirectory("icon-real-target");
        var realFile = Path.Combine(realTarget.FullName, "iconcache_32.db");
        File.WriteAllText(realFile, "protect");

        var junctionPath = Path.Combine(_tempDir.FullName, "icon-junction");
        Assert.True(TryCreateJunction(junctionPath, realTarget.FullName));

        var paths = CreateTestPaths() with { ExplorerCacheDirectory = junctionPath };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), new FakeServiceController(), paths);

        var result = await executor.ExecuteAsync(RepairActionId.RebuildIconCache, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Rejected, result.Status);
        Assert.True(File.Exists(realFile));
    }

    [Fact]
    public async Task ResetPrintSpooler_RefusesToDeleteWhenServiceStopFails()
    {
        var paths = CreateTestPaths();
        Directory.CreateDirectory(paths.PrintSpoolerDirectory);
        var pendingSpl = Path.Combine(paths.PrintSpoolerDirectory, "00001.SPL");
        var pendingShd = Path.Combine(paths.PrintSpoolerDirectory, "00001.SHD");
        File.WriteAllText(pendingSpl, "spl");
        File.WriteAllText(pendingShd, "shd");

        var services = new FakeServiceController { StopResult = (false, true, "Access denied stopping Spooler.") };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), services, paths);

        var result = await executor.ExecuteAsync(RepairActionId.ResetPrintSpooler, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Failed, result.Status);
        Assert.True(File.Exists(pendingSpl));
        Assert.True(File.Exists(pendingShd));
        Assert.Equal(["stop:Spooler"], services.Events);
    }

    [Fact]
    public async Task ResetPrintSpooler_StopsCleansAndRestartsInOrderAndSkipsReparsePoint()
    {
        var paths = CreateTestPaths();
        Directory.CreateDirectory(paths.PrintSpoolerDirectory);
        var pendingSpl = Path.Combine(paths.PrintSpoolerDirectory, "00002.SPL");
        var outside = Path.Combine(_tempDir.FullName, "outside.SPL");
        var link = Path.Combine(paths.PrintSpoolerDirectory, "link.SPL");
        File.WriteAllText(pendingSpl, "spl");
        File.WriteAllText(outside, "outside");
        var symlinkCreated = TryCreateFileSymlink(link, outside);

        var services = new FakeServiceController { StopResult = (true, true, null) };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), services, paths);

        var result = await executor.ExecuteAsync(RepairActionId.ResetPrintSpooler, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Succeeded, result.Status);
        Assert.False(File.Exists(pendingSpl));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(paths.PrintSpoolerDirectory));
        Assert.Equal(["stop:Spooler", "start:Spooler"], services.Events);
        if (symlinkCreated)
        {
            Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        }
    }

    [Fact]
    public async Task ResetPrintSpooler_RejectsJunctionWithoutStoppingService()
    {
        var realTarget = _tempDir.CreateSubdirectory("spool-real-target");
        var file = Path.Combine(realTarget.FullName, "00003.SPL");
        File.WriteAllText(file, "protect");

        var junctionPath = Path.Combine(_tempDir.FullName, "spool-junction");
        Assert.True(TryCreateJunction(junctionPath, realTarget.FullName));

        var services = new FakeServiceController();
        var paths = CreateTestPaths() with { PrintSpoolerDirectory = junctionPath };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), services, paths);

        var result = await executor.ExecuteAsync(RepairActionId.ResetPrintSpooler, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Rejected, result.Status);
        Assert.Empty(services.Events);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task RebuildFontCache_RefusesWhenStopFailsAndReportsRebootAdvisedIfRestartFails()
    {
        var paths = CreateTestPaths();
        Directory.CreateDirectory(paths.FontCacheDirectory);
        var legacyFont = Path.Combine(_tempDir.FullName, "FNTCACHE.DAT");
        var fontData = Path.Combine(paths.FontCacheDirectory, "FontCache-System.dat");
        var keepFile = Path.Combine(paths.FontCacheDirectory, "notes.txt");
        File.WriteAllText(legacyFont, "legacy-font");
        File.WriteAllText(fontData, "font-cache");
        File.WriteAllText(keepFile, "keep");

        var testPaths = paths with { LegacyFontCacheFile = legacyFont };

        // 1. Stop fails -> abort with zero deletions.
        var failStop = new FakeServiceController { StopResult = (false, true, "Cannot stop FontCache.") };
        var abortExecutor = new WindowsRepairExecutor(new FakeCommandRunner(), failStop, testPaths);
        var aborted = await abortExecutor.ExecuteAsync(RepairActionId.RebuildFontCache, TestContext.Current.CancellationToken);
        Assert.Equal(RepairExecutionStatus.Failed, aborted.Status);
        Assert.True(File.Exists(legacyFont));
        Assert.True(File.Exists(fontData));
        Assert.True(File.Exists(keepFile));

        // 2. Stop succeeds, cleanup runs, restart fails -> Failed with RebootAdvised = true.
        var failStart = new FakeServiceController
        {
            StopResult = (true, true, null),
            StartError = "FontCache failed to restart.",
        };
        var restartFailExecutor = new WindowsRepairExecutor(new FakeCommandRunner(), failStart, testPaths);
        var restartFailed = await restartFailExecutor.ExecuteAsync(RepairActionId.RebuildFontCache, TestContext.Current.CancellationToken);
        Assert.Equal(RepairExecutionStatus.Failed, restartFailed.Status);
        Assert.True(restartFailed.RebootAdvised);
        Assert.False(File.Exists(legacyFont));
        Assert.False(File.Exists(fontData));
        Assert.True(File.Exists(keepFile));
        Assert.Equal(["stop:FontCache", "start:FontCache"], failStart.Events);
    }

    [Fact]
    public async Task RebuildFontCache_DoesNotRestartServiceWhenItWasAlreadyStopped()
    {
        var paths = CreateTestPaths();
        Directory.CreateDirectory(paths.FontCacheDirectory);
        var fontData = Path.Combine(paths.FontCacheDirectory, "~FontCache-123.dat");
        File.WriteAllText(fontData, "font");

        var services = new FakeServiceController { StopResult = (true, false, null) };
        var executor = new WindowsRepairExecutor(new FakeCommandRunner(), services, paths);
        var result = await executor.ExecuteAsync(RepairActionId.RebuildFontCache, TestContext.Current.CancellationToken);

        Assert.Equal(RepairExecutionStatus.Succeeded, result.Status);
        Assert.False(File.Exists(fontData));
        Assert.Equal(["stop:FontCache"], services.Events);
    }

    private RepairExecutorPaths CreateTestPaths() =>
        new(
            SystemDirectory: Path.Combine(_tempDir.FullName, "System32"),
            ExplorerCacheDirectory: Path.Combine(_tempDir.FullName, "Explorer"),
            FontCacheDirectory: Path.Combine(_tempDir.FullName, "FontCache"),
            PrintSpoolerDirectory: Path.Combine(_tempDir.FullName, "PRINTERS"));

    private static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        var cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var psi = new ProcessStartInfo(cmdExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(linkPath);
        psi.ArgumentList.Add(targetPath);

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return false;
        }

        proc.WaitForExit(5000);
        return proc.ExitCode == 0 && Directory.Exists(linkPath);
    }

    private sealed class FakeCommandRunner(params RepairCommandOutput[] outputs) : IRepairCommandRunner
    {
        private readonly Queue<RepairCommandOutput> _outputs = new(outputs);

        public List<RepairCommandSpec> Calls { get; } = [];

        public Task<RepairCommandOutput> RunAsync(RepairCommandSpec spec, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Calls.Add(spec);
            var response = _outputs.Count > 0
                ? _outputs.Dequeue()
                : new RepairCommandOutput(0, string.Empty, string.Empty);
            return Task.FromResult(response);
        }
    }

    private sealed class FakeServiceController : IRepairServiceController
    {
        public (bool ReadyToClean, bool WasRunning, string? Error) StopResult { get; set; } = (true, true, null);
        public string? StartError { get; set; }
        public List<string> Events { get; } = [];

        public (bool ReadyToClean, bool WasRunning, string? Error) StopVerified(string serviceName, TimeSpan timeout)
        {
            Events.Add($"stop:{serviceName}");
            return StopResult;
        }

        public string? StartVerified(string serviceName, TimeSpan timeout)
        {
            Events.Add($"start:{serviceName}");
            return StartError;
        }
    }
}

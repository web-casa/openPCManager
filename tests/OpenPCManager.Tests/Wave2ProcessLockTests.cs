using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Network;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave2ProcessLockTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave2-wb-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Theory]
    [InlineData(-10)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void PortProcessPolicy_RefusesSystemAndInvalidPids(int pid)
    {
        var decision = PortProcessPolicy.EvaluateClose(pid, "notepad.exe", currentPid: 9999);
        Assert.False(decision.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(decision.RefusalReason));
    }

    [Fact]
    public void PortProcessPolicy_RefusesSelfAndAncestors()
    {
        const int selfPid = 5000;
        var ancestors = new HashSet<int> { 1200, 3400 };

        var selfDecision = PortProcessPolicy.EvaluateClose(selfPid, "myapp.exe", selfPid, ancestors);
        Assert.False(selfDecision.Allowed);

        var ancestorDecision = PortProcessPolicy.EvaluateClose(3400, "explorer.exe", selfPid, ancestors);
        Assert.False(ancestorDecision.Allowed);
    }

    [Theory]
    [InlineData("csrss")]
    [InlineData("lsass")]
    [InlineData("winlogon")]
    [InlineData("services")]
    [InlineData("smss")]
    [InlineData("dwm")]
    [InlineData("svchost")]
    [InlineData("wininit")]
    [InlineData("system")]
    [InlineData("idle")]
    [InlineData("registry")]
    [InlineData("fontdrvhost")]
    [InlineData("audiodg")]
    [InlineData("spoolsv")]
    [InlineData("msmpeng")]
    [InlineData("nissrv")]
    [InlineData("securityhealthservice")]
    [InlineData("CSRSS.EXE")]
    [InlineData(@"C:\Windows\System32\svchost.exe")]
    [InlineData("C:/Windows/System32/lsass.exe")]
    [InlineData("winlogon.exe.")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PortProcessPolicy_RefusesCriticalAndUnknownProcesses(string? imageName)
    {
        var decision = PortProcessPolicy.EvaluateClose(6000, imageName, currentPid: 9999);
        Assert.False(decision.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(decision.RefusalReason));
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("node")]
    [InlineData(@"C:\Apps\DevServer\server.exe")]
    public void PortProcessPolicy_AllowsRegularUserProcess(string imageName)
    {
        var decision = PortProcessPolicy.EvaluateClose(6000, imageName, currentPid: 9999, new HashSet<int> { 1234 });
        Assert.True(decision.Allowed);
        Assert.Null(decision.RefusalReason);
    }

    [Fact]
    public void ProcessTreeHelper_BuildChildMap_GroupsDeduplicatesAndIgnoresInvalid()
    {
        Assert.Empty(ProcessTreeHelper.BuildChildMap([]));

        var entries = new List<(int Pid, int ParentPid)>
        {
            (10, 0),    // invalid parent
            (0, 5),     // invalid pid
            (-1, 5),    // negative pid
            (7, 7),     // self-parent
            (20, 10),
            (30, 10),
            (20, 10),   // duplicate
            (40, 20),
        };

        var childMap = ProcessTreeHelper.BuildChildMap(entries);
        Assert.Equal(2, childMap.Count);
        Assert.Equal([20, 30], childMap[10]);
        Assert.Equal([40], childMap[20]);
        Assert.False(childMap.ContainsKey(0));
        Assert.False(childMap.ContainsKey(7));
    }

    [Fact]
    public void ProcessTreeHelper_GetAncestors_WalksStopsOnCycleAndRespectsDepth()
    {
        var parentMap = new Dictionary<int, int>
        {
            [40] = 30,
            [30] = 20,
            [20] = 10,
            [10] = 0,
        };

        Assert.Equal([30, 20, 10], ProcessTreeHelper.GetAncestors(40, parentMap));
        Assert.Equal([30, 20], ProcessTreeHelper.GetAncestors(40, parentMap, maxDepth: 2));
        Assert.Empty(ProcessTreeHelper.GetAncestors(0, parentMap));
        Assert.Empty(ProcessTreeHelper.GetAncestors(-5, parentMap));
        Assert.Empty(ProcessTreeHelper.GetAncestors(40, parentMap, maxDepth: 0));
        Assert.Empty(ProcessTreeHelper.GetAncestors(999, parentMap));

        var cyclicMap = new Dictionary<int, int>
        {
            [100] = 200,
            [200] = 300,
            [300] = 100,
        };

        Assert.Equal([200, 300], ProcessTreeHelper.GetAncestors(100, cyclicMap));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\file.txt")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData("//server/share/file.txt")]
    [InlineData(@"\\.\C:\Windows\win.ini")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\??\C:\Windows\win.ini")]
    [InlineData(@"C:\temp\wild*.txt")]
    [InlineData(@"C:\temp\bad|name.txt")]
    [InlineData("C:\\temp\\bad\nname.txt")]
    public void FileLockFinder_RejectsBadUncAndDevicePaths(string? path)
    {
        var finder = new FileLockFinder();
        var result = finder.FindLockers(path!, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Empty(result.Lockers);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public void FileLockFinder_RejectsDirectoryMissingFileAndCancelledToken()
    {
        var finder = new FileLockFinder();

        var dirResult = finder.FindLockers(_tempDir.FullName, TestContext.Current.CancellationToken);
        Assert.False(dirResult.Succeeded);
        Assert.Empty(dirResult.Lockers);

        var missingPath = Path.Combine(_tempDir.FullName, "does-not-exist.tmp");
        var missingResult = finder.FindLockers(missingPath, TestContext.Current.CancellationToken);
        Assert.False(missingResult.Succeeded);
        Assert.Empty(missingResult.Lockers);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledResult = finder.FindLockers(missingPath, cts.Token);
        Assert.False(cancelledResult.Succeeded);
        Assert.Empty(cancelledResult.Lockers);
    }

    [Fact]
    public void FileLockFinder_FindsCurrentProcessHoldingOpenTempFile_ReadOnly()
    {
        var filePath = Path.Combine(_tempDir.FullName, "locked-test.bin");
        var finder = new FileLockFinder();

        using (var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            fs.Write([1, 2, 3, 4]);
            fs.Flush();

            var lockedResult = finder.FindLockers(filePath, TestContext.Current.CancellationToken);
            Assert.True(lockedResult.Succeeded, lockedResult.ErrorMessage);
            var selfLocker = Assert.Single(lockedResult.Lockers, l => l.Pid == Environment.ProcessId);
            Assert.True(selfLocker.IsProtected);
            Assert.False(string.IsNullOrWhiteSpace(selfLocker.ApplicationName));
        }

        var unlockedResult = finder.FindLockers(filePath, TestContext.Current.CancellationToken);
        Assert.True(unlockedResult.Succeeded, unlockedResult.ErrorMessage);
        Assert.DoesNotContain(unlockedResult.Lockers, l => l.Pid == Environment.ProcessId);
    }

    [Fact]
    public void FileLockFinder_RefusesSymlinkWhenSupported()
    {
        var target = Path.Combine(_tempDir.FullName, "real.txt");
        var link = Path.Combine(_tempDir.FullName, "link.txt");
        File.WriteAllText(target, "hello");

        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Creating symlinks requires Developer Mode or elevation on Windows.
            return;
        }

        var finder = new FileLockFinder();
        var result = finder.FindLockers(link, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Empty(result.Lockers);
        Assert.Contains("reparse", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-42)]
    [InlineData(int.MinValue)]
    public void ProcessDetailInspector_HandlesInvalidPidsGracefully(int pid)
    {
        var inspector = new ProcessDetailInspector();
        Assert.Null(inspector.Inspect(pid, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProcessDetailInspector.BuildProcessQuery(pid));
    }

    [Fact]
    public void ProcessDetailInspector_BuildProcessQuery_FormatsValidatedIntegerOnly()
    {
        var wql = ProcessDetailInspector.BuildProcessQuery(12345);
        Assert.EndsWith("WHERE ProcessId = 12345", wql, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcessDetailInspector_ReturnsNullForNonexistentAndCancelled()
    {
        var inspector = new ProcessDetailInspector();
        Assert.Null(inspector.Inspect(int.MaxValue, TestContext.Current.CancellationToken));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Null(inspector.Inspect(Environment.ProcessId, cts.Token));
    }

    [Fact]
    public void ProcessDetailInspector_ReadsCurrentProcessReadOnly()
    {
        var inspector = new ProcessDetailInspector();
        var info = inspector.Inspect(Environment.ProcessId, TestContext.Current.CancellationToken);

        Assert.NotNull(info);
        Assert.Equal(Environment.ProcessId, info.Pid);
        Assert.False(string.IsNullOrWhiteSpace(info.ImageName));
        Assert.True(info.WorkingSetBytes > 0);
        Assert.True(info.IsProtected);
        Assert.NotNull(info.StartTimeUtc);
        if (!string.IsNullOrWhiteSpace(info.ExecutablePath))
        {
            Assert.False(string.IsNullOrWhiteSpace(info.SignatureStatus));
        }
    }
}

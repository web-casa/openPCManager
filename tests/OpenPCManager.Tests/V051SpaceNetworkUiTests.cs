using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V051SpaceNetworkUiTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SimilarImagesViewModel_Defaults_To_Zero_Checked_And_Blocks_Checking_Last_Item()
    {
        var group2 = new SimilarImageGroup(
            SimilarImageGroup.MakeGroupId(ImageHashAlgorithm.DHash, 0x0000_0000_0000_00AAUL),
            ImageHashAlgorithm.DHash,
            6,
            [
                new ImageHashEntry(@"D:\pics\a-big.png", "a-big.png", @"D:\pics", 4_000_000, BaseTime, 0x0000_0000_0000_00AAUL, ImageHashAlgorithm.DHash, 1920, 1080, new FileIdentity(1, 1, 1)),
                new ImageHashEntry(@"D:\pics\a-small.png", "a-small.png", @"D:\pics", 1_500_000, BaseTime.AddMinutes(2), 0x0000_0000_0000_00ABUL, ImageHashAlgorithm.DHash, 800, 600, new FileIdentity(1, 1, 2)),
            ]);

        var group3 = new SimilarImageGroup(
            SimilarImageGroup.MakeGroupId(ImageHashAlgorithm.DHash, 0x0000_0000_0000_00FFUL),
            ImageHashAlgorithm.DHash,
            6,
            [
                new ImageHashEntry(@"D:\pics\b-1.jpg", "b-1.jpg", @"D:\pics", 3_000_000, BaseTime, 0x0000_0000_0000_00FFUL, ImageHashAlgorithm.DHash, 1600, 1200, new FileIdentity(1, 1, 3)),
                new ImageHashEntry(@"D:\pics\b-2.jpg", "b-2.jpg", @"D:\pics", 2_000_000, BaseTime.AddMinutes(1), 0x0000_0000_0000_00FEUL, ImageHashAlgorithm.DHash, 1200, 900, new FileIdentity(1, 1, 4)),
                new ImageHashEntry(@"D:\pics\b-3.jpg", "b-3.jpg", @"D:\pics", 1_000_000, BaseTime.AddMinutes(2), 0x0000_0000_0000_00FCUL, ImageHashAlgorithm.DHash, 800, 600, new FileIdentity(1, 1, 5)),
            ]);

        var scanResult = new SimilarImageScanResult(
            @"D:\pics",
            ImageHashAlgorithm.DHash,
            6,
            BaseTime,
            BaseTime.AddSeconds(1),
            SpaceScanStatus.Complete,
            [group2, group3],
            TotalGroupCount: 2,
            ImagesHashed: 5,
            SkippedLinks: 0,
            SkippedCloudOnly: 0,
            SkippedInaccessible: 0,
            SkippedUnsupported: 0,
            SkippedProtectedDirs: 0,
            HitMaxFilesCap: false);

        var recycledApprovals = new List<ApprovedUserFileRecycle>();
        var overlay = new OverlayViewModel();
        var vm = new SimilarImagesViewModel(
            overlay,
            () => @"D:\pics",
            new FakeSimilarImageScanner((_, _, _, _) => scanResult),
            executeRecycle: (approval, _, _) =>
            {
                recycledApprovals.Add(approval);
                return new UserFileRecycleSummary(
                    Guid.NewGuid(),
                    approval.Source,
                    BaseTime,
                    BaseTime,
                    Cancelled: false,
                    approval.Targets.Select(t => new RecycleFileResult(t.FullPath, RecycleFileOutcome.Recycled, RecycleFileReason.None, t.ExpectedBytes, t.ExpectedBytes)).ToList(),
                    approval.Targets.Sum(t => t.ExpectedBytes),
                    approval.Targets.Sum(t => t.ExpectedBytes),
                    null,
                    null);
            });

        await vm.StartAt(@"D:\pics");

        Assert.True(vm.HasResult);
        Assert.False(vm.IsEmpty);
        Assert.Equal(2, vm.Shown.Count);

        // Mandatory invariant: 0 checked by default.
        Assert.All(vm.Shown.SelectMany(g => g.Rows), r => Assert.False(r.IsChecked));
        Assert.False(vm.HasSelection);
        Assert.False(vm.CanRecycle);

        // Check similarity percentages (anchor bit diff: 0 -> 100%, 1 -> 98%).
        var g2 = vm.Shown.Single(g => g.Group.GroupId == group2.GroupId);
        Assert.Equal(100, g2.Rows[0].SimilarityPercent);
        Assert.Equal(98, g2.Rows[1].SimilarityPercent);

        // Checking 1 of 2 succeeds and disables the remaining copy.
        g2.Rows[1].IsChecked = true;
        Assert.True(g2.Rows[1].IsChecked);
        Assert.True(g2.Rows[0].IsMarkedKept);
        Assert.False(g2.Rows[0].IsCheckEnabled);
        Assert.True(vm.CanRecycle);

        // Attempting to check the last remaining copy in the 2-item group is blocked.
        g2.Rows[0].IsChecked = true;
        Assert.False(g2.Rows[0].IsChecked);
        Assert.True(vm.HasSelectionWarning);
        Assert.Equal(1, g2.SelectedCount);

        // In 3-item group, checking 2 of 3 succeeds; checking the 3rd is blocked.
        var g3 = vm.Shown.Single(g => g.Group.GroupId == group3.GroupId);
        g3.Rows[1].IsChecked = true;
        g3.Rows[2].IsChecked = true;
        Assert.Equal(2, g3.SelectedCount);
        Assert.False(g3.Rows[0].IsCheckEnabled);
        g3.Rows[0].IsChecked = true;
        Assert.False(g3.Rows[0].IsChecked);
        Assert.Equal(2, g3.SelectedCount);

        // KeepBest selects non-best copies while leaving 1 copy unchecked per group.
        vm.KeepBestCommand.Execute(null);
        Assert.False(g2.Rows[0].IsChecked);
        Assert.True(g2.Rows[1].IsChecked);
        Assert.False(g3.Rows[0].IsChecked);
        Assert.True(g3.Rows[1].IsChecked);
        Assert.True(g3.Rows[2].IsChecked);

        // Recycle routes through OverlayViewModel -> ApprovalGate with kept sibling proofs.
        vm.RecycleCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        Assert.True(overlay.IsConfirm);
        await overlay.ConfirmCommand.ExecuteAsync(null);

        var approval = Assert.Single(recycledApprovals);
        Assert.Equal(3, approval.Targets.Count);
        Assert.Equal(2, approval.KeptCopies.Count);
        Assert.Contains(approval.KeptCopies, k => k.FullPath == @"D:\pics\a-big.png");
        Assert.Contains(approval.KeptCopies, k => k.FullPath == @"D:\pics\b-1.jpg");
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task SimilarImagesViewModel_Handles_Empty_And_Cancellation_States()
    {
        var overlay = new OverlayViewModel();
        var emptyVm = new SimilarImagesViewModel(
            overlay,
            () => @"D:\empty",
            new FakeSimilarImageScanner((root, opts, _, _) => new SimilarImageScanResult(
                root, opts?.Algorithm ?? ImageHashAlgorithm.DHash, opts?.MaxHammingDistance ?? 6,
                BaseTime, BaseTime, SpaceScanStatus.Complete, [], 0, 0, 0, 0, 0, 0, 0, false)));

        await emptyVm.StartAt(@"D:\empty");
        Assert.True(emptyVm.IsEmpty);
        Assert.True(emptyVm.ShowState);
        Assert.False(emptyVm.HasResult);
        Assert.False(emptyVm.CanRecycle);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelVm = new SimilarImagesViewModel(
            overlay,
            () => @"D:\pics",
            new FakeSimilarImageScanner((root, opts, cancel, _) =>
            {
                started.TrySetResult();
                cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                return new SimilarImageScanResult(
                    root, opts?.Algorithm ?? ImageHashAlgorithm.DHash, opts?.MaxHammingDistance ?? 6,
                    BaseTime, BaseTime, SpaceScanStatus.Cancelled, [], 0, 2, 0, 0, 0, 0, 0, false);
            }));

        var scanTask = cancelVm.StartAt(@"D:\pics");
        await started.Task;
        Assert.True(cancelVm.IsScanning);
        cancelVm.CancelCommand.Execute(null);
        await scanTask;

        Assert.False(cancelVm.IsScanning);
        Assert.Equal(SpacePhase.Done, cancelVm.Phase);
        Assert.True(cancelVm.HasWarning);
        Assert.True(cancelVm.IsEmpty);
    }

    [Fact]
    public async Task SpaceViewModel_Supports_SimilarImages_Tab_And_Computes_Extension_Stats()
    {
        var rootNode = new SpaceNode(
            "root", @"D:\data", IsDirectory: true, Bytes: 1_000_000, FileCount: 4, FolderCount: 1,
            [
                new SpaceNode(
                    "media", @"D:\data\media", IsDirectory: true, Bytes: 750_000, FileCount: 2, FolderCount: 0,
                    [
                        new SpaceNode("clip.MP4", @"D:\data\media\clip.MP4", IsDirectory: false, Bytes: 500_000, FileCount: 1, FolderCount: 0, []),
                        new SpaceNode("photo.png", @"D:\data\media\photo.png", IsDirectory: false, Bytes: 250_000, FileCount: 1, FolderCount: 0, []),
                    ]),
                new SpaceNode("notes.md", @"D:\data\notes.md", IsDirectory: false, Bytes: 150_000, FileCount: 1, FolderCount: 0, []),
                new SpaceNode("", @"D:\data", IsDirectory: false, Bytes: 100_000, FileCount: 1, FolderCount: 0, [], IsAggregateFiles: true),
            ]);

        var snap = new SpaceSnapshot(
            @"D:\data", BaseTime, BaseTime.AddSeconds(1), SpaceScanStatus.Complete, rootNode, [], 0, 0, 0, 0, 0);

        var session = new SpaceSession((_, _, _) => snap);
        var overlay = new OverlayViewModel();
        var similarVm = new SimilarImagesViewModel(overlay, () => @"D:\data");

        var vm = new SpaceViewModel(
            session,
            [new SpaceRootOption("Data", @"D:\data")],
            openCleanup: () => { },
            similarImages: similarVm);

        // 4th tab wiring
        Assert.True(vm.HasSimilarImagesTab);
        Assert.True(vm.HasExtraTabs);
        Assert.True(vm.IsMapTab);
        Assert.False(vm.IsSimilarImagesTab);

        vm.SelectTabCommand.Execute(SpaceTab.SimilarImages);
        Assert.True(vm.IsSimilarImagesTab);
        Assert.False(vm.IsMapTab);

        vm.SelectTabCommand.Execute(SpaceTab.Map);
        Assert.True(vm.IsMapTab);

        // Start map scan and await non-blocking extension stats computation
        await session.StartAsync(@"D:\data");
        vm.Refresh();
        await vm.ExtensionStatsTask;

        Assert.True(vm.HasExtensionStats);
        Assert.Equal(4, vm.ExtensionStats.Count);
        Assert.Equal(".mp4", vm.ExtensionStats[0].ExtensionLabel);
        Assert.Equal("50%", vm.ExtensionStats[0].ShareText);
        Assert.Equal(".png", vm.ExtensionStats[1].ExtensionLabel);
        Assert.Equal(".md", vm.ExtensionStats[2].ExtensionLabel);
        Assert.True(vm.ExtensionStats[3].IsOtherBucket);
        Assert.Equal("10%", vm.ExtensionStats[3].ShareText);
    }

    [Fact]
    public async Task NetworkViewModel_GentleClose_Blocks_Protected_And_NonOwned_And_Routes_Eligible_Through_Overlay()
    {
        const int currentPid = 5000;
        const int ancestorPid = 4000;
        const int otherUserPid = 7000;
        const int eligiblePid = 8000;

        var startTime = new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);
        var snapshot = new NetworkLocalSnapshot(
            BaseTime,
            [],
            new ProxyConfigSnapshot(false, null, null, null, false, [], false, null),
            new HostsSnapshot(true, 0, [], null),
            [
                new NetworkConnectionRow("TCP", "0.0.0.0", 445, "0.0.0.0", 0, "LISTEN", 4, "System"),
                new NetworkConnectionRow("TCP", "0.0.0.0", 135, "0.0.0.0", 0, "LISTEN", 900, "svchost.exe"),
                new NetworkConnectionRow("TCP", "127.0.0.1", 5000, "0.0.0.0", 0, "LISTEN", currentPid, "OpenPCManager.exe"),
                new NetworkConnectionRow("TCP", "127.0.0.1", 4000, "0.0.0.0", 0, "LISTEN", ancestorPid, "wt.exe"),
                new NetworkConnectionRow("TCP", "0.0.0.0", 8080, "0.0.0.0", 0, "LISTEN", otherUserPid, "nginx.exe"),
                new NetworkConnectionRow("TCP", "127.0.0.1", 3000, "0.0.0.0", 0, "LISTEN", eligiblePid, "node.exe", @"C:\Tools\node.exe"),
            ],
            ListeningCount: 6,
            EstablishedCount: 0);

        var reader = new FakeNetworkReader(snapshot);
        var overlayNoCallback = new OverlayViewModel();
        var vmReadOnly = new NetworkViewModel(
            overlayNoCallback,
            reader,
            isCurrentUserProcess: _ => true,
            ancestorPids: new HashSet<int> { ancestorPid },
            currentPid: currentPid);
        vmReadOnly.Refresh();
        Assert.All(vmReadOnly.Connections, row => Assert.False(row.CanGentleClose));

        var closedTargets = new List<ProcessTarget>();
        var overlay = new OverlayViewModel();
        var vm = new NetworkViewModel(
            overlay,
            reader,
            executeProcessClose: (approval, groups, _, _) =>
            {
                closedTargets.AddRange(approval.Targets);
                var results = groups.Select(g => new ProcessCloseItemResult(g.Id, g.DisplayName, 1, 0, 0, 0, ProcessCloseStatus.Closed)).ToList();
                return new ProcessCloseSummary(BaseTime, BaseTime, false, 1, 0, 0, results);
            },
            isCurrentUserProcess: pid => pid == eligiblePid || pid == currentPid || pid == ancestorPid || pid == 900,
            ancestorPids: new HashSet<int> { ancestorPid },
            currentPid: currentPid,
            getProcessStartTimeUtc: pid => pid == eligiblePid ? startTime : null);

        vm.Refresh();

        var systemRow = vm.Connections.Single(r => r.ProcessId == 4);
        var svchostRow = vm.Connections.Single(r => r.ProcessId == 900);
        var selfRow = vm.Connections.Single(r => r.ProcessId == currentPid);
        var ancestorRow = vm.Connections.Single(r => r.ProcessId == ancestorPid);
        var otherUserRow = vm.Connections.Single(r => r.ProcessId == otherUserPid);
        var eligibleRow = vm.Connections.Single(r => r.ProcessId == eligiblePid);

        // Protected/system/self/ancestor/other-user are strictly read-only.
        Assert.False(systemRow.CanGentleClose);
        Assert.True(systemRow.IsProtectedProcess);
        Assert.False(svchostRow.CanGentleClose);
        Assert.True(svchostRow.IsProtectedProcess);
        Assert.False(selfRow.CanGentleClose);
        Assert.True(selfRow.IsProtectedProcess);
        Assert.False(ancestorRow.CanGentleClose);
        Assert.True(ancestorRow.IsProtectedProcess);
        Assert.False(otherUserRow.CanGentleClose);
        Assert.False(otherUserRow.IsProtectedProcess);

        // Executing CloseConnectionCommand on disallowed rows never opens overlay.
        foreach (var blocked in new[] { systemRow, svchostRow, selfRow, ancestorRow, otherUserRow })
        {
            vm.CloseConnectionCommand.Execute(blocked);
            Assert.False(overlay.IsOpen);
        }

        // Eligible current-user row routes through OverlayViewModel -> ApprovalGate -> callback.
        Assert.True(eligibleRow.CanGentleClose);
        Assert.False(eligibleRow.IsProtectedProcess);
        vm.CloseConnectionCommand.Execute(eligibleRow);
        Assert.True(overlay.IsOpen);
        Assert.True(overlay.IsConfirm);
        Assert.Empty(closedTargets);

        await overlay.ConfirmCommand.ExecuteAsync(null);
        var closed = Assert.Single(closedTargets);
        Assert.Equal(eligiblePid, closed.Pid);
        Assert.Equal("node.exe", closed.ImageName);
        Assert.Equal(startTime, closed.StartTimeUtc);
        Assert.Equal(@"C:\Tools\node.exe", closed.ExecutablePath);
    }

    [Fact]
    public void NetworkViewModel_Fails_Closed_When_IsCurrentUserProcess_Is_Null()
    {
        var snapshot = new NetworkLocalSnapshot(
            BaseTime,
            [],
            new ProxyConfigSnapshot(false, null, null, null, false, [], false, null),
            new HostsSnapshot(true, 0, [], null),
            [new NetworkConnectionRow("TCP", "127.0.0.1", 3000, "0.0.0.0", 0, "LISTEN", 8001, "node.exe")],
            ListeningCount: 1,
            EstablishedCount: 0);

        var overlay = new OverlayViewModel();
        var vm = new NetworkViewModel(
            overlay,
            new FakeNetworkReader(snapshot),
            executeProcessClose: (_, _, _, _) => new ProcessCloseSummary(BaseTime, BaseTime, false, 0, 0, 0, []),
            isCurrentUserProcess: null,
            currentPid: 5000);

        vm.Refresh();
        var row = Assert.Single(vm.Connections);
        Assert.False(row.CanGentleClose);
        vm.CloseConnectionCommand.Execute(row);
        Assert.False(overlay.IsOpen);
    }

    [Fact]
    public void NetworkViewModel_GentleClose_Refuses_PidReuse_And_Missing_Identity()
    {
        var originalStart = new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);
        var reusedStart = originalStart.AddSeconds(10);
        var currentStart = originalStart;

        var snapshot = new NetworkLocalSnapshot(
            BaseTime,
            [],
            new ProxyConfigSnapshot(false, null, null, null, false, [], false, null),
            new HostsSnapshot(true, 0, [], null),
            [
                new NetworkConnectionRow("TCP", "127.0.0.1", 3001, "0.0.0.0", 0, "LISTEN", 8100, "node.exe", @"C:\Tools\node.exe", originalStart),
                new NetworkConnectionRow("TCP", "127.0.0.1", 3002, "0.0.0.0", 0, "LISTEN", 8101, "noexe.exe", null, originalStart),
                new NetworkConnectionRow("TCP", "127.0.0.1", 3003, "0.0.0.0", 0, "LISTEN", 8102, "nostart.exe", @"C:\Tools\nostart.exe", null),
            ],
            ListeningCount: 3,
            EstablishedCount: 0);

        var overlay = new OverlayViewModel();
        var vm = new NetworkViewModel(
            overlay,
            new FakeNetworkReader(snapshot),
            executeProcessClose: (_, _, _, _) => new ProcessCloseSummary(BaseTime, BaseTime, false, 0, 0, 0, []),
            isCurrentUserProcess: _ => true,
            currentPid: 5000,
            getProcessStartTimeUtc: pid => pid == 8100 ? currentStart : null);

        vm.Refresh();

        var pinnedRow = vm.Connections.Single(r => r.ProcessId == 8100);
        var noExeRow = vm.Connections.Single(r => r.ProcessId == 8101);
        var noStartRow = vm.Connections.Single(r => r.ProcessId == 8102);

        // Missing executable path or start time must fail closed.
        Assert.False(noExeRow.CanGentleClose);
        Assert.False(noStartRow.CanGentleClose);
        Assert.True(pinnedRow.CanGentleClose);

        // Simulate PID reuse after snapshot capture (start time shifted by >2s).
        currentStart = reusedStart;
        vm.CloseConnectionCommand.Execute(pinnedRow);
        Assert.False(overlay.IsOpen);
    }

    private sealed class FakeSimilarImageScanner(
        Func<string, SimilarImageScanOptions?, CancellationToken, IProgress<SimilarImageScanProgress>?, SimilarImageScanResult> scan)
        : ISimilarImageScanner
    {
        public SimilarImageScanResult Scan(
            string rootPath,
            SimilarImageScanOptions? options = null,
            CancellationToken cancel = default,
            IProgress<SimilarImageScanProgress>? progress = null) =>
            scan(rootPath, options, cancel, progress);

        public ulong? ComputeHash(string filePath, ImageHashAlgorithm algorithm = ImageHashAlgorithm.DHash, CancellationToken cancel = default) =>
            null;
    }

    private sealed class FakeNetworkReader(NetworkLocalSnapshot snapshot) : INetworkDiagnosticsReader
    {
        public NetworkLocalSnapshot ReadLocalSnapshot() => snapshot;

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default) =>
            Task.FromResult(new ConnectivityProbeResult(BaseTime, request.TargetHost, request.TargetPort, request.CustomDnsServer, []));
    }
}

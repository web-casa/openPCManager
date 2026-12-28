using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core.Recovery;
using OpenPCManager.Core.Space;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V060Tests
{
    [Fact]
    public void HistoryViewModel_RecoveryCenter_FiltersCategoriesAndDispatchesRestore()
    {
        var now = DateTimeOffset.UtcNow;
        RecoveryCenterItem? invoked = null;
        var items = new List<RecoveryCenterItem>
        {
            new("q1", RecoverySourceKind.Quarantine, RecoveryCategory.Quarantine, now, "Quarantine A", "12 MB", RecoveryCapability.DirectRestore, "q1", Bytes: 12_000_000),
            new("p1", RecoverySourceKind.EnvPathUser, RecoveryCategory.SystemSettings, now.AddMinutes(-5), "User PATH", "Before clean", RecoveryCapability.DirectRestore, "p1"),
            new("m1", RecoverySourceKind.EnvPathMachine, RecoveryCategory.SystemSettings, now.AddMinutes(-10), "Machine PATH", "Admin", RecoveryCapability.InstalledOnly, "m1"),
            new("l1", RecoverySourceKind.OperationLog, RecoveryCategory.CleanupLog, now.AddHours(-1), "Clean log", "3 items", RecoveryCapability.Irreversible),
        };

        var vm = new HistoryViewModel(
            new OverlayViewModel(),
            loadRecoveryItems: () => items,
            invokeRecoveryAction: i => invoked = i);

        Assert.True(vm.HasRecoveryCenter);
        Assert.Equal("4", vm.TotalBackupCountText);
        Assert.Equal("2", vm.ReversibleCountText);
        Assert.Equal(4, vm.FilteredRecoveryItems.Count);

        vm.SelectCategoryCommand.Execute(RecoveryCategory.SystemSettings);
        Assert.Equal(2, vm.FilteredRecoveryItems.Count);
        Assert.True(vm.FilteredRecoveryItems[0].CanAct);
        Assert.Equal(Tone.Good, vm.FilteredRecoveryItems[0].CapabilityTone);
        Assert.False(vm.FilteredRecoveryItems[1].CanAct);
        Assert.Equal(Tone.Neutral, vm.FilteredRecoveryItems[1].CapabilityTone);

        vm.InvokeRecoveryCommand.Execute(vm.FilteredRecoveryItems[0]);
        Assert.NotNull(invoked);
        Assert.Equal("p1", invoked!.Id);

        vm.InvokeRecoveryCommand.Execute(vm.FilteredRecoveryItems[1]); // InstalledOnly cannot invoke
        Assert.Equal("p1", invoked.Id);

        vm.SelectCategoryCommand.Execute(RecoveryCategory.CleanupLog);
        Assert.Single(vm.FilteredRecoveryItems);
        Assert.False(vm.FilteredRecoveryItems[0].CanAct);
    }

    [Fact]
    public void SpaceSnapshotStore_SavesRotatesAndVerifiesReadBack()
    {
        var tempDir = Directory.CreateTempSubdirectory("opcm-space-hist-");
        try
        {
            var storePath = Path.Combine(tempDir.FullName, "snapshots.json");
            var store = new SpaceSnapshotStore(storePath);
            var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

            for (var i = 0; i < SpaceSnapshotStore.MaxSnapshots + 5; i++)
            {
                var snap = new SpaceHistorySnapshot(
                    Id: $"snap-{i}",
                    RootPath: @"C:\",
                    CapturedAtUtc: t0.AddHours(i),
                    TotalBytes: 1_000_000L + i * 1000,
                    TotalFiles: 100 + i,
                    TotalFolders: 10,
                    Directories:
                    [
                        new SpaceDirSnapshotEntry(@"C:\Data", "Data", 500_000L + i * 1000, 50, 1),
                    ]);
                Assert.True(store.SaveSnapshot(snap));
            }

            var loaded = store.LoadForRoot(@"C:\");
            Assert.Equal(SpaceSnapshotStore.MaxSnapshots, loaded.Count);
            Assert.Equal("snap-34", loaded[0].Id);
            Assert.Equal("snap-5", loaded[^1].Id);
            Assert.True(new FileInfo(storePath).Length <= SpaceSnapshotStore.MaxStoreFileBytes);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void SpaceDiffAnalyzer_RanksGrowingAndShrinkingDirectories()
    {
        var t0 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var baseline = new SpaceHistorySnapshot(
            "b1", @"C:\", t0, 1_000, 10, 4,
            [
                new(@"C:\Cache", "Cache", 200, 2, 1),
                new(@"C:\OldLogs", "OldLogs", 500, 5, 1),
                new(@"C:\Stable", "Stable", 100, 1, 1),
                new(@"C:\Deleted", "Deleted", 200, 2, 1),
            ]);
        var current = new SpaceHistorySnapshot(
            "c1", @"C:\", t0.AddDays(2), 1_300, 12, 4,
            [
                new(@"C:\Cache", "Cache", 700, 4, 1),
                new(@"C:\OldLogs", "OldLogs", 100, 1, 1),
                new(@"C:\Stable", "Stable", 100, 1, 1),
                new(@"C:\NewDir", "NewDir", 400, 6, 1),
            ]);

        var report = SpaceDiffAnalyzer.Compare(baseline, current);
        Assert.Equal(300, report.TotalDeltaBytes);
        Assert.Equal(TimeSpan.FromDays(2), report.Elapsed);

        Assert.Equal(2, report.TopGrowing.Count);
        Assert.Equal("Cache", report.TopGrowing[0].Name);
        Assert.Equal(500, report.TopGrowing[0].DeltaBytes);
        Assert.Equal("NewDir", report.TopGrowing[1].Name);
        Assert.Equal(400, report.TopGrowing[1].DeltaBytes);

        Assert.Equal(2, report.TopShrinking.Count);
        Assert.Equal("OldLogs", report.TopShrinking[0].Name);
        Assert.Equal(-400, report.TopShrinking[0].DeltaBytes);
        Assert.Equal("Deleted", report.TopShrinking[1].Name);
        Assert.Equal(-200, report.TopShrinking[1].DeltaBytes);
    }

    [Fact]
    public async Task SpaceViewModel_HistoryTab_ComputesDeltasFromSavedSnapshots()
    {
        var tempDir = Directory.CreateTempSubdirectory("opcm-space-vm-");
        try
        {
            var store = new SpaceSnapshotStore(Path.Combine(tempDir.FullName, "snapshots.json"));
            var t0 = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
            store.SaveSnapshot(new SpaceHistorySnapshot(
                "old", tempDir.FullName, t0, 100_000, 5, 2,
                [
                    new(Path.Combine(tempDir.FullName, "Grow"), "Grow", 20_000, 2, 1),
                    new(Path.Combine(tempDir.FullName, "Shrink"), "Shrink", 80_000, 3, 1),
                ]));

            var rootNode = new SpaceNode(
                "Root", tempDir.FullName, true, 160_000, 6, 2,
                [
                    new("Grow", Path.Combine(tempDir.FullName, "Grow"), true, 110_000, 4, 0, []),
                    new("Shrink", Path.Combine(tempDir.FullName, "Shrink"), true, 50_000, 2, 0, []),
                ]);
            var scanSnap = new SpaceSnapshot(
                tempDir.FullName, t0.AddHours(6), t0.AddHours(6).AddSeconds(5), SpaceScanStatus.Complete,
                rootNode, [], 0, 0, 0, 0, 0);

            var session = new SpaceSession((_, _, _) => scanSnap);
            await session.StartAsync(tempDir.FullName);

            var vm = new SpaceViewModel(
                session,
                [new SpaceRootOption("Test", tempDir.FullName)],
                openCleanup: () => { },
                snapshotStore: store);

            Assert.True(vm.HasHistoryTab);
            vm.SelectTabCommand.Execute(SpaceTab.History);
            Assert.True(vm.IsHistoryTab);
            Assert.True(vm.HasDiffReport);
            Assert.Equal("2", vm.SnapshotCountText);
            Assert.Single(vm.GrowingDeltas);
            Assert.Equal("Grow", vm.GrowingDeltas[0].Name);
            Assert.StartsWith("+", vm.GrowingDeltas[0].DeltaText);
            Assert.Single(vm.ShrinkingDeltas);
            Assert.Equal("Shrink", vm.ShrinkingDeltas[0].Name);
            Assert.StartsWith("-", vm.ShrinkingDeltas[0].DeltaText);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }
}

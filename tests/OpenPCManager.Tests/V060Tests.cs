using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core.Recovery;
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
}

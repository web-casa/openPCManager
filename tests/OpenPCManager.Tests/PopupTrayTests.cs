using System.Text.Json;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class PopupTrayTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-popups-");

    public void Dispose()
    {
        if (_root.Exists)
        {
            _root.Delete(recursive: true);
        }
    }

    private sealed class StubCloser : IPopupWindowCloser
    {
        public bool ShouldSucceed { get; set; } = true;
        public List<(nint Handle, int Pid, string Path)> ClosedCalls { get; } = [];

        public bool TryCloseWindow(nint handle, int expectedPid, string expectedExecutablePath)
        {
            ClosedCalls.Add((handle, expectedPid, expectedExecutablePath));
            return ShouldSucceed;
        }
    }

    private sealed class StubMonitor : IPopupMonitor
    {
        public bool IsRunning { get; private set; }
        public bool FailStart { get; set; }
        public List<ObservedWindow> OpenWindows { get; } = [];
        public event Action<ObservedWindow>? WindowObserved;

        public bool Start()
        {
            if (FailStart)
            {
                IsRunning = false;
                return false;
            }

            IsRunning = true;
            return true;
        }

        public void Stop() => IsRunning = false;
        public void Dispose() => Stop();
        public IReadOnlyList<ObservedWindow> SnapshotOpenWindows() => OpenWindows.ToList();
        public void Emit(ObservedWindow window) => WindowObserved?.Invoke(window);
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter(long memUsed, long memTotal, long diskUsed, long diskTotal, double? cpu = 25) : ISystemMeter
    {
        public ResourceSample Sample() => new(cpu, memUsed, memTotal, diskUsed, diskTotal, 0, 0);
    }

    private static ObservedWindow CornerAdPopup(
        nint handle = 101,
        int pid = 4242,
        string image = "AdHelper.exe",
        string path = @"C:\Apps\AdHelper\AdHelper.exe",
        string title = "今日热点推荐",
        string windowClass = "MiniNewsPopup",
        WindowRect? bounds = null,
        bool topMost = true,
        bool popupStyle = true,
        bool hasCaption = false,
        bool toolWindow = true) =>
        new(
            Handle: handle,
            Pid: pid,
            ProcessStartUtc: DateTime.UtcNow.AddMinutes(-5),
            ImageName: image,
            ExecutablePath: path,
            Publisher: "Demo Corp",
            WindowTitle: title,
            WindowClass: windowClass,
            Bounds: bounds ?? new WindowRect(1560, 760, 1910, 1030),
            MonitorWorkArea: new WindowRect(0, 0, 1920, 1040),
            IsTopMost: topMost,
            IsPopupStyle: popupStyle,
            IsToolWindow: toolWindow,
            HasCaption: hasCaption,
            ObservedAt: DateTimeOffset.UtcNow);

    [Fact]
    public void PopupPolicy_Protects_System_Self_Shell_Large_And_Tiny_Windows()
    {
        var protectedPids = new HashSet<int> { 777 };

        // Protected process names / paths / self / ancestor / shell class
        Assert.False(PopupPolicy.Classify(CornerAdPopup(image: "explorer.exe", path: @"C:\Windows\explorer.exe"), 999).IsPopup);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(path: @"C:\Windows\System32\SomeTool.exe"), 999).IsPopup);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(pid: 999), 999).IsPopup);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(pid: 777), 999, protectedPids).IsPopup);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(windowClass: "Shell_TrayWnd"), 999).IsPopup);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(windowClass: "IME"), 999).IsPopup);

        // Large main window (>= 72% of work area)
        var mainBounds = new WindowRect(100, 50, 1700, 950);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(bounds: mainBounds, title: "AdWindow Main"), 999).IsPopup);

        // Tiny helper window (< 120x60)
        var tinyBounds = new WindowRect(1820, 990, 1910, 1035);
        Assert.False(PopupPolicy.Classify(CornerAdPopup(bounds: tinyBounds), 999).IsPopup);

        // Normal centered dialog without ad hints or topmost
        var normalDialog = new ObservedWindow(
            202, 4242, DateTime.UtcNow, "Notepad.exe", @"C:\Apps\Notepad.exe", "", "Save As", "#32770",
            new WindowRect(600, 300, 1100, 650), new WindowRect(0, 0, 1920, 1040),
            IsTopMost: false, IsPopupStyle: false, IsToolWindow: false, HasCaption: true, DateTimeOffset.UtcNow);
        Assert.False(PopupPolicy.Classify(normalDialog, 999).IsPopup);
    }

    [Fact]
    public void PopupPolicy_Classifies_Corner_Toast_TopMost_Borderless_And_Ad_Hints()
    {
        var corner = CornerAdPopup(title: "Update", windowClass: "CustomFloat", topMost: true, popupStyle: true, toolWindow: false, hasCaption: false);
        var resCorner = PopupPolicy.Classify(corner, 999);
        Assert.True(resCorner.IsPopup);
        Assert.Equal(PopupConfidence.High, resCorner.Confidence);
        Assert.Contains("corner_toast", resCorner.Signals);
        Assert.Contains("topmost", resCorner.Signals);
        Assert.Contains("borderless_popup", resCorner.Signals);

        var topMostTool = new ObservedWindow(
            303, 4242, DateTime.UtcNow, "Helper.exe", @"C:\Apps\Helper.exe", "", "Notice", "FloatClass",
            new WindowRect(500, 300, 820, 520), new WindowRect(0, 0, 1920, 1040),
            IsTopMost: true, IsPopupStyle: false, IsToolWindow: true, HasCaption: true, DateTimeOffset.UtcNow);
        var resTool = PopupPolicy.Classify(topMostTool, 999);
        Assert.True(resTool.IsPopup);
        Assert.Equal(PopupConfidence.Medium, resTool.Confidence);

        var adHintOnly = new ObservedWindow(
            404, 4242, DateTime.UtcNow, "Reader.exe", @"C:\Apps\Reader.exe", "", "每日推荐", "MainDialog",
            new WindowRect(400, 200, 1000, 700), new WindowRect(0, 0, 1920, 1040),
            IsTopMost: false, IsPopupStyle: false, IsToolWindow: false, HasCaption: true, DateTimeOffset.UtcNow);
        var resHint = PopupPolicy.Classify(adHintOnly, 999);
        Assert.True(resHint.IsPopup);
        Assert.Equal(PopupConfidence.High, resHint.Confidence);
        Assert.Contains("ad_hint", resHint.Signals);
    }

    [Fact]
    public void PopupEngine_Observe_Approve_Block_Dedupe_Safety_And_Persistence_Work()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var storePath = Path.Combine(_root.FullName, "popup-rules.json");
        var store = new PopupRuleStore(storePath);
        var closer = new StubCloser();
        var engine = new PopupEngine(store, closer, currentPid: 999, protectedPids: null, clock);
        var gate = new ApprovalGate(clock);

        var ad = CornerAdPopup();

        // Observe-only by default: records without closing.
        var ev1 = engine.HandleObserved(ad);
        Assert.NotNull(ev1);
        Assert.Equal(PopupAction.Recorded, ev1.Action);
        Assert.Empty(closer.ClosedCalls);

        // 10s burst deduplication suppresses duplicate record.
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(engine.HandleObserved(ad));

        // After dedupe window, records again.
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.NotNull(engine.HandleObserved(ad));
        Assert.Equal(2, engine.TotalRecordedCount);

        // Protected target cannot be proposed.
        var protectedReq = new PopupRuleChangeRequest(
            PopupRuleChangeKind.Add,
            PopupPolicy.MakeRuleId(@"C:\Windows\explorer.exe", null),
            "explorer.exe",
            @"C:\Windows\explorer.exe",
            null);
        Assert.False(gate.ProposePopupRuleChange(protectedReq));

        // Forged ruleId mismatch is rejected.
        var forgedReq = new PopupRuleChangeRequest(
            PopupRuleChangeKind.Add,
            "pop-000000000000",
            ad.ImageName,
            ad.ExecutablePath,
            null);
        Assert.False(gate.ProposePopupRuleChange(forgedReq));

        // Valid rule proposal & approval.
        var ruleId = PopupPolicy.MakeRuleId(ad.ExecutablePath, null);
        var addReq = new PopupRuleChangeRequest(PopupRuleChangeKind.Add, ruleId, ad.ImageName, ad.ExecutablePath, null);
        Assert.True(gate.ProposePopupRuleChange(addReq));
        var approved = gate.ApprovePopupRuleChange(addReq);
        Assert.NotNull(approved);

        // Consumed capability cannot be reused.
        Assert.True(engine.ApplyRuleChange(approved).Succeeded);
        Assert.Throws<InvalidOperationException>(() => engine.ApplyRuleChange(approved));

        // Blocking now triggers gentle closer, increments BlockedCount and persists.
        var blockedEv = engine.HandleObserved(ad);
        Assert.NotNull(blockedEv);
        Assert.Equal(PopupAction.Blocked, blockedEv.Action);
        Assert.Single(closer.ClosedCalls);
        Assert.Equal(1, engine.TotalBlockedCount);
        Assert.Equal(1, Assert.Single(engine.Rules).BlockedCount);

        // Large main window of the SAME approved process is NOT closed when WindowClass is null.
        var mainWin = CornerAdPopup(handle: 555, bounds: new WindowRect(80, 40, 1750, 960), windowClass: "MainAppWindow");
        var mainEv = engine.HandleObserved(mainWin);
        Assert.NotNull(mainEv);
        Assert.Equal(PopupAction.Recorded, mainEv.Action);
        Assert.Single(closer.ClosedCalls);

        // Turning BlockingEnabled off suppresses closing.
        engine.BlockingEnabled = false;
        var pausedEv = engine.HandleObserved(CornerAdPopup(handle: 777));
        Assert.NotNull(pausedEv);
        Assert.Equal(PopupAction.Recorded, pausedEv.Action);
        Assert.Single(closer.ClosedCalls);
        engine.BlockingEnabled = true;

        // Reloading from disk preserves rule and BlockedCount.
        engine.FlushSaves();
        var reloaded = new PopupEngine(store, new StubCloser(), 999, null, clock);
        Assert.Equal(ruleId, Assert.Single(reloaded.Rules).Id);
        Assert.Equal(1, reloaded.Rules[0].BlockedCount);

        // Class-scoped rule must STILL never close a large main window.
        var classRuleId = PopupPolicy.MakeRuleId(ad.ExecutablePath, "MainAppWindow");
        var classReq = new PopupRuleChangeRequest(PopupRuleChangeKind.Add, classRuleId, ad.ImageName, ad.ExecutablePath, "MainAppWindow");
        Assert.True(gate.ProposePopupRuleChange(classReq));
        Assert.True(engine.ApplyRuleChange(gate.ApprovePopupRuleChange(classReq)!).Succeeded);
        var classMainEv = engine.HandleObserved(mainWin with { Handle = 556 });
        Assert.NotNull(classMainEv);
        Assert.Equal(PopupAction.Recorded, classMainEv.Action);
        Assert.Single(closer.ClosedCalls);
        var rmClassReq = new PopupRuleChangeRequest(PopupRuleChangeKind.Remove, classRuleId, ad.ImageName, ad.ExecutablePath, "MainAppWindow");
        Assert.True(gate.ProposePopupRuleChange(rmClassReq));
        Assert.True(engine.ApplyRuleChange(gate.ApprovePopupRuleChange(rmClassReq)!).Succeeded);

        // Failed hook registration leaves IsMonitoring false and writes false to settings.
        var failMon = new StubMonitor { FailStart = true };
        bool? persistedMon = null;
        var popVm = new PopupsViewModel(
            new OverlayViewModel(),
            engine,
            failMon,
            getMonitorSetting: () => persistedMon ?? false,
            setMonitorSetting: v => persistedMon = v);
        popVm.IsMonitoring = true;
        Assert.False(popVm.IsMonitoring);
        Assert.False(persistedMon);

        // Expired approval returns null.
        Assert.True(gate.ProposePopupRuleChange(new PopupRuleChangeRequest(PopupRuleChangeKind.Remove, ruleId, ad.ImageName, ad.ExecutablePath, null)));
        clock.Advance(ApprovalGate.DefaultLifetime + TimeSpan.FromSeconds(1));
        Assert.Null(gate.ApprovePopupRuleChange(new PopupRuleChangeRequest(PopupRuleChangeKind.Remove, ruleId, ad.ImageName, ad.ExecutablePath, null)));

        // Valid removal persists & stops blocking.
        var removeReq = new PopupRuleChangeRequest(PopupRuleChangeKind.Remove, ruleId, ad.ImageName, ad.ExecutablePath, null);
        Assert.True(gate.ProposePopupRuleChange(removeReq));
        var approvedRemove = gate.ApprovePopupRuleChange(removeReq)!;
        Assert.True(engine.ApplyRuleChange(approvedRemove).Succeeded);
        Assert.Empty(engine.Rules);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void PopupRuleStore_Drops_Tampered_Protected_Entries_On_Load()
    {
        var storePath = Path.Combine(_root.FullName, "tampered.json");
        var badRule = new PopupBlockRule(
            PopupPolicy.MakeRuleId(@"C:\Windows\explorer.exe", null),
            "explorer.exe",
            @"C:\Windows\explorer.exe",
            null,
            true,
            DateTimeOffset.UtcNow);
        var goodRule = new PopupBlockRule(
            PopupPolicy.MakeRuleId(@"C:\Apps\Demo\Ad.exe", null),
            "Ad.exe",
            @"C:\Apps\Demo\Ad.exe",
            null,
            true,
            DateTimeOffset.UtcNow);
        File.WriteAllText(storePath, JsonSerializer.Serialize(new[] { badRule, goodRule }));

        var loaded = new PopupRuleStore(storePath).Load();
        Assert.Equal(goodRule.Id, Assert.Single(loaded).Id);
    }

    [Fact]
    public async Task PopupsViewModel_Overlay_TrayViewModel_And_Settings_Work_EndToEnd()
    {
        Loc.Apply("zh-Hans");
        var storePath = Path.Combine(_root.FullName, "vm-rules.json");
        var monitor = new StubMonitor();
        var closer = new StubCloser();
        var engine = new PopupEngine(new PopupRuleStore(storePath), closer, 999, null, TimeProvider.System);
        var settings = new AppSettings { Shell = ShellMode.Classic, ShowTrayIcon = true, MinimizeToTray = false };
        var savedCount = 0;
        bool? lastTrayVisible = null;

        monitor.OpenWindows.Add(CornerAdPopup());
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            settings,
            () => { },
            Page.Popups,
            new StubSecurityReader(),
            new StubSystemMeter(4L << 30, 8L << 30, 100L << 30, 200L << 30, cpu: 33),
            new ScanSession((_, _) => new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v4", ScanStatus.Complete, [], [])),
            popupEngine: engine,
            popupMonitor: monitor,
            onTrayVisibilityChanged: v => lastTrayVisible = v,
            saveSettingsNow: () => savedCount++);
        try
        {
            Assert.True(main.IsPopups);
            Assert.True(main.ShowsThisPc);
            // Classic highlights parent Security tab when on Popups.
            Assert.True(main.Security.IsSelected);

            main.Popups.ScanOpenWindowsCommand.Execute(null);
            var row = Assert.Single(main.Popups.Events);
            Assert.True(row.CanBlock);

            main.Popups.BlockEventCommand.Execute(row);
            Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
            await main.Overlay.ConfirmCommand.ExecuteAsync(null);
            Assert.True(main.Overlay.IsResult && !main.Overlay.IsFailedResult);
            Assert.Single(main.Popups.Rules);
            main.Overlay.CloseCommand.Execute(null);

            main.Popups.RemoveRuleCommand.Execute(main.Popups.Rules[0]);
            await main.Overlay.ConfirmCommand.ExecuteAsync(null);
            Assert.Empty(main.Popups.Rules);

            main.ShowTrayIcon = false;
            Assert.False(lastTrayVisible);
            main.MinimizeToTray = true;
            Assert.True(savedCount >= 2);

            // TrayViewModel metrics & stats.
            Page? opened = null;
            var shownMain = false;
            var exited = false;
            var trayVm = new TrayViewModel(
                new StubSystemMeter(4L << 30, 8L << 30, 100L << 30, 200L << 30, cpu: 42),
                () => HealthSnapshot.Sample,
                () => (true, 5, 2),
                p => opened = p,
                () => shownMain = true,
                () => exited = true);
            Assert.Equal("42%", trayVm.CpuText);
            Assert.Equal("50%", trayVm.MemoryText);
            Assert.Equal(Loc.Format("Tray_PopupActive", 5, 2), trayVm.PopupStatusText);
            trayVm.OpenPageCommand.Execute(Page.Popups);
            trayVm.ShowMainCommand.Execute(null);
            trayVm.ExitCommand.Execute(null);
            Assert.Equal(Page.Popups, opened);
            Assert.True(shownMain);
            Assert.True(exited);

            // AppSettings round-trip persists all 4 new flags.
            var settingsPath = Path.Combine(_root.FullName, "settings.json");
            var settingsStore = new SettingsStore(settingsPath);
            var original = new AppSettings
            {
                Shell = ShellMode.Simple,
                ShowTrayIcon = false,
                MinimizeToTray = true,
                PopupMonitorEnabled = false,
                PopupBlockingEnabled = false,
            };
            Assert.True(settingsStore.Save(original));
            var loaded = settingsStore.Load();
            Assert.False(loaded.ShowTrayIcon);
            Assert.True(loaded.MinimizeToTray);
            Assert.False(loaded.PopupMonitorEnabled);
            Assert.False(loaded.PopupBlockingEnabled);
        }
        finally
        {
            main.Detach();
        }
    }
}

using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class ApprovalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-approval-");

    public void Dispose() => _root.Delete(recursive: true);

    private string Folder(string token) => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Path.Combine(_root.FullName, "local"),
        _ => Path.Combine(_root.FullName, "other"),
    };

    private string Write(string relative, int bytes = 32, int ageDays = 3)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    private ScanSnapshot Scan(params ScanRule[] rules) =>
        new Scanner(new FileReader(), Folder, TimeProvider.System)
            .Scan(rules, "tester", ScanRules.Version, TestContext.Current.CancellationToken);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Duplicate_approval_returns_null()
    {
        Write(@"local\Temp\a.tmp");
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);
        var plan = ScanPlans.Plan(snapshot, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate();

        Assert.True(gate.Propose(plan, snapshot));
        var approved = gate.Approve(plan, snapshot);
        Assert.NotNull(approved);
        Assert.Null(gate.Approve(plan, snapshot));
        Assert.Null(gate.Approve());
    }

    [Fact]
    public void Expired_proposal_clears_pending_and_cannot_be_approved()
    {
        Write(@"local\Temp\a.tmp");
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);
        var plan = ScanPlans.Plan(snapshot, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate(clock, TimeSpan.FromMinutes(5));

        Assert.True(gate.Propose(plan, snapshot));
        clock.Now = clock.Now.AddMinutes(6);

        Assert.Null(gate.Pending);
        Assert.Null(gate.Approve(plan, snapshot));

        Assert.True(gate.Propose(plan));
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Null(gate.Approve());
    }

    [Fact]
    public void Rescan_after_proposal_invalidates_approval()
    {
        Write(@"local\Temp\a.tmp");
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var first = Scan(rule);
        var plan = ScanPlans.Plan(first, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate();

        Assert.True(gate.Propose(plan, first));
        var second = Scan(rule);

        Assert.NotEqual(first.ScanId, second.ScanId);
        Assert.Null(gate.Approve(plan, second));
    }

    [Fact]
    public void Modified_snapshot_or_plan_invalidates_approval()
    {
        Write(@"local\Temp\a.tmp", 16);
        Write(@"local\Temp\b.tmp", 16);
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);
        var plan = ScanPlans.Plan(snapshot, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate();

        // Snapshot changed (different file size => different content hash).
        var tamperedFile = snapshot.Candidates[0].Files[0] with
        {
            Facts = snapshot.Candidates[0].Files[0].Facts with { Bytes = 999 },
        };
        var tamperedSnapshot = snapshot with
        {
            Candidates = [snapshot.Candidates[0] with { Files = [tamperedFile, snapshot.Candidates[0].Files[1]] }],
        };
        Assert.True(gate.Propose(plan, snapshot));
        Assert.Null(gate.Approve(plan, tamperedSnapshot));

        // Plan changed (different ExactBytes => different plan hash).
        var tamperedPlan = plan with { ExactBytes = 999 };
        Assert.True(gate.Propose(plan, snapshot));
        Assert.Null(gate.Approve(tamperedPlan, snapshot));

        // Propose rejects mismatched plan/snapshot upfront.
        Assert.False(gate.Propose(plan, tamperedSnapshot));
    }

    [Fact]
    public void Protected_real_rules_and_sample_items_are_refused()
    {
        Write(@"local\Keep\important.bin");
        var protectedRule = new ScanRule("protected.keep", Risk.Protected, false, @"%LocalAppData%\Keep");
        var snapshot = Scan(protectedRule);
        var candidates = ScanPlans.Candidates(snapshot);
        Assert.Throws<InvalidOperationException>(() => Planner.FromSelection(candidates, new HashSet<string> { protectedRule.Id }));

        var gate = new ApprovalGate();
        var forgedRealPlan = new OperationPlan([new PlanEntry(protectedRule.Id, ActionKind.Clean) { Risk = Risk.Protected }])
        {
            ScanId = snapshot.ScanId,
            SnapshotHash = snapshot.ContentHash(),
        };
        Assert.Throws<InvalidOperationException>(() => gate.Propose(forgedRealPlan, snapshot));

        // Even if the entry lies about Risk=Low, the snapshot rule rejects it as Protected.
        var downgradedPlan = new OperationPlan([new PlanEntry(protectedRule.Id, ActionKind.Clean) { Risk = Risk.Low }])
        {
            ScanId = snapshot.ScanId,
            SnapshotHash = snapshot.ContentHash(),
        };
        Assert.Throws<InvalidOperationException>(() => gate.Propose(downgradedPlan, snapshot));

        // Legacy sample protected item is still refused.
        Assert.Throws<InvalidOperationException>(() => gate.Propose(new OperationPlan([new PlanEntry("wsl", ActionKind.Clean, 41.2)])));
    }

    [Fact]
    public void Default_selection_uses_entry_risk_for_real_rules()
    {
        Assert.True(Planner.IsSelectedByDefault(new PlanEntry("custom.low", ActionKind.Clean) { Risk = Risk.Low }));
        Assert.False(Planner.IsSelectedByDefault(new PlanEntry("custom.review", ActionKind.Clean) { Risk = Risk.Review }));
        Assert.False(Planner.IsSelectedByDefault(new PlanEntry("custom.protected", ActionKind.Clean) { Risk = Risk.Protected }));
    }

    [Fact]
    public void Snapshot_hash_tracks_rule_age_action_and_targets()
    {
        Write(@"local\Temp\a.tmp");
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp", "*", MinAgeDays: 1, Action: CleanAction.Delete);
        var baseSnap = Scan(rule);
        var changedAge = baseSnap with { Candidates = [baseSnap.Candidates[0] with { Rule = rule with { MinAgeDays = 7 } }] };
        var changedAction = baseSnap with { Candidates = [baseSnap.Candidates[0] with { Rule = rule with { Action = CleanAction.Quarantine } }] };
        var changedTarget = baseSnap with { Candidates = [baseSnap.Candidates[0] with { Rule = rule with { Targets = [new(@"%LocalAppData%\Temp", "*.tmp")] } }] };

        Assert.NotEqual(baseSnap.ContentHash(), changedAge.ContentHash());
        Assert.NotEqual(baseSnap.ContentHash(), changedAction.ContentHash());
        Assert.NotEqual(baseSnap.ContentHash(), changedTarget.ContentHash());
    }

    [Fact]
    public void Approved_execution_cannot_be_run_twice()
    {
        Write(@"local\Temp\a.tmp");
        var rule = new ScanRule("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp");
        var snapshot = Scan(rule);
        var plan = ScanPlans.Plan(snapshot, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate();
        Assert.True(gate.Propose(plan, snapshot));
        var approval = gate.Approve(plan, snapshot)!;

        var scope = FileCleaner.CreateScope(_root.FullName);
        var journal = new OperationJournal(Path.Combine(_root.FullName, "journal"));
        var cleaner = new FileCleaner();
        var quarantine = cleaner.CreateQuarantineStore(Path.Combine(_root.FullName, "quarantine"), TimeProvider.System, scope);
        var engine = new CleanupEngine(cleaner, Folder, journal, quarantine, scope, TimeProvider.System);

        var summary = engine.Execute(approval, [rule], TestContext.Current.CancellationToken);
        Assert.Single(summary.Files);
        Assert.True(approval.IsConsumed);
        Assert.Throws<InvalidOperationException>(() => engine.Execute(approval, [rule], TestContext.Current.CancellationToken));
    }
}

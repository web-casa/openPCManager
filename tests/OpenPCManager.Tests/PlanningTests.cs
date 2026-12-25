using OpenPCManager.Core;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class PlanningTests
{
    private static IReadOnlyList<CleanupCandidate> All => SampleCatalog.Candidates;

    [Fact]
    public void Home_numbers_match_the_catalog()
    {
        Assert.Equal(5.2, HealthSnapshot.Sample.CleanableGb);
        Assert.Equal(12.2, HealthSnapshot.Sample.NeedsReviewGb);
        Assert.Equal(Planner.Build(All).TotalGb, HealthSnapshot.Sample.CleanableGb);
        Assert.Equal(SampleCatalog.Leftovers.Count, HealthSnapshot.Sample.Leftovers);
        Assert.Equal(SampleCatalog.Startup.Count, HealthSnapshot.Sample.StartupSuggested);
    }

    [Fact]
    public void Default_plan_takes_low_risk_only_and_needs_no_network()
    {
        var plan = Planner.Build(All);

        Assert.All(plan.Entries, e => Assert.Equal(Risk.Low, All.Single(c => c.Id == e.Id).Risk));
        Assert.False(plan.NeedsNetwork);
        Assert.Equal(14.8, plan.ShortfallGb(20));
    }

    [Fact]
    public void Review_items_are_added_only_when_ticked()
    {
        var plan = Planner.Build(All, new HashSet<string> { "npm" });

        Assert.Equal(9.0, plan.TotalGb);
        Assert.True(plan.NeedsNetwork);
        Assert.DoesNotContain(plan.Entries, e => e.Id is "gradle" or "nuget");
    }

    [Fact]
    public void Protected_items_can_never_be_planned()
    {
        Assert.Throws<InvalidOperationException>(() => Planner.FromSelection(All, new HashSet<string> { "wsl" }));
        Assert.DoesNotContain(Planner.Build(All, new HashSet<string> { "wsl", "models" }).Entries, e => e.Id is "wsl" or "models");
    }

    [Fact]
    public void Plan_id_follows_content_not_order()
    {
        var plan = Planner.Build(All);
        var reversed = new OperationPlan(plan.Entries.Reverse().ToList());
        var smaller = new OperationPlan(plan.Entries.Skip(1).ToList());

        Assert.Equal(plan.Id, reversed.Id);
        Assert.NotEqual(plan.Id, smaller.Id);
        Assert.NotEqual(plan.Id, new OperationPlan(plan.Entries.Select(e => e with { NeedsNetwork = true }).ToList()).Id);
    }

    [Theory]
    [InlineData("释放 20 GB", 20)]
    [InlineData("腾出20g", 20)]
    [InlineData("free up 7.5 gb", 7.5)]
    [InlineData("释放 ２０ GB", 20)]
    [InlineData("ｆｒｅｅ　２０ｇｂ", 20)]
    public void Space_phrases_are_understood(string text, double expected)
    {
        Assert.True(CommandParser.TryParseSpaceTarget(text, out var gb));
        Assert.Equal(expected, gb);
    }

    [Theory]
    [InlineData("清理")]
    [InlineData("释放 0 GB")]
    [InlineData("删除 20 GB")]
    [InlineData("释放 ١٠ GB")]
    [InlineData("释放 100001 GB")]
    [InlineData("")]
    public void Other_text_is_not_a_space_goal(string text) =>
        Assert.False(CommandParser.TryParseSpaceTarget(text, out _));

    [Fact]
    public void Parsing_never_throws_on_random_input()
    {
        const string alphabet = "释放腾出清freupGBgb 0123456789.-+eE０１２９．　١\uD800\uDC00\0\n";
        var random = new Random(1234);
        for (var i = 0; i < 20_000; i++)
        {
            var text = new string([.. Enumerable.Range(0, random.Next(0, 16)).Select(_ => alphabet[random.Next(alphabet.Length)])]);
            CommandParser.TryParseSpaceTarget(text, out var fromPhrase);
            SpaceGoal.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var fromBox);

            Assert.InRange(fromPhrase, 0, SpaceGoal.MaxGb);
            Assert.InRange(fromBox, 0, SpaceGoal.MaxGb);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-10")]
    [InlineData("0")]
    [InlineData("100001")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void Invalid_goals_are_refused(string text) =>
        Assert.False(SpaceGoal.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out _));

    [Fact]
    public void A_small_remaining_gap_is_not_reported_as_reached() =>
        Assert.Equal(0.1, Planner.Build(All).ShortfallGb(5.24));

    [Fact]
    public void Only_low_risk_files_and_backable_leftovers_start_ticked()
    {
        var ticked = SampleCatalog.Leftovers.Where(Planner.IsSelectedByDefault).Select(e => e.Id);

        Assert.Equal(["menu", "autorun"], ticked);
        Assert.DoesNotContain(SampleCatalog.Startup, Planner.IsSelectedByDefault);
        Assert.False(Planner.IsSelectedByDefault(new PlanEntry("crashdumps", ActionKind.Clean)));
        Assert.False(Planner.IsSelectedByDefault(new PlanEntry("wsl", ActionKind.Clean)));
    }

    [Fact]
    public void A_proposal_can_be_approved_only_once()
    {
        var gate = new ApprovalGate();
        Assert.Null(gate.Approve());
        Assert.False(gate.Propose(new OperationPlan([])));

        Assert.True(gate.Propose(Planner.Build(All)));
        Assert.NotNull(gate.Approve());
        Assert.Null(gate.Approve());

        gate.Propose(Planner.Build(All));
        gate.Cancel();
        Assert.Null(gate.Approve());
    }

    [Fact]
    public void The_gate_refuses_protected_items_built_by_hand()
    {
        var gate = new ApprovalGate();
        var plan = new OperationPlan([new PlanEntry("wsl", ActionKind.Clean, 41.2)]);

        Assert.Throws<InvalidOperationException>(() => gate.Propose(plan));
        Assert.Null(gate.Approve());
    }
}

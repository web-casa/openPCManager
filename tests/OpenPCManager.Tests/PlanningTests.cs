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
        Assert.Equal(11.6, HealthSnapshot.Sample.NeedsReviewGb);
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
    }

    [Theory]
    [InlineData("释放 20 GB", 20)]
    [InlineData("腾出20g", 20)]
    [InlineData("free up 7.5 gb", 7.5)]
    public void Space_phrases_are_understood(string text, double expected)
    {
        Assert.True(CommandParser.TryParseSpaceTarget(text, out var gb));
        Assert.Equal(expected, gb);
    }

    [Theory]
    [InlineData("清理")]
    [InlineData("释放 0 GB")]
    [InlineData("删除 20 GB")]
    [InlineData("")]
    public void Other_text_is_not_a_space_goal(string text) =>
        Assert.False(CommandParser.TryParseSpaceTarget(text, out _));
}

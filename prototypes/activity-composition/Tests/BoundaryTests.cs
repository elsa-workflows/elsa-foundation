using Innovation.ActivityComposition.Foundation;
using Xunit;
using static Innovation.ActivityComposition.Tests.Example;

namespace Innovation.ActivityComposition.Tests;

public sealed class BoundaryTests
{
    private readonly ActivityProjection _projection = new(Structures(), Catalog());
    private readonly ExecutionAnalysis _analysis = new CompositionCatalog().WithSuspension().Build(ExecutionRules.Children);

    [Theory]
    [InlineData("delay-v1", "Composition/MaySuspend")]
    [InlineData("custom-v1", "Composition/UnknownSuspension")]
    [InlineData("write-v1", null)]
    public async Task Strict_policy_distinguishes_possible_wait_from_missing_evidence(string version, string? code)
    {
        var root = await _projection.ReadAsync(Steps(Branch(Leaf("work", version))));
        var issue = NonSuspendingBody.Validate(_analysis.Analyze(root));
        Assert.Equal(code, issue?.Type);
        if (code != null) Assert.Equal("steps/Sequence.Activities/check/If.Then/work", issue!.Path);
    }

    [Fact]
    public async Task Dead_branch_still_needs_a_graph_boundary_but_cannot_suspend_this_run()
    {
        var root = await _projection.ReadAsync(Branch(
            Steps(Leaf("pause", "delay-v1"), Leaf("done", "complete-v1")),
            Leaf("log", "write-v1"), condition: false));
        Assert.Null(NonSuspendingBody.Validate(_analysis.Analyze(root)));
        var placement = CompletePlacement.Check(new Placement(root, new Context()));
        Assert.Equal("done", Assert.Single(placement.Missing).Node.NodeId);
    }

    [Fact]
    public async Task Missing_structure_handler_marks_both_checks_incomplete()
    {
        var original = Steps(Leaf("done", "complete-v1"));
        var root = await _projection.ReadAsync(original with { Structure = new("partner.unknown", "1", original.Structure!.Payload) });
        var placement = CompletePlacement.Check(new Placement(root, new Context()));
        Assert.Equal("steps", Assert.Single(placement.Incomplete).Path);
        Assert.Equal("Composition/UnknownSuspension", NonSuspendingBody.Validate(_analysis.Analyze(root))?.Type);
    }
}

using Elsa.Workflows.Runtime.Graph.Models;
using Xunit;
using static Elsa.Workflows.Runtime.Graph.Tests.GraphHarness;

namespace Elsa.Workflows.Runtime.Graph.Tests;

/// <summary>A child that completes with Break: a connection from its Break port handles it, otherwise it ends the Flowchart.</summary>
public sealed class FlowchartBreakTests
{
    [Fact]
    public void A_connected_break_runs_what_it_leads_to_and_the_flowchart_ends_with_done()
    {
        var run = Run(null,
            [new("block", [FlowchartOutcomes.Break]), new("on-done"), new("on-break"), new("after")],
            [Connection("block", "on-done"), Connection("block", "on-break", FlowchartOutcomes.Break), Connection("on-break", "after")],
            startNodeId: "block");

        Assert.Equal(["block", "on-break", "after"], run.Order);
        Assert.Equal((GraphRunStatus.Completed, FlowchartOutcomes.Done), (run.Status, run.Outcome));
    }

    [Fact]
    public void A_connected_break_leaves_parallel_branches_running_and_joins_them()
    {
        var run = Run(null,
            [new("fork"), new("block", [FlowchartOutcomes.Break]), new("sibling"), new("join")],
            [
                Connection("fork", "block"), Connection("fork", "sibling"),
                Connection("block", "join", FlowchartOutcomes.Break), Connection("sibling", "join")
            ],
            startNodeId: "fork");

        Assert.Equal(["fork", "block", "sibling", "join"], run.Order);
        Assert.Equal((GraphRunStatus.Completed, FlowchartOutcomes.Done), (run.Status, run.Outcome));
    }

    [Theory]
    [InlineData(FlowchartOutcomes.Break)]
    [InlineData(FlowchartOutcomes.Done, FlowchartOutcomes.Break)]
    public void A_break_nothing_is_connected_to_ends_the_flowchart_with_break(params string[] outcomes)
    {
        var run = Run(null, [new("block", outcomes), new("on-done")], [Connection("block", "on-done")], startNodeId: "block");

        Assert.Equal(["block"], run.Order);
        Assert.Equal((GraphRunStatus.Completed, FlowchartOutcomes.Break), (run.Status, run.Outcome));
    }
}

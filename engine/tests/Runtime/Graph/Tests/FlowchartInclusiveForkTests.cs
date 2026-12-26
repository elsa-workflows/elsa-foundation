using Elsa.Workflows.Runtime.Graph.Internal.Policies;
using Elsa.Workflows.Runtime.Graph.Models;
using Xunit;
using static Elsa.Workflows.Runtime.Graph.Tests.GraphHarness;

namespace Elsa.Workflows.Runtime.Graph.Tests;

/// <summary>
/// Spec 1208 (FR-031, Q4) on the engine Flowchart engine: a completion may select several outcomes, and two selected
/// outcomes that lead to one node are two arrivals at its implicit join, which runs it once. Restored from the old core's
/// <c>FlowchartInclusiveForkTests</c>, deleted around #6716 (#6726, #6801). The two tests that read the activity runtime's
/// recorded outcomes are covered on the engine by <c>SwitchMatchAnyEngineTests</c>.
/// </summary>
public sealed class FlowchartInclusiveForkTests
{
    private static readonly Probe Fork = new("node-fork", ["A", "B"]);

    private static FlowchartConnection[] ThreeWayFork(string afterC = "node-join") =>
    [
        Connection("node-fork", "node-a", "A"),
        Connection("node-fork", "node-b", "B"),
        Connection("node-fork", "node-c", "C"),
        Connection("node-a", "node-join"),
        Connection("node-b", "node-join"),
        Connection("node-c", afterC)
    ];

    [Theory]
    [InlineData(FlowchartPolicyKinds.DeadPathJoin)]
    [InlineData(FlowchartPolicyKinds.ReachabilityJoin)]
    public void Two_of_three_selected_outcomes_run_their_paths_and_the_join_runs_once_after_both(string joinPolicy)
    {
        var run = Run(joinPolicy, [Fork, new("node-a"), new("node-b"), new("node-c"), new("node-join")], ThreeWayFork(), startNodeId: "node-fork");

        Assert.Equal(GraphRunStatus.Completed, run.Status);
        Assert.Contains("node-a", run.Order);
        Assert.Contains("node-b", run.Order);
        Assert.DoesNotContain("node-c", run.Order);
        Assert.Single(run.Order, node => node == "node-join");
        var order = run.Order.ToList();
        Assert.True(order.IndexOf("node-join") > order.IndexOf("node-a") && order.IndexOf("node-join") > order.IndexOf("node-b"),
            $"The join ran before both selected paths: {string.Join(", ", run.Order)}.");
    }

    [Fact]
    public void The_unselected_outcome_is_recorded_dead_under_the_dead_path_policy()
    {
        var run = Run(FlowchartPolicyKinds.DeadPathJoin, [Fork, new("node-a"), new("node-b"), new("node-c"), new("node-join")], ThreeWayFork(), startNodeId: "node-fork");

        var dead = run.DiagnosticMessages(FlowchartDiagnosticKind.DeadPath);
        Assert.Contains(dead, message => message.Contains("node-fork:C->node-c", StringComparison.Ordinal));
        Assert.DoesNotContain(dead, message => message.Contains("node-fork:A->node-a", StringComparison.Ordinal));
        Assert.DoesNotContain(dead, message => message.Contains("node-fork:B->node-b", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_selected_outcomes_connected_to_one_node_run_it_once()
    {
        var run = Run(FlowchartPolicyKinds.DeadPathJoin, [Fork, new("node-target")],
            [Connection("node-fork", "node-target", "A"), Connection("node-fork", "node-target", "B")], startNodeId: "node-fork");

        Assert.True(run.Status == GraphRunStatus.Completed, $"Status {run.Status}; order: {string.Join(", ", run.Order)}; {run.FaultMessage}");
        Assert.Single(run.Order, node => node == "node-target");
        Assert.Contains(run.DiagnosticMessages(FlowchartDiagnosticKind.Joined),
            message => message.Contains("fired after 2 active arrival(s)", StringComparison.Ordinal));
    }

    // The earlier of two arrivals from one completion at one target is not waiting on another source, so no join-wait
    // diagnostic is recorded for a node with a single inbound source.
    [Theory]
    [InlineData(FlowchartPolicyKinds.DeadPathJoin)]
    [InlineData(FlowchartPolicyKinds.ReachabilityJoin)]
    public void Two_selected_outcomes_connected_to_one_node_record_no_join_wait(string joinPolicy)
    {
        var run = Run(joinPolicy, [Fork, new("node-target")],
            [Connection("node-fork", "node-target", "A"), Connection("node-fork", "node-target", "B")], startNodeId: "node-fork");

        Assert.Equal(GraphRunStatus.Completed, run.Status);
        Assert.Single(run.Order, node => node == "node-target");
        Assert.Empty(run.DiagnosticMessages(FlowchartDiagnosticKind.Waiting));
    }

    // A real join wait stays visible: when the target also waits on another source, one wait is recorded.
    [Fact]
    public void Two_selected_outcomes_at_a_join_with_another_pending_source_record_one_join_wait()
    {
        var run = Run(FlowchartPolicyKinds.DeadPathJoin,
            [new("node-start"), Fork, new("node-other"), new("node-join")],
            [
                Connection("node-start", "node-fork"),
                Connection("node-start", "node-other"),
                Connection("node-fork", "node-join", "A"),
                Connection("node-fork", "node-join", "B"),
                Connection("node-other", "node-join")
            ],
            startNodeId: "node-start");

        Assert.Equal(GraphRunStatus.Completed, run.Status);
        Assert.Single(run.Order, node => node == "node-join");
        Assert.Single(run.DiagnosticMessages(FlowchartDiagnosticKind.Waiting), message => message.Contains("'node-join'", StringComparison.Ordinal));
        var order = run.Order.ToList();
        Assert.True(order.IndexOf("node-join") > order.IndexOf("node-fork") && order.IndexOf("node-join") > order.IndexOf("node-other"),
            $"The join ran before both sources: {string.Join(", ", run.Order)}.");
    }

    // A node that carries a routing policy schedules through the policy applier. Two selected outcomes that lead to one
    // node are two answers from one source, so the node runs once there too.
    [Theory]
    [InlineData(FlowchartPolicyKinds.InclusiveFork)]
    [InlineData(FlowchartPolicyKinds.Decision)]
    [InlineData(FlowchartPolicyKinds.DirectContinuation)]
    [InlineData(FlowchartPolicyKinds.FirstWins)]
    public void Two_selected_outcomes_connected_to_one_node_run_it_once_under_a_node_policy(string nodePolicy)
    {
        var run = Run(FlowchartPolicyKinds.DeadPathJoin, [Fork, new("node-target"), new("node-after")],
            [
                Connection("node-fork", "node-target", "A"),
                Connection("node-fork", "node-target", "B"),
                Connection("node-target", "node-after")
            ],
            startNodeId: "node-fork",
            nodeMetadata: new Dictionary<string, FlowchartNodeMetadata> { ["node-fork"] = new(nodePolicy) });

        Assert.True(run.Status == GraphRunStatus.Completed, $"Status {run.Status}; order: {string.Join(", ", run.Order)}; {run.FaultMessage}");
        Assert.Single(run.Order, node => node == "node-target");
        Assert.Single(run.Order, node => node == "node-after");
    }

    // S has A->T and B->T and selects only A. The untaken B->T must not carry deadness through T while T runs, or J
    // (behind T's successor N and a parallel W) fires early on W plus a dead N and again when N's live arrival comes.
    [Theory]
    [InlineData(FlowchartPolicyKinds.DeadPathJoin)]
    [InlineData(FlowchartPolicyKinds.ReachabilityJoin)]
    public void An_untaken_connection_to_a_reached_node_carries_no_deadness_through_it(string joinPolicy)
    {
        var run = Run(joinPolicy,
            [new("node-start"), new("node-if", ["True"]), new("node-t"), new("node-n"), new("node-w"), new("node-j")],
            [
                Connection("node-start", "node-if"),
                Connection("node-start", "node-w"),
                Connection("node-if", "node-t", "True"),
                Connection("node-if", "node-t", "False"),
                Connection("node-t", "node-n"),
                Connection("node-n", "node-j"),
                Connection("node-w", "node-j")
            ],
            startNodeId: "node-start");

        Assert.True(run.Status == GraphRunStatus.Completed, $"Status {run.Status}; order: {string.Join(", ", run.Order)}; {run.FaultMessage}");
        Assert.Single(run.Order, node => node == "node-t");
        Assert.Single(run.Order, node => node == "node-n");
        Assert.Single(run.Order, node => node == "node-j");
        var order = run.Order.ToList();
        Assert.True(order.IndexOf("node-j") > order.IndexOf("node-n") && order.IndexOf("node-j") > order.IndexOf("node-w"),
            $"The join ran before both of its branches: {string.Join(", ", run.Order)}.");
    }

    [Theory]
    [InlineData(FlowchartPolicyKinds.DeadPathJoin)]
    [InlineData(FlowchartPolicyKinds.ReachabilityJoin)]
    public void An_empty_selection_ends_its_path_while_a_parallel_branch_keeps_running(string joinPolicy)
    {
        var run = Run(joinPolicy,
            [new("node-start"), new("node-quiet", []), new("node-after-quiet"), new("node-parallel"), new("node-after-parallel")],
            [
                Connection("node-start", "node-quiet"),
                Connection("node-start", "node-parallel"),
                Connection("node-quiet", "node-after-quiet", "A"),
                Connection("node-quiet", "node-after-quiet"),
                Connection("node-parallel", "node-after-parallel")
            ],
            startNodeId: "node-start");

        Assert.Equal(GraphRunStatus.Completed, run.Status);
        Assert.Contains("node-quiet", run.Order);
        Assert.DoesNotContain("node-after-quiet", run.Order);
        Assert.Contains("node-parallel", run.Order);
        Assert.Contains("node-after-parallel", run.Order);
    }

    // Spec 1208: any activity may select several of its outcomes; here the C path leads elsewhere and stays dead.
    [Theory]
    [InlineData(FlowchartPolicyKinds.DeadPathJoin)]
    [InlineData(FlowchartPolicyKinds.ReachabilityJoin)]
    public void An_activity_selects_two_outcomes_and_the_join_runs_once_after_both(string joinPolicy)
    {
        var run = Run(joinPolicy, [Fork, new("node-a"), new("node-b"), new("node-c"), new("node-join"), new("node-after-c")],
            ThreeWayFork(afterC: "node-after-c"), startNodeId: "node-fork");

        Assert.True(run.Status == GraphRunStatus.Completed, $"Status {run.Status}; order: {string.Join(", ", run.Order)}; {run.FaultMessage}");
        Assert.DoesNotContain("node-c", run.Order);
        Assert.DoesNotContain("node-after-c", run.Order);
        Assert.Single(run.Order, node => node == "node-join");
        var order = run.Order.ToList();
        Assert.True(order.IndexOf("node-join") > order.IndexOf("node-a") && order.IndexOf("node-join") > order.IndexOf("node-b"),
            $"The join ran before both selected paths: {string.Join(", ", run.Order)}.");
    }
}

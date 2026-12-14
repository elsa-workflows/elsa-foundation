using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Kernel.Native;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6727: the incident strategy a publication pins. A faulted activity raises an incident.
/// Under Fault, as the designer's runtime, it stays faulted, its parent is told and may fault in turn, and the run ends
/// faulted with the first incident's fault once no scheduled work is left.
/// Under ContinueWithIncidents (ADR 0101 decision 3) it ends with no outcome, its composite hears outcome Faulted,
/// sibling branches carry on, and the run ends Finished with its incident.
/// A strategy this host cannot run is refused at publication, on the root.
/// </summary>
public sealed class IncidentStrategyKernelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_Fault_the_other_branch_runs_and_the_run_faults_with_the_first_incident(bool installed)
    {
        var turn = await RunAsync(IncidentStrategyBuiltIns.FaultReference, installed);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("acme.line.invalid", turn.SubStatus);
        Assert.Contains("Order line 1 is invalid.", turn.Output?.ToJsonString(), StringComparison.Ordinal);
        Assert.True(Has(turn, "c:", "line-2"), string.Join(Environment.NewLine, turn.Recorded));
        Assert.Single(Entries(turn, "i:", "line-1"));
        Assert.Single(Entries(turn, "i:", "root"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_Fault_another_branch_can_reach_its_wait_but_does_not_hold_the_run_open(bool installed)
    {
        var wait = Node("line-2", Types.Event, [Literal("EventName", "approval", "String")]);
        var turn = await RunAsync(IncidentStrategyBuiltIns.FaultReference, installed, wait);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("acme.line.invalid", turn.SubStatus);
        Assert.Single(Entries(turn, "i:", "line-1"));
        Assert.Single(Entries(turn, "i:", "root"));
        Assert.Single(Entries(turn, "x:", "line-2"));
        Assert.False(Has(turn, "c:", "line-2"));
        Assert.Empty(turn.Native.Waits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_ContinueWithIncidents_the_other_branch_runs_and_the_run_finishes_with_the_incident(bool installed)
    {
        // The designer's runtime left this run Running with the Parallel faulted; ADR 0101 decision 3 finishes it.
        var turn = await RunAsync(IncidentStrategyBuiltIns.ContinueWithIncidentsReference, installed);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(Has(turn, "c:", "line-2"));
        Assert.True(Has(turn, "c:", "root"));
        Assert.Single(Entries(turn, "i:", "line-1"));
        Assert.Empty(Entries(turn, "i:", "root"));
        Assert.False(Has(turn, "x:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_faulted_branch_does_not_count_toward_a_parallels_threshold()
    {
        // With a threshold of one, the first branch to end joins; a branch that faulted has not ended well, so line 2 joins.
        // Branches run in order, so line 1 faults first; were it cancelled instead, its single incident would be missing.
        var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Lines(threshold: 1)),
            IncidentStrategyBuiltIns.ContinueWithIncidentsReference)));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(Has(turn, "c:", "line-2"));
        Assert.False(Has(turn, "x:", "line-2"));
        Assert.Single(Entries(turn, "i:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_loop_ended_by_a_fault_writes_no_capture()
    {
        // acme.import-orders keeps what the poll ends with; the poll's body faults, so the loop produced nothing and the
        // variable keeps what it held. A loop has no result a document can capture (the mapper refuses one), so the capture
        // is put on the kernel node itself: a completion would have written its null result into the variable.
        var poll = Node("poll", Types.While, [Literal("Condition", true, "Boolean")],
            Structure("elsa.while.structure", new { body = "line-1" }), [Slot("While.Body", Fault("line-1"))]);
        var root = Sequence("root", poll, SetOutput("last", "last", VariableRead("value", "v-last")));
        var workflow = NativeExecutableMapper.Map(WithIncidentStrategy(Executable(root, Variable("v-last", "Last", "kept")),
            IncidentStrategyBuiltIns.ContinueWithIncidentsReference));
        workflow.Nodes["poll"].Captures["Last"] = "";

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("\"kept\"", (turn.Output as JsonObject)?["last"]?.ToJsonString());
        Assert.True(Has(turn, "f:", "poll"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_loop_whose_body_faults_starts_no_further_pass()
    {
        // acme.import-orders polls a supplier while true, retrying each call while true; the call faults deep in both
        // bodies. Each body runs to its end, neither loop starts another pass, and the other line still runs: a loop that
        // started another pass would raise an incident on every pass without end.
        var call = Sequence("call", Fault("line-1"), WriteLine("logged", Literal("text", "Supplier call logged.")));
        var retry = Node("retry", Types.While, [Literal("Condition", true, "Boolean")],
            Structure("elsa.while.structure", new { body = "call" }), [Slot("While.Body", call)]);
        var attempt = Sequence("attempt", retry, WriteLine("waited", Literal("text", "Waited for the supplier.")));
        var poll = Node("poll", Types.While, [Literal("Condition", true, "Boolean")],
            Structure("elsa.while.structure", new { body = "attempt" }), [Slot("While.Body", attempt)]);
        var root = Node("root", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "poll", activity = "poll" }, new { name = "line-2", activity = "line-2" } }
            }),
            slots: [Slot("Parallel.Branch[poll]", poll), Slot("Parallel.Branch[line-2]", WriteLine("line-2", Literal("text", "Order line 2 imported.")))]);

        var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(root),
            IncidentStrategyBuiltIns.ContinueWithIncidentsReference)));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Single(Entries(turn, "i:", "line-1"));
        Assert.Single(Entries(turn, "c:", "logged"));
        Assert.Single(Entries(turn, "c:", "waited"));
        Assert.True(Has(turn, "c:", "line-2"));
        // Each loop is journaled as faulted, not completed, and carries no incident of its own.
        Assert.True(Has(turn, "f:", "retry") && Has(turn, "f:", "poll"));
        Assert.False(Has(turn, "c:", "retry") || Has(turn, "c:", "poll"));
        Assert.Empty(Entries(turn, "i:", "retry"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_sequence_goes_on_with_its_next_step()
    {
        // A faulted step selects no outcome, but a Sequence follows no outcome: it hears Faulted and runs its next step.
        var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Sequence("root",
            Fault("line-1"), WriteLine("after", Literal("text", "Order line 2 imported.")))), IncidentStrategyBuiltIns.ContinueWithIncidentsReference)));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(Has(turn, "c:", "after"));
        Assert.Single(Entries(turn, "i:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_faulted_root_finishes_the_run()
    {
        var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Fault("line-1")),
            IncidentStrategyBuiltIns.ContinueWithIncidentsReference)));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Single(Entries(turn, "i:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_flowchart_routes_its_other_branch_and_follows_nothing_from_the_fault()
    {
        // acme.import-orders as a converted Elsa 3 flowchart: the start forks to line 1, which faults, and to a wait for
        // the warehouse, after which line 2 is imported. Nothing leaves line 1's fault; line 2 still runs.
        var root = Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "start",
                connections = new[]
                {
                    new { source = new { nodeId = "start", port = "Done" }, target = new { nodeId = "line-1" } },
                    new { source = new { nodeId = "start", port = "Done" }, target = new { nodeId = "warehouse" } },
                    new { source = new { nodeId = "line-1", port = "Done" }, target = new { nodeId = "after-line-1" } },
                    new { source = new { nodeId = "line-1", port = "Faulted" }, target = new { nodeId = "on-faulted" } },
                    new { source = new { nodeId = "warehouse", port = "Done" }, target = new { nodeId = "line-2" } },
                }
            }),
            slots: [Slot("Flowchart.Activities", [
                WriteLine("start", Literal("text", "Importing orders.")),
                Fault("line-1"),
                WriteLine("after-line-1", Literal("text", "never")),
                WriteLine("on-faulted", Literal("text", "never")),
                Node("warehouse", Types.Event, [Literal("EventName", "acme.warehouse.ready", "String")]),
                WriteLine("line-2", Literal("text", "Order line 2 imported."))])]);
        var workflow = NativeExecutableMapper.Map(WithIncidentStrategy(Executable(root), IncidentStrategyBuiltIns.ContinueWithIncidentsReference));
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions());

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(Entries(waiting, "i:", "line-1"));

        var turn = await waiting.DeliverAsync(model, new Contract.Message("resume-warehouse", NativeKinds.Resume,
            JsonSerializer.Serialize(new ResumeStimulus("acme.warehouse.ready", null))));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.True(Has(turn, "c:", "line-2"));
        Assert.True(Has(turn, "c:", "chart"));
        // The faulted activity selects no outcome: not Done, and not a port of its own named Faulted.
        Assert.False(Has(waiting, "c:", "after-line-1") || Has(turn, "c:", "after-line-1"));
        Assert.False(Has(waiting, "c:", "on-faulted") || Has(turn, "c:", "on-faulted"));
    }

    [Fact]
    public async Task A_run_without_a_fault_finishes_under_either_strategy()
    {
        foreach (var strategy in new[] { IncidentStrategyBuiltIns.FaultReference, IncidentStrategyBuiltIns.ContinueWithIncidentsReference })
        {
            var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Sequence("root",
                WriteLine("line-2", Literal("text", "imported")))), strategy)));

            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        }
    }

    [Fact]
    public void A_strategy_this_host_cannot_run_is_refused_on_the_root()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(
            WithIncidentStrategy(Executable(Lines()), new IncidentStrategyReference("acme-notify-operations", "1"))));

        Assert.Equal("root", refused.Node);
        Assert.Contains("Incident strategy 'acme-notify-operations' version 1 does not run on this host", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fault and ContinueWithIncidents", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_later_version_of_a_built_in_strategy_is_refused()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(
            WithIncidentStrategy(Executable(Lines()), new IncidentStrategyReference("Fault", "2"))));

        Assert.Contains("Incident strategy 'Fault' version 2", refused.Message, StringComparison.Ordinal);
    }

    private static async Task<NativeTurn> RunAsync(IncidentStrategyReference strategy, bool installed, ExecutableNode? sibling = null)
    {
        var executable = WithIncidentStrategy(Executable(Lines(sibling: sibling)), strategy);
        if (!installed)
            return await NativeTurn.StartAsync(NativeExecutableMapper.Map(executable));

        using var services = RegisteredParallelTests.Host.BuildServices();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: services.GetRequiredService<Elsa.Activities.IActivityRegistry>());
        Assert.Equal(typeof(HostedComposite), workflow.Root.Type);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        return await NativeTurn.StartAsync(model, workflow);
    }

    // acme.import-orders: two order lines side by side; line 1 faults.
    private static ExecutableNode Lines(int? threshold = null, ExecutableNode? sibling = null) => Node("root", Types.Parallel,
        threshold is { } given ? [Literal("Threshold", given, "Int32")] : null,
        structure: Structure("elsa.parallel.structure", new
        {
            branches = new[] { new { name = "line-1", activity = "line-1" }, new { name = "line-2", activity = "line-2" } }
        }),
        slots: [Slot("Parallel.Branch[line-1]", Fault("line-1")), Slot("Parallel.Branch[line-2]", sibling ?? WriteLine("line-2", Literal("text", "Order line 2 imported.")))]);

    private static ExecutableNode Fault(string id) =>
        Node(id, Types.Fault, [Literal("code", "acme.line.invalid", "String"), Literal("message", "Order line 1 is invalid.", "String")]);

    private static bool Has(NativeTurn turn, string kind, string node) => Entries(turn, kind, node).Any();

    private static IEnumerable<string> Entries(NativeTurn turn, string kind, string node) =>
        turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!)
            .Where(entry => entry.StartsWith(kind, StringComparison.Ordinal) && entry.EndsWith(":" + node, StringComparison.Ordinal));
}

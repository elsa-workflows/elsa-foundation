using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6727: the incident strategy a publication pins, as the designer's runtime runs it. A faulted activity raises an
/// incident and stays faulted; its parent is told and may fault in turn with its own incident; the work already scheduled
/// runs on. Under Fault the run then ends faulted with the first incident's fault; under ContinueWithIncidents it keeps
/// running. A strategy this host cannot run is refused at publication, on the root.
/// </summary>
public sealed class IncidentStrategyKernelTests
{
    [Fact]
    public async Task Under_Fault_the_other_branch_runs_and_the_run_faults_with_the_first_incident()
    {
        var turn = await RunAsync(IncidentStrategyBuiltIns.FaultReference);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("acme.line.invalid", turn.SubStatus);
        Assert.Contains("Order line 1 is invalid.", turn.Output?.ToJsonString(), StringComparison.Ordinal);
        Assert.True(Has(turn, "c:", "line-2"));
        Assert.Single(Entries(turn, "i:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_the_other_branch_runs_and_the_run_keeps_running()
    {
        var turn = await RunAsync(IncidentStrategyBuiltIns.ContinueWithIncidentsReference);

        Assert.Equal(Contract.ActorStatus.Running, turn.Status);
        Assert.True(Has(turn, "c:", "line-2"));
        Assert.Single(Entries(turn, "i:", "line-1"));
        // The faulted line keeps its faulted outcome: nothing cancels it.
        Assert.False(Has(turn, "x:", "line-1"));
    }

    [Fact]
    public async Task Under_ContinueWithIncidents_a_faulted_sequence_runs_no_later_step()
    {
        var turn = await NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Sequence("root",
            Fault("line-1"), WriteLine("after", Literal("text", "never")))), IncidentStrategyBuiltIns.ContinueWithIncidentsReference)));

        Assert.Equal(Contract.ActorStatus.Running, turn.Status);
        Assert.False(Has(turn, "c:", "after"));
        Assert.Single(Entries(turn, "i:", "line-1"));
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

    private static Task<NativeTurn> RunAsync(IncidentStrategyReference strategy) =>
        NativeTurn.StartAsync(NativeExecutableMapper.Map(WithIncidentStrategy(Executable(Lines()), strategy)));

    // acme.import-orders: two order lines side by side; line 1 faults.
    private static ExecutableNode Lines() => Node("root", Types.Parallel,
        structure: Structure("elsa.parallel.structure", new
        {
            branches = new[] { new { name = "line-1", activity = "line-1" }, new { name = "line-2", activity = "line-2" } }
        }),
        slots: [Slot("Parallel.Branch[line-1]", Fault("line-1")), Slot("Parallel.Branch[line-2]", WriteLine("line-2", Literal("text", "Order line 2 imported.")))]);

    private static ExecutableNode Fault(string id) =>
        Node(id, Types.Fault, [Literal("code", "acme.line.invalid", "String"), Literal("message", "Order line 1 is invalid.", "String")]);

    private static bool Has(NativeTurn turn, string kind, string node) => Entries(turn, kind, node).Any();

    private static IEnumerable<string> Entries(NativeTurn turn, string kind, string node) =>
        turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!)
            .Where(entry => entry.StartsWith(kind, StringComparison.Ordinal) && entry.EndsWith(":" + node, StringComparison.Ordinal));
}

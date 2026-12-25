using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>The installed Complete ends the reusable activity around it with the outcomes it names.</summary>
public sealed class CompleteKernelTests
{
    [Theory]
    [InlineData("approved", "Approved")]
    [InlineData("done", "Done")]
    public async Task A_literal_outcome_leaves_the_reusable_activity_by_its_name(string referenceKey, string outcome)
    {
        var turn = await RunAsync(Literal("outcome", referenceKey, "String"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(outcome, (string?)turn.Output!["selected"]);
    }

    [Theory]
    [InlineData("approved", "Approved")]
    [InlineData("Approved", "Approved")]
    [InlineData(null, "Done")]
    public async Task A_computed_outcome_is_a_reference_key_a_name_or_null_for_Done(string? computed, string outcome)
    {
        var turn = await RunAsync(VariableRead("computedOutcome", "choice", "pick"), computed);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(outcome, (string?)turn.Output!["selected"]);
    }

    [Theory]
    [InlineData("Escalated", "activity.graph.complete.outcome-unknown")]
    [InlineData(42, "activity.graph.complete.computed-outcome-invalid")]
    public async Task A_computed_value_that_names_no_declared_outcome_faults(object computed, string code)
    {
        var turn = await RunAsync(VariableRead("computedOutcome", "choice", "pick"), computed);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, (string?)turn.Output!["Code"]);
    }

    // The reusable activity "pick" holds one Complete; a flowchart records which of its outcomes was followed.
    private static Task<NativeTurn> RunAsync(RuntimeInputBinding outcome, object? choice = null)
    {
        var descriptor = new
        {
            definitionId = "pick-def", definitionVersionId = "pick-v1", version = "1", templateHash = "sha256:pick", entryNodeId = "exit",
            inputs = Array.Empty<object>(),
            variables = new[] { new { referenceKey = "choice", name = "choice", type = new { alias = "Object" }, initialValue = new { syntax = "Literal", value = choice } } },
            outputs = Array.Empty<object>(), outputMappings = Array.Empty<object>(),
            requiredInputReferenceKeys = Array.Empty<string>(), requiredOutputReferenceKeys = Array.Empty<string>(),
            outcomeMappings = Array.Empty<object>(),
            completeOutcomes = new[]
            {
                new { referenceKey = "done", boundaryOutcomeName = "Done" },
                new { referenceKey = "approved", boundaryOutcomeName = "Approved" }
            },
        };
        var pick = Node("pick", "Acme.Pick", [], slots: [Slot("activity-graph", Node("exit", Types.Complete, [outcome]))],
            descriptorType: "elsa.graph-activity", descriptor: descriptor);
        string[] ports = ["Done", "Approved"];
        var root = Flowchart("chart", [pick, .. ports.Select(port => SetOutput($"on-{port}", "selected", Literal("value", port, "String")))],
            [.. ports.Select(port => ("pick", port, $"on-{port}"))]);
        return NativeTurn.StartAsync(MapShipped(Executable(root)));
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6798, spec 1248 FR-006 and User Story 4: a workflow-level Finish takes its outcome from an expression. A non-empty
/// name finishes the workflow with it, a list of one name with that name, and null with Done. Any other value faults the
/// Finish, which is how this host stops a run at a failing input.
/// </summary>
public sealed class ComputedFinishTests
{
    [Theory]
    [InlineData("\"Approved\"", "Approved")]
    [InlineData("\"not declared anywhere\"", "not declared anywhere")]
    [InlineData("[\"Approved\"]", "Approved")]
    [InlineData("null", "Done")]
    [InlineData(null, "Done")]
    public async Task A_workflow_finishes_with_the_outcome_its_expression_gives(string? pick, string outcome)
    {
        var turn = await RunAsync(pick);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Contains($"finish:finish:{outcome}", Records(turn));
        // Finish ends the workflow where it stands: what is written before it is kept, and nothing after it runs.
        Assert.Equal("{\"before\":1}", Native.Conversions.Text(turn.Output));
    }

    [Theory]
    [InlineData("[\"Approved\",\"Rejected\"]")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("[\"\"]")]
    [InlineData("\"\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("{\"outcome\":\"Approved\"}")]
    public async Task A_value_that_is_not_one_outcome_name_faults_the_finish_naming_it(string pick)
    {
        var turn = await RunAsync(pick);

        Assert.Equal((Contract.ActorStatus.Faulted, Native.Finish.OutcomeInvalidFaultCode), (turn.Status, turn.SubStatus));
        Assert.Equal("finish.outcome.invalid", turn.Output!["Code"]!.GetValue<string>());
        Assert.Equal($"Finish node 'finish' computed {pick}, which is not one outcome name. Finish ends the workflow with one outcome: return a non-empty name, or null for Done.",
            turn.Output["Message"]!.GetValue<string>());
        Assert.DoesNotContain(Records(turn), record => record.StartsWith("finish:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_computed_outcome_maps_to_its_binding_and_a_literal_one_must_still_be_a_name()
    {
        var computed = NativeExecutableMapper.Map(Executable(Finishing(Request(WorkflowIntrinsicInputKeys.Outcome, "Pick"))));
        var literal = NativeExecutableMapper.Map(Executable(Finishing(Literal(WorkflowIntrinsicInputKeys.Outcome, "Approved", "String"))));
        var blank = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(Executable(Finishing(Literal(WorkflowIntrinsicInputKeys.Outcome, " ", "String")))));
        var missing = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(Executable(Finishing(Literal(WorkflowIntrinsicInputKeys.Outcome, null, "String")))));

        Assert.Equal(new Native.VariableBinding("input", "Pick"), computed.Nodes["finish"].Inputs["Outcome"]);
        Assert.Equal("Approved", MappingStructureTests.LiteralOf(literal.Nodes["finish"], "Outcome")!.GetValue<string>());
        Assert.All(new[] { blank, missing }, refused =>
        {
            Assert.Equal((NativeMappingRefusedException.BindingUnsupported, "finish", WorkflowIntrinsicInputKeys.Outcome), (refused.Code, refused.Node, refused.Input));
            Assert.Contains($"needs a literal, non-blank '{WorkflowIntrinsicInputKeys.Outcome}'. Type the value in.", refused.Message, StringComparison.Ordinal);
        });
    }

    private static Task<NativeTurn> RunAsync(string? pick) =>
        NativeTurn.StartAsync(NativeExecutableMapper.Map(Executable(Finishing(Request(WorkflowIntrinsicInputKeys.Outcome, "Pick")))),
            input: pick is null ? new JsonObject() : new JsonObject { ["Pick"] = JsonNode.Parse(pick) });

    private static ExecutableNode Finishing(RuntimeInputBinding outcome) => Sequence("root",
        SetOutput("before", "before", Literal("value", 1, "Int32")),
        Intrinsic("finish", WorkflowIntrinsicKind.Finish, null, outcome),
        SetOutput("after", "after", Literal("value", 2, "Int32")));

    private static string[] Records(NativeTurn turn) =>
        [.. turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!)];
}

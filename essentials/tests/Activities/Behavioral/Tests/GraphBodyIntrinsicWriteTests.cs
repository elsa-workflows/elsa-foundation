using System.Text.Json;
using Elsa.Activities.Graph.Runtime.Models;
using Elsa.Activities.Testing;
using Elsa.Primitives.Models;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Activities.Behavioral.GraphBodyScopeTests;

namespace Elsa.Activities.Behavioral;

/// <summary>
/// Spec 1244: engine intrinsics in a reusable activity's body. A body Set of the body's own variable writes the
/// boundary's variable row (FR-003, FR-004), never a variable above the boundary (SC-004); Correlate in a body changes the
/// running workflow's correlation ID (FR-005). The bodies are placed boundaries built by hand, as placement leaves them:
/// the Set's target scope is the placed boundary node id.
/// </summary>
public sealed class GraphBodyIntrinsicWriteTests
{
    private static readonly ValueTypeDescriptor Int32 = new("Int32");
    private static readonly ValueTypeDescriptor String = new("String");

    [Fact]
    public async Task A_body_set_changes_its_variable_the_next_step_reads_it_and_the_caller_variable_is_unchanged()
    {
        // US1 AS1, AS2, SC-004.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var body = GraphBoundaryCompleteTests.Sequence("node-body",
            SetTotal("node-set", 42),
            Echo("node-read", Variable("total", BoundaryNodeId)));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(body, variables: [Total(0)]), CallerTotal()));

        run.AssertWorkflowCompleted();
        Assert.Equal(42, ReadInput(run, "node-read"));
        Assert.Equal(0, run.WorkflowState!.RootVariableFrame!.Values["total"].InlineValue!.Value.GetInt32());
        // FR-004: the row carries the new version and the intrinsic as its writer, and the write history records it.
        var write = Assert.Single(run.State("node-set").VariableWrites!);
        Assert.Equal(VariableWriteSource.Intrinsic, write.Writer.Source);
        Assert.Equal("node-set", write.Writer.ExecutableNodeId);
        Assert.Equal(BoundaryNodeId, write.ScopeId);
        Assert.Equal("total", write.VariableKey);
        Assert.True(write.NewVersion > write.CurrentVersion);
        var row = await RowAsync(harness, run, BoundaryNodeId);
        Assert.Equal(42, row.InlineValue!.Value.GetInt32());
        Assert.Equal(write.NewVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), row.Metadata[RuntimeMetadataKeys.RowVariableVersion]);
        Assert.Contains("node-set", row.Metadata[RuntimeMetadataKeys.RowVariableWriter], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_activity_output_mapped_to_its_variable_reads_the_value_a_body_set_wrote()
    {
        // US1 AS1 (output half): the output mapping reads the variable after the body Set changed it.
        await using var harness = GraphBodyStepWriteTests.NewHarness();
        var boundary = Boundary(SetTotal("node-set", 42),
            variables: [Total(0)],
            outputs: [new GraphActivityOutputDescriptor("sum", ObjectType, WellKnownRuntimeDurableValueStorageDrivers.Json, "Sum")],
            outputMappings: [new GraphActivityOutputMappingDescriptor("sum", new GraphActivityExpression("JavaScript", JsonSerializer.SerializeToElement("getVariable('Total')")))]);

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(boundary, CallerTotal()));

        run.AssertWorkflowCompleted();
        var rows = await harness.Services.GetRequiredService<IDurableValueStateStore>().ListAllDurableValueStatesAsync(run.WorkflowState!.WorkflowExecutionId);
        var output = Assert.Single(rows, value => value.DurableValueId.EndsWith(":output:3:sum", StringComparison.Ordinal));
        Assert.Equal(42, output.InlineValue!.Value.GetInt32());
    }

    [Fact]
    public async Task A_nested_body_set_cannot_reach_the_outer_activitys_variable()
    {
        // SC-004: a body Set acts only on its nearest reusable activity. An inner body addressing the outer boundary's
        // variable faults and the outer row keeps its value.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var inner = Boundary(GraphBoundaryCompleteTests.Sequence("node-inner-body", SetTotal("node-set", 42, boundaryId: "node-outer"), Echo("node-read", Variable("total", BoundaryNodeId))),
            variables: [Total(0)]);
        var outer = Boundary(inner, variables: [Total(5)], nodeId: "node-outer");

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(outer),
            allowPendingWorkOnTerminalCompletion: false, allowAcceptedButFaulted: true);

        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.WorkflowState?.Status);
        Assert.Empty(run.State("node-set").VariableWrites ?? []);
        run.AssertDidNotRun("node-read");
        Assert.Equal(5, (await RowAsync(harness, run, "node-outer")).InlineValue!.Value.GetInt32());
        Assert.Equal(0, (await RowAsync(harness, run, BoundaryNodeId)).InlineValue!.Value.GetInt32());
    }

    [Fact]
    public async Task Each_activation_of_the_activity_changes_its_own_variable()
    {
        // US1 AS3: two activations of the same body each keep their own row.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var first = Boundary(GraphBoundaryCompleteTests.Sequence("node-body-1", SetTotal("node-set-1", 7, "node-boundary-1"),
            Echo("node-read-1", Variable("total", "node-boundary-1"))), variables: [Total(0)], nodeId: "node-boundary-1");
        var second = Boundary(GraphBoundaryCompleteTests.Sequence("node-body-2", Echo("node-read-2", Variable("total", "node-boundary-2"))),
            variables: [Total(0)], nodeId: "node-boundary-2");

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(GraphBoundaryCompleteTests.Sequence("node-caller", first, second)));

        run.AssertWorkflowCompleted();
        Assert.Equal(7, ReadInput(run, "node-read-1"));
        Assert.Equal(0, ReadInput(run, "node-read-2"));
    }

    [Fact]
    public async Task A_set_outside_every_body_still_refuses_a_boundary_scope()
    {
        // FR-003: only a node inside the boundary reaches its rows; the caller cannot address the boundary's variables.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var boundary = Boundary(Echo("node-read", Variable("total", BoundaryNodeId)), variables: [Total(0)]);

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(
            GraphBoundaryCompleteTests.Sequence("node-caller", boundary, SetTotal("node-set", 5))), allowPendingWorkOnTerminalCompletion: false, allowAcceptedButFaulted: true);

        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.WorkflowState?.Status);
        Assert.Empty(run.State("node-set").VariableWrites ?? []);
    }

    [Theory]
    [InlineData("encrypted", "requires encryption or external storage")]
    [InlineData("merge", "only Set can")]
    [InlineData("missing", "does not store")]
    public async Task A_refused_body_write_faults_the_step_and_leaves_the_variable_unchanged(string refusal, string message)
    {
        // US1 AS4, FR-004 and FR-015: a body write that cannot commit faults the step and saves nothing; the next body
        // step never runs and the boundary's row keeps its value.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var encrypted = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, requiresEncryption: true);
        var write = refusal switch
        {
            "encrypted" => SetTotal("node-set", 42, binding: new RuntimeInputBinding(WorkflowIntrinsicInputKeys.Value, Int32, encrypted,
                RuntimeInputBindingSource.Literal, literal: ValueEnvelope.Inline(Int32, JsonSerializer.SerializeToElement(42), encrypted))),
            "merge" => SetTotal("node-set", 42, kind: WorkflowIntrinsicKind.Merge),
            _ => SetTotal("node-set", 42, variableKey: "missing")
        };
        var body = GraphBoundaryCompleteTests.Sequence("node-body", write, Echo("node-read", Variable("total", BoundaryNodeId)));

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(body, variables: [Total(0)])),
            allowPendingWorkOnTerminalCompletion: false, allowAcceptedButFaulted: true);

        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.WorkflowState?.Status);
        Assert.True(run.DispatchReason?.Contains(message, StringComparison.Ordinal) == true, run.DispatchReason);
        Assert.Empty(run.State("node-set").VariableWrites ?? []);
        run.AssertDidNotRun("node-read");
        Assert.Equal(0, (await RowAsync(harness, run, BoundaryNodeId)).InlineValue!.Value.GetInt32());
    }

    [Fact]
    public async Task A_body_correlate_changes_the_running_workflows_correlation_id()
    {
        // US2 AS1, FR-005: Correlate in a body acts on the workflow that runs it, the caller.
        await using var harness = GraphBoundaryCompleteTests.NewHarness();
        var correlate = new ExecutableNode(
            executableNodeId: "node-correlate",
            authoredActivityId: "authored-correlate",
            activityType: "elsa.intrinsic.setcorrelationid",
            activityTypeVersion: "1.0.0",
            descriptorType: WellKnownRuntimeActivityConsumers.Intrinsic,
            descriptorPayload: JsonSerializer.SerializeToElement(new { kind = "SetCorrelationId", schemaVersion = "1.0.0" }),
            inputBindings: new Dictionary<string, RuntimeInputBinding> { [WorkflowIntrinsicInputKeys.Value] = Literal(String, "order-7") },
            metadata: new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.SetCorrelationId);

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(correlate)));

        run.AssertWorkflowCompleted();
        Assert.Equal("order-7", run.WorkflowState!.CorrelationId);
    }

    private static ExecutableNode SetTotal(string nodeId, int value, string boundaryId = BoundaryNodeId, RuntimeInputBinding? binding = null,
        WorkflowIntrinsicKind kind = WorkflowIntrinsicKind.Set, string variableKey = "total") => new(
        executableNodeId: nodeId,
        authoredActivityId: $"authored-{nodeId}",
        activityType: "elsa.intrinsic.set",
        activityTypeVersion: "1.0.0",
        descriptorType: WellKnownRuntimeActivityConsumers.Intrinsic,
        descriptorPayload: JsonSerializer.SerializeToElement(new { kind = "Set", schemaVersion = "1.0.0" }),
        inputBindings: new Dictionary<string, RuntimeInputBinding> { [WorkflowIntrinsicInputKeys.Value] = binding ?? Literal(Int32, value) },
        metadata: new Dictionary<string, string>(),
        intrinsicKind: kind,
        intrinsicVariable: new RuntimeVariableReference(variableKey, boundaryId));

    private static RuntimeInputBinding Literal<T>(ValueTypeDescriptor type, T value) => new(
        WorkflowIntrinsicInputKeys.Value, type, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
        literal: ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), ValueProtectionPolicy.InstanceInline));

    private static GraphActivityVariableDescriptor Total(int initial) =>
        new("total", "Total", JsonSerializer.SerializeToElement(new { alias = "Int32" }), WellKnownRuntimeDurableValueStorageDrivers.Json,
            new GraphActivityExpression("Literal", JsonSerializer.SerializeToElement(initial)));

    private static async Task<DurableValueState> RowAsync(WorkflowExecutionHarness harness, WorkflowExecutionRun run, string boundary)
    {
        var boundaryState = run.State(boundary);
        var rows = await harness.Services.GetRequiredService<IDurableValueStateStore>().ListAllDurableValueStatesAsync(run.WorkflowState!.WorkflowExecutionId);
        return Assert.Single(rows, value =>
            value.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BoundaryValueRole) == ActivityExecutionScopeValues.VariableRole &&
            value.Metadata.GetValueOrDefault(RuntimeMetadataKeys.BoundaryReferenceKey) == "total" &&
            value.SourceActivityExecutionId == boundaryState.InvocationId);
    }
}

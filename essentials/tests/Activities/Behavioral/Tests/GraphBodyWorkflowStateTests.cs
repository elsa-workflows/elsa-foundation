using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scripting.Activities;
using Elsa.Activities.Testing;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Activities.Behavioral.GraphBodyScopeTests;

namespace Elsa.Activities.Behavioral;

/// <summary>
/// Spec 1234 FR-011 as amended (#6468): a script in a reusable activity's body that may reach workflow state only
/// indirectly (a member by a run-time key, the constructor member, Object as a value) runs there with a capability that
/// refuses every read and write of outputs and identity. A body pinned any other way is still refused before it starts.
/// </summary>
public sealed class GraphBodyWorkflowStateTests
{
    private const string IndirectOnly = """{"accessesState":true,"outputNames":[],"writesCorrelationId":false,"writesInstanceName":false,"conservative":true,"hasInvalidLiteralCall":false,"indirectOnly":true}""";
    private const string Conservative = """{"accessesState":true,"outputNames":[],"writesCorrelationId":false,"writesInstanceName":false,"conservative":true,"hasInvalidLiteralCall":false}""";

    [Fact]
    public async Task A_body_script_with_a_run_time_member_key_runs()
    {
        await using var harness = GraphBodyStepWriteTests.NewHarness();
        var body = Script("node-js", "var payload = {}; var key = 'a'; payload[key] = 1; return payload[key];", IndirectOnly);

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(body)));

        run.AssertWorkflowCompleted();
        Assert.Equal(1, run.AssertCompleted("node-js").Completion!.Result.InlineValue!.Value.GetProperty("value").GetInt32());
    }

    [Theory]
    // The catch does not swallow the refusal: the step faults and nothing is saved.
    [InlineData("var c = 'constructor'; var state = ({})[c][c]('return workflowState')(); try { state.setCorrelationId('changed'); } catch (e) { } return 1;")]
    [InlineData("var state = ({}).constructor.constructor('return workflowState')(); try { state.setOutput('Total', 1); } catch (e) { } return 1;")]
    [InlineData("var c = 'constructor'; return ({})[c][c]('return workflowState')().getCorrelationId();")]
    [InlineData("var c = 'constructor'; return ({})[c][c]('return workflowState')().getInstanceName();")]
    [InlineData("var c = 'constructor'; return ({})[c][c]('return workflowState')().getOutput('Total');")]
    [InlineData("var c = 'constructor'; var state = ({})[c][c]('return workflowState')(); try { state.setInstanceName('changed'); } catch (e) { } return 1;")]
    [InlineData("const { constructor: make } = function () { }; var state = make('return workflowState')(); try { state.setCorrelationId('changed'); } catch (e) { } return 1;")]
    public async Task A_body_script_that_reaches_workflow_state_through_a_run_time_key_is_refused_when_it_runs(string script)
    {
        await using var harness = GraphBodyStepWriteTests.NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(Script("node-js", script, IndirectOnly))));

        var state = run.State("node-js");
        Assert.Equal(ActivityExecutionStatus.Faulted, state.Status);
        // The script started and the capability refused its call; it was not refused before it started.
        Assert.Contains("VF-STATE-002: Workflow state requires a declared inline leaf body outside closed graph scopes.", state.Fault!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("unavailable inside a closed reusable graph", state.Fault.Message, StringComparison.Ordinal);
        Assert.Null(run.WorkflowState!.CorrelationId);
        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.WorkflowState.Status);
    }

    [Theory]
    [InlineData(Conservative)]
    [InlineData("""{"accessesState":true,"conservative":true,"indirectOnly":false}""")]
    [InlineData("""{"accessesState":true,"conservative":true,"indirectOnly":"true"}""")]
    [InlineData("not json")]
    [InlineData(null)]
    public async Task A_body_script_pinned_as_accessing_state_any_other_way_does_not_start(string? effects)
    {
        await using var harness = GraphBodyStepWriteTests.NewHarness();

        var run = await harness.RunAsync(WorkflowExecutionHarness.NewExecutable(Boundary(Script("node-js", "return 1;", effects))));

        var state = run.State("node-js");
        Assert.Equal(ActivityExecutionStatus.Faulted, state.Status);
        Assert.Contains("VF-STATE-002: Workflow-state access is unavailable inside a closed reusable graph.", state.Fault!.Message, StringComparison.Ordinal);
    }

    private static ExecutableNode Script(string nodeId, string script, string? effects)
    {
        var original = ClrActivityContractTestBuilder.BuildContract(typeof(RunJavaScript));
        var contract = new ActivityContract(original.ActivityTypeKey, original.ContractVersion, original.DescriptorKind, original.DescriptorPayload,
            original.Inputs.Where(input => input.Key is "script" or "arguments").Select(input => input.Value), original.Result, original.Outcomes, original.Activation, original.SideEffectProfile,
            original.SupportsBackgroundExecution, original.AccessesUndeclaredVariables, accessesWorkflowState: true);
        var metadata = new Dictionary<string, string> { ["accessesWorkflowState"] = "true" };
        if (effects is not null)
            metadata["workflowStateEffects"] = effects;
        return new ExecutableNode(
            executableNodeId: nodeId,
            authoredActivityId: $"authored-{nodeId}",
            activityType: typeof(RunJavaScript).FullName!,
            activityTypeVersion: "1.0.0",
            descriptorType: WellKnownRuntimeActivityConsumers.ClrActivity,
            descriptorPayload: contract.DescriptorPayload,
            inputBindings: new Dictionary<string, RuntimeInputBinding>
            {
                ["script"] = Literal("script", contract.Inputs["script"].Type, JsonSerializer.SerializeToElement(script)),
                ["arguments"] = Literal("arguments", contract.Inputs["arguments"].Type, JsonSerializer.SerializeToElement(new Dictionary<string, string>()))
            },
            metadata: metadata,
            activityContract: contract);
    }

    private static RuntimeInputBinding Literal(string key, ValueTypeDescriptor type, JsonElement value)
    {
        return new RuntimeInputBinding(key, type, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(type, value, ValueProtectionPolicy.InstanceInline));
    }
}

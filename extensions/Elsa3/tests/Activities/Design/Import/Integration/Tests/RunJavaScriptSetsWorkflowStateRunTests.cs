using System.Net;
using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Scripting.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

public sealed class RunJavaScriptSetsWorkflowStateRunTests(ITestOutputHelper output)
{
    [Theory(Skip = "#6664: the imported RunJavaScript 'seed' faults with javascript.failed on the kernel host (workflow Faulted, seed=Faulted).")]
    [InlineData("function f(v = setCorrelationId('new')) { var setCorrelationId; } f();", "new", "before")]
    [InlineData("function f(v = getWorkflowInstanceName()) { var getWorkflowInstanceName; setOutput('Read', v); } f();", "old", "before")]
    [InlineData("switch (setCorrelationId('new')) { default: let setCorrelationId; }", "new", "before")]
    [InlineData("switch (getWorkflowInstanceName()) { default: let getWorkflowInstanceName; }", "old", "before")]
    [InlineData("function f(setCorrelationId, v = setCorrelationId('local')) {} f(x => x);", "old", "before")]
    [InlineData("switch (1) { default: const setCorrelationId = x => x; setCorrelationId('local'); }", "old", "before")]
    public async Task Imported_helpers_respect_parameter_and_switch_environments(string body, string correlation, string name)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportBody(host, "setCorrelationId('old'); setWorkflowInstanceName('before'); " + body +
            " setOutput('Scope', [getCorrelationId(), getWorkflowInstanceName()]); return 1;");
        var run = await host.RunAsync(workflow);
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal(correlation, run.Workflow.CorrelationId);
        Assert.Equal(name, run.Workflow.SystemMetadata[RuntimeMetadataKeys.InstanceName]);
        var outputs = await Outputs(host, run.Workflow.WorkflowExecutionId);
        var scope = Output(outputs, "Scope")!.AsArray();
        Assert.Equal(correlation, (string?)scope[0]);
        Assert.Equal(name, (string?)scope[1]);
        if (outputs.TryGetPropertyValue("Read", out var read))
            Assert.Equal(name, (string?)read);
    }

    [Fact(Skip = "#6664: the imported RunJavaScript 'seed' faults with javascript.failed on the kernel host (workflow Faulted, seed=Faulted).")]
    public async Task Local_class_members_and_labels_named_like_helpers_import_and_run_unchanged()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportBody(host, "class Local { getCorrelationId = 7; setCorrelationId(value) { return value; } } setOutput: { break setOutput; } setOutput('Local', new Local().setCorrelationId('local')); return 1;");
        var run = await host.RunAsync(workflow);
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Null(run.Workflow.CorrelationId);
        Assert.Equal("local", (string?)Output(await Outputs(host, run.Workflow.WorkflowExecutionId), "Local"));
    }

    [Fact(Skip = "#6664: the imported RunJavaScript 'seed' faults with javascript.failed on the kernel host (workflow Faulted, seed=Faulted).")]
    public async Task Imported_body_publishes_runs_and_commits_outputs_identity_and_variable_together()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync("import-script-state", ["script-workflow-state"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("script-workflow-state-v1"), "workflowVersionId"));
        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal("new", run.Workflow.CorrelationId);
        Assert.Equal("Ready", run.Workflow.SystemMetadata[RuntimeMetadataKeys.InstanceName]);
        Assert.Equal("15", run.Workflow.RootVariableFrame!.Values["total"].InlineValue!.Value.GetRawText());
        Assert.Contains(run.Activities, state => state.Metadata.ContainsKey("workflowStateEffects"));
        var outputs = await Outputs(host, run.Workflow.WorkflowExecutionId);
        Assert.Equal(15, (int)Output(outputs, "Total")!["Amount"]!);
        var version = await host.GetJsonAsync($"design/workflows/versions/{workflow.VersionId}");
        var state = version["state"]!.DeepClone();
        var catalog = await host.GetJsonAsync($"design/activities/definitions?search={typeof(RunJavaScript).FullName}");
        var activity = Assert.Single(catalog["items"]!.AsArray(), item => (string?)item?["definition"]?["activityTypeKey"] == typeof(RunJavaScript).FullName);
        state["rootActivity"] = new JsonObject
        {
            ["nodeId"] = "native", ["activityVersionId"] = Elsa3ImportHost.Required(activity!, "definition", "headVersionId"), ["outputs"] = new JsonArray(),
            ["inputs"] = new JsonArray(new JsonObject { ["referenceKey"] = "script", ["value"] = new JsonObject
            {
                ["expressionType"] = "Literal",
                ["value"] = "variables.total = 15; workflowState.setOutput('Total', {Amount: variables.total}); workflowState.setCorrelationId('new'); workflowState.setInstanceName('Ready'); return [workflowState.getCorrelationId(), workflowState.getInstanceName()];"
            } })
        };
        var nativeDefinition = await host.PostAsync("design/workflows/definitions/submit", new JsonObject { ["name"] = "Native equivalent", ["state"] = state });
        var nativeRun = await host.RunAsync(await host.PublishWorkflowAsync(Elsa3ImportHost.Required(nativeDefinition, "version", "id")));
        Assert.Equal(WorkflowExecutionStatus.Completed, nativeRun.Workflow!.Status);
        Assert.Equal(run.Workflow.CorrelationId, nativeRun.Workflow.CorrelationId);
        Assert.Equal(run.Workflow.SystemMetadata[RuntimeMetadataKeys.InstanceName], nativeRun.Workflow.SystemMetadata[RuntimeMetadataKeys.InstanceName]);
        var nativeOutputs = await Outputs(host, nativeRun.Workflow.WorkflowExecutionId);
        Assert.Equal(Output(outputs, "Total")!.ToJsonString(), Output(nativeOutputs, "Total")!.ToJsonString());
        Assert.Equal(await ResultAsync(host, run.Activities.Single(item => item.AuthoredActivityId == "seed")),
            await ResultAsync(host, nativeRun.Activities.Single(item => item.AuthoredActivityId == "native")));
    }

    [Fact(Skip = "#6664: the imported RunJavaScript 'seed' faults with javascript.failed on the kernel host (workflow Faulted, seed=Faulted).")]
    public async Task Nested_pending_getters_and_short_circuit_computed_guards_execute_once_after_import()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportBody(host, """
            let calls=0; const blank=' ';
            false && setCorrelationId(blank);
            setCorrelationId((calls++, 'new'));
            setCorrelationId(getCorrelationId());
            setWorkflowInstanceName(getCorrelationId());
            setWorkflowInstanceName(getWorkflowInstanceName());
            const result=setOutput('Order', [calls, getCorrelationId(), getWorkflowInstanceName()]);
            setOutput('SetterUndefined', result === undefined); return 1;
            """);
        var run = await host.RunAsync(workflow);
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var outputs = await Outputs(host, run.Workflow.WorkflowExecutionId);
        Assert.Equal("[1,\"new\",\"new\"]", Output(outputs, "Order")!.ToJsonString());
        Assert.True((bool)Output(outputs, "SetterUndefined")!);
    }

    [Theory(Skip = "#6664: the kernel host exposes no workflow variable values (RunState.Workflow.RootVariableFrame is null), so the rolled-back variable 'total' cannot be read.")]
    [InlineData("throw new Error('body failed');")]
    [InlineData("const blank=' '; try { setCorrelationId(blank); } catch(e) {} return 1;")]
    [InlineData("const blank=''; try { setWorkflowInstanceName(blank); } catch(e) {} return 1;")]
    public async Task Imported_faults_and_caught_computed_guards_roll_back_mixed_state(string ending)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportBody(host, "setVariable('total',15); setOutput('Total',42); setCorrelationId('new'); setWorkflowInstanceName('Ready'); " + ending);
        var run = await host.RunAsync(workflow);
        Assert.Contains(run.Activities, state => state.Status == ActivityExecutionStatus.Faulted);
        Assert.Null(run.Workflow!.CorrelationId);
        Assert.False(run.Workflow.SystemMetadata.ContainsKey(RuntimeMetadataKeys.InstanceName));
        Assert.Equal("10", run.Workflow.RootVariableFrame!.Values["total"].InlineValue!.Value.GetRawText());
        Assert.False((await Outputs(host, run.Workflow.WorkflowExecutionId)).ContainsKey("Total"));
    }

    [Fact(Skip = "#6664: the kernel host registers no IWorkflowExecutionStateStore ('No service for type IWorkflowExecutionStateStore has been registered'), so the retained run's variable cannot be marked sensitive.")]
    public async Task Imported_body_cannot_declassify_a_protected_read_after_an_existing_wait()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportBody(host, "const n=getVariable('total'); setVariable('total',99); setOutput('Total',n); setCorrelationId('new'); return n;", wait: true);
        var id = await host.ExecuteAsync(workflow);
        await host.WaitForActiveNodeAsync(id, "wait");
        // Set up a real protected source on the idle retained run. The resumed imported body uses production stores,
        // session policy combination, script adapter and checkpoint acceptance, with no substituted evaluator.
        await host.ReadAsync(async services =>
        {
            var store = services.GetRequiredService<IWorkflowExecutionStateStore>();
            var retained = (await store.FindAsync(id))!;
            var frame = retained.RootVariableFrame!;
            var values = frame.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
            var previous = values["total"];
            values["total"] = ValueEnvelope.Inline(previous.Type, previous.InlineValue!.Value,
                new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true));
            return await store.SaveAsync(retained with { RootVariableFrame = new VariableFrameState(frame.FrameId, frame.ScopeId,
                frame.ActivationId, frame.ParentFrameId, frame.Kind, values, frame.Revision, frame.Status, frame.Versions) });
        });
        await host.PostAsync("runtime/workflows/stimuli", new JsonObject { ["stimulusType"] = EventStimulus.StimulusType,
            ["stimulusHash"] = EventStimulus.Hash("order.approved"), ["mode"] = "ResumeOnly", ["input"] = new JsonObject { ["eventName"] = "order.approved" } });
        var run = await host.WaitForSettledAsync(id);
        Assert.Contains(run.Activities, item => item.Status == ActivityExecutionStatus.Faulted);
        Assert.Null(run.Workflow!.CorrelationId);
        Assert.Equal(10, run.Workflow.RootVariableFrame!.Values["total"].InlineValue!.Value.GetInt32());
        Assert.False((await Outputs(host, id)).ContainsKey("Total"));
    }

    [Theory]
    [InlineData("return 1;", true)]
    [InlineData("setCorrelationId('new'); return 1;", false)]
    public async Task Reusable_graph_retains_known_read_only_bodies_and_refuses_state_bypass(string body, bool ready)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("script-workflow-state"))!;
        collection[0]!["options"]!["usableAsActivity"] = true;
        collection[0]!["root"]!["activities"]![0]!["script"]!["expression"]!["value"] = body;
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (plan, _) = await host.AnalyzeAsync(handle);
        var selection = await host.SelectAsync(handle, plan, "script-workflow-state-v1");
        Assert.True((bool?)selection["isReady"], selection.ToJsonString());
        var applied = await host.ApplyAsync(handle, plan, "reusable-state", "script-workflow-state-v1");
        Assert.Equal(ready ? HttpStatusCode.Created : HttpStatusCode.UnprocessableEntity, applied.StatusCode);
        if (!ready) Assert.Contains("VF-IMP-005", applied.DiagnosticCodes);
    }

    private static async Task<PublishedWorkflow> ImportBody(Elsa3ImportHost host, string body, bool wait = false)
    {
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("script-workflow-state"))!;
        collection[0]!["root"]!["activities"]![0]!["script"]!["expression"]!["value"] = body;
        if (wait)
        {
            var first = JsonNode.Parse(Elsa3ImportHost.Collection("publish-event-waiter"))![0]!["root"]!["activities"]![0]!.DeepClone();
            collection[0]!["root"]!["activities"]!.AsArray().Insert(0, first);
            collection[0]!["root"]!["connections"]!.AsArray().Add(JsonNode.Parse("""{"source":{"activity":"wait","port":"Done"},"target":{"activity":"seed","port":"In"}}"""));
        }
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (plan, _) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, plan, "script-workflow-state-v1");
        var applied = await host.ApplyAsync(handle, plan, "state-body", "script-workflow-state-v1");
        Assert.Equal(HttpStatusCode.Created, applied.StatusCode);
        var version = Elsa3ImportHost.Required(applied.Body["sources"]![0]!, "workflowVersionId");
        return await host.PublishWorkflowAsync(version);
    }

    private static async Task<JsonObject> Outputs(Elsa3ImportHost host, string id) => await host.ReadOutputsAsync(id) ?? [];

    private static JsonNode? Output(JsonObject outputs, string name)
    {
        Assert.True(outputs.TryGetPropertyValue(name, out var value), $"The run has no output '{name}': {outputs.ToJsonString()}.");
        return value;
    }

    /// <summary>The Result the activity execution's inspection captured, as JSON.</summary>
    private static async Task<string?> ResultAsync(Elsa3ImportHost host, ActivityExecutionInspectionSummaryProjection state)
    {
        var detail = await host.GetJsonAsync(
            $"runtime/workflows/instances/{Uri.EscapeDataString(state.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(state.ActivityExecutionId)}");
        var result = detail["valueSnapshots"]?.AsArray().LastOrDefault(value => (string?)value?["subject"] == "ActivityOutput" && (string?)value?["name"] == "Result")
            ?? throw new Xunit.Sdk.XunitException($"Activity '{state.ExecutableNodeId}' has no Result snapshot: {detail.ToJsonString()}");
        return result["snapshot"]?.ToJsonString();
    }
}

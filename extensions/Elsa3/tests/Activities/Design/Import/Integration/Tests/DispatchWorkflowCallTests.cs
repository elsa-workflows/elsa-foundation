using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// The guidance for a refused reusable says to import it as a regular workflow and call it with Dispatch Workflow. This
/// proves that alternative: an imported Elsa 3 workflow that dispatches (or executes) another imported workflow by its
/// Elsa 3 definition id starts it, because the import keeps the Elsa 3 definition id as the Elsa 4 one.
/// </summary>
public sealed class DispatchWorkflowCallTests
{
    [Theory]
    [InlineData("dispatch-caller")]
    [InlineData("execute-caller")]
    public async Task An_imported_workflow_starts_another_imported_workflow_by_its_Elsa_3_definition_id(string callerFixture)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync($"import-{callerFixture}", ["dispatch-target", callerFixture]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        Assert.Equal("dispatch-target", Elsa3ImportHost.Required(import.Item("dispatch-target-v1"), "workflowDefinitionId"));

        // The target is published first: publishing the caller pins the target's live published artifact.
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("dispatch-target-v1"), "workflowVersionId"));
        var caller = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item($"{callerFixture}-v1"), "workflowVersionId"));

        var callerRun = await host.RunAsync(caller);
        var (target, _) = await host.WaitForActorAsync("dispatch-target");
        var targetRun = await host.WaitForSettledAsync(target.Header.Ref.Id);

        Assert.True(callerRun.Workflow?.Status == WorkflowExecutionStatus.Completed, callerRun.Describe());
        Assert.True(targetRun.Workflow?.Status == WorkflowExecutionStatus.Completed, targetRun.Describe());
        Assert.Contains("after", callerRun.ExecutedNodeIds);
        // Elsa 3 never cancels a child with its parent, so neither call owns the child it started.
        Assert.Null(targetRun.Workflow!.ParentWorkflowExecutionId);
        if (callerFixture == "execute-caller")
        {
            // Execute Workflow waits for the target, so the caller completes after it.
            Assert.True(targetRun.Workflow!.CompletedAt <= callerRun.Workflow!.CompletedAt,
                $"target {targetRun.Workflow.CompletedAt:O}, caller {callerRun.Workflow.CompletedAt:O}");
        }
    }

    [Theory]
    [InlineData("execute-faulted-done")]
    [InlineData("await-dispatch-faulted-done")]
    [InlineData("sequence-execute-faulted")]
    public async Task A_faulted_child_still_runs_the_node_after_Done(string callerFixture)
    {
        // Spec 1245 FR-007, FR-009, US3 scenario 3, US4 scenario 2; the Sequence parent is the regression case.
        await using var host = await Elsa3ImportHost.StartAsync();
        var run = await RunCallerAsync(host, callerFixture, "fault-target");

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("after", run.ExecutedNodeIds);
    }

    [Theory]
    [InlineData("dispatch-caller")]
    [InlineData("execute-caller")]
    public async Task A_child_gets_the_correlation_id_its_call_sets(string callerFixture)
    {
        // Spec 1245, "Raised with #4229" item 3: every converted Elsa 3 call that sets a correlation id binds one.
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await PublishPairAsync(host, callerFixture, (_, call) => call["correlationId"] = Literal("String", "acme-42"));

        var callerRun = await host.RunAsync(caller);
        var (target, _) = await host.WaitForActorAsync("dispatch-target");
        var targetRun = await host.WaitForSettledAsync(target.Header.Ref.Id);

        Assert.True(callerRun.Workflow?.Status == WorkflowExecutionStatus.Completed, callerRun.Describe());
        Assert.Equal("acme-42", targetRun.Workflow?.CorrelationId);
        Assert.Null(callerRun.Workflow!.CorrelationId);
    }

    [Fact]
    public async Task Cancelling_the_caller_leaves_the_child_it_waits_for_running()
    {
        // Spec 1245, "Raised with #4229" item 4: Elsa 3 never cancelled a child with its parent, so the converted call
        // turns Cancel child on parent cancellation off.
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await PublishPairAsync(host, "execute-caller", (target, _) => WaitForEvent(target));

        var callerId = await host.ExecuteAsync(caller);
        var (target, _) = await host.WaitForActorAsync("dispatch-target");
        var childId = target.Header.Ref.Id;
        await host.WaitForActiveNodeAsync(childId, "wait");

        await CancelAsync(host, callerId);
        var callerRun = await host.WaitForSettledAsync(callerId);
        var childRun = await host.ReadRunAsync(childId);

        Assert.True(callerRun.Workflow?.Status == WorkflowExecutionStatus.Cancelled, callerRun.Describe());
        // The foundation ends an owned child in the commit that cancels its parent, so a child that still runs is not owned.
        Assert.True(childRun.Workflow?.Status == WorkflowExecutionStatus.Running, childRun.Describe());
        Assert.Null(childRun.Workflow!.ParentWorkflowExecutionId);
        await CancelAsync(host, childId);
    }

    [Fact(Skip = "#6723: a child that is not cancelled with its parent is not the parent's own, so the foundation sends the parent no child-finished message, and the commit that ends an operator-cancelled run may publish nothing. The caller keeps waiting until it is cancelled too.")]
    public async Task Cancelling_the_child_a_caller_waits_for_lets_the_caller_go_on()
    {
        // The child is not the caller's own, so the foundation sends the caller no child-finished message. The child
        // reports its own end; an operator's cancel should be reported too.
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await PublishPairAsync(host, "execute-caller", (target, _) => WaitForEvent(target));

        var callerId = await host.ExecuteAsync(caller);
        var (target, _) = await host.WaitForActorAsync("dispatch-target");
        await host.WaitForActiveNodeAsync(target.Header.Ref.Id, "wait");

        await CancelAsync(host, target.Header.Ref.Id);
        var callerRun = await host.WaitForSettledAsync(callerId);

        // Elsa 3's Done is the Completed and Faulted outcomes (FR-009); nothing follows a cancelled child.
        Assert.True(callerRun.Workflow?.Status == WorkflowExecutionStatus.Completed, callerRun.Describe());
        Assert.DoesNotContain("after", callerRun.ExecutedNodeIds);
    }

    /// <summary>Imports and publishes dispatch-target and one caller of it, each changed by <paramref name="change"/> first.</summary>
    private static async Task<PublishedWorkflow> PublishPairAsync(Elsa3ImportHost host, string callerFixture, Action<JsonNode, JsonNode> change)
    {
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("dispatch-target", callerFixture))!.AsArray();
        var target = collection.Single(source => (string?)source!["id"] == "dispatch-target-v1")!;
        var caller = collection.Single(source => (string?)source!["id"] == $"{callerFixture}-v1")!;
        change(target, caller["root"]!["activities"]![0]!);
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        string[] sources = ["dispatch-target-v1", $"{callerFixture}-v1"];
        await host.SelectAsync(handle, plan, sources);
        var applied = await host.ApplyAsync(handle, plan, $"import-{callerFixture}", sources);
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        string VersionId(string source) => Elsa3ImportHost.Required(items.Single(item => (string?)item["sourceVersionId"] == source), "workflowVersionId");
        await host.PublishWorkflowAsync(VersionId(sources[0]));
        return await host.PublishWorkflowAsync(VersionId(sources[1]));
    }

    private static JsonObject Literal(string typeName, string value) => new()
    {
        ["typeName"] = typeName,
        ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };

    /// <summary>Makes the target wait for an event nothing publishes, so it runs until something ends it.</summary>
    private static void WaitForEvent(JsonNode target)
    {
        var wait = target["root"]!["activities"]![0]!;
        foreach (var name in new[] { "id", "nodeId", "name" }) wait[name] = "wait";
        wait["type"] = "Elsa.Event";
        wait.AsObject().Remove("text");
        wait["eventName"] = Literal("String", "acme.never");
    }

    private static async Task CancelAsync(Elsa3ImportHost host, string workflowExecutionId)
    {
        // The route answers 503 when the cancellation did not settle within its own budget; the run's state decides.
        using var cancelled = await host.Send(HttpMethod.Post, $"runtime/workflows/instances/{Uri.EscapeDataString(workflowExecutionId)}/cancel", new JsonObject());
        Assert.True(cancelled.StatusCode is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable, await cancelled.Content.ReadAsStringAsync());
        var run = await host.WaitForSettledAsync(workflowExecutionId);
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Cancelled, run.Describe());
    }

    private static async Task<RunState> RunCallerAsync(Elsa3ImportHost host, string callerFixture, string targetFixture)
    {
        var import = await host.ImportSelectionAsync($"import-{callerFixture}", [targetFixture, callerFixture]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item($"{targetFixture}-v1"), "workflowVersionId"));
        var caller = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item($"{callerFixture}-v1"), "workflowVersionId"));
        return await host.RunAsync(caller);
    }
}

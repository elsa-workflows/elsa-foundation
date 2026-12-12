using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1248: a reusable Complete whose outcome is JavaScript is imported, published and run on the real runtime: the
/// script carries over to the graph Complete's computed outcome. The
/// reusable declares <c>fail</c> and <c>succeed</c> and completes with its <c>Outcome</c> input; the caller passes its
/// own <c>Pick</c> input and routes every port, so each run shows which outcomes the converted Complete completed with.
/// </summary>
public sealed class ComputedCompleteOutcomeRunTests(ITestOutputHelper output)
{
    [Fact]
    public async Task The_caller_routes_on_the_outcomes_the_script_names()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await ImportAsync(host);

        foreach (var (pick, absent, expected) in new (JsonNode?, bool, string[])[]
                 {
                     ("succeed", false, ["succeed"]),
                     ("fail", false, ["fail"]),
                     (null, false, ["Done"]),
                     // An absent input reads as undefined in the scripts, which is Done too.
                     (null, true, ["Done"]),
                     ("done", false, ["Done"]),
                     ("Done", false, ["Done"]),
                     (new JsonArray("succeed", "fail", "succeed"), false, ["fail", "succeed"]),
                 })
        {
            var run = await host.RunAsync(caller, absent ? new JsonObject() : new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString() ?? "null"}: {run.Describe()}");

            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            Assert.Equal(ActivityExecutionStatus.Completed, Node(run, "call").Status);
            foreach (var (outcome, branch) in new[] { ("succeed", "on-succeed"), ("fail", "on-fail"), ("Done", "on-done") })
                Assert.Equal(expected.Contains(outcome), run.ExecutedNodeIds.Contains(branch));
        }
    }

    [Fact]
    public async Task An_outcome_the_workflow_does_not_declare_faults_the_activity_with_the_value_and_the_outcomes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await ImportAsync(host);

        const string unknown = "activity.graph.complete.outcome-unknown", invalid = "activity.graph.complete.computed-outcome-invalid";
        foreach (var (pick, code, declaredInMessage, message) in new (JsonNode?, string, bool, string)[]
                 {
                     // Names no declared outcome: the reusable activity faults at its boundary.
                     ("unknown_outcome", unknown, true, "names 'unknown_outcome', an outcome graph activity"),
                     ("Succeed", unknown, true, "names 'Succeed', an outcome graph activity"),
                     // Is no outcome at all: the Complete faults.
                     (new JsonArray(), invalid, false, "computed [], which is not an outcome"),
                     (42, invalid, false, "computed 42, which is not an outcome"),
                 })
        {
            var run = await host.RunAsync(caller, new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString()}: {run.Describe()}");

            // A real activity fault, not a retryable poisoned work item.
            Assert.Equal(WorkflowExecutionStatus.Faulted, run.Workflow?.Status);
            Assert.DoesNotContain("on-succeed", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-fail", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-done", run.ExecutedNodeIds);
            var fault = await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId) ?? throw new Xunit.Sdk.XunitException($"The run has no fault: {run.Describe()}.");
            // This host keeps no terminal output for a faulted run, so the read gives the fault's code only; the kernel's
            // Native.Run graph checks read its message there.
            if (fault == code) continue;
            Assert.Contains(message, fault, StringComparison.Ordinal);
            Assert.Contains("Complete node 'complete'", fault, StringComparison.Ordinal);
            if (declaredInMessage)
                Assert.Contains("It declares 'Done' ('done'), 'fail', 'succeed'.", fault, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A plain workflow's root Complete becomes <c>finish</c> with the script as its outcome: any non-empty name finishes
    /// it, null is Done, and a value that is not one name (a one-element list counts as its name) stops the run with a clear
    /// message. The kernel host has no retryable incident, so the Finish faults and the run with it, as any failing input
    /// does there (#6798). Its activity timeline carries no outcome names (see ExplicitOutcomesRunTests), so the name a
    /// run finished with is read from the run's journal, where Finish records it.
    /// </summary>
    [Fact]
    public async Task A_plain_workflow_finishes_with_the_name_the_script_returns()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync("import-computed-finish", ["plain-computed-finish"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("computed-finish-v1"), "workflowVersionId"));

        foreach (var (pick, absent, expected) in new (JsonNode?, bool, string)[] { ("Approved", false, "Approved"), (new JsonArray("Approved"), false, "Approved"), (null, false, "Done"), (null, true, "Done") })
        {
            // An absent input reads as undefined in the script.
            var run = await host.RunAsync(workflow, absent ? new JsonObject() : new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString() ?? "null"}: {run.Describe()}");

            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            Assert.Equal(ActivityExecutionStatus.Completed, Node(run, "complete").Status);
            var finishes = (await host.ReadJournalAsync(run.Workflow!.WorkflowExecutionId)).Where(entry => entry.Contains("finish:complete:", StringComparison.Ordinal)).ToArray();
            Assert.Equal([$"finish:complete:{expected}"], finishes.Select(entry => entry.Trim('"')));
        }

        foreach (var pick in new JsonNode?[] { new JsonArray("Approved", "Rejected"), new JsonArray(), new JsonArray(1), "", 42, true, new JsonObject { ["outcome"] = "Approved" } })
        {
            var run = await host.RunAsync(workflow, new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString()}: {run.Describe()}");

            Assert.Equal(WorkflowExecutionStatus.Faulted, run.Workflow?.Status);
            Assert.Equal(ActivityExecutionStatus.Faulted, Node(run, "complete").Status);
            Assert.Equal("finish.outcome.invalid", await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId));
            // This host keeps no terminal output for a faulted run; the message is on the incident the faulted Finish raised.
            var complete = Node(run, "complete");
            var detail = await host.GetJsonAsync($"runtime/workflows/instances/{Uri.EscapeDataString(complete.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(complete.ActivityExecutionId)}");
            Assert.Equal(
                [$"Finish node 'complete' computed {pick!.ToJsonString()}, which is not one outcome name. Finish ends the workflow with one outcome: return a non-empty name, or null for Done."],
                (detail["incidents"]?.AsArray() ?? []).Select(incident => (string?)incident?["message"]));
        }
    }

    private static async Task<PublishedWorkflow> ImportAsync(Elsa3ImportHost host)
    {
        var import = await host.ImportSelectionAsync("import-computed-outcome", ["reusable-computed-outcome", "caller-computed-outcome"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("computed-outcome-caller-v1"), "workflowVersionId"));
    }

    private static ActivityExecutionInspectionSummaryProjection Node(RunState run, string nodeId) =>
        run.Activities.SingleOrDefault(state => state.AuthoredActivityId == nodeId)
        ?? throw new Xunit.Sdk.XunitException($"Node '{nodeId}' did not run once: {run.Describe()}.");
}

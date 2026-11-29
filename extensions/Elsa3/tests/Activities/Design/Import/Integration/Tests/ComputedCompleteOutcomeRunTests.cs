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

        foreach (var (pick, expected) in new (JsonNode?, string[])[]
                 {
                     ("succeed", ["succeed"]),
                     ("fail", ["fail"]),
                     (null, ["Done"]),
                     ("done", ["Done"]),
                     ("Done", ["Done"]),
                     (new JsonArray("succeed", "fail", "succeed"), ["fail", "succeed"]),
                 })
        {
            var run = await host.RunAsync(caller, new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString() ?? "null"}: {run.Describe()}");

            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            Assert.Empty(run.Incidents);
            Assert.Equal(expected, Node(run, "call").Completion?.OutcomeNames.Order(StringComparer.Ordinal));
            foreach (var (outcome, branch) in new[] { ("succeed", "on-succeed"), ("fail", "on-fail"), ("Done", "on-done") })
                Assert.Equal(expected.Contains(outcome), run.ExecutedNodeIds.Contains(branch));
        }
    }

    [Fact]
    public async Task An_outcome_the_workflow_does_not_declare_faults_the_activity_with_the_value_and_the_outcomes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await ImportAsync(host);

        foreach (var (pick, declaredInMessage, message) in new (JsonNode?, bool, string)[]
                 {
                     // Names no declared outcome: the reusable activity faults at its boundary.
                     ("unknown_outcome", true, "names 'unknown_outcome', an outcome graph activity"),
                     ("Succeed", true, "names 'Succeed', an outcome graph activity"),
                     // Is no outcome at all: the Complete faults.
                     (new JsonArray(), false, "computed [], which is not an outcome"),
                     (42, false, "computed 42, which is not an outcome"),
                 })
        {
            var run = await host.RunAsync(caller, new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString()}: {run.Describe()}");

            // A real activity fault, not a retryable poisoned work item.
            Assert.Equal(WorkflowExecutionStatus.Faulted, run.Workflow?.Status);
            Assert.DoesNotContain(run.Incidents, incident => incident.FailureType == "SchedulerWorkPoisoned");
            Assert.DoesNotContain("on-succeed", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-fail", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-done", run.ExecutedNodeIds);
            var fault = run.Activities.Select(state => state.Fault).Where(candidate => candidate is not null)
                .Single(candidate => candidate!.Message.Contains(message, StringComparison.Ordinal))!;
            Assert.Contains("Complete node 'complete'", fault.Message, StringComparison.Ordinal);
            if (declaredInMessage)
                Assert.Contains("It declares 'Done' ('done'), 'fail', 'succeed'.", fault.Message, StringComparison.Ordinal);
        }
    }

    private static async Task<PublishedWorkflow> ImportAsync(Elsa3ImportHost host)
    {
        var import = await host.ImportSelectionAsync("import-computed-outcome", ["reusable-computed-outcome", "caller-computed-outcome"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("computed-outcome-caller-v1"), "workflowVersionId"));
    }

    private static ActivityExecutionState Node(RunState run, string nodeId) =>
        run.Activities.SingleOrDefault(state => state.Execution.ExecutableNodeId == nodeId)
        ?? throw new Xunit.Sdk.XunitException($"Node '{nodeId}' did not run once: {run.Describe()}.");
}

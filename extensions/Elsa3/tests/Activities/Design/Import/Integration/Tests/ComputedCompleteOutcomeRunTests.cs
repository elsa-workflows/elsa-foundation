using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1248: a reusable Complete whose outcome is JavaScript is imported, published and run on the real runtime. The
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
    public async Task An_outcome_the_workflow_does_not_declare_stops_the_run_with_the_value_and_the_outcomes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var caller = await ImportAsync(host);

        // Two values here; every value shape is covered by the value-script tests in Elsa3.Mapping.Tests.
        foreach (var pick in new JsonNode?[] { "unknown_outcome", new JsonArray() })
        {
            var run = await host.RunAsync(caller, new JsonObject { ["Pick"] = pick?.DeepClone() });
            output.WriteLine($"{pick?.ToJsonString()}: {run.Describe()}");

            Assert.NotEqual(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
            Assert.DoesNotContain("on-succeed", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-fail", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-done", run.ExecutedNodeIds);
            // Elsa 4 stops the run at a retryable input-failure incident, as for any input expression that throws.
            var incident = Assert.Single(run.Incidents);
            Assert.Contains("Complete 'complete' got ", incident.Message, StringComparison.Ordinal);
            Assert.Contains("It may complete with 'Done', 'fail', 'succeed'", incident.Message, StringComparison.Ordinal);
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

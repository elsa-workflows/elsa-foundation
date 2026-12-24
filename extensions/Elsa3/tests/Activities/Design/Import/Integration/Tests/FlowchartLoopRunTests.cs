using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>An Elsa 3 flowchart that retries from two places in its middle imports, publishes and runs on the kernel host.</summary>
public sealed class FlowchartLoopRunTests
{
    [Fact]
    public async Task A_loop_in_the_middle_of_a_flowchart_repeats_until_its_condition_ends_it()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("flow-switch-match-any"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "retry-v1"; source["definitionId"] = "retry"; source["name"] = "retry";
        source["variables"] = new JsonArray(Attempts());
        var root = Activity("root", "Elsa.Flowchart", ("activities", new JsonArray(
            Activity("start", "Elsa.WriteLine", ("text", Input("String", "Literal", "start"))),
            Activity("attempt", "Elsa.SetVariable", ("variable", Attempts()), ("value", Input("Object", "JavaScript", "(getAttempts() ?? 0) + 1"))),
            Activity("failed", "Elsa.FlowDecision", ("condition", Input("Boolean", "JavaScript", "getAttempts() < 2"))),
            Activity("rejected", "Elsa.FlowDecision", ("condition", Input("Boolean", "JavaScript", "getAttempts() < 3"))),
            Activity("end", "Elsa.WriteLine", ("text", Input("String", "Literal", "end"))))));
        root["connections"] = new JsonArray(
            Connection("start", "Done", "attempt"), Connection("attempt", "Done", "failed"),
            Connection("failed", "True", "attempt"), Connection("failed", "False", "rejected"),
            Connection("rejected", "True", "attempt"), Connection("rejected", "False", "end"));
        source["root"] = root;

        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var applied = await host.ApplyAsync(handle, plan, "import-retry", "retry-v1");
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());

        var run = await host.RunAsync(await host.PublishWorkflowAsync(Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId")));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal(["start", "attempt", "failed", "attempt", "failed", "rejected", "attempt", "failed", "rejected", "end"],
            run.ExecutedNodeIds.Where(id => id != "root"));
    }

    private static JsonObject Attempts() => new() { ["id"] = "attempts", ["name"] = "Attempts", ["typeName"] = "Object" };

    private static JsonObject Input(string typeName, string expressionType, string value) => new()
    {
        ["typeName"] = typeName, ["expression"] = new JsonObject { ["type"] = expressionType, ["value"] = value }
    };

    private static JsonObject Connection(string source, string port, string target) => new()
    {
        ["source"] = new JsonObject { ["activity"] = source, ["port"] = port },
        ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" }
    };

    private static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject { ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject() };
        foreach (var (key, value) in properties) node[key] = value;
        return node;
    }
}

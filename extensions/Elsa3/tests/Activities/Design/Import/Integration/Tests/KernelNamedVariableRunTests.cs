using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #6797: an Elsa 3 workflow whose variables are named <c>output</c> and <c>index</c> imports, publishes and runs on the
/// kernel host, which keeps its workflow outputs and a For's index under those names. Each Switch routes by a condition
/// that reads the variables, so the branch that ran shows what the read gave: inside the For and after it. Inside the
/// For the variable <c>index</c> is read by a bound read, which a Set copies into <c>seen</c>; a script that reads that
/// name there is refused at import on every host (<c>VF-IMP-010</c>), because Elsa 4 reads the loop's own first.
/// </summary>
public sealed class KernelNamedVariableRunTests
{
    [Fact]
    public async Task Variables_named_output_and_index_are_read_inside_a_For_and_after_it()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("flow-switch-match-any"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "named-variables-v1"; source["definitionId"] = "named-variables"; source["name"] = "named-variables";
        source["variables"] = new JsonArray(
            new JsonObject { ["id"] = "output", ["name"] = "output", ["typeName"] = "String", ["value"] = "kept" },
            new JsonObject { ["id"] = "index", ["name"] = "index", ["typeName"] = "String", ["value"] = "mine" },
            new JsonObject { ["id"] = "seen", ["name"] = "seen", ["typeName"] = "String" });
        var copy = Activity("copy", "Elsa.SetVariable",
            ("variable", new JsonObject { ["id"] = "seen", ["name"] = "seen", ["typeName"] = "String" }),
            ("value", new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "Variable", ["value"] = new JsonObject { ["id"] = "index", ["name"] = "index", ["typeName"] = "String" } } }));
        var loop = Activity("loop", "Elsa.For",
            ("start", Literal("1", "Int32")), ("end", Literal("2", "Int32")), ("step", Literal("1", "Int32")), ("outerBoundInclusive", Literal("true", "Boolean")),
            ("body", Activity("pass", "Elsa.Sequence", ("activities", new JsonArray(copy, Route("inside", "getOutput() === 'kept'"))))));
        source["root"] = Activity("root", "Elsa.Sequence", ("activities", new JsonArray(loop, Route("after", "getSeen() === 'mine' && getIndex() === 'mine' && getOutput() === 'kept'"))));

        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var applied = await host.ApplyAsync(handle, plan, "import-named-variables", "named-variables-v1");
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        var version = Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId");

        var run = await host.RunAsync(await host.PublishWorkflowAsync(version));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        // Two passes of the loop, then the Switch after it: each read both variables.
        Assert.Equal(["inside-matched", "inside-matched", "after-matched"], run.ExecutedNodeIds.Where(id => id.EndsWith("-matched", StringComparison.Ordinal) || id.EndsWith("-fallback", StringComparison.Ordinal)));
    }

    private static JsonObject Route(string id, string condition)
    {
        var route = Activity(id, "Elsa.Switch", ("mode", Literal("MatchFirst")), ("cases", new JsonArray(new JsonObject
        {
            ["label"] = "matched",
            ["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = condition },
            ["activity"] = Activity($"{id}-matched", "Elsa.WriteLine", ("text", Literal("matched")))
        })));
        route["default"] = Activity($"{id}-fallback", "Elsa.WriteLine", ("text", Literal("fallback")));
        return route;
    }

    private static JsonObject Literal(string value, string type = "String") => new()
    {
        ["typeName"] = type, ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };

    private static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject { ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject() };
        foreach (var (key, value) in properties) node[key] = value;
        return node;
    }
}

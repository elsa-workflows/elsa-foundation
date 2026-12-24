using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1222 FR-008 and FR-011 on the kernel host (#5890): a condition that reads a variable by a computed name is
/// served the variable's value through real import, publication and a run, and a name no variable has reads undefined.
/// The Switch routes by the condition, so the branch that ran shows what the read gave.
/// </summary>
public sealed class KernelComputedVariableReadRunTests
{
    [Theory]
    [InlineData("getVariable(getWhich()) === 'hit'", "matched")]
    [InlineData("getVariable(getWhich()) === 'miss'", "fallback")]
    [InlineData("getVariable(getWhich() + '-none') === undefined", "matched")]
    public async Task A_condition_reads_a_variable_by_a_computed_name(string condition, string expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("flow-switch-match-any"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "computed-read-v1"; source["definitionId"] = "computed-read"; source["name"] = "computed-read";
        source["variables"] = new JsonArray(
            new JsonObject { ["id"] = "which", ["name"] = "which", ["typeName"] = "String", ["value"] = "target" },
            new JsonObject { ["id"] = "target", ["name"] = "target", ["typeName"] = "String", ["value"] = "hit" });
        var route = Activity("route", "Elsa.Switch", ("mode", Literal("MatchFirst")), ("cases", new JsonArray(new JsonObject
        {
            ["label"] = "matched",
            ["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = condition },
            ["activity"] = Activity("matched", "Elsa.WriteLine", ("text", Literal("matched")))
        })));
        route["default"] = Activity("fallback", "Elsa.WriteLine", ("text", Literal("fallback")));
        source["root"] = Activity("root", "Elsa.Sequence", ("activities", new JsonArray(route)));

        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var applied = await host.ApplyAsync(handle, plan, "import-computed-read", "computed-read-v1");
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        var version = Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId");

        var run = await host.RunAsync(await host.PublishWorkflowAsync(version));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal([expected], run.ExecutedNodeIds.Where(id => id is "matched" or "fallback"));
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

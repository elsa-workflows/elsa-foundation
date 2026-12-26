using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #6466, ADR 0045 section 2, through real publication and a real run: an optional workflow input without a default
/// reads null when the caller leaves it out or passes null, whatever its type. acme.send-reminder has an optional ExpiresAt.
/// </summary>
public sealed class OptionalInputRunTests
{
    [Theory]
    [InlineData("DateTime", "{}", "null")]
    [InlineData("DateTime", """{"expiresAt":null}""", "null")]
    [InlineData("DateTime", """{"expiresAt":"2027-01-31T09:00:00Z"}""", "\"2027-01-31T09:00:00Z\"")]
    [InlineData("Int32", "{}", "null")]
    [InlineData("Int32", """{"expiresAt":null}""", "null")]
    [InlineData("Int32", """{"expiresAt":17}""", "17")]
    [InlineData("Boolean", "{}", "null")]
    public async Task An_optional_input_reads_null_unless_the_caller_gives_it_a_value(string type, string inputs, string expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var valueType = new JsonObject { ["alias"] = type, ["collectionKind"] = "single" };
        var submitted = await host.PostAsync("design/workflows/definitions/submit", new JsonObject
        {
            ["name"] = "acme.send-reminder",
            ["state"] = new JsonObject
            {
                ["variables"] = new JsonArray(),
                ["inputs"] = new JsonArray(new JsonObject
                {
                    ["referenceKey"] = "expires-at", ["name"] = "expiresAt", ["displayName"] = "Expires at", ["type"] = valueType.DeepClone(), ["isRequired"] = false
                }),
                ["outputs"] = new JsonArray(new JsonObject
                {
                    ["referenceKey"] = "seen", ["name"] = "seen", ["displayName"] = "Seen", ["type"] = valueType.DeepClone()
                }),
                ["rootActivity"] = new JsonObject
                {
                    ["nodeId"] = "report", ["activityVersionId"] = "elsa.intrinsic.set-output@1",
                    ["intrinsic"] = new JsonObject { ["kind"] = "setOutput", ["valueType"] = valueType },
                    ["inputs"] = new JsonArray(
                        Binding("name", "Literal", "seen"),
                        Binding("value", "Input", new JsonObject { ["referenceKey"] = "expires-at" })),
                    ["outputs"] = new JsonArray()
                }
            }
        });

        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(submitted, "version", "id"));
        var run = await host.RunAsync(workflow, JsonNode.Parse(inputs)!.AsObject());

        Assert.True(run.Workflow!.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var outputs = await host.ReadOutputsAsync(run.Workflow.WorkflowExecutionId);
        Assert.True(outputs!.TryGetPropertyValue("seen", out var seen));
        Assert.Equal(expected, seen?.ToJsonString() ?? "null");
    }

    private static JsonObject Binding(string key, string expressionType, JsonNode value) =>
        new() { ["referenceKey"] = key, ["value"] = new JsonObject { ["expressionType"] = expressionType, ["value"] = value } };
}

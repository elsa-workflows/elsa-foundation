using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1232 on the kernel host (#5890): a published workflow's UndefinedAsNull policy decides what an input expression
/// that yields undefined gives, through real publication and a real run.
/// </summary>
public sealed class KernelUndefinedAsNullRunTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_undefined_input_expression_follows_the_workflows_policy(bool undefinedAsNull)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var key = typeof(WriteLine).FullName!;
        var catalog = await host.GetJsonAsync($"design/activities/definitions?search={Uri.EscapeDataString(key)}");
        var activity = Assert.Single(catalog["items"]!.AsArray(), item => (string?)item?["definition"]?["activityTypeKey"] == key);
        // An optional member that is not there: undefined, as `variables.optional?.x` gives for a missing member.
        var expression = new ExpressionDefinition("JavaScript", "({}).optional?.x", new TypeReference("String"),
            new Dictionary<string, ExpressionParameterBinding>(), JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
        var submitted = await host.PostAsync("design/workflows/definitions/submit", new JsonObject
        {
            ["name"] = "undefined input " + undefinedAsNull,
            ["state"] = new JsonObject
            {
                ["variables"] = new JsonArray(), ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray(),
                ["strategyOptions"] = new JsonObject { ["nullHandling"] = new JsonObject { ["defaultOnNull"] = false, ["undefinedAsNull"] = undefinedAsNull } },
                ["rootActivity"] = new JsonObject
                {
                    ["nodeId"] = "line", ["activityVersionId"] = Elsa3ImportHost.Required(activity, "definition", "headVersionId"),
                    ["inputs"] = new JsonArray(new JsonObject
                    {
                        ["referenceKey"] = "text",
                        ["value"] = new JsonObject { ["expressionType"] = "JavaScript", ["value"] = JsonSerializer.SerializeToNode(expression, new JsonSerializerOptions(JsonSerializerDefaults.Web)) }
                    }),
                    ["outputs"] = new JsonArray()
                }
            }
        });

        var run = await host.RunAsync(await host.PublishWorkflowAsync(Elsa3ImportHost.Required(submitted, "version", "id")));

        if (undefinedAsNull)
        {
            Assert.True(run.Workflow!.Status == WorkflowExecutionStatus.Completed, run.Describe());
            return;
        }
        Assert.True(run.Workflow!.Status == WorkflowExecutionStatus.Faulted, run.Describe());
        // The kernel host keeps a fault's code, and no message (#6664), so VF-UNDEF-001 itself is asserted where the
        // evaluation request is built (PortableNativeExpressionsTests).
        Assert.Equal("expression.failed", await host.ReadFaultAsync(run.Workflow.WorkflowExecutionId));
    }
}

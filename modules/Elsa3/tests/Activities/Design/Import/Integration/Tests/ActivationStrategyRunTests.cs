using System.Net;
using System.Text.Json.Nodes;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

public sealed class ActivationStrategyRunTests
{
    /// <summary>A reusable workflow keeps its strategy for the runs that start it by its id.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_imported_singleton_refuses_a_second_start_while_a_run_waits(bool reusable)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var workflow = await ImportAndPublishAsync(host, reusable);

        var active = await host.ExecuteAsync(workflow);
        using var second = await host.Send(HttpMethod.Post, $"runtime/workflows/executables/{Uri.EscapeDataString(workflow.ArtifactId)}/execute",
            new JsonObject { ["sourceReferenceId"] = workflow.SourceReferenceId, ["inputs"] = new JsonObject() });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var body = JsonNode.Parse(await second.Content.ReadAsStringAsync())!;
        Assert.Equal("AlreadyRunning", (string?)body["reason"]);
        Assert.Equal(active, (string?)body["activeWorkflowExecutionId"]);
    }

    private static async Task<PublishedWorkflow> ImportAndPublishAsync(Elsa3ImportHost host, bool reusable)
    {
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("fault-target"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "import-orders-v1";
        source["definitionId"] = "acme.import-orders";
        source["name"] = "acme.import-orders";
        source["options"]!["activationStrategyType"] = "Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy, Elsa.Workflows.Runtime";
        source["options"]!["usableAsActivity"] = reusable;
        source["root"] = new JsonObject
        {
            ["id"] = "approval", ["nodeId"] = "approval", ["name"] = "approval", ["type"] = "Elsa.Event", ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject(),
            ["eventName"] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = "orders.approved" } }
        };

        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString(), reusable ? ["acme.import-orders"] : []);
        var (plan, items) = await host.AnalyzeAsync(handle);
        var apply = await host.ApplyAsync(handle, plan, "import-orders", ["import-orders-v1"]);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId"));
    }
}

using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// An Elsa 3 workflow that is usable as an activity could also be started by its definition id. An import that is asked to
/// (<c>alsoAsWorkflow</c>) creates a workflow of that id which runs the imported activity (#6850).
/// </summary>
public sealed class StartReusableByIdRunTests
{
    [Fact]
    public async Task A_converted_caller_starts_the_reusable_by_its_old_id_as_a_run_of_its_own()
    {
        // The Order 7 case: the child owns 'Order 7' and 'order-7' and completes Approved; the caller keeps its own name
        // and correlation, follows Done and reads the output.
        var export = Export("reusable-enrich", "execute-caller");
        var caller = Version(export, "execute-caller-v1");
        CompleteWith(Version(export, "enrich-v1"), "Approved");
        ReadResultOf(caller, "enrich", """({ Order: { id: 7 } })""");
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await ImportAsync(host, "order-7", export, "enrich");

        await host.PublishWorkflowAsync(import.WorkflowVersionId("enrich-v1"));
        var run = await host.RunAsync(await host.PublishWorkflowAsync(import.WorkflowVersionId("execute-caller-v1")));
        var (child, _) = await host.WaitForActorAsync("enrich");
        var childRun = await host.WaitForSettledAsync(child.Header.Ref.Id);

        Assert.True(childRun.Workflow?.Status == WorkflowExecutionStatus.Completed, childRun.Describe());
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("after", run.ExecutedNodeIds);
        Assert.Equal("order-7", childRun.Workflow!.CorrelationId);
        Assert.Null(run.Workflow!.CorrelationId);
        Assert.Equal("Order 7", InstanceName(childRun));
        Assert.Null(InstanceName(run));
        Assert.Equal(run.Workflow.WorkflowExecutionId, childRun.Workflow.ParentWorkflowExecutionId);
        var outputs = await host.ReadOutputsAsync(run.Workflow.WorkflowExecutionId);
        Assert.Equal("""{"id":7,"checked":true}""", outputs?["answer"]?.ToJsonString());
    }

    [Fact]
    public async Task Only_the_reusable_that_was_asked_for_gets_a_workflow()
    {
        await using var host = await Elsa3ImportHost.StartAsync();

        var import = await ImportAsync(host, "mixed", Export("reusable-enrich", "reusable-completes-several"), "fan-out");

        Assert.Equal("fan-out", (string?)import.Item("fan-out-v1")["workflowDefinitionId"]);
        Assert.Null((string?)import.Item("enrich-v1")["workflowDefinitionId"]);
        // Both are activities, and the workflow runs to its end whatever outcomes the activity completes with.
        Assert.All(import.Items, item => Assert.NotNull((string?)item["activityDefinitionVersionId"]));
        var run = await host.RunAsync(await host.PublishWorkflowAsync(import.WorkflowVersionId("fan-out-v1")));
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
    }

    [Fact]
    public async Task An_unknown_id_refuses_the_apply_of_any_selection()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionJsonAsync(Export("reusable-completes-several").ToJsonString(), "typo");
        var (plan, items) = await host.AnalyzeAsync(handle);

        var applied = await host.ApplyAsync(handle, plan, "unknown", items.Select(item => Elsa3ImportHost.Required(item, "sourceVersionId")).ToArray());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, applied.StatusCode);
        Assert.Contains("ELS3-REUSABLE-ALSO-AS-WORKFLOW-UNKNOWN", applied.Body.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Object")]
    [InlineData("String")]
    [InlineData("Int32")]
    [InlineData("String[]")]
    public async Task An_output_the_reusable_did_not_set_does_not_fail_the_started_workflow(string type)
    {
        var export = Export("reusable-completes-several");
        export[0]!["outputs"]!.AsArray().Add(new JsonObject { ["type"] = type, ["name"] = "Unset", ["displayName"] = "Unset" });
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await ImportAsync(host, "unset", export, "fan-out");

        var run = await host.RunAsync(await host.PublishWorkflowAsync(import.WorkflowVersionId("fan-out-v1")));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
    }

    [Fact]
    public async Task Repeating_the_import_reuses_the_workflow_and_a_newer_version_becomes_its_next_version()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var first = await ImportAsync(host, "first", Export("reusable-completes-several"), "fan-out");
        var workflows = await WorkflowRowsAsync(host);

        await ImportAsync(host, "again", Export("reusable-completes-several"), "fan-out");
        Assert.NotEmpty(workflows);
        Assert.Equal(workflows, await WorkflowRowsAsync(host));

        var newer = Export("reusable-completes-several");
        var v2 = newer[0]!.DeepClone();
        v2["id"] = "fan-out-v2";
        v2["version"] = 2;
        newer.Add(v2);
        var second = await ImportAsync(host, "newer", newer, "fan-out");

        Assert.Equal(first.WorkflowVersionId("fan-out-v1"), second.WorkflowVersionId("fan-out-v1"));
        Assert.Equal("fan-out", (string?)second.Item("fan-out-v2")["workflowDefinitionId"]);
        Assert.NotEqual(first.WorkflowVersionId("fan-out-v1"), second.WorkflowVersionId("fan-out-v2"));
    }

    [Fact]
    public async Task Each_version_of_the_workflow_runs_its_own_version_of_the_activity()
    {
        var export = Export("reusable-enrich");
        var newer = JsonNode.Parse(export[0]!.ToJsonString().Replace("checked: true", "checked: 'v2'", StringComparison.Ordinal))!;
        newer["id"] = "enrich-v2";
        newer["version"] = 2;
        export.Add(newer);
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await ImportAsync(host, "versions", export, "enrich");

        // The newer activity version is published already when the older workflow version is, and it runs.
        Assert.Equal("""{"id":7,"checked":true}""", await ResultOfAsync("enrich-v1"));
        Assert.Equal("""{"id":7,"checked":"v2"}""", await ResultOfAsync("enrich-v2"));

        async Task<string?> ResultOfAsync(string sourceVersionId)
        {
            var workflow = await host.PublishWorkflowAsync(import.WorkflowVersionId(sourceVersionId));
            var run = await host.RunAsync(workflow, new JsonObject { ["Order"] = new JsonObject { ["id"] = 7 } });
            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            return (await host.ReadOutputsAsync(run.Workflow.WorkflowExecutionId))?["Result"]?.ToJsonString();
        }
    }

    [Fact]
    public async Task An_input_and_an_output_of_one_name_stay_apart()
    {
        var export = Export("reusable-enrich");
        export[0]!["outputs"]![0]!["name"] = "Order";
        foreach (var activity in export[0]!["root"]!["activities"]!.AsArray().Where(activity => (string?)activity!["type"] == "Elsa.SetOutput"))
            activity!["outputName"]!["expression"]!["value"] = "Order";
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await ImportAsync(host, "same-name", export, "enrich");

        var run = await host.RunAsync(await host.PublishWorkflowAsync(import.WorkflowVersionId("enrich-v1")), new JsonObject { ["Order"] = new JsonObject { ["id"] = 7 } });

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal("""{"id":7,"checked":true}""", (await host.ReadOutputsAsync(run.Workflow.WorkflowExecutionId))?["Order"]?.ToJsonString());
    }

    [Fact]
    public async Task Asking_after_a_first_import_adds_the_workflow_to_the_imported_activity()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var first = await ImportAsync(host, "without", Export("reusable-completes-several"));

        var second = await ImportAsync(host, "with", Export("reusable-completes-several"), "fan-out");

        Assert.Equal((string?)first.Item("fan-out-v1")["activityDefinitionVersionId"], (string?)second.Item("fan-out-v1")["activityDefinitionVersionId"]);
        var run = await host.RunAsync(await host.PublishWorkflowAsync(second.WorkflowVersionId("fan-out-v1")));
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
    }

    [Fact]
    public async Task A_strategy_only_a_started_run_had_is_refused_when_the_workflow_is_asked_for()
    {
        var export = Export("reusable-completes-several");
        export[0]!["options"]!["activationStrategyType"] = "Elsa.Workflows.ActivationValidators.SingletonStrategy, Elsa.Workflows.Core";
        await using var host = await Elsa3ImportHost.StartAsync();

        await ImportAsync(host, "activity-only", export);
        var handle = await host.UploadCollectionJsonAsync(export.ToJsonString(), "fan-out");
        var (plan, _) = await host.AnalyzeAsync(handle);
        var refused = await host.ApplyAsync(handle, plan, "with", ["fan-out-v1"]);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var diagnostic = Assert.Single(refused.Body["diagnostics"]!.AsArray(), item => (int?)item!["severity"] == 2);
        Assert.Equal("$.options.activationStrategyType", (string?)diagnostic!["path"]);
        Assert.Contains("asked to also create a workflow", (string?)diagnostic["guidance"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_older_regular_version_never_takes_the_place_of_the_newest_reusable_one(bool newestIsRefused)
    {
        var export = Export("reusable-completes-several");
        var older = export[0]!.DeepClone();
        older["id"] = "fan-out-v0";
        older["version"] = 0;
        older["options"]!["usableAsActivity"] = false;
        older["root"]!["activities"] = new JsonArray();
        older["root"]!["connections"] = new JsonArray();
        export.Add(older);
        if (newestIsRefused)
            export[0]!["options"]!["activationStrategyType"] = "Elsa.Workflows.ActivationValidators.SingletonStrategy, Elsa.Workflows.Core";

        var published = await FolderImportAsync(export, "fan-out");

        Assert.Equal(!newestIsRefused, published);
    }

    [Fact]
    public async Task An_id_without_a_file_does_not_stop_the_engine_start() =>
        Assert.False(await FolderImportAsync(Export("reusable-completes-several"), "taken-away"));

    /// <summary>Imports at engine start; returns whether workflow 'fan-out' is published, and checks that it then runs the activity.</summary>
    private static async Task<bool> FolderImportAsync(JsonArray export, string alsoAsWorkflow)
    {
        var folder = Directory.CreateTempSubdirectory("elsa3-folder-");
        try
        {
            await File.WriteAllTextAsync(Path.Join(folder.FullName, "export.json"), export.ToJsonString());
            await using var host = await Elsa3ImportHost.StartAsync(reconcileFolder: folder.FullName, alsoAsWorkflow: [alsoAsWorkflow]);
            if (await host.ActivePublicationAsync("fan-out") is not { } publication)
                return false;
            var run = await host.RunAsync(publication.Workflow);
            Assert.Contains("run-activity", run.ExecutedNodeIds);
            return true;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_import_at_engine_start_publishes_the_workflow_and_its_caller()
    {
        var folder = Directory.CreateTempSubdirectory("elsa3-folder-");
        try
        {
            var export = Export("reusable-completes-several", "execute-caller");
            ReadResultOf(Version(export, "execute-caller-v1"), "fan-out", "({})");
            await File.WriteAllTextAsync(Path.Join(folder.FullName, "export.json"), export.ToJsonString());

            await using var host = await Elsa3ImportHost.StartAsync(reconcileFolder: folder.FullName, alsoAsWorkflow: ["fan-out"]);

            Assert.NotNull(await host.ActivePublicationAsync("fan-out"));
            var caller = await host.ActivePublicationAsync("execute-caller");
            Assert.NotNull(caller);
            var run = await host.RunAsync(caller.Value.Workflow);
            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<KeyValuePair<string, long>[]> WorkflowRowsAsync(Elsa3ImportHost host) =>
        (await host.CountDesignRowsAsync()).Where(table => table.Key.Contains("workflow_definition", StringComparison.Ordinal)).OrderBy(table => table.Key, StringComparer.Ordinal).ToArray();

    private static string? InstanceName(RunState run) => run.Workflow!.SystemMetadata.GetValueOrDefault(RuntimeMetadataKeys.InstanceName);

    private static JsonArray Export(params string[] fixtures) => JsonNode.Parse(Elsa3ImportHost.Collection(fixtures))!.AsArray();

    private static JsonNode Version(JsonArray export, string id) => export.Single(definition => (string?)definition!["id"] == id)!;

    /// <summary>Ends the reusable's flowchart with a Complete that gives <paramref name="outcome"/>.</summary>
    private static void CompleteWith(JsonNode reusable, string outcome)
    {
        var complete = Export("reusable-completes-several")[0]!["root"]!["activities"]![0]!.DeepClone();
        complete["outcomes"]!["expression"]!["value"] = $"[\"{outcome}\"]";
        reusable["outcomes"] = new JsonArray(outcome);
        reusable["root"]!["activities"]!.AsArray().Add(complete);
        reusable["root"]!["connections"]!.AsArray().Add(Connection("set-result", "complete"));
    }

    /// <summary>Points the caller's Execute Workflow at <paramref name="target"/> and sets the caller's output from the target's.</summary>
    private static void ReadResultOf(JsonNode caller, string target, string inputs)
    {
        var call = caller["root"]!["activities"]![0]!;
        call["workflowDefinitionId"] = Value("String", "Literal", target);
        call["input"] = Value("ObjectDictionary", "JavaScript", inputs);
        call["result"] = new JsonObject { ["typeName"] = "Object", ["memoryReference"] = new JsonObject { ["id"] = "result" } };
        caller["variables"] = new JsonArray(new JsonObject { ["id"] = "result", ["name"] = "CallResult", ["typeName"] = "Object" });
        caller["outputs"] = new JsonArray(new JsonObject { ["type"] = "Object", ["name"] = "answer", ["displayName"] = "answer" });
        var read = call.DeepClone().AsObject();
        foreach (var member in new[] { "workflowDefinitionId", "input", "result", "waitForCompletion" }) read.Remove(member);
        foreach (var member in new[] { "id", "nodeId", "name" }) read[member] = "read";
        read["type"] = "Elsa.SetOutput";
        read["outputName"] = Value("String", "Literal", "answer");
        read["outputValue"] = Value("Object", "JavaScript", "return getCallResult().Output.Result;");
        caller["root"]!["activities"]!.AsArray().Add(read);
        caller["root"]!["connections"]!.AsArray().Add(Connection("after", "read"));
    }

    private static JsonObject Value(string typeName, string expressionType, string value) =>
        new() { ["typeName"] = typeName, ["expression"] = new JsonObject { ["type"] = expressionType, ["value"] = value } };

    private static JsonObject Connection(string source, string target) => new()
    {
        ["source"] = new JsonObject { ["activity"] = source, ["port"] = "Done" },
        ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" }
    };

    private static async Task<Imported> ImportAsync(Elsa3ImportHost host, string key, JsonArray export, params string[] alsoAsWorkflow)
    {
        var handle = await host.UploadCollectionJsonAsync(export.ToJsonString(), alsoAsWorkflow);
        var (plan, items) = await host.AnalyzeAsync(handle);
        var applied = await host.ApplyAsync(handle, plan, key, items.Select(item => Elsa3ImportHost.Required(item, "sourceVersionId")).ToArray());
        Assert.True(applied.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, applied.Body.ToJsonString());
        return new(items);
    }

    private sealed record Imported(IReadOnlyList<JsonNode> Items)
    {
        public JsonNode Item(string sourceVersionId) => Items.Single(item => (string?)item["sourceVersionId"] == sourceVersionId);
        public string WorkflowVersionId(string sourceVersionId) => Elsa3ImportHost.Required(Item(sourceVersionId), "workflowVersionId");
    }
}

using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Models;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1244 User Stories 1–3: an Elsa 3 reusable workflow whose body uses Set Variable, Set Output, Correlate and Set Name
/// imports, publishes and runs as a graph activity; Finish and an undeclared Set Output are refused with their own codes.
/// </summary>
public sealed class ImportedReusableIntrinsicsTests
{
    [Fact]
    public async Task Enrich_sets_its_variable_and_output_and_the_caller_reads_the_output()
    {
        // US3 AS1, SC-001 (spec 236 SC-006): the body sets its own variable Draft, Set Output 'result' writes the declared
        // output Result from it, and the caller's captured Result carries checked = true. US2 AS1: Correlate and Set Name in
        // the body act on the caller's instance.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items) = await host.ImportAsync("enrich", "reusable-enrich", "caller-enrich");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        AssertPublished(apply.Body);
        var caller = await host.PublishWorkflowAsync(WorkflowVersionId(items, "enrich-caller-v1"));

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-checked", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-unchecked", run.ExecutedNodeIds);
        Assert.Equal("order-7", run.Workflow!.CorrelationId);
        Assert.Equal("Order 7", run.Workflow.SystemMetadata[Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.InstanceName]);
        // The kernel's timeline lists an intrinsic as a step of its own.
        Assert.Contains("set-draft", run.ExecutedNodeIds);
    }

    [Fact]
    public async Task SetDiscount_sets_its_variable_from_that_variable()
    {
        // Spec 1244 US1 on a kernel host (#6737): the body sets Total to 100, a second Set Variable writes Total from an
        // expression that reads Total (100 * 0.9), and the decision after it reads the new value. Only a read of the
        // first write followed by the second write gives 90.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items, caller) = await host.ImportCalledAsync("set-discount", "set-discount-v1", null, "reusable-set-discount");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        AssertPublished(apply.Body);
        var reusable = Assert.Single(items);
        var approved = await host.ResolveBodyNodeIdAsync(caller, "approved");

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state =>
            state.ActivityType == Elsa3ImportHost.Required(reusable, "activityTypeKey") && state.Status == ActivityExecutionStatus.Completed);
        // The decision reads Total == 90, so the one Complete the body reaches is the Approved one.
        var complete = Assert.Single(run.Activities, state => state.ActivityType == "Elsa.Complete");
        Assert.Equal(approved, complete.ExecutableNodeId);
    }

    [Fact]
    public async Task An_output_no_Set_Output_wrote_reads_as_null_in_the_caller()
    {
        // FR-010, Elsa 3 parity: maybe-tag sets its output Tag only when Flag is true. Called with false, the body's initial
        // Set Output of null stands, and the caller reads Tag as null instead of faulting on an absent output.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items) = await host.ImportAsync("maybe-tag", "reusable-maybe-tag", "caller-maybe-tag");
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var caller = await host.PublishWorkflowAsync(WorkflowVersionId(items, "maybe-tag-caller-v1"));

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-null", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-value", run.ExecutedNodeIds);
    }

    [Fact]
    public async Task A_body_Set_Output_replaces_the_initial_null()
    {
        // FR-010: called with Flag true, the body's own Set Output runs after the initial null and the caller reads its value.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items) = await host.ImportAsync("maybe-tag-set", "reusable-maybe-tag", "caller-maybe-tag-set");
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var caller = await host.PublishWorkflowAsync(WorkflowVersionId(items, "maybe-tag-set-caller-v1"));

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-value", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-null", run.ExecutedNodeIds);
    }

    [Theory]
    [InlineData("If", "caller-maybe-tag", "on-null")]
    [InlineData("If", "caller-maybe-tag-set", "on-value")]
    [InlineData("Switch", "caller-maybe-tag", "on-null")]
    [InlineData("Switch", "caller-maybe-tag-set", "on-value")]
    public async Task A_reusable_whose_root_branches_completes_with_Done_and_gives_its_unwritten_output_as_null(string root, string caller, string reached)
    {
        // #6300: neither an If nor a Switch completes with Done, the one outcome Elsa 3 gave this reusable's caller.
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("reusable-maybe-tag", caller))!.AsArray();
        var body = collection[0]!["root"]!;
        var condition = body["activities"]![0]!["condition"]!.DeepClone();
        var setTag = body["activities"]![1]!.DeepClone();
        collection[0]!["root"] = root == "If"
            ? Activity("if-root", "Elsa.If", ("condition", condition), ("then", setTag))
            : Activity("switch-root", "Elsa.Switch", ("cases", new JsonArray(new JsonObject
            {
                ["label"] = "tagged", ["condition"] = condition["expression"]!.DeepClone(), ["activity"] = setTag
            })));

        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await host.AnalyzeAsync(handle);
        var apply = await host.ApplyAsync(handle, planId, "branching-root", items.Select(item => Elsa3ImportHost.Required(item, "sourceVersionId")).ToArray());
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        AssertPublished(apply.Body);
        var run = await host.RunAsync(await host.PublishWorkflowAsync(WorkflowVersionId(items, collection[1]!["id"]!.GetValue<string>())));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal([reached], run.ExecutedNodeIds.Where(id => id is "on-null" or "on-value"));
    }

    [Theory]
    [InlineData("caller-maybe-tag", "on-null")]
    [InlineData("caller-maybe-tag-set", "on-value")]
    public async Task A_reusable_whose_root_If_names_an_outcome_on_each_branch_gives_its_caller_that_outcome(string caller, string reached)
    {
        // #6300: the caller follows the outcome each branch's Complete names. 'Unwritten' leaves the output as null.
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("reusable-maybe-tag", caller))!.AsArray();
        var body = collection[0]!["root"]!;
        collection[0]!["outcomes"] = new JsonArray("Written", "Unwritten");
        collection[0]!["root"] = Activity("if-root", "Elsa.If",
            ("condition", body["activities"]![0]!["condition"]!.DeepClone()),
            ("then", Activity("written", "Elsa.Sequence", ("activities", new JsonArray(body["activities"]![1]!.DeepClone(), Complete("Written"))))),
            ("else", Complete("Unwritten")));
        var connection = collection[1]!["root"]!["connections"]![0]!;
        connection["source"]!["port"] = reached == "on-null" ? "Unwritten" : "Written";

        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await host.AnalyzeAsync(handle);
        var apply = await host.ApplyAsync(handle, planId, "named-outcomes", items.Select(item => Elsa3ImportHost.Required(item, "sourceVersionId")).ToArray());
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        AssertPublished(apply.Body);
        var run = await host.RunAsync(await host.PublishWorkflowAsync(WorkflowVersionId(items, collection[1]!["id"]!.GetValue<string>())));

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal([reached], run.ExecutedNodeIds.Where(id => id is "on-null" or "on-value"));

        static JsonObject Complete(string outcome) => Activity($"complete-{outcome}", "Elsa.Complete",
            ("outcomes", new JsonObject { ["typeName"] = "Object", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = outcome } }));
    }

    [Fact]
    public async Task The_S15_workflow_as_activity_definitions_publish()
    {
        // US3 AS5, SC-002 (spec 1248 T010): the S-15 JTest sub (Set Output, a Complete that computes its outcome) and its
        // root, which starts on an HTTP endpoint and correlates.
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var (apply, items) = await host.ImportAsync("composition",
            "jtest-composition-workflow-as-activity-sub", "jtest-composition-workflow-as-activity-root");

        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var root = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "8ca47b6bc7bd1f0b");
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(root, "workflowVersionId"));
    }

    [Fact]
    public async Task The_S15_storage_drivers_definitions_publish()
    {
        // US3 AS5, SC-002: the S-15 JTest sub (Set Variable of its own variables, Set Output) and its root, which starts
        // on an HTTP endpoint. The sub is the adjusted copy of the JTest run set (JTest/adjusted): its two scripts change
        // a copy of the input, since the original is refused with ELS3-INPUT-CHANGES-VARIABLE. Both use the Workflow
        // Instance driver where the originals use Memory, which is refused with ELS3-MEMORY-STORAGE-UNSUPPORTED.
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var (apply, items) = await host.ImportAsync("storage-drivers",
            "jtest-storage-drivers-variables-sub-workflow", "jtest-storage-drivers-variables-root-workflow");

        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        AssertPublished(apply.Body);
        var root = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "cbe0a66965aa026c");
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(root, "workflowVersionId"));
    }

    [Fact]
    public Task A_reusable_using_Finish_is_refused_with_its_own_code() =>
        AssertRefusedAsync("reusable-finishes", Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported);

    [Fact]
    public Task A_reusable_setting_an_undeclared_output_is_refused() =>
        AssertRefusedAsync("reusable-sets-undeclared-output", Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput);

    // The receipt says why a reusable did not publish. Publishing its caller would only report the version missing.
    private static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject
        {
            ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject()
        };
        foreach (var (key, value) in properties)
            node[key] = value;
        return node;
    }

    private static void AssertPublished(JsonNode receipt) =>
        Assert.All(PublicationEntry.Of(receipt), entry =>
            Assert.True(entry.Status == ReusableActivityPublicationStatus.Published, $"Not published: {entry.Json.ToJsonString()}"));

    private static string WorkflowVersionId(IReadOnlyList<JsonNode> items, string sourceVersionId) =>
        Elsa3ImportHost.Required(items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId), "workflowVersionId");

    /// <summary>Applies the one reusable of <paramref name="fixtureName"/> in a fresh host; the refusal writes nothing.</summary>
    private static async Task AssertRefusedAsync(string fixtureName, string code)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionAsync(fixtureName);
        var (planId, items) = await host.AnalyzeAsync(handle);
        var before = await host.CountDesignRowsAsync();

        var apply = await host.ApplyAsync(handle, planId, fixtureName, Elsa3ImportHost.Required(Assert.Single(items), "sourceVersionId"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        Assert.Contains(code, apply.DiagnosticCodes);
        Assert.Equal(before, await host.CountDesignRowsAsync());
    }
}

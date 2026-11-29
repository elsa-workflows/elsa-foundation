using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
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
        var (apply, _) = await host.ImportAsync("enrich", "reusable-enrich", "caller-enrich");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var caller = await host.PublishWorkflowAsync("enrich-caller-v1");

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-checked", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-unchecked", run.ExecutedNodeIds);
        Assert.Equal("order-7", run.Workflow!.CorrelationId);
        Assert.Equal("Order 7", run.Workflow.SystemMetadata[Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.InstanceName]);
        var write = Assert.Single(run.Activities.Where(state => state.VariableWrites is { Count: > 0 }).SelectMany(state => state.VariableWrites!),
            record => record.VariableKey == "draft");
        Assert.Equal(VariableWriteSource.Intrinsic, write.Writer.Source);
    }

    [Fact]
    public async Task The_direct_start_wrapper_of_a_reusable_with_an_output_publishes_and_runs()
    {
        // The reusable's own identity becomes a direct-start wrapper: the graph node, then a Set Output that copies the
        // node's Result into the wrapper's output. The graph node must not author a capture of its own output: an output
        // capture needs a declared variable, and the Set Output reads the node's result directly.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items) = await host.ImportAsync("enrich-wrapper", "reusable-enrich");
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var reusable = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "enrich-v1");
        var wrapper = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(reusable, "workflowVersionId"));

        var run = await host.RunAsync(wrapper, new System.Text.Json.Nodes.JsonObject { ["Order"] = new System.Text.Json.Nodes.JsonObject { ["id"] = 7 } });

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        // The node's Result went into the wrapper's own variable, and the wrapper's Set Output ran after it.
        Assert.Contains(run.Activities.Where(state => state.VariableWrites is { Count: > 0 }).SelectMany(state => state.VariableWrites!),
            record => record.VariableKey.StartsWith("elsa3-wrapper-variable", StringComparison.Ordinal));
        Assert.Contains(run.ExecutedNodeIds, nodeId => nodeId.StartsWith("elsa3-wrapper-output", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_output_no_Set_Output_wrote_reads_as_null_in_the_caller()
    {
        // FR-010, Elsa 3 parity: maybe-tag sets its output Tag only when Flag is true. Called with false, the body's initial
        // Set Output of null stands, and the caller reads Tag as null instead of faulting on an absent output.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, _) = await host.ImportAsync("maybe-tag", "reusable-maybe-tag", "caller-maybe-tag");
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var caller = await host.PublishWorkflowAsync("maybe-tag-caller-v1");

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
        var (apply, _) = await host.ImportAsync("maybe-tag-set", "reusable-maybe-tag", "caller-maybe-tag-set");
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var caller = await host.PublishWorkflowAsync("maybe-tag-set-caller-v1");

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-value", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-null", run.ExecutedNodeIds);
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
        // on an HTTP endpoint.
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var (apply, items) = await host.ImportAsync("storage-drivers",
            "jtest-storage-drivers-variables-sub-workflow", "jtest-storage-drivers-variables-root-workflow");

        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var root = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "cbe0a66965aa026c");
        await host.PublishWorkflowAsync(Elsa3ImportHost.Required(root, "workflowVersionId"));
    }

    [Fact]
    public Task A_reusable_using_Finish_is_refused_with_its_own_code() =>
        AssertRefusedAsync("reusable-finishes", Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported);

    [Fact]
    public Task A_reusable_setting_an_undeclared_output_is_refused() =>
        AssertRefusedAsync("reusable-sets-undeclared-output", Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput);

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

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Models;
using Kernel.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using DispatchWorkflowActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1255 on the kernel host: a Dispatch Workflow whose target an expression gives when the step runs. The real
/// path: import or submit, publish, and a run on the kernel. The target is the <c>dispatch-target</c> fixture, which no
/// caller here names literally: each computes its definition id.
/// </summary>
public sealed class ComputedDispatchTargetRunTests(ITestOutputHelper output)
{
    private const string TargetDefinitionId = "dispatch-target";
    private const string TargetExpression = "'dispatch-' + 'target'";

    /// <summary>
    /// The Elsa 3 form (US4): the fixture's step with its literal target replaced by a script. The refusal it meets is
    /// the one every converted dispatch meets (#6723, <see cref="DispatchWorkflowCallTests"/>).
    /// </summary>
    [Theory(Skip = "#6723: publishing the imported caller returns 409 definition_unsupported, which names the cancellation input the conversion adds and not the target ('binding-unsupported: Node 'start-target', input 'CancelChildOnParentCancellation': This value does not run on this host: this host always cancels a waited child with its parent').")]
    [InlineData("dispatch-caller")]
    [InlineData("execute-caller")]
    public async Task An_imported_Elsa_3_step_with_a_computed_target_publishes_and_starts_the_workflow_its_script_names(string callerFixture)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (targetVersion, callerVersion) = await ImportComputedCallerAsync(host, callerFixture);

        var target = await host.PublishWorkflowAsync(targetVersion);
        var parent = await host.PublishWorkflowAsync(callerVersion);
        var run = await host.RunAsync(parent);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "after" && state.Status == ActivityExecutionStatus.Completed);
        await AssertOneFinishedChildAsync(host, target);
    }

    /// <summary>
    /// The converted document with one edit, the one the host's refusal of it asks for: Cancel child on parent
    /// cancellation turned back on. It shows whether the converted target expression itself runs on this host.
    /// </summary>
    [Theory]
    [InlineData("dispatch-caller")]
    [InlineData("execute-caller")]
    public async Task A_converted_computed_target_runs_once_Cancel_child_on_parent_cancellation_is_turned_back_on(string callerFixture)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (targetVersion, callerVersion) = await ImportComputedCallerAsync(host, callerFixture);
        var converted = await host.ReadAsync(services => services
            .GetRequiredService<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionVersionStore>().GetAsync(callerVersion));
        var document = JsonSerializer.SerializeToNode(converted.State, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var cancelChild = Assert.Single(Descendants(document), node =>
            (string?)node["referenceKey"] == nameof(DispatchWorkflowActivity.CancelChildOnParentCancellation));
        output.WriteLine($"converted: {cancelChild.ToJsonString()}");
        cancelChild["value"] = new JsonObject { ["expressionType"] = "Literal", ["value"] = true };
        var edited = await host.PostAsync("design/workflows/definitions/submit", new JsonObject { ["name"] = $"edited converted {callerFixture}", ["state"] = document });

        var target = await host.PublishWorkflowAsync(targetVersion);
        var parent = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(edited, "version", "id"));
        var run = await host.RunAsync(parent);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "after" && state.Status == ActivityExecutionStatus.Completed);
        await AssertOneFinishedChildAsync(host, target);
    }

    /// <summary>
    /// The Elsa 4 form (US1): the parent is published while no other workflow is, the target afterwards, and the run
    /// starts the workflow the expression gives, waited for or not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_Elsa_4_dispatch_with_a_computed_target_starts_the_workflow_its_expression_names(bool wait)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var parent = await host.PublishWorkflowAsync(await SubmitDispatchAsync(host, TargetExpression, wait));
        // US1 scenario 1 and US5 scenario 5: the published parent holds the target as an expression, marked as chosen
        // when the step runs, and lists no dependency.
        var executable = await host.ReadAsync(services => services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(parent.ArtifactId).AsTask());
        var step = executable!.NodesById["start-target"];
        Assert.Equal(RuntimeInputBindingSource.Expression, step.InputBindings[nameof(DispatchWorkflowActivity.WorkflowDefinitionId)].Source);
        Assert.True(step.Metadata.TryGetValue(DispatchWorkflowConstants.ComputedTargetMetadataKey, out var marked) &&
            marked == DispatchWorkflowConstants.ComputedTargetMetadataValue, string.Join(", ", step.Metadata.Keys));
        Assert.Empty(executable.Dependencies);
        var targetImport = await host.ImportSelectionAsync("import-computed-target", ["dispatch-target"]);
        Assert.True(targetImport.Apply.StatusCode == HttpStatusCode.Created, targetImport.Apply.Body.ToJsonString());
        var target = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(targetImport.Item("dispatch-target-v1"), "workflowVersionId"));

        var run = await host.RunAsync(parent);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "start-target" && state.Status == ActivityExecutionStatus.Completed);
        await AssertOneFinishedChildAsync(host, target);
    }

    /// <summary>US3 scenario 1: a misspelt id faults the step with the documented code and reason, and nothing starts.</summary>
    [Fact(Skip = "#6761: the kernel host faults the step and starts nothing, and the run's fault reads 'dispatch.unpublished' where 'dispatch.target-not-eligible' with reason 'not-published' and the id is expected.")]
    public async Task A_computed_target_that_names_no_published_workflow_faults_the_step_with_the_documented_code()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var parent = await host.PublishWorkflowAsync(await SubmitDispatchAsync(host, "'acme-handle-' + 'retrun'", wait: true));

        var run = await host.RunAsync(parent);
        var fault = await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId);
        output.WriteLine($"{run.Describe()}; fault: {fault}");

        Assert.True(run.Workflow.Status == WorkflowExecutionStatus.Faulted, run.Describe());
        Assert.Equal(ActivityExecutionStatus.Faulted, Assert.Single(run.Activities, activity => activity.AuthoredActivityId == "start-target").Status);
        var runs = await host.Shell.ServiceProvider.GetRequiredService<KernelRuns>().ListAsync(definition: null).ToListAsync();
        Assert.Equal(run.Workflow.WorkflowExecutionId, Assert.Single(runs).View.Header.Ref.Id);
        Assert.NotNull(fault);
        Assert.Contains("dispatch.target-not-eligible", fault, StringComparison.Ordinal);
        Assert.Contains("not-published", fault, StringComparison.Ordinal);
        Assert.Contains("acme-handle-retrun", fault, StringComparison.Ordinal);
    }

    /// <summary>
    /// Imports the <c>dispatch-target</c> fixture and <paramref name="callerFixture"/> with its step's literal target
    /// replaced by a script that gives the same id; returns the workflow version ids of the target and the caller.
    /// </summary>
    private static async Task<(string Target, string Caller)> ImportComputedCallerAsync(Elsa3ImportHost host, string callerFixture)
    {
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("dispatch-target", callerFixture))!.AsArray();
        var caller = collection.Single(definition => Elsa3ImportHost.Required(definition, "definitionId") == callerFixture)!;
        var step = caller["root"]!["activities"]!.AsArray().Single(activity => Elsa3ImportHost.Required(activity, "id") == "start-target")!;
        step["workflowDefinitionId"]!["expression"] = new JsonObject { ["type"] = "JavaScript", ["value"] = $"return {TargetExpression};" };
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await host.AnalyzeAsync(handle);
        var all = items.Select(item => Elsa3ImportHost.Required(item, "sourceVersionId")).ToArray();
        await host.SelectAsync(handle, planId, all);
        var apply = await host.ApplyAsync(handle, planId, $"import-computed-{callerFixture}", all);
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        // FR-019: the conversion says the target is chosen when the step runs.
        Assert.Contains(Elsa3ActivityDiagnosticCodes.DispatchTargetComputed, apply.Body.ToJsonString(), StringComparison.Ordinal);
        string VersionOf(string sourceVersionId) => Elsa3ImportHost.Required(
            items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId), "workflowVersionId");
        return (VersionOf("dispatch-target-v1"), VersionOf($"{callerFixture}-v1"));
    }

    private static IEnumerable<JsonObject> Descendants(JsonNode? node) => node switch
    {
        JsonObject value => value.Select(property => property.Value).SelectMany(Descendants).Prepend(value),
        JsonArray values => values.SelectMany(Descendants),
        _ => []
    };

    /// <summary>An Elsa 4 workflow of one Dispatch Workflow <c>start-target</c> whose target is <paramref name="targetExpression"/>; returns its version id.</summary>
    private static async Task<string> SubmitDispatchAsync(Elsa3ImportHost host, string targetExpression, bool wait)
    {
        var typeKey = typeof(DispatchWorkflowActivity).FullName!;
        var catalog = await host.GetJsonAsync($"design/activities/definitions?search={Uri.EscapeDataString(typeKey)}");
        var activity = Assert.Single(catalog["items"]!.AsArray(), item => (string?)item?["definition"]?["activityTypeKey"] == typeKey);
        var expression = new ExpressionDefinition("JavaScript", targetExpression, new TypeReference("String"),
            new Dictionary<string, ExpressionParameterBinding>(), JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
        var submitted = await host.PostAsync("design/workflows/definitions/submit", new JsonObject
        {
            ["name"] = "Dispatch Workflow with a computed target",
            ["state"] = new JsonObject
            {
                ["variables"] = new JsonArray(),
                ["inputs"] = new JsonArray(),
                ["outputs"] = new JsonArray(),
                ["rootActivity"] = new JsonObject
                {
                    ["nodeId"] = "start-target",
                    ["activityVersionId"] = Elsa3ImportHost.Required(activity, "definition", "headVersionId"),
                    ["outputs"] = new JsonArray(),
                    ["inputs"] = new JsonArray(
                        new JsonObject
                        {
                            ["referenceKey"] = nameof(DispatchWorkflowActivity.WorkflowDefinitionId),
                            ["value"] = new JsonObject
                            {
                                ["expressionType"] = "JavaScript",
                                ["value"] = JsonSerializer.SerializeToNode(expression, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                            }
                        },
                        new JsonObject
                        {
                            ["referenceKey"] = nameof(DispatchWorkflowActivity.WaitForCompletion),
                            ["value"] = new JsonObject { ["expressionType"] = "Literal", ["value"] = wait }
                        })
                }
            }
        });
        return Elsa3ImportHost.Required(submitted, "version", "id");
    }

    /// <summary>Exactly one run of the target's definition exists, on the published target, and it finishes. A dispatch that does not wait may still be running when its parent settles.</summary>
    private static async Task AssertOneFinishedChildAsync(Elsa3ImportHost host, PublishedWorkflow target)
    {
        var runs = host.Shell.ServiceProvider.GetRequiredService<KernelRuns>();
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var children = await runs.ListAsync(TargetDefinitionId).ToListAsync();
            var described = string.Join(", ", children.Select(child => $"{child.Run.Workflow}={child.View.Header.Status}"));
            Assert.True(children.Count <= 1, $"More than one run of '{TargetDefinitionId}': {described}.");
            if (children is [var child] && child.View.Header.Status == ActorStatus.Finished)
            {
                Assert.Equal(target.ArtifactId, child.Run.Workflow);
                return;
            }
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(60), $"No finished run of '{TargetDefinitionId}': [{described}].");
            await Task.Delay(100);
        }
    }
}

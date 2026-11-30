using System.Text.Json;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Models;
using Xunit;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// A workflow marked "usable as an activity" imports as an activity only (2026-11-29, Joey: no wrappers), so Elsa 4 has no
/// workflow for a Dispatch Workflow, Execute Workflow or Bulk Dispatch Workflows to start. The analyzer refuses such a
/// dispatch with guidance instead of letting it fail at run time; running an activity directly is #6325.
/// </summary>
public sealed class ReusableDispatchTargetRefusalTests
{
    private readonly ReusableActivityCollectionAnalyzer analyzer = new();

    [Theory]
    [InlineData("Elsa.DispatchWorkflow")]
    [InlineData("Elsa.ExecuteWorkflow")]
    [InlineData("Elsa.BulkDispatchWorkflows")]
    public async Task A_dispatch_of_a_workflow_usable_as_an_activity_is_refused_with_guidance(string type)
    {
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", type, Literal("acme.enrich")));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        var diagnostic = Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity, diagnostic.Code);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Target 'Workflow acme.enrich' is usable as an activity; in Elsa 4 it is an activity, not a workflow", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Use it as an activity step in this workflow instead of starting it with Dispatch Workflow, Execute Workflow or Bulk Dispatch Workflows, or clear 'usable as an activity' on it in Elsa 3.", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("#6325", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Equal("acme.enrich", diagnostic.Metadata["targetDefinitionId"]);
        Assert.Equal("start-enrich", diagnostic.Metadata["nodeId"]);
        Assert.False(plan.CanApply);
        // The reusable itself still imports.
        Assert.Empty(plan.Items.Single(item => item.SourceVersionId == "acme.enrich-v1").Diagnostics);
    }

    [Fact]
    public async Task A_target_whose_newest_version_is_a_regular_workflow_is_not_refused()
    {
        var older = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var newer = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v2", 2, false, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", "Elsa.DispatchWorkflow", Literal("acme.enrich")));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(older, newer, caller));

        Assert.DoesNotContain(plan.Diagnostics, diagnostic => diagnostic.Code == ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity);
    }

    [Fact]
    public async Task A_target_whose_newest_version_is_usable_as_an_activity_is_refused_over_an_older_regular_version()
    {
        // Elsa 3 started the newest version; Elsa 4 would only have the older version's workflow, another body.
        var older = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, false, ReusableActivityImportFixtures.Leaf("body"));
        var newer = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v2", 2, true, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", "Elsa.DispatchWorkflow", Literal("acme.enrich")));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(older, newer, caller));

        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Code == ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity);
    }

    [Fact]
    public async Task A_dispatch_in_a_flowchart_is_refused_at_its_activities_path()
    {
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var root = ReusableActivityImportFixtures.Leaf("root", "Elsa.Flowchart");
        root.Activities = [ReusableActivityImportFixtures.Leaf("first"), Dispatch("start-enrich", "Elsa.ExecuteWorkflow", Literal("acme.enrich"))];
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, root);

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        var diagnostic = Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity, diagnostic.Code);
        Assert.Equal("/root/activities/1", diagnostic.Path);
    }

    [Fact]
    public async Task A_dispatch_in_a_slot_child_is_refused()
    {
        // Elsa 3 keeps a ForEach body (and an If branch) as a member of the activity, not in its activities list.
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var loop = ReusableActivityImportFixtures.Leaf("loop", "Elsa.ForEach");
        loop.AdditionalProperties = new Dictionary<string, JsonElement>
        {
            ["body"] = JsonSerializer.SerializeToElement(new
            {
                id = "activity-nested", nodeId = "nested-dispatch", type = "Elsa.DispatchWorkflow", version = 1,
                workflowDefinitionId = new { typeName = "String", expression = new { type = "Literal", value = "acme.enrich" } }
            })
        };
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, loop);

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        var diagnostic = Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity, diagnostic.Code);
        Assert.Equal("nested-dispatch", diagnostic.Metadata["nodeId"]);
        Assert.Equal("/root/body", diagnostic.Path);
    }

    [Fact]
    public async Task A_dispatch_of_a_regular_workflow_is_not_refused()
    {
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, false, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", "Elsa.DispatchWorkflow", Literal("acme.enrich")));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        Assert.All(plan.Items, item => Assert.Empty(item.Diagnostics));
    }

    [Theory]
    [InlineData("JavaScript")]
    [InlineData(null)]
    public async Task A_target_named_by_an_expression_is_left_to_the_conversion(string? syntax)
    {
        // Only a typed Literal is a literal, as the converter reads it.
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var expression = syntax is null
            ? JsonSerializer.SerializeToElement(new { typeName = "String", expression = new { value = "acme.enrich" } })
            : JsonSerializer.SerializeToElement(new { typeName = "String", expression = new { type = syntax, value = "acme.enrich" } });
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", "Elsa.DispatchWorkflow", expression));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        Assert.DoesNotContain(plan.Diagnostics, diagnostic => diagnostic.Code == ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity);
    }

    [Fact]
    public async Task A_reusable_used_as_an_activity_step_is_not_refused()
    {
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false,
            ReusableActivityImportFixtures.Reference("call", targetVersionId: "acme.enrich-v1", targetDefinitionId: "acme.enrich"));

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(target, caller));

        Assert.All(plan.Items, item => Assert.Empty(item.Diagnostics));
        Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Rewrites);
    }

    private static JsonElement Literal(string value) =>
        JsonSerializer.SerializeToElement(new { typeName = "String", expression = new { type = "Literal", value } });

    private static Elsa3Activity Dispatch(string nodeId, string type, JsonElement workflowDefinitionId) => new()
    {
        Id = $"activity-{nodeId}",
        NodeId = nodeId,
        Name = nodeId,
        Type = type,
        Version = 1,
        AdditionalProperties = new Dictionary<string, JsonElement> { ["workflowDefinitionId"] = workflowDefinitionId }
    };
}

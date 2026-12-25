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

    // The node pins version 3; the export holds versions 4 and 5. The finding names the pinned version and the ones held.
    [Fact]
    public async Task A_use_of_a_reusable_version_the_export_does_not_hold_names_the_pinned_version_and_the_versions_held()
    {
        var held4 = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v4", 4, true, ReusableActivityImportFixtures.Leaf("body"));
        var held5 = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v5", 5, true, ReusableActivityImportFixtures.Leaf("body"));
        held4.IsPublished = true;
        held5.IsPublished = false;
        var use = ReusableActivityImportFixtures.Leaf("enrich");
        use.Type = "acme.enrich";
        use.Version = 3;
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, use);

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(held4, held5, caller));

        var diagnostic = Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.MissingReference, diagnostic.Code);
        Assert.Equal(
            "Node 'enrich' uses reusable workflow 'acme.enrich' as an activity, pinned to version 3. " +
            "The export holds versions 4 (published), 5 (not published) of that definition, and not the pinned one. " +
            "Elsa 3 runs the pinned version when it has it, and the export does not show whether it has, so the conversion needs exactly that version and does not pick another one.",
            diagnostic.Message);
        Assert.Contains("(1) Export the pinned version as well: export definition 'acme.enrich' from Elsa 3 with all of its versions (or version 3 of it)", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("(2) Move this workflow to a version the export holds: in Elsa 3 open this workflow, update the activity to version 5 of 'acme.enrich'", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("version 5 is not published in Elsa 3, so publish it first", diagnostic.Guidance, StringComparison.Ordinal);
    }

    // The export holds the pinned version, which is not usable as an activity: exporting it again would change nothing.
    [Fact]
    public async Task A_use_of_a_held_version_that_is_not_usable_as_an_activity_says_so()
    {
        var held3 = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v3", 3, false, ReusableActivityImportFixtures.Leaf("body"));
        var held5 = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v5", 5, true, ReusableActivityImportFixtures.Leaf("body"));
        var use = ReusableActivityImportFixtures.Leaf("enrich");
        use.Type = "acme.enrich";
        use.Version = 3;
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, use);

        var plan = await analyzer.AnalyzeAsync(ReusableActivityImportFixtures.Collection(held3, held5, caller));

        var diagnostic = Assert.Single(plan.Items.Single(item => item.SourceVersionId == "acme.orders-v1").Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.MissingReference, diagnostic.Code);
        Assert.Equal(
            "Node 'enrich' uses reusable workflow 'acme.enrich' as an activity, pinned to version 3. The export holds that version, and it is not usable as an activity. " +
            "Elsa 3 has no activity of that version then, and runs the latest version it has that is usable as an activity.",
            diagnostic.Message);
        Assert.DoesNotContain("Export the pinned version as well", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("update the activity to the latest published version of 'acme.enrich' that is usable as an activity, and publish it. That is the version Elsa 3 already runs here", diagnostic.Guidance, StringComparison.Ordinal);
    }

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
        // The target is named by its name and its definition id, so the author need not resolve the id.
        Assert.Equal(
            $"'start-enrich' ({type}) starts workflow 'Workflow acme.enrich' (definition id 'acme.enrich'), which is usable as an activity. " +
            "Elsa 3 could start such a workflow as well as use it as an activity. In Elsa 4 it converts to an activity only, unless the import is asked to create a workflow for it too.",
            diagnostic.Message);
        Assert.StartsWith("Choose one and run the migration again. (1) Keep both uses, as Elsa 3 had them: ask the import to also create a workflow for 'Workflow acme.enrich'. " +
            "Give its definition id 'acme.enrich' as '--also-as-workflow acme.enrich' to the migration tool", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("(2) Keep 'Workflow acme.enrich' an activity only", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("(3) Make 'Workflow acme.enrich' a regular workflow: in Elsa 3, clear 'Usable as activity' in its settings (in its JSON: 'options.usableAsActivity' set to false) and publish it.", diagnostic.Guidance, StringComparison.Ordinal);
        // Clearing the flag changes the rules the target converts under: the guidance warns about it.
        Assert.Contains("is then converted under the rules for a workflow, not those for a reusable one, so the next run can report new findings on it", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check: ", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Equal("acme.enrich", diagnostic.Metadata["targetDefinitionId"]);
        Assert.Equal("start-enrich", diagnostic.Metadata["nodeId"]);
        Assert.False(plan.CanApply);
        // The reusable itself still imports.
        Assert.Empty(plan.Items.Single(item => item.SourceVersionId == "acme.enrich-v1").Diagnostics);
    }

    [Theory]
    [InlineData("Elsa.DispatchWorkflow")]
    [InlineData("Elsa.ExecuteWorkflow")]
    [InlineData("Elsa.BulkDispatchWorkflows")]
    public async Task A_target_that_also_imports_as_a_workflow_is_not_refused(string type)
    {
        var target = ReusableActivityImportFixtures.Workflow("acme.enrich", "acme.enrich-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var other = ReusableActivityImportFixtures.Workflow("acme.other", "acme.other-v1", 1, true, ReusableActivityImportFixtures.Leaf("body"));
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, Dispatch("start-enrich", type, Literal("acme.enrich")));

        var without = await analyzer.AnalyzeAsync(new ReusableActivityImportCollection("c", [target, other, caller]));
        var plan = await analyzer.AnalyzeAsync(new ReusableActivityImportCollection("c", [target, other, caller], ["acme.enrich"]));

        Assert.True(plan.CanApply);
        var enrich = plan.Items.Single(item => item.SourceDefinitionId == "acme.enrich");
        Assert.Equal("acme.enrich", enrich.WorkflowDefinitionId);
        Assert.NotNull(enrich.WorkflowVersionId);
        Assert.NotNull(enrich.ActivityDefinitionVersionId);
        Assert.Null(plan.Items.Single(item => item.SourceDefinitionId == "acme.other").WorkflowDefinitionId);
        // An apply names the plan it was shown, so asking for another workflow is another plan.
        Assert.NotEqual(without.PlanId, plan.PlanId);
    }

    [Theory]
    [InlineData("acme.unknown")]
    // A regular workflow imports as a workflow already.
    [InlineData("acme.orders")]
    public async Task Asking_for_a_workflow_of_a_definition_without_a_reusable_version_is_refused(string definitionId)
    {
        var caller = ReusableActivityImportFixtures.Workflow("acme.orders", "acme.orders-v1", 1, false, ReusableActivityImportFixtures.Leaf("body"));

        var plan = await analyzer.AnalyzeAsync(new ReusableActivityImportCollection("c", [caller], [definitionId]));

        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(ReusableActivityImportDiagnosticCodes.AlsoAsWorkflowUnknown, diagnostic.Code);
        Assert.Contains($"'{definitionId}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(plan.CanApply);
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

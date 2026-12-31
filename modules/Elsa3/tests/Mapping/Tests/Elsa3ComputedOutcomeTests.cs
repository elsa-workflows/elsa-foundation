using Elsa.Activities.Design.Core.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1248: an Elsa 3 Complete whose outcome is JavaScript carries the script over to the graph Complete's computed
/// outcome. The activity declares exactly the workflow's declared outcomes plus Done, and the graph provider accepts it.
/// </summary>
public sealed class Elsa3ComputedOutcomeTests
{
    private const string CompleteKey = Elsa3TerminalPlacementRewrite.CompleteActivityTypeKey;

    [Fact]
    public async Task A_javascript_outcome_becomes_the_graph_complete_computed_outcome()
    {
        var catalog = RealActivityCatalog.Create();
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "return getOutcome();", "Object")))];
        var definition = Reusable(root, "succeed", "fail");
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "Outcome", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(catalog, definition, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        // #6290: Elsa 3 left the caller's path unconnected on a value that names no declared outcome.
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Severity != Elsa3MigrationDiagnosticSeverity.Info);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.ComputedOutcomeUndeclared, warning.Code);
        Assert.EndsWith(".outcomes", warning.Path, StringComparison.Ordinal);
        Assert.Contains("'succeed', 'fail', 'Done'", warning.Message, StringComparison.Ordinal);
        var complete = Node(result.Value!.State, "complete");
        Assert.Equal(catalog.VersionIdOf(CompleteKey), complete.ActivityVersionId);
        Assert.Null(complete.Intrinsic);
        var computed = Input(complete, "computedOutcome");
        Assert.Equal("JavaScript", computed.Value.ExpressionType);
        Assert.Contains("Outcome", Source(computed), StringComparison.Ordinal);
        Assert.DoesNotContain(complete.Inputs, input => input.ReferenceKey is "outcome" or "outcomes");
        Assert.Equal([("done", "Done"), ("fail", "fail"), ("succeed", "succeed")],
            result.Value.BoundaryOutcomes.Select(outcome => (outcome.ReferenceKey, outcome.Name)));
        Assert.Empty(Errors(await GraphProviderProof.ValidateAsync(catalog, result.Value)));
        GraphProviderProof.AssertCompiled(await GraphProviderProof.CompileAsync(catalog, result.Value));
    }

    /// <summary>
    /// FR-009 / SC-004: a computed Complete reaches every declared outcome, so none is dropped as unreached, even one no
    /// literal Complete names, and no outcome is added beside the declared ones.
    /// </summary>
    [Fact]
    public async Task The_activity_declares_exactly_the_declared_outcomes_and_done()
    {
        var catalog = RealActivityCatalog.Create();
        var definition = Reusable(
            Sequence("root",
                Activity("literal", "Elsa.Complete", ("outcomes", Literal("approve"))),
                Sequence("inner", Activity("computed", "Elsa.Complete", ("outcomes", Expression("JavaScript", "'refer'", "Object"))))),
            "approve", "reject", "refer");

        var result = await ConversionServices.ConvertAsync(catalog, definition, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code is Elsa3ActivityDiagnosticCodes.OutcomeUnreached or Elsa3ActivityDiagnosticCodes.OutcomeUndeclared);
        Assert.Equal(["approve", "done", "refer", "reject"], result.Value!.BoundaryOutcomes.Select(outcome => outcome.ReferenceKey));
        Assert.Empty(Errors(await GraphProviderProof.ValidateAsync(catalog, result.Value)));
        GraphProviderProof.AssertCompiled(await GraphProviderProof.CompileAsync(catalog, result.Value));
    }

    [Fact]
    public async Task A_declared_outcome_spelled_done_still_collides()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "'done'", "Object")))];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Reusable(root, "done"), isReusable: true);

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.UnsupportedMode, error.Code);
        Assert.Contains("'done'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_script_the_javascript_conversion_refuses_is_refused_here_too()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "pick()", "Object")))];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Reusable(root, "a"), isReusable: true);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError && diagnostic.Code == "ELS3-JS-HOST-FUNCTION-MISSING");
    }

    [Fact]
    public async Task A_liquid_outcome_stays_refused()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("Liquid", "{{ Outcome }}", "Object")))];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Reusable(root, "a"), isReusable: true);

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.UnsupportedMode, error.Code);
        Assert.Contains("not JavaScript", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_workflow_carries_the_script_to_finish()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "return getApiResponse();", "Object")))];
        var definition = ConversionServices.Definition(root);
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "ApiResponse", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var finish = Node(result.Value!.State, "complete");
        Assert.NotNull(finish.Intrinsic);
        Assert.Equal("JavaScript", Input(finish, "outcome").Value.ExpressionType);
    }

    [Fact]
    public async Task A_plain_workflow_complete_outside_the_root_flowchart_finishes_with_the_computed_outcome_too()
    {
        // Elsa 3 Complete ends the whole plain workflow from any depth, as 'finish' does.
        var complete = Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "'a'", "Object")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", Sequence("inner", complete))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var finish = Node(result.Value!.State, "complete");
        Assert.NotNull(finish.Intrinsic);
        Assert.Equal("JavaScript", Input(finish, "outcome").Value.ExpressionType);
    }

    private static Elsa3WorkflowDefinition Reusable(Elsa3Activity root, params string[] outcomes)
    {
        var definition = ConversionServices.Definition(root);
        definition.Options = new Elsa3WorkflowOptions { UsableAsActivity = true };
        definition.Outcomes = outcomes.ToList();
        return definition;
    }

    private static IEnumerable<ActivityDiagnostic> Errors(IEnumerable<ActivityDiagnostic> diagnostics) =>
        diagnostics.Where(diagnostic => diagnostic.Severity == ActivityDiagnosticSeverity.Error);
}

using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Jint;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1248: a Complete whose outcome is JavaScript becomes one MatchFirst Switch whose value evaluates the script once
/// and names a case; each case is a literal Complete (reusable) or <c>finish</c> (plain workflow).
/// </summary>
public sealed class Elsa3ComputedOutcomeTests
{
    private const string SwitchKey = "Elsa.Activities.Switch.Activities.Switch";

    [Fact]
    public async Task A_reusable_complete_with_a_javascript_outcome_becomes_a_switch_over_literal_completes()
    {
        var catalog = RealActivityCatalog.Create();
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "return getOutcome();", "Object")))];
        var definition = Reusable(root, "succeed", "fail");
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "Outcome", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(catalog, definition, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Warning);
        var @switch = Node(result.Value!.State, "complete");
        Assert.Equal(catalog.VersionIdOf(SwitchKey), @switch.ActivityVersionId);
        Assert.Null(@switch.Intrinsic);
        var cases = @switch.Structure!.Payload.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(
            ["Done", "fail", "succeed", "[\"Done\",\"fail\"]", "[\"Done\",\"succeed\"]", "[\"fail\",\"succeed\"]", "[\"Done\",\"fail\",\"succeed\"]"],
            cases.Select(item => item.GetProperty("match").GetString()));
        var completes = cases.Select(item => item.GetProperty("activity").GetProperty("nodeId").GetString()!).ToArray();
        Assert.Equal("done", Text(Input(Node(result.Value.State, completes[0]), "outcome")));
        Assert.Equal("fail", Text(Input(Node(result.Value.State, completes[1]), "outcome")));
        Assert.Equal("[\"fail\",\"succeed\"]", Text(Input(Node(result.Value.State, completes[5]), "outcomes")));
        Assert.Equal(["done", "fail", "succeed"], result.Value.BoundaryOutcomes.Select(outcome => outcome.ReferenceKey));
        Assert.Contains("outcomeCases", Source(Input(@switch, "Value")), StringComparison.Ordinal);
        Assert.Empty(Errors(await GraphProviderProof.ValidateAsync(catalog, result.Value)));
        GraphProviderProof.AssertCompiled(await GraphProviderProof.CompileAsync(catalog, result.Value));
    }

    [Fact]
    public async Task A_complete_deep_in_a_reusable_body_is_lowered_where_it_is()
    {
        var catalog = RealActivityCatalog.Create();
        var definition = Reusable(
            Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("x"))),
                Sequence("inner", Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "'a'", "Object"))))),
            "a");

        var result = await ConversionServices.ConvertAsync(catalog, definition, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(catalog.VersionIdOf(SwitchKey), Node(result.Value!.State, "complete").ActivityVersionId);
        Assert.Equal(["a", "done"], result.Value.BoundaryOutcomes.Select(outcome => outcome.ReferenceKey));
        GraphProviderProof.AssertCompiled(await GraphProviderProof.CompileAsync(catalog, result.Value));
    }

    [Fact]
    public async Task Above_the_cap_only_single_outcomes_are_cases_and_the_conversion_warns()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "getOutcome()", "Object")))];
        var definition = Reusable(root, "a", "b", "c", "d");
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "Outcome", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, isReusable: true);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.UnsupportedMode);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("will fault", warning.Message, StringComparison.Ordinal);
        Assert.Equal(["Done", "a", "b", "c", "d"],
            Node(result.Value!.State, "complete").Structure!.Payload.GetProperty("cases").EnumerateArray().Select(item => item.GetProperty("match").GetString()));
    }

    [Fact]
    public async Task A_plain_workflow_lowers_to_finish_cases_with_one_outcome_each()
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "return 'a';", "Object")))];
        var definition = ConversionServices.Definition(root);
        definition.Outcomes = ["a", "b"];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var cases = Node(result.Value!.State, "complete").Structure!.Payload.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(["Done", "a", "b"], cases.Select(item => item.GetProperty("match").GetString()));
        var finish = Node(result.Value.State, cases[1].GetProperty("activity").GetProperty("nodeId").GetString()!);
        Assert.NotNull(finish.Intrinsic);
        Assert.Equal("a", Text(Input(finish, "outcome")));
    }

    [Fact]
    public async Task A_plain_workflow_complete_outside_the_root_flowchart_stays_refused()
    {
        var complete = Activity("complete", "Elsa.Complete", ("outcomes", Expression("JavaScript", "'a'", "Object")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", complete)));

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.UnsupportedMode, error.Code);
        Assert.Contains("'finish'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Liquid", "{{ Outcome }}", "not JavaScript")]
    [InlineData("JavaScript", "if (x) { 'a'; }", "neither a return nor an expression")]
    public async Task An_outcome_that_cannot_be_lowered_stays_refused(string language, string source, string reason)
    {
        var root = Activity("root", "Elsa.Flowchart");
        root.Activities = [Activity("complete", "Elsa.Complete", ("outcomes", Expression(language, source, "Object")))];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Reusable(root, "a"), isReusable: true);

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.UnsupportedMode, error.Code);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("return 'a';", "a")]
    [InlineData("'a'", "a")]
    [InlineData("var x = 'b'; x", "b")]
    [InlineData("null", "Done")]
    [InlineData("undefined", "Done")]
    [InlineData("return;", "Done")]
    [InlineData("", "Done")]
    [InlineData("'Done'", "Done")]
    [InlineData("['a']", "a")]
    [InlineData("['b', 'a', 'b']", "[\"a\",\"b\"]")]
    [InlineData("return ['Done', 'b'];", "[\"Done\",\"b\"]")]
    [InlineData("['a', 'b', 'Done'] // trailing comment", "[\"Done\",\"a\",\"b\"]")]
    public void The_value_script_names_the_case_for_each_accepted_value(string script, string expected)
    {
        Assert.Equal(expected, Evaluate(script, ["a", "b"], reusable: true));
    }

    [Theory]
    [InlineData("'c'", "'c', not an outcome of this workflow")]
    [InlineData("'A'", "names 'A'")]
    [InlineData("' a'", "names ' a'")]
    [InlineData("''", "names ''")]
    [InlineData("[]", "names no outcome")]
    [InlineData("['a', 'c']", "names 'c'")]
    [InlineData("['a', 1]", "not all outcome names")]
    [InlineData("42", "neither an outcome name nor a list")]
    [InlineData("true", "neither an outcome name nor a list")]
    [InlineData("({ outcome: 'a' })", "neither an outcome name nor a list")]
    public void The_value_script_throws_for_any_other_value(string script, string reason)
    {
        var exception = Assert.ThrowsAny<Exception>(() => Evaluate(script, ["a", "b"], reusable: true));

        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        Assert.Contains("Complete 'complete' got ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("It may complete with 'Done', 'a', 'b'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_faults_where_lists_are_not_lowered()
    {
        Assert.Equal("a", Evaluate("'a'", ["a"], reusable: false));
        var plain = Assert.ThrowsAny<Exception>(() => Evaluate("['a', 'Done']", ["a"], reusable: false));
        Assert.Contains("a workflow that is not reusable finishes with one outcome", plain.Message, StringComparison.Ordinal);

        var capped = Assert.ThrowsAny<Exception>(() => Evaluate("['a', 'b']", ["a", "b", "c", "d"], reusable: true));
        Assert.Contains("more than 4 outcomes with Done", capped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cases_are_every_subset_up_to_the_cap()
    {
        Assert.Equal(15, Elsa3ComputedOutcomeLowering.Cases(["Done", "a", "b", "c"], lowersLists: true).Count);
        Assert.Equal(5, Elsa3ComputedOutcomeLowering.Cases(["Done", "a", "b", "c", "d"], lowersLists: false).Count);
    }

    /// <summary>The value script the conversion sets, before the expression conversion, evaluated as Elsa 3 JavaScript.</summary>
    private static string Evaluate(string script, string[] declared, bool reusable)
    {
        var source = Elsa3ComputedOutcomeLowering.Lower(script, "complete", declared, reusable).ValueScript!;
        return new Engine(options => options.Strict()).Evaluate(source).AsString();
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

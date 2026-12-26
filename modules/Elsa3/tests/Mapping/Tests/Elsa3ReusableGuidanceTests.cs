using System.Text.Json;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// What a migration engineer reads when a reusable workflow is converted (spec 246 guidance review, spec 1244). In Elsa 3 a
/// reusable workflow runs inside the workflow that uses it, so Correlate, Set Name and Finish act on that caller. Elsa 4
/// keeps that for Correlate and Set Name, so they convert with Set Variable and Set Output; Finish is refused with advice
/// that keeps its behaviour visible in each caller.
/// </summary>
public sealed class Elsa3ReusableGuidanceTests
{
    [Theory]
    [InlineData("Elsa.SetVariable", Elsa3IntrinsicContracts.Set)]
    [InlineData("Elsa.SetOutput", Elsa3IntrinsicContracts.SetOutput)]
    [InlineData("Elsa.Correlate", Elsa3IntrinsicContracts.SetCorrelationId)]
    [InlineData("Elsa.SetName", Elsa3IntrinsicContracts.SetInstanceName)]
    public async Task An_intrinsic_in_a_reusable_body_converts(string type, string intrinsic)
    {
        var result = await ConvertReusableAsync(Intrinsic(type));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(intrinsic, Node(result.Value!.State, "n").ActivityVersionId);
    }

    [Fact]
    public async Task Set_variable_targets_the_reusables_own_variable()
    {
        // FR-001: the converter addresses the reusable's own variables as scope `workflow`.
        var result = await ConvertReusableAsync(Intrinsic("Elsa.SetVariable"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var variable = Node(result.Value!.State, "n").Intrinsic!.Variable!;
        Assert.Equal("variable-total", variable.ReferenceKey);
        Assert.True(variable.IsWorkflowScope);
    }

    [Fact]
    public async Task Set_output_names_the_declared_output_exactly_with_no_synthesized_variable()
    {
        // FR-010, Q3: Elsa 3 matched 'TOTAL' to the declared 'total'; the graph compiler compares exactly.
        var result = await ConvertReusableAsync(Activity("n", "Elsa.SetOutput", ("outputName", Literal("TOTAL")), ("outputValue", Literal("1"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var name = Input(Node(result.Value!.State, "n"), "name").Value.Value;
        Assert.Equal("total", name is JsonElement element ? element.GetString() : name?.ToString());
        Assert.DoesNotContain(result.Value.State.Variables, variable => variable.ReferenceKey.StartsWith("output.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Set_output_of_an_undeclared_output_is_refused()
    {
        var result = await ConvertReusableAsync(Activity("n", "Elsa.SetOutput", ("outputName", Literal("Other")), ("outputValue", Literal("1"))));

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput, error.Code);
        // What Elsa 3 did with it, the change that keeps the behaviour, and when the other one is safe.
        Assert.Contains("otherwise the output 'Other' of the workflow that was running", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("(1) In Elsa 3, declare an output named 'Other' on this reusable workflow.", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("add a Set Output 'Other' from that variable after the activity", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("(2) Remove the Set Output. That is safe only when nothing reads the output 'Other'", error.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Finish_is_refused_with_why_and_how_to_restructure()
    {
        // FR-013.
        var result = await ConvertReusableAsync(Intrinsic("Elsa.Finish"));

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported, error.Code);
        Assert.Equal("n", error.Metadata["ActivityNodeId"]);
        Assert.Contains("ends the whole workflow that uses it", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("never completes or returns its outputs", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("through the outcomes the activity completes with", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("replace the Finish with a Complete that names a new outcome", error.Guidance, StringComparison.Ordinal);
        // A Complete works from any depth, so the shape the guidance steers to keeps the behaviour in a nested container.
        Assert.Contains("a Complete ends the reusable activity from any depth (inside a For Each body or a branch too)", error.Guidance, StringComparison.Ordinal);
        // No outcomes until now: 'Done' is declared with the new one, or the callers lose their 'Done' port.
        Assert.Contains("When the workflow declared no outcomes until now, declare 'Done' as well", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("connect the new outcome to a Finish", error.Guidance, StringComparison.Ordinal);
        // A caller that is reusable itself passes the outcome on, up to the first workflow that is not.
        Assert.Contains("When such a caller is itself usable as an activity, a Finish there is refused for the same reason", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("until a workflow that is not usable as an activity, which gets the Finish", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("is not equivalent", error.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("headers")]
    [InlineData("queryStringData")]
    public async Task A_captured_http_endpoint_projection_converts(string property)
    {
        // US3 AS3: the synthesized Set after the endpoint writes the reusable's own variable (scope `workflow`).
        var endpoint = Activity("n", "Elsa.HttpEndpoint", ("path", Literal("/orders")), (property, Captured("variable-total")));

        var result = await ConvertReusableAsync(endpoint);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var set = Assert.Single(Elsa3ImportedActivityNodes.Walk(result.Value!.State.RootActivity!), node => node.Intrinsic?.Kind == Elsa.Workflows.Design.Core.Models.AuthoredWorkflowIntrinsicKind.Set);
        Assert.Equal("variable-total", set.Intrinsic!.Variable!.ReferenceKey);
        Assert.True(set.Intrinsic.Variable.IsWorkflowScope);
    }

    [Fact]
    public async Task A_captured_output_converts_to_a_capture_into_the_reusables_own_variable()
    {
        // A graph body captures into its own variables.
        var result = await ConvertReusableAsync(Activity("n", "Elsa.SendHttpRequest", ("url", Literal("https://example.org")), ("parsedContent", Captured("variable-total", "String"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var output = Assert.Single(Node(result.Value!.State, "n").Outputs);
        Assert.Equal("Variable", output.Value.ExpressionType);
        var reference = output.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(output.Value.Value);
        Assert.Equal("variable-total", reference.GetProperty("referenceKey").GetString());
        Assert.Equal("workflow", reference.GetProperty("declaringScopeId").GetString());
    }

    [Fact]
    public async Task A_bound_variable_converts_to_a_read_of_the_reusables_own_variable()
    {
        var result = await ConvertReusableAsync(Activity("n", "Elsa.WriteLine", ("text", VariableRead("variable-total", "String"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("Variable", Input(Node(result.Value!.State, "n"), "text").Value.ExpressionType);
    }

    [Fact]
    public async Task An_outcome_named_done_is_told_to_update_its_callers_too()
    {
        var complete = Activity("n", "Elsa.Complete", ("outcomes", JsonSerializer.SerializeToElement(new { typeName = "Object", expression = new { type = "Literal", value = "done" } })));

        var result = await ConvertReusableAsync(complete);

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Contains("change every workflow that has a connection from 'done' on this activity to the new name", error.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calling_a_regular_workflow_as_an_activity_says_how_its_outputs_are_read_in_Elsa_3()
    {
        var reference = ReusableActivityImportFixtures.Reference("call", targetVersionId: "regular-v1");
        var caller = ReusableActivityImportFixtures.Workflow("caller", "caller-v1", 1, false, reference);
        var regular = ReusableActivityImportFixtures.Workflow("regular", "regular-v1", 1, false, ReusableActivityImportFixtures.Leaf("root"));

        var plan = await new ReusableActivityCollectionAnalyzer().AnalyzeAsync(ReusableActivityImportFixtures.Collection(caller, regular));

        var diagnostic = Assert.Single(plan.Diagnostics, diagnostic => diagnostic.Metadata.TryGetValue("nodeId", out var nodeId) && nodeId == "call");
        // The change is in the Elsa 3 source: an Execute Workflow Result capture and a read of its Output convert
        // (Elsa3ExecuteWorkflowResultTests), so nothing is left to edit after the import.
        Assert.Contains("use Execute Workflow, capture its Result into a variable of type Object, and read the output from that variable's Output member", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("after import", diagnostic.Guidance!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("after import", Elsa3ReusableGuidance.ImportAsRegularWorkflow, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("a script reads 'getAcmeCheck().Output.AcmeTotal'", Elsa3ReusableGuidance.ImportAsRegularWorkflow, StringComparison.Ordinal);
    }

    private static Elsa3Activity Intrinsic(string type) => type switch
    {
        "Elsa.SetVariable" => Activity("n", type, ("variable", JsonSerializer.SerializeToElement(new { id = "variable-total", name = "total", typeName = "String" })), ("value", Literal("1"))),
        "Elsa.SetOutput" => Activity("n", type, ("outputName", Literal("total")), ("outputValue", Literal("1"))),
        "Elsa.Correlate" => Activity("n", type, ("correlationId", Literal("order-1"))),
        "Elsa.SetName" => Activity("n", type, ("value", Literal("order 1"))),
        _ => Activity("n", type)
    };

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertReusableAsync(Elsa3Activity node)
    {
        var definition = ConversionServices.Definition(Sequence("root", node),
            variables: [new Elsa3Variable { Id = "variable-total", Name = "total", TypeName = "String", Value = "0" }],
            outputs: [new Elsa3WorkflowArgumentDefinition { Name = "total", Type = "String" }]);
        definition.Options = new Elsa3WorkflowOptions { UsableAsActivity = true };
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, isReusable: true);
    }
}

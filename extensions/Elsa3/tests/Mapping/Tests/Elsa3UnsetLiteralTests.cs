using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6320: an input whose literal has no value holds nothing, as Elsa 3 read it, so it converts as a literal holding
/// null does (spec 267). The memory reference Elsa 3's editor left on it is the input's own slot, not a read of a
/// variable or of another activity's result, and is dropped with it. A reference to anything else keeps its check.
/// </summary>
public sealed class Elsa3UnsetLiteralTests
{
    private static readonly JsonElement LiteralNull = Typed("""{ "type": "Literal", "value": null }""");

    [Theory]
    // The slot Elsa 3 named after the activity's id, numbered or by member name; then no reference at all.
    [InlineData("""{ "id": "subject:input-2" }""")]
    [InlineData("""{ "id": "subject:input-policy" }""")]
    [InlineData("null")]
    [InlineData(null)]
    public async Task A_literal_with_no_value_converts_as_a_literal_holding_null(string? reference)
    {
        var unset = await ConvertAsync(Typed("""{ "type": "Literal" }""", reference));
        var holdsNull = await ConvertAsync(LiteralNull);

        Assert.True(unset.Succeeded, Describe(unset.Diagnostics));
        Assert.DoesNotContain(unset.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
        Assert.Equal(holdsNull.Diagnostics.Select(diagnostic => diagnostic.Code), unset.Diagnostics.Select(diagnostic => diagnostic.Code));
        var policy = Input(Subject(unset), "Policy");
        Assert.Null(policy.Value.Value);
        Assert.Equal("Literal", policy.Value.ExpressionType);
        Assert.Equal(
            JsonSerializer.Serialize(Subject(holdsNull).Inputs, Elsa.Serialization.Core.JsonBaseline.Options),
            JsonSerializer.Serialize(Subject(unset).Inputs, Elsa.Serialization.Core.JsonBaseline.Options));
    }

    [Fact]
    public async Task The_slot_is_recognised_by_the_node_id_too()
    {
        var subject = Endpoint(Typed("""{ "type": "Literal" }""", """{ "id": "Workflow1:root:subject:input-2" }"""));
        subject.NodeId = "Workflow1:root:subject";

        var result = await ConvertAsync(subject);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
    }

    [Theory]
    // Another activity's slot, a name no variable or result has, and a slot-like id that is not this input's.
    [InlineData("other:input-2")]
    [InlineData("missing")]
    [InlineData("subject:output-1")]
    public async Task A_reference_that_points_elsewhere_keeps_its_check(string id)
    {
        var result = await ConvertAsync(Typed("""{ "type": "Literal" }""", $$"""{ "id": "{{id}}" }"""));

        Assert.False(result.Succeeded);
        var dangling = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
        Assert.Equal(id, dangling.Metadata["MemoryReferenceId"]);
    }

    [Fact]
    public async Task A_reference_with_no_expression_keeps_its_check()
    {
        var result = await ConvertAsync(JsonSerializer.SerializeToElement(new { typeName = "String", memoryReference = new { id = "subject:input-2" } }));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
    }

    [Fact]
    public async Task An_input_with_a_value_keeps_it_beside_its_own_slot()
    {
        var result = await ConvertAsync(Typed("""{ "type": "Literal", "value": "acme-policy" }""", """{ "id": "subject:input-2" }"""));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("acme-policy", Text(Input(Subject(result), "Policy")));
    }

    private static JsonElement Typed(string expression, string? reference = null) =>
        JsonDocument.Parse(reference is null
            ? $$"""{ "typeName": "String", "expression": {{expression}} }"""
            : $$"""{ "typeName": "String", "expression": {{expression}}, "memoryReference": {{reference}} }""").RootElement.Clone();

    private static Elsa3Activity Endpoint(JsonElement policy)
    {
        var endpoint = Activity("subject", "Elsa.HttpEndpoint", ("path", Literal("/acme")), ("policy", policy));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return endpoint;
    }

    private static ActivityNode Subject(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result) =>
        Node(result.Value!.State, "subject");

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(JsonElement policy) => ConvertAsync(Endpoint(policy));

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity subject) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", subject)));
}

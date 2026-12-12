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
    // The slot Elsa 3 named after the activity's id, numbered or by member name.
    [InlineData("""{ "id": "subject:input-2" }""")]
    [InlineData("""{ "id": "subject:input-policy" }""")]
    // A reference that names nothing, then no reference at all.
    [InlineData("""{ "id": "" }""")]
    [InlineData("""{ "id": null }""")]
    [InlineData("""{ "id": 5 }""")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"subject\"")]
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

    [Theory]
    // A member Elsa 3 could not run with null, and a member whose null is Elsa 4's default.
    [InlineData("Elsa.ForEach", "items", "Object")]
    [InlineData("Elsa.If", "condition", "Boolean")]
    public async Task Each_member_follows_its_own_null_rule(string type, string member, string typeName)
    {
        JsonElement Value(bool holdsNull)
        {
            var value = new System.Text.Json.Nodes.JsonObject { ["typeName"] = typeName };
            var expression = new System.Text.Json.Nodes.JsonObject { ["type"] = "Literal" };
            if (holdsNull)
                expression["value"] = null;
            else
                value["memoryReference"] = new System.Text.Json.Nodes.JsonObject { ["id"] = "subject:input-1" };
            value["expression"] = expression;
            return JsonSerializer.SerializeToElement(value);
        }

        var unset = await ConvertAsync(Activity("subject", type, (member, Value(holdsNull: false))));
        var holdsNull = await ConvertAsync(Activity("subject", type, (member, Value(holdsNull: true))));

        Assert.DoesNotContain(unset.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
        Assert.Equal(holdsNull.Succeeded, unset.Succeeded);
        Assert.Equal(holdsNull.Diagnostics.Select(diagnostic => diagnostic.Code), unset.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(type == "Elsa.ForEach", unset.Diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullUnconvertible));
    }

    /// <summary>
    /// Elsa 3's <c>InputJsonConverter</c> checked only that a wrapper had a <c>typeName</c>, so one that is JSON null or a
    /// number still made the literal Elsa 3 read: without a value it converts as the same literal holding null does.
    /// </summary>
    [Theory]
    [InlineData("Elsa.ForEach", "items", "null")]
    [InlineData("Elsa.ForEach", "items", "1")]
    [InlineData("Elsa.If", "condition", "null")]
    public async Task A_typeName_that_is_not_text_keeps_the_literal(string type, string member, string typeName)
    {
        JsonElement Value(string expression) =>
            JsonDocument.Parse($$"""{ "typeName": {{typeName}}, "expression": {{expression}} }""").RootElement.Clone();

        var unset = await ConvertAsync(Activity("subject", type, (member, Value("""{ "type": "Literal" }"""))));
        var holdsNull = await ConvertAsync(Activity("subject", type, (member, Value("""{ "type": "Literal", "value": null }"""))));

        Assert.Equal(holdsNull.Succeeded, unset.Succeeded);
        Assert.Equal(holdsNull.Diagnostics.Select(diagnostic => diagnostic.Code), unset.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(type == "Elsa.ForEach", unset.Diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.NullUnconvertible));
    }

    /// <summary>
    /// On an activity other than ForEach too: Elsa 3.6.3 ran a Set Variable whose value had a <c>typeName</c> of JSON null
    /// or a number and no value, and set the variable to null. It converts as the same literal holding null does.
    /// </summary>
    [Theory]
    [InlineData("null")]
    [InlineData("1")]
    public async Task A_typeName_that_is_not_text_sets_a_variable_as_a_literal_holding_null(string typeName)
    {
        Elsa3Activity Set(string expression) => Activity("subject", "Elsa.SetVariable",
            ("variable", JsonSerializer.SerializeToElement(new { id = "id-Total", name = "Total", typeName = "Object" })),
            ("value", JsonDocument.Parse($$"""{ "typeName": {{typeName}}, "expression": {{expression}} }""").RootElement.Clone()));
        Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> Convert(Elsa3Activity subject) =>
            ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", subject),
                variables: [new Elsa3Variable { Id = "id-Total", Name = "Total", TypeName = "Object" }]));

        var unset = await Convert(Set("""{ "type": "Literal" }"""));
        var holdsNull = await Convert(Set("""{ "type": "Literal", "value": null }"""));

        Assert.True(unset.Succeeded, Describe(unset.Diagnostics));
        Assert.True(holdsNull.Succeeded, Describe(holdsNull.Diagnostics));
        Assert.Equal(holdsNull.Diagnostics.Select(diagnostic => diagnostic.Code), unset.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(
            JsonSerializer.Serialize(Subject(holdsNull).Inputs, Elsa.Serialization.Core.JsonBaseline.Options),
            JsonSerializer.Serialize(Subject(unset).Inputs, Elsa.Serialization.Core.JsonBaseline.Options));
    }

    [Theory]
    // Embedded in a known activity's property, and under an activity the conversion does not know (the scan goes on).
    [InlineData("Elsa.If")]
    [InlineData("Acme.Unknown")]
    public async Task An_embedded_activity_is_reached(string parent)
    {
        var owner = Activity("owner", parent, ("condition", Literal("true", "Boolean")));
        owner.AdditionalProperties["then"] = Port(Endpoint(Typed("""{ "type": "Literal" }""", """{ "id": "subject:input-2" }""")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", owner)));

        Assert.Equal(parent == "Elsa.If", result.Succeeded);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
    }

    [Fact]
    public async Task A_literal_holding_null_beside_its_own_slot_is_not_a_dangling_reference()
    {
        var withSlot = await ConvertAsync(Typed("""{ "type": "Literal", "value": null }""", """{ "id": "subject:input-2" }"""));
        var holdsNull = await ConvertAsync(LiteralNull);

        Assert.True(withSlot.Succeeded, Describe(withSlot.Diagnostics));
        Assert.Equal(
            JsonSerializer.Serialize(Subject(holdsNull).Inputs, Elsa.Serialization.Core.JsonBaseline.Options),
            JsonSerializer.Serialize(Subject(withSlot).Inputs, Elsa.Serialization.Core.JsonBaseline.Options));
    }

    [Fact]
    public async Task Without_a_declared_type_it_converts_as_it_does_with_no_reference()
    {
        JsonElement Typeless(string rest) => JsonDocument.Parse($$"""{ "expression": { "type": "Literal" }{{rest}} }""").RootElement.Clone();

        var unset = await ConvertAsync(Activity("subject", "Elsa.WriteHttpResponse", ("content", Typeless(""", "memoryReference": { "id": "subject:input-1" }"""))));
        var bare = await ConvertAsync(Activity("subject", "Elsa.WriteHttpResponse", ("content", Typeless(""))));
        var absent = await ConvertAsync(Activity("subject", "Elsa.WriteHttpResponse"));

        Assert.True(unset.Succeeded, Describe(unset.Diagnostics));
        Assert.DoesNotContain(unset.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
        var expected = JsonSerializer.Serialize(Subject(absent).Inputs, Elsa.Serialization.Core.JsonBaseline.Options);
        Assert.Equal(expected, JsonSerializer.Serialize(Subject(bare).Inputs, Elsa.Serialization.Core.JsonBaseline.Options));
        Assert.Equal(expected, JsonSerializer.Serialize(Subject(unset).Inputs, Elsa.Serialization.Core.JsonBaseline.Options));
    }

    [Theory]
    // Elsa 3 named the slot after the activity's id; a newer export's node id is the path of ids down to it.
    [InlineData("subject:input-2")]
    [InlineData("Workflow1:root:subject:input-2")]
    public async Task The_slot_is_recognised_by_the_id_and_by_the_node_id(string slot)
    {
        var subject = Endpoint(Typed("""{ "type": "Literal" }""", $$"""{ "id": "{{slot}}" }"""));
        subject.NodeId = "Workflow1:root:subject";

        var result = await ConvertAsync(subject);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
        Assert.Null(Input(Node(result.Value!.State, "Workflow1:root:subject"), "Policy").Value.Value);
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

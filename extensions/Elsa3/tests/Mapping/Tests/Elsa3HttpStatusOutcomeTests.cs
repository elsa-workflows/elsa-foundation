using System.Text.Json;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6306: an Elsa 3.6 <c>FlowSendHttpRequest</c> completes with the matched status code (or <c>Unmatched status code</c>)
/// next to <c>Done</c>. Elsa 4's <c>SendHttpRequest</c> derives one outcome per <c>ExpectedStatusCodes</c> item, so each
/// status connection keeps its port, whichever shape the Elsa 3 export stores the list in. The list is stored as Elsa 3
/// evaluated it: distinct Int32 numbers.
/// </summary>
public sealed class Elsa3HttpStatusOutcomeTests
{
    public static TheoryData<string, string> StatusListShapes() => new()
    {
        // Elsa 3 Studio's multi-text editor: an Object value with quoted items, read by Elsa 3's IntegerJsonConverter.
        { "object-int-array-quoted", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": "[\"200\",\"404\"]" } }""" },
        { "object-list-quoted", """{ "typeName": "List<Int32>", "expression": { "type": "Object", "value": "[\"200\",\"404\"]" } }""" },
        { "object-clr-list-numbers", """{ "typeName": "System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib]]", "expression": { "type": "Object", "value": "[200,404]" } }""" },
        { "object-duplicate-and-padded", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": "[\"200\",\" 404 \",200]" } }""" },
        { "literal-int-array", """{ "typeName": "Int32[]", "expression": { "type": "Literal", "value": "[200,404]" } }""" },
        { "literal-list", """{ "typeName": "List<Int32>", "expression": { "type": "Literal", "value": "[200,404]" } }""" },
        // The obsolete Json expression type: Elsa 3.6.3 evaluates it with the same Object handler.
        { "json-raw-array", """{ "typeName": "Int32[]", "expression": { "type": "Json", "value": ["200","404"] } }""" },
        { "object-raw-array", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": ["200",404] } }""" },
        // No typed wrapper: Elsa 3 converts the raw text with its default converter.
        { "bare-array", """[200,404]""" },
        { "json-quoted", """{ "typeName": "Int32[]", "expression": { "type": "Json", "value": "[\"200\",\"404\"]" } }""" },
    };

    [Theory]
    [MemberData(nameof(StatusListShapes))]
    public async Task Status_connections_keep_their_codes_for_each_stored_list_shape(string shape, string list)
    {
        var result = await ConvertAsync(list, ("200", "ok"), ("404", "missing"), ("Unmatched status code", "other"));

        Assert.True(result.Succeeded, $"{shape}: {Describe(result.Diagnostics)}");
        Assert.Equal(["call:200->ok", "call:404->missing", "call:Unmatched status code->other"], Connections(result.Value!.State.RootActivity!));
        var codes = Input(Node(result.Value.State, "call"), "ExpectedStatusCodes");
        Assert.Equal("[200,404]", Text(codes));
    }

    [Fact]
    public async Task Done_beside_several_codes_fans_out_to_every_response_outcome()
    {
        var result = await ConvertAsync(Object("[\"200\",\"201\"]"), ("200", "ok"), ("201", "created"), ("Done", "after"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var connections = Connections(result.Value!.State.RootActivity!);
        Assert.Contains("call:200->ok", connections);
        Assert.Contains("call:201->created", connections);
        Assert.Contains("call:200->after", connections);
        Assert.Contains("call:201->after", connections);
        Assert.Contains("call:Unmatched status code->after", connections);
    }

    [Fact]
    public async Task An_absent_status_list_keeps_Elsa_3s_default_200_connection()
    {
        var result = await ConvertAsync(null, ("200", "ok"), ("Unmatched status code", "other"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["call:200->ok", "call:Unmatched status code->other"], Connections(result.Value!.State.RootActivity!));
    }

    [Fact]
    public async Task A_connection_on_a_code_the_list_does_not_name_is_refused_as_one_Elsa_3_never_fired()
    {
        var result = await ConvertAsync(Object("[\"200\"]"), ("200", "ok"), ("500", "broken"));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.Contains("on '500'", error.Message);
        Assert.Contains("does not name '500', so Elsa 3 never fired this connection either", error.Message);
        Assert.Contains("Add '500' to 'ExpectedStatusCodes'", error.Guidance);
        Assert.DoesNotContain("literally", error.Guidance);
    }

    public static TheoryData<string, string> UnreadableLists() => new()
    {
        // Elsa 3's literal converter has no IntegerJsonConverter: quoted items fault the activity.
        { "literal-quoted", """{ "typeName": "Int32[]", "expression": { "type": "Literal", "value": "[\"200\"]" } }""" },
        { "object-not-a-number", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": "[\"OK\"]" } }""" },
        { "object-empty", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": "[]" } }""" },
        { "object-not-a-list", """{ "typeName": "Int32[]", "expression": { "type": "Object", "value": "200" } }""" },
        // Elsa 3's descriptor registry matches expression types case-sensitively: "object" deserializes to no list.
        // No typeName: Elsa 3's input converter yields no input and runs the default [200].
        { "json-without-type-name", """{ "expression": { "type": "Json", "value": ["404"] } }""" },
        { "object-lowercase-type", """{ "typeName": "Int32[]", "expression": { "type": "object", "value": "[200]" } }""" },
        { "literal-lowercase-type", """{ "typeName": "Int32[]", "expression": { "type": "literal", "value": "[200,404]" } }""" },
    };

    [Theory]
    [MemberData(nameof(UnreadableLists))]
    public async Task A_list_Elsa_3_could_not_read_or_cleared_is_refused_at_the_member(string shape, string list)
    {
        var result = await ConvertAsync(list, ("200", "ok"));

        Assert.False(result.Succeeded, shape);
        Assert.Contains(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract && d.Path == "$.root.activities[0].expectedStatusCodes");
        var edge = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.DoesNotContain("literally", edge.Guidance);
    }

    [Theory]
    [InlineData("""{ "typeName": "Int32[]", "expression": { "type": "literal", "value": "[200,404]" } }""")]
    [InlineData("""{ "typeName": "Int32[]", "expression": { "type": "literal", "value": "" } }""")]
    [InlineData("""{ "typeName": "Int32[]", "expression": { "type": "literal", "value": null } }""")]
    [InlineData("""{ "typeName": "Int32[]", "expression": { "type": "object", "value": "[404]" } }""")]
    public async Task A_lowercase_expression_type_is_refused_as_one_Elsa_3_ran_with_its_default(string list)
    {
        var result = await ConvertAsync(list, ("404", "missing"));

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("expression type '", error.Message);
        Assert.Contains("ran the default [200]", error.Message);
    }

    [Fact]
    public async Task A_connection_on_a_name_no_status_list_can_hold_is_not_told_to_add_it()
    {
        var result = await ConvertAsync(Object("[\"200\"]"), ("200", "ok"), ("OK", "named"));

        var error = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.Contains("on 'OK'", error.Message);
        Assert.DoesNotContain("Add 'OK'", error.Guidance);
    }

    [Fact]
    public async Task A_script_outcome_missing_from_possible_outcomes_keeps_the_generic_refusal()
    {
        // Elsa 3 RunJavaScript completes with whatever setOutcome names; PossibleOutcomes only feeds the designer, so the
        // connection may well have fired and must not be called dead.
        var chart = Flowchart("root",
            Activity("script", "Elsa.RunJavaScript",
                ("script", Literal("setOutcome('Rejected');")),
                ("possibleOutcomes", Expression("Object", "[\"Approved\"]", "String[]"))),
            Write("rejected"));
        chart.Connections = [Connect("script", "Rejected", "rejected")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("never fired", StringComparison.Ordinal));
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(string? list, params (string Port, string Target)[] connections)
    {
        var properties = new List<(string, JsonElement)> { ("url", Literal("https://acme.example/orders")) };
        if (list is not null)
            properties.Add(("expectedStatusCodes", JsonDocument.Parse(list).RootElement.Clone()));
        var chart = Flowchart("root",
            [Activity("call", "Elsa.FlowSendHttpRequest", properties.ToArray()), .. connections.Select(connection => connection.Target).Distinct().Select(Write)]);
        chart.Connections = connections.Select(connection => Connect("call", connection.Port, connection.Target)).ToList();
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));
    }

    private static string Object(string items) =>
        JsonSerializer.Serialize(new { typeName = "Int32[]", expression = new { type = "Object", value = items } });
}

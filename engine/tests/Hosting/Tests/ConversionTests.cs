using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #6694: an engine host applies the conversion plans publication pins (spec 1228), where an input is read and where a
/// capture is written. The value cases are those of the designer's <c>ValueConversionPlanTests</c>, which ran on the
/// removed execution core (#6801): the same values in, the same JSON text out.
/// </summary>
public sealed class ConversionTests
{
    // ---- the values each conversion gives ------------------------------------------------------------------------------

    [Theory]
    [InlineData("10.50", "10.5")]
    [InlineData("3", "3")]
    [InlineData("1e21", "1E+21")]
    [InlineData("-0.1", "-0.1")]
    public void A_number_becomes_its_round_trip_text(string number, string text)
    {
        var converted = Native.Conversions.Apply(new(Native.ConversionKind.NumberToText), JsonNode.Parse(number));

        Assert.Equal(text, converted!.GetValue<string>());
    }

    [Theory]
    [InlineData("\"10.5\"")]
    [InlineData("true")]
    [InlineData("{}")]
    public void A_value_that_is_no_number_does_not_become_text(string json)
    {
        var refused = Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.NumberToText), JsonNode.Parse(json)));

        Assert.Equal("numeric text formatting requires a finite Double", refused.Message);
    }

    [Fact]
    public void A_collection_keeps_each_element()
    {
        const string json = """[{"é<+>":"René<+>","nested":[1.0,9007199254740993,null,{"x":"a/b"}]},"é<+>",1e0,0.10,null]""";

        var converted = Native.Conversions.Apply(new(Native.ConversionKind.Collection), JsonNode.Parse(json));

        Assert.Equal(json, Native.Conversions.Text(converted));
    }

    [Fact]
    public void A_numeric_collection_keeps_each_number_and_refuses_another_element()
    {
        var numeric = new Native.Conversion(Native.ConversionKind.Collection) { NumericElements = true };

        Assert.Equal("[1,2,3]", Native.Conversions.Text(Native.Conversions.Apply(numeric, JsonNode.Parse("[1,2,3]"))));
        Assert.Equal("recursive numeric widening requires every collection element to be a JSON number",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(numeric, JsonNode.Parse("[1,\"2\"]"))).Message);
        Assert.Equal("recursive collection conversion requires a JSON array source value",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(numeric, JsonNode.Parse("{}"))).Message);
    }

    [Theory]
    [InlineData("{\"Id\":9007199254740993,\"amount\":1234567890.123456789012345}")]
    [InlineData("[12345678901234567890,1.0,true,null]")]
    [InlineData("\"{text stays text}\"")]
    [InlineData("true")]
    public void A_dynamic_value_keeps_its_kinds_casing_and_exact_numbers(string json)
    {
        var converted = Native.Conversions.Apply(new(Native.ConversionKind.Canonical), JsonNode.Parse(json));

        Assert.Equal(json, Native.Conversions.Text(converted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dynamic_value_has_its_members_in_ordinal_order_at_every_depth(bool formattedContent)
    {
        const string json = """{ "\u00e9<+>" : {"raw":"a\/b","list":[{"null":null,"name":"Ren\u00e9<+>","n":1.0},9007199254740993]}, "z":null }""";
        const string expected = """{"z":null,"é<+>":{"list":[{"n":1.0,"name":"René<+>","null":null},9007199254740993],"raw":"a/b"}}""";

        var converted = formattedContent
            ? Native.Conversions.Apply(new(Native.ConversionKind.Json) { Formatted = true }, JsonValue.Create(json))
            : Native.Conversions.Apply(new(Native.ConversionKind.Canonical), JsonNode.Parse(json));

        Assert.Equal(expected, Native.Conversions.Text(converted));
    }

    [Fact]
    public void Text_into_a_dynamic_value_stays_text()
    {
        var converted = Native.Conversions.Apply(new(Native.ConversionKind.Canonical), JsonValue.Create("{\"name\":\"Ada\"}"));

        Assert.Equal(JsonValueKind.String, converted!.GetValueKind());
        Assert.Equal("{\"name\":\"Ada\"}", converted.GetValue<string>());
    }

    [Fact]
    public void Formatted_json_content_is_read_as_json()
    {
        var json = new Native.Conversion(Native.ConversionKind.Json) { Formatted = true };

        Assert.Equal("{\"customer\":{\"name\":\"Ada\"},\"z\":1}", Native.Conversions.Text(Native.Conversions.Apply(json, JsonValue.Create("{\"z\":1,\"customer\":{\"name\":\"Ada\"}}"))));
        Assert.Equal("[{\"id\":2},{\"id\":3}]", Native.Conversions.Text(Native.Conversions.Apply(json, JsonValue.Create("[{\"id\":2},{\"id\":3}]"))));
        Assert.StartsWith("malformed JSON content: ", Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json, JsonValue.Create("{not-json"))).Message, StringComparison.Ordinal);
        Assert.StartsWith("malformed JSON content: ", Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json, JsonValue.Create(""))).Message, StringComparison.Ordinal);
        Assert.Equal("a JSON array is not a JSON object",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json with { Shape = Native.JsonShape.Object }, JsonValue.Create("[1,2]"))).Message);
    }

    [Fact]
    public void Json_content_that_names_one_member_twice_is_refused()
    {
        // The designer's run time kept both members. A value on this host holds one member of a name and throws where a
        // second is read, so the conversion refuses the content and the node faults, as for any content that does not convert.
        var json = new Native.Conversion(Native.ConversionKind.Json) { Formatted = true };

        Assert.Equal("an object names member 'b' twice, which a value on this host does not hold",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json, JsonValue.Create("{\"nested\":{\"b\":1,\"b\":2},\"a\":1}"))).Message);
        Assert.Equal("malformed JSON content: text that is not valid Unicode",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json, JsonValue.Create("{\"a\":\"\\ud800\"}"))).Message);
        Assert.Equal("malformed JSON content: text that is not valid Unicode",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(json with { Shape = Native.JsonShape.Scalar, Scalar = "String" }, JsonValue.Create("\"\\ud800\""))).Message);
    }

    [Theory]
    [InlineData(nameof(Native.ConversionKind.Canonical))]
    [InlineData(nameof(Native.ConversionKind.Json))]
    [InlineData(nameof(Native.ConversionKind.JsonText))]
    [InlineData(nameof(Native.ConversionKind.Collection))]
    public void A_value_that_names_one_member_twice_converts_to_text_only(string kindName)
    {
        var kind = Enum.Parse<Native.ConversionKind>(kindName);
        // A value parsed from text, such as a run input, can carry such an object. Its text keeps both members; a
        // conversion whose result is a JSON value refuses it, since that value would throw where it is next read.
        const string json = "[{\"order\":{\"a\":1,\"a\":2}}]";

        if (kind == Native.ConversionKind.JsonText)
            Assert.Equal(json, Native.Conversions.Apply(new(kind), JsonNode.Parse(json))!.GetValue<string>());
        else
            Assert.Equal("an object names member 'a' twice, which a value on this host does not hold",
                Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(kind), JsonNode.Parse(json))).Message);
    }

    [Theory]
    [InlineData("12", null)]
    [InlineData("9007199254740993", null)]
    [InlineData("12.50", null)]
    [InlineData("\"abc\"", "numeric widening requires a JSON number source value")]
    [InlineData("true", "numeric widening requires a JSON number source value")]
    [InlineData("[1]", "numeric widening requires a JSON number source value")]
    public void A_widened_number_stays_the_number_it_is_and_another_value_does_not_convert(string json, string? refusal)
    {
        var widening = new Native.Conversion(Native.ConversionKind.Number);

        if (refusal is null)
            Assert.Equal(json, Native.Conversions.Text(Native.Conversions.Apply(widening, JsonNode.Parse(json))));
        else
            Assert.Equal(refusal, Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(widening, JsonNode.Parse(json))).Message);
    }

    [Fact]
    public void A_value_is_read_to_the_depth_its_plan_pins_and_not_to_a_writers()
    {
        static string Nested(int depth) => new string('[', depth) + new string(']', depth);
        var within = JsonNode.Parse(Nested(100), documentOptions: new() { MaxDepth = 128 });
        var beyond = JsonNode.Parse(Nested(1_100), documentOptions: new() { MaxDepth = 2_000 });

        Assert.Equal(Nested(100), Native.Conversions.Apply(new(Native.ConversionKind.JsonText) { MaxDepth = 128 }, within)!.GetValue<string>());
        Assert.Equal(Nested(100), Native.Conversions.Text(Native.Conversions.Apply(new(Native.ConversionKind.Canonical) { MaxDepth = 128 }, within)));
        Assert.Equal("maximum conversion depth '64' was exceeded",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.Canonical), within)).Message);
        Assert.Equal("typed JSON conversion failed at '$': a JSON array is not a Double",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.Json) { Shape = Native.JsonShape.Scalar, Scalar = "Double", MaxDepth = 128 }, within)).Message);
        Assert.Equal("the value is nested deeper than the 1000 levels this host writes, or holds text that is not valid Unicode",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.JsonText) { MaxDepth = 2_000 }, beyond)).Message);
        Assert.Equal("the value holds a number (NaN or an infinity) or text (not valid Unicode) that JSON does not write",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.Canonical), new JsonArray(JsonValue.Create(double.NaN)))).Message);
        // A lone surrogate in a string value is written as the replacement character, and converts.
        Assert.Equal("[\"\uFFFD\"]", Native.Conversions.Text(Native.Conversions.Apply(new(Native.ConversionKind.Canonical), new JsonArray(JsonValue.Create("\ud800")))));
    }

    [Fact]
    public void Json_content_over_a_pinned_limit_is_refused()
    {
        var formatted = new Native.Conversion(Native.ConversionKind.Json) { Formatted = true };

        Assert.Equal("maximum payload size '4' bytes was exceeded",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(formatted with { MaxDepth = 8, MaxItems = 10, MaxBytes = 4 }, JsonValue.Create("{\"name\":\"Ada\"}"))).Message);
        Assert.StartsWith("malformed JSON content: ",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(formatted with { MaxDepth = 1, MaxItems = 10, MaxBytes = 1_024 }, JsonValue.Create("{\"nested\":{\"name\":\"Ada\"}}"))).Message, StringComparison.Ordinal);
        Assert.Equal("maximum JSON node count '2' was exceeded",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(formatted with { MaxDepth = 8, MaxItems = 2, MaxBytes = 1_024 }, JsonValue.Create("{\"a\":1,\"b\":2}"))).Message);
    }

    [Theory]
    [InlineData("Boolean", "true", null)]
    [InlineData("Boolean", "\"true\"", "typed JSON conversion failed at '$': a JSON string is not a Boolean")]
    [InlineData("Boolean", "1", "typed JSON conversion failed at '$': a JSON number of that value is not a Boolean")]
    [InlineData("String", "\"12\"", null)]
    [InlineData("String", "12", "typed JSON conversion failed at '$': a JSON number of that value is not a String")]
    [InlineData("Int32", "12", null)]
    [InlineData("Int32", "\"12\"", "typed JSON conversion failed at '$': a JSON string is not a Int32")]
    [InlineData("Int32", "12.5", "typed JSON conversion failed at '$': a JSON number of that value is not a Int32")]
    [InlineData("Int32", "2147483648", "typed JSON conversion failed at '$': a JSON number of that value is not a Int32")]
    [InlineData("Int64", "2147483648", null)]
    [InlineData("Double", "12.5", null)]
    [InlineData("Decimal", "1234567890.123456789012345", null)]
    [InlineData("Double", "{}", "typed JSON conversion failed at '$': a JSON object is not a Double")]
    public void A_json_value_converts_to_a_scalar_only_when_its_kind_matches(string scalar, string json, string? refusal)
    {
        // Spec 1228 FR-025: a JSON value whose kind matches the scalar target converts; text is never parsed into a
        // boolean or a number.
        var conversion = new Native.Conversion(Native.ConversionKind.Json) { Shape = Native.JsonShape.Scalar, Scalar = scalar };

        if (refusal is null)
            Assert.Equal(json, Native.Conversions.Text(Native.Conversions.Apply(conversion, JsonNode.Parse(json))));
        else
            Assert.Equal(refusal, Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(conversion, JsonNode.Parse(json))).Message);
    }

    [Theory]
    [InlineData("{\"wire_name\":9007199254740993,\"amount\":1234567890.123456789012345,\"nested\":{\"value\":null}}")]
    [InlineData("[{\"id\":1},null,{\"id\":2}]")]
    public void A_value_becomes_the_text_of_its_json(string json)
    {
        var converted = Native.Conversions.Apply(new(Native.ConversionKind.JsonText), JsonNode.Parse(json));

        Assert.Equal(json, converted!.GetValue<string>());
        Assert.Equal("maximum payload size '4' bytes was exceeded",
            Assert.Throws<Native.NativeConversionException>(() => Native.Conversions.Apply(new(Native.ConversionKind.JsonText) { MaxBytes = 4 }, JsonNode.Parse(json))).Message);
    }

    [Theory]
    [InlineData(nameof(Native.ConversionKind.NumberToText))]
    [InlineData(nameof(Native.ConversionKind.Collection))]
    [InlineData(nameof(Native.ConversionKind.Canonical))]
    [InlineData(nameof(Native.ConversionKind.Json))]
    [InlineData(nameof(Native.ConversionKind.JsonText))]
    [InlineData(nameof(Native.ConversionKind.Number))]
    public void Null_converts_to_null(string kindName) =>
        Assert.Null(Native.Conversions.Apply(new(Enum.Parse<Native.ConversionKind>(kindName)), null));

    // ---- what the mapper makes of a plan -------------------------------------------------------------------------------

    [Fact]
    public void A_plan_that_changes_no_value_maps_to_the_plain_binding()
    {
        var root = Sequence("root",
            WriteLine("same", VariableRead("text", "v-n", plan: ValueConversionPlan.Identity(new ValueTypeDescriptor("String"), ValueRepresentation.TextValue))),
            WriteLine("nullable", VariableRead("text", "v-n", plan: Plan("Int32", "Int32?", ValueConversionOperation.NullableCompatibility))));

        var workflow = MapShipped(Executable(root, Variable("v-n", "n")));

        Assert.All(new[] { "same", "nullable" }, node => Assert.Equal(new Native.VariableBinding("n"), workflow.Nodes[node].Inputs["text"]));
    }

    [Fact]
    public void Each_plan_maps_to_its_conversion_with_the_limits_it_pinned()
    {
        var limits = new ValueConversionLimits(8, 20, 512);
        Native.Conversion Mapped(ValueConversionPlan plan) =>
            Assert.IsType<Native.ConvertedBinding>(MapShipped(Executable(Reading(VariableRead("text", "v-n", plan: plan)), Variable("v-n", "n"))).Nodes["reader"].Inputs["text"]).Conversion;

        Assert.Equal(new Native.Conversion(Native.ConversionKind.NumberToText), Mapped(NumericToString()));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Number), Mapped(NumericWidening()));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.NumberToText) { MaxDepth = 8, MaxItems = 20, MaxBytes = 512 },
            Mapped(Plan("Double", "String", ValueConversionOperation.NumericToString, limits: limits)));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Collection) { NumericElements = true },
            Mapped(Plan("Int32", "Int64", ValueConversionOperation.RecursiveCollection, sourceKind: CollectionKind.List, targetKind: CollectionKind.List)));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Collection),
            Mapped(Plan("Any", "Any", ValueConversionOperation.RecursiveCollection, sourceKind: CollectionKind.List, targetKind: CollectionKind.Array)));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Canonical), Mapped(Plan("AcmeOrder", "Any", ValueConversionOperation.CanonicalAny)));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Canonical), Mapped(Plan("String", "System.Text.Json.JsonElement", ValueConversionOperation.CanonicalAny, ValueRepresentation.TextValue)));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Formatted = true }, Mapped(JsonText()));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Formatted = true, Shape = Native.JsonShape.Object }, Mapped(JsonText("JsonObject")));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Shape = Native.JsonShape.Scalar, Scalar = "Boolean" }, Mapped(JsonPlan("Boolean")));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Shape = Native.JsonShape.Scalar, Scalar = "Int32" }, Mapped(JsonPlan("System.Int32?")));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Shape = Native.JsonShape.Scalar, Scalar = "String" }, Mapped(JsonPlan("String")));
        Assert.Equal(new Native.Conversion(Native.ConversionKind.JsonText),
            Mapped(Plan("AcmeOrder", "String", ValueConversionOperation.Profile, ValueRepresentation.StructuredValue, "elsa.json-string")));
    }

    [Fact]
    public void A_plan_that_pins_a_depth_this_host_does_not_walk_is_refused()
    {
        var deepest = MapShipped(Executable(Reading(VariableRead("text", "v-n", plan: Plan("Double", "String", ValueConversionOperation.NumericToString, limits: new(256, 20, 512)))), Variable("v-n", "n")));
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            MapShipped(Executable(Reading(VariableRead("text", "v-n", plan: Plan("Double", "String", ValueConversionOperation.NumericToString, limits: new(257, 20, 512)))), Variable("v-n", "n"))));

        Assert.Equal(256, Assert.IsType<Native.ConvertedBinding>(deepest.Nodes["reader"].Inputs["text"]).Conversion.MaxDepth);
        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, "reader", "text"), (refused.Code, refused.Node, refused.Input));
        Assert.Contains("This host applies no NumericToString conversion from Double to String: it pins a depth of 257, and this host converts values up to 256 levels deep. Remove the conversion, or read a value of the input's type.",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_literal_is_converted_where_it_is_mapped_and_one_that_does_not_convert_is_refused()
    {
        var workflow = MapShipped(Executable(Reading(Literal("text", 10.50, "String", NumericToString()))));
        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(Executable(Reading(Literal("text", "ten", "String", NumericToString())))));

        Assert.Equal("10.5", MappingStructureTests.LiteralOf(workflow.Nodes["reader"], "text")!.GetValue<string>());
        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, "reader", "text"), (refused.Code, refused.Node, refused.Input));
        Assert.Contains("The literal does not convert: numeric text formatting requires a finite Double. Type a value of the input's type.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_conversion_is_part_of_a_nodes_recovery_material()
    {
        Native.Workflow Mapped(ValueConversionPlan? plan) => MapShipped(Executable(Sequence("root",
            WriteLine("reader", VariableRead("text", "v-n", plan: plan)), MappingStructureTests.Graph("approve", out _, capturePlan: plan)), Variable("v-n", "n"), Variable("v-out", "out")));

        var plain = Native.NativeRecoveryMaterial.Describe(Mapped(null)).ToJsonString();
        var text = Native.NativeRecoveryMaterial.Describe(Mapped(NumericToString())).ToJsonString();
        var canonical = Native.NativeRecoveryMaterial.Describe(Mapped(Plan("Double", "Any", ValueConversionOperation.CanonicalAny))).ToJsonString();

        Assert.DoesNotContain("Conversion", plain, StringComparison.Ordinal);
        Assert.Contains("\"Kind\":\"ConvertedBinding\"", text, StringComparison.Ordinal);
        Assert.Contains("\"CaptureConversions\":{\"out\":{", text, StringComparison.Ordinal);
        Assert.NotEqual(text, canonical);
    }

    // ---- runs ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_number_bound_to_a_text_input_is_read_as_text()
    {
        // The issue's case: Studio's "Double → String · automatic".
        var root = Sequence("root", Set("seed", "v-n", Literal("value", 10.50, "Double")),
            SetOutput("write", "text", VariableRead("value", "v-n", plan: NumericToString())));

        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root, Variable("v-n", "n", alias: "Double"))));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"text\":\"10.5\"}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task A_typed_value_bound_to_a_dynamic_input_is_read_as_canonical_json()
    {
        var root = Sequence("root", SetOutput("write", "order", Request("value", "order", Plan("AcmeOrder", "Any", ValueConversionOperation.CanonicalAny))));

        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root)),
            input: new JsonObject { ["order"] = JsonNode.Parse("{\"z\":1,\"address\":{\"postal\":\"1000\",\"city\":\"Brussels\"},\"name\":\"Ada\"}") });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"order\":{\"address\":{\"city\":\"Brussels\",\"postal\":\"1000\"},\"name\":\"Ada\",\"z\":1}}", Native.Conversions.Text(turn.Output));
    }

    [Theory]
    [InlineData("true", "yes")]
    [InlineData("false", "no")]
    public async Task A_json_boolean_bound_to_a_boolean_input_drives_the_branch(string flag, string branch)
    {
        var turn = await NativeTurn.StartAsync(MapShipped(Executable(Deciding(Request("Condition", "flag", JsonPlan("Boolean"))))),
            input: new JsonObject { ["flag"] = JsonNode.Parse(flag) });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal($"{{\"taken\":\"{branch}\"}}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task An_input_whose_value_does_not_convert_faults_its_node_and_nothing_follows()
    {
        var turn = await NativeTurn.StartAsync(MapShipped(Executable(Deciding(Request("Condition", "flag", JsonPlan("Boolean"))))),
            input: new JsonObject { ["flag"] = "true" });

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.Conversions.InputFaultCode, turn.SubStatus);
        Assert.Equal("input.conversion.failed", turn.Output!["Code"]!.GetValue<string>());
        Assert.Equal("Node 'check', input 'Condition': The value does not convert: typed JSON conversion failed at '$': a JSON string is not a Boolean.",
            turn.Output["Message"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_captured_value_is_converted_before_it_is_written()
    {
        // The reusable activity's result is the number 7; the capture's plan writes it as text.
        var root = Sequence("root", MappingStructureTests.Graph("approve", out _, capturePlan: NumericToString()), SetOutput("write", "captured", VariableRead("value", "v-out")));

        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root, Variable("v-out", "out"))), MappedRunTests.GraphOutputOptions());

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"captured\":\"7\"}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task A_captured_value_that_does_not_convert_faults_the_activity_and_writes_nothing()
    {
        var root = Sequence("root", MappingStructureTests.Graph("approve", out _, capturePlan: JsonPlan("Boolean", "Int32")), SetOutput("write", "captured", VariableRead("value", "v-out")));

        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root, Variable("v-out", "out", "before"))), MappedRunTests.GraphOutputOptions());

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("capture.conversion.failed", turn.SubStatus);
        Assert.Equal("The value captured into variable 'out' does not convert: typed JSON conversion failed at '$': a JSON number of that value is not a Boolean.",
            turn.Output!["Message"]!.GetValue<string>());
        Assert.Equal("before", turn.Native.Variables["out"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("args.order.total > 10", "yes", null)]
    [InlineData("args.order.total > 100", "no", null)]
    [InlineData("args.order.note", null, "Node 'check', input 'Condition': The value does not convert: typed JSON conversion failed at '$': a JSON string is not a Boolean.")]
    public async Task A_script_result_bound_to_a_typed_input_converts_by_its_json_kind(string script, string? branch, string? fault)
    {
        // Spec 1228 FR-023 and FR-025, as a converted Flow Decision reads an Elsa 3 script result: the expression is evaluated
        // as the dynamic value it declares, and its plan reads a JSON boolean into the Boolean condition. Text is refused.
        var condition = Expression("Condition", "JavaScript", script, "Boolean",
            new Dictionary<string, ExpressionParameterBinding> { ["order"] = new WorkflowRequestExpressionParameterBinding("order") }, plan: JsonPlan("Boolean"));
        var workflow = MapShipped(Executable(Deciding(condition)));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) },
            input: new JsonObject { ["order"] = new JsonObject { ["total"] = 12.5, ["note"] = "true" } });

        Assert.Equal("Any", Assert.IsType<Native.HostExpressionBinding>(Assert.IsType<Native.ConvertedBinding>(workflow.Nodes["check"].Inputs["Condition"]).Source).ResultType);
        if (fault is null)
        {
            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
            Assert.Equal($"{{\"taken\":\"{branch}\"}}", Native.Conversions.Text(turn.Output));
        }
        else
        {
            Assert.Equal((Contract.ActorStatus.Faulted, "input.conversion.failed"), (turn.Status, turn.SubStatus));
            Assert.Equal(fault, turn.Output!["Message"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_value_that_is_no_number_does_not_pass_a_numeric_widening()
    {
        // A value read as an Int32 can be text, such as a run input; the designer's run time faulted the widened read.
        var root = Sequence("root", SetOutput("write", "wide", Request("value", "n", NumericWidening())));
        var workflow = MapShipped(Executable(root));

        var number = await NativeTurn.StartAsync(workflow, input: new JsonObject { ["n"] = 12 });
        var text = await NativeTurn.StartAsync(workflow, input: new JsonObject { ["n"] = "abc" });

        Assert.Equal("{\"wide\":12}", Native.Conversions.Text(number.Output));
        Assert.Equal((Contract.ActorStatus.Faulted, "input.conversion.failed"), (text.Status, text.SubStatus));
        Assert.Equal("Node 'write', input 'Value': The value does not convert: numeric widening requires a JSON number source value.", text.Output!["Message"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("2 ** 20", true)]
    [InlineData("2 ** 40", false)]
    public async Task An_expression_with_a_plan_is_evaluated_as_the_plans_source_type(string script, bool fits)
    {
        // The designer's run time evaluates the expression as the plan's source type, then applies the plan. Under an
        // Int32 to Int64 plan a script that gives 2^40 therefore fails, though the target would hold it. This host's
        // evaluator checks no result against its type, so the widening checks the number against the source type.
        var workflow = MapShipped(Executable(Sequence("root",
            SetOutput("write", "wide", Expression("value", "JavaScript", script, "Int64", plan: NumericWidening())),
            SetOutput("maybe", "maybe", Expression("value", "JavaScript", "1", "Int32?", plan: Plan("Int32", "Int32?", ValueConversionOperation.NullableCompatibility))))));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) });

        var widened = Assert.IsType<Native.ConvertedBinding>(workflow.Nodes["write"].Inputs["Value"]);
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Number) { Scalar = "Int32" }, widened.Conversion);
        Assert.Equal("Int32", Assert.IsType<Native.HostExpressionBinding>(widened.Source).ResultType);
        Assert.Equal("Int32", Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["maybe"].Inputs["Value"]).ResultType);
        if (fits)
            Assert.Equal("{\"wide\":1048576,\"maybe\":1}", Native.Conversions.Text(turn.Output));
        else
        {
            Assert.Equal((Contract.ActorStatus.Faulted, "input.conversion.failed"), (turn.Status, turn.SubStatus));
            Assert.Equal("Node 'write', input 'Value': The value does not convert: typed JSON conversion failed at '$': a JSON number of that value is not a Int32.",
                turn.Output!["Message"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("{{ 7 }}", "7")]
    [InlineData("{{ '' }}", null)]
    public async Task A_Liquid_expression_under_a_nullable_plan_is_read_as_the_plans_source_type(string template, string? value)
    {
        // The designer's run time evaluated an expression as its plan's source type, also under a plan that only makes
        // the type nullable (RuntimeActivityInputMaterializer: ConversionPlan?.SourceType ?? TargetType). Liquid reads
        // its text by that type, so text that is no number faults the node under Int32 to Int32?, as it did there.
        var workflow = MapShipped(Executable(Sequence("root",
            SetOutput("maybe", "maybe", Expression("value", "Liquid", template, "Int32?", plan: Plan("Int32", "Int32?", ValueConversionOperation.NullableCompatibility))))));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new Elsa.Expressions.Liquid.LiquidExpressionsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) });

        Assert.Equal("Int32", Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["maybe"].Inputs["Value"]).ResultType);
        if (value is not null)
            Assert.Equal($"{{\"maybe\":{value}}}", Native.Conversions.Text(turn.Output));
        else
        {
            Assert.Equal((Contract.ActorStatus.Faulted, "expression.failed"), (turn.Status, turn.SubStatus));
            Assert.Equal("Node 'maybe', input 'Value': The Liquid expression failed: InvalidOperationException: Liquid rendered '' for a numeric expression result of type 'Int32'.",
                turn.Output!["Message"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task An_expression_parameter_is_converted_before_the_expression_reads_it()
    {
        var text = Expression("value", "JavaScript", "typeof args.amount + ':' + args.amount", "String",
            new Dictionary<string, ExpressionParameterBinding> { ["amount"] = new WorkflowRequestExpressionParameterBinding("amount") },
            new Dictionary<string, ValueConversionPlan> { ["amount"] = NumericToString() });
        var workflow = MapShipped(Executable(Sequence("root", SetOutput("write", "seen", text))));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) },
            input: new JsonObject { ["amount"] = JsonNode.Parse("10.50") });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"seen\":\"string:10.5\"}", Native.Conversions.Text(turn.Output));
        var parameter = Assert.Single(Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["write"].Inputs["Value"]).Parameters);
        Assert.Equal(new Native.ConvertedBinding(new Native.VariableBinding("input", "amount"), new(Native.ConversionKind.NumberToText)) { Part = "parameter 'amount'" }, parameter.Value);

        // A parameter that does not convert faults the node, and the fault names the parameter.
        var faulted = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) },
            input: new JsonObject { ["amount"] = "ten" });
        Assert.Equal((Contract.ActorStatus.Faulted, "input.conversion.failed"), (faulted.Status, faulted.SubStatus));
        Assert.Equal("Node 'write', input 'Value': The value of parameter 'amount' does not convert: numeric text formatting requires a finite Double.", faulted.Output!["Message"]!.GetValue<string>());
    }

    private static ExecutableNode Reading(RuntimeInputBinding read) => Sequence("root", WriteLine("reader", read));

    private static ExecutableNode Deciding(RuntimeInputBinding condition) =>
        Sequence("root", Node("check", Types.If, [condition], Structure("elsa.if.structure", new { then = "yes", @else = "no" }),
            [Slot("If.Then", SetOutput("yes", "taken", Literal("value", "yes", "String"))), Slot("If.Else", SetOutput("no", "taken", Literal("value", "no", "String")))]));

    [Theory]
    [InlineData("JsonObject", "[1]", "a JSON array is not a JSON object")]
    [InlineData("JsonObject", "7", "a JSON number is not a JSON object")]
    [InlineData("JsonArray", "{}", "a JSON object is not a JSON array")]
    [InlineData("System.Text.Json.Nodes.JsonArray", "\"[1]\"", "a JSON string is not a JSON array")]
    public async Task A_value_of_another_shape_than_the_input_faults_its_node(string target, string value, string reason)
    {
        var root = Sequence("root", SetOutput("write", "order", Request("value", "order", JsonPlan(target))));

        var turn = await NativeTurn.StartAsync(MapShipped(Executable(root)), input: new JsonObject { ["order"] = JsonNode.Parse(value) });

        Assert.Equal((Contract.ActorStatus.Faulted, "input.conversion.failed"), (turn.Status, turn.SubStatus));
        Assert.EndsWith($"The value does not convert: {reason}.", turn.Output!["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("JsonObject", "{\"id\":1}")]
    [InlineData("JsonArray", "[1,2]")]
    [InlineData("JsonObject", "null")]
    [InlineData("JsonArray", "null")]
    [InlineData("Boolean", "null")]
    public void Formatted_content_of_the_target_shape_converts_and_null_is_never_a_mismatch(string target, string content)
    {
        var workflow = MapShipped(Executable(Reading(VariableRead("text", "v-n", plan: JsonText(target))), Variable("v-n", "n")));
        var conversion = Assert.IsType<Native.ConvertedBinding>(workflow.Nodes["reader"].Inputs["text"]).Conversion;

        Assert.Equal(content, Native.Conversions.Text(Native.Conversions.Apply(conversion, JsonValue.Create(content))));
    }
}

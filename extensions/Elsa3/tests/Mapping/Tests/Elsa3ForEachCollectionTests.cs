using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6010: a ForEach <c>Items</c> that Elsa 3 read as a value converts to the items Elsa 3.6.3 iterated, or is refused
/// where Elsa 3 faulted on every run, could not load the workflow or read items that depend on its host's culture, or
/// where Elsa 4 cannot hold an item. Each case's Elsa 3 outcome was replayed on Elsa 3.6.3 (elsa-core <c>7eac7de6</c>)
/// with the same <c>Items</c>.
/// </summary>
public sealed class Elsa3ForEachCollectionTests
{
    private const string WrapperGuidance = "set Items again in the designer";

    private const string DefinitionGuidance = "In the Elsa 3 definition's JSON, write Items as";

    [Theory]
    [InlineData("[\"acme-a\",\"acme-b\"]")]
    [InlineData("[1,true,null,{\"items\":[2]}]")]
    [InlineData("[]")]
    [InlineData("  [\"acme-a\"]")]
    public async Task Literal_collection_text_becomes_a_JSON_array(string text)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertCollection(result, text);
    }

    /// <summary>Elsa 3 read text that does not start as JSON as its characters, one pass each, each a one-character string.</summary>
    [Theory]
    [InlineData("acme", "[\"a\",\"c\",\"m\",\"e\"]")]
    [InlineData("a,b", "[\"a\",\",\",\"b\"]")]
    [InlineData(" ab", "[\" \",\"a\",\"b\"]")]
    [InlineData("null", "[\"n\",\"u\",\"l\",\"l\"]")]
    [InlineData("42", "[\"4\",\"2\"]")]
    public async Task Other_text_becomes_its_characters(string text, string expected)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertCollection(result, expected);
    }

    /// <summary>Elsa 3 read JSON text with reference metadata: a <c>$values</c> list, and a <c>$ref</c> item as the item it names.</summary>
    [Theory]
    [InlineData("{\"$id\":\"1\",\"$values\":[\"acme-a\",\"acme-b\"]}", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$ref\":\"1\"}]", "[{\"$id\":\"1\",\"a\":1},{\"$id\":\"1\",\"a\":1}]")]
    // Elsa 3 matched metadata names in their exact letter case: "$REF" is an ordinary property.
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$REF\":\"1\"}]", "[{\"$id\":\"1\",\"a\":1},{\"$REF\":\"1\"}]")]
    public async Task Reference_metadata_is_read_as_Elsa_3_read_it(string text, string expected)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertCollection(result, expected);
    }

    /// <summary>
    /// Elsa 3 read JSON text with System.Text.Json 10 and <c>ReferenceHandler.Preserve</c>; the conversion reads its reference
    /// metadata by the same rules. Each shape was replayed on Elsa 3.6.3, and System.Text.Json is the oracle here.
    /// </summary>
    [Theory]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"b\":{\"$ref\":\"1\"}}]")]
    [InlineData("[{\"b\":{\"$ref\":\"9\"}}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$id\":\"1\",\"b\":2}]")]
    [InlineData("[{\"$ref\":\"1\"},{\"$id\":\"1\",\"a\":1}]")]
    [InlineData("[{\"a\":1,\"$id\":\"1\"}]")]
    [InlineData("[{\"$foo\":1}]")]
    [InlineData("[{\"$values\":[1]}]")]
    [InlineData("[{\"$id\":\"1\",\"$values\":[1]}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$ref\":\"1\",\"b\":2}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":{\"$id\":\"2\",\"b\":1}},{\"$ref\":\"2\"}]")]
    [InlineData("{\"$values\":[1],\"$id\":\"1\"}")]
    [InlineData("{\"$id\":\"1\",\"$values\":[1],\"x\":1}")]
    [InlineData("[{\"$ref\":1}]")]
    [InlineData("{\"$id\":\"1\",\"$values\":[{\"$id\":\"2\",\"a\":1},{\"$ref\":\"2\"}]}")]
    [InlineData("[{\"$id\":\"1\"}]")]
    [InlineData("[[{\"$id\":\"1\"}],{\"$ref\":\"1\"}]")]
    [InlineData("[{\"x\":[{\"$id\":\"1\",\"a\":1}]},{\"$ref\":\"1\"}]")]
    [InlineData("{\"$ref\":\"1\"}")]
    [InlineData("{\"$id\":1,\"$values\":[1]}")]
    [InlineData("{\"$id\":\"1\",\"$values\":1}")]
    [InlineData("[{\"\\u0024ref\":\"1\"}]")]
    [InlineData("[{\"$ref\":null}]")]
    [InlineData("[{\"$id\":\"\",\"a\":1},{\"$ref\":\"\"}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"a\":1,\"$ref\":\"1\"}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$id\":\"2\",\"$ref\":\"1\"}]")]
    [InlineData("{\"$id\":\"1\",\"$values\":[\"acme-a\",\"acme-b\"]}")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$ref\":\"1\"}]")]
    [InlineData("{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}")]
    [InlineData("{\"$ID\":\"1\",\"$values\":[\"acme-a\"]}")]
    [InlineData("{\"$id\":\"1\",\"$Values\":[\"acme-a\"]}")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$REF\":\"1\"}]")]
    [InlineData("{\"$values\":[\"acme-a\"]}")]
    [InlineData("[{\"$ref\":\"9\"}]")]
    [InlineData("[{\"$id\":1}]")]
    // An escaped half of a character in a metadata value or a list's metadata name: System.Text.Json threw reading it.
    [InlineData("[{\"$id\":\"\\uD800\"}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$ref\":\"\\uD800\"}]")]
    [InlineData("{\"$id\":\"\\uD800\",\"$values\":[1]}")]
    [InlineData("{\"\\uD800\":\"1\",\"$values\":[1]}")]
    public async Task Reference_metadata_is_read_as_System_Text_Json_read_it_for_Elsa_3(string text)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        ICollection<object?>? items;
        try
        {
            items = JsonSerializer.Deserialize<ICollection<object?>>(text, new JsonSerializerOptions { ReferenceHandler = ReferenceHandler.Preserve });
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            items = null;
        }

        if (items is null)
            AssertRefused(result, "could not read it as a JSON array");
        else if (items.Any(item => item is not (null or JsonElement)))
            AssertRefused(result, "holds itself");
        else
            AssertCollection(result, JsonSerializer.Serialize(items));
    }

    /// <summary>
    /// Elsa 3 read a bare value, without the typed wrapper, once when it loaded the workflow: a failure there failed the
    /// import. It kept the list that read gave and read it again, as JSON, each time the loop ran, so an item a <c>$ref</c>
    /// had repeated repeated its <c>$id</c>, and that read faulted the loop. A property name's escape was gone by then. Each
    /// row was replayed on Elsa 3.6.3.
    /// </summary>
    [Theory]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$ref\":\"1\"}]", "the second read failed")]
    [InlineData("\"[{\\\"$id\\\":\\\"1\\\",\\\"a\\\":1},{\\\"$ref\\\":\\\"1\\\"}]\"", "the second read failed")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"\\u0024ref\":\"1\"}]", "the second read failed")]
    [InlineData("[{\"$ref\":\"9\"}]", "when it loaded the workflow")]
    [InlineData("[{\"\\u0024ref\":\"1\"}]", "when it loaded the workflow")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$id\":\"1\",\"b\":2}]", "when it loaded the workflow")]
    [InlineData("\"[1,\"", "when it loaded the workflow")]
    [InlineData("\"{\\\"$id\\\":\\\"1\\\",\\\"$values\\\":[{\\\"$ref\\\":\\\"1\\\"}]}\"", "which Elsa 3 could not load")]
    // Elsa 3 loaded the stored list again, which failed on a _type list wrapper or a repeated name.
    [InlineData("\"[{\\\"_type\\\":\\\"Acme.List\\\",\\\"items\\\":[1]}]\"", "which Elsa 3 could not load")]
    [InlineData("\"[{\\\"a\\\":1,\\\"a\\\":2}]\"", "which Elsa 3 could not load")]
    // JSON text whose first read gave half of a character: Elsa 3 could not load it.
    [InlineData("\"[\\\"\\\\ud800\\\"]\"", "escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not load")]
    [InlineData("\"[{\\\"\\\\ud800\\\":1}]\"", "escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not load")]
    public async Task A_bare_value_Elsa_3_could_not_read_twice_is_refused(string json, string reason)
    {
        var result = await ConvertAsync(Binding(json));

        AssertRefused(result, reason, DefinitionGuidance);
    }

    [Theory]
    [InlineData("\"[{\\\"$id\\\":\\\"1\\\",\\\"a\\\":1},{\\\"\\\\u0024ref\\\":\\\"1\\\"}]\"", "[{\"$id\":\"1\",\"a\":1},{\"$id\":\"1\",\"a\":1}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$id\":\"2\",\"$ref\":\"1\"}]", "[{\"$id\":\"1\",\"a\":1},{\"$id\":\"2\",\"$ref\":\"1\"}]")]
    [InlineData("[{\"$id\":\"1\",\"a\":1},{\"$id\":\"2\",\"b\":2}]", "[{\"$id\":\"1\",\"a\":1},{\"$id\":\"2\",\"b\":2}]")]
    [InlineData("\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "[\"acme-a\",\"acme-b\"]")]
    // Loading the stored list again removed its _type metadata.
    [InlineData("\"[{\\\"_type\\\":\\\"Acme.Order\\\",\\\"id\\\":1}]\"", "[{\"id\":1}]")]
    [InlineData("\"[{\\\"a\\\":{\\\"_type\\\":\\\"Acme.Line\\\",\\\"n\\\":1}}]\"", "[{\"a\":{\"n\":1}}]")]
    public async Task A_bare_value_converts_to_the_items_of_its_second_read(string json, string expected)
    {
        var result = await ConvertAsync(Binding(json));

        AssertCollection(result, expected);
    }

    /// <summary>Elsa 3 removed _type metadata from the whole binding as it loaded the workflow, and read a literal number as a decimal there.</summary>
    [Fact]
    public async Task A_binding_Elsa_3_could_not_load_is_refused()
    {
        var typeWrapper = await ConvertAsync(Binding("{\"_type\":\"Acme.List\",\"items\":[\"a\",\"b\"]}"));
        var largeNumber = await ConvertAsync(Bound("Literal", "1e40"));

        AssertRefused(typeWrapper, "with a '_type' object around an 'items' or 'values' list", DefinitionGuidance);
        AssertRefused(largeNumber, "too large for a decimal, which Elsa 3 could not load", DefinitionGuidance);
    }

    /// <summary>A list Elsa 3 read unchanged keeps its spelling: escapes, white space and number tokens.</summary>
    [Theory]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":\"[ \\\"caf\\\\u00e9\\\" , 1.50 ]\"}}", "[ \"caf\\u00e9\" , 1.50 ]")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":[ \"caf\\u00e9\" , 1.50 ]}}", "[ \"caf\\u00e9\" , 1.50 ]")]
    [InlineData("[ \"caf\\u00e9\" , 1.50 ]", "[ \"caf\\u00e9\" , 1.50 ]")]
    public async Task A_list_Elsa_3_read_unchanged_keeps_its_spelling(string json, string expected)
    {
        var result = await ConvertAsync(Binding(json));

        AssertCollection(result, expected);
        Assert.Equal(expected, Collection(result).GetRawText());
    }

    /// <summary>A list Elsa 3 changed is written with the relaxed encoder docs/serialization.md sets for changed data.</summary>
    [Theory]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":{\"$id\":\"1\",\"$values\":[\"Ren\u00e9\"]}}}", "[\"Ren\u00e9\"]")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":[{\"_type\":\"X\",\"name\":\"Ren\u00e9\"}]}}", "[{\"name\":\"Ren\u00e9\"}]")]
    [InlineData("\"[{\\\"_type\\\":\\\"X\\\",\\\"name\\\":\\\"Ren\u00e9\\\"}]\"", "[{\"name\":\"Ren\u00e9\"}]")]
    public async Task A_list_Elsa_3_changed_keeps_its_text_unescaped(string json, string expected)
    {
        var result = await ConvertAsync(Binding(json));

        AssertCollection(result, expected);
        Assert.Equal(expected, Collection(result).GetRawText());
    }

    /// <summary>
    /// JSON text whose item repeats a property name ran its passes on Elsa 3.6.3, and a body reading the item faulted;
    /// Elsa 4 imports and runs the same item. A JSON value with a repeated name is different: Elsa 3 removed its
    /// <c>_type</c> metadata first, which threw on the repeated name, so the import failed.
    /// </summary>
    [Fact]
    public async Task An_object_that_repeats_a_property_name_converts_from_text()
    {
        var text = await ConvertAsync(Literal("[{\"a\":1,\"a\":2}]", "Object"));
        var value = await ConvertAsync(Binding("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":[{\"a\":1,\"a\":2}]}}"));

        AssertCollection(text, "[{\"a\":1,\"a\":2}]");
        AssertRefused(value, "which Elsa 3 could not load", DefinitionGuidance);
    }

    /// <summary>
    /// A JSON escape that writes half of a character outside the Basic Multilingual Plane, anywhere in the binding: Elsa
    /// 3.6.3's import refused it ("Cannot read incomplete UTF-16 JSON text"), so the workflow never ran. A literal string or
    /// an expression type holding one fails before any member rule runs, on every activity (#6679).
    /// </summary>
    [Theory]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Object\",\"value\":\"\\ud800\"}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Object\",\"value\":{\"a\":\"\\ud800\"}}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":[{\"\\ud800\":1}]}}")]
    [InlineData("{\"typeName\":\"Obj\\ud800\",\"expression\":{\"type\":\"Literal\",\"value\":\"acme\"}}")]
    // A literal without a value, whose typeName holds one: it is not read as a literal holding null (#6320).
    [InlineData("{\"typeName\":\"Obj\\ud800\",\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"typeName\":[\"\\ud800\"],\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"typeName\":{\"\\ud800\":1},\"expression\":{\"type\":\"Literal\"}}")]
    // A typeName that is not text and holds one, beside a value.
    [InlineData("{\"typeName\":[\"\\ud800\"],\"expression\":{\"type\":\"Literal\",\"value\":\"ab\"}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":[\"\\ud800\"]}}")]
    [InlineData("[\"\\ud800\"]")]
    [InlineData("[{\"a\":\"\\udc00\"}]")]
    public async Task A_binding_with_an_escaped_half_character_is_refused_as_Elsa_3_could_not_load_it(string json)
    {
        var result = await ConvertAsync(Binding(json));

        AssertRefused(result, "holds an escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not load", DefinitionGuidance);
    }

    /// <summary>Elsa 3 read a literal <c>Items</c> as <c>ICollection&lt;object&gt;</c>, whatever type the value declared.</summary>
    [Theory]
    [InlineData("Object[]")]
    [InlineData("List<Object>")]
    [InlineData("String")]
    public async Task The_declared_type_does_not_change_the_items(string typeName)
    {
        var result = await ConvertAsync(Literal("acme", typeName));

        AssertCollection(result, "[\"a\",\"c\",\"m\",\"e\"]");
    }

    [Fact]
    public async Task A_JSON_array_literal_value_becomes_that_array()
    {
        var items = JsonSerializer.SerializeToElement(new { typeName = "Object", expression = new { type = "Literal", value = new[] { "acme-a", "acme-b" } } });

        var result = await ConvertAsync(items);

        AssertCollection(result, "[\"acme-a\",\"acme-b\"]");
    }

    /// <summary>Elsa 3 faulted the loop on every run for these literals.</summary>
    [Theory]
    [InlineData("[\"missing bracket\"", "could not read it as a JSON array")]
    [InlineData("{\"items\":[]}", "could not read it as a JSON array")]
    [InlineData("{\"$values\":[\"acme-a\"]}", "could not read it as a JSON array")]
    [InlineData("[{\"$ref\":\"9\"}]", "could not read it as a JSON array")]
    [InlineData("[{\"$id\":1}]", "could not read it as a JSON array")]
    [InlineData("[\"acme-a\",]", "could not read it as a JSON array")]
    [InlineData("[\"acme-a\" /* note */]", "could not read it as a JSON array")]
    [InlineData("\u00a0[\"acme-a\"]", "could not read it as a JSON array")]
    [InlineData("{\"$ID\":\"1\",\"$values\":[\"acme-a\"]}", "could not read it as a JSON array")]
    [InlineData("{\"$id\":\"1\",\"$Values\":[\"acme-a\"]}", "could not read it as a JSON array")]
    [InlineData("", "is blank")]
    [InlineData("   ", "is blank")]
    public async Task A_literal_Elsa_3_faulted_on_is_refused_at_the_input(string text, string reason)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertRefused(result, reason);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    public async Task A_number_or_boolean_literal_is_refused(string json)
    {
        using var literal = JsonDocument.Parse(json);
        var items = JsonSerializer.SerializeToElement(new { typeName = "Object", expression = new { type = "Literal", value = literal.RootElement } });

        var result = await ConvertAsync(items);

        AssertRefused(result, "is a number or a true/false literal");
    }

    /// <summary>Elsa 3 ran these, with an item Elsa 4 cannot hold.</summary>
    [Theory]
    [InlineData("a\U0001F600", "outside the Basic Multilingual Plane")]
    [InlineData("{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}", "holds itself")]
    public async Task A_literal_whose_item_Elsa_4_cannot_hold_is_refused(string text, string reason)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertRefused(result, reason);
    }

    /// <summary>
    /// Elsa 3.6.3 ran each of these to Done in a loop without a body, with a null one, or with the empty Flowchart or
    /// Sequence its designer wrote for a port left untouched: no pass ran an activity, so no item reached one. Items Elsa 4
    /// cannot hold, or items that depended on the host's culture, convert to an empty list then.
    /// </summary>
    [Theory]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"a\ud83d\ude00"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"a\ud83d\ude00"}}""", NoBody.Null)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"a\ud83d\ude00"}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"a\ud83d\ude00"}}""", NoBody.EmptySequence)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":"a\ud83d\ude00"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":"a\ud83d\ude00"}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""", NoBody.Null)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""", NoBody.EmptySequence)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":-1}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Object","value":-1}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}"}}""", NoBody.Null)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}"}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[{\"$ref\":\"1\"}]}"}}""", NoBody.EmptySequence)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[\"a\",{\"$ref\":\"1\"}]}"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"{\"$id\":\"1\",\"$values\":[\"a\",{\"$ref\":\"1\"}]}"}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"[\"\\ud83d\"]"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"[\"\\ud83d\"]"}}""", NoBody.EmptyFlowchart)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"[\"\\ud83d\"]"}}""", NoBody.EmptySequence)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"[{\"\\ud83d\":1}]"}}""", NoBody.Missing)]
    [InlineData("""{"typeName":"Object","expression":{"type":"Literal","value":"[{\"\\ud83d\":1}]"}}""", NoBody.EmptyFlowchart)]
    public async Task A_loop_without_a_body_converts_items_no_pass_read_to_an_empty_list(string json, NoBody body)
    {
        var result = await ConvertWithoutBodyAsync(Binding(json), body);

        AssertCollection(result, "[]");
    }

    /// <summary>Without a body, or with an empty one, Elsa 3.6.3 still faulted on a blank literal, and ran a literal it could read as its items.</summary>
    [Theory]
    [InlineData(NoBody.Missing)]
    [InlineData(NoBody.Null)]
    [InlineData(NoBody.EmptyFlowchart)]
    [InlineData(NoBody.EmptySequence)]
    public async Task A_loop_without_a_body_keeps_its_items_and_its_refusals(NoBody body)
    {
        var blank = await ConvertWithoutBodyAsync(Literal("", "Object"), body);
        var text = await ConvertWithoutBodyAsync(Literal("ab", "Object"), body);

        AssertRefused(blank, "is blank");
        AssertCollection(text, "[\"a\",\"b\"]");
    }

    /// <summary>
    /// A body Elsa 3.6.3 ran an activity in, or could not run or load, keeps the checks of a loop with a body: these
    /// <c>Object</c> 2.5 items depended on the host's culture. A Sequence bound <c>Activities</c> in any letter case and
    /// ran the last such list (three passes), faulted every pass on a null list, and Elsa 3 could not load a body that is
    /// not a JSON object or has no type.
    /// </summary>
    [Theory]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"Activities":[{"id":"say","type":"Elsa.WriteLine","version":1}]}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"activities":[],"Activities":[{"id":"say","type":"Elsa.WriteLine","version":1}]}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"activities":null}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"Activities":null}""")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("{}")]
    public async Task A_body_that_ran_an_activity_or_could_not_run_keeps_the_refusals(string body)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Binding("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""")), ("body", Binding(body)));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));

        AssertRefused(result, "decimal separator");
    }

    /// <summary>
    /// A body Elsa 3.6.3 ran no activity in: its Flowchart converter read only a lower-case <c>activities</c>, and a
    /// Sequence bound the last <c>Activities</c> in any letter case. The <c>Object</c> 2.5 items no pass read convert to
    /// an empty list.
    /// </summary>
    [Theory]
    [InlineData("""{"id":"bodyflow","type":"Elsa.Flowchart","version":1,"Activities":[{"id":"say","type":"Elsa.WriteLine","version":1}],"connections":[]}""")]
    [InlineData("""{"id":"bodyflow","type":"Elsa.Flowchart","version":1,"connections":[]}""")]
    [InlineData("""{"id":"bodyflow","type":"Elsa.Flowchart","version":1,"activities":null,"connections":[]}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"Activities":[]}""")]
    [InlineData("""{"id":"bodyseq","type":"Elsa.Sequence","version":1,"Activities":[{"id":"say","type":"Elsa.WriteLine","version":1}],"activities":[]}""")]
    public async Task A_body_Elsa_3_ran_no_activity_in_is_empty(string body)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Binding("""{"typeName":"Object","expression":{"type":"Object","value":2.5}}""")), ("body", Binding(body)));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));

        AssertCollection(result, "[]");
    }

    /// <summary>How a loop goes without a body: no <c>Body</c> property, JSON null, or the empty container Elsa 3's designer wrote for a port left untouched.</summary>
    public enum NoBody
    {
        Missing,
        Null,
        EmptyFlowchart,
        EmptySequence,
    }

    /// <summary>Elsa 3 read a value without the typed wrapper as its JSON text, <c>true</c> as <c>True</c>, and ran the text as a literal's.</summary>
    [Theory]
    [InlineData("42", "[\"4\",\"2\"]")]
    [InlineData("true", "[\"T\",\"r\",\"u\",\"e\"]")]
    [InlineData("\"acme\"", "[\"a\",\"c\",\"m\",\"e\"]")]
    [InlineData("\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("[\"acme-a\",\"acme-b\"]", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("[{\"_type\":\"Acme.Order\",\"id\":1}]", "[{\"id\":1}]")]
    // Elsa 3 stored a bare value's characters as a JSON array, which wrote each half of a split character as U+FFFD.
    [InlineData("\"a\\ud83d\\ude00\"", "[\"a\",\"\\ufffd\",\"\\ufffd\"]")]
    [InlineData("\"\\u00e9\\ud83d\\ude00b\"", "[\"\\u00e9\",\"\\ufffd\",\"\\ufffd\",\"b\"]")]
    // JSON text kept the character whole.
    [InlineData("\"[\\\"\\ud83d\\ude00\\\"]\"", "[\"\\ud83d\\ude00\"]")]
    public async Task A_bare_value_is_read_as_its_text(string json, string expected)
    {
        using var bare = JsonDocument.Parse(json);

        var result = await ConvertAsync(bare.RootElement.Clone());

        AssertCollection(result, expected);
    }

    /// <summary>Elsa 3 turned an Object expression's value into text and read the text as a literal's; a number became a decimal, and one written with digits alone reads the same in every culture.</summary>
    [Theory]
    [InlineData("\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("\"acme\"", "[\"a\",\"c\",\"m\",\"e\"]")]
    [InlineData("[\"acme-a\",\"acme-b\"]", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("\"{\\\"$id\\\":\\\"1\\\",\\\"$values\\\":[\\\"acme-a\\\"]}\"", "[\"acme-a\"]")]
    [InlineData("42", "[\"4\",\"2\"]")]
    [InlineData("true", "[\"T\",\"r\",\"u\",\"e\"]")]
    [InlineData("1e2", "[\"1\",\"0\",\"0\"]")]
    [InlineData("12E1", "[\"1\",\"2\",\"0\"]")]
    public async Task An_Object_expression_is_read_as_its_text(string json, string expected)
    {
        var result = await ConvertAsync(Bound("Object", json));

        AssertCollection(result, expected);
    }

    /// <summary>Elsa 3 evaluated its obsolete Json expression type as an Object expression, and read an expression type of null as Literal.</summary>
    [Theory]
    [InlineData("Json", "\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "[\"acme-a\",\"acme-b\"]")]
    [InlineData("Json", "\"acme\"", "[\"a\",\"c\",\"m\",\"e\"]")]
    [InlineData("Json", "42", "[\"4\",\"2\"]")]
    [InlineData(null, "\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "[\"acme-a\",\"acme-b\"]")]
    [InlineData(null, "\"ab\"", "[\"a\",\"b\"]")]
    public async Task Other_value_expression_types_are_read_as_Elsa_3_read_them(string? syntax, string json, string expected)
    {
        var result = await ConvertAsync(Bound(syntax, json));

        AssertCollection(result, expected);
    }

    /// <summary>Elsa 3 faulted on blank and non-array JSON text, and wrote any other number in its host's culture.</summary>
    [Theory]
    [InlineData("\"\"", "is blank")]
    [InlineData("\"{\\\"a\\\":1}\"", "could not read it as a JSON array")]
    [InlineData("2.5", "with a sign or a decimal separator")]
    [InlineData("100.0", "with a sign or a decimal separator")]
    [InlineData("-1", "with a sign or a decimal separator")]
    [InlineData("1e40", "too large for a decimal", DefinitionGuidance)]
    public async Task An_Object_expression_without_known_items_is_refused(string json, string reason, string guidance = "JSON array")
    {
        var result = await ConvertAsync(Bound("Object", json));

        AssertRefused(result, reason, guidance);
    }

    /// <summary>Elsa 3 read no input from these wrappers, and the loop faulted.</summary>
    [Theory]
    [InlineData("literal", "in a letter case Elsa 3 did not recognise")]
    [InlineData("LITERAL", "in a letter case Elsa 3 did not recognise")]
    [InlineData("object", "in a letter case Elsa 3 did not recognise")]
    [InlineData("json", "in a letter case Elsa 3 did not recognise")]
    public async Task An_expression_type_in_another_letter_case_is_refused(string syntax, string reason)
    {
        var result = await ConvertAsync(Bound(syntax, "\"[\\\"acme-a\\\"]\""));

        AssertRefused(result, reason, WrapperGuidance);
    }

    /// <summary>Elsa 3 read no input from a wrapper without these parts, and the loop faulted; it could not load a wrapper whose parts had the wrong JSON kind.</summary>
    [Theory]
    [InlineData("{\"expression\":{\"type\":\"Literal\",\"value\":\"[\\\"acme-a\\\"]\"}}", "has no typeName")]
    [InlineData("{\"expression\":{\"type\":\"JavaScript\",\"value\":\"return [\\\"acme-a\\\"];\"}}", "has no typeName")]
    [InlineData("{\"typeName\":\"Object\"}", "has no expression")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"value\":\"[\\\"acme-a\\\"]\"}}", "has no expression type")]
    // Elsa 3's designer could not open these, so the guidance points at the definition's JSON.
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":1,\"value\":\"[\\\"acme-a\\\"]\"}}", "which Elsa 3 could not load", DefinitionGuidance)]
    [InlineData("{\"typeName\":\"Object\",\"expression\":\"Literal\"}", "which Elsa 3 could not load", DefinitionGuidance)]
    public async Task A_wrapper_Elsa_3_read_no_input_from_is_refused(string json, string reason, string guidance = WrapperGuidance)
    {
        using var items = JsonDocument.Parse(json);

        var result = await ConvertAsync(items.RootElement.Clone());

        AssertRefused(result, reason, guidance);
    }

    /// <summary>Elsa 3 read a literal or Object expression without a value as no list, and the loop faulted. A null value is the null rule's; a missing one is refused the same way.</summary>
    [Theory]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\",\"value\":null}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Object\",\"value\":null}}")]
    [InlineData("{\"typeName\":\"Object\",\"expression\":{\"type\":\"Object\"}}")]
    // Elsa 3 checked only that the wrapper had a typeName, whatever its JSON kind, and faulted on the missing value.
    [InlineData("{\"typeName\":null,\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"typeName\":1,\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"typeName\":null,\"expression\":{\"type\":\"Literal\",\"value\":null}}")]
    public async Task A_value_expression_without_a_value_is_refused_as_null(string json)
    {
        using var items = JsonDocument.Parse(json);

        var result = await ConvertAsync(items.RootElement.Clone());

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.NullUnconvertible);
        Assert.EndsWith(".items", diagnostic.Path);
        Assert.Contains("'items'", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>Elsa 3 removed <c>_type</c> from a JSON value before it read it, and could not load an object with <c>_type</c> around a list.</summary>
    [Fact]
    public async Task Type_metadata_in_a_JSON_value_is_removed_as_Elsa_3_removed_it()
    {
        var result = await ConvertAsync(Bound("Literal", "[{\"_type\":\"Acme.Order\",\"id\":1,\"lines\":[{\"_type\":\"Acme.Line\"}]}]"));

        AssertCollection(result, "[{\"id\":1,\"lines\":[{}]}]");
    }

    [Theory]
    [InlineData("{\"_type\":\"Acme.List\",\"items\":[1]}")]
    [InlineData("[{\"_type\":\"Acme.List\",\"values\":[1]}]")]
    public async Task A_JSON_value_Elsa_3_could_not_load_is_refused(string json)
    {
        var literal = await ConvertAsync(Bound("Literal", json));
        using var bare = JsonDocument.Parse(json);
        var bareResult = await ConvertAsync(bare.RootElement.Clone());

        AssertRefused(literal, "which Elsa 3 could not load", DefinitionGuidance);
        // A bare JSON array is read the same way; a bare object is a typed wrapper, without a typeName here.
        if (bare.RootElement.ValueKind == JsonValueKind.Array)
            AssertRefused(bareResult, "which Elsa 3 could not load", DefinitionGuidance);
    }

    [Theory]
    [InlineData("[\"\\uD800\"]")]
    [InlineData("[{\"\\uD800\":1}]")]
    [InlineData("[{\"a\":{\"\\uDC00\":1}}]")]
    [InlineData("{\"$id\":\"1\",\"$values\":[{\"$id\":\"2\",\"\\uD800\":1}]}")]
    public async Task An_escaped_half_character_is_refused(string text)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertRefused(result, "half of a character");
    }

    // The binding as written: an escaped half character cannot pass through a serializer.
    private static JsonElement Binding(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement Bound(string? syntax, string json)
    {
        using var value = JsonDocument.Parse(json);
        return JsonSerializer.SerializeToElement(new { typeName = "Object", expression = new { type = syntax, value = value.RootElement } });
    }

    private static void AssertCollection(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string expected)
    {
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Path.EndsWith(".items", StringComparison.Ordinal));
        var collection = Collection(result);
        using var expectedDocument = JsonDocument.Parse(expected);
        Assert.True(JsonElement.DeepEquals(expectedDocument.RootElement, collection), collection.GetRawText());
    }

    private static JsonElement Collection(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result) =>
        Assert.IsType<JsonElement>(Input(Node(result.Value!.State, "loop"), "Collection").Value.Value);

    private static void AssertRefused(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string reason, string guidance = "JSON array")
    {
        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.EndsWith(".items", diagnostic.Path);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(guidance, diagnostic.Guidance, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(JsonElement items)
    {
        // A body that runs an activity on each pass; an empty one ran none.
        var body = Sequence("body", Activity("say", "Elsa.WriteLine", ("text", Literal("pass"))));
        var loop = Activity("loop", "Elsa.ForEach", ("items", items), ("body", Port(body)));
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertWithoutBodyAsync(JsonElement items, NoBody body)
    {
        var loop = body switch
        {
            NoBody.Missing => Activity("loop", "Elsa.ForEach", ("items", items)),
            NoBody.Null => Activity("loop", "Elsa.ForEach", ("items", items), ("body", Binding("null"))),
            // As Elsa 3.6.3 exported a ForEach whose Body port was never filled.
            NoBody.EmptyFlowchart => Activity("loop", "Elsa.ForEach", ("items", items), ("body", Binding(
                """{"id":"bodyflow","nodeId":"Workflow1:root:loop:bodyflow","type":"Elsa.Flowchart","version":1,"activities":[],"variables":[],"connections":[]}"""))),
            NoBody.EmptySequence => Activity("loop", "Elsa.ForEach", ("items", items), ("body", Port(Sequence("bodyseq")))),
            _ => throw new ArgumentOutOfRangeException(nameof(body), body, null),
        };
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));
    }
}

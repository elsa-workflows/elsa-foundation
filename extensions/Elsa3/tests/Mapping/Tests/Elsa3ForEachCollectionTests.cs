using System.Text.Json;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6010: a literal ForEach <c>Items</c> converts to the items Elsa 3.6.3 iterated, or is refused where Elsa 3 faulted
/// on every run or where Elsa 4 cannot hold an item. Each case's Elsa 3 outcome was replayed on Elsa 3.6.3 (elsa-core
/// <c>7eac7de6</c>) with the same literal.
/// </summary>
public sealed class Elsa3ForEachCollectionTests
{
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
    public async Task Reference_metadata_is_read_as_Elsa_3_read_it(string text, string expected)
    {
        var result = await ConvertAsync(Literal(text, "Object"));

        AssertCollection(result, expected);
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
    [InlineData(" [\"acme-a\"]", "could not read it as a JSON array")]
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

    private static void AssertCollection(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string expected)
    {
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Path.EndsWith(".items", StringComparison.Ordinal));
        var collection = Assert.IsType<JsonElement>(Input(Node(result.Value!.State, "loop"), "Collection").Value.Value);
        using var expectedDocument = JsonDocument.Parse(expected);
        Assert.True(JsonElement.DeepEquals(expectedDocument.RootElement, collection), collection.GetRawText());
    }

    private static void AssertRefused(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string reason)
    {
        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.EndsWith(".items", diagnostic.Path);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("JSON array", diagnostic.Guidance);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(JsonElement items)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", items), ("body", Port(Sequence("body"))));
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));
    }
}

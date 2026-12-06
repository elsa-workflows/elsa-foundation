using System.Text.Json;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

public sealed class Elsa3ForEachCollectionTests
{
    [Theory]
    [InlineData("[\"acme-a\",\"acme-b\"]")]
    [InlineData("[1,true,null,{\"items\":[2]}]")]
    [InlineData("[]")]
    public async Task Literal_collection_text_becomes_a_JSON_array(string text)
    {
        var result = await ConvertAsync(text);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var collection = Assert.IsType<JsonElement>(Input(Node(result.Value!.State, "loop"), "Collection").Value.Value);
        Assert.Equal(JsonValueKind.Array, collection.ValueKind);
        using var expected = JsonDocument.Parse(text);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, collection));
    }

    [Theory]
    [InlineData("missing bracket [")]
    [InlineData("{\"items\":[]}")]
    public async Task Non_array_literal_is_refused_at_the_input(string text)
    {
        var result = await ConvertAsync(text);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.EndsWith(".items", diagnostic.Path);
        Assert.Contains("JSON array", diagnostic.Guidance);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string text)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal(text, "Object")), ("body", Port(Sequence("body"))));
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(loop));
    }
}

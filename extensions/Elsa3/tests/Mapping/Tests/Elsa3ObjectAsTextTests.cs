using System.Text.Json;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6676: the text of an object. Elsa 3 handed a script a JSON object as a .NET JSON node, whose text is indented JSON;
/// in Elsa 4 it is a JavaScript object, whose text is "[object Object]". Which one a value was is known only when the
/// workflow runs, so a script that turns a value of an untyped or JSON type into text converts with a warning.
/// </summary>
public sealed class Elsa3ObjectAsTextTests
{
    [Theory]
    [InlineData("return 'Order: ' + getAcmeOrder();")]
    [InlineData("return getAcmeOrder() + ';' + 1;")]
    [InlineData("return 1 + getAcmeOrder() + ';';")]
    [InlineData("return `Order: ${getVariable('AcmeOrder')}`;")]
    [InlineData("return String(variables.AcmeOrder);")]
    [InlineData("return getAcmeOrder().toString();")]
    [InlineData("let text = 'Order: '; text += getAcmeOrder(); return text;")]
    public async Task Text_of_a_value_that_can_be_an_object_converts_with_a_warning(string script)
    {
        foreach (var type in new[] { "Object", "JsonObject", "System.Text.Json.JsonElement, System.Text.Json" })
        {
            var result = await ConvertAsync(script, type);

            Assert.True(result.Succeeded, Describe(result.Diagnostics));
            var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ObjectAsText);
            Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
            Assert.Contains("JSON.stringify", warning.Guidance, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("return 'Order: ' + getAcmeOrder();", "String")]
    [InlineData("return 'Order: ' + getAcmeOrder();", "Int32")]
    [InlineData("return 'Order: ' + getAcmeOrder().total;", "Object")]
    [InlineData("return 'Order: ' + JSON.stringify(getAcmeOrder());", "Object")]
    [InlineData("return getAcmeOrder() + 1;", "Object")]
    [InlineData("return getAcmeOrder();", "Object")]
    [InlineData("const tag = (parts, value) => value; return tag`${getAcmeOrder()}`;", "Object")]
    [InlineData("const String = value => value; return String(getAcmeOrder());", "Object")]
    public async Task Other_uses_convert_without_one(string script, string type)
    {
        var result = await ConvertAsync(script, type);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ObjectAsText);
    }

    [Theory]
    [InlineData("CurrentValue", true)]
    [InlineData("CurrentIndex", false)]
    public async Task A_loops_item_can_be_an_object_and_its_index_cannot(string variable, bool warned)
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("""[1,{"a":1}]""", "Object")));
        loop.AdditionalProperties["body"] = Port(Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", $"'Item ' + getVariable('{variable}')"))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", loop)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(warned, result.Diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ObjectAsText));
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string script, string type) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
            Sequence("root", Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", script)))),
            variables: [new Elsa3Variable { Id = "acme-order", Name = "AcmeOrder", TypeName = type }]));
}

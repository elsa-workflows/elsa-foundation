using System.Text.Json;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6310: an Elsa 3 HttpEndpoint's supported methods, saved as <c>String[]</c> or <c>List&lt;String&gt;</c> and held by a
/// literal or an Object expression, convert to Elsa 4's string list against the real activity catalog. Elsa 4 fixes the
/// methods when the workflow is published, so a computed list is refused with guidance.
/// </summary>
public sealed class Elsa3HttpEndpointMethodsTests
{
    [Theory]
    [InlineData("Literal", "String[]")]
    [InlineData("Literal", "List<String>")]
    [InlineData("Literal", null)]
    [InlineData("Object", "String[]")]
    [InlineData("Object", "List<String>")]
    public async Task One_method_converts_to_that_method(string expressionType, string? typeName)
    {
        var result = await ConvertAsync(Endpoint(expressionType, "[\" post \"]", typeName));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("[\"POST\"]", Text(Input(Node(result.Value!.State, "endpoint"), "SupportedMethods")));
    }

    [Theory]
    [InlineData("Literal", "String[]")]
    [InlineData("Object", "String[]")]
    [InlineData("Object", "List<String>")]
    public async Task Several_methods_convert_to_the_same_list(string expressionType, string typeName)
    {
        var result = await ConvertAsync(Endpoint(expressionType, "[\"GET\",\"post\",\"get\"]", typeName));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("[\"GET\",\"POST\"]", Text(Input(Node(result.Value!.State, "endpoint"), "SupportedMethods")));
    }

    [Theory]
    [InlineData("JavaScript", "return ['POST'];")]
    [InlineData("Liquid", "{{ Variables.Methods }}")]
    public async Task A_computed_list_is_refused_with_guidance(string expressionType, string script)
    {
        var result = await ConvertAsync(Endpoint(expressionType, script, "String[]"));

        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("fixed list", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("[\"POST\"]", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
    }

    [Theory]
    [InlineData("Literal", "[]")]
    [InlineData("Object", "[]")]
    [InlineData("Literal", "[\" \"]")]
    [InlineData("Literal", "POST")]
    [InlineData("Object", "{\"method\":\"POST\"}")]
    [InlineData("Literal", "[1]")]
    public async Task A_list_that_names_no_method_is_refused(string expressionType, string value)
    {
        var result = await ConvertAsync(Endpoint(expressionType, value, "String[]"));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    [Theory]
    [InlineData("Literal", "")]
    [InlineData("Literal", "null")]
    [InlineData("Object", " ")]
    public async Task A_blank_list_is_left_unbound_so_both_route_GET(string expressionType, string value)
    {
        var result = await ConvertAsync(Endpoint(expressionType, value, "String[]"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Node(result.Value!.State, "endpoint").Inputs, input => input.ReferenceKey == "SupportedMethods");
    }

    private static Elsa3Activity Endpoint(string expressionType, string value, string? typeName)
    {
        var methods = typeName is null
            ? JsonSerializer.SerializeToElement(new { expression = new { type = expressionType, value } })
            : expressionType == "Literal" ? Literal(value, typeName) : Expression(expressionType, value, typeName);
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint", ("path", Literal("/orders")), ("supportedMethods", methods));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return Sequence("root", endpoint);
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity root) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));
}

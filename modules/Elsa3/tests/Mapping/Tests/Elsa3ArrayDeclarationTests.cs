using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6310: an Elsa 3 value declared with array syntax (<c>String[]</c>, <c>Object[]</c>) is a JSON array, as a list of the
/// same element is, so it binds an Elsa 4 list or dynamic member when the elements match. Against the real catalog.
/// </summary>
public sealed class Elsa3ArrayDeclarationTests
{
    [Theory]
    [InlineData("Literal", "[1,2]")]
    [InlineData("Object", "[1,2]")]
    [InlineData("JavaScript", "return [1, 2];")]
    public async Task A_ForEach_collection_declared_as_an_object_array_converts(string expressionType, string value)
    {
        var items = expressionType == "Literal" ? Literal(value, "Object[]") : Expression(expressionType, value, "Object[]");

        var result = await ConvertAsync(Sequence("root", Activity("loop", "Elsa.ForEach", ("items", items))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(Node(result.Value!.State, "loop").Inputs, input => input.ReferenceKey == "Collection");
    }

    [Fact]
    public async Task A_computed_string_array_binds_a_mid_flow_endpoints_method_list()
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint",
            ("path", Literal("/orders")), ("supportedMethods", Expression("JavaScript", "return ['POST'];", "String[]")));

        var result = await ConvertAsync(Sequence("root", endpoint));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(Node(result.Value!.State, "endpoint").Inputs, input => input.ReferenceKey == "SupportedMethods");
    }

    [Fact]
    public async Task An_array_of_another_element_is_refused_with_the_full_types()
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint",
            ("path", Literal("/orders")), ("supportedMethods", Expression("JavaScript", "return [1];", "Int32[]")));

        var result = await ConvertAsync(Sequence("root", endpoint));

        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
        Assert.Contains("is declared as type 'Int32[]' in the Elsa 3 workflow, but the Elsa 4 activity takes type 'List<String>' for it", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_string_array_literal_is_not_parsed_into_a_scalar_member()
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint",
            ("path", Literal("/orders")), ("requestTimeout", Literal("00:00:05", "String[]")));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };

        var result = await ConvertAsync(Sequence("root", endpoint));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity root) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));
}

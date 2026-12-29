using System.Text.Json;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Mapping.Services;
using Elsa.Workflows.Design.Core.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6419, #6424: an Elsa 3 Send HTTP Request whose Url is computed returns the address as text, declared <c>Uri</c>,
/// <c>String</c>, in any letter case, or no particular type. The expression declares the Elsa 4 member's own type, so publication accepts it and Elsa 4 turns the
/// text into the URI at run time, as Elsa 3 did. Against the real catalog.
/// </summary>
public sealed class Elsa3HttpRequestUrlTests
{
    // The catalog alias of SendHttpRequest.Url; publication requires a portable expression to declare it verbatim.
    private const string UrlType = "System.Uri";

    [Theory]
    [InlineData("Elsa.SendHttpRequest", "Uri")]
    [InlineData("Elsa.SendHttpRequest", "String")]
    [InlineData("Elsa.SendHttpRequest", "string")]
    [InlineData("Elsa.SendHttpRequest", "Object")]
    [InlineData("Elsa.SendHttpRequest", "System.Object")]
    [InlineData("Elsa.FlowSendHttpRequest", "Uri")]
    [InlineData("Elsa.FlowSendHttpRequest", "String")]
    [InlineData("Elsa.FlowSendHttpRequest", "Object")]
    public async Task A_computed_url_declares_the_members_uri_type(string activityType, string typeName)
    {
        var call = Activity("call", activityType,
            ("url", Expression("JavaScript", "return 'https://api.acme.example/orders/' + 7;", typeName)));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", call)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(UrlType, ResultTypeAlias(Input(Node(result.Value!.State, "call"), "Url")));
    }

    [Fact]
    public async Task A_computed_url_declared_as_another_type_is_still_refused()
    {
        var call = Activity("call", "Elsa.SendHttpRequest", ("url", Expression("JavaScript", "return 7;", "Int32")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", call)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
    }

    private static string? ResultTypeAlias(ArgumentState argument) =>
        Assert.IsType<JsonElement>(argument.Value.Value).GetProperty("resultType").GetProperty("alias").GetString();
}

using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Issue #6311: Elsa 3 JavaScript that used .NET <c>System.Guid</c> converts where an Elsa 4 built-in gives the same value,
/// and is refused, with guidance naming the built-ins, where it does not.
/// </summary>
public sealed class Elsa3JavaScriptGuidConversionTests
{
    private const string Guid36 = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$";

    [Theory]
    [InlineData("Guid.NewGuid()", "newGuid()")]
    [InlineData("Guid.newGuid()", "newGuid()")]
    [InlineData("'id-' + Guid.NewGuid()", "'id-' + newGuid()")]
    [InlineData("Guid.NewGuid().toString()", "newGuidString()")]
    [InlineData("Guid.NewGuid().ToString()", "newGuidString()")]
    [InlineData("Guid.NewGuid().ToString('D')", "newGuidString()")]
    [InlineData("Guid.NewGuid().ToString('d')", "newGuidString()")]
    [InlineData("Guid.NewGuid().ToString('')", "newGuidString()")]
    [InlineData("Guid.NewGuid().ToString(\"N\")", "newGuidString().replaceAll('-', '')")]
    [InlineData("Guid.newGuid().toString('n')", "newGuidString().replaceAll('-', '')")]
    [InlineData("Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')", "parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')")]
    [InlineData("Guid.parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').toString()", "parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF').toString()")]
    public async Task A_guid_use_an_elsa4_built_in_gives_the_same_converts(string expression, string converted)
    {
        var result = await ConvertAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity != Elsa3MigrationDiagnosticSeverity.Info);
        var source = ReadExpression(result).Source;
        Assert.Contains(converted, source, StringComparison.Ordinal);
        Assert.DoesNotContain("Guid.", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_converted_guid_uses_return_elsa3s_text()
    {
        Assert.Matches(Guid36, (await EvaluateAsync("Guid.NewGuid()")).GetString());
        Assert.Matches(Guid36, (await EvaluateAsync("Guid.NewGuid().ToString('D')")).GetString());
        Assert.Matches("^[0-9a-f]{32}$", (await EvaluateAsync("Guid.NewGuid().ToString('N')")).GetString());
        Assert.Equal("6f9619ff-8b86-d011-b42d-00cf4fc964ff",
            (await EvaluateAsync("Guid.Parse('{6F9619FF-8B86-D011-B42D-00CF4FC964FF}')")).GetString());
    }

    /// <summary>A use of the .NET Guid object itself is refused as Elsa 3's newGuid() and parseGuid() are (spec 1223 FR-016).</summary>
    [Theory]
    [InlineData("Guid.NewGuid().ToByteArray()")]
    [InlineData("(function () { const g = Guid.NewGuid(); return g.ToString('N'); })()")]
    [InlineData("Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').ToString('N')")]
    public async Task A_use_of_the_dotnet_guid_object_is_refused_as_dotnet_usage(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.DotNetMemberUsage, refusal.Code);
    }

    [Theory]
    [InlineData("Guid.NewGuid().ToString('B')")]
    [InlineData("Guid.NewGuid().ToString('X')")]
    [InlineData("(function (f) { return Guid.NewGuid().ToString(f); })('N')")]
    [InlineData("Guid.NewGuid().ToString('N', null)")]
    [InlineData("Guid.Empty")]
    [InlineData("Guid.TryParse('x', null)")]
    [InlineData("Guid.NewGuid(1)")]
    [InlineData("new Guid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')")]
    public async Task Another_guid_format_or_member_is_refused_naming_the_built_ins(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.ForbiddenCapability, refusal.Code);
        Assert.Contains("'Guid'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("newGuid()", refusal.Guidance, StringComparison.Ordinal);
        Assert.Contains("parseGuid(text)", refusal.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(function () { function newGuidString() { return 'x'; } return Guid.NewGuid().ToString('N') + newGuidString(); })()")]
    [InlineData("(function () { var newGuid = 1; return Guid.NewGuid() + newGuid; })()")]
    [InlineData("(function () { var parseGuid = 1; return Guid.Parse('x') + parseGuid; })()")]
    public async Task A_script_declaring_the_built_in_name_is_ambiguous(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    [Fact]
    public async Task A_script_declaring_guid_itself_keeps_its_own()
    {
        var result = await ConvertAsync("(function (Guid) { return Guid.NewGuid(); })({ NewGuid: function () { return 'x'; } })");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("Guid.NewGuid()", ReadExpression(result).Source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_javascript_script_converts_the_same()
    {
        var result = await ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root",
                Activity("script", "Elsa.RunJavaScript", ("script", Literal("return Guid.NewGuid().ToString('N');"))))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var script = Input(Node(result.Value!.State, "script"), "script").Value.Value?.ToString() ?? string.Empty;
        Assert.Contains("newGuidString().replaceAll('-', '')", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Guid.", script, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(string expression) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", expression))))));

    private static async Task<JsonElement> EvaluateAsync(string expression)
    {
        var result = await ConvertAsync(expression);
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        return await PortableJavaScript.EvaluateAsync(ReadExpression(result));
    }

    private static ExpressionDefinition ReadExpression(Elsa3MigrationResult<Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "text");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }

    private static string Describe(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
}

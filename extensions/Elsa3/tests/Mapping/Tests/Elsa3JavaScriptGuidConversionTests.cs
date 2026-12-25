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
    [InlineData("`id-${Guid.NewGuid()}`", "`id-${newGuid()}`")]
    [InlineData("(function () { var s = 'id-'; s += Guid.NewGuid(); return s; })()", "s += newGuid()")]
    [InlineData("var id = Guid.NewGuid().ToString('N'); id.length", "var id = newGuidString().replaceAll('-', '')")]
    [InlineData("(function () { var g = Guid.NewGuid().toString(); return g.toUpperCase(); })()", "var g = newGuidString()")]
    [InlineData("Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')", "parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')")]
    [InlineData("'x' + Guid.Parse(getVariable('Id'))", "'x' + parseGuid(`${variables.Id}`)")]
    [InlineData("Guid.Parse(getVariable('Id')).ToString('N')", "`${parseGuid(`${variables.Id}`)}`.replaceAll('-', '')")]
    [InlineData("'x' + Guid.parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')", "'x' + parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')")]
    [InlineData("Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').ToString()", "`${parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')}`")]
    [InlineData("Guid.parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').toString('N')", "`${parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')}`.replaceAll('-', '')")]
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
        Assert.Equal("6f9619ff8b86d011b42d00cf4fc964ff",
            (await EvaluateAsync("Guid.Parse('{6F9619FF-8B86-D011-B42D-00CF4FC964FF}').ToString('N')")).GetString());
        Assert.Equal("x6f9619ff-8b86-d011-b42d-00cf4fc964ff",
            (await EvaluateAsync("'x' + Guid.Parse({ toString: function () { return '6F9619FF-8B86-D011-B42D-00CF4FC964FF'; } })")).GetString());
        Assert.Equal("6f9619ff8b86d011b42d00cf4fc964ff",
            (await EvaluateAsync("Guid.Parse(['6F9619FF-8B86-D011-B42D-00CF4FC964FF']).ToString('N')")).GetString());
        Assert.Equal("6F9619FF-8B86-D011-B42D-00CF4FC964FF",
            (await EvaluateAsync("(function () { var g = Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').toString(); return g.toUpperCase(); })()")).GetString());
    }

    /// <summary>
    /// #6411: a GUID kept in a local name or handed to a function called at once is followed, so its formatting converts,
    /// whichever of Elsa 3's own functions or <c>System.Guid</c> it came from.
    /// </summary>
    [Theory]
    [InlineData("(function () { var g = CREATED; return g.toString('N'); })()")]
    [InlineData("(function () { const g = CREATED; return g.ToString('n'); })()")]
    [InlineData("(function () { let g; g = CREATED; return g.toString('N'); })()")]
    [InlineData("(function () { var g = CREATED; var h = g; return h.toString('N'); })()")]
    [InlineData("(function (g) { return g.toString('N'); })(CREATED)")]
    [InlineData("((x, g) => g.toString('N'))(1, CREATED)")]
    [InlineData("(function () { var g = CREATED; return g ? (g).toString('N') : ''; })()")]
    [InlineData("(CREATED).toString('N')")]
    public async Task A_followed_guid_keeps_elsa3s_format(string expression)
    {
        foreach (var created in new[] { "parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')", "Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')" })
            Assert.Equal("6f9619ff8b86d011b42d00cf4fc964ff", (await EvaluateAsync(expression.Replace("CREATED", created, StringComparison.Ordinal))).GetString());
        foreach (var created in new[] { "newGuid()", "Guid.NewGuid()" })
            Assert.Matches("^[0-9a-f]{32}$", (await EvaluateAsync(expression.Replace("CREATED", created, StringComparison.Ordinal))).GetString());
    }

    [Theory]
    [InlineData("(function () { var g = CREATED; return g.toString(); })()")]
    [InlineData("(function () { const g = CREATED; return g.ToString('D'); })()")]
    [InlineData("(function (g) { return '' + g; })(CREATED)")]
    [InlineData("(function (g) { return `${g}`; })(CREATED)")]
    public async Task A_followed_guid_keeps_its_36_character_text(string expression)
    {
        foreach (var created in new[] { "parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')", "Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')" })
            Assert.Equal("6f9619ff-8b86-d011-b42d-00cf4fc964ff", (await EvaluateAsync(expression.Replace("CREATED", created, StringComparison.Ordinal))).GetString());
    }

    /// <summary>#6411: the Flow Decision condition that silently took the other branch.</summary>
    [Theory]
    [InlineData("6f9619ff8b86d011b42d00cf4fc964ff", true)]
    [InlineData("00000000000000000000000000000000", false)]
    public async Task A_comparison_with_a_formatted_guid_keeps_its_branch(string expected, bool matches)
    {
        var value = await EvaluateAsync($"(function () {{ var g = parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF'); return g.toString('N'); }})() === '{expected}'");

        Assert.Equal(matches, value.GetBoolean());
    }

    /// <summary>#6411: Elsa 3's own functions gave the same .NET Guid, so a use that would now give another result is refused.</summary>
    [Theory]
    [InlineData("(function () { function hex(g) { return g.toString('N'); } return hex(newGuid()); })()")]
    [InlineData("(function () { return newGuid(); })().toString('N')")]
    [InlineData("(function () { var o = { id: newGuid() }; return o.id.toString('N'); })()")]
    [InlineData("(function () { var g = newGuid(); g = parseInt('7'); return g.toString('N'); })()")]
    [InlineData("(function () { var g = newGuid(); return g.toString('B'); })()")]
    [InlineData("(function () { function matches(g) { return g === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'; } return matches(parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF')); })()")]
    [InlineData("(function () { const isText = g => typeof g === 'string'; return isText(newGuid()); })()")]
    [InlineData("(function () { return parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF'); })() === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'")]
    [InlineData("(function () { var o = { id: newGuid() }; return o.id === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'; })()")]
    [InlineData("(function () { var o = {}; o.id = newGuid(); return typeof o.id; })()")]
    [InlineData("(function () { var { id } = { id: newGuid() }; return typeof id; })()")]
    [InlineData("[newGuid()][0] === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'")]
    [InlineData("(function () { var tools = { matches(g) { return g === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'; } }; return tools.matches(newGuid()); })()")]
    [InlineData("(function () { function kind(g) { switch (g) { case '6f9619ff-8b86-d011-b42d-00cf4fc964ff': return 1; } return 2; } return kind(newGuid()); })()")]
    [InlineData("(function () { var g = newGuid(); return g.length; })()")]
    [InlineData("(function (g) { return g.toByteArray(); })(newGuid())")]
    [InlineData("parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF') === '6f9619ff-8b86-d011-b42d-00cf4fc964ff'")]
    public async Task A_dotnet_use_of_a_guid_that_cannot_be_followed_is_refused(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.DotNetMemberUsage, refusal.Code);
        Assert.Contains("ToString('N')", refusal.Guidance, StringComparison.Ordinal);
    }

    /// <summary>Elsa 4's text gives what Elsa 3's Guid gave once it left the script, so nothing needs to be followed.</summary>
    [Theory]
    [InlineData("({ id: newGuid() })")]
    [InlineData("(function () { var o = { id: newGuid(), kind: 'a' }; return o.kind === 'a' ? o : null; })()")]
    [InlineData("(function () { function wrap(g) { return { id: g }; } return wrap(newGuid()); })()")]
    [InlineData("(function () { var kind = 'a'; return kind === 'a' ? [newGuid()] : []; })()")]
    [InlineData("(function () { function matches(x) { return x === 'a'; } return matches('a') ? [newGuid()] : []; })()")]
    [InlineData("(function () { function known(x) { return x !== null && undefined !== x; } return known(newGuid()) ? [newGuid()] : []; })()")]
    [InlineData("(function () { function kind(x) { switch (x) { case 'a': return 1; default: return 2; } } return [kind(newGuid()), newGuid()]; })()")]
    [InlineData("(function () { var note = JSON.stringify(1); if (note === 'x') { return null; } return newGuid(); })()")]
    [InlineData("(function () { var g = newGuid(); return { id: g, size: (255).toString(16) }; })()")]
    [InlineData("(function (g) { return [g]; })(parseGuid('6F9619FF-8B86-D011-B42D-00CF4FC964FF'))")]
    [InlineData("(function () { var g = newGuid(); return g == '6f9619ff-8b86-d011-b42d-00cf4fc964ff'; })()")]
    public async Task A_guid_that_leaves_the_script_as_data_converts_as_written(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(expression, ReadExpression(result).Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Guid kept as a value the conversion cannot follow is refused: Jint ran a later use such as g.toString('N') on the
    /// .NET Guid, which the Elsa 4 text cannot reproduce.
    /// </summary>
    [Theory]
    [InlineData("(function () { var g = Guid.NewGuid(); return g; })()")]
    [InlineData("(function () { var g = Guid.NewGuid(); return g.toByteArray(); })()")]
    [InlineData("(function () { const g = Guid.NewGuid(); return g.toString('B'); })()")]
    [InlineData("(function () { var g = Guid.NewGuid(); g = 1; return g.toString('N'); })()")]
    [InlineData("Guid.NewGuid().ToByteArray()")]
    [InlineData("[Guid.NewGuid()]")]
    [InlineData("({ id: Guid.NewGuid() })")]
    [InlineData("Guid.NewGuid() === 'x'")]
    [InlineData("(function () { return Guid.NewGuid(); })()")]
    [InlineData("(() => { return Guid.NewGuid(); })().toString('N')")]
    [InlineData("const f = () => { return Guid.NewGuid(); }; f().toString('N')")]
    [InlineData("String(Guid.NewGuid())")]
    [InlineData("(function () { function tag(s, g) { return g.toString('N'); } return tag`${Guid.NewGuid()}`; })()")]
    [InlineData("(function () { function tag(s, g) { return g.toString('N'); } return tag`x${Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF')}`; })()")]
    public async Task A_guid_kept_as_a_value_is_refused(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.ForbiddenCapability, refusal.Code);
        Assert.Contains("'Guid'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("ToString('N')", refusal.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Guid.NewGuid().ToString('B')")]
    [InlineData("Guid.NewGuid().ToString('X')")]
    [InlineData("Guid.Parse('6F9619FF-8B86-D011-B42D-00CF4FC964FF').ToString('B')")]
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
        Assert.Contains("parseGuid(text)", refusal.Guidance, StringComparison.Ordinal);
        Assert.Contains("newGuidString()", refusal.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(function () { function newGuidString() { return 'x'; } return Guid.NewGuid().ToString('N') + newGuidString(); })()")]
    [InlineData("(function () { var newGuid = 1; return Guid.NewGuid() + newGuid; })()")]
    [InlineData("(function () { var parseGuid = 1; return Guid.Parse('x') + parseGuid; })()")]
    [InlineData("(function () { var parseGuid = 1; return Guid.Parse('x').ToString('N') + parseGuid; })()")]
    public async Task A_script_declaring_the_built_in_name_is_ambiguous(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    /// <summary>A Guid use that converts is not also refused as .NET usage when the script fails for another reason.</summary>
    [Theory]
    [InlineData("if (true) { Guid.NewGuid() } else { 'x' }", "VF-IMP-006")]
    [InlineData("if (true) { 'a' + Guid.NewGuid().ToString('N') } else { 'x' }", "VF-IMP-006")]
    [InlineData("{ let newGuid = 1; 'a' + Guid.NewGuid() }", "VF-IMP-002")]
    public async Task A_converting_guid_use_is_not_refused_again_when_the_script_fails_otherwise(string expression, string code)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == code);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>A .NET use of a converted Guid call's result is refused whether or not the script also fails otherwise.</summary>
    [Theory]
    [InlineData("Guid.NewGuid().ToString().Substring(0, 8)")]
    [InlineData("if (true) { Guid.NewGuid().ToString().Substring(0, 8) } else { 'x' }")]
    [InlineData("if (true) { (function () { const g = Guid.NewGuid().ToString(); return g.Substring(0, 8); })() } else { 'x' }")]
    [InlineData("'id-' + Guid.NewGuid() + (function (Guid) { return Guid.ToByteArray(); })(1)")]
    public async Task A_dotnet_use_of_a_converted_guid_result_is_still_refused(string expression)
    {
        var result = await ConvertAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>The template wrap of Guid.Parse's argument encloses the argument's own conversion at the same offset.</summary>
    [Fact]
    public async Task The_parse_argument_wrap_encloses_an_inner_conversion()
    {
        var result = await ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("node", "Elsa.WriteHttpResponse",
                ("content", Expression("JavaScript", "'x' + Guid.Parse(new Date().getHours())", "Object"))))),
            feature: new Elsa3MappingFeature { DateInterpretation = Elsa3DateInterpretation.SourceTimeZone, SourceTimeZone = "Europe/Amsterdam" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("parseGuid(`${__elsa3Tz.call(", ReadExpression(result).Source, StringComparison.Ordinal);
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
            ConversionServices.Definition(Sequence("root", Activity("node", "Elsa.WriteHttpResponse", ("content", Expression("JavaScript", expression, "Object")))),
                variables: [new Elsa3Variable { Id = "v", Name = "Id", TypeName = "String" }]));

    private static async Task<JsonElement> EvaluateAsync(string expression)
    {
        var result = await ConvertAsync(expression);
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        return await PortableJavaScript.EvaluateAsync(ReadExpression(result));
    }

    private static ExpressionDefinition ReadExpression(Elsa3MigrationResult<Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "Body");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }

    private static string Describe(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));
}

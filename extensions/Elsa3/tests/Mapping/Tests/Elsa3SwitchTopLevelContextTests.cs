using System.Text.Json;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6435: a case condition ran in Elsa 3 as a script, where a top-level <c>arguments</c> threw and <c>this</c> was the
/// script engine's global object. Every mode refuses both, whatever function the conversion puts the condition in.
/// </summary>
public sealed class Elsa3SwitchTopLevelContextTests
{
    public static TheoryData<string, string, string> TopLevelUses()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var type in new[] { "Elsa.Switch", "Elsa.FlowSwitch" })
        foreach (var mode in new[] { "MatchFirst", "MatchAny" })
        foreach (var condition in new[]
                 {
                     "arguments.length == 0", "var n = arguments.length;\nreturn n == 0;",
                     "typeof this === 'object'", "var self = this;\nreturn typeof self === 'object';"
                 })
            data.Add(type, mode, condition);
        return data;
    }

    [Theory]
    [MemberData(nameof(TopLevelUses))]
    public async Task A_condition_that_uses_this_or_arguments_outside_a_function_is_refused(string type, string mode, string condition)
    {
        var result = await ConvertAsync(type, mode, condition);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError && diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
    }

    [Theory]
    [InlineData("Elsa.Switch")]
    [InlineData("Elsa.FlowSwitch")]
    public async Task A_function_of_the_condition_keeps_its_own_arguments(string type)
    {
        var result = await ConvertAsync(type, "MatchFirst", "(function () { return arguments.length == 2; })(1, 2)");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var value = Input(Node(result.Value!.State, "switch"), "Value");
        Assert.Equal("first", (await PortableJavaScript.EvaluateAsync(
            JsonSerializer.SerializeToElement(value.Value.Value).Deserialize<Elsa.Expressions.Core.Models.ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!)).GetString());
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string type, string mode, string condition)
    {
        var @switch = Activity("switch", type, ("mode", Literal(mode)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new[]
        {
            new { label = "first", condition = new { type = "JavaScript", value = condition } },
            new { label = "second", condition = new { type = "JavaScript", value = "true" } }
        });
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));
    }
}

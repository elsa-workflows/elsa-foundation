using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Elsa 3 converted what a script returned to the type of the input it was bound to; Elsa 4 takes only a value of the
/// matching kind. A script that visibly returns another kind, or a value of any kind, gets Elsa 3's conversion.
/// </summary>
public sealed class Elsa3ScriptIntoTypedInputConversionTests
{
    [Theory]
    [InlineData("Elsa.For", "7", "7")]
    [InlineData("Elsa.ForEach", "\"text\"", "text")]
    [InlineData("Elsa.ForEach", "{\"a\":1}", "{\"a\":1}")]
    [InlineData("Elsa.ForEach", "null", null)]
    public async Task A_loops_current_value_reaches_a_text_input_as_text(string loopType, string current, string? expected)
    {
        var loop = loopType == "Elsa.For"
            ? Activity("loop", loopType, ("start", Literal("1", "Int32")), ("end", Literal("3", "Int32")))
            : Activity("loop", loopType, ("items", Literal("[1]", "Object")));
        loop.AdditionalProperties["currentValue"] = Captured("current");
        loop.AdditionalProperties["body"] = Port(Write("return getCurrent();"));

        Assert.Equal(expected, (await EvaluateAsync(await ConvertAsync(loop, "Object"), current)).GetString());
    }

    [Theory]
    [InlineData("Int32", "getCurrent()", "5", "5")]
    [InlineData("Int32", "if (getCurrent() > 9) { return 'many'; }\nreturn getCurrent();", "5", "5")]
    [InlineData("Boolean", "getCurrent()", "true", "True")]
    [InlineData("Object", "getCurrent() || 'none'", "0", "none")]
    [InlineData("Object", "getCurrent() || 'none'", "12.5", "12.5")]
    [InlineData("Int32", "getCurrent() + 1", "5", "6")]
    [InlineData("Int32", "1, getCurrent()", "5", "5")]
    public async Task What_a_variable_holds_reaches_a_text_input_as_text(string type, string script, string value, string expected) =>
        Assert.Equal(expected, (await EvaluateAsync(await ConvertAsync(Write(script), type), value)).GetString());

    [Theory]
    [InlineData("5", "Int32", "End", "5")]
    [InlineData("'5'", "Int32", "End", "5")]
    [InlineData("5 / 2", "Int32", "End", "2")]
    public async Task A_script_into_a_number_input_gives_the_number_Elsa_3_gave(string script, string type, string input, string expected)
    {
        var loop = Activity("node", "Elsa.For", ("start", Literal("1", "Int32")), ("end", Expression("JavaScript", script, type)));

        var expression = Script(await ConvertAsync(loop, "Object"), input);

        Assert.Equal(expected, (await PortableJavaScript.EvaluateAsync(expression)).GetRawText());
    }

    [Theory]
    [InlineData("String", "getCurrent()", "variables.Current")]
    [InlineData("Object", "'Total: ' + getCurrent()", "'Total: ' + variables.Current")]
    [InlineData("Object", "getCurrent().name", "variables.Current.name")]
    public async Task A_script_that_shows_text_or_no_kind_stays_as_it_is(string type, string script, string expected) =>
        Assert.Equal(expected, Script(await ConvertAsync(Write(script), type), "text").Source);

    [Fact]
    public async Task A_value_Elsa_3_could_not_convert_fails_and_names_the_input()
    {
        var loop = Activity("node", "Elsa.For", ("start", Literal("1", "Int32")), ("end", Expression("JavaScript", "'acme'", "Int32")));
        var expression = Script(await ConvertAsync(loop, "Object"), "End");

        var failure = await Assert.ThrowsAnyAsync<Exception>(async () => await PortableJavaScript.EvaluateAsync(expression));

        Assert.Contains("The value for input 'end' cannot be converted to Int32.", failure.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static Elsa3Activity Write(string script) => Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", script)));

    private static async Task<WorkflowDefinitionState> ConvertAsync(Elsa3Activity step, string variableType)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
            Sequence("root", step), variables: [new Elsa3Variable { Id = "current", Name = "Current", TypeName = variableType }]));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        return result.Value!.State;
    }

    private static async Task<JsonElement> EvaluateAsync(WorkflowDefinitionState state, string value)
    {
        var script = Script(state, "text");
        return await PortableJavaScript.EvaluateAsync(script, script.Parameters.Keys.ToDictionary(name => name, _ => JsonElement.Parse(value)));
    }

    private static ExpressionDefinition Script(WorkflowDefinitionState state, string input) =>
        Assert.IsType<JsonElement>(Input(Node(state, "node"), input).Value.Value).Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
}

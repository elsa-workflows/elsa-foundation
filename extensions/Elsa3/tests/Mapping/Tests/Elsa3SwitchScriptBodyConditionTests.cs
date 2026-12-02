using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6318: a Switch case condition written as a script body. Elsa 3 ran every JavaScript expression as a script whose
/// value was its top-level <c>return</c> or its last expression, so such a condition converts and selects the cases
/// Elsa 3 selected.
/// </summary>
public sealed class Elsa3SwitchScriptBodyConditionTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [Theory]
    // A lone return, with and without its terminator or a trailing comment.
    [InlineData("return 'fault' == \"fault\"", "Fault")]
    [InlineData("return 'fault' == 'fault'; // the mode", "Fault")]
    [InlineData("return 'ok' == 'fault'", "Log")]
    // Several statements ending in a return, and ending in the value itself.
    [InlineData("var mode = 'fault';\nreturn mode == 'fault';", "Fault")]
    [InlineData("var mode = 'fault';\nmode == 'fault'", "Fault")]
    [InlineData("var mode = 'ok';\nmode == 'fault' // not this one", "Log")]
    // An early return, and a return of nothing.
    [InlineData("if (1 > 0) return true;\nreturn false;", "Fault")]
    [InlineData("return;", "Log")]
    public async Task A_script_body_condition_selects_the_case_Elsa_3_selected(string condition, string expected)
    {
        var result = await ConvertAsync("MatchFirst", ("Fault", condition), ("Log", "return true"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "switch");
        Assert.Equal(["Fault", "Log"], node.Structure!.Payload.GetProperty("cases").EnumerateArray().Select(item => item.GetProperty("match").GetString()));
        Assert.Equal(expected, (await EvaluateAsync(Input(node, "Value"))).GetString());
    }

    [Fact]
    public async Task A_lone_return_reads_as_the_expression_it_returns()
    {
        var result = await ConvertAsync("MatchFirst", ("Fault", "return 1 + 1 == 2;"));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("if ((1 + 1 == 2)) { return \"Fault\"; }", Source(Input(Node(result.Value!.State, "switch"), "Value")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var a = 2;\nreturn a > 1;", true)]
    [InlineData("var a = 0;\na > 1", false)]
    public async Task A_MatchAny_case_takes_a_script_body_condition(string condition, bool expected)
    {
        var result = await ConvertAsync("MatchAny", ("Fault", condition));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var @case = Assert.Single(Node(result.Value!.State, "switch").Structure!.Payload.GetProperty("cases").EnumerateArray());
        Assert.Equal(expected, (await EvaluateAsync(@case.GetProperty("condition").Deserialize<ArgumentState>(Web)!)).GetBoolean());
    }

    [Theory]
    [InlineData("'MatchFirst'", true, false)]
    [InlineData("'MatchAny'", true, true)]
    public async Task A_JavaScript_mode_combines_script_body_conditions(string mode, bool first, bool second)
    {
        var @switch = Switch(("First", "var a = 2;\nreturn a > 1;"), ("Second", "return true"));
        @switch.AdditionalProperties["mode"] = Expression("JavaScript", mode, "Elsa.Workflows.SwitchMode, Elsa.Workflows.Core");

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var cases = Node(result.Value!.State, "switch").Structure!.Payload.GetProperty("cases").EnumerateArray().ToArray();
        var taken = new List<bool>();
        foreach (var @case in cases)
            taken.Add((await EvaluateAsync(@case.GetProperty("condition").Deserialize<ArgumentState>(Web)!)).GetBoolean());
        Assert.Equal([first, second], taken);
    }

    /// <summary>The issue's own shape: the body reads a workflow variable, so the expression rewriter converts the read inside it.</summary>
    [Theory]
    [InlineData("MatchFirst", "return getMode() == \"fault\"", "fault", true)]
    [InlineData("MatchFirst", "return getMode() == \"fault\"", "ok", false)]
    [InlineData("MatchFirst", "var mode = getMode();\nmode == 'fault'", "fault", true)]
    [InlineData("MatchFirst", "var mode = getMode();\nreturn mode == 'fault';", "ok", false)]
    [InlineData("MatchAny", "var mode = getMode();\nreturn mode == 'fault';", "fault", true)]
    [InlineData("MatchAny", "var mode = getMode();\nmode == 'fault'", "ok", false)]
    [InlineData("'MatchFirst'", "var mode = getMode();\nreturn mode == 'fault';", "fault", true)]
    [InlineData("'MatchAny'", "var mode = getMode();\nmode == 'fault'", "ok", false)]
    public async Task A_script_body_condition_reads_a_workflow_variable(string mode, string condition, string value, bool taken)
    {
        var @switch = Switch(("Fault", condition));
        @switch.AdditionalProperties["mode"] = mode.StartsWith('\'')
            ? Expression("JavaScript", mode, "Elsa.Workflows.SwitchMode, Elsa.Workflows.Core")
            : Literal(mode);
        var variables = new Dictionary<string, JsonElement> { ["Mode"] = JsonSerializer.SerializeToElement(value) };

        var result = await ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", @switch), variables: [new Elsa3Variable { Id = "mode", Name = "Mode", TypeName = "String" }]));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "switch");
        if (mode == "MatchFirst")
        {
            var selected = await EvaluateAsync(Input(node, "Value"), variables);
            Assert.Equal(taken ? "Fault" : null, selected.ValueKind == JsonValueKind.Null ? null : selected.GetString());
        }
        else
        {
            var @case = Assert.Single(node.Structure!.Payload.GetProperty("cases").EnumerateArray());
            Assert.Equal(taken, (await EvaluateAsync(@case.GetProperty("condition").Deserialize<ArgumentState>(Web)!, variables)).GetBoolean());
        }
    }

    [Fact]
    public async Task A_FlowSwitch_with_script_body_conditions_routes_its_case_outcomes()
    {
        var flowSwitch = Activity("switch", "Elsa.FlowSwitch");
        flowSwitch.AdditionalProperties["cases"] = Cases(("Fault", "return 'fault' == 'fault'"), ("Log", "var done = false;\nreturn done;"));
        var chart = Flowchart("root", Write("first"), flowSwitch, Write("on-fault"), Write("on-log"));
        chart.Connections = [Connect("first", "Done", "switch"), Connect("switch", "Fault", "on-fault"), Connect("switch", "Log", "on-log")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(["first:Done->switch", "switch:Fault->on-fault", "switch:Log->on-log"], Connections(result.Value!.State.RootActivity!));
        Assert.Equal("Fault", (await EvaluateAsync(Input(Node(result.Value.State, "switch"), "Value"))).GetString());
    }

    [Theory]
    // A trailing statement could carry a value a return cannot reproduce (spec 247 research R-1); a source that does not parse.
    [InlineData("if (true) { 1 }", "ends with a statement")]
    [InlineData("var a = 1;\nwhile (a < 2) { a++ }", "ends with a statement")]
    [InlineData("return (", "could not be parsed")]
    public async Task A_condition_whose_value_cannot_be_returned_stays_refused(string condition, string reason)
    {
        var result = await ConvertAsync("MatchFirst", ("Fault", condition));

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.UnsupportedMode);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("ends with its value or with a return", refusal.Guidance, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(string mode, params (string Label, string Condition)[] cases)
    {
        var @switch = Switch(cases);
        @switch.AdditionalProperties["mode"] = Literal(mode);
        return ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));
    }

    private static Elsa3Activity Switch(params (string Label, string Condition)[] cases)
    {
        var @switch = Activity("switch", "Elsa.Switch");
        @switch.AdditionalProperties["cases"] = Cases(cases);
        return @switch;
    }

    private static JsonElement Cases(params (string Label, string Condition)[] cases) =>
        JsonSerializer.SerializeToElement(cases.Select(item => new { label = item.Label, condition = new { type = "JavaScript", value = item.Condition } }));

    private static Task<JsonElement> EvaluateAsync(ArgumentState argument, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
        PortableJavaScript.EvaluateAsync(
            (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!,
            variables);
}

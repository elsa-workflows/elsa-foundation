using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>Spec 1246: an Elsa 3 Switch or FlowSwitch whose mode is set by an expression.</summary>
public sealed class Elsa3SwitchModeExpressionTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>The JTest <c>branching-flows.json</c> shape: case and default bodies are flowcharts, the mode is a script with a top-level return.</summary>
    [Fact]
    public async Task A_JavaScript_mode_keeps_one_MatchAny_Switch_with_its_bodies_and_mode_guarded_conditions()
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression("JavaScript", "var body = { flow: { switch: { mode: 'MatchAny', runBothCases: true } } };\nreturn body.flow.switch.mode", ModeType)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "Case1", condition = new { type = "JavaScript", value = "({ case: 1 }).case === 1" }, activity = Port(Body("case1-body", "case1-line")) },
            new { label = "Case2", condition = new { type = "JavaScript", value = "({ case: 2 }).case === 2" }, activity = Port(Body("case2-body", "case2-line")) }
        });
        @switch.AdditionalProperties["default"] = Port(Body("default-body", "default-line"));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var warning = Assert.Single(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.SwitchModeAtRunTime);
        Assert.Equal("$.root.activities[0].mode", warning.Path);
        var node = Node(result.Value!.State, "switch");
        Assert.DoesNotContain(node.Inputs, input => input.ReferenceKey == "Value");
        var payload = node.Structure!.Payload;
        Assert.Equal("MatchAny", payload.GetProperty("mode").GetString());
        Assert.Equal("default-body", payload.GetProperty("default").GetProperty("nodeId").GetString());
        var cases = payload.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(["Case1", "Case2"], cases.Select(item => item.GetProperty("match").GetString()));
        Assert.Equal(["case1-body", "case2-body"], cases.Select(item => item.GetProperty("activity").GetProperty("nodeId").GetString()));
        Assert.NotNull(Node(result.Value.State, "case1-line"));
        var conditions = cases.Select(item => Source(item.GetProperty("condition").Deserialize<ArgumentState>(Web)!)).ToArray();
        Assert.All(conditions, condition => Assert.Contains("the mode must be MatchFirst, MatchAny, 0, 1, null or undefined", condition, StringComparison.Ordinal));
        // Like Elsa 3, every case reads the mode first, then every case condition in case order; MatchFirst takes the
        // first that holds.
        const string matches = "const $elsa3SwitchMatches = [\n    !!(({ case: 1 }).case === 1),\n    !!(({ case: 2 }).case === 2),\n  ];";
        Assert.All(conditions, condition => Assert.Contains(matches, condition, StringComparison.Ordinal));
        Assert.All(conditions, condition => Assert.True(
            condition.IndexOf("has mode", StringComparison.Ordinal) < condition.IndexOf(matches, StringComparison.Ordinal),
            "The mode is read and checked before any case condition."));
        Assert.Contains("return $elsa3SwitchMatchesAny ? $elsa3SwitchMatches[0] : $elsa3SwitchMatches.indexOf(true) === 0;", conditions[0], StringComparison.Ordinal);
        Assert.Contains("return $elsa3SwitchMatchesAny ? $elsa3SwitchMatches[1] : $elsa3SwitchMatches.indexOf(true) === 1;", conditions[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_FlowSwitch_with_a_JavaScript_mode_becomes_MatchAny()
    {
        var flowSwitch = Activity("switch", "Elsa.FlowSwitch", ("mode", Expression("JavaScript", "'MatchFirst'", ModeType)));
        flowSwitch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "one", condition = new { type = "JavaScript", value = "true" } },
            new { label = "two", condition = new { type = "JavaScript", value = "true" } }
        });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", flowSwitch)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("MatchAny", Node(result.Value!.State, "switch").Structure!.Payload.GetProperty("mode").GetString());
    }

    /// <summary>The mode sits in a wrapper, but Elsa 3's top-level <c>this</c> and <c>arguments</c> stay refused.</summary>
    [Theory]
    [InlineData("this.mode")]
    [InlineData("arguments.length ? 'MatchAny' : 'MatchFirst'")]
    public async Task A_mode_reading_top_level_this_or_arguments_stays_refused(string source)
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression("JavaScript", source, ModeType)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "one", condition = new { type = "JavaScript", value = "true" } }
        });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, item => item.Severity == Elsa3MigrationDiagnosticSeverity.Error
            && (item.Message.Contains("'this'", StringComparison.Ordinal) || item.Message.Contains("'arguments'", StringComparison.Ordinal)));
    }

    /// <summary>A switch the rewrite refuses for a case's label or condition shape gets no run-time-mode warning.</summary>
    [Fact]
    public async Task A_refused_case_suppresses_the_run_time_mode_warning()
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression("JavaScript", "'MatchAny'", ModeType)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "one", condition = new { type = "JavaScript", value = "true" } },
            new { label = "one", condition = new { type = "JavaScript", value = "true" } }
        });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.UnsupportedMode);
        Assert.DoesNotContain(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.SwitchModeAtRunTime);
    }

    [Theory]
    [InlineData("Liquid", "MatchAny", "'Liquid' expression")]
    [InlineData("JavaScript", "if (true) { 'MatchAny' }", "ends with a statement")]
    [InlineData("JavaScript", "return (", "could not be parsed")]
    public async Task A_mode_that_cannot_be_read_at_run_time_stays_refused_with_guidance(string language, string source, string reason)
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression(language, source, ModeType)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "one", condition = new { type = "JavaScript", value = "true" } }
        });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.UnsupportedMode);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("$.root.activities[0].mode", diagnostic.Path);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Guidance));
    }

    [Fact]
    public async Task A_JavaScript_mode_with_no_cases_converts_as_MatchFirst_with_a_warning()
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression("JavaScript", "pickMode()", ModeType)));
        @switch.AdditionalProperties["default"] = Port(Activity("fallback", "Elsa.WriteLine", ("text", Literal("d"))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var warning = Assert.Single(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.SwitchModeAtRunTime);
        Assert.Contains("no cases", warning.Message, StringComparison.Ordinal);
        Assert.False(Node(result.Value!.State, "switch").Structure!.Payload.TryGetProperty("mode", out _));
    }

    /// <summary>FR-007: the converted Switch is MatchAny, so the MatchAny case-body safety checks apply.</summary>
    [Theory]
    [InlineData("Break")]
    [InlineData("Done")]
    public async Task A_JavaScript_mode_keeps_the_MatchAny_body_safety_refusals(string label)
    {
        var @switch = Activity("switch", "Elsa.Switch", ("mode", Expression("JavaScript", "'MatchFirst'", ModeType)));
        @switch.AdditionalProperties["cases"] = JsonSerializer.SerializeToElement(new object[]
        {
            new { label, condition = new { type = "JavaScript", value = "true" }, activity = Port(Activity("body", "Elsa.WriteLine", ("text", Literal("x")))) }
        });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", @switch)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, item => item.Code == Elsa3ActivityDiagnosticCodes.UnsupportedMode
            && item.Message.Contains($"'{label}'", StringComparison.Ordinal));
    }

    private const string ModeType = "Elsa.Workflows.SwitchMode, Elsa.Workflows.Core";

    private static Elsa3Activity Body(string flowchartId, string lineId) =>
        Elsa3FlowchartDiagnosticsTests.Flowchart(flowchartId, Activity(lineId, "Elsa.WriteLine", ("text", Literal(lineId))));
}

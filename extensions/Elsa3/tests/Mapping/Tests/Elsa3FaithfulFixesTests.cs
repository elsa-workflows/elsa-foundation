using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 248 (#3051): members the JTest measurement showed the converter refused although Elsa 4 behaves the same as
/// Elsa 3. Each row converts against the real Elsa 4 activity catalog; the nearby refusals stay.
/// </summary>
public sealed class Elsa3FaithfulFixesTests
{
    // ── Row 1: WriteLine.text unset is an empty line (R2) ────────────────────────────────────────────────────────

    [Fact]
    public async Task A_WriteLine_without_text_writes_an_empty_line()
    {
        var state = await ConvertAsync(Sequence("root", Activity("write", "Elsa.WriteLine")));

        Assert.Equal(string.Empty, Text(Input(Node(state, "write"), "text")));
    }

    [Fact]
    public async Task A_WriteLine_with_an_empty_literal_writes_an_empty_line()
    {
        var state = await ConvertAsync(Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("")))));

        Assert.Equal(string.Empty, Text(Input(Node(state, "write"), "text")));
    }

    [Fact]
    public async Task Another_required_input_with_no_Elsa3_source_is_still_refused()
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("publish", "Elsa.PublishEvent"))));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == Elsa3ActivityDiagnosticCodes.RequiredInputUnbound);
    }

    // ── Row 2: canStartWorkflow on a non-trigger only picks the flowchart start ──────────────────────────────────

    [Fact]
    public async Task A_marked_non_trigger_is_the_flowchart_start_and_keeps_no_flag()
    {
        var chart = Flowchart("root", Write("first"), Marked(Write("start")));
        chart.Connections = [Connect("start", "Done", "first")];

        var state = await ConvertAsync(chart);

        Assert.Equal("start", StartNodeId(state.RootActivity!));
        Assert.DoesNotContain(Node(state, "start").Inputs, input => input.ReferenceKey == "CanStartWorkflow");
    }

    [Fact]
    public async Task A_marked_non_trigger_outside_a_flowchart_converts()
    {
        var state = await ConvertAsync(Sequence("root", Marked(Write("write"))));

        Assert.Equal("write", Text(Input(Node(state, "write"), "text")));
    }

    [Fact]
    public async Task A_marked_non_trigger_that_is_led_into_is_not_a_misplaced_start_trigger()
    {
        // Elsa 3 starts at the first marked activity; the second never fires, so its flag has no effect.
        var chart = Flowchart("root", Marked(Write("a")), Marked(Write("b")));
        chart.Connections = [Connect("a", "Done", "b")];

        var state = await ConvertAsync(chart);

        Assert.Equal("a", StartNodeId(state.RootActivity!));
    }

    [Fact]
    public async Task A_start_only_trigger_used_mid_flow_is_still_refused()
    {
        var timer = Activity("timer", "Elsa.Timer", ("interval", Literal("00:00:05", "TimeSpan")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", timer)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == Elsa3ActivityDiagnosticCodes.NoCounterpart);
    }

    // ── Row 3: ObjectDictionary is JSON ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Elsa.DispatchWorkflow")]
    [InlineData("Elsa.ExecuteWorkflow")]
    public async Task Workflow_input_declared_ObjectDictionary_converts(string type)
    {
        var node = Activity("child", type,
            ("workflowDefinitionId", Literal("child-definition")),
            ("input", Expression("JavaScript", "return { Name: 'x' };", "ObjectDictionary")));

        var state = await ConvertAsync(Sequence("root", node));

        Assert.Contains("Name: 'x'", Source(Input(Node(state, "child"), "Inputs")));
    }

    // #5790: a script on a dictionary member declares the member's own type, which publication requires verbatim.
    [Theory]
    [InlineData("ObjectDictionary")]
    [InlineData("Object")]
    public async Task A_dispatch_input_script_declares_the_Elsa4_dictionary_type(string typeName)
    {
        var node = Activity("child", "Elsa.DispatchWorkflow",
            ("workflowDefinitionId", Literal("child-definition")),
            ("input", Expression("JavaScript", "return { Name: 'x' };", typeName)));

        var state = await ConvertAsync(Sequence("root", node));

        Assert.Equal(MemberType("DispatchWorkflow", "Inputs"), ResultType(Input(Node(state, "child"), "Inputs")));
    }

    [Theory]
    [InlineData("HttpHeaders")]
    [InlineData("Elsa.Http.HttpHeaders, Elsa.Http")]
    [InlineData("Object")]
    public async Task A_response_headers_script_declares_the_Elsa4_dictionary_type(string typeName)
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("JavaScript", "return { 'X-Demo': ['elsa3'] };", typeName)));

        var state = await ConvertAsync(Sequence("root", respond));

        Assert.Equal(MemberType("WriteHttpResponse", "Headers"), ResultType(Input(Node(state, "respond"), "Headers")));
    }

    // #5803: Elsa 4 reads a single string per header at run time, so such a script converts as it is, with no warning.
    [Fact]
    public async Task A_single_string_response_headers_script_converts_without_a_behaviour_warning()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("JavaScript", "return { 'X-Demo': 'elsa3' };", "HttpHeaders")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code.StartsWith("ELS3-BEHAVIOUR-", StringComparison.Ordinal));
        Assert.Contains("'X-Demo': 'elsa3'", Source(Input(Node(result.Value!.State, "respond"), "Headers")));
    }

    // #6343: Elsa 3 read a JSON map from a string result; Elsa 4 reads a map only.
    [Fact]
    public async Task A_response_headers_script_that_returns_json_text_is_parsed()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("JavaScript", "return JSON.stringify({ 'X-Demo': 'elsa3' });", "HttpHeaders")));

        var state = await ConvertAsync(Sequence("root", respond));

        Assert.Contains("JSON.parse($elsa3HeaderMap)", Source(Input(Node(state, "respond"), "Headers")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Liquid_response_header_map_is_refused()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("Liquid", "{\"X-Demo\":\"{{ Variables.A }}\"}", "HttpHeaders")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.ValueOutsideContract, error.Code);
        Assert.EndsWith(".responseHeaders", error.Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_response_headers_literal_holding_null_is_no_headers()
    {
        // Elsa 3 failed on a member that is null itself, but sent no headers for a typed literal without a value.
        var headers = JsonSerializer.SerializeToElement(new { typeName = "HttpHeaders", expression = new { type = "Literal" } });

        var state = await ConvertAsync(Sequence("root", Activity("respond", "Elsa.WriteHttpResponse", ("content", Literal("ok")), ("responseHeaders", headers))));

        Assert.DoesNotContain(Node(state, "respond").Inputs, input => input.ReferenceKey == "Headers");
    }

    [Fact]
    public async Task A_response_headers_script_declared_as_a_string_is_still_refused()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("JavaScript", "return 'X-Demo: elsa3';", "String")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
    }

    [Fact]
    public async Task A_json_only_member_declared_as_a_number_is_still_refused()
    {
        var node = Activity("child", "Elsa.DispatchWorkflow",
            ("workflowDefinitionId", Literal("child-definition")),
            ("input", Expression("JavaScript", "1", "Int32")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", node)));

        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    // ── Row 4: VF-IMP-008 judges the normalized Elsa 4 contract ──────────────────────────────────────────────────

    [Fact]
    public async Task An_Elsa3_status_code_name_and_header_map_convert()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("statusCode", Literal("Accepted", "System.Net.HttpStatusCode, System.Net.Primitives")),
            ("content", Literal("ok")),
            ("responseHeaders", Literal("{}", "HttpHeaders")));

        var state = await ConvertAsync(Sequence("root", respond));

        var node = Node(state, "respond");
        Assert.Equal("202", Text(Input(node, "StatusCode")));
        Assert.DoesNotContain(node.Inputs, input => input.ReferenceKey == "Headers");
    }

    [Theory]
    [InlineData("""{"X-Demo":["elsa3"],"X-Two":["a","b"]}""", """{"X-Demo":["elsa3"],"X-Two":["a","b"]}""")]
    [InlineData("""{"X-Demo":"elsa3"}""", """{"X-Demo":["elsa3"]}""")]
    public async Task An_Elsa3_response_header_map_is_bound_as_an_object_of_value_arrays(string elsa3, string elsa4)
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Literal(elsa3, "HttpHeaders")));

        var state = await ConvertAsync(Sequence("root", respond));

        var headers = Input(Node(state, "respond"), "Headers");
        Assert.Equal("Object", headers.Value.ExpressionType);
        Assert.Equal(elsa4, Text(headers));
    }

    [Theory]
    [InlineData("Literal")]
    [InlineData("Object")]
    public async Task A_static_response_header_map_converts_to_value_arrays(string expressionType)
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression(expressionType, """{"X-Demo":"elsa3"}""", "HttpHeaders")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("""{"X-Demo":["elsa3"]}""", Text(Input(Node(result.Value!.State, "respond"), "Headers")));
    }

    [Fact]
    public async Task An_empty_Object_response_header_map_is_left_unbound()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Expression("Object", "{}", "HttpHeaders")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(Node(result.Value!.State, "respond").Inputs, input => input.ReferenceKey == "Headers");
    }

    [Fact]
    public async Task An_Elsa3_response_header_literal_that_is_not_a_map_is_refused()
    {
        var respond = Activity("respond", "Elsa.WriteHttpResponse",
            ("content", Literal("ok")),
            ("responseHeaders", Literal("X-Demo: elsa3", "HttpHeaders")));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", respond)));

        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
    }

    [Fact]
    public async Task Supported_methods_declared_as_a_string_list_convert()
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint",
            ("path", Literal("/orders")),
            ("supportedMethods", Literal("[\"POST\"]", "List<String>")));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };

        var state = await ConvertAsync(Sequence("root", endpoint));

        Assert.Equal("[\"POST\"]", Text(Input(Node(state, "endpoint"), "SupportedMethods")));
    }

    [Fact]
    public async Task A_genuinely_incompatible_declared_type_is_still_refused()
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint",
            ("path", Literal("/orders")),
            ("requestTimeout", Expression("JavaScript", "true", "Boolean")));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", endpoint)));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.IncompatibleValue);
    }

    /// <summary>The type the shipped Elsa 4 activity <paramref name="activity"/> declares for <paramref name="input"/>.</summary>
    private static TypeReference MemberType(string activity, string input) =>
        RealActivityCatalog.Create().Versions
            .Single(version => version.Definition.ActivityTypeKey.EndsWith("." + activity, StringComparison.Ordinal))
            .Inputs.Single(definition => definition.ReferenceKey == input).Type;

    private static TypeReference ResultType(ArgumentState argument) =>
        Assert.IsType<JsonElement>(argument.Value.Value).Deserialize<ExpressionDefinition>(JsonBaseline.Options)!.ResultType;

    private static Elsa3Activity Marked(Elsa3Activity activity)
    {
        activity.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return activity;
    }

    private static async Task<Elsa.Workflows.Design.Core.Models.WorkflowDefinitionState> ConvertAsync(Elsa3Activity root)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        return result.Value!.State;
    }
}

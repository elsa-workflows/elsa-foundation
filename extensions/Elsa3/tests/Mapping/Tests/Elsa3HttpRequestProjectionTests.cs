using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 236 plan D-11 to D-13 (HttpEndpoint request projections) and D-17 (output capture): an Elsa 3 output captured
/// into a workflow variable is written in Elsa 4, and captured headers or query strings are rebuilt in their Elsa 3
/// shape by a synthesized set node right after the endpoint.
/// </summary>
public sealed class Elsa3HttpRequestProjectionTests
{
    [Theory]
    [InlineData("headers", "headers")]
    [InlineData("queryStringData", "query")]
    public async Task Captured_request_projections_keep_the_exact_portable_expression_contract(string capture, string suffix)
    {
        var result = await ConvertAsync(Sequence("root", Endpoint((capture, Captured("CapturedRequest")))),
            new Elsa3Variable { Id = "CapturedRequest", Name = "CapturedRequest", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var node = Node(result.Value!.State, "endpoint.http-" + suffix);
        var payload = Assert.IsType<JsonElement>(Input(node, "value").Value.Value);
        Assert.Equal("Any", payload.GetProperty("resultType").GetProperty("alias").GetString());
        Assert.Equal(nameof(CollectionKind.Single), payload.GetProperty("resultType").GetProperty("collectionKind").GetString());
        Assert.False(payload.GetProperty("resultType").TryGetProperty("Alias", out _));
        var expression = payload.Deserialize<ExpressionDefinition>(JsonBaseline.Options)!;
        Assert.Equal("Any", expression.ResultType.Alias);
        Assert.Equal("CapturedRequest", node.Intrinsic!.Variable!.ReferenceKey);
        var request = Assert.IsType<ActivityResultExpressionParameterBinding>(Assert.Single(expression.Parameters).Value);
        Assert.Equal("endpoint", request.ProducerNodeId);
        Assert.Equal("Request", request.ProjectionKey);

        var wrongCase = JsonNode.Parse(payload.GetRawText())!;
        var resultType = wrongCase["resultType"]!.AsObject();
        resultType["Alias"] = resultType["alias"]!.DeepClone();
        resultType.Remove("alias");
        Assert.Null(JsonSerializer.SerializeToElement(wrongCase, JsonBaseline.Options)
            .Deserialize<ExpressionDefinition>(JsonBaseline.Options)!.ResultType.Alias);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Variable_expression_requires_an_authored_declaration_even_if_normalization_generates_the_same_id(bool declared)
    {
        const string id = "http.endpoint.headers";
        var root = Sequence("root", Endpoint(("headers", Captured("headers-slot"))),
            Activity("read", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", JsonSerializer.SerializeToElement(new
            {
                typeName = "Object", expression = new { type = "Variable", value = new { id } }
            }))));
        var variables = declared ? new[] { new Elsa3Variable { Id = id, Name = id, TypeName = "Object" } } : [];

        var result = await ConvertAsync(root, variables);

        Assert.Equal(declared, result.Succeeded);
        if (!declared)
            Assert.Contains(result.Diagnostics, item => item.Code == "VF-IMP-001");
    }

    [Fact]
    public async Task Headers_captured_into_a_workflow_variable_are_rebuilt_into_that_variable()
    {
        var root = Sequence("root",
            Endpoint(("headers", Captured("hdrs"))),
            Activity("direct", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", VariableRead("hdrs"))),
            Activity("script", "Elsa.WriteLine", ("text", Expression("JavaScript", "getVariable('hdrs')['x-api-key']"))));

        var result = await ConvertAsync(root, new Elsa3Variable { Id = "hdrs", Name = "hdrs", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var state = result.Value!.State;
        var order = state.RootActivity!.Structure!.Payload.GetProperty("activities").EnumerateArray().Select(node => node.GetProperty("nodeId").GetString()).ToArray();
        Assert.Equal(["endpoint", "endpoint.http-headers", "direct", "script"], order);

        var set = Node(state, "endpoint.http-headers");
        Assert.Equal(Elsa3IntrinsicContracts.Set, set.ActivityVersionId);
        Assert.Equal("hdrs", set.Intrinsic!.Variable!.ReferenceKey);
        Assert.Equal(VariableReference.WorkflowScopeId, set.Intrinsic.Variable.DeclaringScopeId);
        var value = ReadExpression(Input(set, "value"));
        Assert.Contains("args.request.headers", value.Source, StringComparison.Ordinal);
        var request = Assert.IsType<ActivityResultExpressionParameterBinding>(value.Parameters["request"]);
        Assert.Equal("endpoint", request.ProducerNodeId);
        Assert.Equal("Request", request.ProjectionKey);

        var direct = Input(Node(state, "direct"), "Payload");
        Assert.Equal("Variable", direct.Value.ExpressionType);
        Assert.Equal("hdrs", ((JsonElement)direct.Value.Value!).GetProperty("referenceKey").GetString());
        var script = ReadExpression(Input(Node(state, "script"), "text"));
        Assert.Equal("hdrs", Assert.IsType<VariableExpressionParameterBinding>(Assert.Single(script.Parameters).Value).VariableKey);
    }

    [Fact]
    public async Task A_query_captured_into_a_bare_memory_slot_gets_a_synthesized_workflow_variable()
    {
        var root = Sequence("root",
            Endpoint(("queryStringData", Captured("legacy:query"))),
            Activity("direct", "Elsa.WriteLine", ("text", Captured("legacy:query"))));

        var result = await ConvertAsync(root);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var state = result.Value!.State;
        Assert.Contains(state.Variables, variable => variable.ReferenceKey == "http.endpoint.query");
        Assert.Equal("http.endpoint.query", Node(state, "endpoint.http-query").Intrinsic!.Variable!.ReferenceKey);
        var direct = Input(Node(state, "direct"), "text");
        Assert.Equal("http.endpoint.query", ((JsonElement)direct.Value.Value!).GetProperty("referenceKey").GetString());
    }

    [Fact]
    public async Task Both_projections_on_one_endpoint_get_one_node_each()
    {
        var root = Sequence("root", Endpoint(("headers", Captured("h")), ("queryStringData", Captured("q"))));

        var result = await ConvertAsync(root, new Elsa3Variable { Id = "h", Name = "h", TypeName = "Object" }, new Elsa3Variable { Id = "q", Name = "q", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("h", Node(result.Value!.State, "endpoint.http-headers").Intrinsic!.Variable!.ReferenceKey);
        Assert.Equal("q", Node(result.Value.State, "endpoint.http-query").Intrinsic!.Variable!.ReferenceKey);
    }

    // The synthesized set node sits right after the endpoint in the plan, but it is no activity of the Elsa 3 source:
    // a finding on a later sibling still names that sibling's index in the export.
    [Fact]
    public async Task A_finding_on_an_activity_after_a_projecting_endpoint_keeps_its_Elsa_3_path()
    {
        var set = Activity("set", "Elsa.SetVariable", ("value", Expression("JavaScript", "return acmeOrder.total;", "Object")));
        set.AdditionalProperties["variable"] = JsonSerializer.SerializeToElement(new { id = "t", name = "AcmeTotal", typeName = "String" });
        var root = Sequence("root", Endpoint(("queryStringData", Captured("q"))), set);

        var result = await ConvertAsync(root, new Elsa3Variable { Id = "q", Name = "q", TypeName = "Object" }, new Elsa3Variable { Id = "t", Name = "AcmeTotal", TypeName = "String" });

        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == "ELS3-SET-VARIABLE-TYPED-FROM-EXPRESSION");
        Assert.Equal("$.root.activities[1].value", diagnostic.Path);
    }

    [Fact]
    public async Task An_endpoint_no_node_can_follow_cannot_project()
    {
        var result = await ConvertAsync(Endpoint(("headers", Captured("hdrs"))), new Elsa3Variable { Id = "hdrs", Name = "hdrs", TypeName = "Object" });

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
    }

    [Fact]
    public async Task A_projection_into_a_container_variable_is_not_representable()
    {
        var container = Sequence("scope", Endpoint(("headers", Captured("local"))));
        container.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "Object" } });

        var result = await ConvertAsync(Sequence("root", container));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
    }

    [Fact]
    public async Task An_output_captured_into_a_workflow_variable_is_written_there()
    {
        var root = Sequence("root",
            Endpoint(("parsedContent", Captured("body"))),
            // A dynamic input: request data into a typed one is refused (#4898).
            Activity("write", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", VariableRead("body"))));

        var result = await ConvertAsync(root, new Elsa3Variable { Id = "body", Name = "body", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var output = Assert.Single(Node(result.Value!.State, "endpoint").Outputs, item => item.ReferenceKey == "ParsedContent");
        Assert.Equal("Variable", output.Value.ExpressionType);
        var target = (JsonElement)output.Value.Value!;
        Assert.Equal("body", target.GetProperty("referenceKey").GetString());
        Assert.Equal(VariableReference.WorkflowScopeId, target.GetProperty("declaringScopeId").GetString());
        Assert.Equal("body", ((JsonElement)Input(Node(result.Value.State, "write"), "Payload").Value.Value!).GetProperty("referenceKey").GetString());
    }

    [Fact]
    public async Task An_output_captured_into_a_container_variable_is_not_representable()
    {
        var container = Sequence("scope", Activity("read", "Elsa.ReadLine", ("result", Captured("local"))));
        container.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "String" } });

        var result = await ConvertAsync(Sequence("root", container));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
    }

    [Fact]
    public async Task A_loop_value_captured_into_a_variable_is_the_loop_variable_inside_the_body()
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("[1,2]", "Object")), ("currentValue", Captured("item")));
        // A dynamic input: a loop item into a typed one is refused (#4898).
        loop.AdditionalProperties["body"] = Port(Activity("inside", "Elsa.PublishEvent", ("eventName", Literal("e")), ("payload", VariableRead("item"))));

        var result = await ConvertAsync(Sequence("root", loop), new Elsa3Variable { Id = "item", Name = "item", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var text = Input(Node(result.Value!.State, "inside"), "Payload");
        var reference = (JsonElement)text.Value.Value!;
        Assert.Equal("loop", reference.GetProperty("declaringScopeId").GetString());
        Assert.Equal("currentItem", reference.GetProperty("referenceKey").GetString());
    }

    [Fact]
    public async Task A_loop_value_read_outside_its_loop_is_not_representable()
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("[1,2]", "Object")), ("currentValue", Captured("item")));
        var after = Activity("after", "Elsa.WriteLine", ("text", VariableRead("item")));

        var result = await ConvertAsync(Sequence("root", loop, after), new Elsa3Variable { Id = "item", Name = "item", TypeName = "Object" });

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.OutputNotRepresentable);
    }

    [Fact]
    public async Task In_a_flowchart_the_projections_are_connected_between_the_endpoint_and_its_successors()
    {
        // Spec 239 R-10, FR-013: the endpoint's Done leads through the projections; its former connections leave from the last.
        var root = Elsa3FlowchartDiagnosticsTests.Flowchart("root",
            Endpoint(("headers", Captured("hdrs")), ("queryStringData", Captured("qs"))),
            Activity("direct", "Elsa.WriteLine", ("text", Captured("hdrs"))));
        root.Connections = [Elsa3FlowchartDiagnosticsTests.Connect("endpoint", "Done", "direct")];

        var result = await ConvertAsync(root,
            new Elsa3Variable { Id = "hdrs", Name = "hdrs", TypeName = "Object" },
            new Elsa3Variable { Id = "qs", Name = "qs", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var chart = result.Value!.State.RootActivity!;
        Assert.Equal(
            [
                "endpoint.http-headers:Done->direct",
                "endpoint:Done->endpoint.http-query",
                "endpoint.http-query:Done->endpoint.http-headers"
            ],
            Support.Elsa3FlowchartFixtures.Connections(chart));
        Assert.Equal("endpoint", Support.Elsa3FlowchartFixtures.StartNodeId(chart));
    }

    private static Elsa3Activity Endpoint(params (string Name, JsonElement Value)[] captures)
    {
        var endpoint = Activity("endpoint", "Elsa.HttpEndpoint", [("path", Literal("/orders")), .. captures]);
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return endpoint;
    }

    private static ExpressionDefinition ReadExpression(ArgumentState argument) =>
        (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
        .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity root, params Elsa3Variable[] variables) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root, variables: variables));
}

using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Each compiled structure onto its Native shape, and the workflow's identity.</summary>
public sealed class MappingStructureTests
{
    [Fact]
    public void The_workflow_is_the_artifact_under_its_definition_with_its_variables()
    {
        var workflow = MapShipped(Executable(Sequence("root", WriteLine("w", Literal("text", "hi"))),
            Variable("v-order", "order", new { id = 1 }), Variable("v-count", "count")));

        Assert.Equal(ArtifactId, workflow.Id);
        Assert.Equal(DefinitionId, workflow.Definition);
        Assert.Equal(1, workflow.Variables["order"]!["id"]!.GetValue<int>());
        Assert.True(workflow.Variables.ContainsKey("count"));
        Assert.Null(workflow.Variables["count"]);
    }

    [Theory]
    [InlineData(IPublishedActivityTestRunReader.ExecutableScope, true)]
    [InlineData(IPublishedActivityTestRunReader.DraftExecutableScope, true)]
    [InlineData("workflow-draft-test-run", false)]
    [InlineData(null, false)]
    public void Only_an_activity_test_run_returns_its_root_graphs_result(string? scope, bool returns)
    {
        var model = Executable(Graph("approve", out _), Variable("v-out", "out"));
        var metadata = scope is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["runtime.scope"] = scope };
        var executable = new WorkflowExecutable(model.Identity, model.RootActivity, model.CreatedAt, metadata,
            model.IncidentStrategy, model.InputContract, model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements,
            model.PersistenceMode, model.WorkflowVariables, model.ValuePolicies);

        Assert.Equal(returns, MapShipped(executable).ReturnRootResult);
    }

    [Fact]
    public void A_graph_activity_descriptor_becomes_a_graph_boundary_whose_body_sees_only_it()
    {
        var workflow = MapShipped(Executable(Sequence("root", Graph("approve", out _)), Variable("v-out", "out")));
        var node = workflow.Nodes["approve"];
        var graph = node.Graph!;

        Assert.Equal(typeof(Native.GraphActivity), node.Type);
        var input = Assert.Single(graph.Inputs);
        Assert.Equal(("amount", true), (input.Name, input.Required));
        Assert.Equal(5, Assert.IsType<Native.LiteralBinding>(input.Default).Value!.GetValue<int>());
        var variable = Assert.Single(graph.Variables);
        Assert.Equal("total", variable.Name);
        Assert.Equal(new Native.VariableBinding("amount"), variable.Value);
        Assert.Equal(["result", "echo"], graph.Outputs.Select(o => o.Name));
        Assert.True(graph.Outputs[0].Required);
        Assert.Equal(new Native.VariableBinding("total"), graph.Outputs[1].Value);
        Assert.Equal("Approved", graph.OutcomeMappings["Done"]);
        Assert.Equal(7, Assert.IsType<Native.LiteralBinding>(node.Inputs["amount"]).Value!.GetValue<int>());
        // In the body a request read names the boundary's input, and a workflow-scope variable its own variable.
        Assert.Equal(new Native.VariableBinding("amount"), workflow.Nodes["body-set"].Inputs["Value"]);
        Assert.Equal("total", Assert.IsType<Native.LiteralBinding>(workflow.Nodes["body-set"].Inputs["Name"]).Value!.GetValue<string>());
        Assert.Equal(new Native.VariableBinding("total"), workflow.Nodes["body-output"].Inputs["Value"]);
        Assert.Equal("result", Assert.IsType<Native.LiteralBinding>(workflow.Nodes["body-output"].Inputs["Name"]).Value!.GetValue<string>());
        Assert.Equal("result", node.Captures["out"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other-boundary-output")]
    [InlineData("echo")]
    public void A_scoped_set_output_requires_a_pinned_unmapped_output_on_its_boundary(string? referenceKey)
    {
        var executable = Executable(Sequence("root", Graph("approve", out _, referenceKey)), Variable("v-out", "out"));
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(executable));
        Assert.Equal("body-output", refusal.Node);
    }

    [Fact]
    public void A_scoped_set_output_requires_an_enclosing_reusable_activity()
    {
        var executable = Executable(ScopedSetOutput("result", Literal(WorkflowIntrinsicInputKeys.Value, 7, "Int32")));
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(executable));
        Assert.Equal("body-output", refusal.Node);
        Assert.Contains("enclosing reusable activity", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, null, null)]
    [InlineData(false, "hidden", null)]
    [InlineData(false, null, "retained")]
    public void A_scoped_set_output_refuses_a_value_it_cannot_protect(bool encrypted, string? redaction, string? retention)
    {
        var policy = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline,
            requiresEncryption: encrypted, redactionMode: redaction, retentionPolicy: retention);
        var executable = Executable(Sequence("root", Graph("approve", out _, outputPolicy: policy)), Variable("v-out", "out"));

        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(executable));

        Assert.Equal("body-output", refusal.Node);
        Assert.Contains("protection policy", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>A placed reusable activity: its boundary declares an input, a variable, two outputs and an outcome mapping.</summary>
    internal static ExecutableNode Graph(string id, out string body, string? assignedOutputReference = "result",
        RuntimeInputBinding? amount = null, string outputDriver = WellKnownRuntimeDurableValueStorageDrivers.Json, ValueProtectionPolicy? outputPolicy = null,
        string outputType = "Int32", RuntimeInputBinding? assigned = null, ExecutableNode? inner = null, string variable = "total", ValueConversionPlan? capturePlan = null, string capture = "out", bool bindsAmount = true,
        string inputDriver = WellKnownRuntimeDurableValueStorageDrivers.Json, string variableDriver = WellKnownRuntimeDurableValueStorageDrivers.Json, bool writesResult = true)
    {
        body = "body";
        var descriptor = new
        {
            definitionId = "approve-def", definitionVersionId = "approve-v1", version = "1", templateHash = "sha256:approve", entryNodeId = "body",
            inputs = new[] { new { referenceKey = "amount", type = new { alias = "Int32" }, storageDriverKey = inputDriver, @default = new { syntax = "Literal", value = (object)5 } } },
            variables = new[] { new { referenceKey = "v-total", name = variable, type = new { alias = "Int32" }, storageDriverKey = variableDriver, initialValue = new { syntax = "Input", value = (object)new { referenceKey = "amount" } } } },
            outputs = new[] { new { referenceKey = "result", type = new { alias = outputType }, storageDriverKey = outputDriver }, new { referenceKey = "echo", type = new { alias = "Int32" }, storageDriverKey = WellKnownRuntimeDurableValueStorageDrivers.Json } },
            outputMappings = new[] { new { outputReferenceKey = "echo", source = new { syntax = "Variable", value = (object)new { referenceKey = "v-total" } } } },
            requiredInputReferenceKeys = new[] { "amount" },
            requiredOutputReferenceKeys = writesResult ? new[] { "result" } : [],
            outcomeMappings = new[] { new { sourceOutcomeName = "Done", boundaryOutcomeName = "Approved" } },
            completeOutcomes = Array.Empty<object>(),
        };
        ExecutableNode[] before = inner is null ? [] : [inner];
        ExecutableNode[] after = writesResult
            ? [ScopedSetOutput(assignedOutputReference, assigned ?? VariableRead("value", "v-total", policy: outputPolicy), outputType)]
            : [];
        var bodyNode = Sequence("body", [Set("body-set", "v-total", Request("value", "amount")), .. before, .. after]);
        return Node(id, "Acme.Approve", bindsAmount ? [amount ?? Literal("amount", 7, "Int32")] : [], slots: [Slot("activity-graph", bodyNode)],
            captures: [Capture("result", capture, capturePlan)], descriptorType: "elsa.graph-activity", descriptor: descriptor);
    }

    private static ExecutableNode ScopedSetOutput(string? referenceKey, RuntimeInputBinding value, string typeAlias = "Int32") =>
        new("body-output", "body-output", "elsa.intrinsic.setoutput", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
            JsonSerializer.SerializeToElement(new { kind = "SetOutput", referenceKey, type = new TypeReference(typeAlias) },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            new Dictionary<string, RuntimeInputBinding>
            {
                [WorkflowIntrinsicInputKeys.Name] = Literal(WorkflowIntrinsicInputKeys.Name, "Published Result", "String"),
                [WorkflowIntrinsicInputKeys.Value] = value
            }, new Dictionary<string, string>(), intrinsicKind: WorkflowIntrinsicKind.SetOutput,
            descriptorSchemaVersion: WorkflowIntrinsicDescriptorSchemas.ActivityOutput);

    [Fact]
    public void Intrinsics_map_by_their_kind()
    {
        var root = Sequence("root",
            Set("set", "v-x", Literal("value", 2, "Int32")),
            SetOutput("output", "total", VariableRead("value", "v-x")),
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, Request(WorkflowIntrinsicInputKeys.Value, "orderId")),
            Intrinsic("name", WorkflowIntrinsicKind.SetInstanceName, null, Literal(WorkflowIntrinsicInputKeys.Value, "Order 42", "String")),
            Intrinsic("finish", WorkflowIntrinsicKind.Finish, null, Literal(WorkflowIntrinsicInputKeys.Outcome, "Approved", "String")));

        var workflow = MapShipped(Executable(root, Variable("v-x", "x")));

        Assert.Equal(typeof(Native.SetVariable), workflow.Nodes["set"].Type);
        Assert.Equal("x", ((Native.LiteralBinding)workflow.Nodes["set"].Inputs["Name"]).Value!.GetValue<string>());
        Assert.Equal(typeof(Native.SetOutput), workflow.Nodes["output"].Type);
        Assert.Equal(new Native.VariableBinding("x"), workflow.Nodes["output"].Inputs["Value"]);
        Assert.Equal(typeof(Native.SetCorrelationId), workflow.Nodes["correlate"].Type);
        Assert.Equal(new Native.VariableBinding("input", "orderId"), workflow.Nodes["correlate"].Inputs["Value"]);
        Assert.Equal(typeof(Native.SetInstanceName), workflow.Nodes["name"].Type);
        Assert.Equal(typeof(Native.Finish), workflow.Nodes["finish"].Type);
        Assert.Equal("Approved", ((Native.LiteralBinding)workflow.Nodes["finish"].Inputs["Outcome"]).Value!.GetValue<string>());
    }

    [Fact]
    public void Output_captures_become_node_captures_at_the_native_result_path()
    {
        var root = Sequence("root",
            Node("script", Types.RunJavaScript, [Literal("script", "return 1;", "String")], captures: [Capture("result", "answer")]),
            Node("wait", Types.Event, [Literal("EventName", "paid", "String")], captures: [Capture("Payload", "payment")]));

        var workflow = MapShipped(Executable(root, Variable("v-a", "answer"), Variable("v-p", "payment")));

        Assert.Equal("value", workflow.Nodes["script"].Captures["answer"]);
        Assert.Equal("payload", workflow.Nodes["wait"].Captures["payment"]);
    }

    [Fact]
    public void A_dispatch_exposes_the_outputs_the_designer_declares()
    {
        // Spec 1245 FR-004: ChildWorkflowExecutionId, Output and Status, and no Result.
        var root = Sequence("root",
            Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String"), Literal("WaitForCompletion", true, "Boolean")],
                captures: [Capture("Output", "credit"), Capture("Status", "status"), Capture("ChildWorkflowExecutionId", "child")]),
            WriteLine("reader", ResultMember("text", "dispatch", "Output", "Decision")));

        var workflow = MapShipped(Executable(root, Variable("v-c", "credit"), Variable("v-s", "status"), Variable("v-i", "child")));

        Assert.Equal("output", workflow.Nodes["dispatch"].Captures["credit"]);
        Assert.Equal("status", workflow.Nodes["dispatch"].Captures["status"]);
        Assert.Equal("childWorkflowExecutionId", workflow.Nodes["dispatch"].Captures["child"]);
        Assert.Equal(new Native.ResultBinding("dispatch", "output") { Member = new("Decision") }, workflow.Nodes["reader"].Inputs["text"]);
    }

    [Fact]
    public void A_loop_body_reads_an_outer_loops_variable_no_inner_loop_declares()
    {
        // The inner ForEach declares currentItem and currentIndex, not index, so the outer For's index stays visible.
        var root = Node("outer", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = "inner" }),
            [Slot("For.Body", Node("inner", Types.ForEach, [Literal("Collection", new[] { 1 })], Structure("elsa.foreach.structure", new { body = "read" }),
                [Slot("ForEach.Body", Sequence("read",
                    WriteLine("outer-index", VariableRead("text", "index", scope: "outer")),
                    WriteLine("inner-item", VariableRead("text", "currentItem", scope: "inner"))))]))]);

        var workflow = MapShipped(Executable(root));

        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("outer", "index")), workflow.Nodes["outer-index"].Inputs["text"]);
        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("inner", "currentItem")), workflow.Nodes["inner-item"].Inputs["text"]);
    }

    [Theory]
    [InlineData(Types.While, "While", "elsa.while.structure")]
    [InlineData(Types.Do, "Do", "elsa.do.structure")]
    public void A_loop_without_iteration_variables_between_a_body_and_its_for_each_is_looked_through(string type, string name, string kind)
    {
        var root = Node("outer", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "middle" }),
            [Slot("ForEach.Body", Node("middle", type, structure: Structure(kind, new { body = "read" }),
                slots: [Slot($"{name}.Body", WriteLine("read", VariableRead("text", "currentItem", scope: "outer")))]))]);

        var workflow = MapShipped(Executable(root));

        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("outer", "currentItem")), workflow.Nodes["read"].Inputs["text"]);
    }

    [Fact]
    public void Registered_http_mapping_preserves_the_authored_media_type_and_connection()
    {
        var root = Sequence("root",
            SendHttp("send", [Literal("Url", "https://partner.example/a", "Uri"), Literal("Content", "{\"raw\": 1}", "String"),
                Literal("Connection", new { connection = "partner", type = "http" })]),
            SendHttp("typed", [Literal("Url", "https://partner.example/b", "Uri"), Literal("Content", "x", "String"), Literal("ContentType", "application/json", "String")]),
            SendHttp("empty", [Literal("Url", "https://partner.example/c", "Uri")]));

        var workflow = MapRegisteredHttp(Executable(root));

        Assert.False(workflow.Nodes["send"].Inputs.ContainsKey("ContentType"));
        Assert.Equal("partner", LiteralOf(workflow.Nodes["send"], "Connection")!["connection"]!.GetValue<string>());
        Assert.False(workflow.Nodes["send"].Inputs.ContainsKey("Method"));
        Assert.Equal("application/json", LiteralOf(workflow.Nodes["typed"], "ContentType")!.GetValue<string>());
        Assert.False(workflow.Nodes["empty"].Inputs.ContainsKey("ContentType"));
    }

    [Fact]
    public void A_send_http_request_reads_its_response_as_the_designer_returns_it()
    {
        // Spec 1250: the body as text, parsed only by a capture that plans it, and each header's values as an array.
        var root = Sequence("root",
            SendHttp("send", [Literal("Url", "https://partner.example", "Uri")],
                captures: [Capture("ResponseBody", "order", JsonText()), Capture("ResponseHeaders", "headers")]),
            SendHttp("plain", [Literal("Url", "https://partner.example", "Uri")], captures: [Capture("ResponseBody", "text")]),
            WriteLine("reader", ResultMember("text", "send", "ResponseHeaders", "Content-Type")));

        var workflow = MapRegisteredHttp(Executable(root, Variable("v-o", "order"), Variable("v-h", "headers"), Variable("v-t", "text")));

        var send = workflow.Nodes["send"];
        Assert.Equal(typeof(Native.RegisteredLeaf), send.Type);
        Assert.Equal("responseBody", send.Captures["order"]);
        Assert.Equal("responseHeaders", send.Captures["headers"]);
        Assert.Equal(new Native.Conversion(Native.ConversionKind.Json) { Formatted = true }, Assert.Single(send.CaptureConversions, capture => capture.Key == "order").Value);
        Assert.Equal("responseBody", workflow.Nodes["plain"].Captures["text"]);
        Assert.Empty(workflow.Nodes["plain"].CaptureConversions);
        Assert.Equal(new Native.ResultBinding("send", "responseHeaders") { Member = new("Content-Type") }, workflow.Nodes["reader"].Inputs["text"]);
    }

    [Fact]
    public void A_variable_two_outputs_are_captured_into_takes_the_last_ones_value_as_it_is()
    {
        // Captures apply in output name order: StatusCode writes the variable last, and it is not JSON text to parse.
        var root = Sequence("root", SendHttp("send", [Literal("Url", "https://partner.example", "Uri")],
            captures: [Capture("ResponseBody", "seen", JsonText()), Capture("StatusCode", "seen")]));

        var send = MapRegisteredHttp(Executable(root, Variable("v-s", "seen"))).Nodes["send"];

        Assert.Equal("statusCode", send.Captures["seen"]);
        Assert.Empty(send.CaptureConversions);
    }

    [Fact]
    public void A_loop_body_reads_its_loops_item_and_index()
    {
        var root = Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "item" }),
                [Slot("ForEach.Body", Set("item", "v-last", VariableRead("value", "currentItem", scope: "each")))]),
            Node("count", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", WriteLine("pass", VariableRead("text", "index", scope: "count")))]));

        var workflow = MapShipped(Executable(root, Variable("v-last", "last")));

        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("each", "currentItem")), workflow.Nodes["item"].Inputs["Value"]);
        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("count", "index")), workflow.Nodes["pass"].Inputs["text"]);
    }

    internal static JsonNode? LiteralOf(Native.Node node, string input) => ((Native.LiteralBinding)node.Inputs[input]).Value;
}

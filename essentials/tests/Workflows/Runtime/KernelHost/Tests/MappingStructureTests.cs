using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Each compiled structure onto its Native shape, and the workflow's identity.</summary>
public sealed class MappingStructureTests
{
    [Fact]
    public void The_workflow_is_the_artifact_under_its_definition_with_its_variables()
    {
        var workflow = MapPrototype(Executable(Sequence("root", WriteLine("w", Literal("text", "hi"))),
            Variable("v-order", "order", new { id = 1 }), Variable("v-count", "count")));

        Assert.Equal(ArtifactId, workflow.Id);
        Assert.Equal(DefinitionId, workflow.Definition);
        Assert.Equal(1, workflow.Variables["order"]!["id"]!.GetValue<int>());
        Assert.True(workflow.Variables.ContainsKey("count"));
        Assert.Null(workflow.Variables["count"]);
    }

    [Fact]
    public void A_sequence_keeps_its_structure_order()
    {
        var a = WriteLine("a", Literal("text", "a"));
        var b = WriteLine("b", Literal("text", "b"));
        var c = WriteLine("c", Literal("text", "c"));
        // The slot carries them in another order; the structure decides.
        var root = Node("root", Types.Sequence, structure: Structure("elsa.sequence.structure", new { activities = new[] { "b", "c", "a" } }),
            slots: [Slot("Sequence.Activities", a, b, c)]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(typeof(Native.Sequence), workflow.Root.Type);
        Assert.Equal(["b", "c", "a"], workflow.Root.Children.Select(child => child.Id));
        Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Nodes["a"].Type);
        Assert.Equal("a", Assert.IsType<Native.LiteralBinding>(workflow.Nodes["a"].Inputs["text"]).Value!.GetValue<string>());
    }

    [Fact]
    public void An_if_fills_its_then_and_else_slots()
    {
        var root = Node("if", Types.If, [Literal("Condition", true, "Boolean")], Structure("elsa.if.structure", new { then = "t", @else = "e" }),
            [Slot("If.Then", WriteLine("t", Literal("text", "yes"))), Slot("If.Else", WriteLine("e", Literal("text", "no")))]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(typeof(Native.If), workflow.Root.Type);
        Assert.Equal("Then", workflow.Nodes["t"].Slot);
        Assert.Equal("Else", workflow.Nodes["e"].Slot);
        Assert.True(Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["Condition"]).Value!.GetValue<bool>());
    }

    [Fact]
    public void A_switch_maps_its_cases_with_their_condition_bindings_and_its_default()
    {
        var structure = Structure("elsa.switch.structure", new
        {
            cases = new object[]
            {
                new { match = "big", activity = "big-branch", conditionInputKey = "case:big" },
                new { match = "small", activity = (string?)null },
            },
            @default = "other",
        }, "2.0.0");
        var root = Node("switch", Types.Switch,
            [Literal("Value", "small", "String"), VariableRead("case:big", "v-big")], structure,
            [Slot("Switch.Case[big]", WriteLine("big-branch", Literal("text", "big"))), Slot("Switch.Default", WriteLine("other", Literal("text", "other")))]);

        var workflow = MapPrototype(Executable(root, Variable("v-big", "isBig", false, "Boolean")));

        Assert.Equal(["big", "small"], workflow.Root.Cases.Select(c => c.Label));
        Assert.Equal(new Native.VariableBinding("isBig"), workflow.Root.Cases[0].Condition);
        Assert.Null(workflow.Root.Cases[1].Condition);
        Assert.Equal(Native.Switch.CaseSlot("big"), workflow.Nodes["big-branch"].Slot);
        Assert.Equal(Native.Switch.DefaultSlot, workflow.Nodes["other"].Slot);
        // The case condition is the case's, not an input of the Switch.
        Assert.Equal(["Value"], workflow.Root.Inputs.Keys);
    }

    /// <summary>
    /// #6726: a MatchAny switch (spec 1208 FR-031, spec 1233) maps with its mode, so Native's Switch runs every matching
    /// case; MatchFirst, the default, maps as before, with no mode. A mode this host does not know is refused.
    /// </summary>
    [Theory]
    [InlineData("MatchAny", "MatchAny")]
    [InlineData("MatchFirst", null)]
    [InlineData(null, null)]
    public void A_switch_maps_its_mode(string? mode, string? mapped)
    {
        var workflow = MapPrototype(SwitchWithMode(mode));

        Assert.Equal(["a"], workflow.Root.Cases.Select(c => c.Label));
        Assert.Equal(mapped, workflow.Root.Inputs.ContainsKey(Native.Switch.ModeInput) ? LiteralOf(workflow.Root, Native.Switch.ModeInput)?.GetValue<string>() : null);
    }

    [Fact]
    public void A_switch_mode_this_host_does_not_know_is_refused()
    {
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(SwitchWithMode("Sometimes")));

        Assert.Equal("switch", refusal.Node);
        Assert.Contains("Switch mode 'Sometimes' does not run on this host, which runs MatchFirst and MatchAny. Choose one of them.", refusal.Message, StringComparison.Ordinal);
    }

    private static WorkflowExecutable SwitchWithMode(string? mode) => Executable(Node("switch", Types.Switch, [Literal("Value", "a", "String")], Structure("elsa.switch.structure", new
    {
        cases = new object[] { new { match = "a", activity = "a-branch" } },
        @default = (string?)null,
        mode,
    }, "2.0.0"), [Slot("Switch.Case[a]", WriteLine("a-branch", Literal("text", "a")))]));

    [Theory]
    [InlineData(Types.For, "For", "elsa.for.structure", typeof(Native.For))]
    [InlineData(Types.ForEach, "ForEach", "elsa.foreach.structure", typeof(Native.ForEach))]
    [InlineData(Types.While, "While", "elsa.while.structure", typeof(Native.While))]
    [InlineData(Types.Do, "Do", "elsa.do.structure", typeof(Native.Do))]
    public void A_loop_runs_its_body(string type, string name, string kind, Type native)
    {
        var root = Node("loop", type, structure: Structure(kind, new { body = "body" }), slots: [Slot($"{name}.Body", WriteLine("body", Literal("text", "pass")))]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(native, workflow.Root.Type);
        Assert.Equal("body", Assert.Single(workflow.Root.Children).Id);
    }

    [Fact]
    public void A_for_each_reads_its_collection_as_its_items()
    {
        var root = Node("loop", Types.ForEach, [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", true, "Boolean")],
            Structure("elsa.foreach.structure", new { body = "body" }), [Slot("ForEach.Body", WriteLine("body", Literal("text", "x")))]);

        var workflow = MapPrototype(Executable(root));

        // ExposeIndex passes by name: Native's ForEach hides its index when it is off (spec 1256).
        Assert.Equal(["ExposeIndex", "Items"], workflow.Root.Inputs.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_parallel_forks_its_branches_with_its_threshold()
    {
        var root = Node("par", Types.Parallel, structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "left", activity = "l" }, new { name = "right", activity = "r" } },
                threshold = 1,
            }),
            slots: [Slot("Parallel.Branch[left]", WriteLine("l", Literal("text", "l"))), Slot("Parallel.Branch[right]", WriteLine("r", Literal("text", "r")))]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(["l", "r"], workflow.Root.Children.Select(c => c.Id));
        Assert.Equal(1, Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["Threshold"]).Value!.GetValue<int>());
    }

    [Fact]
    public void A_flowchart_maps_its_connections_its_start_node_and_its_gateways()
    {
        var structure = Structure("elsa.flowchart.structure", new
        {
            connections = new object[]
            {
                new { source = new { nodeId = "start", port = "Done" }, target = new { nodeId = "check" } },
                new { source = new { nodeId = "check", port = "True" }, target = new { nodeId = "join" } },
                new { source = new { nodeId = "check", port = "False" }, target = new { nodeId = "join" } },
            },
            startNodeId = "start",
            nodeMetadata = new Dictionary<string, object> { ["join"] = new { policyKind = "merge" }, ["check"] = new { policyKind = "decision" } },
            connectionMetadata = new Dictionary<string, object>(),
            variables = Array.Empty<object>(),
        });
        // The start node is last in the slot; Native starts at the first child nothing leads to.
        var root = Node("flow", Types.Flowchart, structure: structure, slots:
        [
            Slot("Flowchart.Activities",
                Node("check", Types.If, [Literal("Condition", true, "Boolean")], Structure("elsa.if.structure", new { })),
                WriteLine("join", Literal("text", "joined")),
                WriteLine("start", Literal("text", "go"))),
        ]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(["start", "check", "join"], workflow.Root.Children.Select(c => c.Id));
        Assert.Equal(
            [new Native.Connection("start", "check"), new Native.Connection("check", "join", "True"), new Native.Connection("check", "join", "False")],
            workflow.Root.Connections);
        Assert.Equal(Native.Gateway.Merge, workflow.Root.Gateways["join"]);
        Assert.Equal(Native.Gateway.Decision, workflow.Root.Gateways["check"]);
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
        var executable = new WorkflowExecutable(model.Identity, model.RootActivity, model.ResumeTargets, model.CreatedAt, metadata,
            model.InputContract, model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy,
            model.PersistenceMode, model.WorkflowVariables, model.ValuePolicies);

        Assert.Equal(returns, MapPrototype(executable).ReturnRootResult);
    }

    [Fact]
    public void A_graph_activity_descriptor_becomes_a_graph_boundary_whose_body_sees_only_it()
    {
        var workflow = MapPrototype(Executable(Sequence("root", Graph("approve", out _)), Variable("v-out", "out")));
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
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(executable));
        Assert.Equal("body-output", refusal.Node);
    }

    [Fact]
    public void A_scoped_set_output_requires_an_enclosing_reusable_activity()
    {
        var executable = Executable(ScopedSetOutput("result", Literal(WorkflowIntrinsicInputKeys.Value, 7, "Int32")));
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(executable));
        Assert.Equal("body-output", refusal.Node);
        Assert.Contains("enclosing reusable activity", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("elsa.other", false, null, null, "storage driver")]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Json, true, null, null, "protection policy")]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Json, false, "hidden", null, "protection policy")]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Json, false, null, "retained", "protection policy")]
    public void A_scoped_set_output_refuses_unsupported_storage_or_protection(string driver, bool encrypted, string? redaction, string? retention, string reason)
    {
        var policy = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline,
            requiresEncryption: encrypted, redactionMode: redaction, retentionPolicy: retention);
        var executable = Executable(Sequence("root", Graph("approve", out _, outputDriver: driver, outputPolicy: policy)), Variable("v-out", "out"));

        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(executable));

        Assert.Equal("body-output", refusal.Node);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>A placed reusable activity: its boundary declares an input, a variable, two outputs and an outcome mapping.</summary>
    internal static ExecutableNode Graph(string id, out string body, string? assignedOutputReference = "result",
        RuntimeInputBinding? amount = null, string outputDriver = WellKnownRuntimeDurableValueStorageDrivers.Json, ValueProtectionPolicy? outputPolicy = null,
        string outputType = "Int32", RuntimeInputBinding? assigned = null, ExecutableNode? inner = null, string variable = "total", ValueConversionPlan? capturePlan = null, string capture = "out", bool bindsAmount = true, bool writesResult = true)
    {
        body = "body";
        var descriptor = new
        {
            definitionId = "approve-def", definitionVersionId = "approve-v1", version = "1", templateHash = "sha256:approve", entryNodeId = "body",
            inputs = new[] { new { referenceKey = "amount", type = new { alias = "Int32" }, storageDriverKey = "json", @default = new { syntax = "Literal", value = (object)5 } } },
            variables = new[] { new { referenceKey = "v-total", name = variable, type = new { alias = "Int32" }, storageDriverKey = "json", initialValue = new { syntax = "Input", value = (object)new { referenceKey = "amount" } } } },
            outputs = new[] { new { referenceKey = "result", type = new { alias = outputType }, storageDriverKey = outputDriver }, new { referenceKey = "echo", type = new { alias = "Int32" }, storageDriverKey = "json" } },
            outputMappings = new[] { new { outputReferenceKey = "echo", source = new { syntax = "Variable", value = (object)new { referenceKey = "v-total" } } } },
            requiredInputReferenceKeys = new[] { "amount" },
            requiredOutputReferenceKeys = writesResult ? new[] { "result" } : [],
            outcomeMappings = new[] { new { sourceOutcomeName = "Done", boundaryOutcomeName = "Approved" } },
            completeOutcomes = Array.Empty<object>(),
        };
        ExecutableNode[] before = inner is null ? [] : [inner];
        ExecutableNode[] after = writesResult
            ? [ScopedSetOutput(assignedOutputReference, assigned ?? VariableRead("value", "v-total", policy: outputPolicy), outputDriver, outputType)]
            : [];
        var bodyNode = Sequence("body", [Set("body-set", "v-total", Request("value", "amount")), .. before, .. after]);
        return Node(id, "Acme.Approve", bindsAmount ? [amount ?? Literal("amount", 7, "Int32")] : [], slots: [Slot("activity-graph", bodyNode)],
            captures: [Capture("result", capture, capturePlan)], descriptorType: "elsa.graph-activity", descriptor: descriptor);
    }

    private static ExecutableNode ScopedSetOutput(string? referenceKey, RuntimeInputBinding value,
        string storageDriverKey = WellKnownRuntimeDurableValueStorageDrivers.Json, string typeAlias = "Int32") =>
        new("body-output", "body-output", "elsa.intrinsic.setoutput", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
            JsonSerializer.SerializeToElement(new { kind = "SetOutput", referenceKey, storageDriverKey, type = new TypeReference(typeAlias) },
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

        var workflow = MapPrototype(Executable(root, Variable("v-x", "x")));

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

        var workflow = MapPrototype(Executable(root, Variable("v-a", "answer"), Variable("v-p", "payment")));

        Assert.Equal("value", workflow.Nodes["script"].Captures["answer"]);
        Assert.Equal("Payload", workflow.Nodes["wait"].Captures["payment"]);
    }

    [Fact]
    public void A_dispatch_exposes_the_outputs_the_designer_declares()
    {
        // Spec 1245 FR-004: ChildWorkflowExecutionId, Output and Status, and no Result.
        var root = Sequence("root",
            Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String"), Literal("WaitForCompletion", true, "Boolean")],
                captures: [Capture("Output", "credit"), Capture("Status", "status"), Capture("ChildWorkflowExecutionId", "child")]),
            WriteLine("reader", ResultMember("text", "dispatch", "Output", "Decision")));

        var workflow = MapPrototype(Executable(root, Variable("v-c", "credit"), Variable("v-s", "status"), Variable("v-i", "child")));

        Assert.Equal("Output", workflow.Nodes["dispatch"].Captures["credit"]);
        Assert.Equal("Status", workflow.Nodes["dispatch"].Captures["status"]);
        Assert.Equal("ChildWorkflowExecutionId", workflow.Nodes["dispatch"].Captures["child"]);
        Assert.Equal(new Native.ResultBinding("dispatch", "Output") { Member = new("Decision") }, workflow.Nodes["reader"].Inputs["text"]);
    }

    [Fact]
    public void An_http_endpoint_takes_its_one_method_and_old_defaults()
    {
        var root = Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "orders", "String"), Literal("SupportedMethods", new[] { "post" }), Literal("CanStartWorkflow", true, "Boolean")]),
            Node("get", Types.HttpEndpoint, [Literal("Path", "status", "String")]),
            Node("delay", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")]),
            Node("respond", Types.WriteHttpResponse, [Literal("StatusCode", 201, "Int32"), Result("Body", "http", "ParsedContent")]));

        var workflow = MapPrototype(Executable(root));

        Assert.Equal("POST", ((Native.LiteralBinding)workflow.Nodes["http"].Inputs["Method"]).Value!.GetValue<string>());
        Assert.True(((Native.LiteralBinding)workflow.Nodes["http"].Inputs[Native.NativeStartTriggers.Input]).Value!.GetValue<bool>());
        Assert.Equal("GET", ((Native.LiteralBinding)workflow.Nodes["get"].Inputs["Method"]).Value!.GetValue<string>());
        Assert.Equal(5000L, ((Native.LiteralBinding)workflow.Nodes["delay"].Inputs["Milliseconds"]).Value!.GetValue<long>());
        Assert.Equal(new Native.ResultBinding("http", "Body"), workflow.Nodes["respond"].Inputs["Body"]);
    }

    [Fact]
    public void Can_start_workflow_passes_through_on_http_endpoints_and_events()
    {
        var root = Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "orders", "String"), Literal("CanStartWorkflow", false, "Boolean")]),
            Node("wait", Types.Event, [Literal("EventName", "paid", "String"), Literal("CanStartWorkflow", false, "Boolean")]));

        var workflow = MapPrototype(Executable(root));

        Assert.False(Native.NativeStartTriggers.CanStart(workflow.Nodes["http"]));
        Assert.False(Native.NativeStartTriggers.CanStart(workflow.Nodes["wait"]));
        // At the root Sequence's start, the endpoint is a wait route, not a start route.
        var route = Assert.Single(new Native.HttpRoutes(new Native.WorkflowRegistry().Add(workflow)).Routes);
        Assert.False(route.Start);
    }

    [Fact]
    public void Unbound_start_new_workflows_follows_the_old_defaults()
    {
        var root = Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "orders", "String")]),
            Node("wait", Types.Event, [Literal("EventName", "paid", "String")]),
            Node("nulled", Types.HttpEndpoint, [Literal("Path", "nulled", "String"), Literal("CanStartWorkflow", null, "Boolean")]));

        var workflow = MapPrototype(Executable(root));

        // The old HttpEndpoint declares no default, so unbound it only waits; the old Event's default is true, Native's too.
        Assert.False(Native.NativeStartTriggers.CanStart(workflow.Nodes["http"]));
        Assert.False(Native.NativeStartTriggers.CanStart(workflow.Nodes["nulled"]));
        Assert.True(Native.NativeStartTriggers.CanStart(workflow.Nodes["wait"]));
        Assert.False(workflow.Nodes["wait"].Inputs.ContainsKey(Native.NativeStartTriggers.Input));
        Assert.DoesNotContain(new Native.HttpRoutes(new Native.WorkflowRegistry().Add(workflow)).Routes, route => route.Start);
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

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(new Native.VariableBinding("index"), workflow.Nodes["outer-index"].Inputs["text"]);
        Assert.Equal(new Native.VariableBinding("currentItem"), workflow.Nodes["inner-item"].Inputs["text"]);
    }

    [Theory]
    [InlineData(Types.While, "While", "elsa.while.structure")]
    [InlineData(Types.Do, "Do", "elsa.do.structure")]
    public void A_loop_without_iteration_variables_between_a_body_and_its_for_each_is_looked_through(string type, string name, string kind)
    {
        var root = Node("outer", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "middle" }),
            [Slot("ForEach.Body", Node("middle", type, structure: Structure(kind, new { body = "read" }),
                slots: [Slot($"{name}.Body", WriteLine("read", VariableRead("text", "currentItem", scope: "outer")))]))]);

        var workflow = MapPrototype(Executable(root));

        Assert.Equal(new Native.VariableBinding("currentItem"), workflow.Nodes["read"].Inputs["text"]);
    }

    [Fact]
    public void Registered_http_mapping_preserves_authored_media_type_and_normalizes_the_connection()
    {
        var root = Sequence("root",
            SendHttp("send", [Literal("Url", "https://partner.example/a", "Uri"), Literal("Content", "{\"raw\": 1}", "String"),
                Literal("Connection", new { connection = "partner", type = "http" })]),
            SendHttp("typed", [Literal("Url", "https://partner.example/b", "Uri"), Literal("Content", "x", "String"), Literal("ContentType", "application/json", "String")]),
            SendHttp("empty", [Literal("Url", "https://partner.example/c", "Uri")]));

        var workflow = MapRegisteredHttp(Executable(root));

        Assert.False(workflow.Nodes["send"].Inputs.ContainsKey("ContentType"));
        Assert.Equal("partner", LiteralOf(workflow.Nodes["send"], "Connection")!.GetValue<string>());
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

        var workflow = MapPrototype(Executable(root, Variable("v-last", "last")));

        Assert.Equal(new Native.VariableBinding("currentItem"), workflow.Nodes["item"].Inputs["Value"]);
        Assert.Equal(new Native.VariableBinding("index"), workflow.Nodes["pass"].Inputs["text"]);
    }

    internal static JsonNode? LiteralOf(Native.Node node, string input) => ((Native.LiteralBinding)node.Inputs[input]).Value;
}

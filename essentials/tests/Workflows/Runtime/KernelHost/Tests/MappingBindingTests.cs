using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Each compiled binding source onto its Native binding.</summary>
public sealed class MappingBindingTests
{
    private static Native.Workflow MapReads(params Elsa.Workflows.Runtime.Core.Models.RuntimeInputBinding[] reads)
    {
        var producers = new[]
        {
            Node("http", Types.HttpEndpoint, [Literal("Path", "orders", "String")]),
            Node("wait", Types.Event, [Literal("EventName", "paid", "String")]),
            Node("script", Types.RunJavaScript, [Literal("script", "return 1;", "String")]),
        };
        var consumers = reads.Select((read, index) => WriteLine($"w{index}", read));
        return MapPrototype(Executable(Sequence("root", [.. producers, .. consumers]), Variable("v-order", "order"), Variable("v-n", "n", 1, "Int32")));
    }

    private static Native.Binding Read(Native.Workflow workflow, int index) => workflow.Nodes[$"w{index}"].Inputs["text"];

    [Fact]
    public void Literals_variables_and_request_reads_map_with_their_member_paths()
    {
        var workflow = MapReads(
            Literal("text", "plain", "String"),
            Literal("text", null, "String"),
            VariableRead("text", "v-order"),
            VariableMember("text", "v-order", "customer", "name"),
            Request("text", "Order"),
            RequestMember("text", "Order", "lines", "count"),
            VariableRead("text", "v-n", plan: NumericWidening()));

        Assert.Equal("plain", Assert.IsType<Native.LiteralBinding>(Read(workflow, 0)).Value!.GetValue<string>());
        Assert.Null(Assert.IsType<Native.LiteralBinding>(Read(workflow, 1)).Value);
        Assert.Equal(new Native.VariableBinding("order"), Read(workflow, 2));
        Assert.Equal(new Native.VariableBinding("order") { Member = new("customer.name") }, Read(workflow, 3));
        Assert.Equal(new Native.VariableBinding("input", "Order"), Read(workflow, 4));
        Assert.Equal(new Native.VariableBinding("input", "Order") { Member = new("lines.count") }, Read(workflow, 5));
        Assert.Equal(new Native.ConvertedBinding(new Native.VariableBinding("n"), new(Native.ConversionKind.Number)), Read(workflow, 6));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_legacy_request_path_is_refused_at_the_reading_input(bool expressionParameter)
    {
        var binding = expressionParameter
            ? Expression("text", "JavaScript", "customer", "String", new Dictionary<string, ExpressionParameterBinding>
            {
                ["customer"] = new WorkflowRequestExpressionParameterBinding("customer-id", "CustomerId")
            })
            : new RuntimeInputBinding("text", new("String"), Durable, RuntimeInputBindingSource.WorkflowRequest,
                workflowRequest: new RuntimeWorkflowRequestReference("customer-id", "CustomerId"));

        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapReads(binding));
        Assert.Equal("w0", refusal.Node);
        Assert.Equal("text", refusal.Input);
        Assert.Equal("A request read by a legacy path does not run on this host. Select the member instead.", refusal.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_executables_UndefinedAsNull_policy_maps_onto_the_workflow(bool undefinedAsNull)
    {
        // Spec 1232: the kernel's expression and script requests read the policy from the workflow.
        var executable = WithUndefinedAsNull(Executable(Sequence("root", WriteLine("w", Literal("text", "plain", "String")))), undefinedAsNull);

        Assert.Equal(undefinedAsNull, MapPrototype(executable).UndefinedAsNull);
    }

    [Fact]
    public void Result_reads_map_through_each_activity_projection()
    {
        var workflow = MapReads(
            Result("text", "wait", "Payload"),
            ResultMember("text", "wait", "Payload", "amount"),
            Result("text", "wait", "Result"),
            ResultMember("text", "http", "Request", "method"),
            Result("text", "http", "ParsedContent"),
            Result("text", "script", "result"));

        Assert.Equal(new Native.ResultBinding("wait", "Payload"), Read(workflow, 0));
        Assert.Equal(new Native.ResultBinding("wait", "Payload") { Member = new("amount") }, Read(workflow, 1));
        Assert.Equal(new Native.ResultBinding("wait", "EventName"), Read(workflow, 2));
        Assert.Equal(new Native.ResultBinding("http", "Request") { Member = new("method") }, Read(workflow, 3));
        Assert.Equal(new Native.ResultBinding("http", "Body"), Read(workflow, 4));
        Assert.Equal(new Native.ResultBinding("script", "value"), Read(workflow, 5));
    }

    [Fact]
    public void An_expression_becomes_a_host_expression_with_its_parameters_and_the_reading_inputs_result_type()
    {
        var parameters = new Dictionary<string, ExpressionParameterBinding>
        {
            ["order"] = new VariableExpressionParameterBinding(WorkflowScope, "v-order"),
            ["request"] = new WorkflowRequestExpressionParameterBinding("Order"),
            ["paid"] = new ActivityResultExpressionParameterBinding("wait", "Payload"),
            ["greeting"] = new LiteralExpressionParameterBinding(System.Text.Json.JsonSerializer.SerializeToElement("Hello")),
            ["instance"] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.InstanceId),
            ["correlation"] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.CorrelationId),
        };
        var workflow = MapReads(
            Expression("text", "JavaScript", "`${greeting} ${order.name}`", "String", parameters, options: new { strict = true }),
            Expression("text", "Liquid", "{{ greeting }}", "String"));

        var script = Assert.IsType<Native.HostExpressionBinding>(Read(workflow, 0));
        Assert.Equal(("JavaScript", "`${greeting} ${order.name}`", "String"), (script.Language, script.Text, script.ResultType));
        Assert.True(script.Options!["strict"]!.GetValue<bool>());
        var mapped = script.Parameters.ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal(new Native.VariableBinding("order"), mapped["order"]);
        Assert.Equal(new Native.VariableBinding("input", "Order"), mapped["request"]);
        Assert.Equal(new Native.ResultBinding("wait", "Payload"), mapped["paid"]);
        Assert.Equal("Hello", Assert.IsType<Native.LiteralBinding>(mapped["greeting"]).Value!.GetValue<string>());
        Assert.Equal(new Native.InstanceBinding(Native.InstanceField.Id), mapped["instance"]);
        Assert.Equal(new Native.InstanceBinding(Native.InstanceField.CorrelationId), mapped["correlation"]);

        var liquid = Assert.IsType<Native.HostExpressionBinding>(Read(workflow, 1));
        Assert.Equal(("Liquid", "String"), (liquid.Language, liquid.ResultType));
        Assert.Empty(liquid.Parameters);
        Assert.Null(liquid.Options);
    }

    [Fact]
    public void A_marked_expression_carries_its_candidates_and_an_unmarked_one_carries_none()
    {
        // Spec 1222 FR-008, FR-013: publication reports what a computed read could reach; each candidate maps to the
        // Native variable that serves it, under the name the script asks for.
        var fallback = new VariableReadFallback([
            new("order", WorkflowScope, "v-order"),
            new("n", WorkflowScope, "v-n"),
            new("order", WorkflowScope, "v-n")]);
        var workflow = MapReads(
            Expression("text", "JavaScript", "variables[args.key]", "String", fallback: fallback),
            Expression("text", "JavaScript", "'plain'", "String"));

        var marked = Assert.IsType<Native.HostExpressionBinding>(Read(workflow, 0));
        Assert.Equal(new Native.HostVariableRead[] { new("order", "order"), new("n", "n") }, marked.VariableReads);
        Assert.Null(Assert.IsType<Native.HostExpressionBinding>(Read(workflow, 1)).VariableReads);
    }

    [Fact]
    public void A_candidate_resolves_where_the_node_is_in_a_loop_and_in_a_reusable_activitys_body()
    {
        // A loop's iteration variable is a candidate its loop declares. Placement rewrites the scope of a body's own
        // variable to the placed boundary's id, and a workflow variable is no candidate a body can reach.
        var inLoop = new VariableReadFallback([new("currentItem", "each", "currentItem"), new("order", WorkflowScope, "v-order")]);
        var inBody = new VariableReadFallback([new("total", "approve", "v-total"), new("order", WorkflowScope, "v-order")]);
        var root = Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "item" }),
                [Slot("ForEach.Body", WriteLine("item", Expression("text", "JavaScript", "variables[args.key]", "String", fallback: inLoop)))]),
            MappingStructureTests.Graph("approve", out _, assigned: Expression("value", "JavaScript", "variables[args.key]", "Int32", fallback: inBody)));
        var workflow = MapPrototype(Executable(root, Variable("v-order", "order"), Variable("v-out", "out")));

        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("order", "order") },
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["item"].Inputs["text"]).VariableReads);
        var body = Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["body-output"].Inputs["Value"]).VariableReads!;
        Assert.Equal(new Native.HostVariableRead("total", "total"), body[0]);
        Assert.Equal(("order", (string?)null), (body[1].Name, body[1].Variable));
        Assert.Contains("is not a variable of the reusable activity 'approve'", body[1].Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_marker_without_candidates_maps_every_variable_visible_to_the_node()
    {
        // Spec 1222 FR-008: placement marks a script in a reusable activity's body without candidates, because
        // publication does not resolve its reads. Every read is then served from what the node sees: the iteration
        // variables of the loops around it, then the body's own variables, or the workflow's outside a body.
        var all = new VariableReadFallback([]);
        var root = Sequence("root",
            WriteLine("plain", Expression("text", "JavaScript", "variables.n", "String", fallback: all)),
            Node("each", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "item" }),
                [Slot("ForEach.Body", WriteLine("item", Expression("text", "JavaScript", "variables.currentItem", "String", fallback: all)))]),
            MappingStructureTests.Graph("approve", out _, assigned: Expression("value", "JavaScript", "variables.total", "Int32", fallback: all)));
        var workflow = MapPrototype(Executable(root, Variable("v-order", "order"), Variable("v-n", "n", 1, "Int32"), Variable("v-out", "out")));

        IEnumerable<(string, string?)> Reads(string node, string input) =>
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes[node].Inputs[input]).VariableReads!.Select(read => (read.Name, read.Variable));
        Assert.Equal([("n", "n"), ("order", "order"), ("out", "out")], Reads("plain", "Text"));
        Assert.Equal([("currentItem", "currentItem"), ("currentIndex", "currentIndex"), ("n", "n"), ("order", "order"), ("out", "out")], Reads("item", "Text"));
        // The body sees only its own variables, not the workflow's.
        Assert.Equal([("total", "total")], Reads("body-output", "Value"));
    }

    [Fact]
    public void A_marker_without_candidates_follows_the_loops_inside_a_body_and_not_the_ones_around_it()
    {
        var all = new VariableReadFallback([]);
        ExecutableNode Each(string id, string child, bool exposeIndex, ExecutableNode body) => Node(id, Types.ForEach,
            [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", exposeIndex, "Boolean")], Structure("elsa.foreach.structure", new { body = child }),
            [Slot("ForEach.Body", body)]);
        // A loop in the body: the script sees the loop's variables and the body's.
        var inner = Each("in-body", "line", true, WriteLine("line", Expression("text", "JavaScript", "variables.currentItem", "String", fallback: all)));
        // A loop around the placed activity: the body sees none of it.
        var root = Each("around", "approve", true,
            MappingStructureTests.Graph("approve", out _, assigned: Expression("value", "JavaScript", "variables.total", "Int32", fallback: all), inner: inner));
        var workflow = MapPrototype(Executable(root, Variable("v-out", "out")));

        IEnumerable<(string, string?)> Reads(string node, string input) =>
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes[node].Inputs[input]).VariableReads!.Select(read => (read.Name, read.Variable));
        Assert.Equal([("currentItem", "currentItem"), ("currentIndex", "currentIndex"), ("total", "total")], Reads("line", "Text"));
        Assert.Equal([("total", "total")], Reads("body-output", "Value"));
    }

    [Fact]
    public void A_marker_without_candidates_lists_no_index_of_a_ForEach_that_does_not_expose_it()
    {
        // A ForEach whose ExposeIndex is the literal false declares no currentIndex, at publication and in Native alike
        // (spec 1256): a script reads undefined there, or the index of a loop further out that exposes one.
        var all = new VariableReadFallback([]);
        ExecutableNode Each(string id, string child, bool exposeIndex, ExecutableNode body) => Node(id, Types.ForEach,
            [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", exposeIndex, "Boolean")], Structure("elsa.foreach.structure", new { body = child }),
            [Slot("ForEach.Body", body)]);
        ExecutableNode Line(string id) => WriteLine(id, Expression("text", "JavaScript", "variables.currentIndex", "String", fallback: all));
        ExecutableNode Count(string id, string child, ExecutableNode body) => Node(id, Types.For,
            [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = child }), [Slot("For.Body", body)]);
        var root = Sequence("root",
            Each("hidden", "alone", false, Line("alone")),
            Each("outer", "inner", true, Each("inner", "nested", false, Line("nested"))),
            Each("hidden-outer", "exposing-inner", false, Each("exposing-inner", "served", true, Line("served"))),
            Each("both-outer", "both-inner", false, Each("both-inner", "neither", false, Line("neither"))),
            Each("a1", "a2", true, Each("a2", "a3", false, Each("a3", "innermost-served", true, Line("innermost-served")))),
            Each("b1", "b2", false, Each("b2", "b3", true, Each("b3", "middle-served", false, Line("middle-served")))),
            Each("c1", "c2", false, Count("c2", "c3", Each("c3", "through-count", true, Line("through-count")))),
            Each("d1", "d2", true, Count("d2", "d3", Each("d3", "count-between", false, Line("count-between")))),
            // A body's own variable of that name, under a loop in the body that hides its index.
            MappingStructureTests.Graph("approve", out _, variable: "currentIndex", inner: Each("in-body", "shadowed", false, Line("shadowed"))));
        var workflow = MapPrototype(Executable(root, Variable("v-out", "out")));

        // Outside the body each list ends with the workflow's variable, which the placed activity's capture needs.
        IReadOnlyList<Native.HostVariableRead> All(string node) => Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes[node].Inputs["text"]).VariableReads!;
        IReadOnlyList<Native.HostVariableRead> Reads(string node)
        {
            Assert.Equal(new Native.HostVariableRead("out", "out"), All(node)[^1]);
            return [.. All(node).SkipLast(1)];
        }
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem") }, Reads("alone"));
        // The inner loop hides its index, so the outer loop's is read.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex") }, Reads("nested"));
        // The inner loop exposes its index, so that one is served, whatever the outer loop does.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex") }, Reads("served"));
        // Neither loop declares an index, so the name is no variable at all: it reads undefined, as for one hidden loop.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem") }, Reads("neither"));
        // Three loops: the innermost exposes its index, so it is served and the outermost one's adds nothing.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex") }, Reads("innermost-served"));
        // The innermost hides its index, so the middle loop's is read, and the outermost one's adds nothing.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex") }, Reads("middle-served"));
        // A For between two ForEach loops adds its own index and changes nothing about theirs.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex"), new("index", "index") }, Reads("through-count"));
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("index", "index"), new("currentIndex", "currentIndex") }, Reads("count-between"));
        // Inside the body the list is the loop's item and the body's own variable, which the loop no longer hides; no
        // workflow variable is in it.
        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("currentIndex", "currentIndex") }, All("shadowed"));
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData(" False ", false)]
    [InlineData("true", true)]
    public void An_index_switch_written_as_text_hides_the_index_as_publication_reads_it(string exposeIndex, bool listed)
    {
        var line = WriteLine("line", Expression("text", "JavaScript", "variables.currentIndex", "String", fallback: new VariableReadFallback([])));
        var root = Node("each", Types.ForEach, [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", exposeIndex, "String")],
            Structure("elsa.foreach.structure", new { body = "line" }), [Slot("ForEach.Body", line)]);
        var workflow = MapPrototype(Executable(root));

        var names = Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["line"].Inputs["text"]).VariableReads!.Select(read => read.Name);
        Assert.Equal(listed, names.Contains("currentIndex"));
    }

    [Fact]
    public void A_bodys_own_variable_is_read_under_the_placed_boundarys_scope()
    {
        // Placement rewrites the scope of a body's own variable to the placed boundary's id, for a plain read and for
        // a pinned parameter alike.
        var pinned = new Dictionary<string, ExpressionParameterBinding> { ["variables.total"] = new VariableExpressionParameterBinding("approve", "v-total", ExpressionParameterSurfaces.Variables) };
        var plain = MapPrototype(Executable(MappingStructureTests.Graph("approve", out _, assigned: VariableRead("value", "v-total", scope: "approve")), Variable("v-out", "out")));
        var script = MapPrototype(Executable(MappingStructureTests.Graph("approve", out _,
            assigned: Expression("value", "JavaScript", "variables.total", "Int32", parameters: pinned)), Variable("v-out", "out")));

        Assert.Equal(new Native.VariableBinding("total"), plain.Nodes["body-output"].Inputs["Value"]);
        var parameter = Assert.Single(Assert.IsType<Native.HostExpressionBinding>(script.Nodes["body-output"].Inputs["Value"]).Parameters);
        Assert.Equal(new Native.HostParameter("variables.total", new Native.VariableBinding("total")), parameter);
    }

    [Theory]
    [InlineData("currentIndex", false, false, false)]
    [InlineData("currentItem", false, false, true)]
    [InlineData("index", false, false, false)]
    [InlineData("total", false, false, false)]
    [InlineData("index", true, false, true)]
    [InlineData("currentIndex", true, false, false)]
    [InlineData("currentItem", false, true, true)]
    [InlineData("index", true, true, true)]
    [InlineData("total", false, true, false)]
    public void A_bodys_variable_named_as_a_loops_own_is_refused_where_that_loop_would_hide_it(string name, bool counted, bool set, bool refused)
    {
        // Publication binds a read or a Set to the body's variable by its key. Native resolves by name, innermost first.
        // Its ForEach declares currentItem, and currentIndex unless ExposeIndex is off (here it is), and its For declares
        // index, so inside the loop it would use the loop's value.
        var inside = set ? Set("inside", "v-total", Literal("value", 1, "Int32")) : WriteLine("inside", VariableRead("text", "v-total", scope: "approve"));
        var loop = counted
            ? Node("loop", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = "inside" }), [Slot("For.Body", inside)])
            : Node("loop", Types.ForEach, [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", false, "Boolean")],
                Structure("elsa.foreach.structure", new { body = "inside" }), [Slot("ForEach.Body", inside)]);
        Native.Workflow Map() => MapPrototype(Executable(MappingStructureTests.Graph("approve", out _, variable: name, inner: loop), Variable("v-out", "out")));

        if (!refused)
        {
            var mapped = Map().Nodes["inside"];
            if (!set) Assert.Equal(new Native.VariableBinding(name), mapped.Inputs["text"]);
            return;
        }
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => Map());
        Assert.Contains($"Variable '{name}' of the reusable activity 'approve' is used inside loop 'loop'", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_candidate_this_host_does_not_map_keeps_its_refusal_and_does_not_refuse_the_workflow()
    {
        // A read of a variable this host does not map is refused when mapped. A computed read may never reach such a
        // candidate, so mapping keeps why instead, and the step faults only when a script reads it (FR-017's rule for a
        // value a script may not have).
        var fallback = new VariableReadFallback([
            new("order", WorkflowScope, "v-order"),
            new("local", "root", "v-local"),
            new("ghost", WorkflowScope, "v-ghost")]);
        var workflow = MapPrototype(Executable(
            Sequence("root", WriteLine("w0", Expression("text", "JavaScript", "variables[args.key]", "String", fallback: fallback))),
            Variable("v-order", "order")));

        var reads = Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["w0"].Inputs["text"]).VariableReads!;
        Assert.Equal(new Native.HostVariableRead("order", "order"), reads[0]);
        Assert.Equal(["local", "ghost"], reads.Skip(1).Select(read => read.Name));
        Assert.All(reads.Skip(1), read => Assert.Null(read.Variable));
        Assert.Contains("declared on container 'root'", reads[1].Refusal, StringComparison.Ordinal);
        Assert.Contains("'v-ghost' is not a workflow variable", reads[2].Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dispatch_names_the_definition_as_given()
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Request("Inputs", "Order"), Literal("WaitForCompletion", true, "Boolean")])));

        Assert.Equal(typeof(Native.DispatchWorkflow), workflow.Root.Type);
        Assert.Equal("invoicing", Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["Workflow"]).Value!.GetValue<string>());
        Assert.Equal(new Native.VariableBinding("input", "Order"), workflow.Root.Inputs["Input"]);
        Assert.True(Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["WaitForCompletion"]).Value!.GetValue<bool>());
    }

    [Fact]
    public void A_dispatch_keeps_its_correlation_id()
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", true, "Boolean"),
                Literal("CorrelationId", "acme-42", "String")])));

        Assert.Equal("acme-42", Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["CorrelationId"]).Value!.GetValue<string>());
    }

    [Fact]
    public void An_event_keeps_its_correlation_id_and_match_deadline()
    {
        var workflow = MapPrototype(Executable(Node("wait", Types.Event,
            [Literal("EventName", "paid", "String"), Literal("CanStartWorkflow", false, "Boolean"), Request("CorrelationId", "Order"),
                Literal("ExpiresAt", "2026-12-31T00:00:00+00:00", "DateTimeOffset")])));

        Assert.Equal(typeof(Native.Event), workflow.Root.Type);
        Assert.Equal(new Native.VariableBinding("input", "Order"), workflow.Root.Inputs["CorrelationId"]);
        Assert.Equal("2026-12-31T00:00:00+00:00", Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["ExpiresAt"]).Value!.GetValue<string>());
    }

    [Fact]
    public void A_publish_event_keeps_its_correlation_id_and_local_flag()
    {
        var workflow = MapPrototype(Executable(Node("publish", Types.PublishEvent,
            [Literal("EventName", "paid", "String"), Literal("CorrelationId", "order-1", "String"), Literal("IsLocalEvent", true, "Boolean")])));

        Assert.Equal(typeof(Native.PublishEvent), workflow.Root.Type);
        Assert.Equal("order-1", Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["CorrelationId"]).Value!.GetValue<string>());
        Assert.True(Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["IsLocalEvent"]).Value!.GetValue<bool>());
    }
}

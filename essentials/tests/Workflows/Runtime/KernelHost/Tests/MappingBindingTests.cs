using Elsa.Expressions.Core.Models;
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
        return NativeExecutableMapper.Map(Executable(Sequence("root", [.. producers, .. consumers]), Variable("v-order", "order"), Variable("v-n", "n", 1, "Int32")));
    }

    private static Native.Binding Read(Native.Workflow workflow, int index) => workflow.Nodes[$"w{index}"].Inputs["Text"];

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
        Assert.Equal(new Native.VariableBinding("order", "customer.name"), Read(workflow, 3));
        Assert.Equal(new Native.VariableBinding("input", "Order"), Read(workflow, 4));
        Assert.Equal(new Native.VariableBinding("input", "Order.lines.count"), Read(workflow, 5));
        Assert.Equal(new Native.VariableBinding("n"), Read(workflow, 6));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_executables_UndefinedAsNull_policy_maps_onto_the_workflow(bool undefinedAsNull)
    {
        // Spec 1232: the kernel's expression and script requests read the policy from the workflow.
        var executable = WithUndefinedAsNull(Executable(Sequence("root", WriteLine("w", Literal("text", "plain", "String")))), undefinedAsNull);

        Assert.Equal(undefinedAsNull, NativeExecutableMapper.Map(executable).UndefinedAsNull);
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
        Assert.Equal(new Native.ResultBinding("wait", "Payload.amount"), Read(workflow, 1));
        Assert.Equal(new Native.ResultBinding("wait", "EventName"), Read(workflow, 2));
        Assert.Equal(new Native.ResultBinding("http", "Method"), Read(workflow, 3));
        Assert.Equal(new Native.ResultBinding("http", "Body"), Read(workflow, 4));
        Assert.Equal(new Native.ResultBinding("script", "Value"), Read(workflow, 5));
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
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-order", "order"), Variable("v-out", "out")));

        Assert.Equal(new Native.HostVariableRead[] { new("currentItem", "currentItem"), new("order", "order") },
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["item"].Inputs["Text"]).VariableReads);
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
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-order", "order"), Variable("v-n", "n", 1, "Int32"), Variable("v-out", "out")));

        IEnumerable<(string, string?)> Reads(string node, string input) =>
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes[node].Inputs[input]).VariableReads!.Select(read => (read.Name, read.Variable));
        Assert.Equal([("n", "n"), ("order", "order"), ("out", "out")], Reads("plain", "Text"));
        Assert.Equal([("currentItem", "currentItem"), ("currentIndex", "currentIndex"), ("n", "n"), ("order", "order"), ("out", "out")], Reads("item", "Text"));
        // The body sees only its own variables, not the workflow's.
        Assert.Equal([("total", "total")], Reads("body-output", "Value"));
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
        var workflow = NativeExecutableMapper.Map(Executable(
            Sequence("root", WriteLine("w0", Expression("text", "JavaScript", "variables[args.key]", "String", fallback: fallback))),
            Variable("v-order", "order")));

        var reads = Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["w0"].Inputs["Text"]).VariableReads!;
        Assert.Equal(new Native.HostVariableRead("order", "order"), reads[0]);
        Assert.Equal(["local", "ghost"], reads.Skip(1).Select(read => read.Name));
        Assert.All(reads.Skip(1), read => Assert.Null(read.Variable));
        Assert.Contains("declared on container 'root'", reads[1].Refusal, StringComparison.Ordinal);
        Assert.Contains("'v-ghost' is not a workflow variable", reads[2].Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dispatch_names_the_definition_as_given()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Request("Inputs", "Order"), Literal("WaitForCompletion", true, "Boolean")])));

        Assert.Equal(typeof(Native.DispatchWorkflow), workflow.Root.Type);
        Assert.Equal("invoicing", Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["Workflow"]).Value!.GetValue<string>());
        Assert.Equal(new Native.VariableBinding("input", "Order"), workflow.Root.Inputs["Input"]);
        Assert.True(Assert.IsType<Native.LiteralBinding>(workflow.Root.Inputs["WaitForCompletion"]).Value!.GetValue<bool>());
    }
}

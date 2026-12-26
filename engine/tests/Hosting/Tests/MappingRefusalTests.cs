using Elsa.Workflows.Engine.Serving;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What the engine does not run is refused with its code, naming the node and, for a binding, the input.</summary>
public sealed class MappingRefusalTests
{
    private static NativeMappingRefusedException Refused(ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
        Assert.Throws<NativeMappingRefusedException>(() => MapShipped(Executable(root, variables)));

    private static void AssertActivity(NativeMappingRefusedException refused, string node)
    {
        Assert.Equal((NativeMappingRefusedException.ActivityUnsupported, node, (string?)null), (refused.Code, refused.Node, refused.Input));
        Assert.Contains($"'{node}'", refused.Message, StringComparison.Ordinal);
    }

    private static void AssertBinding(NativeMappingRefusedException refused, string node, string input) =>
        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, node, (string?)input), (refused.Code, refused.Node, refused.Input));

    private static ExecutableNode Reading(RuntimeInputBinding read) => Sequence("root", WriteLine("reader", read));

    [Fact]
    public void A_module_refusal_reaches_publication_with_the_node_named()
    {
        const string reason = "Compensation is unavailable on the workflow engine. Replace this activity to publish the workflow.";
        var descriptor = new Elsa.Activities.ActivityDescriptor(Types.CompensationScope, BuiltInVersion, Elsa.Activities.ActivityKind.Composite,
            [], [], ["Done"], [], null, false, Elsa.Activities.SideEffectProfile.External, false, false, null, new("Compensation Scope"));
        var registry = new Elsa.Activities.ActivityRegistry([new Elsa.Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Publication must not create activities."), reason)]);
        var executable = Executable(Node("compensate", Types.CompensationScope));
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry));

        AssertActivity(refused, "compensate");
        Assert.Equal(reason, refused.Reason);
    }

    [Fact]
    public void An_unknown_activity_type_is_refused() =>
        AssertActivity(Refused(Sequence("root", Node("custom", "Acme.Activities.Unknown"))), "custom");

    [Theory]
    [InlineData(WorkflowIntrinsicKind.Merge)]
    [InlineData(WorkflowIntrinsicKind.Reduce)]
    [InlineData(WorkflowIntrinsicKind.Return)]
    [InlineData(WorkflowIntrinsicKind.Control)]
    public void An_intrinsic_outside_release_1_is_refused(WorkflowIntrinsicKind kind)
    {
        var node = kind switch
        {
            WorkflowIntrinsicKind.Merge or WorkflowIntrinsicKind.Reduce =>
                Intrinsic("intrinsic", kind, new RuntimeVariableReference("v-x", WorkflowScope), Literal(WorkflowIntrinsicInputKeys.Value, 1)),
            WorkflowIntrinsicKind.Return => Intrinsic("intrinsic", kind, null, Literal(WorkflowIntrinsicInputKeys.Value, 1)),
            _ => Intrinsic("intrinsic", kind, null, Literal(WorkflowIntrinsicInputKeys.Outcome, "Done", "String")),
        };

        var refused = Refused(Sequence("root", node), Variable("v-x", "x"));

        AssertActivity(refused, "intrinsic");
        Assert.Contains($"{kind} does not run on this host", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_read_is_refused() => AssertBinding(Refused(Reading(Secret("text", "api-key"))), "reader", "text");

    [Fact]
    public void An_uninstalled_user_task_cannot_fall_back_to_a_native_wait()
    {
        var task = Executable(Node("review", "Elsa.CreateUserTask",
            [Literal("Actions", new[] { "Approve", "Reject" }), Literal("Title", "Review purchase")]));
        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(task, EngineHostCapabilities.All,
            definition: null, activityRegistry: FixtureActivityRegistry(EngineHostCapabilities.All)));
        AssertActivity(refused, "review");
        Assert.Contains("Elsa.CreateUserTask", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_member_segment_with_a_dot_is_refused() =>
        AssertBinding(Refused(Reading(VariableMember("text", "v-order", "address", "zip.code")), Variable("v-order", "order")), "reader", "text");

    [Fact]
    public void A_request_member_key_with_a_dot_is_refused() =>
        AssertBinding(Refused(Reading(Request("text", "order.id"))), "reader", "text");

    [Fact]
    public void A_conversion_this_host_cannot_apply_as_the_designer_does_is_refused_naming_it()
    {
        // #6694: the host applies the plans publication pins. What it cannot apply faithfully stays refused, by name: the XML
        // profile and JSON into a registered type (both need the host's type registry), and a plan whose types are not the
        // ones its operation converts.
        var xml = Refused(Reading(VariableRead("text", "v-n", plan: Plan("String", "AcmeOrder", ValueConversionOperation.Profile, ValueRepresentation.FormattedContent, "elsa.xml"))), Variable("v-n", "n"));
        var typed = Refused(Reading(VariableRead("text", "v-n", plan: JsonPlan("AcmeOrder"))), Variable("v-n", "n"));
        var list = Refused(Reading(VariableRead("text", "v-n", plan: Plan("Any", "String", ValueConversionOperation.Profile, ValueRepresentation.StructuredValue, "elsa.json", targetKind: CollectionKind.List))), Variable("v-n", "n"));
        var whole = Refused(Reading(VariableRead("text", "v-n", plan: Plan("Int32", "String", ValueConversionOperation.NumericToString))), Variable("v-n", "n", 1, "Int32"));

        AssertBinding(xml, "reader", "text");
        Assert.Contains("This host applies no elsa.xml@1 conversion from String to AcmeOrder: this host does not know the conversion. Remove the conversion, or read a value of the input's type.", xml.Message, StringComparison.Ordinal);
        AssertBinding(typed, "reader", "text");
        Assert.Contains("This host applies no elsa.json@1 conversion from Any to AcmeOrder: this host reads JSON into Any, JsonObject, JsonArray, Boolean, String or a number only.", typed.Message, StringComparison.Ordinal);
        AssertBinding(list, "reader", "text");
        Assert.Contains("This host applies no elsa.json@1 conversion from Any to List of String:", list.Message, StringComparison.Ordinal);
        AssertBinding(whole, "reader", "text");
        Assert.Contains("This host applies no NumericToString conversion from Int32 to String: only a Double is written as text, into a String.", whole.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_container_scoped_variable_is_refused() =>
        AssertBinding(Refused(Reading(VariableRead("text", "v-local", scope: "root")), Variable("v-order", "order")), "reader", "text");

    [Fact]
    public void A_transient_variable_read_is_refused() =>
        AssertBinding(Refused(Reading(VariableRead("text", "v-order", policy: ValueProtectionPolicy.Transient)), Variable("v-order", "order")), "reader", "text");

    [Fact]
    public void An_unknown_variable_is_refused() =>
        AssertBinding(Refused(Reading(VariableRead("text", "v-missing"))), "reader", "text");

    [Fact]
    public void An_expression_parameter_with_a_conversion_this_host_cannot_apply_or_that_reads_a_container_variable_is_refused()
    {
        var converting = Expression("text", "JavaScript", "n", "String",
            new Dictionary<string, ExpressionParameterBinding> { ["n"] = new VariableExpressionParameterBinding(WorkflowScope, "v-n") },
            new Dictionary<string, ValueConversionPlan> { ["n"] = JsonPlan("AcmeOrder") });
        var refused = Refused(Reading(converting), Variable("v-n", "n", 1, "Int32"));
        AssertBinding(refused, "reader", "text");
        Assert.Contains("This host applies no elsa.json@1 conversion for parameter 'n' from Any to AcmeOrder:", refused.Message, StringComparison.Ordinal);

        var local = Expression("text", "JavaScript", "n", "String",
            new Dictionary<string, ExpressionParameterBinding> { ["n"] = new VariableExpressionParameterBinding("root", "v-n") });
        AssertBinding(Refused(Reading(local), Variable("v-n", "n", 1, "Int32")), "reader", "text");
    }

    [Fact]
    public void An_expression_language_without_an_installed_handler_is_refused() =>
        AssertBinding(Assert.Throws<NativeMappingRefusedException>(() =>
            MapShipped(Executable(Reading(Expression("text", "CSharp", "1", "String"))),
                EngineHostCapabilities.All with { SupportsExpressionLanguage = _ => false })), "reader", "text");

    [Fact]
    public async Task An_unknown_registered_primitive_input_faults_before_execution()
    {
        var node = WriteLine("w", Literal("text", "hi")).With(Literal("color", "red", "String"));
        var run = await NativeTurn.StartAsync(MapShipped(Executable(node)));

        Assert.Equal(Elsa.Workflows.Engine.Contracts.ActorStatus.Faulted, run.Status);
        Assert.Equal("hosted.input-unknown", run.SubStatus);
    }

    [Fact]
    public void A_flowchart_policy_the_engine_does_not_have_is_refused_naming_the_node()
    {
        var structure = Structure("elsa.flowchart.structure", new
        {
            connections = Array.Empty<object>(),
            nodeMetadata = new Dictionary<string, object> { ["a"] = new { policyKind = "implicitActivationJoin" } },
        });
        var root = Node("flow", Types.Flowchart, structure: structure, slots: [Slot("Flowchart.Activities", WriteLine("a", Literal("text", "a")))]);

        AssertActivity(Refused(root), "a");
    }

    [Fact]
    public void A_result_read_of_a_projection_the_engine_does_not_produce_is_refused() =>
        AssertBinding(Refused(Sequence("root",
            Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String")]),
            WriteLine("reader", Result("text", "dispatch", "Terminal")))), "reader", "text");

    [Fact]
    public void A_capture_into_a_variable_the_node_cannot_see_is_refused()
    {
        var refused = Refused(Sequence("root",
            Node("script", Types.RunJavaScript, [Literal("script", "1", "String")], captures: [Capture("result", "nowhere")])));

        AssertBinding(refused, "script", "result");
        Assert.Contains("variable 'nowhere'", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("variable:", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("return variables.order;")]
    [InlineData("variables.total = args.total; return 1;")]
    [InlineData("setVariable('total', 1);")]
    [InlineData("const name = args.name; return getVariable(name);")]
    [InlineData("return complete(args.total, ['approve']);")]
    [InlineData("const variables = 1;")]
    [InlineData("return globalThis.variables;")]
    public void A_script_that_uses_workflow_variables_maps_on_a_host_with_every_capability(string script)
    {
        // #6792, spec 1264: the host gives a script its workflow state, so publishing no longer refuses one that reads or
        // writes variables (the #5888 refusal is gone): the node maps with the state its pinned plans give it.
        var metadata = new Dictionary<string, string>
        {
            [Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
            [Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
        };
        var executable = Executable(Sequence("root", Node("script", Types.RunJavaScript, [Literal("Script", script, "String")], metadata: metadata)),
            Variable("v-total", "total"));

        var node = MapShipped(executable, EngineHostCapabilities.All).Nodes["script"];

        Assert.Equal(typeof(Elsa.Workflows.Engine.Model.RegisteredLeaf), node.Type);
        Assert.Equal(new Elsa.Workflows.Engine.Model.HostVariableRead("total", "total"), Assert.Single(node.Script!.Variables));
    }

    [Fact]
    public void Two_workflow_variables_of_one_name_are_refused()
    {
        var refused = Refused(Sequence("root", WriteLine("w", Literal("text", "hi"))), Variable("v-1", "index"), Variable("v-2", "index"));

        AssertBinding(refused, "root", "index");
        Assert.Contains("Two workflow variables are named 'index', and this host names variables. Rename one of them.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_capture_with_a_conversion_the_host_does_not_apply_is_refused()
    {
        // #6694: a capture's conversion is applied when it is written. JSON into a registered type needs the host's type
        // registry, and formatted content is converted by a profile only, so both stay refused, by name.
        var typed = Assert.Throws<NativeMappingRefusedException>(() => MapRegisteredHttp(Executable(
            Sequence("root", SendHttp("send", [Literal("Url", "https://partner.example", "Uri")],
                captures: [Capture("ResponseBody", "order", JsonText("AcmeOrder"))])), Variable("v-o", "order"))));
        var formatted = Assert.Throws<NativeMappingRefusedException>(() => MapRegisteredHttp(Executable(
            Sequence("root", SendHttp("send", [Literal("Url", "https://partner.example", "Uri")],
                captures: [Capture("ResponseBody", "status", Plan("String", "Any", ValueConversionOperation.CanonicalAny, ValueRepresentation.FormattedContent))])),
            Variable("v-s", "status"))));

        AssertBinding(typed, "send", "ResponseBody");
        Assert.Contains("This host applies no elsa.json@1 conversion from String to AcmeOrder: this host reads JSON into Any, JsonObject, JsonArray, Boolean, String or a number only.", typed.Message, StringComparison.Ordinal);
        AssertBinding(formatted, "send", "ResponseBody");
        Assert.Contains("This host applies no CanonicalAny conversion from String to Any: formatted content is converted by a profile only.", formatted.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("status")]
    [InlineData("outputs")]
    public void A_dispatch_result_read_is_refused(string? member)
    {
        var read = member is null ? Result("text", "dispatch", "Result") : ResultMember("text", "dispatch", "Result", member);
        AssertBinding(Refused(Sequence("root", Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String")]), WriteLine("reader", read))),
            "reader", "text");
    }

    [Fact]
    public void A_refusal_names_the_node_by_its_display_name_and_the_variable_by_its_name()
    {
        var root = Sequence("root", Node("w", Types.WriteLine, [VariableRead("text", "v-order", policy: ValueProtectionPolicy.Transient)], displayName: "Log the order"));

        var refused = Refused(root, Variable("v-order", "order"));

        Assert.Equal("Log the order", refused.DisplayName);
        Assert.StartsWith("Node 'Log the order' (w), input 'text': Variable 'order' is transient", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Make the variable persistent.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("engine", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_parallel_with_a_threshold_and_an_empty_branch_is_refused()
    {
        var root = Node("par", Types.Parallel, structure: Structure("elsa.parallel.structure", new
            {
                branches = new object[] { new { name = "left", activity = "l" }, new { name = "right", activity = (string?)null } },
                threshold = 1,
            }),
            slots: [Slot("Parallel.Branch[left]", WriteLine("l", Literal("text", "l")))]);

        using var services = RegisteredParallelTests.Host.BuildServices();
        var registry = services.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(root), EngineHostCapabilities.All, null, activityRegistry: registry));

        AssertActivity(refused, "par");
        Assert.EndsWith("Remove the empty branch or the threshold.", refused.Message, StringComparison.Ordinal);
    }

    private static ExecutableNode NestedForEach(RuntimeInputBinding read) =>
        Node("outer", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "inner" }),
            [Slot("ForEach.Body", Node("inner", Types.ForEach, [Literal("Collection", new[] { 3 })], Structure("elsa.foreach.structure", new { body = "reader" }),
                [Slot("ForEach.Body", WriteLine("reader", read))]))]);

    [Fact]
    public void A_read_inside_an_inner_loop_maps_to_the_loop_it_names()
    {
        var outer = new Native.VariableBinding(IterationVariableNames.Store("outer", "currentItem"));
        var parameters = new Dictionary<string, ExpressionParameterBinding> { ["item"] = new VariableExpressionParameterBinding("outer", "currentItem") };

        Assert.Equal(outer, Map(VariableRead("text", "currentItem", scope: "outer")));
        Assert.Equal(new Native.VariableBinding(IterationVariableNames.Store("inner", "currentItem")), Map(VariableRead("text", "currentItem", scope: "inner")));
        Assert.Equal(outer, Assert.Single(Assert.IsType<Native.HostExpressionBinding>(Map(Expression("text", "JavaScript", "item", "String", parameters))).Parameters).Value);

        static Native.Binding Map(RuntimeInputBinding read) => MapShipped(Executable(NestedForEach(read))).Nodes["reader"].Inputs["text"];
    }

    [Fact]
    public void A_read_of_a_loops_item_outside_its_body_is_refused() =>
        AssertBinding(Refused(Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { 1 })], Structure("elsa.foreach.structure", new { })),
            WriteLine("after", VariableRead("text", "currentItem", scope: "each")))), "after", "text");

}

internal static class ExecutableNodeExtensions
{
    /// <summary>The node with one more input binding.</summary>
    public static ExecutableNode With(this ExecutableNode node, RuntimeInputBinding binding) =>
        Node(node.ExecutableNodeId, node.ActivityType, [.. node.InputBindings.Values, binding], node.Structure, [.. node.ChildSlots]);
}

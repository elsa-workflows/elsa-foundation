using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>What the kernel does not run is refused with its code, naming the node and, for a binding, the input.</summary>
public sealed class MappingRefusalTests
{
    private static NativeMappingRefusedException Refused(ExecutableNode root, params RuntimeVariableDeclaration[] variables) =>
        Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(Executable(root, variables)));

    private static void AssertActivity(NativeMappingRefusedException refused, string node)
    {
        Assert.Equal((NativeMappingRefusedException.ActivityUnsupported, node, (string?)null), (refused.Code, refused.Node, refused.Input));
        Assert.Contains($"'{node}'", refused.Message, StringComparison.Ordinal);
    }

    private static void AssertBinding(NativeMappingRefusedException refused, string node, string input) =>
        Assert.Equal((NativeMappingRefusedException.BindingUnsupported, node, (string?)input), (refused.Code, refused.Node, refused.Input));

    private static ExecutableNode Reading(RuntimeInputBinding read) => Sequence("root", WriteLine("reader", read));

    [Fact]
    public void A_dispatch_that_still_sets_the_removed_cancel_policy_is_refused()
    {
        // Spec 1245 FR-028: the input is gone. An executable published before that names it, and says what to do.
        var refused = Refused(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", true, "Boolean"),
                Literal("CancelChildOnParentCancellation", false, "Boolean")]));

        AssertBinding(refused, "dispatch", "CancelChildOnParentCancellation");
        Assert.Contains("Dispatch Workflow no longer has Cancel child on parent cancellation", refused.Message, StringComparison.Ordinal);
        Assert.Contains("remove CancelChildOnParentCancellation from this activity in the workflow's JSON", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dispatch_published_with_the_old_default_of_the_removed_cancel_policy_still_maps()
    {
        // Literal true is what this host does for every waited child, so a workflow published before FR-028 keeps running.
        var mapped = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", true, "Boolean"),
                Literal("CancelChildOnParentCancellation", true, "Boolean")])));

        Assert.NotNull(mapped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void A_dispatch_that_does_not_wait_maps_with_the_removed_cancel_policy_off(bool? wait)
    {
        // The converter used to write false on every call. A child nobody waits for is never cancelled with its parent.
        RuntimeInputBinding[] inputs = wait is null
            ? [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("CancelChildOnParentCancellation", false, "Boolean")]
            : [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait.Value, "Boolean"),
                Literal("CancelChildOnParentCancellation", false, "Boolean")];

        Assert.NotNull(NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch, inputs))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dispatch_whose_wait_was_never_set_maps_with_the_removed_cancel_policy_off(bool explicitNull)
    {
        // An input the document leaves unset is compiled as an absent literal, and a cleared one as a null literal.
        var type = new ValueTypeDescriptor("Boolean");
        var wait = new RuntimeInputBinding("WaitForCompletion", type, Durable, RuntimeInputBindingSource.Literal,
            literal: explicitNull ? ValueEnvelope.Null(type, Durable) : ValueEnvelope.Absent(type, Durable));

        Assert.NotNull(NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), wait, Literal("CancelChildOnParentCancellation", false, "Boolean")]))));
    }

    [Fact]
    public void A_dispatch_whose_wait_is_withheld_is_refused_with_the_removed_cancel_policy_off()
    {
        // A withheld literal carries no value in the executable: it is not an unset or null wait, so it may be true.
        var type = new ValueTypeDescriptor("Boolean");
        var wait = new RuntimeInputBinding("WaitForCompletion", type, Durable, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Withheld(type, new WithheldValue(WithheldValueKind.PolicyRequiresEncryption),
                new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true)));

        var refused = Refused(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), wait, Literal("CancelChildOnParentCancellation", false, "Boolean")]));

        AssertBinding(refused, "dispatch", "CancelChildOnParentCancellation");
    }

    [Fact]
    public void A_dispatch_whose_wait_is_computed_is_refused_with_the_removed_cancel_policy_off()
    {
        // The wait may turn out true, and then the child is cancelled with its parent, which false did not ask for.
        var refused = Refused(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Request("WaitForCompletion", "wait"),
                Literal("CancelChildOnParentCancellation", false, "Boolean")]));

        AssertBinding(refused, "dispatch", "CancelChildOnParentCancellation");
    }

    [Fact]
    public void A_module_refusal_reaches_publication_with_the_node_named()
    {
        const string reason = "Compensation is unavailable on the workflow kernel. Replace this activity to publish the workflow.";
        var descriptor = new Elsa.Activities.ActivityDescriptor(Types.CompensationScope, "1.0.0", Elsa.Activities.ActivityKind.Composite,
            [], [], ["Done"], [], null, false, Elsa.Activities.SideEffectProfile.External, false, false, null, new("Compensation Scope"));
        var registry = new Elsa.Activities.ActivityRegistry([new Elsa.Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Publication must not create activities."), reason)]);
        var executable = Executable(Node("compensate", Types.CompensationScope));
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry));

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
    public void A_user_task_requires_the_hosts_task_wait_capability()
    {
        var task = Executable(Node("review", Kernel.Native.CreateUserTask.ActivityType,
            [Literal("Actions", new[] { "Approve", "Reject" }), Literal("Title", "Review purchase")]));
        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(task, KernelHostCapabilities.All,
            definition: null, activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All)));
        AssertActivity(refused, "review");
        Assert.Contains("Actor User Tasks", refused.Message, StringComparison.Ordinal);

        var supported = KernelHostCapabilities.All with { UserTaskWaits = true };
        Assert.Equal(typeof(Kernel.Native.CreateUserTask), NativeExecutableMapper.Map(task, supported,
            definition: null, activityRegistry: FixtureActivityRegistry(supported)).Nodes["review"].Type);
    }

    [Fact]
    public void A_user_task_refuses_dynamic_and_protected_task_values()
    {
        var supported = KernelHostCapabilities.All with { UserTaskWaits = true };
        var actions = Literal("Actions", new[] { "Approve" });
        var title = Literal("Title", "Review purchase");
        var protectedTitle = new RuntimeInputBinding(title.InputKey, title.TargetType,
            new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true), title.Source,
            literal: title.Literal);

        AssertExactRefusal("Actions", Request("Actions", "Actions"));
        AssertExactRefusal("Title", actions, Secret("Title", "task-title"));
        AssertExactRefusal("Title", actions, protectedTitle);
        AssertExactRefusal("Title", actions, Request("Title", "Title"));
        AssertExactRefusal("Prefill", actions, RequestMember("Prefill", "Order", "Details"));

        void AssertExactRefusal(string input, params RuntimeInputBinding[] bindings)
        {
            var workflow = Executable(Node("review", Kernel.Native.CreateUserTask.ActivityType, bindings));
            var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(workflow, supported));
            AssertBinding(refused, "review", input);
        }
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
        Assert.Contains("This host applies no elsa.json@1 conversion from Any to AcmeOrder: this host reads JSON into Any, JsonObject, Boolean, String or a number only.", typed.Message, StringComparison.Ordinal);
        AssertBinding(list, "reader", "text");
        Assert.Contains("This host applies no elsa.json@1 conversion from Any to List of String:", list.Message, StringComparison.Ordinal);
        AssertBinding(whole, "reader", "text");
        Assert.Contains("This host applies no NumericToString conversion from Int32 to String: only a Double is written as text, into a String.", whole.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_container_scoped_variable_is_refused() =>
        AssertBinding(Refused(Reading(VariableRead("text", "v-local", scope: "root")), Variable("v-order", "order")), "reader", "text");

    [Fact]
    public void A_container_that_declares_variables_is_refused()
    {
        var root = Node("root", Types.Sequence,
            structure: Structure("elsa.sequence.structure", new { activities = new[] { "w" }, variables = new[] { new { variableKey = "v-local", name = "local" } } }),
            slots: [Slot("Sequence.Activities", WriteLine("w", Literal("text", "hi")))]);

        AssertActivity(Refused(root), "root");
    }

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
            NativeExecutableMapper.Map(Executable(Reading(Expression("text", "CSharp", "1", "String"))),
                KernelHostCapabilities.All with { SupportsExpressionLanguage = _ => false })), "reader", "text");

    [Fact]
    public void An_input_the_kernel_does_not_model_is_refused_unless_native_behaves_as_it_says()
    {
        AssertBinding(Refused(Sequence("root", Node("wait", Types.Event, [Literal("EventName", "paid", "String"), Literal("CorrelationId", "order-1", "String")]))),
            "wait", "CorrelationId");
        AssertBinding(Refused(Sequence("root", WriteLine("w", Literal("text", "hi")).With(Literal("color", "red", "String")))), "w", "color");
        AssertBinding(Refused(Sequence("root", Node("delay", Types.Delay, [VariableRead("Duration", "v-d")])), Variable("v-d", "d")), "delay", "Duration");

        // A null correlation id is what Native does.
        NativeExecutableMapper.Map(Executable(Sequence("root", Node("wait", Types.Event, [Literal("EventName", "paid", "String"), Literal("CorrelationId", null, "String")]))));
    }

    [Fact]
    public void A_flowchart_policy_the_kernel_does_not_have_is_refused_naming_the_node()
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
    public void A_result_read_of_a_projection_the_kernel_does_not_produce_is_refused() =>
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
    [InlineData("return variables.order;", true)]
    [InlineData("variables.total = args.total; return 1;", true)]
    [InlineData("setVariable('total', 1);", true)]
    [InlineData("const name = args.name; return getVariable(name);", true)]
    [InlineData("return complete(args.total, ['approve']);", false)]
    [InlineData("const variables = 1;", true)]
    [InlineData("let sum = 0; for (let i = 0; i < args.items.length; i++) sum += args.items[i]; return sum;", false)]
    [InlineData("return args.map[args.key];", false)]
    [InlineData("return this;", false)]
    [InlineData("return globalThis.variables;", true)]
    public void A_script_the_host_cannot_give_workflow_variables_is_refused_at_publish(string script, bool refused)
    {
        // #5888: a Native script runs with no variable session, so publishing refuses one that reads or writes variables;
        // the shell's own predicate, on the JavaScript read analyzer, decides which.
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new Elsa.Expressions.JavaScript.JavaScriptFeature().ConfigureServices(services);
        var usesVariables = KernelHosting.WorkflowsRuntimeKernelInProcessHostingFeature.ScriptVariableUse(
            Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services))!;
        var capabilities = KernelHostCapabilities.All with { ScriptUsesVariables = usesVariables };
        var executable = Executable(Sequence("root", Node("script", Types.RunJavaScript, [Literal("Script", script, "String")])));

        if (!refused)
        {
            Assert.Equal(typeof(Kernel.Native.RunJavaScript), NativeExecutableMapper.Map(executable, capabilities).Nodes["script"].Type);
            return;
        }
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(executable, capabilities));
        AssertActivity(refusal, "script");
        Assert.Contains(KernelHostCapabilities.ScriptVariablesUnavailable, refusal.Message, StringComparison.Ordinal);
        // A slot already published is mapped again without the check, as it is without the installed-activity check.
        Assert.NotNull(NativeExecutableMapper.Map(executable, capabilities.Published));
    }

    [Fact]
    public void Two_workflow_variables_of_one_name_are_refused()
    {
        var refused = Refused(Sequence("root", WriteLine("w", Literal("text", "hi"))), Variable("v-1", "index"), Variable("v-2", "index"));

        AssertBinding(refused, "root", "index");
        Assert.Contains("Two workflow variables are named 'index', and this host names variables. Rename one of them.", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Request", "headers")]
    [InlineData("Request", "query")]
    [InlineData("Request", "body")]
    [InlineData("Request", "path")]
    [InlineData("Request", null)]
    public void An_http_endpoint_result_whose_shape_differs_is_refused(string projection, string? member)
    {
        var read = member is null ? Result("text", "http", projection) : ResultMember("text", "http", projection, member);
        var refused = Refused(Sequence("root", Node("http", Types.HttpEndpoint, [Literal("Path", "orders", "String")]), WriteLine("reader", read)));

        AssertBinding(refused, "reader", "text");
    }

    [Fact]
    public void A_capture_with_a_conversion_the_host_does_not_apply_is_refused()
    {
        // #6694: a capture's conversion is applied when it is written. JSON into a registered type needs the host's type
        // registry, and formatted content is converted by a profile only, so both stay refused, by name.
        var typed = Refused(Sequence("root", Node("send", Types.SendHttpRequest, [Literal("Url", "https://partner.example", "Uri")],
            captures: [Capture("ResponseBody", "order", JsonText("AcmeOrder"))])), Variable("v-o", "order"));
        var formatted = Refused(Sequence("root", Node("send", Types.SendHttpRequest, [Literal("Url", "https://partner.example", "Uri")],
            captures: [Capture("ResponseBody", "status", Plan("String", "Any", ValueConversionOperation.CanonicalAny, ValueRepresentation.FormattedContent))])), Variable("v-s", "status"));

        AssertBinding(typed, "send", "ResponseBody");
        Assert.Contains("This host applies no elsa.json@1 conversion from String to AcmeOrder: this host reads JSON into Any, JsonObject, Boolean, String or a number only.", typed.Message, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("5")]
    [InlineData("PT5S")]
    [InlineData("soon")]
    public void A_delay_takes_a_literal_time_span_as_publishing_writes_it(string duration) =>
        AssertBinding(Refused(Sequence("root", Node("delay", Types.Delay, [Literal("Duration", duration, "TimeSpan")]))), "delay", "Duration");

    [Fact]
    public void A_bare_number_is_days_on_both_cores()
    {
        // Publishing converts a TimeSpan literal through System.Text.Json, which reads "5" as five days and writes it back in
        // its own form; the old core's Delay then waits five days, and so does this host's.
        var published = System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonSerializer.Deserialize<TimeSpan>("\"5\""));
        Assert.Equal("\"5.00:00:00\"", published);

        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root",
            Node("delay", Types.Delay, [Literal("Duration", System.Text.Json.JsonSerializer.Deserialize<string>(published), "TimeSpan")]))));
        Assert.Equal((long)TimeSpan.FromDays(5).TotalMilliseconds,
            ((Kernel.Native.LiteralBinding)workflow.Nodes["delay"].Inputs["Milliseconds"]).Value!.GetValue<long>());
    }

    [Fact]
    public void A_refusal_names_the_node_by_its_display_name_and_the_variable_by_its_name()
    {
        var root = Sequence("root", Node("w", Types.WriteLine, [VariableRead("text", "v-order", policy: ValueProtectionPolicy.Transient)], displayName: "Log the order"));

        var refused = Refused(root, Variable("v-order", "order"));

        Assert.Equal("Log the order", refused.DisplayName);
        Assert.StartsWith("Node 'Log the order' (w), input 'text': Variable 'order' is transient", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Make the variable persistent.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("kernel", refused.Message, StringComparison.OrdinalIgnoreCase);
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

        var refused = Refused(root);

        AssertActivity(refused, "par");
        Assert.EndsWith("Remove the empty branch or the threshold.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_native_definition_rule_is_refused_naming_the_node_that_breaks_it()
    {
        // A Complete belongs inside a reusable activity's body; outside one the Native definition refuses it.
        var refused = Refused(Sequence("root", WriteLine("w", Literal("text", "hi")), Node("done", Types.Complete, [Literal("outcome", "Done", "String")])));

        AssertActivity(refused, "done");
        Assert.DoesNotContain(ArtifactId, refused.Message, StringComparison.Ordinal);
    }

    // Spec 1248: a computed Complete outcome maps, with the mark that it is bound, since its value may be null; an explicit
    // null literal binds nothing, as the old core reads it. The host's mark itself is no input a document may set.
    [Fact]
    public void A_complete_with_a_computed_outcome_maps_marked_as_computed()
    {
        var computed = NativeExecutableMapper.Map(Executable(Sequence("root", PickGraph(Expression("computedOutcome", "JavaScript", "'done'", "Any"))))).Nodes["exit"];
        Assert.IsType<Native.HostExpressionBinding>(computed.Inputs["ComputedOutcome"]);
        Assert.True(Assert.IsType<Native.LiteralBinding>(computed.Inputs["Computed"]).Value!.GetValue<bool>());

        var nulled = NativeExecutableMapper.Map(Executable(Sequence("root", PickGraph(Literal("outcome", "done", "String"), Literal("computedOutcome", null, "Object"))))).Nodes["exit"];
        Assert.False(nulled.Inputs.ContainsKey("Computed"));

        AssertBinding(Refused(Sequence("root", PickGraph(Literal("outcome", "done", "String"), Literal("computed", true, "Boolean")))), "exit", "computed");
    }

    // The designer's Complete declares the outcome list and the computed outcome (specs 1208 and 1248), and publishing
    // writes an absent binding for each one a document leaves unset. An absent binding carries nothing to map.
    [Fact]
    public void A_complete_maps_its_outcome_list_and_leaves_unset_inputs_out()
    {
        var single = NativeExecutableMapper.Map(Executable(Sequence("root", PickGraph(Literal("outcome", "done", "String"), Unset("outcomes"), Unset("computedOutcome"))))).Nodes["exit"];
        Assert.False(single.Inputs.ContainsKey("Outcomes") || single.Inputs.ContainsKey("ComputedOutcome") || single.Inputs.ContainsKey("Computed"));

        var listed = NativeExecutableMapper.Map(Executable(Sequence("root", PickGraph(Literal("outcomes", new[] { "done" }, "List<String>"))))).Nodes["exit"];
        Assert.Equal("[\"done\"]", Assert.IsType<Native.LiteralBinding>(listed.Inputs["Outcomes"]).Value!.ToJsonString());
    }

    private static ExecutableNode PickGraph(params RuntimeInputBinding[] exitInputs)
    {
        var descriptor = new
        {
            definitionId = "pick-def", definitionVersionId = "pick-v1", version = "1", templateHash = "sha256:pick", entryNodeId = "exit",
            inputs = Array.Empty<object>(), variables = Array.Empty<object>(), outputs = Array.Empty<object>(), outputMappings = Array.Empty<object>(),
            requiredInputReferenceKeys = Array.Empty<string>(), requiredOutputReferenceKeys = Array.Empty<string>(),
            outcomeMappings = Array.Empty<object>(),
            completeOutcomes = new[] { new { referenceKey = "done", boundaryOutcomeName = "Done" } },
        };
        return Node("pick", "Acme.Pick", [], slots: [Slot("activity-graph", Node("exit", Types.Complete, exitInputs))], descriptorType: "elsa.graph-activity", descriptor: descriptor);
    }

    private static RuntimeInputBinding Unset(string input) =>
        new(input, new ValueTypeDescriptor("Object"), Durable, RuntimeInputBindingSource.Literal, literal: ValueEnvelope.Absent(new ValueTypeDescriptor("Object"), Durable));

    private static ExecutableNode NestedForEach(RuntimeInputBinding read) =>
        Node("outer", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "inner" }),
            [Slot("ForEach.Body", Node("inner", Types.ForEach, [Literal("Collection", new[] { 3 })], Structure("elsa.foreach.structure", new { body = "reader" }),
                [Slot("ForEach.Body", WriteLine("reader", read))]))]);

    [Fact]
    public void A_read_of_an_outer_loops_item_inside_an_inner_loop_is_refused()
    {
        var parameters = new Dictionary<string, ExpressionParameterBinding> { ["item"] = new VariableExpressionParameterBinding("outer", "currentItem") };
        foreach (var read in new[]
                 {
                     VariableRead("text", "currentItem", scope: "outer"),
                     new RuntimeInputBinding("text", new Elsa.Primitives.Models.ValueTypeDescriptor("Object"), Durable, RuntimeInputBindingSource.VariableMember,
                         new RuntimeReadSelection(RuntimeReadSelection.CurrentSchemaVersion, ["name"], RuntimeReadSelectionMode.DeferredFit),
                         variable: new RuntimeVariableReference("currentIndex", "outer")),
                     Expression("text", "JavaScript", "item", "String", parameters),
                 })
        {
            var refused = Refused(NestedForEach(read));

            AssertBinding(refused, "reader", "text");
            Assert.Contains("loop 'inner'", refused.Message, StringComparison.Ordinal);
            Assert.EndsWith("into a variable before the inner loop, and read that variable.", refused.Message, StringComparison.Ordinal);
        }

        // The inner loop's own item maps.
        var workflow = NativeExecutableMapper.Map(Executable(NestedForEach(VariableRead("text", "currentItem", scope: "inner"))));
        Assert.Equal(new Kernel.Native.VariableBinding("currentItem"), workflow.Nodes["reader"].Inputs["Text"]);
    }

    [Fact]
    public void A_read_of_a_loops_item_outside_its_body_is_refused() =>
        AssertBinding(Refused(Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { 1 })], Structure("elsa.foreach.structure", new { })),
            WriteLine("after", VariableRead("text", "currentItem", scope: "each")))), "after", "text");

    [Theory]
    [InlineData(Types.HttpEndpoint)]
    [InlineData(Types.Event)]
    public void Start_new_workflows_must_be_a_literal(string type)
    {
        var refused = Refused(Sequence("root", Node("trigger", type,
            [Literal(type == Types.Event ? "EventName" : "Path", "x", "String"), VariableRead("CanStartWorkflow", "v-start")])), Variable("v-start", "start", true, "Boolean"));

        AssertBinding(refused, "trigger", "CanStartWorkflow");
        Assert.EndsWith("Set Start new workflows on or off.", refused.Message, StringComparison.Ordinal);
    }
}

internal static class ExecutableNodeExtensions
{
    /// <summary>The node with one more input binding.</summary>
    public static ExecutableNode With(this ExecutableNode node, RuntimeInputBinding binding) =>
        Node(node.ExecutableNodeId, node.ActivityType, [.. node.InputBindings.Values, binding], node.Structure, [.. node.ChildSlots]);
}

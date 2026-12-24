using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Native = Kernel.Native;
using Contract = Kernel.Foundation.Contracts;
using Do = Elsa.Activities.Do.Activities.Do;
using For = Elsa.Activities.For.Activities.For;
using ForEach = Elsa.Activities.ForEach.Activities.ForEach;
using If = Elsa.Activities.If.Activities.If;
using While = Elsa.Activities.While.Activities.While;
using Switch = Elsa.Activities.Switch.Activities.Switch;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredControlFlowTests
{
    [Theory]
    [InlineData(typeof(If), "Elsa.If", "1.0.0", true, false)]
    [InlineData(typeof(While), "Elsa.While", "1.0.0", true, true)]
    [InlineData(typeof(Do), "Elsa.Do", "1.0.0", false, true)]
    [InlineData(typeof(For), "Elsa.For", "1.0.0", true, false)]
    [InlineData(typeof(Switch), "Elsa.Switch", "4.1.0", true, false)]
    [InlineData(typeof(ForEach), "Elsa.ForEach", "1.0.0", true, false)]
    [InlineData(typeof(SequenceActivity), "Elsa.Sequence", "1.0.0", false, false)]
    public void The_installed_class_registration_preserves_the_composite_descriptor_and_retry_boundaries(
        Type type, string key, string pin, bool retryOnStart, bool retryOnBodyCompleted)
    {
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var scope = services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var current = Assert.Single(registry.All, registration => registration.Descriptor.Type == key);
        var previous = Assert.Single(new LegacyActivitySource([new(type)], services).Activities());

        Assert.Null(LegacyActivitySource.BridgeFor(current));
        Assert.DoesNotContain(services.GetServices<RuntimeActivityRegistration>(), declaration => declaration.ActivityType == type);
        Assert.Contains(current, services.GetServices<Activities.ActivityRegistration>());
        Assert.Equal(type, current.ImplementationType);
        Assert.Equal(type, current.BindingImplementationType);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(current.Descriptor));
        Assert.Equal(previous.Unavailable, current.Unavailable);
        Assert.Equal((retryOnStart, retryOnBodyCompleted), current.CompositeInputRetry);
        Assert.Equal(previous.CompositeInputRetry, current.CompositeInputRetry);
        Assert.Same(current, registry.Find(key, pin));
        Assert.Equal(type, current.Create(scope.ServiceProvider).GetType());
    }

    [Theory]
    [InlineData(typeof(Switch), "Elsa.Switch")]
    [InlineData(typeof(ForEach), "Elsa.ForEach")]
    public void Historical_composite_facts_require_an_exact_class_binding(Type type, string key)
    {
        using var services = RegisteredParallelTests.Host.BuildServices();
        var installed = Assert.Single(services.GetRequiredService<Activities.IActivityRegistry>().All,
            registration => registration.Descriptor.Type == key);
        var descriptor = installed.Descriptor;
        var exact = new Activities.ActivityRegistration(type, descriptor, ForbiddenFactory);
        var compatibility = Assert.IsType<CompositeCompatibility>(CompositeCompatibility.ForExactRegistration(exact));
        Assert.Null(LegacyActivitySource.BridgeFor(installed));
        var installedCompatibility = Assert.IsType<CompositeCompatibility>(CompositeCompatibility.ForExactRegistration(installed));
        Assert.Same(installedCompatibility, NativeExecutableMapper.ReadCompositeCompatibility(installed));
        Assert.Same(compatibility, NativeExecutableMapper.ReadCompositeCompatibility(exact));

        if (type == typeof(Switch))
        {
            Assert.True(compatibility.ReadsVersion(Switch.LegacyStructureSchemaVersion));
            Assert.False(compatibility.ReadsVersion("0.0.0"));
        }
        else
        {
            Assert.Equal(("currentIndex", "ExposeIndex"),
                Assert.Single(compatibility.IterationVisibilityRules(["currentItem", "currentIndex"])));
        }

        Assert.Null(NativeExecutableMapper.ReadCompositeCompatibility(new(descriptor, ForbiddenFactory)));
        Assert.Null(NativeExecutableMapper.ReadCompositeCompatibility(new(type, descriptor, ForbiddenFactory, hasOpaqueFactory: true)));
        Assert.Null(NativeExecutableMapper.ReadCompositeCompatibility(new(type, descriptor, ForbiddenFactory, invocationType: typeof(If))));
        Assert.Null(NativeExecutableMapper.ReadCompositeCompatibility(new(type, descriptor with { Kind = Activities.ActivityKind.Leaf }, ForbiddenFactory)));
        Assert.Null(NativeExecutableMapper.ReadCompositeCompatibility(new(typeof(InstalledCompositeTests.LeafActivity), descriptor, ForbiddenFactory)));

        var fallback = LegacyActivitySource.Register(new Activities.ActivityRegistration(type, descriptor, ForbiddenFactory, hasOpaqueFactory: true), type);
        Assert.Null(CompositeCompatibility.ForExactRegistration(fallback));
        Assert.Same(Assert.IsType<CompositeCompatibility>(CompositeCompatibility.ForRegistration(fallback)),
            NativeExecutableMapper.ReadCompositeCompatibility(fallback));

        static Activities.IActivityImplementation ForbiddenFactory(IServiceProvider _) =>
            throw new InvalidOperationException("Historical metadata must not activate a factory.");
    }

    [Fact]
    public async Task Installed_sequence_and_if_keep_the_selected_wait_and_local_variable()
    {
        var note = Variable("message", "Message", "initial");
        var then = Node("wait", Types.Event, [Literal("EventName", "continue", "String")]);
        var otherwise = WriteLine("else", Literal("text", "wrong branch"));
        var decision = Node("condition", "Elsa.If", [Literal("Condition", true, "Boolean")],
            Structure(If.StructureKind, new { then = "wait", @else = "else" }),
            [Slot(If.ThenSlotName, then), Slot(If.ElseSlotName, otherwise)]);
        var before = WriteLine("before", VariableRead("text", "message", "inner"));
        var write = Intrinsic("write", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("message", "inner"),
            Literal(WorkflowIntrinsicInputKeys.Value, "saved-local", "String"));
        var inner = Node("inner", Types.Sequence,
            structure: Structure(SequenceActivity.StructureKind, new { activities = new[] { "before", "write", "condition", "after" }, variables = new[] { note } }),
            slots: [Slot(SequenceActivity.ActivitiesSlotName, decision, WriteLine("after", VariableRead("text", "message", "inner")), write, before)]);
        var root = Sequence("root", inner, WriteLine("outer", VariableRead("text", "message", WorkflowScope)));
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var definition = Executable(root, Variable("message", "Message", "outer-value"));
        var (model, workflow) = BuildModel(root, services, output, executable: definition);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Nodes["condition"].Type);
        var waiting = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        Assert.Single(waiting.Native.LexicalScopes!);
        Assert.Equal("initial" + Environment.NewLine, output.ToString());

        var resumed = await waiting.DeliverAsync(model, Deliver("continue"));
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(string.Join(Environment.NewLine, "initial", "saved-local", "outer-value", ""), output.ToString());
        Assert.DoesNotContain("else", resumed.Native.Results.Keys);
        Assert.Null(resumed.Native.LexicalScopes);
    }

    [Theory]
    [InlineData("4.2.0", Switch.StructureSchemaVersion, "MatchAny", "Notify|Approved", false)]
    [InlineData("4.1.0", Switch.LegacyStructureSchemaVersion, null, "Approved", false)]
    [InlineData("4.1.0", Switch.LegacyStructureSchemaVersion, null, "Approved", true)]
    public async Task Installed_switch_keeps_its_order_and_pinned_schema_across_a_wait(
        string version, string schemaVersion, string? mode, string expected, bool opaqueLegacy)
    {
        RuntimeInputBinding[] inputs = mode is null
            ? [Literal("Value", "Approved", "String")]
            : [Literal("Value", "Approved", "String"), Literal("Notify", true, "Boolean")];
        var root = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Steps", Node("switch", "Elsa.Switch", inputs,
                Structure(Switch.StructureKind, new
                {
                    mode,
                    cases = new[]
                    {
                        new { match = "Notify", conditionInputKey = mode is null ? null : "Notify", activity = (string?)null },
                        new { match = "Approved", conditionInputKey = (string?)null, activity = (string?)"wait" }
                    }
                }, schemaVersion),
                [Slot(Switch.CaseSlotName("Approved"), Node("wait", Types.Event, [Literal("EventName", "continue", "String")]))],
                version: version))]);
        using var services = RegisteredParallelTests.Host.BuildServices(opaqueLegacy
            ? collection => UseOpaqueLegacyComposite<Switch>(collection)
            : null);
        var (model, workflow) = BuildModel(root, services);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Nodes["switch"].Type);
        Assert.Equal(version, workflow.Nodes["switch"].Hosted!.PinnedVersion);
        var waiting = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        Assert.Equal("Kernel.Native.HostedComposite:Elsa.Switch",
            Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "switch").ActivityType);
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(Executable(root));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var reopened = new Native.NativeExecutionModel(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var resumed = await waiting.DeliverAsync(reopened, Deliver("continue"));

        Assert.Equal(waiting.Instance.Ref, resumed.Instance.Ref);
        Assert.Equal(waiting.Instance.ExecutableSelection, resumed.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(expected, resumed.Native.Results["observer"]!["selection"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("missing", null, null)]
    [InlineData("unbound", "Default", null)]
    [InlineData("null", null, "switch.condition.invalid")]
    [InlineData("true", "Approved", null)]
    public async Task Installed_switch_requires_the_compiled_condition_key(string binding, string? outcome, string? fault)
    {
        var conditionType = new ValueTypeDescriptor("Boolean");
        RuntimeInputBinding[] inputs = binding switch
        {
            "missing" => [],
            "unbound" => [new("predicate", conditionType, Durable, RuntimeInputBindingSource.Literal,
                literal: ValueEnvelope.Absent(conditionType, Durable))],
            "null" => [Literal("predicate", null, "Boolean")],
            _ => [Literal("predicate", true, "Boolean")]
        };
        var activity = Node("switch", "Elsa.Switch", inputs, Structure(Switch.StructureKind,
            new { cases = new[] { new { match = "Approved", conditionInputKey = "predicate" } } }, Switch.StructureSchemaVersion),
            version: "4.2.0");
        var root = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Steps", activity)]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        if (binding == "missing")
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => BuildModel(root, services));
            Assert.Equal("switch", refusal.Node);
            Assert.Contains("condition input 'predicate', which the node does not bind", refusal.Reason, StringComparison.Ordinal);
            return;
        }
        var (model, workflow) = BuildModel(root, services);

        var turn = await NativeTurn.StartAsync(model, workflow);

        if (fault is not null)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal(fault, turn.SubStatus);
        }
        else
        {
            Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
            Assert.Equal(outcome, turn.Native.Results["observer"]!["selection"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("Elsa.While", "elsa.while.structure", "While.Body", 0)]
    [InlineData("Elsa.Do", "elsa.do.structure", "Do.Body", 1)]
    public async Task Installed_conditional_loops_keep_their_distinct_first_pass_rules(string type, string kind, string slot, int count)
    {
        var root = Node("loop", type, [Literal("Condition", false, "Boolean")], Structure(kind, new { body = "body" }),
            [Slot(slot, WriteLine("body", Literal("text", "pass")))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var (model, workflow) = BuildModel(root, services, output);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(count == 1 ? "pass" + Environment.NewLine : "", output.ToString());
    }

    [Theory]
    [InlineData("Elsa.While", "elsa.while.structure", "While.Body", true)]
    [InlineData("Elsa.Do", "elsa.do.structure", "Do.Body", false)]
    public async Task Installed_conditional_loops_read_the_condition_changed_after_each_reopened_wait(
        string type, string kind, string slot, bool initialCondition)
    {
        var body = Sequence("body",
            Set("before", "v-more", Literal("value", false, "Boolean")),
            Node("wait", Types.Event, [VariableRead("EventName", "v-wake")]),
            Set("after", "v-more", VariableRead("value", "v-first")),
            Set("seen", "v-first", Literal("value", false, "Boolean")),
            Set("next", "v-wake", Literal("value", "second", "String")));
        var root = Node("loop", type, [VariableRead("Condition", "v-more")], Structure(kind, new { body = "body" }),
            [Slot(slot, body)]);
        var executable = Executable(root, Variable("v-more", "more", initialCondition, "Boolean"),
            Variable("v-first", "first", true, "Boolean"), Variable("v-wake", "wake", "first", "String"));
        using var services = RegisteredParallelTests.Host.BuildServices();
        var (model, workflow) = BuildModel(root, services, executable: executable);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal("event:first", Assert.Single(waiting.Native.Waits).Value.Key);
        Assert.Equal("1", Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "body").Tag);
        Assert.Equal(1, Entries(waiting, "c:", "before"));
        Assert.Equal(0, Entries(waiting, "c:", "after"));

        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var next = await waiting.DeliverAsync(Reopen(), Deliver("first"));
        Assert.Equal(Contract.ActorStatus.Running, next.Status);
        var secondWait = Assert.Single(next.Native.Waits);
        Assert.Equal("event:second", secondWait.Value.Key);
        Assert.Equal("2", Assert.Single(next.Native.Frames.Values, frame => frame.Node == "body").Tag);
        Assert.Equal(1, Entries(next, "c:", "after"));
        Assert.Equal(1, Entries(next, "c:", "before"));

        var replay = await next.DeliverAsync(Reopen(), Deliver("first"));
        Assert.Equal(Contract.ActorStatus.Running, replay.Status);
        Assert.Equal(secondWait.Key, Assert.Single(replay.Native.Waits).Key);
        Assert.Equal(0, Entries(replay, "c:", "before"));
        Assert.Equal(0, Entries(replay, "c:", "after"));

        var finished = await replay.DeliverAsync(Reopen(), Deliver("second"));
        Assert.Equal(waiting.Instance.Ref, finished.Instance.Ref);
        Assert.Equal(waiting.Instance.ExecutableSelection, finished.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Empty(finished.Native.Waits);
        Assert.Equal(0, Entries(finished, "c:", "before"));
        Assert.Equal(1, Entries(finished, "c:", "after"));
    }

    [Theory]
    [InlineData("Elsa.For", "elsa.for.structure", "For.Body", "index", 3, "4")]
    [InlineData("Elsa.ForEach", "elsa.foreach.structure", "ForEach.Body", "currentItem", 2, "\"last\"")]
    public async Task Installed_counted_loops_publish_iteration_values_and_finish_the_expected_passes(
        string type, string kind, string slot, string variable, int count, string result)
    {
        RuntimeInputBinding[] inputs = variable == "index"
            ? [Literal("Start", 0, "Int32"), Literal("End", 5, "Int32"), Literal("Step", 2, "Int32")]
            : [Literal("Collection", new[] { "first", "last" }, "Object"), Literal("ExposeIndex", false, "Boolean")];
        var iterationValues = variable == "index" ? new[] { "index" } : new[] { "currentItem", "currentIndex" };
        var root = Node("loop", type, inputs, Structure(kind, new { body = "body", iterationValues }),
            [Slot(slot, SetOutput("body", "last", VariableRead("value", variable, "loop")))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        var (model, workflow) = BuildModel(root, services);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(count, Entries(turn, "c:", "body"));
        Assert.Equal(result, turn.Output!["last"]!.ToJsonString());
    }

    [Theory]
    [InlineData("Elsa.For", "elsa.for.structure", "For.Body", "index", "1", false)]
    [InlineData("Elsa.ForEach", "elsa.foreach.structure", "ForEach.Body", "currentItem", "\"last\"", false)]
    [InlineData("Elsa.ForEach", "elsa.foreach.structure", "ForEach.Body", "currentItem", "\"last\"", true)]
    public async Task Installed_counted_loops_reopen_each_wait_under_the_same_iteration(
        string type, string kind, string slot, string variable, string result, bool opaqueLegacy)
    {
        RuntimeInputBinding[] inputs = variable == "index"
            ? [Literal("End", 2, "Int32")]
            : [Literal("Collection", new[] { "first", "last" }, "Object"), Literal("ExposeIndex", false, "Boolean")];
        var body = Sequence("body", Node("wait", Types.Event, [Literal("EventName", "continue", "String")]),
            SetOutput("after", "last", VariableRead("value", variable, "loop")));
        var iterationValues = opaqueLegacy ? new[] { variable, "currentIndex" } : new[] { variable };
        var root = Node("loop", type, inputs, Structure(kind, new { body = "body", iterationValues }),
            [Slot(slot, body)]);
        var executable = Executable(root);
        using var services = RegisteredParallelTests.Host.BuildServices(opaqueLegacy
            ? collection => UseOpaqueLegacyComposite<ForEach>(collection)
            : null);
        var (model, workflow) = BuildModel(root, services, executable: executable);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Assert.Equal(root.ActivityTypeVersion, workflow.Root.Hosted!.PinnedVersion);
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        Assert.Equal($"Kernel.Native.HostedComposite:{type}",
            Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "loop").ActivityType);

        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var next = await waiting.DeliverAsync(Reopen(), Deliver("continue") with { Id = "continue-1" });
        Assert.Equal(Contract.ActorStatus.Running, next.Status);
        Assert.Single(next.Native.Waits);
        Assert.Equal(1, Entries(next, "c:", "after"));

        var finished = await next.DeliverAsync(Reopen(), Deliver("continue") with { Id = "continue-2" });
        Assert.Equal(waiting.Instance.Ref, finished.Instance.Ref);
        Assert.Equal(waiting.Instance.ExecutableSelection, finished.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Empty(finished.Native.Waits);
        Assert.Equal(1, Entries(finished, "c:", "after"));
        Assert.Equal(result, finished.Output!["last"]!.ToJsonString());
    }

    [Theory]
    [InlineData(null, false, 2, false)]
    [InlineData("true", false, 2, false)]
    [InlineData("false", false, 1, false)]
    [InlineData("false", true, 1, false)]
    [InlineData(" FALSE ", true, 1, false)]
    [InlineData("false", true, 1, true)]
    public async Task An_installed_loop_exposes_its_index_or_reaches_the_enclosing_index(
        string? exposeIndex, bool historical, int expected, bool opaqueLegacy)
    {
        var hidden = exposeIndex is not null && !bool.Parse(exposeIndex);
        var index = hidden ? "outer" : "inner";
        var body = Sequence("pass",
            SetOutput("bound", "bound", VariableRead("value", "currentIndex", index)),
            SetOutput("script", "script", Expression("value", "JavaScript", "variables['current' + 'Index']", "Int32",
                fallback: new VariableReadFallback([]))));
        var collected = Literal("Collection", new[] { "x", "y", "z" }, "Object");
        RuntimeInputBinding[] inputs = exposeIndex switch
        {
            null => [collected],
            _ when historical => [collected, Literal("ExposeIndex", exposeIndex, "String")],
            _ => [collected, Literal("ExposeIndex", bool.Parse(exposeIndex), "Boolean")]
        };
        var innerValues = hidden && !historical ? new[] { "currentItem" } : ["currentItem", "currentIndex"];
        var inner = Node("inner", Types.ForEach, inputs, Structure("elsa.foreach.structure", new { body = "pass", iterationValues = innerValues }),
            [Slot("ForEach.Body", body)]);
        var outer = Node("outer", Types.ForEach, [Literal("Collection", new[] { "a", "b" }, "Object")],
            Structure("elsa.foreach.structure", new { body = "inner", iterationValues = new[] { "currentItem", "currentIndex" } }),
            [Slot("ForEach.Body", inner)]);

        using var services = RegisteredParallelTests.Host.BuildServices(expressions =>
        {
            new ExpressionsFeature().ConfigureServices(expressions);
            new JavaScriptFeature().ConfigureServices(expressions);
            new JintFeature().ConfigureServices(expressions);
            if (opaqueLegacy) UseOpaqueLegacyComposite<ForEach>(expressions);
        });
        var (model, workflow) = BuildModel(outer, services, expressions: new PortableNativeExpressions(
            () => (services, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()));
        Assert.All(new[] { workflow.Root, workflow.Nodes["inner"] }, loop => Assert.Equal(typeof(Native.HostedComposite), loop.Type));
        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(6, Entries(turn, "c:", "pass"));
        Assert.Equal(expected, turn.Output!["bound"]!.GetValue<int>());
        Assert.Equal(expected, turn.Output["script"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_historical_bound_read_is_refused_when_the_installed_loop_hides_its_index(bool opaqueLegacy)
    {
        var root = Node("loop", Types.ForEach,
            [Literal("Collection", new[] { "item" }, "Object"), Literal("ExposeIndex", false, "Boolean")],
            Structure("elsa.foreach.structure", new { body = "output", iterationValues = new[] { "currentItem", "currentIndex" } }),
            [Slot("ForEach.Body", SetOutput("output", "index", VariableRead("value", "currentIndex", "loop")))]);
        using var services = RegisteredParallelTests.Host.BuildServices(opaqueLegacy
            ? collection => UseOpaqueLegacyComposite<ForEach>(collection)
            : null);

        var refusal = Assert.Throws<NativeMappingRefusedException>(() => BuildModel(root, services));

        Assert.Equal("output", refusal.Node);
        Assert.Contains("loop 'loop' is read, but that loop hides its index", refusal.Reason);
    }

    [Fact]
    public async Task An_installed_loop_stops_after_a_nested_incident_without_adding_an_incident()
    {
        var body = Sequence("body", Node("fault", Types.Fault,
                [Literal("code", "test.nested", "String"), Literal("message", "Nested fault", "String")]),
            WriteLine("after-fault", Literal("text", "body finished")));
        var loop = Node("loop", Types.While, [Literal("Condition", true, "Boolean")],
            Structure("elsa.while.structure", new { body = "body" }), [Slot("While.Body", body)]);
        var root = Sequence("root", loop, WriteLine("after-loop", Literal("text", "continued")));
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var (model, workflow) = BuildModel(root, services, output, continueWithIncidents: true);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, Entries(turn, "i:", "fault"));
        Assert.Equal(1, Entries(turn, "f:", "loop"));
        Assert.Equal(0, Entries(turn, "i:", "loop"));
        Assert.Equal(0, Entries(turn, "c:", "loop"));
        Assert.Equal("body finished" + Environment.NewLine + "continued" + Environment.NewLine, output.ToString());
    }

    private static void UseOpaqueLegacyComposite<T>(IServiceCollection services) where T : Activities.CompositeActivity
    {
        var createRegistry = services.Last(item => item.ServiceType == typeof(Activities.IActivityRegistry)).ImplementationFactory!;
        services.AddSingleton<Activities.IActivityRegistry>(provider =>
        {
            var installed = (Activities.IActivityRegistry)createRegistry(provider);
            var registration = Assert.Single(new LegacyActivitySource([new(typeof(T))],
                new WithoutKeyedServiceInspection((IKeyedServiceProvider)provider)).Activities());
            Assert.False(registration.FactoryBindsDeclaredImplementation);
            Assert.Null(registration.BindingImplementationType);
            var exact = Assert.Single(installed.All, item => item.Descriptor.Type == registration.Descriptor.Type);
            return new KernelActivityRegistry(installed.All.Select(item => ReferenceEquals(item, exact) ? registration : item),
                [], provider);
        });
    }

    private sealed class WithoutKeyedServiceInspection(IKeyedServiceProvider provider) : IKeyedServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IServiceProviderIsKeyedService)
            ? null
            : provider.GetService(serviceType);

        public object? GetKeyedService(Type serviceType, object? serviceKey) => provider.GetKeyedService(serviceType, serviceKey);
        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
            provider.GetRequiredKeyedService(serviceType, serviceKey);
    }

    private static int Entries(NativeTurn turn, string kind, string node) => turn.Recorded.Count(entry =>
        entry.ValueKind == JsonValueKind.String && entry.GetString() is { } line &&
        line.StartsWith(kind, StringComparison.Ordinal) && line.EndsWith(":" + node, StringComparison.Ordinal));

    private static Contract.Message Deliver(string name) =>
        new($"event:{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static (Native.NativeExecutionModel Model, Native.Workflow Workflow) BuildModel(ExecutableNode root,
        IServiceProvider services, TextWriter? output = null, bool continueWithIncidents = false, WorkflowExecutable? executable = null,
        Native.INativeExpressions? expressions = null)
    {
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var definition = executable ?? Executable(root);
        if (continueWithIncidents)
            definition = WithIncidentStrategy(definition, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(definition, KernelHostCapabilities.All, null, activityRegistry: registry);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            Expressions = expressions,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        return (model, workflow);
    }
}

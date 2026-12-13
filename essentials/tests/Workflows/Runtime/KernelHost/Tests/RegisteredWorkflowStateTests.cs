using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activity = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredWorkflowStateTests
{
    private const string Probe = "Tests.WorkflowState";
    private const string Undeclared = "Tests.UndeclaredState";
    private const string Keyed = "Tests.KeyedState";
    private const string DependencyKey = "fixture";

    [Fact]
    public async Task Constructor_state_commits_with_the_result_and_a_fresh_turn_reads_it()
    {
        using var services = Services();
        var workflow = Map(Sequence("sequence", Leaf("write", "write"), Leaf("read", "read")), services);
        Assert.False(workflow.Nodes["write"].CanRunBeforeRecord);
        var model = Model(workflow, services);
        var turn = await NativeTurn.StartAsync(model, workflow, mode: Native.Modes.Durable);
        for (var index = 0; index < 8 && !turn.Native.Results.ContainsKey("write"); index++)
            turn = await ContinueAsync(model, turn);
        Assert.Equal(42, (int?)turn.Native.Results["write"]);
        Assert.Equal(42, (int?)turn.Native.Variables["output"]?["Count"]);
        Assert.Equal("Ready", turn.Labels[Native.NativeLabels.InstanceName]);
        Assert.Equal("order-42", turn.Labels[Native.NativeLabels.CorrelationId]);

        using var freshServices = Services();
        var freshModel = Model(workflow, freshServices);
        for (var index = 0; index < 8 && turn.Status == Contract.ActorStatus.Running; index++)
            turn = await ContinueAsync(freshModel, turn);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(42, (int?)turn.Native.Results["read"]);
        Assert.Equal(42, (int?)turn.Output?["Count"]);
        Assert.True(turn.Output!.AsObject().ContainsKey("ExplicitNull"));
        Assert.Null(turn.Output["ExplicitNull"]);
    }

    [Theory]
    [InlineData("fault", "probe.failed")]
    [InlineData("refusal", "workflow.state.refused")]
    [InlineData("disposed-json", "workflow.state.refused")]
    [InlineData("invalid-outcome", "hosted.outcome-undeclared")]
    public async Task Fault_and_refused_completions_discard_state(string mode, string code)
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", mode), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, turn.SubStatus);
        Assert.Empty(turn.Labels);
        Assert.False(turn.Native.Variables.ContainsKey("output"));
        Assert.Empty(turn.Native.Results);
        if (mode == "disposed-json")
            Assert.Equal("A workflow output requires a usable JSON value, which may be explicit null.", (string?)turn.Output?["Message"]);
    }

    [Fact]
    public async Task Returned_cancellation_records_the_step_and_stops_the_sequence_without_writes()
    {
        using var services = Services();
        var root = Sequence("sequence", Leaf("cancel", "cancel"), SetOutput("sibling", "Continued", Literal("value", true)));
        var workflow = Map(root, services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);

        Assert.Equal(Contract.ActorStatus.Cancelled, turn.Status);
        Assert.Empty(turn.Labels);
        Assert.Empty(turn.Native.Results);
        Assert.False(turn.Native.Variables.ContainsKey("output"));
        Assert.Empty(turn.Native.Frames);
        Assert.Empty(turn.Native.Agenda);
        var records = turn.Recorded.Select(entry => entry.GetString()!).ToArray();
        Assert.Single(records, entry => entry.StartsWith("x:", StringComparison.Ordinal) && entry.EndsWith(":cancel", StringComparison.Ordinal));
        Assert.DoesNotContain(records, entry => entry.StartsWith("c:", StringComparison.Ordinal) && entry.EndsWith(":cancel", StringComparison.Ordinal));
        Assert.DoesNotContain(records, entry => entry.EndsWith(":sibling", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Completion_with_a_named_cancelled_outcome_follows_its_flowchart_route()
    {
        using var services = Services();
        var root = Node("chart", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "choose",
            connections = new[] { new { source = new { nodeId = "choose", port = "Cancelled" }, target = new { nodeId = "route" } } }
        }), slots: [Slot("Flowchart.Activities", Leaf("choose", "named-cancelled"),
            SetOutput("route", "Continued", Literal("value", true)))]);
        var workflow = Map(root, services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(42, (int?)turn.Native.Results["choose"]);
        Assert.Equal(42, (int?)turn.Output?["Count"]);
        Assert.True((bool?)turn.Output?["Continued"]);
    }

    [Fact]
    public async Task A_waited_childs_cancellation_completes_dispatch_and_routes_the_parent()
    {
        var child = Native.Wf.Workflow("child", Native.Wf.Sequence("empty"));
        var parent = Native.Wf.Workflow("parent", Native.Wf.Flowchart("chart",
            [Native.Wf.Dispatch("dispatch", child.Id, wait: true), Native.Wf.SetOutput("route", "Selected", "Cancelled")],
            [new Native.Connection("dispatch", "route", "Cancelled")]));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(child).Add(parent), new FixtureNativeOptions());
        var pending = await NativeTurn.StartAsync(model, parent);
        var wait = Assert.Single(pending.Native.Waits).Value;
        Assert.Equal("child", wait.Kind);
        var outcome = new Contract.ChildFinished(new Contract.ActorRef(wait.Key), Contract.ActorStatus.Cancelled, Output: null, Final: true);
        var completed = await pending.DeliverAsync(model, new Contract.Message("child-finished", Contract.Kinds.ChildFinished, JsonSerializer.Serialize(outcome)));

        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal("Cancelled", (string?)completed.Output?["Selected"]);
        Assert.Equal("Cancelled", (string?)completed.Native.Results["dispatch"]?["Status"]);
    }

    [Fact]
    public async Task Absence_from_the_executable_or_registry_cannot_grant_state()
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", "write", Undeclared, declared: false), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.False((bool?)turn.Native.Results["probe"]);
        Assert.Throws<NativeMappingRefusedException>(() => Map(Leaf("probe", "write", Undeclared), services));

        var older = Map(Leaf("probe", "write", declared: false), services);
        Assert.False(older.Nodes["probe"].Hosted!.AccessesWorkflowState);
    }

    [Fact]
    public async Task No_state_grant_for_ephemeral_or_background_execution()
    {
        using var services = Services();
        var workflow = Map(Leaf("probe", "write"), services);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow, mode: Native.Modes.Ephemeral);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("workflow.state.refused", turn.SubStatus);
        Assert.False(turn.Native.Variables.ContainsKey("output"));
        Assert.Empty(turn.Labels);

        var background = Leaf("probe", "write", "Tests.BackgroundState");
        Assert.Throws<NativeMappingRefusedException>(() => Map(background, services));

        var closed = MappingStructureTests.Graph("closed", out _, inner: Leaf("probe", "write"));
        Assert.Throws<NativeMappingRefusedException>(() => Map(closed, services));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registered_factories_and_constructors_resolve_keyed_services_in_the_invocation_scope(bool declared)
    {
        var observation = new KeyedObservation();
        using var services = new ServiceCollection()
            .AddSingleton(observation)
            .AddScoped(_ => new KeyedDependency(-1))
            .AddKeyedScoped(DependencyKey, (_, _) => new KeyedDependency(42))
            .AddActivity<KeyedProbe>()
            .BuildServiceProvider();
        using var directScope = services.CreateScope();
        var directProvider = directScope.ServiceProvider;
        var registration = Assert.Single(directProvider.GetServices<Activity.ActivityRegistration>());
        var factory = new Activity.ActivityRegistration(registration.Descriptor, provider =>
        {
            var granted = declared && !ReferenceEquals(provider, directProvider);
            observation.FactoryDependency = provider.GetRequiredKeyedService<KeyedDependency>(DependencyKey);
            Assert.Null(provider.GetKeyedService<KeyedDependency>("missing"));
            Assert.True(provider.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(KeyedDependency), DependencyKey));
            Assert.Equal(granted, provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(Activity.IActivityWorkflowState)));
            Assert.Equal(!granted, ReferenceEquals(provider, provider.GetRequiredService<IServiceProvider>()));
            return registration.Create(provider);
        });
        // The pre-grant behavior was to call the same registered factory with the provider from the invocation scope.
        var baseline = Assert.IsType<KeyedProbe>(factory.Create(directProvider));
        Assert.Same(directProvider.GetRequiredKeyedService<KeyedDependency>(DependencyKey), baseline.Dependency);

        var registrations = new Activity.ActivityRegistry([factory]);
        var executable = Executable(Node("probe", Keyed, descriptorType: Activity.ActivityRegistry.CatalogConsumer,
            descriptor: new { accessesWorkflowState = declared }));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registrations);
        var turn = await NativeTurn.StartAsync(Model(workflow, services), workflow);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(42, (int?)turn.Native.Results["probe"]);
        Assert.Same(observation.FactoryDependency, observation.ConstructorDependency);
        Assert.NotSame(baseline.Dependency, observation.ConstructorDependency);
        if (declared)
        {
            var escaped = Assert.IsAssignableFrom<Activity.IActivityWorkflowState>(observation.State);
            Assert.Throws<InvalidOperationException>(() => escaped.TryGetOutput("Count", out _));
            Assert.Throws<InvalidOperationException>(() => escaped.SetOutput("Count", JsonSerializer.SerializeToElement(99)));
            Assert.Equal(42, (int?)turn.Output?["Count"]);
        }
        else Assert.Null(observation.State);
    }

    private static Task<NativeTurn> ContinueAsync(Native.NativeExecutionModel model, NativeTurn turn)
    {
        Assert.Contains(turn.Sent, message => message.Message.Kind == Native.NativeKinds.Continue);
        return turn.ResumeAsync(model);
    }

    private static ServiceProvider Services() => new ServiceCollection()
        .AddActivity<StateProbe>().AddActivity<UndeclaredProbe>().AddActivity<BackgroundProbe>().BuildServiceProvider();

    private static Native.Workflow Map(ExecutableNode root, ServiceProvider services)
    {
        using var scope = services.CreateScope();
        var registrations = new Activity.ActivityRegistry([
            .. FixtureActivityRegistry(KernelHostCapabilities.All).All,
            .. scope.ServiceProvider.GetServices<Activity.ActivityRegistration>()]);
        return NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registrations);
    }

    private static Native.NativeExecutionModel Model(Native.Workflow workflow, ServiceProvider services)
    {
        var runner = new RegisteredLeafInvocation(null);
        return new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => runner.RunInScopeAsync(services.CreateAsyncScope(), call, token, appliesConnections: false)
        });
    }

    private static ExecutableNode Leaf(string id, string mode, string type = Probe, bool declared = true) =>
        Node(id, type, type == Undeclared ? [] : [Literal("Mode", mode, "String")], descriptorType: Activity.ActivityRegistry.CatalogConsumer,
            descriptor: new { accessesWorkflowState = declared });

    [Activity.Activity(Probe, AccessesWorkflowState = true), Activity.Version("1.0.0"), Activity.ActivityOutcome("Done"), Activity.ActivityOutcome("Cancelled"),
     Activity.EffectFree, Activity.ActivitySideEffectProfile(Activity.SideEffectProfile.ReplaySafe)]
    public sealed class StateProbe(Activity.IActivityWorkflowState state) : Activity.Activity<int>
    {
        [Activity.ActivityInput] public string Mode { get; set; } = "write";

        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context)
        {
            if (Mode == "read")
            {
                Assert.Equal("order-42", state.CorrelationId);
                Assert.Equal("Ready", state.InstanceName);
                Assert.False(state.TryGetOutput("Absent", out _));
                Assert.True(state.TryGetOutput("ExplicitNull", out var empty));
                Assert.Equal(JsonValueKind.Null, empty.ValueKind);
                Assert.True(state.TryGetOutput("Count", out var count));
                return ValueTask.FromResult(Complete(count.GetInt32()));
            }
            state.SetOutput("Count", JsonSerializer.SerializeToElement(42));
            state.SetOutput("ExplicitNull", JsonSerializer.SerializeToElement<object?>(null));
            state.CorrelationId = "order-42";
            state.InstanceName = "Ready";
            Assert.Equal("Ready", state.InstanceName);
            if (Mode == "refusal") Assert.Throws<InvalidOperationException>(() => state.SetOutput(" ", default));
            if (Mode == "disposed-json")
            {
                JsonElement disposed;
                using (var document = JsonDocument.Parse("\"discard this fixture value\"")) disposed = document.RootElement;
                Assert.Throws<InvalidOperationException>(() => state.SetOutput("Discarded", disposed));
            }
            return ValueTask.FromResult(Mode switch
            {
                "fault" => Fault("probe.failed", "The probe failed."),
                "invalid-outcome" => Complete(42, "Unlisted"),
                "cancel" => Cancel("The probe cancelled."),
                "named-cancelled" => Complete(42, "Cancelled"),
                _ => Complete(42)
            });
        }
    }

    [Activity.Activity(Undeclared), Activity.Version("1.0.0"), Activity.ActivityOutcome("Done")]
    public sealed class UndeclaredProbe(Activity.IActivityWorkflowState? state = null) : Activity.Activity<bool>
    {
        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(state is not null));
    }

    [Activity.Activity("Tests.BackgroundState", AccessesWorkflowState = true), Activity.Version("1.0.0"), Activity.Background]
    public sealed class BackgroundProbe : Activity.Activity<bool>
    {
        [Activity.ActivityInput] public string Mode { get; set; } = "write";
        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(true));
    }

    public sealed record KeyedDependency(int Value);

    public sealed class KeyedObservation
    {
        public KeyedDependency? FactoryDependency { get; set; }
        public KeyedDependency? ConstructorDependency { get; set; }
        public Activity.IActivityWorkflowState? State { get; set; }
    }

    [Activity.Activity(Keyed, AccessesWorkflowState = true), Activity.Version("1.0.0"), Activity.ActivityOutcome("Done")]
    public sealed class KeyedProbe([FromKeyedServices(DependencyKey)] KeyedDependency dependency, KeyedObservation observation,
        Activity.IActivityWorkflowState? state = null) : Activity.Activity<int>
    {
        public KeyedDependency Dependency { get; } = dependency;

        protected override ValueTask<Activity.ActivityTransition> ExecuteAsync(Activity.ActivityExecutionContext context)
        {
            observation.ConstructorDependency = Dependency;
            observation.State = state;
            state?.SetOutput("Count", JsonSerializer.SerializeToElement(Dependency.Value));
            return ValueTask.FromResult(Complete(Dependency.Value));
        }
    }
}

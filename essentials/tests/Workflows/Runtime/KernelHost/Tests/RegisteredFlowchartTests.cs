using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Flowchart.Internal;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredFlowchartTests
{
    [Fact]
    public void The_installed_flowchart_keeps_its_descriptor_and_historical_frame_identity()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
            new ActivitiesFlowchartFeature().ConfigureServices(collection));
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var registration = Assert.Single(provider.GetRequiredService<Activities.IActivityRegistry>().All,
            entry => entry.Descriptor.Type == Types.Flowchart);
        var previous = Assert.Single(new LegacyActivitySource([new(typeof(FlowchartActivity))], provider).Activities());

        Assert.Null(LegacyActivitySource.BridgeFor(registration));
        Assert.DoesNotContain(provider.GetServices<RuntimeActivityRegistration>(), declaration => declaration.ActivityType == typeof(FlowchartActivity));
        Assert.Contains(registration, provider.GetServices<Activities.ActivityRegistration>());
        Assert.Equal(typeof(FlowchartActivity), registration.ImplementationType);
        Assert.Equal(typeof(FlowchartActivity), registration.BindingImplementationType);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Equal(previous.Unavailable, registration.Unavailable);
        Assert.Equal("Kernel.Native.Flowchart", NativeExecutableMapper.ReadCompositeCompatibility(registration)?.PersistedFrameType);
        Assert.IsType<FlowchartActivity>(registration.Create(provider));
    }

    [Fact]
    public void The_flowchart_factory_uses_the_current_invocation_scope_for_its_engine()
    {
        IServiceProvider? resolvedFrom = null;
        var probe = new InvalidOperationException("Resolved the Flowchart engine.");
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            new ActivitiesFlowchartFeature().ConfigureServices(collection);
            collection.AddScoped<FlowchartExecutionEngine>(provider =>
            {
                resolvedFrom = provider;
                throw probe;
            });
        });
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var registration = provider.GetRequiredService<Activities.IActivityRegistry>().Find(Types.Flowchart, "1.0.0");
        Assert.NotNull(registration);
        Assert.Same(probe, Assert.Throws<InvalidOperationException>(() => registration.Create(provider)));
        Assert.Same(provider, resolvedFrom);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_selective_retry_keeps_the_failed_flowchart_path_and_joins_once(bool selective, bool continueWithIncidents)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            new ActivitiesFlowchartFeature().ConfigureServices(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.BackgroundItem>(collection);
        });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var repair = Node("repair", "Tests.BackgroundItem", descriptorType: Activities.ActivityRegistry.CatalogConsumer);
        var graph = Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "fork",
            connections = new[]
            {
                Edge("fork", "Done", "healthy"), Edge("fork", "Done", "repair"),
                Edge("healthy", "Done", "join"), Edge("repair", "Done", "join"), Edge("join", "Done", "successor")
            },
            nodeMetadata = new Dictionary<string, object> { ["fork"] = new { policyKind = "parallelFork" } }
        }), slots: [Slot("Flowchart.Activities", Probe("fork"), Probe("healthy"), repair, Probe("join"), Probe("successor"))]);
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", graph)]);
        var executable = Executable(selective ? items : graph);
        if (continueWithIncidents)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.False(workflow.InterventionRequested);
        var calls = new List<string>();
        var repaired = false;
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            MaxOutstandingJobs = 1,
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(call.Node != "repair" || repaired
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var started = await NativeTurn.StartAsync(Reopen(), workflow);
        Assert.Single(started.Jobs);
        var waiting = await started.FinishJobsAsync(Reopen());
        if (!selective)
        {
            Assert.Equal(continueWithIncidents ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, waiting.Status);
            Assert.DoesNotContain(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
            string[] expected = continueWithIncidents ? ["fork", "healthy", "repair", "join", "successor"] : ["fork", "healthy", "repair"];
            Assert.Equal(expected, calls);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(["fork", "healthy", "repair"], calls);
        var original = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal("repair", original.Node);
        Assert.NotEmpty(original.Tag!);
        var checkpoint = waiting.Native.Frames[original.Parent!].State;
        Assert.NotNull(checkpoint);

        var refaulted = await RetryAndFinishAsync(waiting, original, "still-broken");
        Assert.Equal(Contract.ActorStatus.Running, refaulted.Status);
        var replacement = Assert.Single(refaulted.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Equal((original.Node, original.Parent, original.Tag, original.OperationKey),
            (replacement.Node, replacement.Parent, replacement.Tag, replacement.OperationKey));
        Assert.True(JsonNode.DeepEquals(checkpoint, refaulted.Native.Frames[replacement.Parent!].State));

        var stale = await refaulted.DeliverAsync(Reopen(), Retry(original, "stale"));
        Assert.Empty(stale.Jobs);
        Assert.Equal(replacement.Id, Assert.Single(stale.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        Assert.Equal(["fork", "healthy", "repair", "repair"], calls);

        repaired = true;
        var finished = await RetryAndFinishAsync(stale, replacement, "repaired");
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(started.Instance, finished.Instance);
        Assert.Equal(["fork", "healthy", "repair", "repair", "repair", "join", "successor"], calls);
        Assert.Single(finished.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.StartsWith($"j:{original.Parent}:join:", StringComparison.Ordinal));

        static ExecutableNode Probe(string id) =>
            Node(id, "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer);

        async Task<NativeTurn> RetryAndFinishAsync(NativeTurn source, Native.Frame frame, string operation)
        {
            var admitted = await source.DeliverAsync(Reopen(), Retry(frame, operation));
            var running = await admitted.ResumeAsync(Reopen());
            Assert.Single(running.Jobs);
            return await running.FinishJobsAsync(Reopen());
        }
    }

    [Theory]
    [InlineData(false, "dead")]
    [InlineData(true, "")]
    public async Task The_registered_flowchart_records_which_dead_arrival_the_join_consumes(bool omitDeadPaths, string expectedDead)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(serviceCollection =>
            new ActivitiesFlowchartFeature().ConfigureServices(serviceCollection));
        var root = Node("diamond", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "choose",
            connections = new[]
            {
                Edge("choose", "Done", "live"), Edge("choose", "Other", "dead"),
                Edge("live", "Done", "join"), Edge("dead", "Done", "join")
            },
            nodeMetadata = new Dictionary<string, object> { ["choose"] = new { policyKind = "decision" } }
        }), slots: [Slot("Flowchart.Activities", Line("choose"), Line("live"), Line("dead"), Line("join"))]);
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = TextWriter.Null,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>(),
                omitDeadPaths
                    ? (_, context) => Elsa.Activities.Testing.CompositeMutations.MutateFlowchart(
                        context, (int)Kernel.Graph.FlowchartFlaws.NoDeadPaths, false)
                    : null)
        });

        var turn = await NativeTurn.StartAsync(model, workflow);

        var join = Assert.Single(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String &&
            entry.GetString()!.StartsWith("g|f|f1|diamond|join|", StringComparison.Ordinal));
        Assert.Equal(expectedDead, join.GetString()!.Split('|')[^1]);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task The_registered_flowchart_reopens_an_unversioned_waiting_frame(bool withPriorFiring, int expectedOrdinal)
    {
        var executable = ForkedFlowchart();
        var predecessor = await NativeTurn.StartAsync(MapPrototype(executable), new FixtureNativeOptions { ConsoleOutput = TextWriter.Null });
        Assert.Equal(Contract.ActorStatus.Running, predecessor.Status);
        Assert.Equal(2, predecessor.Native.Waits.Count);
        var priorFrame = Assert.Single(predecessor.Native.Frames.Values, frame => frame.Node == "flow");
        Assert.Equal("Kernel.Native.Flowchart", priorFrame.ActivityType);
        var engine = Assert.IsType<JsonObject>(priorFrame.State);
        Assert.NotEmpty(Assert.IsType<JsonArray>(engine["activeChildren"]));
        Assert.False(engine.ContainsKey("version"));
        Assert.False(engine.ContainsKey("state"));
        if (withPriorFiring)
        {
            priorFrame.State = new JsonObject
            {
                ["engine"] = engine,
                ["firings"] = new JsonObject { ["join|-"] = 1 }
            };
        }

        using var services = RegisteredParallelTests.Host.BuildServices(serviceCollection =>
            new ActivitiesFlowchartFeature().ConfigureServices(serviceCollection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ConsoleOutput = TextWriter.Null,
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });

        var joined = await predecessor.DeliverAsync(Reopen(), Resume("left"), Resume("right"));

        Assert.Equal(Contract.ActorStatus.Running, joined.Status);
        Assert.Equal(predecessor.Instance, joined.Instance);
        var reopenedFrame = joined.Native.Frames[priorFrame.Id];
        Assert.Equal(priorFrame.ActivityType, reopenedFrame.ActivityType);
        var reopened = Assert.IsType<JsonObject>(reopenedFrame.State);
        Assert.Equal(1, reopened["version"]!.GetValue<int>());
        var checkpoint = Assert.IsType<JsonObject>(reopened["state"]);
        Assert.Equal(expectedOrdinal, checkpoint["firings"]!["join|-"]!.GetValue<int>());
        var joinWait = Assert.Single(joined.Native.Waits.Values);
        var joinFrame = joined.Native.Frames[joinWait.Frame];
        Assert.Equal("join", joinFrame.Node);
        Assert.Equal(priorFrame.Id, joinFrame.Parent);
        Assert.EndsWith($"|^join#{expectedOrdinal}", joinFrame.Tag, StringComparison.Ordinal);

        var finished = await joined.DeliverAsync(Reopen(), Resume("join"));

        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Empty(finished.Native.Waits);
        Assert.Empty(finished.Native.Frames);
    }

    [Theory]
    [InlineData("left", "right")]
    [InlineData("right", "left")]
    public async Task The_stored_registered_flowchart_reopens_each_arrival_and_fires_the_same_join_once(string first, string last)
    {
        var executable = ForkedFlowchart();
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        using var services = RegisteredParallelTests.Host.BuildServices(serviceCollection =>
            new ActivitiesFlowchartFeature().ConfigureServices(serviceCollection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ConsoleOutput = TextWriter.Null,
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var waiting = await NativeTurn.StartAsync(Reopen(), workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(2, waiting.Native.Waits.Count);
        var original = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "flow");
        Assert.Equal("Kernel.Native.Flowchart", original.ActivityType);
        Assert.Equal(1, original.State!["version"]!.GetValue<int>());

        var partial = await waiting.DeliverAsync(Reopen(), Resume(first), Resume(first));
        Assert.Equal(Contract.ActorStatus.Running, partial.Status);
        Assert.Equal($"event:{last}", Assert.Single(partial.Native.Waits).Value.Key);
        var joinPrefix = $"j:{original.Id}:join:";
        Assert.DoesNotContain(partial.Recorded, entry => entry.ToString().StartsWith(joinPrefix, StringComparison.Ordinal));

        var joined = await partial.DeliverAsync(Reopen(), Resume(first), Resume(last), Resume(last));
        Assert.Equal(Contract.ActorStatus.Running, joined.Status);
        Assert.Single(joined.Recorded, entry => entry.ToString().StartsWith(joinPrefix, StringComparison.Ordinal));
        var reopened = joined.Native.Frames[original.Id];
        Assert.Equal(original.ActivityType, reopened.ActivityType);
        Assert.Equal(1, reopened.State!["state"]!["firings"]!["join|-"]!.GetValue<int>());
        var join = joined.Native.Frames[Assert.Single(joined.Native.Waits).Value.Frame];
        Assert.Equal("join", join.Node);
        Assert.Equal(original.Id, join.Parent);
        Assert.EndsWith("|^join#1", join.Tag, StringComparison.Ordinal);

        var finished = await joined.DeliverAsync(Reopen(), Resume("join"));
        Assert.Equal(waiting.Instance, finished.Instance);
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Empty(finished.Native.Waits);
        Assert.Empty(finished.Native.Frames);
        Assert.DoesNotContain(finished.Recorded, entry => entry.ToString().StartsWith(joinPrefix, StringComparison.Ordinal));
    }

    private static WorkflowExecutable ForkedFlowchart() =>
        Executable(Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "fork",
            connections = new[]
            {
                Edge("fork", "Done", "left"), Edge("fork", "Done", "right"),
                Edge("left", "Done", "join"), Edge("right", "Done", "join")
            },
            nodeMetadata = new Dictionary<string, object> { ["fork"] = new { policyKind = "parallelFork" } }
        }), slots: [Slot("Flowchart.Activities", Line("fork"), EventWait("left"), EventWait("right"), EventWait("join"))]));

    private static object Edge(string from, string outcome, string to) =>
        new { source = new { nodeId = from, port = outcome }, target = new { nodeId = to } };

    private static ExecutableNode EventWait(string id) =>
        Node(id, Types.Event, [Literal("EventName", id, "String")]);

    private static Contract.Message Resume(string name) =>
        new($"resume-{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static Contract.Message Retry(Native.Frame source, string operation) =>
        new(operation, Native.NativeRetry.Kind, JsonSerializer.Serialize(
            new Native.NativeRetry(operation, source.Id, source.Intervention!.Id, "operator repaired the item") { RequireSelective = true }));

    private static ExecutableNode Line(string id) =>
        WriteLine(id, Literal("text", id, "String"));
}

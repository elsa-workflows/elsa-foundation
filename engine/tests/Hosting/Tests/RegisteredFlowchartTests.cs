using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Flowchart;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Workflows.Engine.Contracts;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class RegisteredFlowchartTests
{
    [Fact]
    public void A_connection_to_a_node_it_does_not_have_is_refused()
    {
        var flow = Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new { startNodeId = "first", connections = new[] { Edge("first", "Done", "missing") } }),
            slots: [Slot("Flowchart.Activities", [WriteLine("first", Literal("text", "f"))])]);

        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(Executable(flow)));

        Assert.Contains("missing", refused.Message);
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
        var calls = new List<string>();
        var repaired = false;
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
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
            record.GetString()!.Contains($":j:{original.Parent}:join:", StringComparison.Ordinal));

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
                        context, (int)Elsa.Workflows.Runtime.Graph.FlowchartFlaws.NoDeadPaths, false)
                    : null)
        });

        var turn = await NativeTurn.StartAsync(model, workflow);

        var join = Assert.Single(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String &&
            entry.GetString()!.Contains(":g|f|f1|diamond|join|", StringComparison.Ordinal));
        Assert.Equal(expectedDead, join.GetString()!.Split('|')[^1]);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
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
        Assert.Equal(1, original.State!["version"]!.GetValue<int>());

        var partial = await waiting.DeliverAsync(Reopen(), Resume(first), Resume(first));
        Assert.Equal(Contract.ActorStatus.Running, partial.Status);
        Assert.Equal($"event:{last}", Assert.Single(partial.Native.Waits).Value.Key);
        var joinEntry = $":j:{original.Id}:join:";
        Assert.DoesNotContain(partial.Recorded, entry => entry.ToString().Contains(joinEntry, StringComparison.Ordinal));

        var joined = await partial.DeliverAsync(Reopen(), Resume(first), Resume(last), Resume(last));
        Assert.Equal(Contract.ActorStatus.Running, joined.Status);
        Assert.Single(joined.Recorded, entry => entry.ToString().Contains(joinEntry, StringComparison.Ordinal));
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
        Assert.DoesNotContain(finished.Recorded, entry => entry.ToString().Contains(joinEntry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_branches_of_a_flowchart_share_its_own_variable_across_a_wait_and_restart()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection => new ActivitiesFlowchartFeature().ConfigureServices(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var flow = Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "fork",
            connections = new[]
            {
                Edge("fork", "Done", "write"), Edge("fork", "Done", "wait"),
                Edge("write", "Done", "after"), Edge("wait", "Done", "after")
            },
            nodeMetadata = new Dictionary<string, object> { ["fork"] = new { policyKind = "parallelFork" } }
        }) with { ScopeDeclarations = [Variable("message", "Message", "initial")] }, slots: [Slot("Flowchart.Activities",
            Line("fork"),
            Intrinsic("write", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("message", "flow"),
                Literal(WorkflowIntrinsicInputKeys.Value, "saved-local", "String")),
            EventWait("wait"),
            WriteLine("after", VariableRead("text", "message", "flow")))]);
        var root = Sequence("root", flow, WriteLine("outer", VariableRead("text", "message", WorkflowScope)));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("message", "Message", "outer-value")),
            KernelHostCapabilities.All, null, activityRegistry: registry);
        using var output = new StringWriter();
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });

        var waiting = await NativeTurn.StartAsync(Reopen(), workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.LexicalScopes!);

        var finished = await waiting.DeliverAsync(Reopen(), Resume("wait"));
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(string.Join(Environment.NewLine, "fork", "saved-local", "outer-value", ""), output.ToString());
        Assert.Null(finished.Native.LexicalScopes);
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
            new Native.NativeRetry(operation, source.Id, source.Intervention!.Id, "operator repaired the item")));

    private static ExecutableNode Line(string id) =>
        WriteLine(id, Literal("text", id, "String"));
}

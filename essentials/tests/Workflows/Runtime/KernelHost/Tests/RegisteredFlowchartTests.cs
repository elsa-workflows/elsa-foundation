using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Flowchart;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredFlowchartTests
{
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
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = TextWriter.Null,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });

        var joined = await predecessor.DeliverAsync(model, Resume("left"), Resume("right"));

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

        var finished = await joined.DeliverAsync(model, Resume("join"));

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

    private static ExecutableNode Line(string id) =>
        WriteLine(id, Literal("text", id, "String"));
}

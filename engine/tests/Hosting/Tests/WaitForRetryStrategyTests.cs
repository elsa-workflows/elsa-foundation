using Elsa.Primitives.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Under WaitForRetry a faulted activity is held in every built-in container, and the run goes on after a retry.</summary>
public sealed class WaitForRetryStrategyTests
{
    private static readonly RuntimeVariableDeclaration Order = Variable("order", "order", new { number = 1 });

    public static TheoryData<string, int> Containers => new()
    {
        { "sequence", 1 }, { "flowchart", 1 }, { "parallel", 1 }, { "if", 1 }, { "for", 1 }, { "foreach", 1 },
        { "parallel-foreach", 3 }, { "reusable", 1 }, { "nested", 1 }
    };

    [Theory]
    [MemberData(nameof(Containers))]
    public async Task A_faulted_activity_is_held_until_a_retry_succeeds(string container, int held)
    {
        using var host = new Host(Sequence("root", Leaf("before"), Container(container), Leaf("after")));

        var turn = await host.StartAsync();
        Assert.Equal(Contract.ActorStatus.Running, turn.Status);
        Assert.Equal(held, Held(turn).Length);
        Assert.DoesNotContain("after", host.Calls);

        turn = await host.RetryAsync(turn, "still-down");
        Assert.Equal(held, Held(turn).Length);

        host.Down = false;
        for (var retry = 0; Held(turn).Length > 0; retry++) turn = await host.RetryAsync(turn, "up-" + retry);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Single(host.Calls, "before");
        Assert.Single(host.Calls, "after");
    }

    [Fact]
    public async Task Another_branch_goes_on_while_an_activity_is_held()
    {
        using var host = new Host(RegisteredParallelTests.Fork(null, Leaf("down"), Sequence("other", Leaf("one"), Leaf("two"))));

        var turn = await host.StartAsync();

        Assert.Equal(["down", "one", "two"], host.Calls.Order());
        Assert.Equal("down", Assert.Single(Held(turn)).Node);
    }

    [Fact]
    public async Task A_loop_whose_input_cannot_be_read_is_held()
    {
        using var host = new Host(Sequence("root", Loop(Leaf("one"), VariableMember("End", "order", "customer"))));

        var turn = await host.StartAsync();

        Assert.Equal("for", Assert.Single(Held(turn)).Node);
    }

    public static TheoryData<string> Unheld => ["only-activity", "set", "reusable-input", "loop-over-a-number", "beside-a-held-activity"];

    [Theory]
    [MemberData(nameof(Unheld))]
    public async Task A_fault_that_cannot_be_held_ends_the_run(string failure)
    {
        var missing = VariableMember("value", "order", "customer");
        using var host = new Host(failure switch
        {
            "only-activity" => Leaf("down"),
            "set" => Sequence("root", Set("set", "order", missing)),
            "reusable-input" => Sequence("root", Reusable(Leaf("one"), VariableMember("amount", "order", "customer"))),
            "loop-over-a-number" => Sequence("root", ForEach(Leaf("one"), Literal("Collection", 5, "Object"))),
            _ => RegisteredParallelTests.Fork(null, Leaf("down"), Sequence("other", Set("set", "order", missing)))
        });

        var turn = await host.StartAsync();

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
    }

    private static ExecutableNode Container(string container) => container switch
    {
        "sequence" => Sequence("inner", Leaf("down")),
        "flowchart" => Flowchart("inner", [Leaf("one"), Leaf("down"), Leaf("two")], ("one", "Done", "down"), ("down", "Done", "two")),
        "parallel" => RegisteredParallelTests.Fork(null, Leaf("down"), Leaf("other")),
        "if" => Node("if", Types.If, [Literal("Condition", true, "Boolean")],
            Structure(Activities.If.Activities.If.StructureKind, new { then = "down" }), [Slot(Activities.If.Activities.If.ThenSlotName, Leaf("down"))]),
        "for" => Loop(Leaf("down"), Literal("End", 3, "Int32")),
        "foreach" => ForEach(Leaf("down"), Literal("Collection", new[] { 1, 2, 3 }, "Object")),
        "parallel-foreach" => Node("parallel-foreach", "Elsa.ParallelForEach", [Literal("Collection", new[] { 1, 2, 3 }, "Object")],
            Structure(Activities.ParallelForEach.Activities.ParallelForEach.StructureKind, new { body = "down" }),
            [Slot(Activities.ParallelForEach.Activities.ParallelForEach.BodySlotName, Leaf("down"))]),
        "reusable" => Reusable(Sequence("inner", Leaf("one"), Leaf("down")), Literal("amount", 7, "Int32")),
        "nested" => ForEach(Flowchart("chart", [Reusable(RegisteredParallelTests.Fork(null, Leaf("down"), Leaf("other")), Literal("amount", 7, "Int32"))]),
            Literal("Collection", new[] { 1, 2, 3 }, "Object")),
        _ => throw new ArgumentOutOfRangeException(nameof(container))
    };

    private static ExecutableNode Leaf(string id) => Node(id, "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer);

    private static ExecutableNode Loop(ExecutableNode body, RuntimeInputBinding end) => Node("for", Types.For, [Literal("Start", 1, "Int32"), end],
        Structure(Activities.For.Activities.For.StructureKind, new { body = body.ExecutableNodeId }),
        [Slot(Activities.For.Activities.For.BodySlotName, body)]);

    private static ExecutableNode ForEach(ExecutableNode body, RuntimeInputBinding collection) => Node("foreach", Types.ForEach, [collection],
        Structure(Activities.ForEach.Activities.ForEach.StructureKind, new { body = body.ExecutableNodeId }),
        [Slot(Activities.ForEach.Activities.ForEach.BodySlotName, body)]);

    private static ExecutableNode Reusable(ExecutableNode body, RuntimeInputBinding amount) => Node("reusable", "Acme.Reusable", [amount],
        slots: [Slot("activity-graph", body)], descriptorType: "elsa.graph-activity", descriptor: new
        {
            entryNodeId = body.ExecutableNodeId,
            inputs = new[] { new { referenceKey = "amount", type = new { alias = "Int32" } } },
            requiredInputReferenceKeys = new[] { "amount" }
        });

    private static Native.Frame[] Held(NativeTurn turn) => [.. turn.Native.Frames.Values.Where(frame => frame.Intervention is not null)];

    /// <summary>Runs a workflow whose activity "down" faults while <see cref="Down"/> is set.</summary>
    private sealed class Host : IDisposable
    {
        private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(services =>
            new Activities.Flowchart.ActivitiesFlowchartFeature().ConfigureServices(services));
        private readonly Native.Workflow _workflow;

        public Host(ExecutableNode root) => _workflow = NativeExecutableMapper.Map(
            WithIncidentStrategy(Executable(root, Order), IncidentStrategyBuiltIns.WaitForRetryReference), EngineHostCapabilities.All, null,
            activityRegistry: _services.GetRequiredService<Activities.IActivityRegistry>());

        public bool Down { get; set; } = true;
        public List<string> Calls { get; } = [];

        public async Task<NativeTurn> StartAsync() => await DrainAsync(await NativeTurn.StartAsync(Open(), _workflow));

        public async Task<NativeTurn> RetryAsync(NativeTurn turn, string operation) =>
            await DrainAsync(await turn.DeliverAsync(Open(), SelectiveItemRetryTests.Retry(Held(turn)[0], operation)));

        private async Task<NativeTurn> DrainAsync(NativeTurn turn)
        {
            while (turn.Sent.Any(sent => sent.Message.Kind == Native.NativeKinds.Continue)) turn = await turn.ResumeAsync(Open());
            return turn;
        }

        private Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(_workflow), new FixtureNativeOptions
        {
            RepeatableRegisteredInputs = true,
            HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                Calls.Add(call.Node);
                return ValueTask.FromResult(Down && call.Node == "down"
                    ? new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "The service is down."))
                    : new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done"));
            }
        });

        public void Dispose() => _services.Dispose();
    }
}

using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Workflows.Engine.Contracts;
using Native = Elsa.Workflows.Engine.Model;
using ParallelForEach = Elsa.Activities.ParallelForEach.Activities.ParallelForEach;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>#5832: passes of a ParallelForEach wait at the same time, and each keeps its own item across a reopen.</summary>
public sealed class RegisteredParallelForEachTests
{
    [Fact]
    public async Task Waiting_passes_do_not_hold_back_the_others_and_complete_in_any_order()
    {
        var body = Sequence("body",
            Node("wait", Types.Event, [VariableRead("EventName", "currentItem", "loop")]),
            SetOutput("after", "last", VariableRead("value", "currentItem", "loop")));
        using var host = new Host(Loop(["a", "b", "c"], degree: 2, body));

        var waiting = await NativeTurn.StartAsync(host.Open(), host.Workflow);
        Assert.Equal(["event:a", "event:b"], Waits(waiting));

        var second = await waiting.DeliverAsync(host.Open(), Resume("b"));
        Assert.Equal(["event:a", "event:c"], Waits(second));

        var repeated = await second.DeliverAsync(host.Open(), Resume("b"));
        Assert.Equal(["event:a", "event:c"], Waits(repeated));

        var third = await repeated.DeliverAsync(host.Open(), Resume("c"));
        Assert.Equal(Contract.ActorStatus.Running, third.Status);
        var finished = await third.DeliverAsync(host.Open(), Resume("a"));
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal("a", finished.Output!["last"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_faulted_pass_can_be_retried_alone_while_the_others_complete()
    {
        var repaired = false;
        var calls = new List<string>();
        using var host = new Host(SelectiveItemRetryTests.Retryable(Loop(["a", "b", "c"], degree: 3, Leaf("body", VariableRead("Item", "currentItem", "loop")))),
            (call, _) =>
            {
                var item = call.Inputs["Item"]!.GetValue<string>();
                calls.Add(item);
                return ValueTask.FromResult(item == "b" && !repaired
                    ? new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item."))
                    : new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
            });

        var waiting = await NativeTurn.StartAsync(host.Open(), host.Workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(["a", "b", "c"], calls);
        var faulted = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);

        repaired = true;
        var retry = new Native.NativeRetry("retry", faulted.Id, faulted.Intervention!.Id, "retry item");
        var accepted = await waiting.DeliverAsync(host.Open(), new Contract.Message("retry", Native.NativeRetry.Kind, JsonSerializer.Serialize(retry)));
        var finished = await accepted.ResumeAsync(host.Open());

        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(["a", "b", "c", "b"], calls);
    }

    /// <summary>Two passes run the same nodes at the same time, so a result belongs to the pass that produced it.</summary>
    [Fact]
    public async Task A_step_reads_the_result_of_its_own_pass_also_after_a_wait()
    {
        var read = new List<string>();
        var body = Sequence("body",
            Leaf("produce", VariableRead("Item", "currentItem", "loop")),
            Node("wait", Types.Event, [VariableRead("EventName", "currentItem", "loop")]),
            Leaf("consume", Result("Own", "produce", "$result")));
        using var host = new Host(Loop(["a", "b"], degree: 2, body), (call, _) =>
        {
            if (call.Inputs.ContainsKey("Own")) read.Add(call.Inputs["Own"]?.GetValue<string>() ?? "nothing");
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, call.Inputs["Item"]?.DeepClone(), "Done"));
        });

        var waiting = await NativeTurn.StartAsync(host.Open(), host.Workflow);
        var second = await waiting.DeliverAsync(host.Open(), Resume("a"));
        var finished = await second.DeliverAsync(host.Open(), Resume("b"));

        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(["a", "b"], read);
    }

    /// <summary>The run's incident strategy decides what a fault ends, as for a Parallel; the loop itself cancels nothing.</summary>
    [Theory]
    [InlineData(false, "a1 b1 b2", Contract.ActorStatus.Faulted)]
    [InlineData(true, "a1 a2 b1 b2 c1 c2", Contract.ActorStatus.Finished)]
    public async Task A_faulted_pass_lets_the_others_go_on(bool continues, string expected, Contract.ActorStatus status)
    {
        var calls = new List<string>();
        var body = Sequence("body",
            Leaf("1", VariableRead("Item", "currentItem", "loop")),
            Leaf("2", VariableRead("Item", "currentItem", "loop")));
        using var host = new Host(Loop(["a", "b", "c"], degree: 2, body), (call, _) =>
        {
            var item = call.Inputs["Item"]!.GetValue<string>();
            calls.Add(item + call.Node);
            return ValueTask.FromResult(item == "a"
                ? new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item."))
                : new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
        }, continues ? IncidentStrategyBuiltIns.ContinueWithIncidentsReference : IncidentStrategyBuiltIns.FaultReference);

        var ended = await NativeTurn.StartAsync(host.Open(), host.Workflow);

        Assert.Equal(expected, string.Join(' ', calls.Order(StringComparer.Ordinal)));
        Assert.Equal(status, ended.Status);
    }

    private static ExecutableNode Leaf(string id, params RuntimeInputBinding[] inputs) =>
        Node(id, "Tests.Leaf", inputs, descriptorType: Activities.ActivityRegistry.CatalogConsumer);

    private static ExecutableNode Loop(string[] items, int degree, ExecutableNode body) =>
        Node("loop", "Elsa.ParallelForEach",
            [Literal("Collection", items, "Object"), Literal("MaxDegreeOfParallelism", degree, "Int32")],
            Structure(ParallelForEach.StructureKind, new { body = "body", iterationValues = new[] { "currentItem", "currentIndex" } }),
            [Slot(ParallelForEach.BodySlotName, body)]);

    private static string[] Waits(NativeTurn turn) => [.. turn.Native.Waits.Values.Select(wait => wait.Key).Order(StringComparer.Ordinal)];

    private static Contract.Message Resume(string name) =>
        new($"event:{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private sealed class Host : IDisposable
    {
        private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(SelectiveItemRetryTests.AddRetryableItems);
        private readonly Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? _runLeaf;

        public Host(ExecutableNode root, Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? runLeaf = null,
            IncidentStrategyReference? strategy = null)
        {
            _runLeaf = runLeaf;
            var registry = _services.GetRequiredService<Activities.IActivityRegistry>();
            Workflow = NativeExecutableMapper.Map(WithIncidentStrategy(Executable(root), strategy ?? IncidentStrategyBuiltIns.FaultReference), EngineHostCapabilities.All, null, activityRegistry: registry);
        }

        public Native.Workflow Workflow { get; }

        public Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(Workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = _runLeaf
        });

        public void Dispose() => _services.Dispose();
    }
}

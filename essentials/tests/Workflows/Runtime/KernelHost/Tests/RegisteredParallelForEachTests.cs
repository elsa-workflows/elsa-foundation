using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;
using ParallelForEach = Elsa.Activities.ParallelForEach.Activities.ParallelForEach;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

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
        using var host = new Host(Loop(["a", "b", "c"], degree: 3, Node("body", "Tests.Leaf", [VariableRead("Item", "currentItem", "loop")], descriptorType: Activities.ActivityRegistry.CatalogConsumer)),
            (call, _) =>
            {
                var item = call.Inputs["Item"]!.GetValue<string>();
                calls.Add(item);
                return ValueTask.FromResult(item == "b" && !repaired
                    ? new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item."))
                    : new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
            });
        host.Workflow.InterventionRequested = true;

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
        private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices();
        private readonly Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? _runLeaf;

        public Host(ExecutableNode root, Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? runLeaf = null)
        {
            _runLeaf = runLeaf;
            var registry = _services.GetRequiredService<Activities.IActivityRegistry>();
            Workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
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

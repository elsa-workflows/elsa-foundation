using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Sequence;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Native = Kernel.Native;
using Contract = Kernel.Foundation.Contracts;
using Parallel = Elsa.Activities.Parallel.Activities.Parallel;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredParallelTests
{
    [Theory]
    [InlineData(Native.NativeFlaw.None, 1)]
    [InlineData(Native.NativeFlaw.JoinWithoutGuard, 2)]
    public async Task The_installed_parallel_is_killed_by_the_duplicate_join_mutation(Native.NativeFlaw flaw, int completions)
    {
        var parallel = Fork(1, WriteLine("first", Literal("text", "one")), WriteLine("second", Literal("text", "two")));
        var root = Sequence("root", parallel, Node("hold", Types.Event, [Literal("EventName", "finish", "String")]));
        using var host = new Host(root, flaw);

        var turn = await NativeTurn.StartAsync(host.Model, host.Workflow);

        Assert.Equal(completions, Completions(turn));
        if (flaw == Native.NativeFlaw.None)
        {
            Assert.Equal(Contract.ActorStatus.Running, turn.Status);
            Assert.Single(turn.Native.Waits);
            Assert.Equal("one" + Environment.NewLine, host.Output.ToString());
        }
        else
        {
            Assert.Equal("one" + Environment.NewLine + "two" + Environment.NewLine, host.Output.ToString());
        }
    }

    [Fact]
    public async Task The_installed_parallel_keeps_one_obligation_when_a_physical_frame_is_retried()
    {
        var invocations = new List<Native.NativeHostedCall>();
        var root = Fork(null,
            Node("child", "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer),
            Node("wait", Types.Event, [Literal("EventName", "finish", "String")]));
        using var host = new Host(root, runLeaf: (call, _) =>
        {
            invocations.Add(call);
            return ValueTask.FromResult(invocations.Count == 1
                ? new Native.Transition(Native.TransitionKind.Fault,
                    Fault: new Native.ActivityFault("tests.retry", "Retry this child."))
                : new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
        });
        host.Workflow.InterventionRequested = true;
        var waiting = await NativeTurn.StartAsync(host.Model, host.Workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var source = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "child");
        var incident = Assert.IsType<Native.NativeIntervention>(source.Intervention);
        var request = new Native.NativeRetry("retry-1", source.Id, incident.Id, "retry child");

        var accepted = await waiting.DeliverAsync(host.Model,
            Retry("request", request), Retry("duplicate", request), Retry("old-source", request with { Id = "retry-2" }));
        var receipt = Assert.Single(accepted.Native.Retries!).Value;
        Assert.Equal(source.Id, receipt.Source.Id);
        Assert.Equal(receipt.Successor, Assert.Single(accepted.Native.Agenda).Frame);
        Assert.DoesNotContain(source.Id, accepted.Native.Frames.Keys);

        var retried = await accepted.ResumeAsync(host.Model);
        Assert.Equal(Contract.ActorStatus.Running, retried.Status);
        Assert.Equal([source.Id, receipt.Successor], invocations.Select(call => call.Frame));
        var resumed = await retried.DeliverAsync(host.Model, Retry("old-source-late", request with { Id = "retry-3" }),
            new Contract.Message("finish", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus("finish", null))));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(1, Completions(resumed));
        Assert.Empty(resumed.Native.Frames);
        Assert.Empty(resumed.Native.Waits);
        Assert.Equal(2, invocations.Count);
    }

    private static Contract.Message Retry(string message, Native.NativeRetry retry) =>
        new(message, Native.NativeRetry.Kind, JsonSerializer.Serialize(retry));

    private static int Completions(NativeTurn turn) => turn.Recorded.Count(entry => entry.ValueKind == JsonValueKind.String &&
        entry.GetString() is { } line && line.StartsWith("c:", StringComparison.Ordinal) && line.EndsWith(":parallel", StringComparison.Ordinal));

    private static ExecutableNode Fork(int? threshold, params ExecutableNode[] children) =>
        Node("parallel", "Elsa.Parallel",
            structure: Structure(Parallel.StructureKind, new
            {
                branches = children.Select(child => new { name = child.ExecutableNodeId, activity = child.ExecutableNodeId }),
                threshold
            }),
            slots: children.Select(child => Slot(Parallel.BranchSlotName(child.ExecutableNodeId), child)).ToArray());

    internal sealed class Host : IDisposable
    {
        private readonly ServiceProvider _services;
        public Native.NativeExecutionModel Model { get; }
        public Native.Workflow Workflow { get; }
        public StringWriter Output { get; } = new();

        public Host(ExecutableNode root, Native.NativeFlaw flaw = Native.NativeFlaw.None,
            Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? runLeaf = null)
        {
            _services = BuildServices();
            var registry = _services.GetRequiredService<Activities.IActivityRegistry>();
            Workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
            Assert.Equal(typeof(Native.HostedComposite), Workflow.Nodes["parallel"].Type);
            Model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(Workflow), new FixtureNativeOptions
            {
                Flaws = flaw,
                ConsoleOutput = Output,
                HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>(),
                    flaw == Native.NativeFlaw.JoinWithoutGuard
                        ? (native, context) => Elsa.Activities.Testing.CompositeMutations.RepeatJoin(context, native.Join)
                        : null),
                RunRegisteredLeaf = runLeaf
            });
        }

        internal static ServiceProvider BuildServices(Action<IServiceCollection>? configure = null)
        {
            var services = new ServiceCollection();
            new ActivitiesControlFlowFeature().ConfigureServices(services);
            new ActivitiesSequenceFeature().ConfigureServices(services);
            Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCompositeTests.LeafActivity>(services);
            Activities.ActivityServiceCollectionExtensions.AddActivity<InstalledCompositeTests.ObserveOutcomesActivity>(services);
            services.AddSingleton<Activities.IActivityRegistry>(provider =>
            {
                var declarations = provider.GetServices<RuntimeActivityRegistration>().Where(item => !item.UseNativeTwin).ToArray();
                var registered = new LegacyActivitySource(declarations, provider).Activities().ToArray();
                var keys = registered.Select(item => item.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
                var others = FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(item => !keys.Contains(item.Descriptor.Type));
                return new KernelActivityRegistry([.. registered, .. others, .. provider.GetServices<Activities.ActivityRegistration>()], [], provider);
            });
            configure?.Invoke(services);
            return services.BuildServiceProvider();
        }

        public void Dispose()
        {
            Output.Dispose();
            _services.Dispose();
        }
    }
}

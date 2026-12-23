using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Sequence;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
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
    [Fact]
    public void Parallel_registers_its_exact_composite_class_without_the_legacy_bridge()
    {
        using var services = Host.BuildServices();
        using var scope = services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, entry => entry.Descriptor.Type == "Elsa.Parallel");
        var previous = Assert.Single(new LegacyActivitySource([new(typeof(Parallel))], services).Activities());

        Assert.Null(LegacyActivitySource.BridgeFor(registration));
        Assert.Contains(registration, services.GetServices<Activities.ActivityRegistration>());
        Assert.DoesNotContain(services.GetServices<RuntimeActivityRegistration>(), entry => entry.ActivityType == typeof(Parallel));
        Assert.Equal(typeof(Parallel), registration.ImplementationType);
        Assert.Equal(typeof(Parallel), registration.BindingImplementationType);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Equal(previous.Unavailable, registration.Unavailable);
        Assert.IsType<Parallel>(registration.Create(scope.ServiceProvider));
    }

    [Fact]
    public void The_parallel_fixture_still_refuses_two_installed_registrations_for_the_same_version()
    {
        using var services = Host.BuildServices();
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, entry => entry.Descriptor.Type == "Elsa.Parallel");
        using var duplicate = Host.BuildServices(collection => collection.AddSingleton(registration));

        var error = Assert.Throws<ArgumentException>(() => duplicate.GetRequiredService<Activities.IActivityRegistry>());
        Assert.Contains("registered more than once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_parallel_factory_resolves_the_optional_store_from_the_current_scope()
    {
        IServiceProvider? resolvedFrom = null;
        var probe = new InvalidOperationException("Resolved scoped state store.");
        using var services = Host.BuildServices(collection => collection.AddScoped<IActivityExecutionStateStore>(provider =>
        {
            resolvedFrom = provider;
            throw probe;
        }));
        using var scope = services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, entry => entry.Descriptor.Type == "Elsa.Parallel");

        Assert.Same(probe, Assert.Throws<InvalidOperationException>(() => registration.Create(scope.ServiceProvider)));
        Assert.Same(scope.ServiceProvider, resolvedFrom);
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reopened_parallel_counts_each_branch_once_and_cancels_the_losing_wait(bool migrate)
    {
        var executable = Executable(Fork(2, Wait("first"), Wait("second"), Wait("third")));
        var reordered = ExecutableOf("parallel-reordered", DefinitionId, Fork(2, Wait("third"), Wait("second"), Wait("first")));
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        await store.SaveAsync(reordered);
        using var services = Host.BuildServices();
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var target = NativeExecutableMapper.Map(reordered, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Native.NativeExecutionModel Reopen(Native.WorkflowRegistry? known = null) => new(known ?? new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var waiting = await NativeTurn.StartAsync(Reopen(), workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(3, waiting.Native.Waits.Count);
        var losing = Assert.Single(waiting.Native.Waits, entry => entry.Value.Key == "event:third");

        var first = await waiting.DeliverAsync(Reopen(), Resume("first"));
        Assert.Equal(Contract.ActorStatus.Running, first.Status);
        Assert.Equal(2, first.Native.Waits.Count);
        Assert.Equal(0, Completions(first));

        NativeTurn duplicate;
        if (migrate)
        {
            var migration = Reopen(new Native.WorkflowRegistry().Add(workflow).Add(target));
            Assert.Null(migration.PrepareMigration(first.Instance, first.Native, target.Id, out var selection, out var prepared));
            Assert.Equal(target.ExecutableSelection, selection);
            Assert.Null(prepared);
            duplicate = await first.DeliverMigratedAsync(Reopen(), target, first.Native, Resume("first"));
        }
        else duplicate = await first.DeliverAsync(Reopen(), Resume("first"));

        Assert.Equal(Contract.ActorStatus.Running, duplicate.Status);
        Assert.Equal(first.Native.Waits.Keys.Order(), duplicate.Native.Waits.Keys.Order());
        Assert.Equal(0, Completions(duplicate));

        var finished = await duplicate.DeliverAsync(Reopen(), Resume("second"), Resume("second"));
        Assert.Equal(waiting.Instance.Ref, finished.Instance.Ref);
        Assert.Equal(migrate ? target.ExecutableSelection : waiting.Instance.ExecutableSelection, finished.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(1, Completions(finished));
        Assert.Empty(finished.Native.Waits);
        Assert.Contains((losing.Value.Key, losing.Key), finished.Unsubscribed);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(1, 1)]
    public async Task A_parallel_with_a_branch_fault_drains_its_ready_sibling_and_requires_quorum(int? threshold, int joins)
    {
        var root = Fork(threshold, Node("broken", Types.Fault,
                [Literal("code", "tests.parallel.branch", "String"), Literal("message", "The branch failed.", "String")]),
            WriteLine("ready", Literal("text", "The sibling ran.")));
        using var host = new Host(root);

        var turn = await NativeTurn.StartAsync(host.Model, host.Workflow);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("tests.parallel.branch", turn.SubStatus);
        Assert.Equal("The sibling ran." + Environment.NewLine, host.Output.ToString());
        Assert.Empty(turn.Native.Waits);
        Assert.Equal(joins, Completions(turn));
    }

    private static Contract.Message Resume(string name) =>
        new($"event:{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static ExecutableNode Wait(string name) =>
        Node(name, Types.Event, [Literal("EventName", name, "String")]);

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
                var declarations = provider.GetServices<RuntimeActivityRegistration>().ToArray();
                var registered = new LegacyActivitySource(declarations, provider).Activities().ToArray();
                var installed = provider.GetServices<Activities.ActivityRegistration>().ToArray();
                // The prototype supplies only activities missing from the installed fixture. A synthetic
                // entry must not make an older version selectable for a real installed activity.
                var keys = registered.Select(item => item.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
                keys.UnionWith(installed.Where(item => item.Descriptor.Kind == Activities.ActivityKind.Composite &&
                    item is { FactoryBindsDeclaredImplementation: true, ImplementationType: { } impl } &&
                    item.BindingImplementationType == impl && typeof(Activities.CompositeActivity).IsAssignableFrom(impl))
                    .Select(item => item.Descriptor.Type));
                var others = FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(item => !keys.Contains(item.Descriptor.Type));
                return new KernelActivityRegistry([.. registered, .. others, .. installed], [], provider);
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

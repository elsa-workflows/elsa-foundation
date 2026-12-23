using System.Text.Json;
using Elsa.Activities.Primitives;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Publisher = Elsa.Activities.Primitives.Activities.PublishEvent;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using EventActivity = Elsa.Activities.Primitives.Activities.Event;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class EventModuleRegistrationTests
{
    [Fact]
    public void The_direct_waiting_registration_keeps_the_legacy_descriptor_and_event_prefix()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var registration = Registered(scope.ServiceProvider);
        var previous = Legacy(scope.ServiceProvider);

        Assert.Equal(typeof(EventActivity), registration.ImplementationType);
        Assert.Equal(typeof(EventActivity), registration.BindingImplementationType);
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        Assert.Equal("event", registration.KeyPrefix);
        Assert.Equal(previous.KeyPrefix, registration.KeyPrefix);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Equal(nameof(EventActivity.RegisteredMatchDeadline), registration.FindInputMember(nameof(EventActivity.ExpiresAt))!.Name);
        Assert.True(Assert.IsType<EventActivity>(registration.Create(scope.ServiceProvider)).CanStartWorkflow);
        var duplicate = Assert.Throws<ArgumentException>(() => new Activities.ActivityRegistry([registration, previous]));
        Assert.Contains("registered more than once", duplicate.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("invalid-deadline", true)]
    public async Task The_direct_wait_handles_nullable_inputs_and_preserves_deadline_refusal(string? deadline, bool faults)
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var registration = Registered(scope.ServiceProvider);
        var workflow = NativeExecutableMapper.Map(Executable(Node("wait", Types.Event,
                [Literal("EventName", "paid", "String"), Literal("CanStartWorkflow", false, "Boolean"),
                    Literal("CorrelationId", null, "String"), Literal("ExpiresAt", deadline, "DateTimeOffset")])),
            KernelHostCapabilities.All, null, activityRegistry: new KernelActivityRegistry([registration], [], scope.ServiceProvider));
        var invoker = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false)
        });

        if (faults)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal("event.deadline-invalid", turn.SubStatus);
            Assert.Empty(turn.Native.Waits);
        }
        else
        {
            Assert.Equal(Contract.ActorStatus.Running, turn.Status);
            var wait = Assert.Single(turn.Native.Waits).Value;
            Assert.Equal("event:paid", wait.Key);
            Assert.Null(wait.Expires);
        }
    }

    [Fact]
    public async Task A_null_Event_name_is_refused_before_dispatch_on_both_paths()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var executable = WithValuePolicies(Executable(Node("wait", Types.Event,
                [Literal("EventName", null, "String"), Literal("CanStartWorkflow", false, "Boolean")])),
            new Elsa.Workflows.Runtime.Core.Models.WorkflowValuePolicies(DefaultOnNull: true));
        var invocation = new RegisteredLeafInvocation();
        var calls = 0;
        var options = new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) =>
            {
                calls++;
                return invocation.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false);
            }
        };
        Native.Workflow Map(Activities.ActivityRegistration registration) => NativeExecutableMapper.Map(executable,
            KernelHostCapabilities.All, null, activityRegistry: new KernelActivityRegistry([registration], [], services));

        var legacy = Map(Legacy(services));
        Assert.Contains("EventName", legacy.Root.Hosted!.RequiredNullRefusals.Keys);
        var before = await NativeTurn.StartAsync(legacy, options);
        Assert.Equal("VF-ACT-004", before.SubStatus);
        Assert.Equal(0, calls);
        Assert.Empty(before.Native.Waits);

        var direct = Map(Registered(services));
        Assert.Contains("EventName", direct.Root.Hosted!.RequiredNullRefusals.Keys);
        var after = await NativeTurn.StartAsync(direct, options);
        Assert.Equal("VF-ACT-004", after.SubStatus);
        Assert.Equal(0, calls);
        Assert.Empty(after.Native.Waits);
    }

    [Fact]
    public void Direct_Event_adopts_the_historical_start()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider);
        var direct = Registered(scope.ServiceProvider);
        var executable = Executable(Node("start", Types.Event,
            [Literal("EventName", "paid", "String"), Literal("CanStartWorkflow", true, "Boolean")]));
        var before = Map(executable, legacy, scope.ServiceProvider);
        var after = Map(executable, direct, scope.ServiceProvider);

        Assert.All(new[] { before, after }, workflow =>
        {
            Assert.Equal("event", workflow.Root.Hosted!.KeyPrefix);
            Assert.Same(workflow.Root, Assert.Single(Native.NativeStartTriggers.StartEvents(workflow)));
        });
        Assert.Equal("Kernel.Native.Event", before.Root.Hosted!.PersistedFrameType);
        Assert.True(before.Root.Hosted.ReadsVersionZeroWaitState);
        Assert.Equal("Kernel.Native.Event", after.Root.Hosted!.PersistedFrameType);
        Assert.True(after.Root.Hosted.ReadsVersionZeroWaitState);

        var indexes = scope.ServiceProvider.GetKeyedServices<Activities.ITriggerIndex>(Activities.TriggerReach.Publish);
        Assert.Equal("paid", KernelEventClaims.HistoricalStarts(before, indexes)["start"]);
        Assert.Equal("paid", KernelEventClaims.HistoricalStarts(after, indexes)["start"]);

    }

    [Fact]
    public async Task Direct_Event_resumes_the_version_zero_wait()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider);
        var direct = Registered(scope.ServiceProvider);
        var executable = Executable(Node("wait", Types.Event,
            [Literal("EventName", "paid", "String"), Literal("CanStartWorkflow", false, "Boolean")]));
        var before = Map(executable, legacy, scope.ServiceProvider);
        var after = Map(executable, direct, scope.ServiceProvider);
        var runner = new RegisteredLeafInvocation();
        var calls = new List<Native.NativeHostedCall>();
        Native.NativeExecutionModel Reopen(Native.Workflow workflow) =>
            new(new Native.WorkflowRegistry().Add(workflow), new Native.NativeExecutionOptions
            {
                RunRegisteredLeaf = (call, token) =>
                {
                    calls.Add(call);
                    return runner.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false);
                }
            });
        var waiting = await NativeTurn.StartAsync(Reopen(before), before);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var frame = Assert.Single(waiting.Native.Frames.Values);
        Assert.Equal("Kernel.Native.Event", frame.ActivityType);
        frame.State = frame.State!["state"]!.DeepClone();
        frame.RegisteredWaitInputs = null;
        frame.RecoveryInputs = null;
        var wait = Assert.Single(waiting.Native.Waits);
        var delivery = new Contract.Message("deliver", Contract.Kinds.Event, "\"approved\"", null,
            new Contract.EventDelivered(wait.Value.Key, "event-1", wait.Key));

        calls.Clear();
        var resumed = await waiting.DeliverAsync(Reopen(before), delivery);
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.True(Assert.Single(calls).WaitCallback!.ReadVersionZeroState);
        Assert.Equal("approved", resumed.Native.Results["wait"]!["payload"]!.GetValue<string>());

        calls.Clear();
        var adopted = await waiting.DeliverAsync(Reopen(after), delivery);
        Assert.Equal(Contract.ActorStatus.Finished, adopted.Status);
        Assert.True(Assert.Single(calls).WaitCallback!.ReadVersionZeroState);
        Assert.Equal("approved", adopted.Native.Results["wait"]!["payload"]!.GetValue<string>());
    }

    private static Native.Workflow Map(WorkflowExecutable executable, Activities.ActivityRegistration registration, IServiceProvider provider) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new KernelActivityRegistry([registration], [], provider));

    [Fact]
    public void Only_the_exact_waiting_declaration_can_adopt_a_checkpoint()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider);
        var descriptor = legacy.Descriptor;
        var prefix = legacy.KeyPrefix;
        var type = typeof(EventActivity);
        static Activities.IActivityImplementation Never(IServiceProvider _) =>
            throw new InvalidOperationException("Checkpoint detection must never activate the factory.");
        Activities.ActivityRegistration[] unbound =
        [
            new(descriptor, Never, keyPrefix: prefix),
            new(type, descriptor, Never, keyPrefix: prefix, hasOpaqueFactory: true),
            new(type, descriptor, Never, keyPrefix: prefix, invocationType: typeof(Publisher)),
            new(typeof(Publisher), descriptor, Never, keyPrefix: prefix, invocationType: type),
            new(type, descriptor with { Kind = Activities.ActivityKind.Leaf }, Never, keyPrefix: prefix),
        ];
        Activities.ActivityRegistration[] differentIdentity =
        [
            new(type, descriptor with { Type = "Tests.Other" }, Never, keyPrefix: prefix),
            new(type, descriptor, Never, keyPrefix: "tests"),
            new(type, descriptor, Never)
        ];
        foreach (var registration in unbound.Concat(differentIdentity))
        {
            Assert.Null(registration.LegacyWaitCheckpoint.FrameType);
            Assert.False(registration.LegacyWaitCheckpoint.ReadsVersionZeroState);
        }
        var executable = Executable(Node("wait", Types.Event, [Literal("EventName", null, "String")]));
        foreach (var registration in unbound)
            Assert.Empty(Map(executable, registration, scope.ServiceProvider).Root.Hosted!.RequiredNullRefusals);
        var exact = new Activities.ActivityRegistration(type, descriptor, Never, keyPrefix: prefix);
        Assert.Contains("EventName", Map(executable, exact, scope.ServiceProvider).Root.Hosted!.RequiredNullRefusals.Keys);
        Assert.Equal(("Kernel.Native.Event", true), exact.LegacyWaitCheckpoint);
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new RuntimeTriggerCapabilities(storedPublishStarts: true));
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static Activities.ActivityRegistration Registered(IServiceProvider services) =>
        Assert.Single(services.GetServices<Activities.ActivityRegistration>(), registration => registration.Descriptor.Type == Types.Event);

    private static Activities.ActivityRegistration Legacy(IServiceProvider services) =>
        Assert.Single(new LegacyActivitySource(
            [new(typeof(EventActivity)) { KeyPrefix = "event", PersistedFrameType = "Kernel.Native.Event", ReadsVersionZeroWaitState = true }],
            services).Activities());
}

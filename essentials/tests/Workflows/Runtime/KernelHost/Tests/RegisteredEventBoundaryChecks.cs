using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using EventActivity = Elsa.Activities.Primitives.Activities.Event;
using Native = Kernel.Native;
using Publisher = Elsa.Activities.Primitives.Activities.PublishEvent;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// Disposable comparison. Both arms use the real class and the current descriptor; only the registration source differs.
public sealed class RegisteredEventBoundaryChecks
{
    [Fact]
    public void Event_prefix_and_current_start_are_insufficient_for_historical_adoption()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider, Types.Event);
        var direct = new Activities.ActivityRegistration(typeof(EventActivity), legacy.Descriptor, static _ => new EventActivity(),
            keyPrefix: legacy.KeyPrefix);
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
        Assert.Null(after.Root.Hosted!.PersistedFrameType);
        Assert.False(after.Root.Hosted.ReadsVersionZeroWaitState);

        var indexes = scope.ServiceProvider.GetKeyedServices<Activities.ITriggerIndex>(Activities.TriggerReach.Publish);
        Assert.Equal("paid", KernelEventClaims.HistoricalStarts(before, indexes)["start"]);
        Assert.Empty(KernelEventClaims.HistoricalStarts(after, indexes));

        Assert.Throws<ArgumentException>(() => new Activities.ActivityRegistry([direct, legacy], []).All);
    }

    [Fact]
    public async Task An_exact_direct_Event_cannot_reopen_the_version_zero_wait()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider, Types.Event);
        var direct = new Activities.ActivityRegistration(typeof(EventActivity), legacy.Descriptor, static _ => new EventActivity(),
            keyPrefix: legacy.KeyPrefix);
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
        var refused = await waiting.DeliverAsync(Reopen(after), delivery);
        Assert.Equal(Contract.ActorStatus.Faulted, refused.Status);
        Assert.Equal(Native.Burst.MaterialChangedFaultCode, refused.SubStatus);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Direct_PublishEvent_preserves_a_valid_effect_but_loses_the_pre_callback_null_guard()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider, Types.PublishEvent);
        var direct = new Activities.ActivityRegistration(typeof(Publisher), legacy.Descriptor,
            static services => new Publisher(services.GetRequiredService<IPublishStimulusStager>()), keyPrefix: legacy.KeyPrefix);
        var valid = Executable(Node("send", Types.PublishEvent, [Literal("EventName", "paid", "String")]));
        var beforeValid = Map(valid, legacy, scope.ServiceProvider);
        var afterValid = Map(valid, direct, scope.ServiceProvider);
        var runner = new RegisteredLeafInvocation();
        var options = new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) =>
                runner.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false)
        };

        var before = await NativeTurn.StartAsync(beforeValid, options);
        var after = await NativeTurn.StartAsync(afterValid, options);
        Assert.Equal(Contract.ActorStatus.Finished, before.Status);
        Assert.Equal(Contract.ActorStatus.Finished, after.Status);
        Assert.Equal("event:paid", Assert.Single(before.Published).Key);
        Assert.Equal(Assert.Single(before.Published), Assert.Single(after.Published));

        var invalid = WithValuePolicies(Executable(Node("send", Types.PublishEvent,
            [Literal("EventName", null, "String")])), new WorkflowValuePolicies(DefaultOnNull: true));
        var beforeNull = Map(invalid, legacy, scope.ServiceProvider);
        var afterNull = Map(invalid, direct, scope.ServiceProvider);
        Assert.Contains("EventName", beforeNull.Root.Hosted!.RequiredNullRefusals.Keys);
        Assert.Empty(afterNull.Root.Hosted!.RequiredNullRefusals);

        var calls = new List<Native.NativeHostedCall>();
        var probe = new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call);
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                    Fault: new Native.ActivityFault("tests.before-activation", "Reached the invocation boundary.")));
            }
        };
        var refused = await NativeTurn.StartAsync(beforeNull, probe);
        Assert.Equal("VF-ACT-004", refused.SubStatus);
        Assert.Empty(calls);
        var reached = await NativeTurn.StartAsync(afterNull, probe);
        Assert.Equal("tests.before-activation", reached.SubStatus);
        Assert.Single(calls);
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new RuntimeTriggerCapabilities(storedPublishStarts: true));
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static Activities.ActivityRegistration Legacy(IServiceProvider provider, string type) =>
        Assert.Single(new LegacyActivitySource(provider.GetServices<RuntimeActivityRegistration>(), provider).Activities(),
            entry => entry.Descriptor.Type == type);

    private static Native.Workflow Map(WorkflowExecutable executable, Activities.ActivityRegistration registration, IServiceProvider provider) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new KernelActivityRegistry([registration], [], provider));
}

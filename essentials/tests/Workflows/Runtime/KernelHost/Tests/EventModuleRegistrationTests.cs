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

    private static Native.Workflow Map(WorkflowExecutable executable, Activities.ActivityRegistration registration, IServiceProvider provider) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new KernelActivityRegistry([registration], [], provider));

    [Fact]
    public void Only_the_exact_declaration_refuses_a_required_null()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider);
        var descriptor = legacy.Descriptor;
        var prefix = legacy.KeyPrefix;
        var type = typeof(EventActivity);
        static Activities.IActivityImplementation Never(IServiceProvider _) =>
            throw new InvalidOperationException("Mapping must never activate the factory.");
        Activities.ActivityRegistration[] unbound =
        [
            new(descriptor, Never, keyPrefix: prefix),
            new(type, descriptor, Never, keyPrefix: prefix, hasOpaqueFactory: true),
            new(type, descriptor, Never, keyPrefix: prefix, invocationType: typeof(Publisher)),
            new(typeof(Publisher), descriptor, Never, keyPrefix: prefix, invocationType: type),
            new(type, descriptor with { Kind = Activities.ActivityKind.Leaf }, Never, keyPrefix: prefix),
        ];
        var executable = Executable(Node("wait", Types.Event, [Literal("EventName", null, "String")]));
        foreach (var registration in unbound)
            Assert.Empty(Map(executable, registration, scope.ServiceProvider).Root.Hosted!.RequiredNullRefusals);
        var exact = new Activities.ActivityRegistration(type, descriptor, Never, keyPrefix: prefix);
        Assert.Contains("EventName", Map(executable, exact, scope.ServiceProvider).Root.Hosted!.RequiredNullRefusals.Keys);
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
            [new(typeof(EventActivity)) { KeyPrefix = "event" }],
            services).Activities());
}

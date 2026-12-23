using System.Text.Json;
using Elsa.Activities.Primitives;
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

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection().AddLogging();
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

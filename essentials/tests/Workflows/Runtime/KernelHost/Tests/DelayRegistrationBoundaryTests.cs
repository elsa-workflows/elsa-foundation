using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scheduling;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using DelayActivity = Elsa.Activities.Scheduling.Activities.Delay;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class DelayRegistrationBoundaryTests
{
    [Fact]
    public void Descriptor_identical_direct_Delay_loses_the_per_map_timer_refusal()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var installed = Installed(scope.ServiceProvider);
        var delay = Assert.Single(installed, registration => registration.Descriptor.Type == Types.Delay);
        var direct = Direct(delay);
        var executable = DelayExecutable();
        Assert.Null(delay.Unavailable);
        Assert.Same(delay.Descriptor, direct.Descriptor);
        Assert.Equal(delay.BindingImplementationType, direct.BindingImplementationType);
        Assert.IsType<DelayActivity>(direct.Create(scope.ServiceProvider));
        Assert.NotNull(Map(executable, installed, new(Schedules: false)).Root.Hosted);

        var timersOff = new KernelHostCapabilities(Timers: false);
        var disabled = Assert.Throws<NativeMappingRefusedException>(() => Map(executable, installed, timersOff));
        Assert.Equal("delay", disabled.Node);
        Assert.Equal("Delay is unavailable on this host. Wait for an event or an HTTP request instead.", disabled.Reason);
        Assert.NotNull(Map(executable, [direct], timersOff).Root.Hosted);

        var schedulesOff = new KernelHostCapabilities(Schedules: false);
        var timer = Executable(Node("timer", Types.Timer, [Literal("Interval", "00:00:02", "TimeSpan")]));
        var cron = Executable(Node("cron", "Elsa.Cron", [Literal("Expression", "0 * * * *", "String")]));
        Assert.Equal("Timer triggers are unavailable on this host. Choose another workflow start.",
            Assert.Throws<NativeMappingRefusedException>(() => Map(timer, installed, schedulesOff)).Reason);
        Assert.Equal("Cron triggers are unavailable on this host. Choose another workflow start.",
            Assert.Throws<NativeMappingRefusedException>(() => Map(cron, installed, schedulesOff)).Reason);
    }

    [Fact]
    public async Task Original_Native_timer_resumes_through_the_bridge_without_reissuing()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var installed = Installed(scope.ServiceProvider);
        var delay = Assert.Single(installed, registration => registration.Descriptor.Type == Types.Delay);
        var executable = DelayExecutable();
        var original = MapPrototype(executable);
        var before = Map(executable, installed, KernelHostCapabilities.All);
        var direct = Map(executable, [Direct(delay)], KernelHostCapabilities.All);

        var waiting = await NativeTurn.StartAsync(original);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var wait = Assert.Single(waiting.Native.Waits);
        var frame = Assert.Single(waiting.Native.Frames.Values);
        Assert.Equal("Kernel.Native.Delay", frame.ActivityType);
        Assert.Equal(2_000L, frame.State!["Milliseconds"]!.GetValue<long>());
        Assert.Equal(waiting.Now + 2_000, wait.Value.Due);
        Assert.Equal("timer", wait.Value.Kind);
        var receipt = Assert.Single(waiting.Sent).Message;
        Assert.Equal(wait.Value.Key, receipt.Id);

        var calls = new List<Native.NativeHostedCall>();
        var runner = new RegisteredLeafInvocation();
        Native.NativeExecutionModel Reopen(Native.Workflow workflow) =>
            new(new Native.WorkflowRegistry().Add(workflow), new Native.NativeExecutionOptions
            {
                RunRegisteredLeaf = (call, token) =>
                {
                    calls.Add(call);
                    return runner.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false);
                }
            });

        var recovered = await waiting.DeliverAtAsync(Reopen(before), wait.Value.Due!.Value, receipt);
        Assert.Equal(Contract.ActorStatus.Finished, recovered.Status);
        Assert.True(Assert.Single(calls).WaitCallback!.ReadVersionZeroState);
        Assert.Empty(recovered.Sent);
        Assert.Empty(recovered.Native.Waits);

        calls.Clear();
        var missingHistory = await waiting.DeliverAtAsync(Reopen(direct), wait.Value.Due.Value, receipt);
        Assert.Equal(Contract.ActorStatus.Faulted, missingHistory.Status);
        Assert.Equal("native.recovery-material-changed", missingHistory.SubStatus);
        Assert.Empty(calls);
        Assert.Empty(missingHistory.Sent);
    }

    [Fact]
    public void The_plain_class_registration_refuses_the_legacy_only_declaration()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var installed = Assert.Single(Installed(scope.ServiceProvider), registration => registration.Descriptor.Type == Types.Delay);
        var before = Assert.Single(installed.Descriptor.Inputs);
        Assert.Equal("Duration", before.Key);
        Assert.Equal("00:00:00", before.DefaultValue!.Value.GetString());
        Assert.Equal("Literal", before.DefaultSyntax);
        Assert.Equal(Activities.SecretBindingRefusalReason.PersistedByActivity, before.SecretBindingRefusal);

        Assert.True(installed.Descriptor.WaitsOnTimerOnly);

        var refusal = Assert.Throws<InvalidOperationException>(() =>
            Activities.ActivityServiceCollectionExtensions.AddActivity<DelayActivity>(new ServiceCollection()));
        Assert.Equal($"Activity class '{typeof(DelayActivity).FullName}' must declare an activity key.", refusal.Message);
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRuntimeActivityCapabilities>(KernelHostCapabilities.All);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static IReadOnlyList<Activities.ActivityRegistration> Installed(IServiceProvider scope) =>
        new LegacyActivitySource(scope.GetServices<RuntimeActivityRegistration>(), scope).Activities().ToArray();

    private static Activities.ActivityRegistration Direct(Activities.ActivityRegistration legacy) =>
        new(typeof(DelayActivity), legacy.Descriptor, static _ => new DelayActivity(), legacy.Unavailable);

    private static WorkflowExecutable DelayExecutable() =>
        Executable(Node("delay", Types.Delay, [Literal("Duration", "00:00:02", "TimeSpan")]));

    private static Native.Workflow Map(WorkflowExecutable executable, IEnumerable<Activities.ActivityRegistration> installed,
        KernelHostCapabilities capabilities) =>
        NativeExecutableMapper.MapForRun(executable, capabilities, definition: null, activityRegistry: new KernelActivityRegistry(installed, []));
}
